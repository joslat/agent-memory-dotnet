"""Read-only native recall for authenticated MDS sessions."""

import asyncio
import json
import logging
import os
from concurrent.futures import ThreadPoolExecutor
from contextlib import AsyncExitStack, asynccontextmanager
from ipaddress import ip_address
from time import perf_counter
from urllib.parse import urlsplit

from speech_mds.api import ProviderDefinition

logger = logging.getLogger(__name__)


def validate_endpoint(url, api_key=None):
    parsed = urlsplit(url)
    if (
        parsed.scheme not in ("http", "https")
        or not parsed.hostname
        or parsed.username is not None
        or parsed.password is not None
    ):
        raise ValueError("Expected an HTTP embedding endpoint without user information")
    if api_key and parsed.scheme == "http" and parsed.hostname != "localhost":
        try:
            local = ip_address(parsed.hostname).is_loopback
        except ValueError:
            local = False
        if not local:
            raise ValueError("Keyed embedding endpoints require HTTPS or loopback HTTP")


def validate_native_owner(value):
    # The native API measures the length of a .NET string in UTF-16 code units.
    if not isinstance(value, str) or not value.strip() or len(value.encode("utf-16-le")) > 512:
        raise ValueError("Expected a nonblank native owner ID of at most 256 UTF-16 code units")


def configuration(settings):
    encoded = os.environ.get(settings["config_env"])
    if not encoded:
        raise ValueError("AgentMemory configuration environment variable is missing")
    try:
        config = json.loads(encoded)
    except ValueError:
        raise ValueError("Invalid AgentMemory configuration JSON") from None
    if (
        not isinstance(config, dict)
        or config.get("profile") != "read_only"
        or config.get("owner") != {"mode": "per_request"}
    ):
        raise ValueError("AgentMemory requires the read_only profile with per_request ownership")
    endpoint = config.get("embedding", {}).get("endpoint")
    if not isinstance(endpoint, dict) or not isinstance(endpoint.get("url"), str):
        raise ValueError("Text recall requires a configured embedding endpoint")
    validate_endpoint(endpoint["url"], endpoint.get("apiKey"))
    for row in settings["owners"]:
        validate_native_owner(row["native_id"])
    owners = {(r["tenant"], r["issuer"], r["subject"]): r["native_id"] for r in settings["owners"]}
    if len(owners) != len(settings["owners"]) or len(set(owners.values())) != len(owners):
        raise ValueError("Expected a one-to-one native owner mapping")
    canary = settings.get("canary")
    if canary:
        validate_native_owner(canary["native_id"])
    if canary and canary["native_id"] in owners.values():
        raise ValueError("The canary must have a dedicated native owner")
    if settings.get("warmup") and not canary:
        raise ValueError("Startup warm-up requires a canary")
    return config, owners


class Reader:
    def __init__(self, client, executor, owners, embedding=None):
        self.client = client
        self.executor = executor
        self.owners = owners
        self.embedding = embedding
        self.work = set()

    async def prepare_context(self, request):
        person = self.owners.get(request.owner)
        if person is None or request.owner[0] != request.tenant or len(self.work) >= 4:
            return ()
        result = await self.lookup(person, request.session_id, request.text, request.deadline)
        return self.records(result, request.max_bytes)

    async def lookup(self, person, session_id, text, deadline):
        def retrieve():
            remaining = int((deadline - perf_counter()) * 1000)
            if remaining < 1:
                return None
            return self.client.get_context(
                session_id=session_id,
                query=text,
                owner=person,
                timeout_ms=remaining,
                max_facts=4,
                max_preferences=4,
            )

        future = asyncio.get_running_loop().run_in_executor(self.executor, retrieve)
        self.work.add(future)

        def finished(result):
            self.work.discard(result)
            if not result.cancelled():
                result.exception()

        future.add_done_callback(finished)
        return await asyncio.shield(future)

    @staticmethod
    def records(result, budget):
        if result is None or result.status != "ok":
            return ()
        candidates = [f"{fact.subject} {fact.predicate} {fact.object}" for fact in result.facts]
        candidates.extend(pref.text for pref in result.preferences)
        records = []
        for text in candidates:
            size = len(text.encode("utf-8"))
            if 0 < size <= budget:
                records.append(text)
                budget -= size
                if len(records) == 4:
                    break
        return tuple(records)


@asynccontextmanager
async def open_reader(settings):
    from agentmemory_native import MemoryClient

    config, owners = configuration(settings)
    with ThreadPoolExecutor(max_workers=4, thread_name_prefix="agentmemory-mds") as executor:
        loop = asyncio.get_running_loop()
        client = await loop.run_in_executor(executor, MemoryClient, config)
        reader = Reader(client, executor, owners, config["embedding"])
        try:
            caps = await loop.run_in_executor(executor, client.capabilities)
            if (
                caps["abi"]["major"] != 1
                or caps["profile"] != "read_only"
                or caps["owner"]["mode"] != "per_request"
                or "memory_get_context" not in caps["operations"]
            ):
                raise ValueError("Incompatible native recall capabilities")
            yield reader
        finally:
            if reader.work:
                await asyncio.gather(*reader.work, return_exceptions=True)
            await loop.run_in_executor(executor, client.close)


@asynccontextmanager
async def open_provider(settings):
    from .health import keep_embedding_warm, probe

    async with open_reader(settings) as reader, AsyncExitStack() as lifespan:
        if settings.get("keep_warm"):
            await lifespan.enter_async_context(keep_embedding_warm(reader.embedding))
        if settings.get("warmup"):
            check = await probe(reader, settings["canary"], 5000)
            logger.log(
                logging.INFO if check["status"] == "pass" else logging.WARNING,
                "AgentMemory startup probe %s in %.2f ms (%s)",
                check["status"],
                check["elapsed_ms"],
                check["code"],
            )
        yield reader


def describe():
    string = {"type": "string", "minLength": 1}
    fields = {k: string for k in ("tenant", "issuer", "subject", "native_id")}
    schema = {
        "type": "object",
        "additionalProperties": False,
        "required": ["config_env", "owners"],
        "properties": {
            "config_env": string,
            "warmup": {"type": "boolean"},
            "keep_warm": {"type": "boolean"},
            "canary": {
                "type": ["object", "null"],
                "additionalProperties": False,
                "required": ["native_id", "query", "marker"],
                "properties": {
                    "native_id": string,
                    "query": {**string, "maxLength": 2048},
                    "marker": {**string, "maxLength": 1024},
                },
            },
            "owners": {
                "type": "array",
                "items": {
                    "type": "object",
                    "properties": fields,
                    "additionalProperties": False,
                    "required": list(fields),
                },
            },
        },
    }
    return ProviderDefinition(
        schema, {"config_env": "AGENTMEMORY_CONFIG_JSON", "owners": []}, open_provider, configuration
    )

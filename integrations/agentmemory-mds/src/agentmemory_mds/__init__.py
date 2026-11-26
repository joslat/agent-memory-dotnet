"""Read-only native recall for authenticated MDS sessions."""

import asyncio
import json
import os
from concurrent.futures import ThreadPoolExecutor
from contextlib import asynccontextmanager
from time import perf_counter

from speech_mds.api import ProviderDefinition


def configuration(settings):
    encoded = os.environ.get(settings["config_env"])
    if not encoded:
        raise ValueError("AgentMemory configuration environment variable is missing")
    try:
        config = json.loads(encoded)
    except ValueError:
        raise ValueError("Invalid AgentMemory configuration JSON") from None
    if config.get("profile") != "read_only" or config.get("owner") != {"mode": "per_request"}:
        raise ValueError("AgentMemory requires the read_only profile with per_request ownership")
    if not config.get("embedding", {}).get("endpoint"):
        raise ValueError("Text recall requires a configured embedding endpoint")
    owners = {(r["tenant"], r["issuer"], r["subject"]): r["native_id"] for r in settings["owners"]}
    if len(owners) != len(settings["owners"]) or len(set(owners.values())) != len(owners):
        raise ValueError("Expected a one-to-one native owner mapping")
    return config, owners


class Reader:
    def __init__(self, client, executor, owners):
        self.client = client
        self.executor = executor
        self.owners = owners
        self.work = set()

    async def prepare_context(self, request):
        person = self.owners.get(request.owner)
        if person is None or request.owner[0] != request.tenant or len(self.work) >= 4:
            return ()

        def retrieve():
            remaining = int((request.deadline - perf_counter()) * 1000)
            if remaining < 1:
                return ()
            result = self.client.get_context(
                session_id=request.session_id,
                query=request.text,
                owner=person,
                timeout_ms=remaining,
                max_facts=4,
                max_preferences=4,
            )
            if result.status != "ok":
                return ()
            candidates = [f"{fact.subject} {fact.predicate} {fact.object}" for fact in result.facts]
            candidates.extend(pref.text for pref in result.preferences)
            budget = request.max_bytes
            records = []
            for text in candidates:
                size = len(text.encode("utf-8"))
                if 0 < size <= budget:
                    records.append(text)
                    budget -= size
                    if len(records) == 4:
                        break
            return tuple(records)

        future = asyncio.get_running_loop().run_in_executor(self.executor, retrieve)
        self.work.add(future)

        def finished(result):
            self.work.discard(result)
            if not result.cancelled():
                result.exception()

        future.add_done_callback(finished)
        return await asyncio.shield(future)


@asynccontextmanager
async def open_provider(settings):
    from agentmemory_native import MemoryClient

    config, owners = configuration(settings)
    with ThreadPoolExecutor(max_workers=4, thread_name_prefix="agentmemory-mds") as executor:
        loop = asyncio.get_running_loop()
        client = await loop.run_in_executor(executor, MemoryClient, config)
        reader = Reader(client, executor, owners)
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


def describe():
    string = {"type": "string", "minLength": 1}
    fields = {k: string for k in ("tenant", "issuer", "subject", "native_id")}
    schema = {
        "type": "object",
        "additionalProperties": False,
        "required": ["config_env", "owners"],
        "properties": {
            "config_env": string,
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

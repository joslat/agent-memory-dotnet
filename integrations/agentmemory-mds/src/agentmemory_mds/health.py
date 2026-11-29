"""Read-only probes used by the installer, diagnostics and serving process."""

import asyncio
import json
import logging
import math
from contextlib import asynccontextmanager
from time import perf_counter
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener
from uuid import uuid4

from speech_mds.api import ReadRequest

from . import configuration, open_reader, validate_endpoint

KEEP_WARM_INTERVAL = 90
logger = logging.getLogger(__name__)


def check(name, start, status, code):
    return {"name": name, "status": status, "code": code, "elapsed_ms": round((perf_counter() - start) * 1000, 2)}


async def probe(reader, canary, timeout_ms):
    start = perf_counter()
    deadline = start + timeout_ms / 1000
    # An unmapped random native owner checks store access when there is no canary.
    owner = canary["native_id"] if canary else str(uuid4())
    query = canary["query"] if canary else "Memory service readiness"
    try:
        async with asyncio.timeout_at(asyncio.get_running_loop().time() + timeout_ms / 1000):
            result = await reader.lookup(owner, str(uuid4()), query, deadline)
        if result is None or perf_counter() > deadline:
            code = "timeout"
        elif result.status != "ok":
            code = "native_" + result.status
        elif canary and not any(canary["marker"] in record for record in reader.records(result, 1024)):
            code = "canary_missing"
        else:
            return check("recall", start, "pass", "canary_found" if canary else "store_reachable")
    except TimeoutError:
        code = "timeout"
    except Exception:
        code = "native_recall_failed"
    return check("recall", start, "fail", code)


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def http_json(url, body=None, api_key=None, timeout=10):
    validate_endpoint(url, api_key)
    request = Request(
        url, data=json.dumps(body).encode() if body is not None else None, headers={"Content-Type": "application/json"}
    )
    if api_key:
        request.add_header("Authorization", "Bearer " + api_key)
    with build_opener(NoRedirect()).open(request, timeout=timeout) as response:
        payload = response.read(2_000_001)
    if len(payload) > 2_000_000:
        raise ValueError("Unexpectedly large service response")
    return json.loads(payload)


@asynccontextmanager
async def keep_embedding_warm(embedding):
    endpoint = embedding["endpoint"]
    stopped = asyncio.Event()

    async def touch():
        try:
            await asyncio.to_thread(
                http_json,
                endpoint["url"],
                {"model": embedding["model"], "input": ["."]},
                api_key=endpoint.get("apiKey"),
                timeout=min(5, endpoint.get("timeoutMs", 5000) / 1000),
            )
        except Exception as error:
            logger.warning("Embedding keep-warm request failed (%s)", type(error).__name__)

    async def renew():
        while True:
            try:
                await asyncio.wait_for(stopped.wait(), KEEP_WARM_INTERVAL)
                return
            except TimeoutError:
                await touch()

    await touch()
    task = asyncio.create_task(renew(), name="agentmemory-mds-keep-warm")
    try:
        yield
    finally:
        stopped.set()
        await task


def install_model(embedding):
    url = urlsplit(embedding["endpoint"]["url"])
    if (
        url.hostname not in {"localhost", "127.0.0.1", "::1"}
        or url.path != "/v1/embeddings"
        or url.username
        or url.password
    ):
        raise ValueError("Model installation requires a local Ollama /v1/embeddings endpoint")
    root = f"{url.scheme}://{url.netloc}"
    model = embedding["model"]
    tag = model if ":" in model.rsplit("/", 1)[-1] else model + ":latest"
    if tag not in {item["name"] for item in http_json(root + "/api/tags")["models"]}:
        result = http_json(root + "/api/pull", {"model": model, "stream": False}, timeout=1800)
        if result.get("status") != "success":
            raise ValueError("Ollama model installation failed")
        return "downloaded"
    return "already_installed"


def embedding_check(config):
    start = perf_counter()
    try:
        embedding = config["embedding"]
        endpoint = embedding["endpoint"]
        response = http_json(
            endpoint["url"],
            {"model": embedding["model"], "input": ["Memory readiness"]},
            api_key=endpoint.get("apiKey"),
            timeout=min(10, endpoint.get("timeoutMs", 10000) / 1000),
        )
        vector = response["data"][0]["embedding"]
        if (
            not isinstance(vector, list)
            or len(vector) != embedding["dimensions"]
            or not vector
            or not all(type(v) in (float, int) and math.isfinite(v) for v in vector)
        ):
            return check("embedding", start, "fail", "vector_mismatch")
        reported = response.get("model")
        if reported is not None and (
            not isinstance(reported, str)
            or reported.removesuffix(":latest") != embedding["model"].removesuffix(":latest")
        ):
            return check("embedding", start, "fail", "model_mismatch")
        return {
            **check("embedding", start, "pass", "vector_valid"),
            "dimensions": len(vector),
            "model": embedding["model"],
            "response_model": "matched" if reported else "unverified",
            "store_model_provenance": "unverified",
        }
    except Exception:
        return check("embedding", start, "fail", "embedding_request_failed")


async def live_checks(settings, budget_ms, require_canary=False):
    config, _ = configuration(settings)
    checks = [await asyncio.to_thread(embedding_check, config)]
    if checks[0]["status"] != "pass":
        return checks
    repeat = await asyncio.to_thread(embedding_check, config)
    checks.append({**repeat, "name": "repeat_embedding"})
    if repeat["status"] != "pass":
        return checks
    start = perf_counter()
    try:
        async with open_reader(settings) as reader:
            checks.append(check("native", start, "pass", "read_only_per_request"))
            canary = settings.get("canary")
            if not canary:
                checks.append(
                    check("canary", perf_counter(), "fail" if require_canary else "unverified", "canary_unconfigured")
                )
            for label, timeout_ms in (("first_recall", 5000), ("repeat_recall", budget_ms)):
                if timeout_ms is None:
                    checks.append(check(label, perf_counter(), "fail", "host_budget_unknown"))
                    continue
                if timeout_ms == 0:
                    checks.append(
                        check(label, perf_counter(), "fail" if require_canary else "skipped", "retrieval_disabled")
                    )
                    continue
                result = await probe(reader, canary, timeout_ms)
                checks.append({**result, "name": label, "deadline_ms": timeout_ms})
            for label, identity in (("guest", None), ("unmapped", ("probe", str(uuid4()), str(uuid4())))):
                start = perf_counter()
                req = ReadRequest("probe", identity, "Memory readiness", None, None, start + 1, 1024, "probe", label)
                rows = await reader.prepare_context(req)
                checks.append(
                    check(label, start, "fail" if rows else "pass", "unexpected_records" if rows else "empty")
                )
    except Exception:
        checks.append(check("native", start, "fail", "native_open_or_probe_failed"))
    return checks

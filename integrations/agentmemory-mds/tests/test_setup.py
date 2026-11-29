import asyncio
import json
from types import SimpleNamespace

import pytest
from agentmemory_mds import Reader, configuration


@pytest.mark.parametrize(
    "url,key,allowed",
    [
        ("http://service.example.test/v1/embeddings", "fixture", False),
        ("http://service.example.test/v1/embeddings", None, True),
        ("https://service.example.test/v1/embeddings", "fixture", True),
        ("http://127.0.0.1/v1/embeddings", "fixture", True),
        ("http://[::1]/v1/embeddings", "fixture", True),
        ("http://localhost/v1/embeddings", "fixture", True),
    ],
)
def test_embedding_endpoint_transport_before_io(monkeypatch, url, key, allowed):
    import io

    from agentmemory_mds import health

    sent = []

    class Opener:
        def open(self, request, timeout):
            sent.append(request.get_header("Authorization"))
            return io.BytesIO(b"{}")

    monkeypatch.setattr(health, "build_opener", lambda *handlers: Opener())
    config = {
        "profile": "read_only",
        "owner": {"mode": "per_request"},
        "embedding": {"endpoint": {"url": url, "apiKey": key}},
    }
    monkeypatch.setenv("FIXTURE_CONFIG", json.dumps(config))
    settings = {"owners": [], "config_env": "FIXTURE_CONFIG"}
    if allowed:
        configuration(settings)
        health.http_json(url, {}, api_key=key)
        assert sent == ["Bearer fixture" if key else None]
    else:
        with pytest.raises(ValueError, match="HTTPS"):
            health.http_json(url, {}, api_key=key)
        with pytest.raises(ValueError, match="HTTPS"):
            configuration(settings)
        assert not sent


@pytest.mark.parametrize("in_canary", [True, False])
@pytest.mark.parametrize("native_id,ok", [("   ", False), ("a" * 257, False), ("🙂" * 129, False), ("🙂" * 128, True)])
def test_native_owner_contract(monkeypatch, in_canary, native_id, ok):
    config = {
        "profile": "read_only",
        "owner": {"mode": "per_request"},
        "embedding": {"endpoint": {"url": "http://localhost/v1/embeddings"}},
    }
    monkeypatch.setenv("FIXTURE_CONFIG", json.dumps(config))
    settings = {
        "config_env": "FIXTURE_CONFIG",
        "owners": [{"tenant": "t", "issuer": "i", "subject": "s", "native_id": "user" if in_canary else native_id}],
        "canary": {"native_id": native_id if in_canary else "probe", "query": "fixture", "marker": "sample"},
    }
    if ok:
        configuration(settings)
    else:
        with pytest.raises(ValueError, match="native owner ID"):
            configuration(settings)


def test_canary_owner_cannot_be_mapped_to_users(monkeypatch):
    monkeypatch.setenv(
        "TEST_CONFIG",
        json.dumps(
            {
                "profile": "read_only",
                "owner": {"mode": "per_request"},
                "embedding": {"endpoint": {"url": "http://localhost/v1/embeddings"}},
            }
        ),
    )
    settings = {
        "config_env": "TEST_CONFIG",
        "owners": [{"tenant": "t", "issuer": "i", "subject": "s", "native_id": "reserved"}],
        "canary": {"native_id": "reserved", "query": "probe", "marker": "expected"},
    }
    with pytest.raises(ValueError, match="canary"):
        configuration(settings)


def test_warmup_needs_an_explicit_canary(monkeypatch):
    monkeypatch.setenv(
        "TEST_CONFIG",
        json.dumps(
            {
                "profile": "read_only",
                "owner": {"mode": "per_request"},
                "embedding": {"endpoint": {"url": "http://localhost/v1/embeddings"}},
            }
        ),
    )
    with pytest.raises(ValueError, match="canary"):
        configuration({"config_env": "TEST_CONFIG", "owners": [], "warmup": True})


def test_probe_uses_reserved_owner_and_checks_marker():
    from concurrent.futures import ThreadPoolExecutor

    from agentmemory_mds.health import probe

    calls = []

    def recall(**kwargs):
        calls.append(kwargs)
        return SimpleNamespace(
            status="ok", facts=[SimpleNamespace(subject="beacon", predicate="is", object="expected")], preferences=[]
        )

    with ThreadPoolExecutor(max_workers=1) as executor:
        reader = Reader(SimpleNamespace(get_context=recall), executor, {})
        canary = {"native_id": "reserved", "query": "probe", "marker": "expected"}
        assert asyncio.run(probe(reader, canary, 400))["status"] == "pass"
        assert asyncio.run(probe(reader, dict(canary, marker="different"), 400))["status"] == "fail"
    assert all(c["owner"] == "reserved" and 0 < c["timeout_ms"] <= 400 for c in calls)


@pytest.mark.parametrize("enabled,outcome", [(False, "pass"), (True, "pass"), (True, "fail")])
def test_startup_probes_only_when_enabled_and_yields_same_reader(monkeypatch, enabled, outcome):
    from contextlib import asynccontextmanager

    import agentmemory_mds as adapter
    from agentmemory_mds import health

    reader, calls = object(), []

    @asynccontextmanager
    async def opened(settings):
        yield reader

    async def checked(instance, canary, deadline):
        calls.append((instance, canary, deadline))
        return {"status": outcome, "code": "test", "elapsed_ms": 1.0}

    monkeypatch.setattr(adapter, "open_reader", opened)
    monkeypatch.setattr(health, "probe", checked)

    async def run():
        async with adapter.open_provider({"warmup": enabled, "canary": "fixture"}) as real:
            assert real is reader

    asyncio.run(run())
    assert calls == ([(reader, "fixture", 5000)] if enabled else [])


def test_bad_embeddings_and_optional_model_install(monkeypatch):
    from agentmemory_mds import health

    embedding = {"model": "bge-m3", "dimensions": 2, "endpoint": {"url": "http://localhost:11434/v1/embeddings"}}
    requests = []

    def request(url, *args, **kwargs):
        requests.append(url)
        if url.endswith("tags"):
            return {"models": [{"name": "bge-m3:latest"}]}
        return {"data": [{"embedding": [0.1, float("nan")]}]}

    monkeypatch.setattr(health, "http_json", request)
    health.install_model(embedding)
    assert len(requests) == 1 and requests[0].endswith("tags")
    assert health.embedding_check({"embedding": embedding})["code"] == "vector_mismatch"
    with pytest.raises(ValueError, match="local Ollama"):
        health.install_model(dict(embedding, endpoint={"url": "https://external.invalid/v1/embeddings"}))


def test_missing_local_ollama_model_is_pulled_by_name(monkeypatch):
    from agentmemory_mds import health

    calls = []

    def request(url, body=None, **kwargs):
        calls.append((url, body))
        return {"models": []} if url.endswith("/api/tags") else {"status": "success"}

    monkeypatch.setattr(health, "http_json", request)
    health.install_model({"endpoint": {"url": "http://127.0.0.1:11434/v1/embeddings"}, "model": "bge-m3"})
    assert calls == [
        ("http://127.0.0.1:11434/api/tags", None),
        ("http://127.0.0.1:11434/api/pull", {"model": "bge-m3", "stream": False}),
    ]


def test_model_identity_and_store_provenance_are_separate(monkeypatch):
    from agentmemory_mds import health

    config = {"embedding": {"model": "bge-m3", "dimensions": 2, "endpoint": {"url": "http://localhost/v1/embeddings"}}}
    response = {"model": "different", "data": [{"embedding": [0.25, 0.75]}]}
    monkeypatch.setattr(health, "http_json", lambda *args, **kwargs: response)
    assert health.embedding_check(config)["code"] == "model_mismatch"
    response["model"] = "bge-m3:latest"
    check = health.embedding_check(config)
    assert check["status"] == "pass" and check["store_model_provenance"] == "unverified"


@pytest.mark.parametrize(("host_installed", "expected_exit"), [(False, 2), (True, 1)])
def test_preflight_failure_leaves_binding_untouched(tmp_path, monkeypatch, host_installed, expected_exit):
    from agentmemory_mds import cli

    binding = tmp_path / "binding.json"
    monkeypatch.setenv("S2S_CONTEXT_BINDING", str(binding))
    monkeypatch.setenv(
        "AGENTMEMORY_CONFIG_JSON",
        json.dumps(
            {
                "profile": "read_only",
                "owner": {"mode": "per_request"},
                "embedding": {"endpoint": {"url": "http://localhost/v1/embeddings"}},
            }
        ),
    )
    owners = tmp_path / "owners.json"
    owners.write_text(json.dumps({"owners": [{"tenant": "t", "issuer": "i", "subject": "s", "native_id": "id"}]}))

    probes = []

    async def offline(*args):
        probes.append(True)
        return [{"name": "native", "status": "fail", "code": "native_open_failed"}]

    monkeypatch.setattr(cli.mds, "validate_host", lambda: host_installed)
    monkeypatch.setattr(cli, "live_checks", offline)
    assert (
        cli.main(
            [
                "setup",
                "--owners",
                str(owners),
                "--tenant",
                "t",
                "--auth-entry",
                "auth",
                "--auth-distribution",
                "fixture",
            ]
        )
        == expected_exit
    )
    assert len(probes) == int(host_installed)
    assert not binding.exists()


@pytest.mark.parametrize(
    "budget,status,code", [(0, "fail", "retrieval_disabled"), (None, "fail", "host_budget_unknown")]
)
def test_strict_doctor_requires_a_serving_budget(monkeypatch, budget, status, code):
    from contextlib import asynccontextmanager

    from agentmemory_mds import health

    class Reader:
        async def prepare_context(self, request):
            return ()

    @asynccontextmanager
    async def opened(settings):
        yield Reader()

    async def recall(*args):
        return {"status": "pass", "code": "canary_found"}

    monkeypatch.setattr(health, "configuration", lambda settings: ({}, {}))
    monkeypatch.setattr(health, "embedding_check", lambda config: {"status": "pass"})
    monkeypatch.setattr(health, "open_reader", opened)
    monkeypatch.setattr(health, "probe", recall)
    checks = asyncio.run(health.live_checks({"canary": {"native_id": "health"}}, budget, require_canary=True))
    repeat = next(c for c in checks if c.get("name") == "repeat_recall")
    assert (repeat["status"], repeat["code"]) == (status, code)

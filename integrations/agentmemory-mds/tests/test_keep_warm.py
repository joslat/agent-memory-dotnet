import asyncio
import json
from contextlib import asynccontextmanager
from pathlib import Path
from types import SimpleNamespace

import agentmemory_mds as adapter
import pytest
from agentmemory_mds import health


@pytest.mark.parametrize("enabled", [False, True])
def test_provider_touches_only_embedding_and_stops_on_exit(monkeypatch, enabled):
    embedding = {"model": "fixture", "endpoint": {"url": "https://fixture.test/v1/embeddings", "apiKey": "test"}}
    reader = SimpleNamespace(embedding=embedding)
    sent = []

    @asynccontextmanager
    async def opened(settings):
        yield reader

    def post(url, body=None, api_key=None, timeout=None):
        sent.append((url, body, api_key, timeout))
        if len(sent) == 1:
            raise TimeoutError("transient")
        return {}

    monkeypatch.setattr(adapter, "open_reader", opened)
    monkeypatch.setattr(health, "http_json", post)
    monkeypatch.setattr(health, "KEEP_WARM_INTERVAL", 0.01, raising=False)

    async def run():
        async with adapter.open_provider({"keep_warm": enabled}) as active:
            assert active is reader
            if enabled:
                assert len(sent) == 1
                async with asyncio.timeout(1):
                    while len(sent) < 2:
                        await asyncio.sleep(0.005)
        count = len(sent)
        await asyncio.sleep(0.04)
        assert len(sent) == count

    asyncio.run(run())
    if enabled:
        assert all(
            (url, body, key) == ("https://fixture.test/v1/embeddings", {"model": "fixture", "input": ["."]}, "test")
            and 0 < timeout <= 5
            for url, body, key, timeout in sent
        )
    else:
        assert sent == []


def test_setup_enables_keep_warm_without_a_canary_and_can_clear_it(monkeypatch, tmp_path):
    from agentmemory_mds import cli

    owners = tmp_path / "owners.json"
    owners.write_text(json.dumps({"owners": [{"tenant": "t", "issuer": "i", "subject": "s", "native_id": "a"}]}))
    monkeypatch.setenv(
        "AGENTMEMORY_CONFIG_JSON",
        json.dumps(
            {
                "profile": "read_only",
                "owner": {"mode": "per_request"},
                "embedding": {"model": "example", "endpoint": {"url": "http://localhost/v1/embeddings"}},
            }
        ),
    )
    saved = []

    def command(args):
        if "--settings" in args:
            saved.append(json.loads(Path(args[args.index("--settings") + 1]).read_text()))
        return {"prepare_timeout_ms": 400} if "doctor" in args else {}

    async def checks(settings, budget):
        return []

    monkeypatch.setattr(cli.mds, "validate_host", lambda: True)
    monkeypatch.setattr(cli, "live_checks", checks)
    monkeypatch.setattr(cli, "mds_command", command)
    args = ["setup", "--owners", str(owners), "--tenant", "t", "--auth-distribution", "sample", "--auth-entry", "auth"]
    for flags in (["--keep-warm"], [], ["--no-keep-warm"]):
        assert cli.main([*args, *flags]) == 0
    assert [s["keep_warm"] for s in saved] == [True, False, False]
    assert all(s["canary"] is None and not s["warmup"] for s in saved)

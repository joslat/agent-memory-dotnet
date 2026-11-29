"""Opt-in test against a fresh disposable Neo4j database and the released native wheel."""

import asyncio
import json
import os
import secrets
import subprocess
import sys
import time
from pathlib import Path
from types import SimpleNamespace

import pytest

pytestmark = pytest.mark.skipif(os.environ.get("MDS_TEST_DOCKER") != "1", reason="requires Docker")


def test_private_native_recall(monkeypatch):
    from agentmemory_mds import open_provider
    from agentmemory_native import MemoryClient
    from neo4j import GraphDatabase

    sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "native/gate"))
    try:
        import stubs
    finally:
        sys.path.pop(0)
    password = secrets.token_hex(16)
    env = {**os.environ, "NEO4J_AUTH": "neo4j/" + password}
    container = subprocess.check_output(
        [
            "docker",
            "run",
            "--rm",
            "-d",
            "-p",
            "127.0.0.1::7687",
            "-e",
            "NEO4J_AUTH",
            "-e",
            "NEO4J_server_memory_heap_max__size=512M",
            "neo4j:5.26",
        ],
        env=env,
        text=True,
    ).strip()
    embedder = stubs.start()
    try:
        port = subprocess.check_output(["docker", "port", container, "7687/tcp"], text=True).strip().split(":")[-1]
        store = {"uri": f"bolt://127.0.0.1:{port}", "username": "neo4j", "password": password}
        with GraphDatabase.driver(store["uri"], auth=("neo4j", password), connection_timeout=1) as db:
            for _ in range(90):
                try:
                    db.verify_connectivity()
                    break
                except Exception:
                    time.sleep(1)
            else:
                pytest.fail("Disposable Neo4j failed to become ready")
            config = {
                "schemaVersion": 1,
                "profile": "admin",
                "store": store,
                "embedding": {"dimensions": 8, "model": "gate-unit-axes"},
            }
            with MemoryClient(config) as admin:
                assert admin.schema_bootstrap()["status"] == "ok"
            with db.session() as session:
                for owner, token in [("alice", "canela"), ("bob", "lemon")]:
                    session.run(
                        "CREATE (:Fact {id:$id,owner_id:$owner,subject:'guest',predicate:'prefers',"
                        "object:$token,confidence:1.0,created_at:datetime(),embedding:$vector})",
                        id=owner,
                        owner=owner,
                        token=token,
                        vector=[0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 0.0],
                    ).consume()
                session.run("CALL db.awaitIndexes(60)").consume()
        config.update(profile="read_only", owner={"mode": "per_request"})
        config["embedding"]["endpoint"] = {"url": f"http://127.0.0.1:{embedder.server_address[1]}/axes/v1/embeddings"}
        monkeypatch.setenv("MDS_GATE_CONFIG", json.dumps(config))
        settings = {
            "config_env": "MDS_GATE_CONFIG",
            "owners": [
                {"tenant": "museum", "issuer": "issuer", "subject": who, "native_id": who} for who in ("alice", "bob")
            ],
        }

        async def check():
            async with open_provider(settings) as reader:

                async def recall(who, query):
                    request = SimpleNamespace(
                        tenant="museum",
                        owner=("museum", "issuer", who),
                        text=query,
                        session_id="session-" + who,
                        deadline=time.perf_counter() + 10,
                        max_bytes=1024,
                    )
                    return await reader.prepare_context(request)

                for who, word, forbidden in [("alice", "canela", "lemon"), ("bob", "lemon", "canela")]:
                    for query in ("café", "コーヒー"):
                        rows = await recall(who, query)
                        assert word in str(rows) and forbidden not in str(rows), rows
                assert not await recall("guest", "coffee")

        asyncio.run(check())
    finally:
        embedder.shutdown()
        embedder.server_close()
        subprocess.run(["docker", "stop", "-t", "2", container], check=True, stdout=subprocess.DEVNULL)

"""Tests for the /lessons/{id}/video streaming endpoint."""
from __future__ import annotations

import pytest


@pytest.fixture
def api_client(tmp_path, monkeypatch):
    monkeypatch.setenv("MASTERCLASS_STORAGE_BACKEND", "local")
    monkeypatch.setenv("MASTERCLASS_LOCAL_ADLS_ROOT", str(tmp_path / "adls"))
    monkeypatch.setenv("MASTERCLASS_LLM_PROVIDER", "dry-run")
    monkeypatch.setenv("MASTERCLASS_KEY_ENCRYPTION_KEY", "x" * 64)
    monkeypatch.setenv("ALLOW_SERVER_DEFAULT_KEY", "true")

    from fastapi.testclient import TestClient
    from masterclass.apps.api import main as api_main

    app = api_main.create_app()

    from masterclass.core.models import TenantContext

    def _stub_tenant():
        return TenantContext(tenant_id="u-test", user_id="u-test")

    for route in app.routes:
        deps = getattr(getattr(route, "dependant", None), "dependencies", None) or []
        for dep in deps:
            call = getattr(dep, "call", None)
            if call is not None and getattr(call, "__name__", "") == "tenant_from_header":
                app.dependency_overrides[call] = _stub_tenant

    return TestClient(app)


def _make_lesson_with_video(app_state, *, body: bytes):
    """Persist a lesson manifest pointing at a freshly-written video blob."""
    from masterclass.core.models import TenantContext
    from masterclass.core.sessions import SessionStore

    ctx = TenantContext(tenant_id="u-test", user_id="u-test")
    store: SessionStore = app_state["session_store"]
    storage = app_state["storage"]

    manifest = store.create(ctx, instrument="violin")
    video_key = store.artifact_key(manifest.session, "input/source_video")
    storage.write_bytes(video_key, body, content_type="video/mp4")
    manifest.artifacts["input/source_video"] = video_key
    store.save(manifest)
    return manifest.session.session_id


def _app_state(client):
    """Reconstruct the storage + session store from the test env so we can
    write fixture data through the same backend the running app reads from."""
    import os
    from pathlib import Path
    from masterclass.core.sessions import SessionStore
    from masterclass.storage.local import LocalObjectStorage

    root = Path(os.environ["MASTERCLASS_LOCAL_ADLS_ROOT"])
    storage = LocalObjectStorage(root)
    return {"storage": storage, "session_store": SessionStore(storage)}


def test_video_endpoint_returns_full_body_for_local_backend(api_client):
    state = _app_state(api_client)
    sid = _make_lesson_with_video(state, body=b"\x00\x01\x02fakevideo")
    r = api_client.get(f"/lessons/{sid}/video")
    assert r.status_code == 200
    assert r.headers["content-type"].startswith("video/mp4")
    assert r.content == b"\x00\x01\x02fakevideo"


def test_video_endpoint_supports_range_against_remote_style_backend(api_client, monkeypatch):
    """When the storage backend isn't LocalObjectStorage, the endpoint must
    honor HTTP Range requests by calling storage.read_range. We swap the
    backend's class away from LocalObjectStorage so the remote path runs,
    keeping the local-filesystem reads underneath."""
    state = _app_state(api_client)
    body = bytes(range(256)) * 4  # 1024 bytes, predictable
    sid = _make_lesson_with_video(state, body=body)

    # Hide the LocalObjectStorage class from the isinstance check so the
    # endpoint takes the remote/range-aware branch but still backs onto the
    # real local files written above.
    from masterclass.apps.api import main as api_main
    monkeypatch.setattr(api_main, "LocalObjectStorage", _NotALocalStorage)

    # Range request: middle chunk
    r = api_client.get(f"/lessons/{sid}/video", headers={"Range": "bytes=100-199"})
    assert r.status_code == 206
    assert r.content == body[100:200]
    assert r.headers["content-range"] == f"bytes 100-199/{len(body)}"
    assert r.headers["accept-ranges"] == "bytes"
    assert r.headers["content-length"] == "100"

    # Open-ended range: bytes=900-
    r = api_client.get(f"/lessons/{sid}/video", headers={"Range": "bytes=900-"})
    assert r.status_code == 206
    assert r.content == body[900:]
    assert r.headers["content-range"] == f"bytes 900-{len(body) - 1}/{len(body)}"

    # No Range header: full body with Accept-Ranges advertised
    r = api_client.get(f"/lessons/{sid}/video")
    assert r.status_code == 200
    assert r.content == body
    assert r.headers["accept-ranges"] == "bytes"

    # Malformed / unsatisfiable range
    r = api_client.get(f"/lessons/{sid}/video", headers={"Range": "junk"})
    assert r.status_code == 416
    r = api_client.get(f"/lessons/{sid}/video", headers={"Range": "bytes=9999-"})
    assert r.status_code == 416


def test_video_endpoint_404_when_lesson_missing(api_client):
    r = api_client.get("/lessons/does-not-exist/video")
    assert r.status_code == 404


class _NotALocalStorage:
    """Sentinel used only as an isinstance() target — never instantiated."""
    pass

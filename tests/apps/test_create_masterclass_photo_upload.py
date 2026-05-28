"""End-to-end test that POST /masterclasses accepts photo uploads
and stores a clean PDF as the reference score artifact."""
from __future__ import annotations

import io

import numpy as np
import pytest


@pytest.fixture
def api_client(tmp_path, monkeypatch):
    monkeypatch.setenv("MASTERCLASS_STORAGE_BACKEND", "local")
    monkeypatch.setenv("MASTERCLASS_LOCAL_ADLS_ROOT", str(tmp_path / "adls"))
    monkeypatch.setenv("MASTERCLASS_LLM_PROVIDER", "dry-run")
    monkeypatch.setenv("MASTERCLASS_KEY_ENCRYPTION_KEY", "x" * 64)
    monkeypatch.setenv("ALLOW_SERVER_DEFAULT_KEY", "true")
    monkeypatch.setenv("GEMINI_API_KEY", "test-fake-key")

    # The background score-prep thread will fire after upload. Stub the
    # heavy lifting so it's a no-op: tests only need to confirm the
    # upload + artifact-write half worked.
    from masterclass.engine import score_prep as sp
    monkeypatch.setattr(sp, "prepare_score", lambda **kw: None)

    from fastapi.testclient import TestClient
    from masterclass.apps.api import main as api_main
    from masterclass.core.models import TenantContext

    app = api_main.create_app()

    def _stub_tenant():
        return TenantContext(tenant_id="u-test", user_id="u-test")

    for route in app.routes:
        deps = getattr(getattr(route, "dependant", None), "dependencies", None) or []
        for dep in deps:
            call = getattr(dep, "call", None)
            if call is not None and getattr(call, "__name__", "") == "tenant_from_header":
                app.dependency_overrides[call] = _stub_tenant
    return TestClient(app)


def _synth_jpeg(width: int = 900, height: int = 1200) -> bytes:
    import cv2

    img = np.full((height, width, 3), 30, dtype=np.uint8)
    cv2.rectangle(img, (80, 60), (width - 80, height - 60), (245, 245, 240), -1)
    for y in range(200, height - 100, 80):
        cv2.line(img, (130, y), (width - 130, y), (0, 0, 0), 2)
    ok, buf = cv2.imencode(".jpg", img, [int(cv2.IMWRITE_JPEG_QUALITY), 90])
    assert ok
    return buf.tobytes()


def _read_local_artifact(local_root, key: str) -> bytes:
    from pathlib import Path
    return (Path(local_root) / key).read_bytes()


def test_create_masterclass_accepts_two_photos_and_produces_pdf(api_client, tmp_path, monkeypatch):
    page1 = _synth_jpeg()
    page2 = _synth_jpeg()
    files = [
        ("score_file", ("page-01.jpg", page1, "image/jpeg")),
        ("score_file", ("page-02.jpg", page2, "image/jpeg")),
    ]
    data = {"piece_name": "Test Piece"}

    r = api_client.post("/masterclasses", data=data, files=files)
    assert r.status_code == 200, r.text
    body = r.json()
    artifacts = body["artifacts"]
    assert "reference/score_pdf" in artifacts
    pdf_key = artifacts["reference/score_pdf"]
    assert pdf_key.endswith(".pdf")

    # The bundled PDF actually got written, is a valid PDF, has 2 pages.
    local_root = tmp_path / "adls"
    pdf_bytes = _read_local_artifact(local_root, pdf_key)
    assert pdf_bytes[:5] == b"%PDF-"

    import fitz
    with fitz.open(stream=pdf_bytes, filetype="pdf") as doc:
        assert doc.page_count == 2

    # Metadata should record this came from photos, with per-page info.
    md = body["metadata"]
    assert md["reference_score_source"] == "photos"
    assert md["reference_score_photo_count"] == 2
    assert len(md["reference_score_photo_pages_meta"]) == 2
    assert md["reference_score_filename"] == "score-from-photos.pdf"


def test_create_masterclass_rejects_pdf_plus_photo_mix(api_client):
    files = [
        ("score_file", ("score.pdf", b"%PDF-1.4 fake", "application/pdf")),
        ("score_file", ("photo.jpg", _synth_jpeg(), "image/jpeg")),
    ]
    r = api_client.post("/masterclasses", data={"piece_name": "X"}, files=files)
    assert r.status_code == 400
    assert "photos" in r.json()["detail"].lower()


def test_create_masterclass_rejects_two_pdfs(api_client):
    files = [
        ("score_file", ("a.pdf", b"%PDF-1.4 a", "application/pdf")),
        ("score_file", ("b.pdf", b"%PDF-1.4 b", "application/pdf")),
    ]
    r = api_client.post("/masterclasses", data={"piece_name": "X"}, files=files)
    assert r.status_code == 400


def test_create_masterclass_pdf_path_still_works(api_client, tmp_path):
    """Regression: the existing single-PDF upload shape must keep working
    unchanged after we widened the score_file field to a list."""
    pdf = b"%PDF-1.4\n%fake pdf for test\n%%EOF\n"
    files = [("score_file", ("score.pdf", pdf, "application/pdf"))]
    r = api_client.post("/masterclasses", data={"piece_name": "X"}, files=files)
    assert r.status_code == 200, r.text
    body = r.json()
    assert "reference/score_pdf" in body["artifacts"]
    # PDF path should NOT set the photo-source metadata.
    assert body["metadata"].get("reference_score_source") != "photos"
    pdf_key = body["artifacts"]["reference/score_pdf"]
    assert _read_local_artifact(tmp_path / "adls", pdf_key) == pdf


def test_create_masterclass_unsupported_extension_rejected(api_client):
    files = [("score_file", ("notes.txt", b"hello", "text/plain"))]
    r = api_client.post("/masterclasses", data={"piece_name": "X"}, files=files)
    assert r.status_code == 400

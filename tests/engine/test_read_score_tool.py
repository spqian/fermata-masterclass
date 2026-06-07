from __future__ import annotations

import io

from PIL import Image


def _tiny_png() -> bytes:
    buf = io.BytesIO()
    Image.new("RGB", (20, 20), "white").save(buf, format="PNG")
    return buf.getvalue()


def test_read_score_missing_score_map_returns_error(local_storage, tenant_ctx):
    from masterclass.agent_tools.read_score import read_score
    from masterclass.core.models import SessionRef

    ref = SessionRef(tenant_ctx.tenant_id, tenant_ctx.user_id, "read_score_missing")

    result = read_score(local_storage, ref, {"measure": 1})

    assert result == {"error": "score_map not available"}


def test_read_score_crops_before_api_key_check(local_storage, tenant_ctx, monkeypatch):
    from masterclass.agent_tools._common import session_key
    from masterclass.agent_tools.read_score import read_score
    from masterclass.core.models import SessionRef

    monkeypatch.delenv("GEMINI_API_KEY", raising=False)
    ref = SessionRef(tenant_ctx.tenant_id, tenant_ctx.user_id, "read_score_crop")
    score_map = {
        "key": "D major",
        "repertoire": "Tiny Test",
        "bars": [
            {
                "measure": 1,
                "midi_measure": 1,
                "page": 1,
                "system_on_page": 1,
                "bbox": {"x": 0.2, "y": 0.2, "w": 0.4, "h": 0.4},
                "system_bbox": {"x": 0.1, "y": 0.1, "w": 0.8, "h": 0.8},
                "image": "score/page-001.png",
            }
        ],
        "notes": [
            {
                "note_id": "n1",
                "measure": 1,
                "midi_measure": 1,
                "beat_in_bar": 1.0,
                "names": ["A3"],
            }
        ],
    }
    local_storage.write_json(session_key(ref, "score/score_map.json"), score_map)
    local_storage.write_bytes(session_key(ref, "score/page-001.png"), _tiny_png(), content_type="image/png")

    result = read_score(local_storage, ref, {"measure": 1})

    assert result == {"error": "GEMINI_API_KEY not set"}
    assert local_storage.exists(session_key(ref, "score/crops/measure_001.png"))


def test_candidate_lines_include_chords_and_ornaments():
    from masterclass.agent_tools.read_score import _candidate_lines

    lines = _candidate_lines(
        [
            {
                "beat_in_bar": 1.0,
                "names": ["A3", "G4", "E5"],
                "ornaments": ["trill"],
            }
        ]
    )

    assert lines == ["beat 1.0: A3+G4+E5 [trill]"]


def test_default_tool_registry_catalog_includes_read_score():
    from masterclass.agent_tools.registry import default_tool_registry

    names = [tool["name"] for tool in default_tool_registry().catalog()]

    assert "read_score" in names

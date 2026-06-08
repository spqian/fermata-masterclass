from __future__ import annotations

import io

from PIL import Image

from tests.conftest import make_masterclass_manifest, make_session_manifest


def _page_png(width: int = 200, height: int = 400) -> bytes:
    img = Image.new("RGB", (width, height), "white")
    buf = io.BytesIO()
    img.save(buf, format="PNG")
    return buf.getvalue()


def test_select_systems_for_range_includes_context():
    from masterclass.engine.score_images import select_systems_for_range

    systems = [
        {
            "system": index,
            "page": 1,
            "system_on_page": index,
            "first_measure": first,
            "last_measure": first + 1,
            "bbox": {"x": 0.1, "y": index * 0.1, "w": 0.8, "h": 0.05},
        }
        for index, first in enumerate(range(1, 12, 2), start=1)
    ]

    selected = select_systems_for_range(systems, 7, 10, context_systems=1)

    assert [(s["first_measure"], s["last_measure"]) for s in selected] == [
        (5, 6),
        (7, 8),
        (9, 10),
        (11, 12),
    ]
    assert [(s["page"], s["system_on_page"]) for s in selected] == [(1, 3), (1, 4), (1, 5), (1, 6)]


def test_build_played_range_score_images_falls_back_to_session_page(
    local_storage,
    session_store,
    masterclass_store,
    tenant_ctx,
):
    from masterclass.agent_tools._common import session_key
    from masterclass.engine.score_images import build_played_range_score_images

    masterclass = make_masterclass_manifest(
        local_storage,
        masterclass_store,
        tenant_ctx,
        artifacts={},
    )
    manifest = make_session_manifest(
        local_storage,
        session_store,
        tenant_ctx,
        artifacts={},
        metadata={
            "masterclass_id": masterclass.masterclass.masterclass_id,
            "first_measure": 7,
            "last_measure": 10,
        },
    )
    local_storage.write_bytes(
        session_key(manifest.session, "score/page-001.png"),
        _page_png(),
        content_type="image/png",
    )
    systems = [
        {
            "system": index,
            "page": 1,
            "system_on_page": index,
            "first_measure": first,
            "last_measure": first + 1,
            "bbox": {"x": 0.1, "y": 0.08 + (index - 1) * 0.12, "w": 0.8, "h": 0.06},
            "image": "score/page-001.png",
        }
        for index, first in enumerate(range(1, 12, 2), start=1)
    ]

    images = build_played_range_score_images(
        storage=local_storage,
        manifest=manifest,
        score_map={"systems": systems},
    )

    assert images
    label, png_bytes = images[0]
    assert label == "Score — measures 7-10 (page 1)"
    with Image.open(io.BytesIO(png_bytes)) as img:
        assert img.width > 0
        assert img.height > 0
        assert img.height < 400


def test_default_tool_registry_catalog_excludes_read_score():
    from masterclass.agent_tools.registry import default_tool_registry

    names = [tool["name"] for tool in default_tool_registry().catalog()]

    assert "read_score" not in names

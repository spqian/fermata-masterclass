"""Score image helpers for lesson-scoped played ranges."""
from __future__ import annotations

import io
from collections import defaultdict
from typing import Any

from PIL import Image

from masterclass.agent_tools._common import session_key
from masterclass.core.masterclasses import MasterclassStore
from masterclass.core.models import MasterclassManifest, SessionManifest, TenantContext
from masterclass.core.played_range import derive_played_range
from masterclass.engine.score_crops import crop_region
from masterclass.engine.score_prep import rasterize_pdf_pages
from masterclass.storage.base import ObjectStorage


def select_systems_for_range(
    systems: list[dict],
    first_measure: int,
    last_measure: int,
    *,
    context_systems: int = 1,
) -> list[dict]:
    """Return systems intersecting [first,last], plus neighboring context systems."""

    if not systems or last_measure < first_measure:
        return []
    ordered = sorted(systems, key=_system_sort_key)
    matching: list[int] = []
    for index, system in enumerate(ordered):
        first = _as_int(system.get("first_measure"))
        last = _as_int(system.get("last_measure"))
        if first is None or last is None:
            continue
        if first <= last_measure and last >= first_measure:
            matching.append(index)
    if not matching:
        return []

    context = max(0, int(context_systems))
    start = max(0, min(matching) - context)
    end = min(len(ordered), max(matching) + context + 1)
    return ordered[start:end]


def build_played_range_score_images(
    *,
    storage,
    manifest,
    score_map: dict,
    dpi: int = 300,
    context_systems: int = 1,
    max_long_edge: int = 2400,
    max_images: int = 4,
) -> list[tuple[str, bytes]]:
    """Build page-band PNGs for the lesson's played measure range plus context."""

    systems = score_map.get("systems") if isinstance(score_map, dict) else None
    if not isinstance(systems, list) or not systems:
        return []

    masterclass_store = MasterclassStore(storage)
    masterclass = _load_masterclass(masterclass_store, manifest)
    played_range = derive_played_range(manifest, masterclass)
    selected = select_systems_for_range(
        systems,
        played_range.first_measure,
        played_range.last_measure,
        context_systems=context_systems,
    )
    if not selected:
        return []

    pdf_bytes = _find_score_pdf(storage, masterclass) if masterclass is not None else None
    systems_by_page: dict[int, list[dict]] = defaultdict(list)
    for system in selected:
        page = _as_int(system.get("page"))
        if page is not None and page > 0:
            systems_by_page[page].append(system)

    images: list[tuple[str, bytes]] = []
    for page in sorted(systems_by_page):
        if len(images) >= max(0, int(max_images)):
            break
        page_png = _page_png_for_page(
            storage=storage,
            masterclass_store=masterclass_store,
            masterclass=masterclass,
            manifest=manifest,
            page=page,
            page_systems=systems_by_page[page],
            pdf_bytes=pdf_bytes,
            dpi=dpi,
        )
        if not page_png:
            continue
        band = _full_width_band(systems_by_page[page])
        if band is None:
            continue
        try:
            cropped = crop_region(page_png, band, pad_frac=0.0)
            cropped = _downscale_png(cropped, max_long_edge=max_long_edge)
        except Exception:
            continue
        label = f"Score — measures {played_range.first_measure}-{played_range.last_measure} (page {page})"
        images.append((label, cropped))
    return images


def _load_masterclass(
    masterclass_store: MasterclassStore,
    manifest: SessionManifest,
) -> MasterclassManifest | None:
    masterclass_id = str((manifest.metadata or {}).get("masterclass_id") or "").strip()
    if not masterclass_id:
        return None
    ctx = TenantContext(manifest.session.tenant_id, manifest.session.user_id)
    try:
        return masterclass_store.load_by_id(ctx, masterclass_id)
    except Exception:
        return None


def _find_score_pdf(storage: ObjectStorage, masterclass: MasterclassManifest | None) -> bytes | None:
    if masterclass is None:
        return None
    candidates: list[str] = []
    direct = masterclass.artifacts.get("reference/score_pdf")
    if direct:
        candidates.append(str(direct))
    for rel, key in masterclass.artifacts.items():
        rel_low = str(rel).lower()
        key_str = str(key)
        if rel_low.endswith(".pdf") or rel_low.startswith("reference/score/") and key_str.lower().endswith(".pdf"):
            candidates.append(key_str)
    seen: set[str] = set()
    for key in candidates:
        if key in seen:
            continue
        seen.add(key)
        try:
            if storage.exists(key):
                return storage.read_bytes(key)
        except Exception:
            continue
    return None


def _page_png_for_page(
    *,
    storage: ObjectStorage,
    masterclass_store: MasterclassStore,
    masterclass: MasterclassManifest | None,
    manifest: SessionManifest,
    page: int,
    page_systems: list[dict],
    pdf_bytes: bytes | None,
    dpi: int,
) -> bytes | None:
    if pdf_bytes is not None and masterclass is not None:
        rendered = _rendered_pdf_page(
            storage=storage,
            masterclass_store=masterclass_store,
            masterclass=masterclass,
            pdf_bytes=pdf_bytes,
            page=page,
            dpi=dpi,
        )
        if rendered is not None:
            return rendered
    return _fallback_session_page(storage, manifest, page_systems)


def _rendered_pdf_page(
    *,
    storage: ObjectStorage,
    masterclass_store: MasterclassStore,
    masterclass: MasterclassManifest,
    pdf_bytes: bytes,
    page: int,
    dpi: int,
) -> bytes | None:
    cache_key = masterclass_store.artifact_key(
        masterclass.masterclass,
        f"reference/score_render_{int(dpi)}/page-{page:03d}.png",
    )
    try:
        if storage.exists(cache_key):
            return storage.read_bytes(cache_key)
        rendered_pages = rasterize_pdf_pages(pdf_bytes, dpi=int(dpi), max_pages=page)
        if len(rendered_pages) < page:
            return None
        page_png = rendered_pages[page - 1]
        storage.write_bytes(cache_key, page_png, content_type="image/png")
        return page_png
    except Exception:
        return None


def _fallback_session_page(
    storage: ObjectStorage,
    manifest: SessionManifest,
    page_systems: list[dict],
) -> bytes | None:
    candidates: list[str] = []
    for system in page_systems:
        image = system.get("image")
        if image:
            candidates.append(str(image))
    page = _as_int(page_systems[0].get("page")) if page_systems else None
    if page is not None:
        candidates.append(f"score/page-{page:03d}.png")

    seen: set[str] = set()
    for rel in candidates:
        if rel in seen:
            continue
        seen.add(rel)
        keys = [rel]
        if not rel.startswith("tenant/"):
            artifact_key = (manifest.artifacts or {}).get(rel)
            if artifact_key:
                keys.append(str(artifact_key))
            keys.append(session_key(manifest.session, rel))
        for key in keys:
            try:
                if storage.exists(key):
                    return storage.read_bytes(key)
            except Exception:
                continue
    return None


def _full_width_band(page_systems: list[dict]) -> dict[str, float] | None:
    y_min = 1.0
    y_max = 0.0
    found = False
    for system in page_systems:
        bbox = _bbox(system.get("bbox"))
        if bbox is None:
            continue
        y = bbox["y"]
        h = bbox["h"]
        y_min = min(y_min, y)
        y_max = max(y_max, y + h)
        found = True
    if not found:
        return None
    pad = 0.015
    top = _clamp(y_min - pad)
    bottom = _clamp(y_max + pad)
    if bottom <= top:
        return None
    return {"x": 0.0, "y": top, "w": 1.0, "h": bottom - top}


def _downscale_png(png_bytes: bytes, *, max_long_edge: int) -> bytes:
    limit = max(1, int(max_long_edge))
    with Image.open(io.BytesIO(png_bytes)) as img:
        if max(img.size) <= limit:
            return png_bytes
        img = img.copy()
        img.thumbnail((limit, limit))
        out = io.BytesIO()
        img.save(out, format="PNG")
        return out.getvalue()


def _bbox(value: Any) -> dict[str, float] | None:
    if not isinstance(value, dict):
        return None
    try:
        x = float(value["x"])
        y = float(value["y"])
        w = float(value["w"])
        h = float(value["h"])
    except (KeyError, TypeError, ValueError):
        return None
    if w <= 0.0 or h <= 0.0:
        return None
    return {"x": _clamp(x), "y": _clamp(y), "w": _clamp(w), "h": _clamp(h)}


def _system_sort_key(system: dict) -> tuple[int, int, int]:
    return (
        _as_int(system.get("page"), default=0) or 0,
        _as_int(system.get("system_on_page"), system.get("system_index"), default=0) or 0,
        _as_int(system.get("system"), default=0) or 0,
    )


def _as_int(*values: Any, default: int | None = None) -> int | None:
    for value in values:
        if value is None:
            continue
        try:
            return int(value)
        except (TypeError, ValueError):
            continue
    return default


def _clamp(value: float) -> float:
    return max(0.0, min(1.0, float(value)))

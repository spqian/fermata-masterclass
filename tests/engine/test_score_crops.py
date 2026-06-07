from __future__ import annotations

import io

import pytest
from PIL import Image

from masterclass.engine.score_crops import crop_region


def _png(width: int = 200, height: int = 100) -> bytes:
    buf = io.BytesIO()
    Image.new("RGB", (width, height), "white").save(buf, format="PNG")
    return buf.getvalue()


def test_crop_region_returns_png_with_expected_size():
    cropped = crop_region(_png(), {"x": 0.25, "y": 0.0, "w": 0.5, "h": 1.0})

    with Image.open(io.BytesIO(cropped)) as img:
        assert img.size == (100, 100)


def test_crop_region_rejects_zero_width_bbox():
    with pytest.raises(ValueError):
        crop_region(_png(), {"x": 0, "y": 0, "w": 0, "h": 0})

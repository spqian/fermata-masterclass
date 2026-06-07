from __future__ import annotations

import os
from typing import Any

from masterclass.core.models import SessionRef
from masterclass.engine.score_crops import crop_measure
from masterclass.storage.base import ObjectStorage
from ._common import read_json, session_key

READ_SCORE_SCHEMA = {
    "type": "object",
    "properties": {
        "measure": {"type": "integer", "description": "Measure number to verify in the printed score"},
        "question": {"type": "string", "description": "Optional extra score-reading question"},
        "model": {"type": "string"},
    },
    "required": ["measure"],
}
DESCRIPTION = (
    "GROUND TRUTH SCORE: crop the printed score image at a given measure and read it with vision to VERIFY exact pitches, "
    "accidentals (sharps/flats), and ornaments. Call this BEFORE asserting any specific note, accidental, or ornament for a measure "
    "— the note inventory is an automated OMR transcription that errs on accidentals and ornaments; the image is authoritative. "
    "args: {measure, question?, model?}"
)


def _coerce_measure(value: Any) -> int | None:
    try:
        return int(value)
    except (TypeError, ValueError):
        return None


def _matches_measure(row: dict[str, Any], measure: int) -> bool:
    return _coerce_measure(row.get("measure")) == measure or _coerce_measure(row.get("midi_measure")) == measure


def _format_beat(value: Any) -> str:
    try:
        text = f"{float(value):.3f}".rstrip("0").rstrip(".")
        return f"{text}.0" if "." not in text else text
    except (TypeError, ValueError):
        return str(value if value is not None else "?")


def _note_names(note: dict[str, Any]) -> list[str]:
    names = note.get("names") or note.get("note_names")
    if isinstance(names, list):
        return [str(name) for name in names]
    if isinstance(names, str):
        return [names]
    pitch = note.get("pitch_midi", note.get("midi_pitch"))
    if isinstance(pitch, list):
        return [f"MIDI{p}" for p in pitch]
    if pitch is not None:
        return [f"MIDI{pitch}"]
    return ["?"]


def _candidate_lines(notes_in_measure: list[dict[str, Any]]) -> list[str]:
    lines: list[str] = []
    for note in sorted(notes_in_measure, key=lambda row: float(row.get("beat_in_bar", row.get("beat", 0.0)) or 0.0)):
        beat = _format_beat(note.get("beat_in_bar", note.get("beat")))
        names = "+".join(_note_names(note))
        tags: list[str] = []
        for key in ("ornaments", "articulations"):
            raw = note.get(key)
            if isinstance(raw, list):
                tags.extend(str(item) for item in raw if item)
            elif raw:
                tags.append(str(raw))
        if note.get("tied"):
            tags.append(f"tied {note['tied']}")
        suffix = f" [{', '.join(tags)}]" if tags else ""
        lines.append(f"beat {beat}: {names}{suffix}")
    return lines


def read_score(storage: ObjectStorage, session: SessionRef, args: dict[str, Any]) -> dict[str, Any]:
    measure = _coerce_measure(args.get("measure"))
    if measure is None:
        return {"error": "measure is required"}

    score_map = read_json(storage, session, "score/score_map.json", None)
    if not isinstance(score_map, dict):
        return {"error": "score_map not available"}

    bars = [bar for bar in score_map.get("bars", []) if isinstance(bar, dict) and _matches_measure(bar, measure)]
    if not bars:
        return {"error": f"measure {measure} not found in score map"}
    bar = bars[0]

    notes_in_measure = [
        note for note in score_map.get("notes", [])
        if isinstance(note, dict) and _matches_measure(note, measure)
    ]
    candidate_lines = _candidate_lines(notes_in_measure)

    page_rel = bar.get("image")
    page_key = session_key(session, str(page_rel))
    if not page_rel or not storage.exists(page_key):
        return {"error": f"score page image missing: {page_rel}"}
    page_png = storage.read_bytes(page_key)

    crop_rel = f"score/crops/measure_{measure:03d}.png"
    crop_key = session_key(session, crop_rel)
    if storage.exists(crop_key):
        crop_png = storage.read_bytes(crop_key)
    else:
        try:
            crop_png = crop_measure(page_png, bar, pad_frac=0.06)
        except Exception as exc:
            return {"error": f"score crop failed: {type(exc).__name__}: {exc}"}
        storage.write_bytes(crop_key, crop_png, content_type="image/png")

    api_key = os.environ.get("GEMINI_API_KEY", "").strip()
    if not api_key:
        return {"error": "GEMINI_API_KEY not set"}

    try:
        from google import genai
        from google.genai import types
    except ImportError as exc:
        return {"error": f"google-genai not installed: {exc}"}

    model_name = (
        args.get("model")
        or os.environ.get("GEMINI_VISION_MODEL")
        or os.environ.get("GEMINI_MODEL")
        or "gemini-2.5-pro"
    )
    key = score_map.get("key") or "unknown"
    repertoire = score_map.get("repertoire") or "this piece"
    extra_question = str(args.get("question") or "").strip()
    extra_question_text = f"\n\nAdditional question: {extra_question}" if extra_question else ""
    candidate_text = "\n".join(candidate_lines) if candidate_lines else "No OMR candidate notes were found for this measure."
    prompt = (
        "You are verifying an optical music recognition (OMR) reading against the actual printed score. "
        f"This is an image crop of measure {measure} of {repertoire} (key signature: {key}). "
        "Our automated OMR transcribed this measure as:\n"
        f"{candidate_text}\n"
        "Read the image CAREFULLY and verify every note. For each beat, confirm or CORRECT the exact pitch with octave "
        "and accidental (natural/sharp/flat), and state any ornament (trill, mordent, turn) and which note carries it. "
        "Pay special attention to accidentals and to whether the key signature alters a note. If the OMR is correct, "
        "say so explicitly; otherwise list each correction as 'OMR said X, the score shows Y'."
        f"{extra_question_text}"
    )
    parts = [types.Part.from_bytes(data=crop_png, mime_type="image/png"), prompt]
    try:
        client = genai.Client(api_key=api_key)
    except Exception as exc:
        return {"error": f"genai client init failed: {type(exc).__name__}: {exc}"}
    last_error: Exception | None = None
    for _attempt in range(2):
        try:
            client = genai.Client(api_key=api_key)
            response = client.models.generate_content(model=model_name, contents=parts)
            break
        except Exception as exc:
            last_error = exc
            msg = str(exc).lower()
            if "client has been closed" in msg or "client is closed" in msg:
                continue
            return {"error": f"gemini call failed: {type(exc).__name__}: {exc}"}
    else:
        return {"error": f"gemini call failed after retries: {type(last_error).__name__}: {last_error}"}

    return {
        "measure": measure,
        "key": key,
        "omr_candidate": candidate_lines,
        "answer": (response.text or "").strip(),
        "crop_path": crop_rel,
        "model": model_name,
    }

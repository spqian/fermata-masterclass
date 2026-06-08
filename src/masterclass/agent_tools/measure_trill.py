from __future__ import annotations

import re
from typing import Any

from masterclass.core.models import SessionRef
from masterclass.storage.base import ObjectStorage
from ._common import load_audio

MEASURE_TRILL_SCHEMA = {
    "type": "object",
    "properties": {
        "start_sec": {"type": "number", "description": "window start time in performed audio seconds"},
        "end_sec": {"type": "number", "description": "window end time in performed audio seconds"},
        "expected_note": {
            "type": "string",
            "description": "the note the score shows the trill on (e.g. 'Bb4'); the tool verifies the measured oscillation is actually on this pitch",
        },
    },
    "required": ["start_sec", "end_sec"],
}
DESCRIPTION = (
    "Inspect a window for a TRILL: identifies the actual alternating pitches and distinguishes a genuine "
    "two-pitch trill from a fast scalar run or a sustained note (a fast run oscillates too but is NOT a trill). "
    "Returns the detected pitch levels by name, principal/auxiliary notes, rate, evenness, and whether the window "
    "is a trill. Pass expected_note (read from the SCORE IMAGE) to verify the trill is on the pitch you think; a "
    "nonzero rate alone does NOT prove a notated trill exists. args: {start_sec, end_sec, expected_note?}"
)

_HOP = 512


def _coerce_midi(value: Any) -> int | None:
    if isinstance(value, (int, float)):
        return int(round(value))
    if isinstance(value, str):
        s = value.strip()
        if not s:
            return None
        if s.lstrip("-").isdigit():
            return int(s)
        m = re.match(r"^([A-Ga-g])([#b]?)(-?\d+)$", s)
        if not m:
            return None
        letter, accidental, octv = m.group(1).upper(), m.group(2), int(m.group(3))
        base = {"C": 0, "D": 2, "E": 4, "F": 5, "G": 7, "A": 9, "B": 11}[letter]
        if accidental == "#":
            base += 1
        elif accidental == "b":
            base -= 1
        return base + (octv + 1) * 12
    return None


def _midi_name_ascii(midi: int) -> str:
    names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"]
    return f"{names[int(midi) % 12]}{int(midi) // 12 - 1}"


def measure_trill(storage: ObjectStorage, session: SessionRef, args: dict[str, Any]) -> dict[str, Any]:
    import librosa
    import numpy as np

    start = float(args["start_sec"]); end = float(args["end_sec"])
    if end <= start or end - start > 5.0:
        return {"error": "window must be 0.1-5.0s"}
    expected_midi = _coerce_midi(args.get("expected_note")) if args.get("expected_note") is not None else None

    y, sr = load_audio(storage, session); seg = y[int(start * sr):int(end * sr)]
    if len(seg) < sr // 10:
        return {"error": "segment too short"}
    f0, _, _ = librosa.pyin(seg, sr=sr, fmin=float(librosa.note_to_hz("G3")), fmax=float(librosa.note_to_hz("E7")), frame_length=2048)
    f0_voiced = f0[~np.isnan(f0)]
    if len(f0_voiced) < 20:
        return {"verdict": "no trill detected", "is_trill": False, "reason": "insufficient voiced frames (no clear sustained pitch)"}

    midi = librosa.hz_to_midi(f0_voiced)
    frame_dt = _HOP / sr

    # --- pitch-level occupancy: which semitones is the signal actually sitting on? ---
    semis = np.round(midi).astype(int)
    levels, counts = np.unique(semis, return_counts=True)
    order = np.argsort(counts)[::-1]
    levels = levels[order]; counts = counts[order]
    total = float(counts.sum())
    fracs = counts / total
    pitch_levels = [
        {"note": _midi_name_ascii(int(lv)), "midi": int(lv), "fraction": round(float(fr), 2)}
        for lv, fr in zip(levels, fracs)
        if fr >= 0.08
    ]
    n_significant = int(np.sum(fracs >= 0.10))
    top2_frac = float(fracs[0] + (fracs[1] if len(fracs) > 1 else 0.0))
    interval = abs(int(levels[0]) - int(levels[1])) if len(levels) > 1 else 0

    # --- shape: oscillation (back-and-forth) vs scalar sweep (monotonic) ---
    span_semi = float(np.percentile(midi, 95) - np.percentile(midi, 5))
    q = max(3, len(midi) // 4)
    run_delta = abs(float(np.median(midi[-q:]) - np.median(midi[:q])))  # net pitch travel: large => sweep

    cents = 1200.0 * np.log2(f0_voiced / np.median(f0_voiced)); cents -= np.mean(cents)
    swing = float(np.percentile(cents, 90) - np.percentile(cents, 10))
    ac = np.correlate(cents, cents, mode="full")[len(cents) - 1:]; ac = ac / (ac[0] + 1e-9)
    lo_lag = int(1.0 / 14.0 / frame_dt); hi_lag = min(int(1.0 / 4.0 / frame_dt), len(ac) - 1)
    rate_hz = 0.0; peak_strength = 0.0
    if hi_lag > lo_lag:
        peak_lag = lo_lag + int(np.argmax(ac[lo_lag:hi_lag])); peak_strength = float(ac[peak_lag])
        rate_hz = 1.0 / (peak_lag * frame_dt) if peak_lag > 0 else 0.0
    zc = np.where(np.diff(np.sign(cents)) != 0)[0]
    evenness = 0.0
    if len(zc) >= 4:
        intervals = np.diff(zc).astype(float); evenness = 1.0 - min(1.0, float(np.std(intervals) / (np.mean(intervals) + 1e-9)))

    # --- classify ---
    is_two_pitch = (interval in (1, 2)) and top2_frac >= 0.60 and run_delta < 1.5
    is_scalar_run = (run_delta >= 2.0) or (n_significant >= 4) or (span_semi > 3.0)
    is_sustained = span_semi < 0.6

    result: dict[str, Any] = {
        "window_sec": [start, end],
        "rate_hz": round(rate_hz, 2),
        "alternation_depth_cents": round(swing, 1),
        "evenness": round(evenness, 2),
        "ac_peak_strength": round(peak_strength, 2),
        "pitch_levels": pitch_levels,
        "span_semitones": round(span_semi, 2),
    }

    if is_sustained:
        result["is_trill"] = False
        result["is_scalar_run"] = False
        result["verdict"] = "sustained / single pitch - no trill"
        result["principal_note"] = _midi_name_ascii(int(levels[0]))
    elif is_two_pitch and peak_strength >= 0.15 and not is_scalar_run:
        lo, hi = sorted([int(levels[0]), int(levels[1])])
        principal, auxiliary = _midi_name_ascii(lo), _midi_name_ascii(hi)
        result["is_trill"] = True
        result["is_scalar_run"] = False
        result["principal_note"] = principal
        result["auxiliary_note"] = auxiliary
        result["interval_semitones"] = interval
        if rate_hz < 5.0:
            quality = "slow trill (may sound deliberate or laboured)"
        elif rate_hz > 11.0:
            quality = "very fast trill"
        elif evenness > 0.7:
            quality = "regular trill"
        else:
            quality = "trill present but uneven"
        result["verdict"] = f"trill on {principal}<->{auxiliary}: {quality}"
    elif is_scalar_run:
        frm = _midi_name_ascii(int(round(float(np.median(midi[:q])))))
        to = _midi_name_ascii(int(round(float(np.median(midi[-q:])))))
        result["is_trill"] = False
        result["is_scalar_run"] = True
        result["run_from"] = frm
        result["run_to"] = to
        result["verdict"] = (
            f"scalar/melodic passage ({frm} -> {to}, ~{n_significant} pitches) - NOT a trill; "
            "a fast run oscillates in pitch but is not an ornament"
        )
    else:
        result["is_trill"] = False
        result["is_scalar_run"] = False
        result["verdict"] = "oscillation present but not a clean two-pitch trill - inspect pitch_levels before claiming a trill"

    if expected_midi is not None:
        expected_name = str(args.get("expected_note")).strip()
        detected_midis = [int(lv) for lv in levels[:3]]
        matches = expected_midi in detected_midis
        result["expected_note"] = expected_name
        result["matches_expected"] = bool(matches and result.get("is_trill", False))
        if not result.get("is_trill", False):
            result["expected_note_note"] = (
                f"No trill detected here, so the notated trill on {expected_name} was NOT confirmed in this window. "
                "Check you have the right window, or that the score image really shows a trill on this note."
            )
        elif not matches:
            detected = ", ".join(_midi_name_ascii(m) for m in detected_midis)
            result["expected_note_note"] = (
                f"Trill detected, but on {result.get('principal_note')}<->{result.get('auxiliary_note')} "
                f"(detected pitches: {detected}), NOT on the expected {expected_name}. Do not claim a trill on "
                f"{expected_name}; re-read the score image to find the note the 'tr' actually sits on."
            )

    return result

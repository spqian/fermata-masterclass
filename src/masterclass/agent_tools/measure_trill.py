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
            "description": "the note you believe the trill is on (e.g. 'Bb4'); the tool verifies the measured oscillation is actually on this pitch",
        },
    },
    "required": ["start_sec", "end_sec"],
}
DESCRIPTION = (
    "Inspect a window for a TRILL: identifies the actual alternating pitches and distinguishes a genuine "
    "two-pitch trill from a fast scalar run or a sustained note (a fast run oscillates too but is NOT a trill). "
    "If the requested window is not a trill, it also SCANS NEARBY and reports any real trill found close by "
    "(so you don't mistake a mis-windowed run for an omitted ornament). Returns detected pitch levels, "
    "principal/auxiliary notes, rate, evenness, is_trill/is_scalar_run, and optional nearby_trill. Pass "
    "expected_note to verify the trill is on the pitch you think. args: {start_sec, end_sec, expected_note?}"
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


def _classify(f0_slice: Any, frame_dt: float) -> dict[str, Any] | None:
    """Classify a slice of the (NaN-containing) f0 track as trill / run / sustained.

    Returns None if there are too few voiced frames to judge.
    """
    import numpy as np

    f0_voiced = f0_slice[~np.isnan(f0_slice)]
    if len(f0_voiced) < 20:
        return None
    import librosa

    midi = librosa.hz_to_midi(f0_voiced)

    semis = np.round(midi).astype(int)
    levels, counts = np.unique(semis, return_counts=True)
    order = np.argsort(counts)[::-1]
    levels = levels[order]; counts = counts[order]
    fracs = counts / float(counts.sum())
    pitch_levels = [
        {"note": _midi_name_ascii(int(lv)), "midi": int(lv), "fraction": round(float(fr), 2)}
        for lv, fr in zip(levels, fracs)
        if fr >= 0.08
    ]
    n_significant = int(np.sum(fracs >= 0.10))
    top2_frac = float(fracs[0] + (fracs[1] if len(fracs) > 1 else 0.0))
    interval = abs(int(levels[0]) - int(levels[1])) if len(levels) > 1 else 0

    span_semi = float(np.percentile(midi, 95) - np.percentile(midi, 5))
    q = max(3, len(midi) // 4)
    run_delta = abs(float(np.median(midi[-q:]) - np.median(midi[:q])))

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

    is_two_pitch = (interval in (1, 2)) and top2_frac >= 0.60 and run_delta < 1.5
    is_scalar_run = (run_delta >= 2.0) or (n_significant >= 4) or (span_semi > 3.0)
    is_sustained = span_semi < 0.6

    info: dict[str, Any] = {
        "rate_hz": round(rate_hz, 2),
        "alternation_depth_cents": round(swing, 1),
        "evenness": round(evenness, 2),
        "ac_peak_strength": round(peak_strength, 2),
        "pitch_levels": pitch_levels,
        "span_semitones": round(span_semi, 2),
        "_levels": [int(x) for x in levels[:3]],
        "is_trill": False,
        "is_scalar_run": False,
    }

    if is_sustained:
        info["verdict"] = "sustained / single pitch - no trill"
        info["principal_note"] = _midi_name_ascii(int(levels[0]))
    elif is_two_pitch and peak_strength >= 0.15 and not is_scalar_run:
        lo, hi = sorted([int(levels[0]), int(levels[1])])
        info["is_trill"] = True
        info["principal_note"] = _midi_name_ascii(lo)
        info["auxiliary_note"] = _midi_name_ascii(hi)
        info["interval_semitones"] = interval
        if rate_hz < 5.0:
            quality = "slow trill (may sound deliberate or laboured)"
        elif rate_hz > 11.0:
            quality = "very fast trill"
        elif evenness > 0.7:
            quality = "regular trill"
        else:
            quality = "trill present but uneven"
        info["verdict"] = f"trill on {info['principal_note']}<->{info['auxiliary_note']}: {quality}"
    elif is_scalar_run:
        info["is_scalar_run"] = True
        frm = _midi_name_ascii(int(round(float(np.median(midi[:q])))))
        to = _midi_name_ascii(int(round(float(np.median(midi[-q:])))))
        info["run_from"] = frm; info["run_to"] = to
        info["verdict"] = (
            f"scalar/melodic passage ({frm} -> {to}, ~{n_significant} pitches) - NOT a trill; "
            "a fast run oscillates in pitch but is not an ornament"
        )
    else:
        info["verdict"] = "oscillation present but not a clean two-pitch trill - inspect pitch_levels before claiming a trill"
    return info


def measure_trill(storage: ObjectStorage, session: SessionRef, args: dict[str, Any]) -> dict[str, Any]:
    import librosa
    import numpy as np

    start = float(args["start_sec"]); end = float(args["end_sec"])
    if end <= start or end - start > 5.0:
        return {"error": "window must be 0.1-5.0s"}
    expected_midi = _coerce_midi(args.get("expected_note")) if args.get("expected_note") is not None else None

    y, sr = load_audio(storage, session)
    dur = len(y) / sr
    frame_dt = _HOP / sr

    # Analyse a neighborhood around the requested window so we can spot a real
    # trill that the caller mis-windowed (the run just before / after it).
    pad = 1.5
    n_start = max(0.0, start - pad)
    n_end = min(dur, end + pad)
    neigh = y[int(n_start * sr):int(n_end * sr)]
    if len(neigh) < sr // 10:
        return {"error": "segment too short"}
    f0_full, _, _ = librosa.pyin(
        neigh, sr=sr,
        fmin=float(librosa.note_to_hz("G3")), fmax=float(librosa.note_to_hz("E7")),
        frame_length=2048,
    )

    def frames_for(a: float, b: float) -> Any:
        i0 = int(max(0.0, a - n_start) / frame_dt)
        i1 = int(max(0.0, b - n_start) / frame_dt)
        return f0_full[i0:i1]

    main = _classify(frames_for(start, end), frame_dt)
    if main is None:
        return {"verdict": "no trill detected", "is_trill": False, "window_sec": [start, end],
                "reason": "insufficient voiced frames (no clear sustained pitch)"}

    result: dict[str, Any] = {"window_sec": [start, end]}
    levels = main.pop("_levels", [])
    result.update(main)

    # If this window isn't a clean trill, scan the neighborhood for a real one.
    if not result.get("is_trill"):
        win = 1.2; hop = 0.4
        best = None; best_at = None
        t = n_start
        while t + win <= n_end + 1e-6:
            cand = _classify(frames_for(t, t + win), frame_dt)
            if cand and cand.get("is_trill"):
                if best is None or cand["ac_peak_strength"] > best["ac_peak_strength"]:
                    best = cand; best_at = (round(t, 2), round(t + win, 2))
            t += hop
        if best is not None and best_at is not None:
            result["nearby_trill"] = {
                "window_sec": list(best_at),
                "principal_note": best.get("principal_note"),
                "auxiliary_note": best.get("auxiliary_note"),
                "rate_hz": best.get("rate_hz"),
                "verdict": best.get("verdict"),
            }
            result["nearby_trill_note"] = (
                f"No trill in the requested window, but a REAL trill was detected nearby at "
                f"{best_at[0]}-{best_at[1]}s on {best.get('principal_note')}<->{best.get('auxiliary_note')}. "
                "The student likely PLAYED the ornament there - do NOT call it omitted; re-window on that span "
                "(and put the comment on that note, where a trill makes musical sense)."
            )

    if expected_midi is not None:
        expected_name = str(args.get("expected_note")).strip()
        matches = expected_midi in levels
        result["expected_note"] = expected_name
        result["matches_expected"] = bool(matches and result.get("is_trill", False))
        if not result.get("is_trill", False):
            base = (
                f"No trill detected in this window for the expected {expected_name}. "
            )
            if "nearby_trill" in result:
                base += "A real trill was found nearby (see nearby_trill) - the ornament was likely played there, not omitted."
            else:
                base += (
                    "Before claiming an omission, make sure a trill makes musical sense on this note and scan the "
                    "whole gesture; a single no-trill window is not proof the student skipped an ornament."
                )
            result["expected_note_note"] = base
        elif not matches:
            detected = ", ".join(_midi_name_ascii(m) for m in levels)
            result["expected_note_note"] = (
                f"Trill detected, but on {result.get('principal_note')}<->{result.get('auxiliary_note')} "
                f"(detected pitches: {detected}), NOT on the expected {expected_name}. Re-locate the trill to the "
                "pitch it actually sounds on."
            )

    return result

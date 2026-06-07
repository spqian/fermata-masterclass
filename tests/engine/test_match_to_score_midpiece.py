"""Regression: mid-piece lessons must anchor to the start of the recording.

A lesson played from m.9 scopes the score notes to m.9-15, but those notes keep
their ABSOLUTE score_time within the movement (m.9 at ~16s of a 30s span). The
matcher used to seed tempo as last_perf/last_score with a zero offset, which
expected m.9 partway INTO the recording (16/30 * 100s ~= 54s) and anchored the
whole passage dozens of seconds late, leaving the real opening unmatched.

The fix seeds tempo from the SPANS and anchors the first score note onto the
first performed note. These tests pin that behaviour.
"""
from __future__ import annotations

from masterclass.engine.audio_truth import match_to_score


def _score_abs(pitches: list[int], *, first_time: float, step: float) -> list[dict]:
    """Score notes whose score_time starts at a non-zero absolute time."""
    return [
        {
            "score_time_sec": round(first_time + i * step, 3),
            "midi_pitch": pitch,
            "staff_index": 0,
            "track_name": "part0_voice1_staff0",
            "duration_sec": step,
            "measure": 9 + i,
        }
        for i, pitch in enumerate(pitches)
    ]


def _perf_from_zero(pitches: list[int], *, step: float) -> list[dict]:
    return [
        {
            "state_idx": i,
            "pitches_midi": [pitch],
            "names": [],
            "performed_time_sec": round(i * step, 3),
            "dwell_sec": 0.4,
            "amplitude": 0.8,
            "confidence": "high",
        }
        for i, pitch in enumerate(pitches)
    ]


def test_midpiece_score_anchors_to_recording_start():
    pitches = [60, 62, 64, 65, 67, 69, 71, 72]
    # Score notes carry absolute times 16..30 (as if scoped to m.9-15 of a piece
    # whose m.1 is at score_time 0). Performance plays them from t=0, 3x slower.
    score = _score_abs(pitches, first_time=16.0, step=2.0)
    perf = _perf_from_zero(pitches, step=6.0)  # 0, 6, ... 42

    matched = [r for r in match_to_score(perf, score) if r.get("matched")]
    assert len(matched) >= 6

    by_measure = {r["measure"]: r["performed_time_sec"] for r in matched}
    # m.9 (the first scoped measure) must land at the START of the recording,
    # not dozens of seconds in. Pre-fix this anchored near 16/30*42 ~= 22s.
    assert by_measure[9] <= 4.0, f"m.9 anchored late at {by_measure[9]}s"
    # And the passage should run monotonically forward to the end.
    assert by_measure[max(by_measure)] >= 30.0


def test_lesson_starting_at_measure_one_is_unchanged():
    """Sanity: when the score already starts at score_time 0, behaviour holds."""
    pitches = [60, 62, 64, 65, 67]
    score = _score_abs(pitches, first_time=0.0, step=1.0)
    perf = _perf_from_zero(pitches, step=1.0)
    matched = [r for r in match_to_score(perf, score) if r.get("matched")]
    assert len(matched) == 5
    first = min(matched, key=lambda r: r["performed_time_sec"])
    assert first["measure"] == 9  # first scoped measure label
    assert first["performed_time_sec"] <= 1.0

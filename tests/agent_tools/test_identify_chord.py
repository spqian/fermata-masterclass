"""Unit tests for the deterministic chord identifier.

Chord naming is a deterministic music-theory operation; these lock in the
mapping from a set of pitches to a chord name so the teacher never has to
guess chord names by ear.
"""
from __future__ import annotations

import pytest

from masterclass.agent_tools.identify_chord import identify_chord_from_pitches as ic


@pytest.mark.parametrize(
    "notes, expected_root, expected_quality",
    [
        (["D4", "F4", "A4"], "D", "minor"),
        (["D4", "F#4", "A4"], "D", "major"),
        (["C4", "E4", "G4"], "C", "major"),
        (["Eb4", "Gb4", "A4"], "Eb", "diminished"),
        (["F4", "A4", "C#5"], "F", "augmented"),
        (["G3", "B3", "D4", "F4"], "G", "dominant 7"),
        (["C4", "E4", "G4", "B4"], "C", "major 7"),
        (["D4", "F4", "A4", "C5"], "D", "minor 7"),
        (["Eb4", "Gb4", "A4", "C5"], "Eb", "diminished 7"),
    ],
)
def test_basic_qualities(notes, expected_root, expected_quality):
    r = ic(notes)
    assert r["confident"] is True
    assert r["root"] == expected_root
    assert r["quality"] == expected_quality
    assert r["name"] == f"{expected_root} {expected_quality}"


def test_inversion_from_bass():
    # C-E-A is A minor in first inversion (C, the 3rd, in the bass).
    r = ic(["C4", "E4", "A4"])
    assert r["root"] == "A"
    assert r["quality"] == "minor"
    assert r["inversion"] == "1st inversion"
    assert r["bass_note"] == "C"
    assert r["slash"] == "A/C"


def test_spelling_follows_input_accidentals():
    # Bb present -> root spelled Bb, not A#.
    r = ic(["Bb3", "D4", "F4"])
    assert r["name"] == "Bb major"


def test_added_tone_chord():
    # D-F-A-E = D minor with an added 9th, not a seventh chord.
    r = ic(["D4", "F4", "A4", "E5"])
    assert r["confident"] is True
    assert r["root"] == "D"
    assert r["quality"].startswith("minor add9")
    assert "E" in (r.get("added_tones") or [])


def test_symmetric_chord_lists_alternates():
    # Diminished 7 is symmetric: four equally valid roots.
    r = ic(["Eb4", "Gb4", "A4", "C5"])
    assert r["confident"] is True
    assert "enharmonic_alternates" in r
    assert len(r["enharmonic_alternates"]) == 4


def test_two_notes_is_a_dyad_not_a_chord():
    r = ic(["D4", "D5"])
    assert r["confident"] is False
    r2 = ic(["C4", "G4"])
    assert r2["confident"] is False
    assert "interval" in r2["quality"]


def test_accepts_midi_numbers():
    # 62, 65, 69 == D4, F4, A4 == D minor.
    r = ic([62, 65, 69])
    assert r["root"] == "D"
    assert r["quality"] == "minor"


def test_unrecognized_returns_low_confidence():
    r = ic([])
    assert "error" in r

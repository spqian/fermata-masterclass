"""Tool: deterministically name a chord from a set of notes.

Chord naming is a deterministic music-theory operation given the pitches, so the
teacher should NOT guess chord names by ear (LLMs are unreliable at this) — it
reads the notes off the score image (or we pull them from the score map) and this
tool returns the name. Grounds every chord reference to the actual notes.
"""
from __future__ import annotations

import re
from typing import Any

from masterclass.core.models import SessionRef
from masterclass.storage.base import ObjectStorage
from ._common import read_json

IDENTIFY_CHORD_SCHEMA = {
    "type": "object",
    "properties": {
        "notes": {
            "type": "array",
            "items": {"type": "string"},
            "description": "the chord's notes as names ('D4','F4','A4') or MIDI numbers; read them off the score image. >=3 distinct pitches gives a confident name.",
        },
        "midi_measure": {"type": "integer", "description": "instead of notes, pull the chord's notes from the score at this measure"},
        "beat": {"type": "number", "description": "with midi_measure: the beat the chord sounds on (default: the downbeat / earliest)"},
        "beat_window": {"type": "number", "description": "with midi_measure+beat: gather notes within +/- this many beats (default 0.25, to catch a rolled chord)"},
        "key": {"type": "string", "description": "key signature for enharmonic spelling, e.g. 'g minor', 'Bb major', 'D' (flat keys -> flats, sharp keys -> sharps). Defaults to the piece's key from the score."},
    },
}
DESCRIPTION = (
    "Deterministically NAME a chord from its notes (music theory, not ear). Pass `notes` you read off the "
    "score image (e.g. ['D4','F4','A4']) OR `midi_measure`(+`beat`) to pull them from the score. Returns root, "
    "quality, full name (e.g. 'D minor', 'Eb diminished 7'), bass note and inversion, spelled per the piece's "
    "key signature (flat vs sharp). Use this for ANY chord name instead of guessing - models name chords "
    "unreliably. args: {notes[]} or {midi_measure, beat?}, optional {key}"
)

_PC_BY_LETTER = {"C": 0, "D": 2, "E": 4, "F": 5, "G": 7, "A": 9, "B": 11}
_FLAT_NAMES = ["C", "Db", "D", "Eb", "E", "F", "Gb", "G", "Ab", "A", "Bb", "B"]
_SHARP_NAMES = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"]

_FLAT_MAJOR = {"f", "bb", "eb", "ab", "db", "gb", "cb"}
_FLAT_MINOR = {"d", "g", "c", "f", "bb", "eb", "ab"}
_SHARP_MAJOR = {"g", "d", "a", "e", "b", "f#", "c#"}
_SHARP_MINOR = {"e", "b", "f#", "c#", "g#", "d#", "a#"}


def _prefers_sharps(key: str | None) -> bool | None:
    """True for sharp keys, False for flat keys, None for neutral/unknown (C major, a minor)."""
    if not key:
        return None
    k = key.strip().lower().replace("-", " ").replace("_", " ")
    parts = k.split()
    if not parts:
        return None
    tonic = parts[0]
    mode = parts[1] if len(parts) > 1 else "major"
    if mode.startswith("min"):
        if tonic in _FLAT_MINOR:
            return False
        if tonic in _SHARP_MINOR:
            return True
    else:
        if tonic in _FLAT_MAJOR:
            return False
        if tonic in _SHARP_MAJOR:
            return True
    return None


def _name_pc(pc: int, prefer_sharps: bool | None) -> str:
    table = _SHARP_NAMES if prefer_sharps else _FLAT_NAMES
    return table[pc % 12]

# (display quality, suffix) -> interval set from root
_TRIADS: list[tuple[str, frozenset[int]]] = [
    ("major", frozenset({0, 4, 7})),
    ("minor", frozenset({0, 3, 7})),
    ("diminished", frozenset({0, 3, 6})),
    ("augmented", frozenset({0, 4, 8})),
    ("sus4", frozenset({0, 5, 7})),
    ("sus2", frozenset({0, 2, 7})),
]
_SEVENTHS: list[tuple[str, frozenset[int]]] = [
    ("dominant 7", frozenset({0, 4, 7, 10})),
    ("major 7", frozenset({0, 4, 7, 11})),
    ("minor 7", frozenset({0, 3, 7, 10})),
    ("half-diminished 7", frozenset({0, 3, 6, 10})),
    ("diminished 7", frozenset({0, 3, 6, 9})),
    ("minor-major 7", frozenset({0, 3, 7, 11})),
    ("dominant 7#5", frozenset({0, 4, 8, 10})),
    ("major 6", frozenset({0, 4, 7, 9})),
    ("minor 6", frozenset({0, 3, 7, 9})),
]
# Which interval = the chordal 3rd/5th/7th, for inversion labelling, per template.
_INVERSION_LABEL = {0: "root position", 3: "1st inversion", 4: "1st inversion",
                    6: "2nd inversion", 7: "2nd inversion", 8: "2nd inversion",
                    9: "3rd inversion", 10: "3rd inversion", 11: "3rd inversion",
                    2: "2nd inversion", 5: "2nd inversion"}


def _parse_note(value: Any) -> tuple[int, int | None, str | None] | None:
    """Return (pitch_class, octave_or_None, letter_spelling_or_None)."""
    if isinstance(value, (int, float)):
        m = int(round(value))
        return m % 12, m // 12 - 1, None
    if not isinstance(value, str):
        return None
    s = value.strip()
    if not s:
        return None
    if s.lstrip("-").isdigit():
        m = int(s)
        return m % 12, m // 12 - 1, None
    mt = re.match(r"^([A-Ga-g])([#b]{0,2})(-?\d+)?$", s)
    if not mt:
        return None
    letter, acc, octv = mt.group(1).upper(), mt.group(2), mt.group(3)
    pc = _PC_BY_LETTER[letter]
    pc += acc.count("#") - acc.count("b")
    pc %= 12
    spelling = letter + acc
    return pc, (int(octv) if octv is not None else None), spelling


def _spell_root(pc: int, spellings_by_pc: dict[int, str], prefer_sharps: bool | None) -> str:
    if pc in spellings_by_pc:
        return spellings_by_pc[pc]
    return _name_pc(pc, prefer_sharps)


def identify_chord_from_pitches(raw_notes: list[Any], key: str | None = None) -> dict[str, Any]:
    prefer_sharps = _prefers_sharps(key)
    parsed = [p for p in (_parse_note(n) for n in raw_notes) if p is not None]
    if not parsed:
        return {"error": "no parseable notes; pass names like 'D4','F4','A4' or MIDI numbers"}

    spellings_by_pc: dict[int, str] = {}
    for pc, _octv, spelling in parsed:
        if spelling and pc not in spellings_by_pc:
            spellings_by_pc[pc] = spelling

    pcset = frozenset(pc for pc, _o, _s in parsed)
    octaved = [(pc, octv) for pc, octv, _s in parsed if octv is not None]
    bass_pc = min(octaved, key=lambda t: t[1] * 12 + t[0])[0] if octaved else None

    note_names_used = []
    seen = set()
    for pc, octv, spelling in parsed:
        label = (spelling or _name_pc(pc, prefer_sharps)) + (str(octv) if octv is not None else "")
        if label not in seen:
            seen.add(label); note_names_used.append(label)

    base: dict[str, Any] = {"notes_used": note_names_used, "pitch_classes": sorted(pcset)}
    if key:
        base["key"] = key

    if len(pcset) < 2:
        base.update({"name": _spell_root(next(iter(pcset)), spellings_by_pc, prefer_sharps), "quality": "single pitch",
                     "confident": False, "reason": "only one distinct pitch class"})
        return base
    if len(pcset) == 2:
        a, b = sorted(pcset)
        iv = min((b - a) % 12, (a - b) % 12)
        names = {1: "minor 2nd", 2: "major 2nd", 3: "minor 3rd", 4: "major 3rd", 5: "perfect 4th",
                 6: "tritone", 7: "perfect 5th"}
        base.update({"name": f"{_spell_root(a, spellings_by_pc, prefer_sharps)}+{_spell_root(b, spellings_by_pc, prefer_sharps)} dyad",
                     "quality": f"interval ({names.get(iv, str(iv)+' semitones')})", "confident": False,
                     "reason": "two notes do not determine a chord; need 3+"})
        return base

    templates = _SEVENTHS if len(pcset) >= 4 else _TRIADS

    # Exact match: some root in the set whose interval signature equals a template.
    exact: list[tuple[str, int, frozenset[int]]] = []
    for root in pcset:
        intervals = frozenset((pc - root) % 12 for pc in pcset)
        for quality, tmpl in templates:
            if intervals == tmpl:
                exact.append((quality, root, tmpl))

    def _finish(quality: str, root: int, tmpl: frozenset[int], confident: bool, extra: dict[str, Any] | None = None) -> dict[str, Any]:
        root_name = _spell_root(root, spellings_by_pc, prefer_sharps)
        out = dict(base)
        out["root"] = root_name
        out["quality"] = quality
        out["name"] = f"{root_name} {quality}".strip()
        out["confident"] = confident
        if bass_pc is not None:
            bass_name = _spell_root(bass_pc, spellings_by_pc, prefer_sharps)
            out["bass_note"] = bass_name
            inv_iv = (bass_pc - root) % 12
            out["inversion"] = _INVERSION_LABEL.get(inv_iv, "root position" if inv_iv == 0 else "inversion")
            if bass_pc != root:
                out["name"] = f"{out['name']} ({bass_name} in bass)"
                out["slash"] = f"{root_name}/{bass_name}"
        if extra:
            out.update(extra)
        return out

    if exact:
        # Prefer the candidate whose root is the bass note (handles symmetric chords
        # like dim7/augmented where several roots fit); else first.
        chosen = next((c for c in exact if bass_pc is not None and c[1] == bass_pc), exact[0])
        ambiguous = len({c[1] for c in exact}) > 1
        extra = None
        if ambiguous:
            alts = sorted({f"{_spell_root(r, spellings_by_pc, prefer_sharps)} {q}" for q, r, _t in exact})
            extra = {"enharmonic_alternates": alts,
                     "note": "this chord is symmetric; alternate spellings name the same pitches — use the key context to choose."}
        return _finish(chosen[0], chosen[1], chosen[2], True, extra)

    # No exact full-size match. For 4+ notes, try an exact TRIAD with added tone(s)
    # (e.g. D-F-A-E = D minor add9) before falling back to a fuzzy match.
    if len(pcset) >= 4:
        add_names = {1: "addb9", 2: "add9", 5: "add11", 6: "add#11", 8: "addb13", 9: "add6", 11: "addmaj7"}
        triad_hits: list[tuple[str, int, frozenset[int], list[int]]] = []
        for root in pcset:
            intervals = frozenset((pc - root) % 12 for pc in pcset)
            for quality, tmpl in _TRIADS:
                if tmpl <= intervals:
                    triad_hits.append((quality, root, tmpl, sorted(intervals - tmpl)))
        if triad_hits:
            triad_hits.sort(key=lambda h: (0 if (bass_pc is not None and h[1] == bass_pc) else 1, len(h[3])))
            quality, root, tmpl, adds = triad_hits[0]
            add_labels = [add_names.get(d, f"add{d}") for d in adds]
            full_quality = quality + (" " + " ".join(add_labels) if add_labels else "")
            return _finish(full_quality, root, tmpl, True,
                           {"added_tones": [_name_pc((root + d) % 12, prefer_sharps) for d in adds]})

    # Still nothing: report the closest template (handles a dropped/extra OMR note).
    best = None
    for root in pcset:
        intervals = frozenset((pc - root) % 12 for pc in pcset)
        for quality, tmpl in templates + (_TRIADS if templates is _SEVENTHS else []):
            inter = len(intervals & tmpl)
            union = len(intervals | tmpl)
            score = inter / union if union else 0.0
            if best is None or score > best[0]:
                missing = sorted((root + d) % 12 for d in (tmpl - intervals))
                extra_n = sorted((root + d) % 12 for d in (intervals - tmpl))
                best = (score, quality, root, tmpl, missing, extra_n)
    if best and best[0] >= 0.5:
        _score, quality, root, tmpl, missing, extra_n = best
        extra = {"approximate": True,
                 "missing_notes": [_name_pc(p, prefer_sharps) for p in missing],
                 "extra_notes": [_name_pc(p, prefer_sharps) for p in extra_n],
                 "note": "no exact chord matches these notes (an OMR-dropped or passing note?); closest shown — verify against the score image."}
        return _finish(quality, root, tmpl, False, extra)

    base.update({"name": "unrecognized sonority", "quality": "unknown", "confident": False,
                 "reason": f"pitch classes {sorted(pcset)} match no common chord; may be a passing/non-harmonic collection"})
    return base


def _notes_from_score(storage: ObjectStorage, session: SessionRef, midi_measure: int, beat: float | None, beat_window: float) -> tuple[list[str], str | None]:
    sm = read_json(storage, session, "score/score_map.json", None)
    if sm is None:
        return [], "score/score_map.json missing"
    bar_notes = [n for n in sm.get("notes", []) if int(n.get("midi_measure", n.get("measure", -999))) == midi_measure]
    if not bar_notes:
        return [], f"no notes for measure {midi_measure} in score map"

    def _beat(n: dict[str, Any]) -> float:
        return float(n.get("beat_in_bar", n.get("beat", 0.0)) or 0.0)

    target = beat if beat is not None else min(_beat(n) for n in bar_notes)
    picked = [n for n in bar_notes if abs(_beat(n) - target) <= beat_window]
    if not picked:
        picked = sorted(bar_notes, key=lambda n: abs(_beat(n) - target))[:1]
    names: list[str] = []
    for n in picked:
        for nm in (n.get("names") or n.get("note_names") or []):
            names.append(str(nm))
    if not names:
        return [], f"notes at measure {midi_measure} beat {target} have no spellings in the score map"
    return names, None


def _score_key(storage: ObjectStorage, session: SessionRef) -> str | None:
    sm = read_json(storage, session, "score/score_map.json", None)
    if isinstance(sm, dict):
        k = sm.get("key")
        return str(k) if k else None
    return None


def identify_chord(storage: ObjectStorage, session: SessionRef, args: dict[str, Any]) -> dict[str, Any]:
    raw = args.get("notes")
    source = "provided"
    if not raw:
        if args.get("midi_measure") is None:
            return {"error": "provide `notes` (read off the score image) or `midi_measure` to pull from the score"}
        beat = float(args["beat"]) if args.get("beat") is not None else None
        beat_window = float(args.get("beat_window", 0.25))
        raw, err = _notes_from_score(storage, session, int(args["midi_measure"]), beat, beat_window)
        if err:
            return {"error": err}
        source = f"score m{int(args['midi_measure'])}" + (f" b{beat}" if beat is not None else " (downbeat)")
    if not isinstance(raw, list):
        return {"error": "`notes` must be a list of note names or MIDI numbers"}
    # Spell the chord per the piece's key (flat vs sharp). Caller may override.
    key = args.get("key") or _score_key(storage, session)
    result = identify_chord_from_pitches(raw, key=key)
    result["source"] = source
    return result

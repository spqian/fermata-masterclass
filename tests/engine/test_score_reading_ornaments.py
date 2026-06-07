from __future__ import annotations

from masterclass.engine.prompt_inventory import build_score_note_inventory
from masterclass.engine.score_map import ScoreMapConfig, _build_notes
from masterclass.engine.score_reading import load_score_notes_from_musicxml


def _ornament_musicxml() -> bytes:
    return b"""<?xml version="1.0"?>
<score-partwise version="3.1">
  <part-list><score-part id="P1"/></part-list>
  <part id="P1">
    <measure number="1">
      <attributes>
        <divisions>1</divisions>
        <time><beats>3</beats><beat-type>4</beat-type></time>
      </attributes>
      <note>
        <pitch><step>C</step><octave>4</octave></pitch>
        <duration>1</duration><voice>1</voice>
      </note>
      <note>
        <pitch><step>D</step><octave>4</octave></pitch>
        <duration>1</duration><voice>1</voice>
        <notations><ornaments><trill-mark/></ornaments></notations>
      </note>
      <note>
        <pitch><step>E</step><octave>4</octave></pitch>
        <duration>1</duration><voice>1</voice>
        <tie type="start"/>
        <notations><articulations><staccato/></articulations></notations>
      </note>
    </measure>
  </part>
</score-partwise>"""


def test_musicxml_note_notations_are_preserved():
    notes = load_score_notes_from_musicxml(_ornament_musicxml())

    assert len(notes) == 3
    assert not notes[0].get("ornaments")
    assert notes[1]["ornaments"] == ["trill"]
    assert notes[2]["articulations"] == ["staccato"]
    assert notes[2]["tied"] == "start"


def test_score_note_inventory_renders_ornaments_only_when_present():
    score_map = {
        "bars": [
            {
                "midi_measure": 1,
                "page": 1,
                "system": 1,
                "perf_start_sec": 0.0,
                "perf_end_sec": 2.0,
            }
        ],
        "notes": [
            {
                "note_id": "plain",
                "midi_measure": 1,
                "score_time": 0.0,
                "beat_in_bar": 1.0,
                "names": ["C4"],
                "perf_time": 0.0,
            },
            {
                "note_id": "trill",
                "midi_measure": 1,
                "score_time": 1.0,
                "beat_in_bar": 2.0,
                "names": ["D4"],
                "perf_time": 0.5,
                "ornaments": ["trill"],
            },
        ],
    }

    note_lines = [
        line for line in build_score_note_inventory(score_map).splitlines()
        if line.startswith("  -")
    ]

    assert note_lines[0] == "  - `plain` beat 1.0 : C4 — perf_time=0.0s"
    assert "[trill]" in note_lines[1]


def test_score_map_carries_musicxml_notation_fields():
    rows = _build_notes(
        score_notes=[
            {
                "score_time_sec": 0.0,
                "midi_pitch": 60,
                "measure": 1,
                "duration_sec": 0.5,
            },
            {
                "score_time_sec": 0.5,
                "midi_pitch": 62,
                "measure": 1,
                "duration_sec": 0.5,
                "ornaments": ["trill"],
                "articulations": ["staccato"],
                "tied": "start",
            },
        ],
        bars=[
            {
                "midi_measure": 1,
                "measure": 1,
                "system": 1,
                "highlight_x_frac": [0.0, 1.0],
            }
        ],
        played_lo=1,
        played_hi=1,
        score_key=None,
        aligned_notes=[],
        config=ScoreMapConfig(),
    )

    assert "ornaments" not in rows[0]
    assert rows[1]["ornaments"] == ["trill"]
    assert rows[1]["articulations"] == ["staccato"]
    assert rows[1]["tied"] == "start"

"""MusicXML score-note reading utilities."""
from __future__ import annotations

import io
from typing import Any

WILDCARD_PITCH = -1  # sentinel score-midi-pitch for OMR-empty-measure ghost notes
_WILDCARD_BEATS_PER_MEASURE = 4  # how many ghost notes to emit per empty measure


def load_score_notes_from_musicxml(xml_bytes: bytes) -> list[dict[str, Any]]:
    """Extract note events from a MusicXML (.xml/.musicxml) or MXL (.mxl) file.

    Returns the same shape as :func:`_load_score_notes` so the matcher can
    consume either source interchangeably. Optional notation fields
    (``ornaments``, ``articulations``, ``tied``) are omitted when absent.
    Wall-clock time is derived from metronome marks (``<sound tempo="...">``)
    -- when MusicXML has no tempo annotation, defaults to 120 qpm (the
    matcher's EMA lag tracker absorbs moderate tempo error anyway since it
    follows the actual performance).
    """
    import xml.etree.ElementTree as ET
    import zipfile

    def _local(tag: str) -> str:
        return tag.rsplit("}", 1)[-1]

    def _notation_tag_names(note: Any, container_name: str, *, strip_mark: bool = False) -> list[str]:
        names: list[str] = []
        for notations in (c for c in list(note) if _local(c.tag) == "notations"):
            for container in (c for c in list(notations) if _local(c.tag) == container_name):
                for child in list(container):
                    name = _local(child.tag).lower()
                    if strip_mark and name.endswith("-mark"):
                        name = name[:-5]
                    if name and name not in names:
                        names.append(name)
        return names

    def _tie_state(note: Any) -> str | None:
        tie_types = [
            str(c.get("type")).lower()
            for c in list(note)
            if _local(c.tag) == "tie" and c.get("type")
        ]
        if not tie_types:
            for notations in (c for c in list(note) if _local(c.tag) == "notations"):
                tie_types.extend(
                    str(c.get("type")).lower()
                    for c in list(notations)
                    if _local(c.tag) == "tied" and c.get("type")
                )
        types = set(tie_types)
        if "start" in types and "stop" in types:
            return "continue"
        if "continue" in types:
            return "continue"
        if "start" in types:
            return "start"
        if "stop" in types:
            return "stop"
        return None

    # MXL files are zip archives containing one or more .xml documents.
    if zipfile.is_zipfile(io.BytesIO(xml_bytes)):
        with zipfile.ZipFile(io.BytesIO(xml_bytes)) as archive:
            xml_names = [
                name for name in archive.namelist()
                if name.lower().endswith((".xml", ".musicxml")) and "container.xml" not in name.lower()
            ]
            if not xml_names:
                raise ValueError("MXL archive contains no MusicXML document")
            xml_bytes = archive.read(xml_names[0])

    root = ET.fromstring(xml_bytes)
    out: list[dict[str, Any]] = []
    # The MusicXML <part> element groups all measures for one staff system.
    # In a piano score there's usually one <part> with two <staff> entries
    # inside each <note> for treble/bass; in a violin score there's one
    # <part> with one staff. We tag each note with its part index AND staff
    # number so multi-part scores work too.
    parts = [el for el in root.iter() if _local(el.tag) == "part"]
    for part_idx, part in enumerate(parts):
        divisions_per_qtr = 1
        tempo_qpm = 120.0
        # Time signature: defaults to 4/4. measure_length_qtr is the *nominal*
        # length of a measure in quarter notes; we use this to advance the
        # cumulative score-time cursor at the end of each measure rather than
        # trusting `cursor_qtr` (which is wherever the last <backup>/<forward>
        # left it -- often back at 0 because MusicXML emits a trailing
        # <backup> to reset for the next voice).
        beats = 4
        beat_type = 4
        measure_length_qtr = 4.0
        current_time_qtr = 0.0  # cumulative time in quarter notes within the part
        measure_number = 0
        for measure in (m for m in list(part) if _local(m.tag) == "measure"):
            measure_number = int(measure.get("number") or measure_number + 1)
            measure_start_qtr = current_time_qtr
            cursor_qtr = current_time_qtr  # position within this measure for the active "voice"
            # `prev_note_start_qtr` is the start time of the most recent
            # non-chord, non-grace note. Chord notes share THAT start time,
            # not `cursor_qtr` (which has already advanced past the lead note).
            prev_note_start_qtr = cursor_qtr
            notes_emitted_for_measure = 0
            for el in list(measure):
                tag = _local(el.tag)
                if tag == "attributes":
                    for child in list(el):
                        ctag = _local(child.tag)
                        if ctag == "divisions" and child.text:
                            divisions_per_qtr = int(child.text) or 1
                        elif ctag == "time":
                            beats_el = next((c for c in list(child) if _local(c.tag) == "beats"), None)
                            beat_type_el = next((c for c in list(child) if _local(c.tag) == "beat-type"), None)
                            try:
                                if beats_el is not None and beats_el.text:
                                    beats = int(beats_el.text)
                                if beat_type_el is not None and beat_type_el.text:
                                    beat_type = int(beat_type_el.text)
                                measure_length_qtr = float(beats) * 4.0 / float(beat_type)
                            except (TypeError, ValueError):
                                pass
                elif tag == "direction":
                    for sound in (s for s in el.iter() if _local(s.tag) == "sound"):
                        if sound.get("tempo"):
                            try:
                                tempo_qpm = float(sound.get("tempo"))
                            except (TypeError, ValueError):
                                pass
                elif tag == "sound" and el.get("tempo"):
                    try:
                        tempo_qpm = float(el.get("tempo"))
                    except (TypeError, ValueError):
                        pass
                elif tag == "backup":
                    dur_el = next((c for c in list(el) if _local(c.tag) == "duration"), None)
                    if dur_el is not None and dur_el.text:
                        cursor_qtr -= int(dur_el.text) / divisions_per_qtr
                elif tag == "forward":
                    dur_el = next((c for c in list(el) if _local(c.tag) == "duration"), None)
                    if dur_el is not None and dur_el.text:
                        cursor_qtr += int(dur_el.text) / divisions_per_qtr
                elif tag == "note":
                    is_rest = any(_local(c.tag) == "rest" for c in list(el))
                    is_chord = any(_local(c.tag) == "chord" for c in list(el))
                    is_grace = any(_local(c.tag) == "grace" for c in list(el))
                    dur_el = next((c for c in list(el) if _local(c.tag) == "duration"), None)
                    dur_qtr = (int(dur_el.text) / divisions_per_qtr) if (dur_el is not None and dur_el.text) else 0.0
                    voice_el = next((c for c in list(el) if _local(c.tag) == "voice"), None)
                    voice = voice_el.text if (voice_el is not None and voice_el.text) else "1"
                    staff_el = next((c for c in list(el) if _local(c.tag) == "staff"), None)
                    staff_index = (int(staff_el.text) - 1) if (staff_el is not None and staff_el.text and staff_el.text.isdigit()) else part_idx
                    pitch_el = next((c for c in list(el) if _local(c.tag) == "pitch"), None)
                    if pitch_el is not None and not is_rest:
                        step_el = next((c for c in list(pitch_el) if _local(c.tag) == "step"), None)
                        alter_el = next((c for c in list(pitch_el) if _local(c.tag) == "alter"), None)
                        octave_el = next((c for c in list(pitch_el) if _local(c.tag) == "octave"), None)
                        if step_el is not None and octave_el is not None and step_el.text and octave_el.text:
                            step_to_pc = {"C":0,"D":2,"E":4,"F":5,"G":7,"A":9,"B":11}
                            pc = step_to_pc.get(step_el.text.upper(), 0)
                            alter = int(alter_el.text) if (alter_el is not None and alter_el.text) else 0
                            octave = int(octave_el.text)
                            midi = 12 * (octave + 1) + pc + alter
                            # Chord notes share the start time of the preceding
                            # lead note (not the post-advance cursor position).
                            note_start_qtr = prev_note_start_qtr if is_chord else cursor_qtr
                            score_time_sec = (note_start_qtr * 60.0) / tempo_qpm
                            note_row: dict[str, Any] = {
                                "score_time_sec": score_time_sec,
                                "midi_pitch": int(midi),
                                "staff_index": staff_index,
                                "track_name": f"part{part_idx}_voice{voice}_staff{staff_index}",
                                "duration_sec": (dur_qtr * 60.0) / tempo_qpm,
                                "measure": measure_number,
                            }
                            ornaments = _notation_tag_names(el, "ornaments", strip_mark=True)
                            articulations = _notation_tag_names(el, "articulations")
                            tied = _tie_state(el)
                            if ornaments:
                                note_row["ornaments"] = ornaments
                            if articulations:
                                note_row["articulations"] = articulations
                            if tied is not None:
                                note_row["tied"] = tied
                            out.append(note_row)
                            notes_emitted_for_measure += 1
                    if not is_chord and not is_grace:
                        prev_note_start_qtr = cursor_qtr
                        cursor_qtr += dur_qtr
            # If Audiveris produced an empty measure (no extractable notes --
            # typically a dense ornament/trill measure it choked on), inject
            # wildcard ghost notes so the matcher has anchors to keep its
            # tempo estimate honest through the gap. Each ghost has the
            # sentinel pitch WILDCARD_PITCH = -1 and downstream matches are
            # tagged matched_to_wildcard=True so intonation/teacher logic skips
            # pitch comparisons on them.
            if notes_emitted_for_measure == 0 and measure_length_qtr > 0:
                wildcard_dur_qtr = measure_length_qtr / _WILDCARD_BEATS_PER_MEASURE
                for beat_i in range(_WILDCARD_BEATS_PER_MEASURE):
                    ghost_start_qtr = measure_start_qtr + beat_i * wildcard_dur_qtr
                    out.append({
                        "score_time_sec": (ghost_start_qtr * 60.0) / tempo_qpm,
                        "midi_pitch": WILDCARD_PITCH,
                        "staff_index": 0,
                        "track_name": f"part{part_idx}_wildcard",
                        "duration_sec": (wildcard_dur_qtr * 60.0) / tempo_qpm,
                        "measure": measure_number,
                        "is_wildcard": True,
                    })
            # Always advance the cumulative cursor by exactly one nominal
            # measure, regardless of where the per-voice backup/forward dance
            # left `cursor_qtr`. Trusting `cursor_qtr` makes m.2 start back at
            # measure 1's position whenever the last voice ends with a
            # trailing <backup>.
            current_time_qtr = measure_start_qtr + measure_length_qtr
    out.sort(key=lambda x: (x["score_time_sec"], x["midi_pitch"]))
    return out


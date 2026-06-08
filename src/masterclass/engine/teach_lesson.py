from __future__ import annotations

import json
import os
import re
from dataclasses import dataclass, field
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

from masterclass.agent.llm import LlmProvider
from masterclass.agent_tools.catalog import tool_catalog_text
from masterclass.agent_tools.registry import default_tool_registry
from masterclass.core.models import JobState, SessionManifest
from masterclass.core.sessions import SessionStore
from masterclass.engine.instruments import (
    BUILTIN_PROFILES,
    load_instrument_profile,
    musical_system_instruction_for_profile,
    system_instruction_for_profile,
)
from masterclass.engine.prompt_evidence import build_evidence_digest
from masterclass.engine.prompt_inventory import build_score_note_inventory
from masterclass.storage.base import ObjectStorage


TEACH_PROFILES = BUILTIN_PROFILES


def _truthy(value: str | None) -> bool:
    return str(value or "").strip().lower() in {"1", "true", "yes", "on"}


COMMENT_CATEGORIES = [
    "intonation",
    "voicing",
    "rhythm",
    "dynamics",
    "articulation",
    "phrasing",
    "interpretation",
    "technique",
    "progress",
    "encouragement",
    "musical",
]


TEACH_RESPONSE_SCHEMA = {
    "type": "object",
    "properties": {
        "summary": {"type": "string"},
        "lesson": {"type": "object"},
        "lesson_blocker": {"type": "object"},
        "measure_timestamps": {"type": "array"},
        "comments": {"type": "array"},
        "progress_notes": {"type": "string"},
    },
    "required": ["summary", "lesson", "comments", "progress_notes"],
}


@dataclass(frozen=True)
class TeachConfig:
    model: str = "gemini-2.5-pro"
    # Pass 1 (fresh-ears musical first listen) runs on its own model: a light,
    # single, no-tools call where 3.1 Pro's stronger musicianship shines, while
    # the heavy tool-using Pass 2 stays on the more reliable 2.5 Pro.
    musical_pass_model: str = field(
        default_factory=lambda: os.environ.get("MASTERCLASS_MUSICAL_PASS_MODEL", "gemini-3.1-pro-preview")
    )
    max_score_pages: int = 8
    audio_max_bytes: int = 28 * 1024 * 1024
    max_tool_calls: int = 15
    max_video_frames: int = 16
    use_files_api: bool = True


def teach_lesson(
    *,
    storage: ObjectStorage,
    store: SessionStore,
    manifest: SessionManifest,
    provider: LlmProvider,
    score_pages: list[bytes] | None = None,
    score_layout: list[dict[str, Any]] | None = None,
    config: TeachConfig | None = None,
) -> SessionManifest:
    """Run the agentic Gemini-as-teacher loop and persist v2 lesson comments."""

    config = config or TeachConfig()
    manifest.state = JobState.TEACHING
    store.save(manifest)

    profile = load_instrument_profile(manifest.instrument_profile)
    registry = default_tool_registry(profile)
    system_instruction = system_instruction_for_profile(profile, tool_catalog=tool_catalog_text(profile))

    score_map = _read_score_map(storage, store, manifest)
    score_key = score_map.get("key") if score_map else None
    first_measure = _as_int(manifest.metadata.get("first_measure"), score_map.get("first_measure") if score_map else None)
    last_measure = _as_int(manifest.metadata.get("last_measure"), score_map.get("last_measure") if score_map else None)
    evidence_digest = build_evidence_digest(storage=storage, store=store, manifest=manifest, score_key=score_key)
    if score_key:
        evidence_digest = (
            f"Key: {score_key}. Use this key's spelling in all comments; copy note spellings from the inventory.\n\n"
            + evidence_digest
        )
    inventory = build_score_note_inventory(score_map, first_measure=first_measure, last_measure=last_measure) if score_map else ""
    prior_context = _build_student_memory(storage, manifest)

    audio_key = manifest.artifacts.get("artifacts/audio_16k.wav") or manifest.artifacts.get("artifacts/audio.wav")
    if not audio_key:
        raise ValueError("manifest is missing lesson audio")

    two_pass = _truthy(os.environ.get("MASTERCLASS_TWO_PASS_TEACH", "true"))
    first_listen = ""
    musical_usage: Any | None = None
    uploaded: list[Any] = []
    contents: list[Any] = []
    try:
        if two_pass:
            first_listen, musical_usage = _run_musical_pass(
                storage=storage,
                store=store,
                manifest=manifest,
                provider=provider,
                config=config,
                profile=profile,
                score_map=score_map,
                audio_key=audio_key,
                uploaded=uploaded,
            )
            if first_listen:
                first_listen_key = store.artifact_key(manifest.session, "lesson/musical_first_listen.md")
                storage.write_bytes(first_listen_key, first_listen.encode("utf-8"), content_type="text/markdown")
                manifest.artifacts["lesson/musical_first_listen.md"] = first_listen_key
            manifest.metadata["teach_first_listen_chars"] = len(first_listen)

        contents.extend(_build_user_contents(
            storage=storage,
            store=store,
            manifest=manifest,
            provider=provider,
            config=config,
            audio_key=audio_key,
            score_map=score_map,
            evidence_digest=evidence_digest,
            inventory=inventory,
            prior_context=prior_context,
            score_pages=score_pages or [],
            score_layout=score_layout or [],
            uploaded=uploaded,
            first_listen=first_listen,
        ))

        def run_tool(tool_name: str, args: dict[str, Any]) -> dict[str, Any]:
            return registry.call(storage, manifest.session, tool_name, args)

        text, usage, tool_calls = provider.generate_with_tools(
            model=config.model,
            system_instruction=system_instruction,
            contents=contents,
            tools=registry.declarations(),
            max_tool_calls=config.max_tool_calls,
            tool_executor=run_tool,
        )
        result = _extract_json_block(text)
        if result is None:
            raw_key = store.artifact_key(manifest.session, "llm/raw_teacher_response.txt")
            storage.write_bytes(raw_key, text.encode("utf-8"), content_type="text/plain")
            manifest.artifacts["llm/raw_teacher_response.txt"] = raw_key
            raise RuntimeError("Gemini teacher returned no parseable JSON")
        _validate_teach_response(result)
    except Exception as exc:
        _delete_uploaded_files(uploaded)
        manifest.metadata["teach_state"] = "failed"
        manifest.metadata["teach_error"] = f"{type(exc).__name__}: {exc}"
        manifest.errors.append({"stage": "teach", "error": manifest.metadata["teach_error"], "at": datetime.now(UTC).isoformat()})
        store.save(manifest)
        raise

    comments = _normalize_comments(result.get("comments") or [])
    comments = _resolve_comment_timestamps(comments, score_map)

    # Engine-derived measure timestamps from score_map (real performed times)
    measure_timestamps: list[dict[str, Any]] = []
    if score_map:
        from masterclass.engine.aligned_notes import load_measure_starts
        try:
            measure_timestamps = load_measure_starts(storage, manifest)
        except Exception:
            pass
    # Fallback to Gemini's if engine has none
    if not measure_timestamps:
        measure_timestamps = _normalize_measure_timestamps(result.get("measure_timestamps") or [])
    summary = str(result.get("summary") or result.get("enrichment_notes") or "").strip()
    progress_notes = str(result.get("progress_notes") or "").strip()
    turns = _turn_count(tool_calls)
    tool_audit = {
        "schema_version": 1,
        "model": config.model,
        "generated_at": datetime.now(UTC).isoformat(),
        "turn_count": turns,
        "tool_calls": tool_calls,
    }

    meta = {
        "model": config.model,
        "provider": provider.provider_name,
        "input_tokens": usage.input_tokens,
        "output_tokens": usage.output_tokens,
        "estimated_cost_usd": usage.estimated_cost_usd,
        "score_image_count": _score_image_count(contents),
        "n_tool_calls": len(tool_calls),
        "n_turns": turns,
        "generated_at": datetime.now(UTC).isoformat(),
        "two_pass": two_pass,
    }
    if musical_usage is not None:
        meta["first_listen_input_tokens"] = musical_usage.input_tokens
        meta["first_listen_output_tokens"] = musical_usage.output_tokens

    enriched = {
        "schema_version": 4,
        "summary": summary,
        "lesson": result.get("lesson") or {},
        "lesson_blocker": result.get("lesson_blocker") or None,
        "progress_notes": progress_notes,
        "measure_timestamps": measure_timestamps,
        "comments": comments,
        "dropped": result.get("dropped") or [],
        "_meta": meta,
    }

    enriched_key = store.artifact_key(manifest.session, "lesson/comments_enriched.json")
    comments_key = store.artifact_key(manifest.session, "lesson/comments.json")
    raw_key = store.artifact_key(manifest.session, "llm/raw_teacher_response.json")
    audit_key = store.artifact_key(manifest.session, "analysis/teach_tool_calls.json")
    storage.write_json(enriched_key, enriched)
    storage.write_json(comments_key, {"comments": comments})
    storage.write_json(raw_key, result)
    storage.write_json(audit_key, tool_audit)
    manifest.artifacts["lesson/comments_enriched.json"] = enriched_key
    manifest.artifacts["lesson/comments.json"] = comments_key
    manifest.artifacts["llm/raw_teacher_response.json"] = raw_key
    manifest.artifacts["analysis/teach_tool_calls.json"] = audit_key
    manifest.metadata["teach_state"] = "ready"
    manifest.metadata["teach_summary"] = summary
    manifest.metadata["teach_comment_count"] = len(comments)
    manifest.metadata["teach_ungrounded_chord_count"] = sum(
        len(c.get("ungrounded_chord_names") or []) for c in comments
    )
    manifest.metadata["teach_turn_count"] = turns
    manifest.metadata["teach_tool_call_count"] = len(tool_calls)
    manifest.metadata["teach_tool_calls_artifact"] = audit_key
    manifest.llm_usage.append({
        "stage": "teach",
        "provider": usage.provider,
        "model": usage.model,
        "input_tokens": usage.input_tokens,
        "output_tokens": usage.output_tokens,
        "estimated_cost_usd": usage.estimated_cost_usd,
        "tool_calls": tool_calls,
        "turns": turns,
        "at": datetime.now(UTC).isoformat(),
    })
    manifest.state = JobState.READY
    store.save(manifest)
    _delete_uploaded_files(uploaded)
    return manifest


def _build_user_contents(
    *,
    storage: ObjectStorage,
    store: SessionStore,
    manifest: SessionManifest,
    provider: LlmProvider,
    config: TeachConfig,
    audio_key: str,
    score_map: dict[str, Any],
    evidence_digest: str,
    inventory: str,
    prior_context: str,
    score_pages: list[bytes],
    score_layout: list[dict[str, Any]],
    uploaded: list[Any],
    first_listen: str | None = None,
) -> list[Any]:
    contents: list[Any] = [
        "# Evidence digest\n\n" + (evidence_digest or "(no deterministic evidence digest available)") + "\n",
    ]
    if first_listen:
        contents.append(
            "# Your first-listen musical assessment (your own ears, before any history or measurements)\n\n"
            + first_listen
            + "\n\nThis is your gesture-by-gesture walkthrough of the passage, from your own ears and the score, with no "
            "student history or measurements. In this pass you VERIFY and SHARPEN it and turn it into the final "
            "comments — you do NOT start over and you do NOT collapse it into a sparse list.\n\n"
            "**COVERAGE — make the lesson feel like a real masterclass:** walk the passage gesture by gesture, in "
            "performance order, the way you did on first listen. EVERY gesture in your first-listen walkthrough should "
            "become at least one comment, carrying over its interpretation and its PRAISE — do not quietly drop the "
            "encouraging, shaping observations and keep only the faults. Most comments are `interpretive` — coaching or "
            "sincere praise about a real musical gesture (shape, line, voicing, character, where the phrase is going). A "
            "smaller number are `diagnostic` — a measurable defect you confirm this pass. A lesson that is mostly "
            "critiques has failed this rule. Do NOT drop praise or interpretive guidance to shorten the list; that "
            "density and warmth is the point. Aim to keep roughly as many comments as gestures you walked through "
            "(typically 10-20), in order.\n\n"
            "**HARD RULE — this prevents made-up criticism:** every comment must trace to EITHER (a) a gesture/"
            "observation in your first-listen walkthrough above, OR (b) a fact you just confirmed this pass with a "
            "measurement tool (inspect_intonation / measure_trill / measure_tempo / measure_dynamics / etc.). "
            "Interpretation and shaping advice about a gesture that is really there need only (a). But any DIAGNOSTIC "
            "claim — a note out of tune, a trill present/uneven, an ornament omitted, the tempo rushed, a wrong note — "
            "needs (b) a tool result OR something you can clearly SEE in the score image. If a diagnostic claim is "
            "neither heard-on-first-listen nor tool/image-confirmed, convert it to interpretive shaping advice or DROP "
            "it.\n\n"
            "**Tools GRADE; they do not INTRODUCE premises.** A measurement tool tells you about the AUDIO (what was "
            "played), never about what the SCORE intends. Use a tool only to verify or quantify something your first "
            "listen or the score already suggested — NOT to manufacture a claim about the notation. Any ornament you "
            "mention must make MUSICAL SENSE on its note (a cadential/structural/peak note, not a passing note or the "
            "downbeat of a fast run); if a candidate location is musically implausible you mis-located it — move it to "
            "the nearby note where it fits, or drop it. NEVER use a 'no trill / scalar run' measurement to claim the "
            "student omitted an ornament — that only means no trill in that window; listen across the whole gesture "
            "first. Do NOT assert a note, accidental, or ornament is wrong or 'omitted' off a single mis-windowed "
            "measurement.\n\n"
            "**RESOLVE every `[chord: ...]` marker — your first-listen chord names are UNVERIFIED guesses, and you "
            "frequently MISREAD the notes.** For EACH `[chord: NAME]` in your walkthrough above — including ones inside "
            "interpretive or praise comments, not just diagnostic ones — verify it before using it: (1) call "
            "`identify_chord(midi_measure=N)` to pull the chord's notes from the SCORE, and (2) independently read the "
            "notes off the SCORE IMAGE and call `identify_chord(notes=[...])`. Do NOT reuse the notes or name from your "
            "first listen (e.g. if Pass 1 said 'Eb major (Eb-Bb-G)' you must re-derive, not trust it). Use the verified "
            "`name` and add `tool:identify_chord(...)` to that comment's `provenance`. If the two sources DISAGREE, or "
            "`confident` is false, or the score notes are sparse (OMR dropped tones), do NOT name the chord — describe "
            "the harmony loosely instead ('a dark, dissonant arrival', 'a warm major chord'). A chord NAME that is not "
            "backed by an `identify_chord` call in that comment's provenance is a hallucination: remove the name. Your "
            "final JSON must contain NO `[chord: ...]` markers.\n\n"
            "The student's history below tells you what to LISTEN for and whether PAST issues improved; it is NOT a "
            "source of new defects to assert here. If a prior-lesson weakness (e.g. 'your trills were uneven in an "
            "earlier passage') does not actually show up in THIS take, either say it improved or don't mention it — "
            "do NOT transplant it onto a note here to keep the theme alive. Keep the genuine musical insights from your "
            "first listen, ground the measurable ones with tools, drop what doesn't hold up, and add continuity only as "
            "progress/regression on things you can actually hear or measure in this take.\n"
        )
    contents.extend([
        "# Recording briefing\n\n"
        f"Repertoire: {manifest.repertoire or '(unknown)'}\n"
        f"Movement: {manifest.movement or '(unknown)'}\n"
        f"Instrument: {manifest.instrument or manifest.instrument_profile or '(unspecified)'}\n"
        f"Measures: {manifest.metadata.get('first_measure')}–{manifest.metadata.get('last_measure')}\n"
        f"Student notes: {(manifest.notes or '(none)').strip()}\n",
        "# Your memory of this student (tendencies from prior takes — things to check, not facts about today)\n\n" + (prior_context or "(no prior lessons)") + "\n",
        "# Recording (audio)\n",
    ])

    audio_part = _file_part(storage, provider, audio_key, "audio/wav", config=config, uploaded=uploaded)
    if audio_part is not None:
        contents.append(audio_part)
    else:
        contents.append({"mime_type": "audio/wav", "data": storage.read_bytes(audio_key), "label": "lesson-audio"})

    contents.append("\n# Score (the printed passage you are reviewing)\n")
    band_images: list[tuple[str, bytes]] = []
    try:
        from masterclass.engine.score_images import build_played_range_score_images
        band_images = build_played_range_score_images(storage=storage, manifest=manifest, score_map=score_map)
    except Exception:
        band_images = []
    if band_images:
        for label, png in band_images[: config.max_score_pages]:
            contents.append(label)
            contents.append({"mime_type": "image/png", "data": png, "label": label})
    else:
        # Fallback: legacy per-system page images / raw page rasters.
        score_image_keys = _score_image_keys(storage, store, manifest, score_map)
        if score_image_keys:
            for index, key in enumerate(score_image_keys[: config.max_score_pages], start=1):
                contents.append(f"score image {index}: {key.rsplit('/', 1)[-1]}")
                part = _file_part(storage, provider, key, "image/png", config=config, uploaded=uploaded)
                contents.append(part if part is not None else {"mime_type": "image/png", "data": storage.read_bytes(key), "label": f"score-{index}"})
        elif score_pages:
            if score_layout:
                contents.append("\n--- score layout ---\n" + json.dumps(score_layout, indent=2))
            for index, png in enumerate(score_pages[: config.max_score_pages], start=1):
                contents.append({"mime_type": "image/png", "data": png, "label": f"score-page-{index}"})
        else:
            contents.append("(no score images available)\n")

    contents.append("\n# Sample video frames (for technique/visual observations)\n")
    frame_keys = _frame_keys(storage, manifest, config.max_video_frames)
    for index, key in enumerate(frame_keys, start=1):
        contents.append(f"video frame {index}: {key.rsplit('/', 1)[-1]}")
        part = _file_part(storage, provider, key, "image/jpeg", config=config, uploaded=uploaded)
        contents.append(part if part is not None else {"mime_type": "image/jpeg", "data": storage.read_bytes(key), "label": f"frame-{index}"})
    if not frame_keys:
        contents.append("(no frames available)\n")

    contents.append("\n# Score note inventory (for note_id citations in your final output)\n\n" + (inventory or "(no score note inventory available)") + "\n")
    contents.append(
        "# Your task\n\n"
        "Listen to the recording. Examine the score. **Examine the video frames** above — they are not decoration; "
        "comment on what you see (hand position, fingering, posture, pedaling, bow technique, etc.) when something is genuinely visible. "
        "Use `get_frames` to extract additional frames at any moment of interest (e.g. around tricky passages or suspicious sounds). "
        "Use investigation tools to fact-check measurable claims. "
        "Then produce the final v2 `comments_enriched.json` as a single JSON code block. "
        "The JSON must include `summary`, `lesson`, `progress_notes`, `measure_timestamps`, and `comments`; "
        "each comment must include `references` with measure/beat/note_name/page/system_index/note_id when possible. "
        "Aim for 5-12 tool calls. For `comments`, give ONE comment per gesture in your first-listen walkthrough, in "
        "performance order — typically 12-25 comments, a continuous masterclass tour, not a sparse fault list. Tag "
        "each comment `comment_type`: `interpretive` (coaching or praise about a real gesture — most comments) or "
        "`diagnostic` (a measurable defect you confirmed with a tool or can clearly see in the score image), and "
        "`valence`: `praise` | `refine` | `critique`. Keep praise comments (use severity `info`); they make the lesson "
        "feel real. Include at least one technique/visual comment if anything is visible in the frames."
    )
    return contents


def _run_musical_pass(
    *,
    storage: ObjectStorage,
    store: SessionStore,
    manifest: SessionManifest,
    provider: LlmProvider,
    config: TeachConfig,
    profile: Any,
    score_map: dict[str, Any],
    audio_key: str,
    uploaded: list[Any],
) -> tuple[str, Any]:
    del store
    try:
        first_measure = manifest.metadata.get("first_measure")
        last_measure = manifest.metadata.get("last_measure")
        if first_measure is None and score_map:
            first_measure = score_map.get("first_measure")
        if last_measure is None and score_map:
            last_measure = score_map.get("last_measure")

        contents: list[Any] = [
            "# Recording briefing\n\n"
            f"Repertoire: {manifest.repertoire or '(unknown)'}\n"
            f"Movement: {manifest.movement or '(unknown)'}\n"
            f"Instrument: {manifest.instrument or manifest.instrument_profile or profile.instrument or '(unspecified)'}\n"
            f"Measures: {first_measure}-{last_measure}\n"
            f"Student notes: {(manifest.notes or '(none)').strip()}\n",
        ]

        contents.append("# Score (the printed passage)\n")
        try:
            from masterclass.engine.score_images import build_played_range_score_images
            band_images = build_played_range_score_images(storage=storage, manifest=manifest, score_map=score_map)
        except Exception:
            band_images = []
        for label, png in band_images[: config.max_score_pages]:
            contents.append(label)
            contents.append({"mime_type": "image/png", "data": png, "label": label})

        contents.append("# Recording (audio)\n")
        audio_part = _file_part(storage, provider, audio_key, "audio/wav", config=config, uploaded=uploaded)
        if audio_part is not None:
            contents.append(audio_part)
        else:
            contents.append({"mime_type": "audio/wav", "data": storage.read_bytes(audio_key), "label": "lesson-audio"})

        contents.append("# Sample video frames\n")
        for index, key in enumerate(_frame_keys(storage, manifest, config.max_video_frames), start=1):
            contents.append(f"video frame {index}: {key.rsplit('/', 1)[-1]}")
            part = _file_part(storage, provider, key, "image/jpeg", config=config, uploaded=uploaded)
            contents.append(part if part is not None else {"mime_type": "image/jpeg", "data": storage.read_bytes(key), "label": f"frame-{index}"})

        contents.append(
            "# Your task\n\n"
            "This is your first listen. React as described in your instructions: give your honest musical assessment now."
        )
        text, usage, _tool_calls = provider.generate_with_tools(
            model=config.musical_pass_model or config.model,
            system_instruction=musical_system_instruction_for_profile(profile),
            contents=contents,
            tools=[],
            max_tool_calls=0,
            tool_executor=None,
        )
        return (text or "").strip(), usage
    except Exception:
        return "", None


def _file_part(
    storage: ObjectStorage,
    provider: LlmProvider,
    key: str,
    mime_type: str,
    *,
    config: TeachConfig,
    uploaded: list[Any],
) -> Any | None:
    if not config.use_files_api or provider.provider_name == "dry-run":
        return None
    path = _local_path(storage, key)
    if path is None or not path.exists():
        return None
    try:
        from google import genai
        from google.genai import types
    except ImportError:
        return None
    api_key = getattr(provider, "api_key", None) or os.environ.get("GEMINI_API_KEY")
    if not api_key:
        return None
    client = genai.Client(api_key=str(api_key), http_options=types.HttpOptions(timeout=90_000))
    uploaded_file = client.files.upload(file=str(path), config={"mime_type": mime_type})
    uploaded.append((client, uploaded_file))
    return uploaded_file


def _delete_uploaded_files(uploaded: list[Any]) -> None:
    for client, file_obj in uploaded:
        try:
            client.files.delete(name=file_obj.name)
        except Exception:
            pass


def _local_path(storage: ObjectStorage, key: str) -> Path | None:
    resolver = getattr(storage, "resolve_local_path", None)
    if callable(resolver):
        try:
            return Path(resolver(key))
        except Exception:
            return None
    return None


def _read_score_map(storage: ObjectStorage, store: SessionStore, manifest: SessionManifest) -> dict[str, Any]:
    for key in (manifest.artifacts.get("score/score_map.json"), store.artifact_key(manifest.session, "score/score_map.json")):
        if key and storage.exists(key):
            return storage.read_json(key)
    return {}


def _build_student_memory(
    storage: ObjectStorage,
    manifest: SessionManifest,
) -> str:
    """Synthesize prior lessons into MEMORY ABOUT THE STUDENT — durable traits and
    tendencies, not verbatim measure-anchored comments.

    A real teacher coming back to a student remembers "they tend to rush fast
    runs" or "their trills can get frantic" — student-level tendencies they LISTEN
    FOR — not "m.5 beat 2 was sharp". Feeding the raw per-measure prior comments
    made the model affinitize to that text and transplant a past defect (a trill in
    an earlier take's m.8) onto an unrelated note here. So we abstract: aggregate the
    recurring development *themes* and noted strengths across takes, and frame them
    explicitly as MEMORY to be checked — with permission to report improvement or
    simply not mention a tendency that isn't present today.
    """
    key = manifest.artifacts.get("context/prior_lessons.json")
    if not (key and storage.exists(key)):
        return "(no prior lessons — this is the first take of this piece)"
    try:
        data = storage.read_json(key)
    except Exception:
        return "(prior context unreadable)"
    lessons = data.get("lessons") or []
    if not lessons:
        return "(no prior lessons — this is the first take of this piece)"

    ordered = sorted(lessons, key=lambda l: str(l.get("created_at") or ""))

    def _norm(text: str) -> str:
        return " ".join(str(text).strip().lower().split())

    # Aggregate recurring development themes (areas_to_develop focuses) across takes.
    theme_count: dict[str, int] = {}
    theme_display: dict[str, str] = {}
    theme_priority: dict[str, str] = {}
    for lesson in ordered:
        prior_lesson = lesson.get("lesson") or {}
        for a in (prior_lesson.get("areas_to_develop") or []):
            focus = (a.get("focus") if isinstance(a, dict) else a) or ""
            focus = str(focus).strip()
            if not focus:
                continue
            k = _norm(focus)
            theme_count[k] = theme_count.get(k, 0) + 1
            theme_display.setdefault(k, focus)
            if isinstance(a, dict) and a.get("priority"):
                theme_priority[k] = str(a.get("priority"))

    # Aggregate noted strengths (what_works) across takes, deduped.
    strengths: list[str] = []
    seen_str: set[str] = set()
    for lesson in ordered:
        prior_lesson = lesson.get("lesson") or {}
        for item in (prior_lesson.get("what_works") or []):
            s = str(item).strip()
            if s and _norm(s) not in seen_str:
                seen_str.add(_norm(s))
                strengths.append(s)

    recent = ordered[-1]
    recent_when = (recent.get("created_at") or "")[:10] or "(unknown date)"
    recent_summary = str(recent.get("summary") or "").strip()

    lines: list[str] = []
    lines.append(
        f"This is take #{len(ordered) + 1} of this piece with this student. "
        "The notes below are your MEMORY of working with them on prior takes — tendencies and themes, "
        "NOT facts about today's performance."
    )
    lines.append("")
    if theme_count:
        lines.append("Tendencies you've been developing together (most persistent first — things to LISTEN FOR, not assume):")
        for k, _cnt in sorted(theme_count.items(), key=lambda kv: -kv[1]):
            takes = theme_count[k]
            pri = theme_priority.get(k)
            tag = f" [{pri} priority]" if pri else ""
            seen_note = f" (came up in {takes} prior take{'s' if takes != 1 else ''})"
            lines.append(f"  - {theme_display[k]}{tag}{seen_note}")
        lines.append("")
    if strengths:
        lines.append("Strengths you've noted before:")
        for s in strengths[:8]:
            lines.append(f"  - {s}")
        lines.append("")
    if recent_summary:
        lines.append(f"Your overall read after the most recent take ({recent_when}): {recent_summary}")
        lines.append("")
    lines.append(
        "How to use this memory (IMPORTANT):\n"
        "- This is MEMORY, not a description of today. Do NOT assume any of these tendencies is present in this take.\n"
        "- Listen first (your first-listen assessment above is what you actually heard today). Where a remembered "
        "tendency GENUINELY appears, address it — and say whether it has improved, stayed the same, or regressed since.\n"
        "- Where a remembered tendency does NOT appear today, it is GOOD to say so (note the improvement in what_works) "
        "or simply not mention it. You are free to decide a past issue is resolved.\n"
        "- NEVER assert a remembered issue on a specific note or measure unless you actually hear/see/measure it there "
        "in THIS take. A memory that 'trills can get frantic' is not evidence that any particular note here has a trill "
        "or that it was rushed — only your ears and tools for THIS take are."
    )
    return "\n".join(lines).strip()


def _score_image_keys(storage: ObjectStorage, store: SessionStore, manifest: SessionManifest, score_map: dict[str, Any]) -> list[str]:
    from masterclass.core.played_range import derive_played_range
    played_range = derive_played_range(manifest, None)
    keys: list[str] = []
    seen: set[str] = set()
    systems = score_map.get("systems") or []
    systems = sorted((s for s in systems if isinstance(s, dict)), key=lambda s: (int(s.get("page") or 0), int(s.get("system_on_page") or 0)))
    for system in systems:
        # Defense-in-depth: even though _layout_systems is supposed to
        # pre-filter to the played range, double-check here so an upstream
        # bug can't sneak an unplayed-page image into the prompt.
        sys_first = system.get("first_measure")
        sys_last = system.get("last_measure")
        try:
            if sys_first is not None and sys_last is not None:
                lo, hi = int(sys_first), int(sys_last)
                if hi < played_range.first_measure or lo > played_range.last_measure:
                    continue
        except (TypeError, ValueError):
            pass
        rel = system.get("image")
        key = manifest.artifacts.get(str(rel)) if rel else None
        if not key and rel:
            key = store.artifact_key(manifest.session, str(rel))
        if key and key not in seen and storage.exists(key):
            keys.append(key)
            seen.add(key)
    return keys


def _frame_keys(storage: ObjectStorage, manifest: SessionManifest, limit: int) -> list[str]:
    keys = [str(k) for k in (manifest.metadata.get("frames") or []) if isinstance(k, str)]
    if not keys:
        prefix = f"tenant/{manifest.session.tenant_id}/users/{manifest.session.user_id}/sessions/{manifest.session.session_id}/artifacts/frames"
        keys = sorted(storage.list_keys(prefix))
    return [k for k in keys if k.lower().endswith((".jpg", ".jpeg", ".png")) and storage.exists(k)][:limit]


def _extract_json_block(text: str) -> dict[str, Any] | None:
    import re

    for pattern in (r"```json\s*(\{.*?\})\s*```", r"```\s*(\{.*?\})\s*```"):
        match = re.search(pattern, text or "", re.DOTALL)
        if match:
            try:
                return json.loads(match.group(1))
            except json.JSONDecodeError:
                pass
    start = (text or "").find("{")
    if start < 0:
        return None
    depth = 0
    in_string = False
    escape = False
    for i in range(start, len(text)):
        ch = text[i]
        if in_string:
            escape = (not escape and ch == "\\")
            if ch == '"' and not escape:
                in_string = False
            elif ch != "\\":
                escape = False
            continue
        if ch == '"':
            in_string = True
        elif ch == "{":
            depth += 1
        elif ch == "}":
            depth -= 1
            if depth == 0:
                try:
                    return json.loads(text[start : i + 1])
                except json.JSONDecodeError:
                    return None
    return None


def _validate_teach_response(result: dict[str, Any]) -> None:
    missing = [field for field in ("lesson", "comments", "progress_notes") if field not in result]
    if missing:
        raise ValueError(f"teacher JSON missing required fields: {', '.join(missing)}")
    if not isinstance(result.get("lesson"), dict):
        raise ValueError("teacher JSON field `lesson` must be an object")
    if not isinstance(result.get("comments"), list):
        raise ValueError("teacher JSON field `comments` must be a list")
    for index, comment in enumerate(result.get("comments") or [], start=1):
        if isinstance(comment, dict) and "references" not in comment and "note_refs" not in comment:
            raise ValueError(f"teacher JSON comment {index} missing references")


_CHORD_MARKER_RE = re.compile(r"\[chord:\s*([^\]]+?)\s*\]", re.IGNORECASE)

# Detect a chord NAME (root + quality) in prose, e.g. "F major", "B diminished 7th",
# "Eb major", "F-sharp dominant 7". Root must be uppercase A-G to avoid matching
# ordinary English ("a minor adjustment", "the major themes").
_CHORD_NAME_RE = re.compile(
    r"\b([A-G](?:#|b|\u266f|\u266d|-sharp|-flat)?)\s+"
    r"((?:half-)?(?:major|minor|diminished|augmented|dominant)(?:\s*(?:7th|9th|6th|7|9|6))?"
    r"|dim7|maj7|min7|m7b5|dom7)\b"
)


def _detect_chord_names(text: str) -> list[str]:
    if not text:
        return []
    seen: list[str] = []
    for m in _CHORD_NAME_RE.finditer(text):
        phrase = f"{m.group(1)} {m.group(2)}".strip()
        if phrase not in seen:
            seen.append(phrase)
    return seen


def _strip_chord_markers(text: str) -> str:
    """Unwrap any leftover Pass-1 `[chord: NAME]` markers to plain `NAME`.

    Pass 2 is told to resolve every marker via identify_chord and emit the
    verified name; this is a defensive net so the raw marker syntax never
    reaches the player if the model forgets to unwrap one.
    """
    if not text or "[chord:" not in text.lower():
        return text
    return _CHORD_MARKER_RE.sub(r"\1", text)


def _normalize_comments(raw: list[Any]) -> list[dict[str, Any]]:
    import logging
    log = logging.getLogger("masterclass.engine.teach_lesson")
    out: list[dict[str, Any]] = []
    for index, entry in enumerate(raw, start=1):
        if not isinstance(entry, dict):
            continue
        start = _as_float(entry.get("start", entry.get("start_sec")), 0.0) or 0.0
        end = _as_float(entry.get("end", entry.get("end_sec")), max(start + 2.0, start)) or max(start + 2.0, start)
        provenance = entry.get("provenance") or []
        summary = _strip_chord_markers(str(entry.get("summary") or entry.get("title") or "").strip())
        text = _strip_chord_markers(str(entry.get("text") or entry.get("message") or "").strip())
        comment: dict[str, Any] = {
            "id": str(entry.get("id") or f"g_{index:03d}"),
            "start": round(max(0.0, start), 3),
            "end": round(max(start, end), 3),
            "measure": entry.get("measure"),
            "beat": entry.get("beat"),
            "category": entry.get("category") or "interpretation",
            "comment_type": (str(entry.get("comment_type") or "").strip().lower() or ("diagnostic" if (provenance and any("tool:" in str(p) for p in provenance)) else "interpretive")),
            "valence": (str(entry.get("valence") or "").strip().lower() or "refine"),
            "severity": entry.get("severity") or "warn",
            "summary": summary,
            "text": text,
            "confidence": entry.get("confidence") or "medium",
            "evidence_ref": entry.get("evidence_ref"),
            "provenance": provenance,
            "references": _normalize_references(entry.get("references") or entry.get("note_refs") or []),
            "note_refs": entry.get("note_refs") or [],
        }
        # Flag (non-destructively) any chord NAME not backed by an identify_chord
        # call in this comment's provenance, for review/observability.
        chord_names = _detect_chord_names(f"{summary} {text}")
        if chord_names and not any("identify_chord" in str(p) for p in provenance):
            comment["ungrounded_chord_names"] = chord_names
            log.warning(
                "teach: comment %s names chord(s) %s without identify_chord grounding (measure=%s)",
                comment["id"], chord_names, comment.get("measure"),
            )
        out.append(comment)
    out.sort(key=lambda c: c["start"])
    return out


def _resolve_comment_timestamps(
    comments: list[dict[str, Any]],
    score_map: dict[str, Any] | None,
) -> list[dict[str, Any]]:
    """Replace Gemini-guessed start/end with real performed times from score_map.

    For each comment, look up measure+beat in score_map["notes"] to find
    the real perf_time.  If Gemini provided start/end and we can't resolve,
    keep Gemini's values as fallback.
    """
    if not score_map:
        return comments
    notes = score_map.get("notes") or []
    # Build lookup: (measure, rounded_beat) -> perf_time
    perf_by_loc: dict[tuple[int, float], float] = {}
    for n in notes:
        m = n.get("midi_measure") or n.get("measure")
        b = n.get("beat_in_bar")
        pt = n.get("perf_time")
        if m is not None and b is not None and pt is not None:
            perf_by_loc[(int(m), round(float(b), 2))] = float(pt)

    for c in comments:
        measure = c.get("measure")
        if measure is None:
            continue
        # Try exact match first
        key = (int(measure), round(float(c.get("beat") or 1.0), 2))
        resolved = perf_by_loc.get(key)
        if resolved is None:
            # Fallback: any note in this measure, take earliest
            bar_times = [v for (m, _), v in perf_by_loc.items() if m == int(measure)]
            resolved = min(bar_times) if bar_times else None
        if resolved is not None:
            c["start"] = round(resolved, 3)
            # end = start of next measure or start + 2s
            next_bar_times = [v for (m, _), v in perf_by_loc.items() if m == int(measure) + 1]
            c["end"] = round(min(next_bar_times) if next_bar_times else resolved + 2.0, 3)
    return comments


def _normalize_references(raw: Any) -> list[dict[str, Any]]:
    refs: list[dict[str, Any]] = []
    if not isinstance(raw, list):
        return refs
    for ref in raw:
        if isinstance(ref, str):
            refs.append({"note_id": ref})
            continue
        if not isinstance(ref, dict):
            continue
        refs.append({
            "measure": ref.get("measure", ref.get("midi_measure")),
            "beat": ref.get("beat", ref.get("beat_in_bar")),
            "note_name": (ref.get("note_name") or ref.get("pitch_name") or ref.get("name") or "").strip() or None,
            "page": ref.get("page"),
            "system_index": ref.get("system_index", ref.get("system_on_page")),
            "hand": (ref.get("hand") or "").strip() or None,
            "note_id": ref.get("note_id"),
        })
    return refs


def _normalize_measure_timestamps(raw: Any) -> list[dict[str, float]]:
    pairs: list[tuple[int, float]] = []
    if isinstance(raw, dict):
        iterator = raw.items()
        for k, v in iterator:
            try:
                pairs.append((int(k), float(v)))
            except (TypeError, ValueError):
                continue
    elif isinstance(raw, list):
        for entry in raw:
            if not isinstance(entry, dict):
                continue
            try:
                pairs.append((int(entry.get("measure")), float(entry.get("start", entry.get("start_seconds")))))
            except (TypeError, ValueError):
                continue
    deduped: dict[int, float] = {}
    for measure, start in sorted(pairs):
        deduped.setdefault(measure, start)
    return [{"measure": m, "start": round(max(0.0, s), 3)} for m, s in sorted(deduped.items())]


def _turn_count(tool_calls: list[dict[str, Any]]) -> int:
    if not tool_calls:
        return 1
    return int(max((c.get("turn") or 0) for c in tool_calls) or 0) + 1


def _score_image_count(contents: list[Any]) -> int:
    return sum(
        1
        for part in contents
        if (isinstance(part, dict) and str(part.get("mime_type", "")).startswith("image/"))
        or (getattr(part, "mime_type", "") or "").startswith("image/")
    )


def _as_int(*values: Any) -> int | None:
    for value in values:
        if value is None:
            continue
        try:
            return int(value)
        except (TypeError, ValueError):
            continue
    return None


def _as_float(value: Any, default: float | None = None) -> float | None:
    try:
        return float(value)
    except (TypeError, ValueError):
        return default

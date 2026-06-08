from __future__ import annotations

from masterclass.agent.dry_run import DryRunLlmProvider
from masterclass.engine.instruments import load_instrument_profile, musical_system_instruction_for_profile
from masterclass.engine.teach_lesson import TeachConfig, _build_user_contents
from tests.conftest import make_session_manifest, tiny_audio_wav


def test_musical_system_instruction_formats_violin_profile() -> None:
    instruction = musical_system_instruction_for_profile(load_instrument_profile("violin_solo"))

    assert "first listen" in instruction.lower()
    assert "violin" in instruction.lower()


def test_build_user_contents_includes_first_listen_section(
    local_storage,
    session_store,
    tenant_ctx,
) -> None:
    manifest = make_session_manifest(
        local_storage,
        session_store,
        tenant_ctx,
        artifacts={"artifacts/audio.wav": tiny_audio_wav(duration_sec=0.2)},
        metadata={"first_measure": 1, "last_measure": 2},
    )
    contents = _build_user_contents(
        storage=local_storage,
        store=session_store,
        manifest=manifest,
        provider=DryRunLlmProvider(),
        config=TeachConfig(max_score_pages=0, max_video_frames=0, use_files_api=False),
        audio_key=manifest.artifacts["artifacts/audio.wav"],
        score_map={},
        evidence_digest="test evidence",
        inventory="",
        prior_context="",
        score_pages=[],
        score_layout=[],
        uploaded=[],
        first_listen="OVERALL: lovely tone",
    )

    text = "\n".join(part for part in contents if isinstance(part, str))
    assert "first-listen musical assessment" in text
    assert "OVERALL: lovely tone" in text

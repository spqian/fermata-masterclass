"""Unit tests for the Audiveris OMR wrapper performance knobs.

Audiveris itself isn't installed in the unit-test env, so these tests
exercise the JVM-flag and replica-wide JVM concurrency guard at the
module level, without actually spawning a Java subprocess.
"""
from __future__ import annotations

import threading
import time

import pytest


@pytest.fixture(autouse=True)
def _reset_semaphore(monkeypatch):
    """The JVM permit semaphore is module-level and lazily constructed
    based on env, so each test must start from a clean slate."""
    from masterclass.engine import audiveris_omr as ao
    monkeypatch.setattr(ao, "_jvm_semaphore", None)
    yield
    monkeypatch.setattr(ao, "_jvm_semaphore", None)


def test_jvm_perf_flags_default():
    from masterclass.engine.audiveris_omr import _jvm_perf_flags

    flags = _jvm_perf_flags()
    assert "-Xmx2g" in flags
    assert "-XX:+UseG1GC" in flags
    assert "-XX:+UseStringDeduplication" in flags
    # We deliberately avoid AlwaysPreTouch + -Xms to keep startup snappy
    # in a container with multiple parallel JVMs.
    assert not any("AlwaysPreTouch" in f for f in flags)
    assert not any(f.startswith("-Xms") for f in flags)


def test_jvm_perf_flags_env_override(monkeypatch):
    from masterclass.engine.audiveris_omr import _jvm_perf_flags

    monkeypatch.setenv("MASTERCLASS_AUDIVERIS_JVM_OPTS", "-Xmx3g -Xss1m")
    assert _jvm_perf_flags() == ["-Xmx3g", "-Xss1m"]


def test_audiveris_command_includes_jvm_flags(tmp_path):
    from masterclass.engine.audiveris_omr import _audiveris_command

    java_exe = tmp_path / "java"
    app_dir = tmp_path / "app"
    cmd = _audiveris_command(java_exe, app_dir)
    # ordering: [java, *jvm_flags, "-cp", "...", "Audiveris"]
    assert cmd[0] == str(java_exe)
    assert "-Xmx2g" in cmd
    assert cmd[-1] == "Audiveris"
    cp_idx = cmd.index("-cp")
    assert cp_idx > 1  # at least one JVM flag was inserted before -cp


def test_max_concurrent_jvms_default():
    from masterclass.engine.audiveris_omr import _max_concurrent_jvms
    assert _max_concurrent_jvms() == 2


def test_max_concurrent_jvms_env_override(monkeypatch):
    from masterclass.engine.audiveris_omr import _max_concurrent_jvms

    monkeypatch.setenv("MASTERCLASS_AUDIVERIS_MAX_JVMS_PER_REPLICA", "4")
    assert _max_concurrent_jvms() == 4


def test_max_concurrent_jvms_invalid_value_falls_back(monkeypatch):
    from masterclass.engine.audiveris_omr import _max_concurrent_jvms

    monkeypatch.setenv("MASTERCLASS_AUDIVERIS_MAX_JVMS_PER_REPLICA", "abc")
    assert _max_concurrent_jvms() == 2
    monkeypatch.setenv("MASTERCLASS_AUDIVERIS_MAX_JVMS_PER_REPLICA", "0")
    # zero is unhelpful; clamp to at least 1
    assert _max_concurrent_jvms() == 1


def test_jvm_semaphore_serializes_beyond_cap(monkeypatch):
    """When the cap is N, a (N+1)-th acquirer must wait until somebody
    releases. We verify this by overlapping acquires from threads and
    measuring that the third one only proceeds after a release."""
    from masterclass.engine import audiveris_omr as ao

    monkeypatch.setenv("MASTERCLASS_AUDIVERIS_MAX_JVMS_PER_REPLICA", "2")

    started_at: dict[int, float] = {}
    released_event = threading.Event()
    proceed = threading.Event()

    def worker(idx: int):
        sem = ao._acquire_jvm_slot()
        started_at[idx] = time.perf_counter()
        if idx in (0, 1):
            # first two hold their slot until told to release
            proceed.wait(timeout=2)
        sem.release()
        if idx == 0:
            released_event.set()

    threads = [threading.Thread(target=worker, args=(i,)) for i in range(3)]
    for t in threads:
        t.start()

    # let the first two grab slots
    time.sleep(0.1)
    assert 0 in started_at and 1 in started_at, "first two slots should be claimed immediately"
    assert 2 not in started_at, "third worker must block until a slot frees"

    # release the first two; third should now proceed
    proceed.set()
    for t in threads:
        t.join(timeout=2)
    assert 2 in started_at, "third worker eventually got a slot"
    assert started_at[2] >= started_at[0]

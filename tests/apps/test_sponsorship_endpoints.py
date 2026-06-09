"""Endpoint + authz tests for the sponsorship API.

Stands up the real FastAPI app via TestClient, overrides tenant_from_header
with a switchable identity so we can act as a teacher or a student, and seeds
profiles/keys directly through the same local storage the app uses.
"""
from __future__ import annotations

from pathlib import Path

import pytest


@pytest.fixture
def sp_client(tmp_path, monkeypatch):
    from cryptography.fernet import Fernet

    monkeypatch.setenv("MASTERCLASS_STORAGE_BACKEND", "local")
    monkeypatch.setenv("MASTERCLASS_LOCAL_ADLS_ROOT", str(tmp_path / "adls"))
    monkeypatch.setenv("MASTERCLASS_LLM_PROVIDER", "dry-run")
    monkeypatch.setenv("MASTERCLASS_KEY_ENCRYPTION_KEY", Fernet.generate_key().decode("ascii"))
    monkeypatch.setenv("MASTERCLASS_SESSION_SECRET", "s" * 48)
    monkeypatch.setenv("MASTERCLASS_SPONSORSHIP_ENABLED", "true")

    from fastapi.testclient import TestClient
    from masterclass.apps.api import main as api_main
    from masterclass.core.models import TenantContext
    from masterclass.core.user_profiles import UserProfile, UserProfileStore
    from masterclass.storage.local import LocalObjectStorage

    app = api_main.create_app()

    current = {"user": "teacher-1"}

    def _stub_tenant():
        return TenantContext(tenant_id=current["user"], user_id=current["user"])

    for route in app.routes:
        deps = getattr(getattr(route, "dependant", None), "dependencies", None) or []
        for dep in deps:
            call = getattr(dep, "call", None)
            if call is not None and getattr(call, "__name__", "") == "tenant_from_header":
                app.dependency_overrides[call] = _stub_tenant

    storage = LocalObjectStorage(Path(str(tmp_path / "adls")))
    profiles = UserProfileStore(storage)
    # Seed a teacher (with key) and two students.
    for uid, name, key in [
        ("teacher-1", "Ms. Teacher", "TEACHERKEY"),
        ("teacher-2", "Other Teacher", "OTHERKEY"),
        ("student-1", "Student One", None),
        ("student-2", "Student Two", None),
    ]:
        profiles.upsert(UserProfile(google_sub=uid, email=f"{uid}@x.com", display_name=name))
        if key:
            profiles.set_gemini_key(uid, key)

    client = TestClient(app)
    client.as_user = lambda u: current.__setitem__("user", u)  # type: ignore[attr-defined]
    yield client


def _mint(client, **body) -> dict:
    resp = client.post("/api/sponsorships/invites", json=body or {})
    assert resp.status_code == 200, resp.text
    return resp.json()


def test_teacher_without_key_cannot_invite(sp_client):
    sp_client.as_user("student-1")  # student has no key
    resp = sp_client.post("/api/sponsorships/invites", json={})
    assert resp.status_code == 402


def test_mint_list_and_redeem_flow(sp_client):
    sp_client.as_user("teacher-1")
    minted = _mint(sp_client, label="Fall", max_redemptions=5, daily_lesson_cap=3)
    url = minted["url"]
    assert "/redeem?invite=" in url
    token = url.split("invite=", 1)[1]

    # list shows it
    lst = sp_client.get("/api/sponsorships/invites").json()["invites"]
    assert len(lst) == 1 and lst[0]["seats_remaining"] == 5

    # student previews (state unchanged) then redeems
    sp_client.as_user("student-1")
    prev = sp_client.get(f"/api/sponsorships/redeem/preview?invite={token}")
    assert prev.status_code == 200
    assert prev.json()["teacher_name"] == "Ms. Teacher"

    red = sp_client.post("/api/sponsorships/redeem", json={"invite": token})
    assert red.status_code == 200, red.text
    assert red.json()["lessons_remaining_today"] == 3

    me = sp_client.get("/api/sponsorships/me").json()
    assert me["sponsored"] is True and me["teacher_name"] == "Ms. Teacher"

    # teacher sees the student
    sp_client.as_user("teacher-1")
    students = sp_client.get("/api/sponsorships/students").json()["students"]
    assert [s["student_id"] for s in students] == ["student-1"]
    assert students[0]["name"] == "Student One"


def test_self_invite_rejected(sp_client):
    sp_client.as_user("teacher-1")
    token = _mint(sp_client)["url"].split("invite=", 1)[1]
    resp = sp_client.post("/api/sponsorships/redeem", json={"invite": token})
    assert resp.status_code == 400


def test_forged_token_rejected(sp_client):
    sp_client.as_user("student-1")
    assert sp_client.get("/api/sponsorships/redeem/preview?invite=garbage").status_code == 400
    assert sp_client.post("/api/sponsorships/redeem", json={"invite": "garbage"}).status_code == 400


def test_idor_other_teacher_cannot_revoke_invite(sp_client):
    sp_client.as_user("teacher-1")
    invite_id = _mint(sp_client)["invite"]["invite_id"]
    sp_client.as_user("teacher-2")
    resp = sp_client.post(f"/api/sponsorships/invites/{invite_id}/revoke")
    assert resp.status_code == 404  # hidden from non-owner


def test_idor_other_teacher_cannot_revoke_student(sp_client):
    sp_client.as_user("teacher-1")
    token = _mint(sp_client)["url"].split("invite=", 1)[1]
    sp_client.as_user("student-1")
    sp_client.post("/api/sponsorships/redeem", json={"invite": token})
    sp_client.as_user("teacher-2")
    resp = sp_client.delete("/api/sponsorships/students/student-1")
    assert resp.status_code == 400  # not your student


def test_student_leave_then_responsor(sp_client):
    sp_client.as_user("teacher-1")
    token = _mint(sp_client)["url"].split("invite=", 1)[1]
    sp_client.as_user("student-1")
    sp_client.post("/api/sponsorships/redeem", json={"invite": token})
    assert sp_client.post("/api/sponsorships/me/leave").json()["left"] is True
    assert sp_client.get("/api/sponsorships/me").json()["sponsored"] is False


def test_revoked_invite_preview_410(sp_client):
    sp_client.as_user("teacher-1")
    res = _mint(sp_client)
    invite_id = res["invite"]["invite_id"]
    token = res["url"].split("invite=", 1)[1]
    sp_client.post(f"/api/sponsorships/invites/{invite_id}/revoke")
    sp_client.as_user("student-1")
    assert sp_client.get(f"/api/sponsorships/redeem/preview?invite={token}").status_code == 410


def test_disabled_kill_switch_hides_endpoints(sp_client, monkeypatch):
    monkeypatch.setenv("MASTERCLASS_SPONSORSHIP_ENABLED", "false")
    sp_client.as_user("teacher-1")
    assert sp_client.get("/api/sponsorships/invites").status_code == 404


def _new_lesson_for(tmp_path, user_id: str) -> str:
    from masterclass.core.models import TenantContext
    from masterclass.core.sessions import SessionStore
    from masterclass.storage.local import LocalObjectStorage
    store = SessionStore(LocalObjectStorage(Path(str(tmp_path / "adls"))))
    m = store.create(TenantContext(user_id, user_id), repertoire="Test")
    return m.session.session_id


def _no_threads(monkeypatch):
    import threading

    class _NoThread:
        def __init__(self, *a, **k):
            pass

        def start(self):
            pass

    monkeypatch.setattr(threading, "Thread", _NoThread)


def test_daily_cap_charged_and_enforced_over_http(sp_client, tmp_path, monkeypatch):
    _no_threads(monkeypatch)  # rerun spawns a background pipeline; stub it out
    sp_client.as_user("teacher-1")
    token = _mint(sp_client, daily_lesson_cap=2)["url"].split("invite=", 1)[1]
    sp_client.as_user("student-1")
    sp_client.post("/api/sponsorships/redeem", json={"invite": token})

    # rerun is a billable lesson-run endpoint and charges the daily cap.
    lesson_id = _new_lesson_for(tmp_path, "student-1")
    assert sp_client.post(f"/lessons/{lesson_id}/rerun").status_code == 200
    assert sp_client.post(f"/lessons/{lesson_id}/rerun").status_code == 200
    r = sp_client.post(f"/lessons/{lesson_id}/rerun")
    assert r.status_code == 429, r.text  # over the teacher's daily cap

    sp_client.as_user("teacher-1")
    students = sp_client.get("/api/sponsorships/students").json()["students"]
    assert students[0]["lessons_today"] == 2
    assert students[0]["lessons_remaining_today"] == 0


def test_student_with_own_key_is_not_capped(sp_client, tmp_path, monkeypatch):
    _no_threads(monkeypatch)
    from masterclass.core.user_profiles import UserProfileStore
    from masterclass.storage.local import LocalObjectStorage
    UserProfileStore(LocalObjectStorage(Path(str(tmp_path / "adls")))).set_gemini_key("student-2", "OWNKEY")

    sp_client.as_user("teacher-1")
    token = _mint(sp_client, daily_lesson_cap=1)["url"].split("invite=", 1)[1]
    sp_client.as_user("student-2")
    # own key takes precedence over sponsorship -> never capped
    sp_client.post("/api/sponsorships/redeem", json={"invite": token})
    lesson_id = _new_lesson_for(tmp_path, "student-2")
    for _ in range(3):
        assert sp_client.post(f"/lessons/{lesson_id}/rerun").status_code == 200

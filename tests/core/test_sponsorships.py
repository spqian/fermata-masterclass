"""Unit tests for the sponsorship state machine + usage caps (core/sponsorships.py)."""
from __future__ import annotations

import pytest

from masterclass.core.sponsorships import (
    AlreadySponsored,
    CapExceeded,
    InviteExpiredError,
    InviteNotFound,
    InviteRevokedError,
    SeatsExhausted,
    SelfInvite,
    SponsorshipStore,
)

TEACHER = "teacher-100"
STUDENT = "student-200"
STUDENT2 = "student-201"


@pytest.fixture
def store(local_storage) -> SponsorshipStore:
    return SponsorshipStore(local_storage)


def test_mint_and_redeem_creates_active_sponsorship(store):
    inv = store.create_invite(teacher_id=TEACHER, label="Fall studio", max_redemptions=5, daily_lesson_cap=3)
    assert inv.seats_remaining == 5
    sp = store.redeem(invite_id=inv.invite_id, student_id=STUDENT)
    assert sp.is_active
    assert sp.teacher_id == TEACHER
    assert sp.daily_lesson_cap == 3
    # seat consumed
    assert store.get_invite(inv.invite_id).redemptions == 1
    # discoverable both directions
    assert store.active_for_student(STUDENT).teacher_id == TEACHER
    assert [s.student_id for s in store.students_for_teacher(TEACHER)] == [STUDENT]


def test_redeem_same_invite_twice_is_idempotent_no_extra_seat(store):
    inv = store.create_invite(teacher_id=TEACHER, max_redemptions=5)
    store.redeem(invite_id=inv.invite_id, student_id=STUDENT)
    store.redeem(invite_id=inv.invite_id, student_id=STUDENT)
    assert store.get_invite(inv.invite_id).redemptions == 1


def test_self_invite_rejected(store):
    inv = store.create_invite(teacher_id=TEACHER)
    with pytest.raises(SelfInvite):
        store.redeem(invite_id=inv.invite_id, student_id=TEACHER)


def test_already_sponsored_by_other_teacher_rejected(store):
    inv_a = store.create_invite(teacher_id=TEACHER)
    inv_b = store.create_invite(teacher_id="teacher-999")
    store.redeem(invite_id=inv_a.invite_id, student_id=STUDENT)
    with pytest.raises(AlreadySponsored):
        store.redeem(invite_id=inv_b.invite_id, student_id=STUDENT)


def test_seat_exhaustion(store):
    inv = store.create_invite(teacher_id=TEACHER, max_redemptions=1)
    store.redeem(invite_id=inv.invite_id, student_id=STUDENT)
    with pytest.raises(SeatsExhausted):
        store.redeem(invite_id=inv.invite_id, student_id=STUDENT2)


def test_revoked_invite_cannot_be_redeemed(store):
    inv = store.create_invite(teacher_id=TEACHER)
    store.revoke_invite(teacher_id=TEACHER, invite_id=inv.invite_id)
    with pytest.raises(InviteRevokedError):
        store.redeem(invite_id=inv.invite_id, student_id=STUDENT)


def test_expired_invite_cannot_be_redeemed(store, local_storage):
    inv = store.create_invite(teacher_id=TEACHER)
    # force expiry into the past
    raw = inv.to_json()
    raw["expires_at"] = "2000-01-01T00:00:00+00:00"
    local_storage.write_json(f"sponsorships/invites/{inv.invite_id}.json", raw)
    with pytest.raises(InviteExpiredError):
        store.preview_invite(inv.invite_id)


def test_unknown_invite_raises_not_found(store):
    with pytest.raises(InviteNotFound):
        store.preview_invite("inv_doesnotexist")


def test_revoke_invite_by_non_owner_is_hidden(store):
    inv = store.create_invite(teacher_id=TEACHER)
    with pytest.raises(InviteNotFound):
        store.revoke_invite(teacher_id="someone-else", invite_id=inv.invite_id)


def test_teacher_revoke_student_deactivates(store):
    inv = store.create_invite(teacher_id=TEACHER)
    store.redeem(invite_id=inv.invite_id, student_id=STUDENT)
    store.revoke_student(teacher_id=TEACHER, student_id=STUDENT)
    assert store.active_for_student(STUDENT) is None
    assert store.students_for_teacher(TEACHER) == []


def test_student_leave_deactivates(store):
    inv = store.create_invite(teacher_id=TEACHER)
    store.redeem(invite_id=inv.invite_id, student_id=STUDENT)
    store.student_leave(STUDENT)
    assert store.active_for_student(STUDENT) is None


def test_leaving_lets_student_be_responsored(store):
    inv_a = store.create_invite(teacher_id=TEACHER)
    inv_b = store.create_invite(teacher_id="teacher-999")
    store.redeem(invite_id=inv_a.invite_id, student_id=STUDENT)
    store.student_leave(STUDENT)
    sp = store.redeem(invite_id=inv_b.invite_id, student_id=STUDENT)
    assert sp.teacher_id == "teacher-999"


def test_daily_cap_enforced_at_boundary(store):
    inv = store.create_invite(teacher_id=TEACHER, daily_lesson_cap=2)
    sp = store.redeem(invite_id=inv.invite_id, student_id=STUDENT)
    assert store.lessons_remaining_today(sp) == 2
    store.check_cap(sp)          # 0 used, ok
    store.record_lesson(sp)      # 1
    store.check_cap(sp)          # 1 used, ok
    store.record_lesson(sp)      # 2 (== cap)
    assert store.lessons_remaining_today(sp) == 0
    with pytest.raises(CapExceeded):
        store.check_cap(sp)


def test_cap_resets_on_a_different_day(store):
    inv = store.create_invite(teacher_id=TEACHER, daily_lesson_cap=1)
    sp = store.redeem(invite_id=inv.invite_id, student_id=STUDENT)
    store.record_lesson(sp)
    with pytest.raises(CapExceeded):
        store.check_cap(sp)
    # a different (past) day's row is independent
    other = store.get_usage(STUDENT, date_utc="20000101")
    assert other["lessons"] == 0


def test_mark_sponsor_key_gone_deactivates(store):
    inv = store.create_invite(teacher_id=TEACHER)
    sp = store.redeem(invite_id=inv.invite_id, student_id=STUDENT)
    store.mark_sponsor_key_gone(sp)
    assert store.active_for_student(STUDENT) is None
    assert store.get_sponsorship(STUDENT).status == "sponsor_key_gone"


def test_invite_token_sign_verify_roundtrip(monkeypatch):
    monkeypatch.setenv("MASTERCLASS_SESSION_SECRET", "test-secret-for-invites")
    from masterclass.auth.google_oauth import sign_invite_token, load_invite_token
    token = sign_invite_token("inv_abc123")
    assert load_invite_token(token) == "inv_abc123"


def test_invite_token_forgery_rejected(monkeypatch):
    monkeypatch.setenv("MASTERCLASS_SESSION_SECRET", "test-secret-for-invites")
    from masterclass.auth.google_oauth import load_invite_token
    assert load_invite_token("not-a-real-token") is None
    assert load_invite_token("") is None


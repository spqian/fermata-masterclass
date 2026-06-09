"""Sponsorships: let a teacher (key owner) sponsor students' Gemini usage.

Design: ``doc/sponsorship.md``. Core principle — share *use* of the key, never
the key. A student stays in their own tenant; only the billing key is borrowed,
decrypted server-side under the teacher's identity at lesson time.

This module is the storage + state machine + cap enforcement. Key resolution and
HTTP endpoints live in ``apps/api/main.py`` and delegate here so the same logic
serves any process that runs pipeline stages.

All records carry ``schema_version: 1`` and live under the ``sponsorships/``
prefix in object storage (file-system / ADLS JSON, no DB).
"""
from __future__ import annotations

import os
import secrets
import threading
from dataclasses import asdict, dataclass, field
from datetime import UTC, date, datetime, timedelta
from typing import Any

from masterclass.storage.base import ObjectStorage

SCHEMA_VERSION = 1
DEFAULT_DAILY_LESSON_CAP = 3
MAX_DAILY_LESSON_CAP = 50
DEFAULT_EXPIRES_IN_DAYS = 90
MAX_EXPIRES_IN_DAYS = 365
DEFAULT_MAX_REDEMPTIONS = 30
MAX_REDEMPTIONS = 500


def sponsorship_enabled() -> bool:
    """Global kill switch. Enabled unless explicitly turned off."""
    raw = (os.environ.get("MASTERCLASS_SPONSORSHIP_ENABLED") or "true").strip().lower()
    return raw in {"1", "true", "yes", "on"}


# --- errors (mapped to HTTP codes by the API layer) ---------------------------

class SponsorshipError(Exception):
    """Base for redeem/validation failures. ``http_status`` guides the API."""

    http_status = 400
    code = "sponsorship_error"


class InviteNotFound(SponsorshipError):
    http_status = 404
    code = "invite_not_found"


class InviteForged(SponsorshipError):
    http_status = 400
    code = "invite_forged"


class InviteExpiredError(SponsorshipError):
    http_status = 410
    code = "invite_expired"


class InviteRevokedError(SponsorshipError):
    http_status = 410
    code = "invite_revoked"


class SeatsExhausted(SponsorshipError):
    http_status = 409
    code = "seats_exhausted"


class SelfInvite(SponsorshipError):
    http_status = 400
    code = "self_invite"


class AlreadySponsored(SponsorshipError):
    http_status = 409
    code = "already_sponsored"


class CapExceeded(SponsorshipError):
    http_status = 429
    code = "daily_cap_exceeded"


# --- helpers ------------------------------------------------------------------

def _now() -> str:
    return datetime.now(UTC).isoformat()


def _today_utc() -> str:
    return datetime.now(UTC).strftime("%Y%m%d")


def _safe_id(value: str) -> str:
    v = (value or "").strip()
    if not v or "/" in v or "\\" in v or ":" in v or ".." in v:
        raise ValueError("invalid id")
    return v


def _parse_iso(value: str | None) -> datetime | None:
    if not value:
        return None
    try:
        dt = datetime.fromisoformat(value)
    except ValueError:
        return None
    return dt if dt.tzinfo else dt.replace(tzinfo=UTC)


# --- records ------------------------------------------------------------------

@dataclass
class Invite:
    invite_id: str
    teacher_id: str
    label: str = ""
    created_at: str = field(default_factory=_now)
    expires_at: str | None = None
    max_redemptions: int = DEFAULT_MAX_REDEMPTIONS
    redemptions: int = 0
    revoked_at: str | None = None
    per_student_daily_lesson_cap: int = DEFAULT_DAILY_LESSON_CAP
    schema_version: int = SCHEMA_VERSION

    @classmethod
    def from_json(cls, data: dict[str, Any]) -> "Invite":
        return cls(
            invite_id=str(data["invite_id"]),
            teacher_id=str(data["teacher_id"]),
            label=str(data.get("label") or ""),
            created_at=str(data.get("created_at") or _now()),
            expires_at=data.get("expires_at"),
            max_redemptions=int(data.get("max_redemptions") or DEFAULT_MAX_REDEMPTIONS),
            redemptions=int(data.get("redemptions") or 0),
            revoked_at=data.get("revoked_at"),
            per_student_daily_lesson_cap=int(data.get("per_student_daily_lesson_cap") or DEFAULT_DAILY_LESSON_CAP),
            schema_version=int(data.get("schema_version") or SCHEMA_VERSION),
        )

    def to_json(self) -> dict[str, Any]:
        return asdict(self)

    @property
    def seats_remaining(self) -> int:
        return max(0, self.max_redemptions - self.redemptions)

    @property
    def is_revoked(self) -> bool:
        return self.revoked_at is not None

    @property
    def is_expired(self) -> bool:
        exp = _parse_iso(self.expires_at)
        return exp is not None and datetime.now(UTC) >= exp

    def public_json(self) -> dict[str, Any]:
        return {
            "invite_id": self.invite_id,
            "label": self.label,
            "created_at": self.created_at,
            "expires_at": self.expires_at,
            "max_redemptions": self.max_redemptions,
            "redemptions": self.redemptions,
            "seats_remaining": self.seats_remaining,
            "per_student_daily_lesson_cap": self.per_student_daily_lesson_cap,
            "revoked": self.is_revoked,
            "expired": self.is_expired,
        }


@dataclass
class Sponsorship:
    student_id: str
    teacher_id: str
    invite_id: str
    created_at: str = field(default_factory=_now)
    revoked_at: str | None = None
    daily_lesson_cap: int = DEFAULT_DAILY_LESSON_CAP
    status: str = "active"  # active | revoked | sponsor_key_gone
    schema_version: int = SCHEMA_VERSION

    @classmethod
    def from_json(cls, data: dict[str, Any]) -> "Sponsorship":
        return cls(
            student_id=str(data["student_id"]),
            teacher_id=str(data["teacher_id"]),
            invite_id=str(data.get("invite_id") or ""),
            created_at=str(data.get("created_at") or _now()),
            revoked_at=data.get("revoked_at"),
            daily_lesson_cap=int(data.get("daily_lesson_cap") or DEFAULT_DAILY_LESSON_CAP),
            status=str(data.get("status") or "active"),
            schema_version=int(data.get("schema_version") or SCHEMA_VERSION),
        )

    def to_json(self) -> dict[str, Any]:
        return asdict(self)

    @property
    def is_active(self) -> bool:
        return self.status == "active" and self.revoked_at is None

    def public_json(self) -> dict[str, Any]:
        return {
            "student_id": self.student_id,
            "teacher_id": self.teacher_id,
            "invite_id": self.invite_id,
            "created_at": self.created_at,
            "daily_lesson_cap": self.daily_lesson_cap,
            "status": self.status,
            "active": self.is_active,
        }


# --- store --------------------------------------------------------------------

_LEDGER_LOCK = threading.Lock()


class SponsorshipStore:
    """File/object-storage backed sponsorship state machine + usage ledger."""

    def __init__(self, storage: ObjectStorage) -> None:
        self.storage = storage

    # key layout
    def _invite_key(self, invite_id: str) -> str:
        return f"sponsorships/invites/{_safe_id(invite_id)}.json"

    def _student_key(self, student_id: str) -> str:
        return f"sponsorships/by_student/{_safe_id(student_id)}.json"

    def _teacher_key(self, teacher_id: str) -> str:
        return f"sponsorships/by_teacher/{_safe_id(teacher_id)}.json"

    def _usage_key(self, student_id: str, date_utc: str) -> str:
        return f"sponsorships/_usage/{_safe_id(student_id)}_{_safe_id(date_utc)}.json"

    def _read(self, key: str) -> dict[str, Any] | None:
        if not self.storage.exists(key):
            return None
        try:
            data = self.storage.read_json(key)
        except Exception:
            return None
        return data if isinstance(data, dict) else None

    # --- invites ---

    def create_invite(
        self,
        *,
        teacher_id: str,
        label: str = "",
        expires_in_days: int = DEFAULT_EXPIRES_IN_DAYS,
        max_redemptions: int = DEFAULT_MAX_REDEMPTIONS,
        daily_lesson_cap: int = DEFAULT_DAILY_LESSON_CAP,
    ) -> Invite:
        teacher_id = _safe_id(teacher_id)
        days = max(1, min(int(expires_in_days or DEFAULT_EXPIRES_IN_DAYS), MAX_EXPIRES_IN_DAYS))
        seats = max(1, min(int(max_redemptions or DEFAULT_MAX_REDEMPTIONS), MAX_REDEMPTIONS))
        cap = max(1, min(int(daily_lesson_cap or DEFAULT_DAILY_LESSON_CAP), MAX_DAILY_LESSON_CAP))
        invite = Invite(
            invite_id="inv_" + secrets.token_hex(12),
            teacher_id=teacher_id,
            label=str(label or "")[:120],
            expires_at=(datetime.now(UTC) + timedelta(days=days)).isoformat(),
            max_redemptions=seats,
            per_student_daily_lesson_cap=cap,
        )
        self.storage.write_json(self._invite_key(invite.invite_id), invite.to_json())
        self._roster_add_invite(teacher_id, invite.invite_id)
        return invite

    def get_invite(self, invite_id: str) -> Invite | None:
        data = self._read(self._invite_key(invite_id))
        return Invite.from_json(data) if data else None

    def list_invites_for_teacher(self, teacher_id: str) -> list[Invite]:
        roster = self._read(self._teacher_key(teacher_id)) or {}
        out: list[Invite] = []
        for inv_id in roster.get("invites", []):
            inv = self.get_invite(inv_id)
            if inv is not None:
                out.append(inv)
        out.sort(key=lambda i: i.created_at, reverse=True)
        return out

    def revoke_invite(self, *, teacher_id: str, invite_id: str) -> Invite:
        invite = self.get_invite(invite_id)
        if invite is None:
            raise InviteNotFound("invite not found")
        if invite.teacher_id != _safe_id(teacher_id):
            raise InviteNotFound("invite not found")  # don't leak existence to non-owner
        if not invite.is_revoked:
            invite.revoked_at = _now()
            self.storage.write_json(self._invite_key(invite_id), invite.to_json())
        return invite

    # --- redeem ---

    def preview_invite(self, invite_id: str) -> Invite:
        """Validate an invite for preview WITHOUT changing state. Raises on bad."""
        invite = self.get_invite(invite_id)
        if invite is None:
            raise InviteNotFound("This invite link is not valid.")
        if invite.is_revoked:
            raise InviteRevokedError("This invite link has been turned off by the teacher.")
        if invite.is_expired:
            raise InviteExpiredError("This invite link has expired.")
        if invite.seats_remaining <= 0:
            raise SeatsExhausted("This invite link has no seats left.")
        return invite

    def redeem(self, *, invite_id: str, student_id: str) -> Sponsorship:
        """Redeem an invite for a signed-in student. Idempotent for the same
        (invite, student): re-redeeming the same link returns the existing
        active sponsorship without consuming another seat."""
        student_id = _safe_id(student_id)
        invite = self.preview_invite(invite_id)
        if invite.teacher_id == student_id:
            raise SelfInvite("You can't redeem your own invite link.")

        existing = self.active_for_student(student_id)
        if existing is not None:
            if existing.teacher_id == invite.teacher_id:
                return existing  # already sponsored by this teacher; no-op
            raise AlreadySponsored(
                "You're already sponsored by another teacher. Leave that sponsorship first."
            )

        sponsorship = Sponsorship(
            student_id=student_id,
            teacher_id=invite.teacher_id,
            invite_id=invite.invite_id,
            daily_lesson_cap=invite.per_student_daily_lesson_cap,
        )
        self.storage.write_json(self._student_key(student_id), sponsorship.to_json())
        # consume a seat (best-effort monotonic increment)
        with _LEDGER_LOCK:
            fresh = self.get_invite(invite.invite_id) or invite
            fresh.redemptions = int(fresh.redemptions) + 1
            self.storage.write_json(self._invite_key(fresh.invite_id), fresh.to_json())
        self._roster_add_student(invite.teacher_id, student_id)
        return sponsorship

    # --- sponsorship lookups / mutations ---

    def get_sponsorship(self, student_id: str) -> Sponsorship | None:
        data = self._read(self._student_key(student_id))
        return Sponsorship.from_json(data) if data else None

    def active_for_student(self, student_id: str) -> Sponsorship | None:
        sp = self.get_sponsorship(student_id)
        return sp if sp is not None and sp.is_active else None

    def students_for_teacher(self, teacher_id: str) -> list[Sponsorship]:
        teacher_id = _safe_id(teacher_id)
        roster = self._read(self._teacher_key(teacher_id)) or {}
        out: list[Sponsorship] = []
        for sid in roster.get("students", []):
            sp = self.get_sponsorship(sid)
            if sp is not None and sp.teacher_id == teacher_id and sp.is_active:
                out.append(sp)
        out.sort(key=lambda s: s.created_at, reverse=True)
        return out

    def revoke_student(self, *, teacher_id: str, student_id: str) -> Sponsorship:
        teacher_id = _safe_id(teacher_id)
        sp = self.get_sponsorship(student_id)
        if sp is None or sp.teacher_id != teacher_id:
            raise SponsorshipError("No such sponsored student.")
        return self._set_revoked(sp, status="revoked")

    def student_leave(self, student_id: str) -> Sponsorship | None:
        sp = self.active_for_student(student_id)
        if sp is None:
            return None
        return self._set_revoked(sp, status="revoked")

    def mark_sponsor_key_gone(self, sponsorship: Sponsorship) -> Sponsorship:
        return self._set_revoked(sponsorship, status="sponsor_key_gone")

    def _set_revoked(self, sp: Sponsorship, *, status: str) -> Sponsorship:
        sp.status = status
        sp.revoked_at = _now()
        self.storage.write_json(self._student_key(sp.student_id), sp.to_json())
        self._roster_remove_student(sp.teacher_id, sp.student_id)
        return sp

    # --- roster index (denormalized, rebuildable) ---

    def _roster_add_invite(self, teacher_id: str, invite_id: str) -> None:
        roster = self._read(self._teacher_key(teacher_id)) or {
            "schema_version": SCHEMA_VERSION, "teacher_id": teacher_id, "students": [], "invites": []
        }
        if invite_id not in roster.get("invites", []):
            roster.setdefault("invites", []).append(invite_id)
        roster["updated_at"] = _now()
        self.storage.write_json(self._teacher_key(teacher_id), roster)

    def _roster_add_student(self, teacher_id: str, student_id: str) -> None:
        roster = self._read(self._teacher_key(teacher_id)) or {
            "schema_version": SCHEMA_VERSION, "teacher_id": teacher_id, "students": [], "invites": []
        }
        if student_id not in roster.get("students", []):
            roster.setdefault("students", []).append(student_id)
        roster["updated_at"] = _now()
        self.storage.write_json(self._teacher_key(teacher_id), roster)

    def _roster_remove_student(self, teacher_id: str, student_id: str) -> None:
        roster = self._read(self._teacher_key(teacher_id))
        if not roster:
            return
        students = [s for s in roster.get("students", []) if s != student_id]
        roster["students"] = students
        roster["updated_at"] = _now()
        self.storage.write_json(self._teacher_key(teacher_id), roster)

    # --- usage ledger / cap enforcement ---

    def get_usage(self, student_id: str, *, date_utc: str | None = None) -> dict[str, Any]:
        date_utc = date_utc or _today_utc()
        return self._read(self._usage_key(student_id, date_utc)) or {
            "schema_version": SCHEMA_VERSION,
            "student_id": student_id,
            "date_utc": date_utc,
            "lessons": 0,
            "input_tokens": 0,
            "output_tokens": 0,
            "estimated_cost_usd": 0.0,
        }

    def lessons_remaining_today(self, sponsorship: Sponsorship) -> int:
        usage = self.get_usage(sponsorship.student_id)
        return max(0, int(sponsorship.daily_lesson_cap) - int(usage.get("lessons", 0)))

    def check_cap(self, sponsorship: Sponsorship) -> None:
        """Read-only cap check. Raises CapExceeded if the student is at/over cap.
        Safe to call repeatedly (does not mutate)."""
        if self.lessons_remaining_today(sponsorship) <= 0:
            raise CapExceeded(
                f"Daily lesson limit reached ({sponsorship.daily_lesson_cap}/day on your teacher's sponsorship). "
                "Try again tomorrow or add your own Gemini key in Settings."
            )

    def record_lesson(self, sponsorship: Sponsorship, *, teacher_id: str | None = None) -> dict[str, Any]:
        """Increment today's sponsored-lesson counter for a student (locked RMW)."""
        with _LEDGER_LOCK:
            usage = self.get_usage(sponsorship.student_id)
            usage["lessons"] = int(usage.get("lessons", 0)) + 1
            usage["teacher_id"] = teacher_id or sponsorship.teacher_id
            usage["lesson_cap"] = sponsorship.daily_lesson_cap
            usage["updated_at"] = _now()
            self.storage.write_json(self._usage_key(sponsorship.student_id, usage["date_utc"]), usage)
            return usage

    def record_tokens(self, student_id: str, *, input_tokens: int, output_tokens: int, cost_usd: float) -> None:
        """Best-effort token/cost accumulation onto today's usage row."""
        with _LEDGER_LOCK:
            usage = self.get_usage(student_id)
            usage["input_tokens"] = int(usage.get("input_tokens", 0)) + max(0, int(input_tokens or 0))
            usage["output_tokens"] = int(usage.get("output_tokens", 0)) + max(0, int(output_tokens or 0))
            usage["estimated_cost_usd"] = round(float(usage.get("estimated_cost_usd", 0.0)) + max(0.0, float(cost_usd or 0.0)), 4)
            usage["updated_at"] = _now()
            self.storage.write_json(self._usage_key(student_id, usage["date_utc"]), usage)

    def month_usage(self, student_id: str, *, yyyymm: str | None = None) -> dict[str, Any]:
        """Sum a student's sponsored usage across the given UTC month."""
        yyyymm = yyyymm or datetime.now(UTC).strftime("%Y%m")
        prefix = f"sponsorships/_usage/{_safe_id(student_id)}_{_safe_id(yyyymm)}"
        lessons = 0
        cost = 0.0
        in_tok = 0
        out_tok = 0
        for key in self.storage.list_keys(prefix):
            row = self._read(key) or {}
            lessons += int(row.get("lessons", 0) or 0)
            cost += float(row.get("estimated_cost_usd", 0.0) or 0.0)
            in_tok += int(row.get("input_tokens", 0) or 0)
            out_tok += int(row.get("output_tokens", 0) or 0)
        return {
            "month": yyyymm,
            "lessons": lessons,
            "input_tokens": in_tok,
            "output_tokens": out_tok,
            "estimated_cost_usd": round(cost, 4),
        }

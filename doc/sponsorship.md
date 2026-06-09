# Sponsorship & Shared Keys (Teachers → Students)

Design doc for letting a **teacher** (key owner) sponsor the Gemini usage of their
**students** (guests), so a student can run lessons without pasting their own API
key. Generalizes to "bring guest users / share my key" and, later, to a public
**progress forum** built on opt-in lesson sharing.

Status: **Phase 0 + Phase 1 implemented** (`core/sponsorships.py`, key-resolution
fallback + teacher/student API in `apps/api/main.py`, UI in `settings.html` +
`redeem.html`). Behind the `MASTERCLASS_SPONSORSHIP_ENABLED` kill switch
(default on). Phases 2–3 (orgs, progress forum) remain future work.

---

## 1. Motivation

Two goals, one mechanism:

1. **Distribution.** Teachers are multipliers — one piano teacher has 20–50
   students. If a teacher can mint an invite link and their students can use
   Fermata for free (on the teacher's key), every teacher becomes an organic
   growth channel. This is the highest-leverage acquisition play we identified.
2. **Onboarding friction.** Today every user must get a Google AI Studio key and
   paste it in Settings (see `doc/byo-key.md`). That is a real drop-off cliff for
   non-technical musicians. Sponsorship removes the key step for invited students.

The same sharing primitive ("let other accounts act with something of mine")
later powers **lesson sharing** → a community **progress forum** where students
show progress. The user explicitly wants the forum *later*; this doc designs the
foundation so it drops in cleanly.

---

## 2. Core principle: share *use* of the key, never the key

> The teacher's Gemini key MUST NOT leave the server.

"Give the student the teacher's key" is the dangerous version. If the raw key
reaches a browser or a student's profile, a student can:

- exfiltrate it and drain the teacher's billing quota / rack up a surprise bill,
- and the teacher cannot revoke one student without rotating the key for
  everyone.

Instead we model an **entitlement**: a student account is *sponsored by* a
teacher. The key stays encrypted at rest (Fernet, AAD = teacher's `google_sub`,
exactly as today — see `auth/encryption.py:UserKeyCipher`, `core/user_profiles.py`).
At lesson time the server resolves which key to bill against and decrypts it
**under the teacher's identity, in process**. We share an entitlement, not a
secret.

### Why this is a small change in our code

The codebase already separates the two concerns that make this clean:

- **Identity** comes solely from a signed `fermata_session` cookie
  (`auth/google_oauth.py:get_session_user_id`, enforced in
  `apps/api/main.py:tenant_from_header`). `tenant_id == user_id`.
- **Key resolution** is a *separate* function:
  `apps/api/main.py:_gemini_api_key_for_user(user_id)`.

So we can keep a student in their **own tenant** (their lessons stay private and
theirs) while letting *only the billing key* be borrowed. Decoupling "whose
data" from "whose key" is the whole trick, and the seam already exists.

---

## 3. Terminology

| Term | Meaning |
|---|---|
| **Sponsor / teacher** | A user who owns a Gemini key and lets others draw on it. |
| **Beneficiary / student** | A user whose lessons are billed to a sponsor's key. |
| **Sponsorship** | A persisted `student → teacher` relationship (active or revoked). |
| **Invite** | A revocable, expiring, seat-limited capability to *become* sponsored. |
| **Invite link** | A signed URL carrying an `invite_id`, handed out by a teacher. |
| **Seat** | One redeemed slot of an invite (counts toward `max_redemptions`). |
| **Usage ledger** | Per-(student, day) and per-teacher tallies used to enforce caps. |

---

## 4. Trust & identity model

- Identity is always the signed-cookie `google_sub`. No header/query fallback
  (that IDOR hole was already closed — see `tenant_from_header` docstring).
- **Redeeming an invite requires Google sign-in.** You need a real, revocable
  identity to attribute usage to and to cut off later. No anonymous guests.
- Invite **links are signed** with the same infra as session cookies
  (`itsdangerous.URLSafeSerializer`, secret = `MASTERCLASS_SESSION_SECRET`),
  under a **new salt** `"fermata-invite"`. Forging an `invite_id` therefore
  requires the server secret.
- **Signature alone is not enough** — a signed token can't be revoked or
  seat-counted. So the link carries only a signed `invite_id`; the authoritative
  state (seats used, expiry, revoked) lives in a **server-side invite record**.
  Redemption validates signature *and* loads the record.

---

## 5. Data model

Storage is file-system / object-storage JSON, no DB (see
`doc/decisions.md:Storage`). We follow the existing conventions: top-level
namespaced prefixes (like `user_profiles/...`) and date-keyed quota rows (like
`sessions/_user_quotas/{user_id}_{YYYYMMDD}.json`). All docs carry
`schema_version: 1`.

### 5.1 Invite record — `sponsorships/invites/{invite_id}.json`

```json
{
  "schema_version": 1,
  "invite_id": "inv_9f3c...",            // random, also embedded in signed link
  "teacher_id": "1078...google_sub",
  "label": "Fall studio 2026",            // teacher-facing memo
  "created_at": "2026-06-06T19:00:00Z",
  "expires_at": "2026-09-06T19:00:00Z",   // hard stop
  "max_redemptions": 30,                  // seats
  "redemptions": 4,                       // seats used (monotonic)
  "revoked_at": null,                     // teacher kill switch for whole link
  "per_student_daily_lesson_cap": 3,      // copied onto each sponsorship at redeem
  "per_student_monthly_token_budget": null
}
```

### 5.2 Sponsorship record — `sponsorships/by_student/{student_id}.json`

A student has **at most one active sponsor** (keep v1 simple; multi-sponsor is a
future question). Stored keyed by student for O(1) lookup on the hot path
(key resolution).

```json
{
  "schema_version": 1,
  "student_id": "2200...google_sub",
  "teacher_id": "1078...google_sub",
  "invite_id": "inv_9f3c...",
  "created_at": "2026-06-06T19:05:00Z",
  "revoked_at": null,                     // set by teacher or student
  "daily_lesson_cap": 3,
  "monthly_token_budget": null,
  "status": "active"                      // active | revoked | sponsor_key_gone
}
```

### 5.3 Teacher roster index — `sponsorships/by_teacher/{teacher_id}.json`

Denormalized list so the teacher dashboard is one read. Source of truth is still
the per-student docs; this is a rebuildable index.

```json
{
  "schema_version": 1,
  "teacher_id": "1078...google_sub",
  "students": ["2200...", "2201...", "..."],
  "invites": ["inv_9f3c...", "inv_aa12..."],
  "updated_at": "..."
}
```

### 5.4 Usage ledger — reuse the daily-quota pattern

Mirror `sessions/_user_quotas/{user_id}_{YYYYMMDD}.json` (already in
`doc/data-model.md`). Add a sponsored-usage row:

`sponsorships/_usage/{student_id}_{YYYYMMDD}.json`

```json
{
  "schema_version": 1,
  "student_id": "2200...",
  "teacher_id": "1078...",
  "date_utc": "20260606",
  "lessons": 2,
  "lesson_cap": 3,
  "input_tokens": 41000,
  "output_tokens": 5200,
  "estimated_cost_usd": 0.83,
  "updated_at": "..."
}
```

Per-teacher rollup (for a teacher's monthly cap / dashboard total) can be derived
by scanning the day rows for that teacher, or maintained as
`sponsorships/_usage_teacher/{teacher_id}_{YYYYMM}.json`.

> Note: file-system counters are not strongly atomic. Reuse whatever increment +
> lock approach the existing chat quota uses (`core/conversation_lock.py` /
> `sessions/_user_quotas`). Caps are advisory backstops, not financial ledgers —
> a small race is acceptable; a 10× overshoot is not.

---

## 6. The one-function change: key resolution

Today (`apps/api/main.py:_gemini_api_key_for_user`):

```
own key  →  server default (if ALLOW_SERVER_DEFAULT_KEY)  →  402
```

New order:

```
own key
  → active sponsor's key  (decrypt teacher key server-side, AAD = teacher_id)
  → server default (if ALLOW_SERVER_DEFAULT_KEY)
  → 402
```

Pseudo:

```python
def _gemini_api_key_for_user(user_id: str) -> str:
    own = _try_user_key(user_id)
    if own:
        return own

    sp = sponsorships.active_for_student(user_id)     # None if no/ revoked sponsor
    if sp:
        _enforce_sponsored_caps(sp)                   # raises 429 if over cap
        teacher_key = user_profiles.get_gemini_key_plain(sp.teacher_id)
        if teacher_key:
            return teacher_key
        sponsorships.mark_sponsor_key_gone(sp)        # teacher cleared their key

    if _server_default_key_allowed():
        ...
    raise HTTPException(402, "Add your Gemini API key in Settings to run a lesson")
```

Critical details:

- **Decrypt under the teacher's identity.** The teacher key was encrypted with
  AAD = teacher's `google_sub` (`set_gemini_key`/`get_gemini_key_plain`). So we
  call `get_gemini_key_plain(teacher_id)`, never re-AAD it to the student.
- **The borrowed key is never returned to the client.** It is only used in
  `agent/gemini.py` calls server-side. No endpoint should echo a resolved key.
- **Caps are enforced *here*, before the key is handed to the pipeline**, and
  *also* mirrored in `_require_user_has_gemini_key` so the student gets a clean
  4xx *before* artifacts are written (same reason that helper already exists).
- **Move resolution into a core module** (`core/sponsorships.py`) rather than the
  `create_app` closure, because the **worker app** (`apps/worker/main.py`) runs
  pipeline stages too and must resolve the same way. The closure can delegate.

`_require_user_has_gemini_key(user_id)` (called early from `POST /masterclasses`,
`.../lessons/run`, `POST /sessions`, practice-clip endpoints) updates to count a
valid sponsor as "has a key", and to surface 429 when the sponsor cap is hit.

---

## 7. API surface

All endpoints require a signed-in caller (`Depends(tenant_from_header)`).

### Teacher (sponsor) endpoints

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/sponsorships/invites` | Mint an invite. Body: `label`, `expires_in_days`, `max_redemptions`, `daily_lesson_cap`. Returns `{invite_id, url}`. |
| `GET` | `/sponsorships/invites` | List my invites + seats used / remaining. |
| `POST` | `/sponsorships/invites/{id}/revoke` | Kill a whole link (no new redemptions). |
| `GET` | `/sponsorships/students` | My students + per-student usage (today / month). |
| `DELETE` | `/sponsorships/students/{student_id}` | Revoke one student instantly. |

### Student (beneficiary) endpoints

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/sponsorships/redeem?invite=<signed>` | Preview: "You've been invited by {teacher}." (no state change) |
| `POST` | `/sponsorships/redeem` | Redeem (must be signed in). Creates sponsorship, increments seat. |
| `GET` | `/sponsorships/me` | My sponsor status + remaining lessons today. |
| `POST` | `/sponsorships/me/leave` | Student opts out of being sponsored. |

### Authorization rules

- A teacher can only see/mutate invites & students where `teacher_id == caller`.
- A student can only read/leave their own sponsorship.
- Redeem rejects: bad signature, expired, revoked, seats exhausted, self-invite
  (teacher == student), or student already actively sponsored by someone else
  (must `leave` first — prevents silent sponsor swap).
- Teacher must currently **have a key** to mint an invite (fail fast otherwise).

---

## 8. Cost control & abuse prevention

A shared key with no limits is a financial and abuse liability (a lesson costs
~$0.30–2.00, teacher-dominated — see `doc/byo-key.md` and `doc/teacher.md`).
Non-negotiable controls:

1. **Per-student daily lesson cap** (default e.g. 3) — enforced in key resolution.
2. **Optional per-student / per-teacher monthly token budget** — from the usage
   ledger; hard-stop with a clear 429 when exceeded.
3. **Invite expiry + seat cap + per-link revoke** — bounds blast radius of a
   leaked link.
4. **Per-student instant revoke** — teacher cuts off one bad actor without
   rotating the key.
5. **Rate-limit `redeem` and lesson-creating endpoints** — reuse existing
   quota/lock infra to stop scripted seat-burning.
6. **Global kill switch** — env flag `MASTERCLASS_SPONSORSHIP_ENABLED` so we can
   disable the whole feature in prod without a deploy if abused.
7. **Token accounting** — `agent/usage.py` already estimates per-call cost
   (`usage` block in chat). Pipe sponsored runs' usage into the ledger so caps
   reflect real spend, and the teacher dashboard shows $.

Telemetry: every sponsored run logs `student_id` **and** `sponsor_teacher_id`
via the existing principal binding (`bind_request_principal`) so spend is
traceable per relationship.

---

## 9. Privacy model

Decided with the user: **students keep a private workspace now; lesson sharing is
a later, opt-in feature.**

- Sponsorship grants the teacher **billing exposure and usage stats only** —
  *not* read access to the student's lessons/recordings by default.
- The teacher dashboard shows counts and cost, **not** lesson content.
- **Later (progress forum):** add an explicit per-lesson `share` action. Shared
  lessons become visible to the teacher and/or a public/teacher-scoped feed. This
  reuses the same access primitive; see [§12](#12-future-progress-forum--lesson-sharing).
- Be explicit in UI copy at redeem time about exactly what the teacher can see
  ("Your teacher sponsors AI usage and can see how many lessons you run, but not
  your recordings unless you choose to share one").

---

## 10. UI / UX flows

**Teacher (Settings → "Teaching"):**
1. "Invite students" → form (label, seats, expiry, daily cap) → get a copyable
   link + QR.
2. Students table: name, lessons today/this month, est. cost, **Revoke**.
3. Per-invite row: seats used / total, expiry, **Revoke link**.

**Student (redeem):**
1. Opens invite link → landing page "You've been invited by {teacher} to use
   Fermata for free." → Sign in with Google.
2. After sign-in → `POST /redeem` → "You're set — your teacher is sponsoring your
   AI lessons (up to N/day)." with the privacy note.
3. Settings shows "Sponsored by {teacher} · N lessons left today · Leave".

**Degradation:** if a sponsored student hits the cap or the teacher's key
disappears, lesson creation returns a friendly 429/402 explaining why and
offering "add your own key" — never a stack trace.

---

## 11. Security threat model

| Threat | Mitigation |
|---|---|
| Student extracts teacher's raw key | Key never leaves server; only resolved + used in-process. |
| Forged invite link | `invite_id` is server-signed (`itsdangerous`, salt `fermata-invite`); unforgeable without secret. |
| Replaying a revoked/expired link | Authoritative state in server-side invite record; checked at redeem. |
| Seat exhaustion / link spraying | `max_redemptions`, expiry, rate-limit on redeem, global kill switch. |
| Runaway spend on teacher's key | Per-student daily cap + optional monthly budget + ledger + dashboard. |
| One abusive student | Per-student instant revoke (no key rotation needed). |
| Sponsor swap / hijack of an account's billing | Redeem rejects if already sponsored; student must explicitly `leave`. |
| IDOR on sponsorship endpoints | Every endpoint authorizes on `caller == teacher_id`/`student_id`. |
| Self-sponsor to dodge limits | Redeem rejects `teacher == student`. |
| Key cleared mid-relationship | Resolution falls through to 402; sponsorship marked `sponsor_key_gone`. |
| Cross-tenant data leak via borrowed key | Student stays in own tenant; only the key is borrowed, not storage scope. |

Ties into the broader security-audit thread from earlier in the project — this
feature deliberately reuses the hardened cookie/encryption primitives rather than
inventing new ones.

---

## 12. Future: progress forum / lesson sharing

The forum is the *community* payoff and reuses sponsorship's sharing primitive:

- Add `shared_with` / `visibility` to a lesson (`private` → `teacher` →
  `community`).
- A **share** action publishes a read-only view of a lesson (video + score +
  teacher comments) to a feed.
- Teacher-scoped feed first (a studio's students see each other's shared
  progress), then optional public feed.
- Moderation, reactions/comments, and a "progress over time" view per piece
  (we already build continuity context — `context/prior_lessons.json` — which is
  basically a progress timeline).

Designing sponsorship's privacy model as *opt-in sharing layered on private-by-
default* means the forum is additive, not a rework.

---

## 13. Interaction with `pro_mode` / future billing

`UserProfile.pro_mode` is already documented as "the single gate that all
premium-only routes check… when we introduce billing, this becomes the place to
verify entitlement" (`core/user_profiles.py:set_pro_mode`).

Open question: does a sponsored student inherit the teacher's `pro_mode`? Two
options — (a) sponsorship only covers the API key, premium features still gated
per-account; (b) sponsorship grants the teacher's tier. Recommend **(a)** for v1
to keep billing reasoning simple; revisit when paid plans land.

---

## 14. Testing plan

Mirror the existing test layout (`tests/apps/...`, `tests/engine/...`,
dependency-override pattern that finds `tenant_from_header` by walking
`app.routes`).

- **Unit (`core/sponsorships.py`):** mint/redeem/revoke state machine; expiry;
  seat exhaustion; self-invite rejection; already-sponsored rejection;
  `sponsor_key_gone`.
- **Key resolution:** own-key wins; sponsor fallback used when no own key;
  sponsor cap → 429; revoked sponsor → 402; sponsor cleared key → 402; server
  default still works when enabled.
- **Endpoint/authz:** IDOR attempts (teacher A cannot revoke teacher B's
  student); redeem requires sign-in; redeem preview changes no state.
- **Ledger:** increments on a sponsored run; cap boundary (Nth allowed, N+1
  blocked); date rollover resets.
- **Regression:** existing BYO-key flow unchanged when no sponsorship exists.

Keep the suite green (currently 122 tests).

---

## 15. Rollout / phasing

**Phase 0 — Foundations (small):**
- `core/sponsorships.py` (records + state machine + invite signing under new salt).
- Wire sponsor fallback into `_gemini_api_key_for_user` + `_require_user_has_gemini_key`.
- Per-student daily cap + usage ledger. Global kill-switch env flag.
- Tests for resolution + caps.
- *No UI yet* — exercise via API. Backend value: sponsorship works end to end.

**Phase 1 — Sponsorship MVP (the teacher-multiplier play):**
- Teacher endpoints (mint/list/revoke invites, list/revoke students).
- Student redeem flow + landing page + Settings "Sponsored by" panel.
- Teacher "Teaching" tab with students table + usage.
- This is the shippable growth feature.

**Phase 2 — Orgs / teams (generalize sponsorship):**
- Multiple teachers per group, roles, per-seat budgets, group dashboard.
- Sponsorship becomes membership in an org that owns the key.

**Phase 3 — Progress forum (the community payoff):**
- Per-lesson opt-in sharing → teacher-scoped feed → public feed.
- Reactions/comments, per-piece progress timeline.

---

## 16. Open questions

1. One sponsor per student (recommended for v1) or multiple?
2. Default caps — what daily lesson count feels generous but safe? (proposed 3)
3. Do we expose estimated **dollar** spend to teachers, or just lesson counts, in
   the MVP? (token→$ already computed in `agent/usage.py`.)
4. Sponsored students and `pro_mode` — inherit tier or not? (recommend not, v1.)
5. Should a teacher be able to **see a student's lesson on request** before the
   full forum lands (a lightweight per-lesson share-link)?
6. Multi-sponsor / transfer semantics when a student changes teachers.

---

## 17. Implementation checklist (Phase 0 + 1)

- [x] `core/sponsorships.py`: models, store (invite/sponsorship/roster/usage),
      invite sign/verify (salt `fermata-invite`), state machine, cap enforcement.
- [x] Env flag `MASTERCLASS_SPONSORSHIP_ENABLED` (default on; kill switch).
- [x] Extend `_gemini_api_key_for_user` + `_require_user_has_gemini_key`
      (+ `_charge_sponsored_lesson` at the lesson-run endpoints).
- [ ] Pipe sponsored-run usage from `agent/usage.py` into the ledger
      (token/$ accounting; `record_tokens` exists but isn't wired to runs yet).
- [x] Key resolution lives in one path both API and any worker use.
- [x] Teacher + student API endpoints with strict authz.
- [x] UI: teacher "Teaching" panel, student redeem landing + Settings panel.
- [x] Tests (unit + endpoint + ledger + BYO regression).
- [ ] Docs: link this from `doc/README.md`; add a roadmap entry; cross-link
      `doc/byo-key.md` ("server fallback" now includes sponsor fallback).

# Fermata Web

Run `dotnet run --project src/Fermata.Web -- --environment Development` from the
repository root. In development use `/auth/dev-login?user_id=teacher`, then
open Settings to add a Gemini key. To use a development-only shared key set
`ALLOW_SERVER_DEFAULT_KEY=true` and `GEMINI_API_KEY`. Development also accepts
`X-User-Id` or `user_id` if there is no session cookie.
Development uses a stable local-only secret when `MASTERCLASS_SESSION_SECRET`
is unset. Re-enter any Gemini key saved with an earlier, incompatible secret.

For deployment, set `MASTERCLASS_SESSION_SECRET` (at least 32 bytes, high
entropy, persistent), `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET`, and
`GOOGLE_REDIRECT_URI` (the public HTTPS `/auth/callback` registered with Google).
Optionally set `MASTERCLASS_USER_KEY_ENCRYPTION_KEY` to a separate base64
32-byte key; otherwise encryption uses a purpose-derived key from the session
secret. Keep the key stable to retain access to stored user credentials. Do not
enable `FERMATA_TRUST_IDENTITY_FALLBACK` on a public origin; it is only for
deployments behind a trusted authenticating gateway that blocks direct access
and controls both fallback identity inputs.

Storage defaults to local (`MASTERCLASS_LOCAL_ADLS_ROOT=local_adls`). For ADLS,
set `MASTERCLASS_STORAGE_BACKEND=adls`, `MASTERCLASS_ADLS_ACCOUNT_URL`, and
`MASTERCLASS_ADLS_FILE_SYSTEM`; the service identity needs read/write/delete
permissions there. Run a single application instance: the bounded job queue,
live SSE, and sponsorship write serialization are process-local. If a
restart interrupts a take, reopen the interrupted lesson from the library and
use **Run again**. The home page lists your lessons; use **New lesson** (`/new`)
to upload a take. After the upload finishes, processing continues even if you
leave the player. The library refreshes while lessons are processing.
The lesson library API (`/api/lessons`) includes each lesson's visibility and
its share URL when published. Private lessons return a null share URL.

For grounded takes, install FFmpeg and, for PDF uploads, Poppler. For optional
note recognition, install JDK 21 and Audiveris 5.6.2 and set `AUDIVERIS_HOME`
to the directory containing `audiveris.jar`. Without Audiveris notes, Gemini
Vision reads the score pages to obtain bar boundaries and notes for audio alignment.
The Dockerfile bundles these for Linux/amd64. Prepare optional models with
`scripts/export_onnx_models.py`, then mount the output read-only at `/app/models`.
A Quick Take can reuse a piece without using its score. A score attached to a
piece is reused for later grounded takes; use a new piece for a different edition.

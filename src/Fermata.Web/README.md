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
Its origin is canonical: GET/HEAD requests on `www.` redirect there permanently,
and sign-in started on any other host redirects there before setting an OAuth
cookie. Session and OAuth cookies remain host-only. Refreshing the callback with
an existing session and a missing or expired OAuth flow returns to `/`.
Optionally set `MASTERCLASS_USER_KEY_ENCRYPTION_KEY` to a separate base64
32-byte key; otherwise encryption uses a purpose-derived key from the session
secret. Keep the key stable to retain access to stored user credentials. Do not
enable `FERMATA_TRUST_IDENTITY_FALLBACK` on a public origin; it is only for
deployments behind a trusted authenticating gateway that blocks direct access
and controls both fallback identity inputs.

Storage defaults to local (`MASTERCLASS_LOCAL_ADLS_ROOT=local_adls`). For ADLS,
set `MASTERCLASS_STORAGE_BACKEND=adls`, `MASTERCLASS_ADLS_ACCOUNT_URL`, and
`MASTERCLASS_ADLS_FILE_SYSTEM`; the service identity needs read/write/delete
permissions there. The default job queue and mutation locks are process-local.
For multiple replicas, use shared ADLS storage and set
`MASTERCLASS_STATE_GATE_BACKEND=blob` and `MASTERCLASS_JOB_QUEUE_BACKEND=queue`.
The app uses `DefaultAzureCredential`; grant the service identity Blob and
Queue data contributor permissions for the `locks` container and the
`MASTERCLASS_JOB_QUEUE_NAME` queue (default `pipeline-jobs`), including creation
if they are not provisioned in advance. Both service URLs are derived from the
ADLS account by default; override with `MASTERCLASS_BLOB_STORAGE_URL` and
`MASTERCLASS_QUEUE_STORAGE_URL`. Keep these settings identical on every replica.
Azure Queue can redeliver interrupted jobs; the worker restarts the pipeline for
the same run. Keep the queue contents through deployments. With the default
memory queue, use **Run again** to restart an interrupted lesson.
The home page lists your lessons; use **New lesson** (`/new`)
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

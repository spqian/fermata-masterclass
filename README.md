# Fermata v3

Fermata is a .NET 10 foundation for a score- and audio-grounded music masterclass. `Fermata.Core` defines the persisted models and service contracts. Score, Audio, Agent and Web are scaffolded; the Wave 0 web host does not expose application endpoints yet.

```shell
dotnet build Fermata.sln
dotnet test tests/Fermata.Core.Tests
```

## Core integration

- **Persistence:** Use `StorageKeys` for the v2 object layout and `FermataJson.Options` for application JSON. `LocalObjectStorage` accepts a dedicated root controlled by the app. `AdlsObjectStorage` accepts a Gen2 DFS endpoint and an existing filesystem; its default credential needs data-plane access. A missing object raises `FileNotFoundException` on reads; document store loads return `null`. Store writes are upserts, not cross-document transactions.
- **BYO keys:** Load a base64-encoded 32-byte secret with `AesGcmUserKeyCipher.FromBase64Key`, using the same stable Google subject as associated data for encryption and decryption. Keep the key outside source control and stable across restarts. The v3 ciphertext format differs from v2; existing encrypted keys must be re-entered or migrated separately.
- **Media:** `FfmpegRunner` accepts explicit paths to `ffmpeg` and `ffprobe`, or resolves both from `PATH`. Core tests do not require those binaries or an Azure account.
- **Score dependency:** The placeholder pins ImageSharp without consuming its assets. When adding score implementation, enable it with `EnableImageSharp=true` and configure valid Six Labors license material as required by the package.

## Lesson progress

The lesson progress view shows teacher milestones as they happen: media upload, drafting and evidence checks, optional audio review, and finalization. These messages are sent as `pipeline` SSE events for `agentic_teacher` with `status: "running"`. They aren't saved to the session manifest and are cleared when the stage ends.

For a take with a score, use **From bar** and **To bar** to narrow alignment to an excerpt. Both are optional. To change the bounds on an existing take, call `POST /lessons/{id}/rerun?first_measure=9&last_measure=22`. Omitted parameters keep their saved values; an empty parameter clears that bound (e.g. `?first_measure=&last_measure=` restores auto-detection).

## Safe sharing and community

On a ready lesson, use **Share / Visibility** to keep it private, copy an unlisted link, or publish it to **Community** (`/community`). The share link opens the same player at `/share/{token}` without owner tools. Anyone with the link can watch and read critiques; sign in to browse the feed or post a critique. Owners can join the discussion in the lesson drawer's **Community** tab.

Lessons remain private by default. Owners can `PUT /api/lessons/{id}/visibility` with `{"visibility":"unlisted"}` or `{"visibility":"community"}` once a lesson is ready. The response supplies a token and relative share URL. Switching between shared modes preserves the token; setting `private` immediately revokes public access.

Signed-in users can browse `GET /api/community` with optional `instrument`, `q`, and `limit` (1..50). Token holders can read `/api/share/{token}` and its `/comments`, `/video`, `/peer-comments`, and score/evidence routes. Responses project only lesson content, never private manifests, model usage, tool calls, keys, or chats. Signed-in users can post a peer comment with `body` (1..2000 characters), optional `timestamp_sec` (non-negative), and optional `measure` (positive). Only the comment author or lesson owner can delete it.

The community index defaults to object storage (`MASTERCLASS_COMMUNITY_INDEX_BACKEND=object` or unset), requiring no additional infrastructure for local development. To opt into Azure Table Storage, set `MASTERCLASS_COMMUNITY_INDEX_BACKEND=table` and `MASTERCLASS_TABLE_STORAGE_URL` to the Table service endpoint (for example, `https://<account>.table.core.windows.net`). `MASTERCLASS_COMMUNITY_TABLE_NAME` optionally overrides `communityindex`. The table is created lazily using `DefaultAzureCredential`; the identity needs table creation and entity read/write/delete permissions (for example, Storage Table Data Contributor). This does not change object storage or peer comment persistence, and existing object-index entries are not migrated automatically.

Both indexes use case-insensitive exact instrument filtering and substring search over piece, movement, instrument, owner display name, and summary, ordered newest-first with limits clamped to 1..50. The Table index uses point lookups for tokens and an inverted-tick community feed. Its two partitions are updated separately, not transactionally. Web mutations still use the host's process-local `StateGate`; multi-host deployments also need distributed mutation coordination.

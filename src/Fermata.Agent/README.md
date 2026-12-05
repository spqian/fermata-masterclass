# Fermata.Agent

Call `services.AddFermataAgent()` after registering an `IObjectStorage`, `IScoreCropper`, and `IFfmpegRunner`. Supply the user's Gemini API key to the service call. Configure `GeminiOptions` to override model IDs, the retry policy, and the staging directory for recordings and clips. Use Gemini models that support multimodal function results for grounded lessons and chat.

The teacher treats the uploaded score crop as authoritative. The verified inventory and compact digest help the model decide what to inspect; they do not substitute for visual verification with `read_score`. Quick Take uses the video and its soundtrack only, and the persisted output has no score anchors.

Chat emits `start`, `tool_call`, `delta`, then `done` after saving the conversation; rejected messages emit `error`. Tool-enabled Gemini rounds buffer text until they determine whether it belongs to a final reply. Chat quotas and thread writes are serialized within one process; the Core storage interface does not provide conditional writes for cross-replica coordination. Configure caps with `ChatGuardrailOptions`.

using Fermata.Core.Models;

namespace Fermata.Core.Abstractions;

public interface IGeminiClient
{
    Task<GeminiUploadedFile> UploadFileAsync(string path, string mimeType, string apiKey, CancellationToken ct);
    Task<(T Value, LlmUsageRecord? Usage)> GenerateJsonAsync<T>(GeminiRequest request, string apiKey, CancellationToken ct);
    // Progress reports the turn before generation (empty tool list) and again before running any tools.
    Task<GeminiToolLoopResult> GenerateWithToolsAsync(GeminiRequest request, IReadOnlyList<GeminiToolDeclaration> tools,
        GeminiToolHandler handleToolAsync, int maxToolCalls, string apiKey, CancellationToken ct,
        Action<int, IReadOnlyList<string>>? onProgress = null);
    IAsyncEnumerable<GeminiResponse> StreamChatAsync(GeminiRequest request, string apiKey, CancellationToken ct);
}

public delegate Task<IReadOnlyList<GeminiPart>> GeminiToolHandler(GeminiFunctionCall call, CancellationToken ct);

public interface ITeacherService
{
    Task<TeacherLessonOutput> TeachLessonAsync(SessionManifest session, MasterclassManifest? mc, string apiKey,
        CancellationToken ct, Action<string>? onProgress = null);
}

public interface IChatService
{
    IAsyncEnumerable<ChatStreamEvent> SendMessageAsync(SessionManifest session, MasterclassManifest? mc,
        string conversationId, string userMessage, string apiKey, CancellationToken ct);
}

public interface IDrillEvaluator
{
    Task<string> EvaluateDrillAsync(SessionManifest drill, SessionManifest? parentLesson,
        string? parentCommentId, string apiKey, CancellationToken ct);
}

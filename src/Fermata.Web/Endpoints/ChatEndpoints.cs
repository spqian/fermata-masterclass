using System.Text;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;
using Fermata.Web.Auth;

namespace Fermata.Web.Endpoints;

internal static class ChatEndpoints
{
    public static void MapLessonChat(this WebApplication app)
    {
        var group = app.MapGroup("/lessons/{id}/chat");
        group.MapPost("", SendAsync);
        group.MapGet("", ListAsync);
        group.MapGet("/{convId}", GetAsync);
        group.MapDelete("/{convId}", DeleteAsync);
    }

    private static async Task<IResult> SendAsync(string id, HttpContext http, ChatRequest body, SessionStore sessions,
        MasterclassStore pieces, IChatService chat, IGeminiKeyResolver keys, ModelPreference model, IStateGate gate, CancellationToken ct)
    {
        var tenant = http.Tenant();
        var lesson = await LessonEndpoints.RequireAsync(sessions, tenant, id, SessionKind.Lesson, ct);
        if (lesson.State != JobState.Ready)
            throw new WebError(409, "Wait for the lesson to finish before starting a chat.");
        var message = body.Message?.Trim();
        if (string.IsNullOrEmpty(message) || Encoding.UTF8.GetByteCount(message) > 16000)
            throw new WebError(400, "Enter a message of up to 16,000 UTF-8 bytes.");
        var conversation = ConversationId(body.ConversationId);
        var key = await keys.ResolveForChatAsync(tenant.UserId, ct) ?? throw new WebError(402, "A Gemini key or sponsorship is required.");
        await using var lease = await gate.EnterAsync(ChatLock(lesson, conversation), ct);
        await model.LoadAsync(tenant.UserId, ct);
        var piece = await LessonEndpoints.PieceAsync(pieces, tenant, lesson, ct);
        var events = chat.SendMessageAsync(lesson, piece, conversation, message, key, ct);
        if (http.Request.GetTypedHeaders().Accept.Any(media => media.MediaType == "text/event-stream" && media.Quality != 0))
            return await StreamAsync(http.Response, events, ct);
        return await CollectAsync(events, conversation, ct);
    }

    private static async Task<IResult> StreamAsync(HttpResponse response, IAsyncEnumerable<ChatStreamEvent> events, CancellationToken ct)
    {
        WebHttp.StartSse(response);
        try
        {
            await foreach (var item in events.WithCancellation(ct))
                await WebHttp.SendSseAsync(response, item.Type, item, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException && !ct.IsCancellationRequested)
        {
            await WebHttp.SendSseAsync(response, "error", new { error = "The lesson reply was interrupted. Try again." }, ct);
        }
        return Results.Empty;
    }

    private static async Task<IResult> CollectAsync(IAsyncEnumerable<ChatStreamEvent> events, string conversation, CancellationToken ct)
    {
        var reply = new StringBuilder();
        var tools = new List<ToolCallAudit>();
        LlmUsageRecord? usage = null;
        await foreach (var item in events.WithCancellation(ct))
        {
            if (item.Error is { } error)
                return Results.Problem(statusCode: 422, detail: error);
            reply.Append(item.Text);
            usage = item.Usage ?? usage;
            if (item.ToolCall is { } call)
                tools.Add(call);
        }
        return Results.Ok(new { conversation_id = conversation, reply = reply.ToString(), tool_calls = tools, usage });
    }

    private static async Task<IResult> ListAsync(string id, HttpContext http, SessionStore sessions, ChatStore chat, CancellationToken ct)
    {
        var lesson = await LessonEndpoints.RequireAsync(sessions, http.Tenant(), id, SessionKind.Lesson, ct);
        return Results.Ok(await chat.ListAsync(lesson.Session, ct));
    }

    private static async Task<IResult> GetAsync(string id, string convId, HttpContext http, SessionStore sessions, ChatStore chat,
        CancellationToken ct)
    {
        var lesson = await LessonEndpoints.RequireAsync(sessions, http.Tenant(), id, SessionKind.Lesson, ct);
        return Results.Ok(WebHttp.Found(await chat.LoadAsync(lesson.Session, ConversationId(convId), ct)));
    }

    private static async Task<IResult> DeleteAsync(string id, string convId, HttpContext http, SessionStore sessions, ChatStore chat, IStateGate gate,
        CancellationToken ct)
    {
        var lesson = await LessonEndpoints.RequireAsync(sessions, http.Tenant(), id, SessionKind.Lesson, ct);
        var conversation = ConversationId(convId);
        await using var lease = await gate.EnterAsync(ChatLock(lesson, conversation), ct);
        await chat.DeleteAsync(lesson.Session, conversation, ct);
        return Results.NoContent();
    }

    private static string ConversationId(string? value) => value switch
    {
        null or "" => Guid.NewGuid().ToString("N"),
        { Length: <= 96 } when value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') => value.ToLowerInvariant(),
        _ => throw new WebError(400, "Invalid conversation ID.")
    };

    private static string ChatLock(SessionManifest lesson, string conversation) =>
        $"chat:{lesson.Session.TenantId}:{lesson.Session.UserId}:{lesson.Session.SessionId}:{conversation}";

    internal sealed record ChatRequest(string? Message, string? ConversationId);
}

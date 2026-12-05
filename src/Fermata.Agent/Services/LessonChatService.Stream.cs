using System.Runtime.CompilerServices;
using System.Text.Json;
using Fermata.Agent.Gemini;
using Fermata.Agent.Tools;
using Fermata.Core.Models;

namespace Fermata.Agent.Services;

public sealed partial class LessonChatService
{
    private async IAsyncEnumerable<GeminiToolUpdate> StreamUpdatesAsync(GeminiRequest request, AgentToolContext context,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var declarations = tools.DeclarationsFor(context);
        if (declarations.Count == 0)
        {
            LlmUsageRecord? usage = null;
            await foreach (var chunk in gemini.StreamChatAsync(request, context.ApiKey, ct))
            {
                usage = chunk.Usage ?? usage;
                yield return new(Text: GeminiHttpClient.ResponseText(chunk));
            }
            yield return new(Usage: usage is null ? [] : [usage]);
            yield break;
        }
        Task<IReadOnlyList<GeminiPart>> Handle(GeminiFunctionCall call, CancellationToken token) =>
            tools.ExecuteAsync(context, call, token);
        if (gemini is GeminiHttpClient streamingClient)
        {
            await foreach (var update in streamingClient.RunToolsAsync(request, declarations, Handle, ToolLimit, context.ApiKey, true, ct))
                yield return update;
            yield break;
        }
        var result = await gemini.GenerateWithToolsAsync(request, declarations, Handle, ToolLimit, context.ApiKey, ct);
        foreach (var audit in result.ToolCalls)
            yield return new(Audit: audit);
        foreach (var part in result.Response.Parts.Where(part => part.Thought != true))
            yield return new(Text: part.Text);
        yield return new(Usage: result.Usage);
    }

    private async Task<LlmUsageRecord?> SaveReplyAsync(SessionRef session, ChatConversation conversation,
        string question, string model, ChatReply reply, CancellationToken ct)
    {
        var usage = UsageSummary.Combine(model, "lesson_chat", reply.Usage, reply.Audits);
        var user = new ChatMessage { Role = "user", Content = question };
        var teacher = new ChatMessage { Role = "teacher", Content = reply.Text.ToString(), ToolCalls = reply.Audits, Usage = usage };
        await chat.SaveAsync(session, conversation with { Messages = [.. conversation.Messages, user, teacher] }, ct);
        return usage;
    }

    private static ChatStreamEvent? ToEvent(GeminiToolUpdate update, string id) => update switch
    {
        { Error: { } error } => new() { Type = "error", ConversationId = id, Error = error },
        { Audit: { } audit } => new() { Type = "tool_call", ConversationId = id, ToolCall = audit },
        { Text.Length: > 0 } => new() { Type = "delta", ConversationId = id, Text = update.Text },
        _ => null
    };

    private static async IAsyncEnumerable<GeminiToolUpdate> ReadUpdatesAsync(IAsyncEnumerable<GeminiToolUpdate> source,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using var updates = source.GetAsyncEnumerator(ct);
        while (await ReadNextAsync(updates, ct) is { } update)
            yield return update;
    }

    private static async Task<GeminiToolUpdate?> ReadNextAsync(IAsyncEnumerator<GeminiToolUpdate> updates, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { return await updates.MoveNextAsync() ? updates.Current : null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
        {
            return new(Error: "The lesson reply was interrupted. Try again.");
        }
    }
}

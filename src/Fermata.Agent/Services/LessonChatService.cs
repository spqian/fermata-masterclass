using System.Runtime.CompilerServices;
using System.Text;
using Fermata.Agent.Gemini;
using Fermata.Agent.Prompts;
using Fermata.Agent.Services.Guardrails;
using Fermata.Agent.Tools;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;
using Microsoft.Extensions.Options;

namespace Fermata.Agent.Services;

public sealed partial class LessonChatService(IObjectStorage storage, IGeminiClient gemini, LessonContextLoader loader,
    EvidenceDigestBuilder digest, AgentToolRegistry tools, IEnumerable<IChatGuardrail> guardrails, IOptions<GeminiOptions> options)
    : IChatService
{
    private const int ToolLimit = 10;
    private readonly ChatStore chat = new(storage);

    public async IAsyncEnumerable<ChatStreamEvent> SendMessageAsync(SessionManifest session, MasterclassManifest? mc,
        string conversationId, string userMessage, string apiKey, [EnumeratorCancellation] CancellationToken ct)
    {
        using var lease = await ConversationAccess.LockAsync(session.Session, conversationId, ct);
        var conversation = await ConversationAccess.OpenAsync(chat, session.Session, conversationId, ct);
        var check = await CheckAsync(new(session, conversation, userMessage, apiKey), ct);
        if (check.Error is not null)
        {
            yield return new() { Type = "error", ConversationId = conversationId, Error = check.Error, Usage = check.Usage };
            yield break;
        }
        var context = await loader.LoadAsync(session, mc, apiKey, ct);
        var request = await BuildRequestAsync(context, conversation, userMessage, ct);
        var reply = new ChatReply(check.Usage);
        yield return new() { Type = "start", ConversationId = conversationId };
        await foreach (var update in ReadUpdatesAsync(StreamUpdatesAsync(request, context, ct), ct))
        {
            reply.Accept(update);
            var item = ToEvent(update, conversationId);
            if (item is not null)
                yield return item;
            if (update.Error is not null)
                yield break;
        }
        if (string.IsNullOrWhiteSpace(reply.Text.ToString()))
        {
            yield return new() { Type = "error", ConversationId = conversationId, Error = "Gemini returned no lesson reply." };
            yield break;
        }
        var usage = await SaveReplyAsync(session.Session, conversation, userMessage, request.Model, reply, ct);
        yield return new() { Type = "done", ConversationId = conversationId, Usage = usage };
    }

    private async Task<ChatGuardrailResult> CheckAsync(ChatGuardrailContext context, CancellationToken ct)
    {
        LlmUsageRecord? usage = null;
        foreach (var guardrail in guardrails)
        {
            var result = await guardrail.CheckAsync(context, ct);
            usage = result.Usage ?? usage;
            if (result.Error is not null)
                return result with { Usage = usage };
        }
        return new(Usage: usage);
    }

    private async Task<GeminiRequest> BuildRequestAsync(AgentToolContext context, ChatConversation conversation,
        string message, CancellationToken ct)
    {
        var lesson = await new ArtifactReader(storage, context.Session, context.Masterclass)
            .ReadAsync<TeacherLessonOutput>("lesson/comments_enriched.json", ct, "lesson_comments");
        var guidance = $"""
            Stay within this lesson; answer the student's current question, not a new general lesson.
            Cite a timestamp or measure only if supported. Suggest a specific way to practice or self-check, and keep the reply concise.
            Privately use the offered tools to verify claims before speaking, without mentioning the tools in your reply.
            {(context.Grounded ? "Rely on the score image for notation." : "Quick Take: video-only. Avoid score, bar, or exact measurement claims.")}
            """;
        var evidence = context.Grounded ? digest.Build(context.Intonation, context.Rhythm,
            context.Voicing, context.VerifiedScore, context.ScoreMap) : "";
        var history = string.Join('\n', conversation.Messages.TakeLast(14)
            .Select(item => $"{item.Role}: {Limit(item.Content, 2000)}"));
        var notes = string.Join('\n', (lesson?.Comments ?? []).Take(16).Select(comment =>
            $"- m.{comment.Measure} at {comment.Start}s: {Limit(comment.Summary, 240)} — {Limit(comment.Text, 360)}"));
        var prompt = $"""
            Repertoire: {context.Session.Repertoire ?? context.Masterclass?.PieceName ?? "unspecified"}
            Lesson summary: {lesson?.Summary ?? "No lesson commentary is available yet."}
            {notes}
            {evidence}
            Conversation history:
            {history}

            Current student question:
            {message}
            """;
        return new() { Model = options.Value.ChatModel, SystemInstruction = context.Profile.BuildInstruction(context.Grounded) +
            "\n" + guidance, Turns = [new("user", [new() { Text = prompt }])] };
    }

    private static string Limit(string text, int length) => text.Length <= length ? text : text[..length] + "…";

    private sealed class ChatReply(LlmUsageRecord? guardUsage)
    {
        internal StringBuilder Text { get; } = new();
        internal List<ToolCallAudit> Audits { get; } = [];
        internal List<LlmUsageRecord> Usage { get; } = guardUsage is null ? [] : [guardUsage];

        internal void Accept(GeminiToolUpdate update)
        {
            Text.Append(update.Text);
            if (update.Audit is { } audit)
                Audits.Add(audit);
            if (update.Usage is { } usage)
                Usage.AddRange(usage);
        }
    }
}

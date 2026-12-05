using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;

namespace Fermata.Agent.Gemini;

internal sealed record GeminiToolUpdate(string? Text = null, ToolCallAudit? Audit = null,
    GeminiResponse? Response = null, IReadOnlyList<LlmUsageRecord>? Usage = null, string? Error = null);

public sealed partial class GeminiHttpClient
{
    private static readonly JsonElement EmptyArgs = JsonSerializer.SerializeToElement(new { });

    public async Task<GeminiToolLoopResult> GenerateWithToolsAsync(GeminiRequest request,
        IReadOnlyList<GeminiToolDeclaration> tools, GeminiToolHandler handleToolAsync, int maxToolCalls,
        string apiKey, CancellationToken ct, Action<int, IReadOnlyList<string>>? onProgress = null)
    {
        var audits = new List<ToolCallAudit>();
        await foreach (var update in RunToolsAsync(request, tools, handleToolAsync, maxToolCalls, apiKey, false, ct, onProgress))
        {
            if (update.Audit is { } audit)
                audits.Add(audit);
            if (update.Response is { } response)
                return new GeminiToolLoopResult { Response = response, ToolCalls = audits, Usage = update.Usage ?? [] };
        }
        throw new InvalidDataException("Gemini did not return a final response.");
    }

    internal async IAsyncEnumerable<GeminiToolUpdate> RunToolsAsync(GeminiRequest request,
        IReadOnlyList<GeminiToolDeclaration> tools, GeminiToolHandler handler, int maxToolCalls, string apiKey,
        bool stream, [EnumeratorCancellation] CancellationToken ct, Action<int, IReadOnlyList<string>>? onProgress = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxToolCalls);
        var turns = request.Turns.ToList();
        var usage = new List<LlmUsageRecord>();
        var remaining = maxToolCalls;
        for (var turn = 1; ; turn++)
        {
            var forced = remaining == 0;
            var current = request with { Turns = turns, SystemInstruction = FinalInstruction(request, forced) };
            var chunks = new List<GeminiResponse>();
            var live = stream && (forced || tools.Count == 0);
            onProgress?.Invoke(turn, []);
            await foreach (var fragment in ReadRoundAsync(current, tools, apiKey, stream, forced, live, chunks, ct))
                yield return fragment;
            var response = Combine(chunks);
            if (response.Usage is { } record)
                usage.Add(record);
            var moreTools = !forced && tools.Count > 0 && response.Parts.Any(part => part.FunctionCall is not null);
            IEnumerable<GeminiToolUpdate> updates;
            if (moreTools)
            {
                onProgress?.Invoke(turn, response.Parts.Select(part => part.FunctionCall).OfType<GeminiFunctionCall>()
                    .Take(remaining).Select(call => call.Name).ToArray());
                var replies = await ExecuteRoundAsync(response, tools, handler, turn, remaining, ct);
                remaining -= replies.Audits.Count;
                turns.AddRange(replies.Turns);
                updates = replies.Audits.Select(audit => new GeminiToolUpdate(Audit: audit));
            }
            else
                updates = FinalUpdates(response, usage, stream && !live ? chunks : []);
            foreach (var update in updates)
                yield return update;
            if (!moreTools)
                yield break;
        }
    }

    private async IAsyncEnumerable<GeminiToolUpdate> ReadRoundAsync(GeminiRequest request,
        IReadOnlyList<GeminiToolDeclaration> tools, string apiKey, bool stream, bool forced, bool live,
        List<GeminiResponse> chunks, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var chunk in RoundAsync(request, tools, apiKey, stream, forced, ct))
        {
            chunks.Add(chunk);
            if (live && ResponseText(chunk) is { Length: > 0 } text)
                yield return new(Text: text);
        }
    }

    // A tool-enabled round can emit text before a function call, so only replay text once the round is known to be final.
    private static IEnumerable<GeminiToolUpdate> FinalUpdates(GeminiResponse response, List<LlmUsageRecord> usage,
        IReadOnlyList<GeminiResponse> buffered) => buffered.Select(ResponseText).Where(text => text.Length > 0)
        .Select(text => new GeminiToolUpdate(Text: text)).Append(new(Response: response, Usage: usage));

    private async IAsyncEnumerable<GeminiResponse> RoundAsync(GeminiRequest request,
        IReadOnlyList<GeminiToolDeclaration> tools, string apiKey, bool stream, bool forced,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (!stream)
        {
            yield return await GenerateAsync(request, tools, apiKey, request.ResponseSchema.HasValue &&
                (forced || tools.Count == 0), forced, ct);
            yield break;
        }
        await foreach (var response in StreamAsync(request, tools, apiKey, forced, ct))
            yield return response;
    }

    private static async Task<(GeminiTurn[] Turns, List<ToolCallAudit> Audits)> ExecuteRoundAsync(
        GeminiResponse response, IReadOnlyList<GeminiToolDeclaration> tools, GeminiToolHandler handler,
        int turn, int remaining, CancellationToken ct)
    {
        var model = response.Parts.Select(NormalizeCall).ToArray();
        var replies = new List<GeminiPart>();
        var audits = new List<ToolCallAudit>();
        foreach (var call in model.Select(part => part.FunctionCall).OfType<GeminiFunctionCall>())
        {
            var (reply, audit) = audits.Count < remaining
                ? await ExecuteCallAsync(call, tools, handler, turn, ct)
                : (ErrorReply(call, "No further lookups are available for this turn."), null);
            replies.Add(reply);
            if (audit is not null)
                audits.Add(audit);
        }
        return ([new("model", model), new("user", replies)], audits);
    }

    private static async Task<(GeminiPart Reply, ToolCallAudit? Audit)> ExecuteCallAsync(GeminiFunctionCall call,
        IReadOnlyList<GeminiToolDeclaration> tools, GeminiToolHandler handler, int turn, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        IReadOnlyList<GeminiPart> parts;
        try
        {
            parts = tools.Any(tool => tool.Name == call.Name) ? await handler(call, ct)
                : [new() { Text = """{"error":"Tool is not available."}""" }];
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or HttpRequestException or TimeoutException or
            InvalidOperationException or InvalidDataException or KeyNotFoundException or JsonException)
        {
            parts = [new() { Text = """{"error":"Tool could not retrieve evidence."}""" }];
        }
        var details = parts.Where(part => part.Text is not null).Select(part => ParseDetail(part.Text!)).ToArray();
        var media = parts.Where(part => part.InlineData is not null || part.FileData is not null).ToArray();
        var error = details.Select(detail => GeminiWire.Text(detail, "error")).FirstOrDefault(value => value is not null);
        var audit = new ToolCallAudit
        {
            Name = call.Name, Arguments = call.Args, Turn = turn, Status = error is null ? "ok" : "error",
            Error = error, DurationSec = Stopwatch.GetElapsedTime(start).TotalSeconds,
            Result = JsonSerializer.SerializeToElement(new { details, mediaCount = media.Length })
        };
        return (Reply(call, new { details, media }), audit);
    }

    private static JsonElement ParseDetail(string text)
    {
        try { return JsonSerializer.Deserialize<JsonElement>(text); }
        catch (JsonException) { return JsonSerializer.SerializeToElement(text); }
    }

    private static GeminiPart ErrorReply(GeminiFunctionCall call, string error) => Reply(call, new { error });

    private static GeminiPart Reply(GeminiFunctionCall call, object result) =>
        new() { FunctionResponse = new(call.Name, JsonSerializer.SerializeToElement(result, GeminiWire.Options), call.Id) };

    private static GeminiPart NormalizeCall(GeminiPart part) => part.FunctionCall is { Args.ValueKind: JsonValueKind.Undefined } call
        ? part with { FunctionCall = call with { Args = EmptyArgs } } : part;

    private static string? FinalInstruction(GeminiRequest request, bool forced) => forced
        ? $"{request.SystemInstruction}\nNo further lookups are available for this turn. Give your final response now using only what you have already verified; leave unverified details out rather than mentioning lookup limits or internal checks."
        : request.SystemInstruction;

    private static GeminiResponse Combine(IReadOnlyList<GeminiResponse> chunks) => new()
    {
        Parts = chunks.SelectMany(chunk => chunk.Parts).ToArray(),
        FinishReason = chunks.Select(chunk => chunk.FinishReason).LastOrDefault(reason => reason is not null),
        Usage = chunks.Select(chunk => chunk.Usage).LastOrDefault(record => record is not null)
    };
}

using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;
using Fermata.Core.Stores;
using Microsoft.Extensions.DependencyInjection;

namespace Fermata.Agent.Tests;

public sealed class LessonChatServiceTests
{
    [Fact]
    public async Task RejectsOversizedUtf8MessageBeforeInvokingFlash()
    {
        var store = new MemoryStorage();
        var gemini = new FakeGemini();
        using var provider = TestContext.Services(store, gemini, options => options.MaxMessageBytes = 3);
        var events = await SendAsync(provider, "chat", "éé", TestContext.Token);
        Assert.Contains("too large", Assert.Single(events).Error);
        Assert.Empty(gemini.JsonRequests);
        Assert.Empty(gemini.Streams);
    }

    [Fact]
    public async Task RejectsConversationAtUserTurnCapBeforeInvokingFlash()
    {
        var storage = new MemoryStorage();
        var gemini = new FakeGemini();
        var session = TestContext.Session().Session;
        await storage.WriteJsonAsync(StorageKeys.ChatConversation(session, "full"), new ChatConversation
        {
            ConversationId = "full", SessionId = session.SessionId, UserId = session.UserId,
            Messages = [new() { Role = "user", Content = "First turn" }, new() { Role = "teacher", Content = "Reply" }]
        }, TestContext.Token);
        using var provider = TestContext.Services(storage, gemini, options => options.MaxConversationTurns = 1);
        Assert.Contains("1-turn limit", Assert.Single(await SendAsync(provider, "full", "Again?", TestContext.Token)).Error);
        Assert.Empty(gemini.JsonRequests);
    }

    [Fact]
    public async Task DailyCapAppliesAcrossConversations()
    {
        var gemini = new FakeGemini();
        using var provider = TestContext.Services(new(), gemini, options => options.MaxDailyTurns = 1);
        Assert.Equal("done", (await SendAsync(provider, "first", "How is my phrasing?", TestContext.Token))[^1].Type);
        Assert.Contains("Daily chat limit", Assert.Single(await SendAsync(provider, "second", "What about tempo?", TestContext.Token)).Error);
        Assert.Single(gemini.JsonRequests);
    }

    [Fact]
    public async Task FlashRejectsOffTopicWithoutWritingConversation()
    {
        var storage = new MemoryStorage();
        var gemini = new FakeGemini { JsonReply = """{"allowed":false}""" };
        using var provider = TestContext.Services(storage, gemini);
        var error = Assert.Single(await SendAsync(provider, "chat", "Write a travel itinerary", TestContext.Token));
        Assert.Equal("error", error.Type);
        Assert.Contains("music lesson", error.Error);
        Assert.Equal("gemini-4-hydrogen", Assert.Single(gemini.JsonRequests).Model);
        Assert.Empty(gemini.Streams);
        Assert.Null(await new ChatStore(storage).LoadAsync(TestContext.Session().Session, "chat", TestContext.Token));
    }

    [Fact]
    public async Task StreamsAndPersistsCompleteReplyBeforeDone()
    {
        var storage = new MemoryStorage();
        var gemini = new FakeGemini();
        using var provider = TestContext.Services(storage, gemini);
        var events = await SendAsync(provider, "chat", "How should I practice this?", TestContext.Token);
        Assert.Equal(["start", "delta", "delta", "done"], events.Select(item => item.Type).ToArray());
        var thread = await new ChatStore(storage).LoadAsync(TestContext.Session().Session, "chat", TestContext.Token);
        Assert.Collection(thread!.Messages,
            user => Assert.Equal("How should I practice this?", user.Content),
            teacher => Assert.Equal("Try a slower repetition.", teacher.Content));
        Assert.Contains("Current student question", Assert.Single(gemini.Streams).Turns[0].Parts[0].Text);
    }

    [Fact]
    public async Task GroundedChatEnablesScoreInspectionAndPersistsAudit()
    {
        var storage = new MemoryStorage();
        var session = TestContext.Session(true);
        var masterclass = new MasterclassManifest { Masterclass = new("tenant", "user", "piece"), PieceName = "Adagio" };
        await storage.WriteJsonAsync(StorageKeys.MasterclassArtifact(masterclass.Masterclass, "reference/score_prep.json"),
            new ScorePrepResult(), TestContext.Token);
        var gemini = new FakeGemini { ToolLoop = async (request, tools, handle, cap, ct) =>
        {
            Assert.Equal(10, cap);
            Assert.Contains(tools, tool => tool.Name == "inspect_bar");
            Assert.Contains(tools, tool => tool.Name == "read_score");
            Assert.Contains("## Teacher Voice", request.SystemInstruction);
            Assert.Contains("## Private Preparation & Verification", request.SystemInstruction);
            Assert.Contains("verify against the crop", request.SystemInstruction);
            Assert.Contains(await handle(new("read_score", TestContext.Json("""{"measure":13}""")), ct),
                part => part.InlineData is not null);
            return new() { Response = new() { Parts = [new() { Text = "Read the accidental before playing." }] },
                ToolCalls = [new() { Name = "read_score", Status = "ok" }] };
        } };
        using var provider = TestContext.Services(storage, gemini);
        using var scope = provider.CreateScope();
        var chat = scope.ServiceProvider.GetRequiredService<IChatService>();
        var events = await chat.SendMessageAsync(session, masterclass, "chat", "What does this bar say?", "key", TestContext.Token)
            .ToListAsync(TestContext.Token);
        Assert.Equal(["start", "tool_call", "delta", "done"], events.Select(item => item.Type).ToArray());
        var thread = await new ChatStore(storage).LoadAsync(session.Session, "chat", TestContext.Token);
        Assert.Equal("read_score", Assert.Single(thread!.Messages[1].ToolCalls).Name);
    }

    private static async Task<List<ChatStreamEvent>> SendAsync(ServiceProvider provider, string id, string message, CancellationToken ct)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IChatService>()
            .SendMessageAsync(TestContext.Session(), null, id, message, "test-key", ct).ToListAsync(ct);
    }
}

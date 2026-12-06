using Fermata.Core.Models;
using Fermata.Core.Stores;

namespace Fermata.Core.Tests;

public sealed class CommunityStoreTests : IDisposable
{
    private readonly StorageWorkspace workspace = new();

    [Fact]
    public async Task Index_upserts_filters_orders_limits_and_removes()
    {
        var index = new ObjectStorageCommunityIndex(workspace.Storage);
        var entry = new SharedLessonIndexEntry
        {
            ShareToken = "first", TenantId = "tenant", OwnerUserId = "owner", OwnerDisplayName = "Owner",
            SessionId = "lesson", PieceName = "Prelude", Instrument = "Violin", Visibility = LessonVisibility.Community,
            SummarySnippet = "Steady pulse", PublishedAt = DateTimeOffset.UtcNow
        };
        await index.UpsertAsync(entry);
        await index.UpsertAsync(entry with { SummarySnippet = "Clear tone" });
        await index.UpsertAsync(entry with { ShareToken = "latest", Instrument = "Piano", PublishedAt = entry.PublishedAt.AddDays(1) });
        await index.UpsertAsync(entry with { ShareToken = "unlisted", Visibility = LessonVisibility.Unlisted });
        await index.UpsertAsync(entry with { ShareToken = "private", Visibility = LessonVisibility.Private });

        Assert.Equal("Clear tone", (await index.FindByTokenAsync("first"))?.SummarySnippet);
        Assert.Equal(new[] { "latest", "first" }, (await index.ListCommunityAsync()).Select(e => e.ShareToken));
        Assert.Equal("first", Assert.Single(await index.ListCommunityAsync("violin", "TONE")).ShareToken);
        Assert.Empty(await index.ListCommunityAsync(query: "absent"));
        Assert.Equal("latest", Assert.Single(await index.ListCommunityAsync(limit: 1)).ShareToken);
        await index.RemoveAsync("first");
        Assert.Null(await index.FindByTokenAsync("first"));
        for (var i = 0; i < 55; i++)
            await index.UpsertAsync(entry with { ShareToken = $"extra-{i}", PublishedAt = entry.PublishedAt.AddMinutes(i) });
        Assert.Equal(30, (await index.ListCommunityAsync()).Count);
        Assert.Equal(50, (await index.ListCommunityAsync(limit: 100)).Count);
        Assert.Single(await index.ListCommunityAsync(limit: 0));
    }

    [Fact]
    public async Task Peer_comments_are_token_scoped_and_sort_untimed_comments_last()
    {
        var peers = new PeerCommentStore(workspace.Storage);
        var comment = new PeerComment
        {
            CommentId = "one", ShareToken = "share", AuthorUserId = "author", AuthorDisplayName = "Author",
            Body = "Try slowly", CreatedAt = DateTimeOffset.UtcNow
        };
        await peers.SaveAsync(comment);
        await peers.SaveAsync(comment with { CommentId = "two", TimestampSec = 2 });
        await peers.SaveAsync(comment with { CommentId = "three", TimestampSec = 2, CreatedAt = comment.CreatedAt.AddSeconds(1) });
        await peers.SaveAsync(comment with { ShareToken = "other" });
        await peers.SaveAsync(comment with { Body = "Updated" });
        Assert.Equal("Updated", (await peers.LoadAsync("share", "one"))?.Body);
        Assert.Equal(new[] { "two", "three", "one" }, (await peers.ListAsync("share")).Select(c => c.CommentId));
        await peers.DeleteAsync("share", "one");
        Assert.Null(await peers.LoadAsync("share", "one"));
        Assert.NotNull(await peers.LoadAsync("other", "one"));
    }

    [Theory]
    [InlineData("PRELUDE")]
    [InlineData("ALLEGRO")]
    [InlineData("VIOL")]
    [InlineData("OWNER")]
    [InlineData("PULSE")]
    public async Task Index_searches_all_community_fields_case_insensitively(string query)
    {
        var index = new ObjectStorageCommunityIndex(workspace.Storage);
        var entry = new SharedLessonIndexEntry
        {
            ShareToken = "share", TenantId = "tenant", OwnerUserId = "owner", OwnerDisplayName = "Owner",
            SessionId = "lesson", PieceName = "Prelude", Movement = "Allegro", Instrument = "Violin",
            Visibility = LessonVisibility.Community, SummarySnippet = "Steady pulse", PublishedAt = DateTimeOffset.UtcNow
        };
        await index.UpsertAsync(entry);
        Assert.Equal(entry, Assert.Single(await index.ListCommunityAsync("violin", query)));
    }

    public void Dispose() => workspace.Dispose();
}

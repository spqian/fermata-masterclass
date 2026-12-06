using System.Globalization;
using Azure;
using Azure.Core;
using Azure.Data.Tables;
using Azure.Data.Tables.Models;
using Fermata.Core.Models;
using Fermata.Core.Stores;

namespace Fermata.Core.Tests;

public sealed class AzureTableCommunityIndexTests
{
    [Theory]
    [InlineData("2026-12-05T12:34:56.1234567+05:30")]
    [InlineData("0001-01-01T00:00:00.0000000+00:00")]
    [InlineData("9999-12-31T23:59:59.9999999+00:00")]
    public async Task Upsert_round_trips_every_field_and_preserves_offset_and_ticks(string publishedAt)
    {
        var table = new MemoryTableClient();
        var index = new AzureTableCommunityIndex(table);
        var entry = Entry("share") with
        {
            PublishedAt = DateTimeOffset.ParseExact(publishedAt, "O", CultureInfo.InvariantCulture),
            Movement = "Allegro", HasScore = true, PeerCommentCount = 7
        };
        Assert.Equal(0, table.CreateCalls);

        await index.UpsertAsync(entry);
        var found = await index.FindByTokenAsync(entry.ShareToken);

        Assert.Equal(entry, found);
        Assert.Equal(entry.PublishedAt.Offset, found!.PublishedAt.Offset);
        Assert.Equal(entry.PublishedAt.UtcTicks, found.PublishedAt.UtcTicks);
        var feedRowKey = string.Create(CultureInfo.InvariantCulture,
            $"{DateTimeOffset.MaxValue.Ticks - entry.PublishedAt.UtcTicks:D19}_{entry.ShareToken}");
        Assert.Equal(feedRowKey, table.Rows[("token", entry.ShareToken)].GetString("FeedRowKey"));
        Assert.True(table.Rows.ContainsKey(("community", feedRowKey)));
        Assert.Equal(1, table.CreateCalls);
        Assert.Equal(0, table.QueryCalls);

        var updated = entry with { Movement = null, Instrument = null, HasScore = false, PeerCommentCount = 0 };
        await index.UpsertAsync(updated);
        Assert.Equal(updated, await index.FindByTokenAsync(entry.ShareToken));
        Assert.Equal(updated, Assert.Single(await index.ListCommunityAsync()));
    }

    [Fact]
    public async Task Feed_orders_newest_first_with_ordinal_token_ties_and_cleans_old_publication_rows()
    {
        var table = new MemoryTableClient();
        var index = new AzureTableCommunityIndex(table);
        var first = Entry("first");
        await index.UpsertAsync(first);
        await index.UpsertAsync(first with { ShareToken = "z-tie", PublishedAt = first.PublishedAt.AddDays(1) });
        await index.UpsertAsync(first with
        {
            ShareToken = "a-tie", PublishedAt = first.PublishedAt.AddDays(1).ToOffset(TimeSpan.FromHours(-4))
        });
        await index.UpsertAsync(first with { ShareToken = "old", PublishedAt = first.PublishedAt.AddTicks(-1) });
        Assert.Equal(new[] { "a-tie", "z-tie", "first", "old" },
            (await index.ListCommunityAsync()).Select(e => e.ShareToken));

        var oldFeedRowKey = table.Rows[("token", "first")].GetString("FeedRowKey")!;
        var republished = first with { PublishedAt = first.PublishedAt.AddDays(2), SummarySnippet = "Updated" };
        await index.UpsertAsync(republished);
        Assert.False(table.Rows.ContainsKey(("community", oldFeedRowKey)));
        Assert.Equal(new[] { "first", "a-tie", "z-tie", "old" },
            (await index.ListCommunityAsync()).Select(e => e.ShareToken));
        Assert.Equal(republished, await index.FindByTokenAsync("first"));
    }

    [Theory]
    [InlineData("PRELUDE")]
    [InlineData("ALLEGRO")]
    [InlineData("VIOL")]
    [InlineData("OWNER")]
    [InlineData("PULSE")]
    [InlineData("  ")]
    public async Task Filters_match_all_search_fields_case_insensitively(string query)
    {
        var index = new AzureTableCommunityIndex(new MemoryTableClient());
        var entry = Entry("match") with { Movement = "Allegro" };
        await index.UpsertAsync(entry);
        Assert.Equal(entry, Assert.Single(await index.ListCommunityAsync("vIoLiN", query)));
        Assert.Empty(await index.ListCommunityAsync("piano", query));
        Assert.Empty(await index.ListCommunityAsync("viol", query));
        Assert.Empty(await index.ListCommunityAsync(query: "absent"));
    }

    [Fact]
    public async Task Filtering_crosses_pages_and_stops_after_matching_limit()
    {
        var table = new MemoryTableClient();
        var index = new AzureTableCommunityIndex(table);
        for (var i = 0; i < 8; i++)
            await index.UpsertAsync(Entry($"share-{i}") with
            {
                PublishedAt = Entry("base").PublishedAt.AddMinutes(i),
                Instrument = i >= 6 ? "Piano" : "Violin"
            });

        Assert.Equal(new[] { "share-5", "share-4" },
            (await index.ListCommunityAsync("violin", "pulse", 2)).Select(e => e.ShareToken));
        Assert.Equal(2, table.QueryPagesRead);
        table.QueryPagesRead = 0;
        Assert.Single(await index.ListCommunityAsync(limit: 1));
        Assert.Equal(1, table.QueryPagesRead);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(2, 2)]
    [InlineData(100, 50)]
    public async Task Limits_match_object_index_clamping(int limit, int expected)
    {
        var index = new AzureTableCommunityIndex(new MemoryTableClient());
        for (var i = 0; i < 55; i++)
            await index.UpsertAsync(Entry($"share-{i:D2}"));
        Assert.Equal(expected, (await index.ListCommunityAsync(limit: limit)).Count);
        Assert.Equal(30, (await index.ListCommunityAsync()).Count);
    }

    [Fact]
    public async Task Visibility_transitions_keep_unlisted_token_and_remove_private_token()
    {
        var table = new MemoryTableClient();
        var index = new AzureTableCommunityIndex(table);
        var community = Entry("share");
        await index.UpsertAsync(community);
        Assert.Single(await index.ListCommunityAsync());

        var unlisted = community with { Visibility = LessonVisibility.Unlisted };
        await index.UpsertAsync(unlisted);
        Assert.Equal(unlisted, await index.FindByTokenAsync("share"));
        Assert.Empty(await index.ListCommunityAsync());
        await index.UpsertAsync(unlisted);
        Assert.Equal(unlisted, await index.FindByTokenAsync("share"));

        await index.RemoveAsync("share");
        Assert.Null(await index.FindByTokenAsync("share"));
        Assert.Empty(await index.ListCommunityAsync());
        Assert.Empty(table.Rows);
    }

    [Fact]
    public async Task Initially_unlisted_and_private_entries_never_enter_feed()
    {
        var index = new AzureTableCommunityIndex(new MemoryTableClient());
        var unlisted = Entry("unlisted") with { Visibility = LessonVisibility.Unlisted };
        var privateEntry = Entry("private") with { Visibility = LessonVisibility.Private };
        await index.UpsertAsync(unlisted);
        await index.UpsertAsync(privateEntry);
        Assert.Equal(unlisted, await index.FindByTokenAsync("unlisted"));
        Assert.Equal(privateEntry, await index.FindByTokenAsync("private"));
        Assert.Empty(await index.ListCommunityAsync(" ", " "));

        await index.UpsertAsync(unlisted with { Visibility = LessonVisibility.Community });
        Assert.Equal("unlisted", Assert.Single(await index.ListCommunityAsync()).ShareToken);
        await index.UpsertAsync(unlisted with { Visibility = LessonVisibility.Private });
        Assert.Empty(await index.ListCommunityAsync());
    }

    [Fact]
    public async Task Removal_immediately_revokes_community_and_is_idempotent_on_missing_rows()
    {
        var table = new MemoryTableClient();
        var index = new AzureTableCommunityIndex(table);
        Assert.Null(await index.FindByTokenAsync("missing"));
        await index.RemoveAsync("missing");
        await index.UpsertAsync(Entry("share"));
        await index.RemoveAsync("share");
        Assert.Null(await index.FindByTokenAsync("share"));
        Assert.Empty(await index.ListCommunityAsync());
        await index.RemoveAsync("share");

        await index.UpsertAsync(Entry("partial"));
        var key = table.Rows[("token", "partial")].GetString("FeedRowKey")!;
        table.Rows.Remove(("community", key));
        await index.RemoveAsync("partial");
        Assert.Null(await index.FindByTokenAsync("partial"));
    }

    [Fact]
    public async Task Initialization_is_lazy_once_under_concurrent_operations_and_retries_failures()
    {
        var table = new MemoryTableClient { CreateFailure = new RequestFailedException(503, "Unavailable") };
        var index = new AzureTableCommunityIndex(table);
        await Assert.ThrowsAsync<RequestFailedException>(() => index.FindByTokenAsync("missing"));
        Assert.Equal(1, table.CreateCalls);
        Assert.Equal(0, table.PointReads);
        table.CreateFailure = null;
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => index.FindByTokenAsync("missing")));
        await index.ListCommunityAsync();
        await index.RemoveAsync("missing");
        await index.UpsertAsync(Entry("share"));
        Assert.Equal(2, table.CreateCalls);
    }

    [Fact]
    public async Task Cancellation_and_non_404_errors_are_not_hidden()
    {
        var table = new MemoryTableClient();
        var index = new AzureTableCommunityIndex(table);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => index.FindByTokenAsync("share", canceled.Token));
        Assert.Equal(0, table.CreateCalls);

        using var source = new CancellationTokenSource();
        await index.UpsertAsync(Entry("share"), source.Token);
        await index.FindByTokenAsync("share", source.Token);
        await index.ListCommunityAsync(ct: source.Token);
        await index.RemoveAsync("share", source.Token);
        Assert.All(table.CancellationTokens, token => Assert.Equal(source.Token, token));

        table.DeleteFailure = new RequestFailedException(403, "Forbidden");
        var error = await Assert.ThrowsAsync<RequestFailedException>(() => index.RemoveAsync("missing"));
        Assert.Equal(403, error.Status);
        table.ReadFailure = new RequestFailedException(500, "Read failed");
        error = await Assert.ThrowsAsync<RequestFailedException>(() => index.FindByTokenAsync("missing"));
        Assert.Equal(500, error.Status);
    }

    [Fact]
    public async Task Invalid_persisted_visibility_is_reported()
    {
        var table = new MemoryTableClient();
        var index = new AzureTableCommunityIndex(table);
        await index.UpsertAsync(Entry("share"));
        table.Rows[("token", "share")]["Visibility"] = "Unknown";
        await Assert.ThrowsAsync<ArgumentException>(() => index.FindByTokenAsync("share"));
    }

    private static SharedLessonIndexEntry Entry(string shareToken) => new()
    {
        ShareToken = shareToken, TenantId = "tenant", OwnerUserId = "owner-id", OwnerDisplayName = "Owner",
        SessionId = "lesson", PieceName = "Prelude", Instrument = "Violin", Visibility = LessonVisibility.Community,
        SummarySnippet = "Steady pulse", PublishedAt = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero).AddTicks(7)
    };

    private sealed class MemoryTableClient : TableClient
    {
        public Dictionary<(string Partition, string Row), TableEntity> Rows { get; } = [];
        public List<CancellationToken> CancellationTokens { get; } = [];
        public int CreateCalls { get; private set; }
        public int PointReads { get; private set; }
        public int QueryCalls { get; private set; }
        public int QueryPagesRead { get; set; }
        public RequestFailedException? CreateFailure { get; set; }
        public RequestFailedException? DeleteFailure { get; set; }
        public RequestFailedException? ReadFailure { get; set; }

        public override async Task<Response<TableItem>> CreateIfNotExistsAsync(CancellationToken cancellationToken = default)
        {
            CheckCancellation(cancellationToken);
            CreateCalls++;
            await Task.Yield();
            if (CreateFailure is not null)
                throw CreateFailure;
            return Response.FromValue(new TableItem("communityindex"), new TestResponse(201));
        }

        public override Task<Response> UpsertEntityAsync<T>(T entity, TableUpdateMode mode = TableUpdateMode.Merge,
            CancellationToken cancellationToken = default)
        {
            CheckCancellation(cancellationToken);
            Assert.Equal(TableUpdateMode.Replace, mode);
            var row = Assert.IsType<TableEntity>(entity);
            Rows[(row.PartitionKey, row.RowKey)] = Copy(row);
            return Task.FromResult<Response>(new TestResponse(204));
        }

        public override Task<NullableResponse<T>> GetEntityIfExistsAsync<T>(string partitionKey, string rowKey,
            IEnumerable<string>? select = null, CancellationToken cancellationToken = default)
        {
            CheckCancellation(cancellationToken);
            PointReads++;
            if (ReadFailure is not null)
                throw ReadFailure;
            return Task.FromResult<NullableResponse<T>>(Rows.TryGetValue((partitionKey, rowKey), out var row)
                ? Response.FromValue(Assert.IsType<T>(Copy(row)), new TestResponse(200))
                : new MissingResponse<T>());
        }

        public override Task<Response> DeleteEntityAsync(string partitionKey, string rowKey, ETag ifMatch = default,
            CancellationToken cancellationToken = default)
        {
            CheckCancellation(cancellationToken);
            if (DeleteFailure is not null)
                throw DeleteFailure;
            if (!Rows.Remove((partitionKey, rowKey)))
                throw new RequestFailedException(404, "Not found");
            return Task.FromResult<Response>(new TestResponse(204));
        }

        public override AsyncPageable<T> QueryAsync<T>(string? filter = null, int? maxPerPage = null,
            IEnumerable<string>? select = null, CancellationToken cancellationToken = default)
        {
            CheckCancellation(cancellationToken);
            Assert.Equal("PartitionKey eq 'community'", filter);
            QueryCalls++;
            var entries = Rows.Values.Where(row => row.PartitionKey == "community")
                .OrderBy(row => row.RowKey, StringComparer.Ordinal).Select(row => Assert.IsType<T>(Copy(row))).ToArray();
            return AsyncPageable<T>.FromPages(Pages(entries, cancellationToken));
        }

        private IEnumerable<Page<T>> Pages<T>(T[] entries, CancellationToken ct)
        {
            for (var offset = 0; offset < entries.Length; offset += 2)
            {
                ct.ThrowIfCancellationRequested();
                QueryPagesRead++;
                yield return Page<T>.FromValues(entries.Skip(offset).Take(2).ToArray(),
                    offset + 2 < entries.Length ? (offset + 2).ToString(CultureInfo.InvariantCulture) : null,
                    new TestResponse(200));
            }
        }

        private void CheckCancellation(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            CancellationTokens.Add(ct);
        }

        private static TableEntity Copy(TableEntity row) => new(row.ToDictionary(pair => pair.Key, pair => pair.Value));
    }

    private sealed class MissingResponse<T> : NullableResponse<T>
    {
        public override bool HasValue => false;
        public override T Value => throw new InvalidOperationException("Not found.");
        public override Response GetRawResponse() => new TestResponse(404);
    }

    private sealed class TestResponse(int status) : Response
    {
        public override int Status => status;
        public override string ReasonPhrase => "";
        public override Stream? ContentStream { get; set; }
        public override string ClientRequestId { get; set; } = "";
        public override void Dispose() { }
        protected override bool ContainsHeader(string name) => false;
        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];
        protected override bool TryGetHeader(string name, out string value) { value = ""; return false; }
        protected override bool TryGetHeaderValues(string name, out IEnumerable<string> values) { values = []; return false; }
    }
}

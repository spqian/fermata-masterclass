using System.Globalization;
using Azure;
using Azure.Data.Tables;
using Azure.Identity;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;

namespace Fermata.Core.Stores;

public sealed class AzureTableCommunityIndex(TableClient table) : ICommunityIndex
{
    private readonly SemaphoreSlim initializationGate = new(1, 1);
    private bool initialized;

    public AzureTableCommunityIndex(Uri tableServiceUri, string tableName = "communityindex")
        : this(new TableServiceClient(tableServiceUri, new DefaultAzureCredential()).GetTableClient(tableName))
    {
    }

    public async Task UpsertAsync(SharedLessonIndexEntry entry, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct).ConfigureAwait(false);
        var previous = await table.GetEntityIfExistsAsync<TableEntity>("token", entry.ShareToken,
            cancellationToken: ct).ConfigureAwait(false);
        var feedRowKey = string.Create(CultureInfo.InvariantCulture,
            $"{DateTimeOffset.MaxValue.Ticks - entry.PublishedAt.UtcTicks:D19}_{entry.ShareToken}");
        var token = ToEntity(entry, "token", entry.ShareToken);
        token["FeedRowKey"] = feedRowKey;
        await table.UpsertEntityAsync(token, TableUpdateMode.Replace, ct).ConfigureAwait(false);

        if (entry.Visibility == LessonVisibility.Community)
            await table.UpsertEntityAsync(ToEntity(entry, "community", feedRowKey),
                TableUpdateMode.Replace, ct).ConfigureAwait(false);

        if (previous.HasValue)
        {
            var oldFeedRowKey = previous.Value!.GetString("FeedRowKey")!;
            if (entry.Visibility != LessonVisibility.Community || oldFeedRowKey != feedRowKey)
                await DeleteIfExistsAsync("community", oldFeedRowKey, ct).ConfigureAwait(false);
        }
    }

    public async Task RemoveAsync(string shareToken, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct).ConfigureAwait(false);
        var token = await table.GetEntityIfExistsAsync<TableEntity>("token", shareToken,
            cancellationToken: ct).ConfigureAwait(false);
        if (token.HasValue)
            await DeleteIfExistsAsync("community", token.Value!.GetString("FeedRowKey")!, ct).ConfigureAwait(false);
        await DeleteIfExistsAsync("token", shareToken, ct).ConfigureAwait(false);
    }

    public async Task<SharedLessonIndexEntry?> FindByTokenAsync(string shareToken, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct).ConfigureAwait(false);
        var token = await table.GetEntityIfExistsAsync<TableEntity>("token", shareToken,
            cancellationToken: ct).ConfigureAwait(false);
        return token.HasValue ? FromEntity(token.Value!) : null;
    }

    public async Task<IReadOnlyList<SharedLessonIndexEntry>> ListCommunityAsync(string? instrument = null,
        string? query = null, int limit = 30, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct).ConfigureAwait(false);
        var entries = new List<SharedLessonIndexEntry>();
        await foreach (var row in table.QueryAsync<TableEntity>("PartitionKey eq 'community'",
            cancellationToken: ct).WithCancellation(ct).ConfigureAwait(false))
        {
            var entry = FromEntity(row);
            if (!CommunityIndexFilter.Matches(entry, instrument, query))
                continue;
            entries.Add(entry);
            if (entries.Count == Math.Clamp(limit, 1, 50))
                break;
        }
        return entries;
    }

    private async Task EnsureTableAsync(CancellationToken ct)
    {
        await initializationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!initialized)
            {
                await table.CreateIfNotExistsAsync(ct).ConfigureAwait(false);
                initialized = true;
            }
        }
        finally
        {
            initializationGate.Release();
        }
    }

    private async Task DeleteIfExistsAsync(string partitionKey, string rowKey, CancellationToken ct)
    {
        try
        {
            await table.DeleteEntityAsync(partitionKey, rowKey, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
        }
    }

    private static TableEntity ToEntity(SharedLessonIndexEntry entry, string partitionKey, string rowKey)
    {
        var entity = new TableEntity(partitionKey, rowKey)
        {
            ["ShareToken"] = entry.ShareToken,
            ["TenantId"] = entry.TenantId,
            ["OwnerUserId"] = entry.OwnerUserId,
            ["OwnerDisplayName"] = entry.OwnerDisplayName,
            ["SessionId"] = entry.SessionId,
            ["PieceName"] = entry.PieceName,
            ["HasScore"] = entry.HasScore,
            ["Visibility"] = entry.Visibility.ToString(),
            ["SummarySnippet"] = entry.SummarySnippet,
            // Round-trip text preserves offsets and every tick without Table datetime range restrictions.
            ["PublishedAt"] = entry.PublishedAt.ToString("O", CultureInfo.InvariantCulture),
            ["PeerCommentCount"] = entry.PeerCommentCount
        };
        if (entry.Movement is not null)
            entity["Movement"] = entry.Movement;
        if (entry.Instrument is not null)
            entity["Instrument"] = entry.Instrument;
        return entity;
    }

    private static SharedLessonIndexEntry FromEntity(TableEntity entity) => new()
    {
        ShareToken = entity.GetString("ShareToken")!,
        TenantId = entity.GetString("TenantId")!,
        OwnerUserId = entity.GetString("OwnerUserId")!,
        OwnerDisplayName = entity.GetString("OwnerDisplayName")!,
        SessionId = entity.GetString("SessionId")!,
        PieceName = entity.GetString("PieceName")!,
        Movement = entity.GetString("Movement"),
        Instrument = entity.GetString("Instrument"),
        HasScore = entity.GetBoolean("HasScore")!.Value,
        Visibility = Enum.Parse<LessonVisibility>(entity.GetString("Visibility")!),
        SummarySnippet = entity.GetString("SummarySnippet")!,
        PublishedAt = DateTimeOffset.ParseExact(entity.GetString("PublishedAt")!, "O",
            CultureInfo.InvariantCulture, DateTimeStyles.None),
        PeerCommentCount = entity.GetInt32("PeerCommentCount")!.Value
    };
}

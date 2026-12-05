using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Core.Stores;

public sealed class SponsorshipStore(IObjectStorage storage)
{
    private readonly StoredDocuments documents = new(storage);

    public Task SaveInviteAsync(SponsorshipInvite invite, CancellationToken ct = default) =>
        storage.WriteJsonAsync(StorageKeys.SponsorshipInvite(invite.InviteId), invite, ct);

    public Task<SponsorshipInvite?> LoadInviteAsync(string inviteId, CancellationToken ct = default) =>
        documents.FindAsync<SponsorshipInvite>(StorageKeys.SponsorshipInvite(inviteId), ct);

    public Task DeleteInviteAsync(string inviteId, CancellationToken ct = default) =>
        storage.DeleteAsync(StorageKeys.SponsorshipInvite(inviteId), ct);

    public async Task<IReadOnlyList<SponsorshipInvite>> ListInvitesAsync(string teacherId, CancellationToken ct = default)
    {
        ObjectKey.ValidateId(teacherId, nameof(teacherId));
        var invites = await documents.ListAsync<SponsorshipInvite>(
            StorageKeys.SponsorshipInvitesPrefix, StoredDocuments.IsDirectJson, ct).ConfigureAwait(false);
        return invites.Where(invite => invite.TeacherId == teacherId).OrderByDescending(invite => invite.CreatedAt).ToArray();
    }

    public Task SaveRecordAsync(SponsorshipRecord record, CancellationToken ct = default) =>
        storage.WriteJsonAsync(StorageKeys.SponsorshipRecord(record.StudentId), record, ct);

    public Task<SponsorshipRecord?> LoadRecordAsync(string studentId, CancellationToken ct = default) =>
        documents.FindAsync<SponsorshipRecord>(StorageKeys.SponsorshipRecord(studentId), ct);

    public Task DeleteRecordAsync(string studentId, CancellationToken ct = default) =>
        storage.DeleteAsync(StorageKeys.SponsorshipRecord(studentId), ct);

    public async Task<IReadOnlyList<SponsorshipRecord>> ListRecordsAsync(string teacherId, CancellationToken ct = default)
    {
        ObjectKey.ValidateId(teacherId, nameof(teacherId));
        var records = await documents.ListAsync<SponsorshipRecord>(
            StorageKeys.SponsorshipRecordsPrefix, StoredDocuments.IsDirectJson, ct).ConfigureAwait(false);
        return records.Where(record => record.TeacherId == teacherId).OrderByDescending(record => record.CreatedAt).ToArray();
    }

    public Task SaveUsageAsync(DailyUsageLedger ledger, CancellationToken ct = default) =>
        storage.WriteJsonAsync(StorageKeys.DailyUsage(ledger.StudentId, ledger.DateUtc), ledger, ct);

    public Task<DailyUsageLedger?> LoadUsageAsync(string studentId, DateOnly dateUtc, CancellationToken ct = default) =>
        documents.FindAsync<DailyUsageLedger>(StorageKeys.DailyUsage(studentId, dateUtc), ct);

    public async Task<IReadOnlyList<DailyUsageLedger>> ListUsageAsync(string studentId, CancellationToken ct = default)
    {
        var ledgers = await documents.ListAsync<DailyUsageLedger>(
            StorageKeys.DailyUsagePrefix(studentId), StoredDocuments.IsDirectJson, ct).ConfigureAwait(false);
        return ledgers.Where(ledger => ledger.StudentId == studentId).OrderByDescending(ledger => ledger.DateUtc).ToArray();
    }

    public Task DeleteUsageAsync(string studentId, DateOnly dateUtc, CancellationToken ct = default) =>
        storage.DeleteAsync(StorageKeys.DailyUsage(studentId, dateUtc), ct);
}

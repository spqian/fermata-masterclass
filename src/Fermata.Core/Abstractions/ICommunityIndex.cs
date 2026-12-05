using Fermata.Core.Models;

namespace Fermata.Core.Abstractions;

public interface ICommunityIndex
{
    Task UpsertAsync(SharedLessonIndexEntry entry, CancellationToken ct = default);
    Task RemoveAsync(string shareToken, CancellationToken ct = default);
    Task<SharedLessonIndexEntry?> FindByTokenAsync(string shareToken, CancellationToken ct = default);
    Task<IReadOnlyList<SharedLessonIndexEntry>> ListCommunityAsync(string? instrument = null, string? query = null,
        int limit = 30, CancellationToken ct = default);
}

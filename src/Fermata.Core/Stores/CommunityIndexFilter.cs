using Fermata.Core.Models;

namespace Fermata.Core.Stores;

internal static class CommunityIndexFilter
{
    public static bool Matches(SharedLessonIndexEntry entry, string? instrument, string? query) =>
        entry.Visibility == LessonVisibility.Community
        && (string.IsNullOrWhiteSpace(instrument)
            || string.Equals(entry.Instrument, instrument, StringComparison.OrdinalIgnoreCase))
        && (string.IsNullOrWhiteSpace(query)
            || entry.PieceName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (entry.Movement?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            || (entry.Instrument?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            || entry.OwnerDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || entry.SummarySnippet.Contains(query, StringComparison.OrdinalIgnoreCase));
}

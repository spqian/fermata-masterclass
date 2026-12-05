using System.Buffers;
using System.Text.RegularExpressions;

namespace Fermata.Core.Storage;

internal static partial class ObjectKey
{
    internal const string StagingPrefix = ".fermata-write-";

    private static readonly SearchValues<char> InvalidCharacters = SearchValues.Create("\\:*?\"<>|");

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsDeviceName();

    internal static string ValidateId(string id, string parameter)
    {
        if (string.IsNullOrWhiteSpace(id) || id != id.Trim() || id.Contains('/') ||
            id.Contains("..", StringComparison.Ordinal) || !IsSegment(id))
            throw new ArgumentException("ID must be a non-empty, path-safe segment.", parameter);
        return id;
    }

    internal static string Validate(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!key.Split('/').All(IsSegment))
            throw new ArgumentException("Object key must contain only safe relative path segments.", nameof(key));
        return key;
    }

    internal static string DirectoryForPrefix(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (prefix.Length == 0)
            return "";
        Validate(prefix.EndsWith('/') ? prefix[..^1] : prefix);
        return prefix[..(prefix.LastIndexOf('/') + 1)].TrimEnd('/');
    }

    private static bool IsSegment(string segment) =>
        !string.IsNullOrWhiteSpace(segment) && !segment.EndsWith('.') && !segment.EndsWith(' ') &&
        !segment.AsSpan().ContainsAny(InvalidCharacters) && !segment.Any(char.IsControl) &&
        !segment.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase) &&
        !WindowsDeviceName().IsMatch(segment.Split('.', 2)[0].TrimEnd());
}

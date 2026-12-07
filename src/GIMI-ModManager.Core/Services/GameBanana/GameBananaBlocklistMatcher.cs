using System.Text.RegularExpressions;
using GIMI_ModManager.Core.Services.GameBanana.Models;

namespace GIMI_ModManager.Core.Services.GameBanana;

/// <summary>
/// Evaluates and normalizes GameBanana store blocklist rules for authors and title/tag keywords.
/// </summary>
public static partial class GameBananaBlocklistMatcher
{
    public const string UnknownAuthorName = "Unknown";

    private static readonly char[] KeywordDelimiters = [',', '，', ';', '；', '\r', '\n'];

    [GeneratedRegex(@"(?:https?://)?(?:www\.)?gamebanana\.com/members/(?:[a-z0-9_-]+/)*?(\d+)(?:[/?#]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex MemberUrlRegex();

    public static bool CanBlockAuthor(int authorId, string? authorName)
    {
        if (authorId > 0)
            return true;

        return !string.IsNullOrWhiteSpace(authorName) &&
               !authorName.Trim().Equals(UnknownAuthorName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryParseAuthorInput(string? rawInput, out int authorId, out string authorName)
    {
        authorId = 0;
        authorName = string.Empty;

        if (string.IsNullOrWhiteSpace(rawInput))
            return false;

        var trimmed = rawInput.Trim();
        var match = MemberUrlRegex().Match(trimmed);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var parsedId) && parsedId > 0)
        {
            authorId = parsedId;
            return true;
        }

        if (!CanBlockAuthor(0, trimmed))
            return false;

        authorName = trimmed;
        return true;
    }

    public static bool IsAuthorBlocked(
        int authorId,
        string? authorName,
        IReadOnlyCollection<GbBlockedAuthorEntry> blockedAuthors)
    {
        if (blockedAuthors.Count == 0)
            return false;

        var normalizedName = NormalizeValidAuthorName(authorName);

        foreach (var entry in blockedAuthors)
        {
            if (authorId > 0 && entry.AuthorId > 0)
            {
                if (entry.AuthorId == authorId)
                    return true;
                continue;
            }

            if (normalizedName is not null)
            {
                var entryName = NormalizeValidAuthorName(entry.AuthorName);
                if (entryName is not null && normalizedName.Equals(entryName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    public static GbBlocklistMatchResult Evaluate(
        int authorId,
        string? authorName,
        string? modTitle,
        IReadOnlyList<string>? modTags,
        IReadOnlyCollection<GbBlockedAuthorEntry> blockedAuthors,
        IReadOnlyCollection<string> blockedKeywords)
    {
        var matchedAuthor = IsAuthorBlocked(authorId, authorName, blockedAuthors);
        var matchedKeyword = false;
        string? matchedKeywordText = null;

        if (blockedKeywords.Count > 0)
        {
            foreach (var keyword in blockedKeywords)
            {
                if (string.IsNullOrWhiteSpace(keyword))
                    continue;

                var trimmedKeyword = keyword.Trim();
                var titleHit = !string.IsNullOrEmpty(modTitle) &&
                               modTitle.Contains(trimmedKeyword, StringComparison.OrdinalIgnoreCase);
                var tagHit = !titleHit && modTags is { Count: > 0 } &&
                             modTags.Any(t => !string.IsNullOrEmpty(t) &&
                                              t.Contains(trimmedKeyword, StringComparison.OrdinalIgnoreCase));

                if (titleHit || tagHit)
                {
                    matchedKeyword = true;
                    matchedKeywordText = trimmedKeyword;
                    break;
                }
            }
        }

        return new GbBlocklistMatchResult(matchedAuthor, matchedKeyword, matchedKeywordText);
    }

    public static bool UpsertBlockedAuthor(
        IList<GbBlockedAuthorEntry> authors,
        int authorId,
        string? authorName,
        string? avatarUrl,
        DateTimeOffset? nowUtc = null)
    {
        if (!CanBlockAuthor(authorId, authorName))
            return false;

        var normalizedName = NormalizeValidAuthorName(authorName) ?? string.Empty;

        GbBlockedAuthorEntry? existing = null;
        foreach (var entry in authors)
        {
            if (authorId > 0 && entry.AuthorId == authorId)
            {
                existing = entry;
                break;
            }

            if (!string.IsNullOrEmpty(normalizedName))
            {
                var entryName = NormalizeValidAuthorName(entry.AuthorName);
                if (entryName is not null &&
                    entryName.Equals(normalizedName, StringComparison.OrdinalIgnoreCase) &&
                    (authorId <= 0 || entry.AuthorId <= 0))
                {
                    existing = entry;
                    break;
                }
            }
        }

        if (existing is not null)
        {
            // Backfill missing ID/avatar or refresh renamed display name when a live record is encountered.
            if (authorId > 0 && existing.AuthorId <= 0)
                existing.AuthorId = authorId;
            if (!string.IsNullOrEmpty(normalizedName))
                existing.AuthorName = normalizedName;
            if (!string.IsNullOrWhiteSpace(avatarUrl) && string.IsNullOrWhiteSpace(existing.AvatarUrl))
                existing.AvatarUrl = avatarUrl;
            return false;
        }

        authors.Insert(0, new GbBlockedAuthorEntry
        {
            AuthorId = Math.Max(0, authorId),
            AuthorName = normalizedName,
            AvatarUrl = string.IsNullOrWhiteSpace(avatarUrl) ? null : avatarUrl,
            BlockedAtUtc = nowUtc ?? DateTimeOffset.UtcNow
        });

        return true;
    }

    public static bool RemoveBlockedAuthor(
        IList<GbBlockedAuthorEntry> authors,
        int authorId,
        string? authorName)
    {
        var normalizedName = NormalizeValidAuthorName(authorName);
        var removed = false;

        for (var i = authors.Count - 1; i >= 0; i--)
        {
            var entry = authors[i];
            var matchById = authorId > 0 && entry.AuthorId == authorId;
            var matchByName = false;
            if (!matchById && normalizedName is not null && (authorId <= 0 || entry.AuthorId <= 0))
            {
                var entryName = NormalizeValidAuthorName(entry.AuthorName);
                matchByName = entryName is not null &&
                              entryName.Equals(normalizedName, StringComparison.OrdinalIgnoreCase);
            }

            if (matchById || matchByName)
            {
                authors.RemoveAt(i);
                removed = true;
            }
        }

        return removed;
    }

    public static List<string> ParseKeywords(string? rawInput)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(rawInput))
            return results;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tokens = rawInput.Split(KeywordDelimiters, StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            var trimmed = token.Trim();
            if (trimmed.Length == 0)
                continue;

            if (seen.Add(trimmed))
                results.Add(trimmed);
        }

        return results;
    }

    public static int AddKeywords(IList<string> keywords, string? rawInput)
    {
        var parsed = ParseKeywords(rawInput);
        if (parsed.Count == 0)
            return 0;

        var existing = new HashSet<string>(keywords, StringComparer.OrdinalIgnoreCase);
        var added = 0;

        for (var i = 0; i < parsed.Count; i++)
        {
            var token = parsed[i];
            if (existing.Add(token))
            {
                keywords.Insert(added, token);
                added++;
            }
        }

        return added;
    }

    public static bool RemoveKeyword(IList<string> keywords, string? keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
            return false;

        var trimmed = keyword.Trim();
        var removed = false;
        for (var i = keywords.Count - 1; i >= 0; i--)
        {
            if (string.Equals(keywords[i], trimmed, StringComparison.OrdinalIgnoreCase))
            {
                keywords.RemoveAt(i);
                removed = true;
            }
        }

        return removed;
    }

    private static string? NormalizeValidAuthorName(string? authorName)
    {
        if (string.IsNullOrWhiteSpace(authorName))
            return null;

        var trimmed = authorName.Trim();
        return trimmed.Equals(UnknownAuthorName, StringComparison.OrdinalIgnoreCase)
            ? null
            : trimmed;
    }
}
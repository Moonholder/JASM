namespace GIMI_ModManager.Core.Services.GameBanana.Models;

public enum GbBlocklistDisplayPolicy
{
    Hide = 0,
    Blur = 1
}

public sealed class GbBlockedAuthorEntry
{
    public int AuthorId { get; set; }
    public string AuthorName { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public DateTimeOffset BlockedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public readonly record struct GbBlocklistMatchResult(
    bool MatchedAuthor,
    bool MatchedKeyword,
    string? MatchedKeywordText)
{
    public bool IsBlocked => MatchedAuthor || MatchedKeyword;
    public static GbBlocklistMatchResult None => default;
}
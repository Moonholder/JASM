using System.Text.Json;
using GIMI_ModManager.Core.Services.GameBanana;
using GIMI_ModManager.Core.Services.GameBanana.Models;
using GIMI_ModManager.Core.Services.GameBanana.Serialization;

namespace JASM.Tests;

public class GameBananaBlocklistMatcherTests
{
    [Theory]
    [InlineData(12345, null, true)]
    [InlineData(12345, "Unknown", true)]
    [InlineData(0, "SomeAuthor", true)]
    [InlineData(0, "  SomeAuthor  ", true)]
    [InlineData(0, "Unknown", false)]
    [InlineData(0, "unknown", false)]
    [InlineData(0, "", false)]
    [InlineData(0, "   ", false)]
    [InlineData(0, null, false)]
    public void CanBlockAuthor_RespectsValidIdAndRejectsUnknownWithoutId(int authorId, string? authorName, bool expected)
    {
        Assert.Equal(expected, GameBananaBlocklistMatcher.CanBlockAuthor(authorId, authorName));
    }

    [Theory]
    [InlineData("https://gamebanana.com/members/2651223", true, 2651223, "")]
    [InlineData("http://www.gamebanana.com/members/submissions/mods/2403817/", true, 2403817, "")]
    [InlineData("gamebanana.com/members/4473230?ref=profile", true, 4473230, "")]
    [InlineData("  CreatorName  ", true, 0, "CreatorName")]
    [InlineData("Unknown", false, 0, "")]
    [InlineData("   ", false, 0, "")]
    public void TryParseAuthorInput_ParsesMemberUrlsAndAuthorNames(
        string rawInput,
        bool expectedSuccess,
        int expectedId,
        string expectedName)
    {
        var success = GameBananaBlocklistMatcher.TryParseAuthorInput(rawInput, out var authorId, out var authorName);

        Assert.Equal(expectedSuccess, success);
        Assert.Equal(expectedId, authorId);
        Assert.Equal(expectedName, authorName);
    }

    [Fact]
    public void IsAuthorBlocked_MatchesByIdAcrossRename_AndSupportsNameFallback()
    {
        var entries = new List<GbBlockedAuthorEntry>
        {
            new() { AuthorId = 2403817, AuthorName = "OldHandle" },
            new() { AuthorId = 0, AuthorName = "ManualAuthor" }
        };

        Assert.True(GameBananaBlocklistMatcher.IsAuthorBlocked(2403817, "RenamedHandle", entries));
        Assert.False(GameBananaBlocklistMatcher.IsAuthorBlocked(9999999, "OldHandle", entries));

        Assert.True(GameBananaBlocklistMatcher.IsAuthorBlocked(555555, "manualauthor", entries));
        Assert.True(GameBananaBlocklistMatcher.IsAuthorBlocked(0, "MANUALAUTHOR", entries));
        Assert.False(GameBananaBlocklistMatcher.IsAuthorBlocked(0, "Unknown", entries));
    }

    [Fact]
    public void Evaluate_MatchesAuthorAndKeywordsInTitleOrTagsCaseInsensitively()
    {
        var authors = new List<GbBlockedAuthorEntry>
        {
            new() { AuthorId = 1001, AuthorName = "BlockedCreator" }
        };
        var keywords = new List<string> { "chubby", "inflation" };

        var authorOnly = GameBananaBlocklistMatcher.Evaluate(
            1001, "BlockedCreator", "Normal Skin", ["Skin"], authors, keywords);
        Assert.True(authorOnly.IsBlocked);
        Assert.True(authorOnly.MatchedAuthor);
        Assert.False(authorOnly.MatchedKeyword);

        var titleHit = GameBananaBlocklistMatcher.Evaluate(
            2002, "OtherCreator", "CHUBBY Variant Pack", ["Skin"], authors, keywords);
        Assert.True(titleHit.IsBlocked);
        Assert.False(titleHit.MatchedAuthor);
        Assert.True(titleHit.MatchedKeyword);
        Assert.Equal("chubby", titleHit.MatchedKeywordText);

        var tagHit = GameBananaBlocklistMatcher.Evaluate(
            2002, "OtherCreator", "Plain Title", ["Character", "Inflation Mod"], authors, keywords);
        Assert.True(tagHit.IsBlocked);
        Assert.True(tagHit.MatchedKeyword);
        Assert.Equal("inflation", tagHit.MatchedKeywordText);

        var clean = GameBananaBlocklistMatcher.Evaluate(
            2002, "OtherCreator", "Detective Gilberta", ["Skin"], authors, keywords);
        Assert.False(clean.IsBlocked);
    }

    [Fact]
    public void UpsertAndRemoveBlockedAuthor_DeduplicatesUpgradesAndRemovesCleanly()
    {
        var entries = new List<GbBlockedAuthorEntry>();

        Assert.False(GameBananaBlocklistMatcher.UpsertBlockedAuthor(entries, 0, "Unknown", null));
        Assert.True(GameBananaBlocklistMatcher.UpsertBlockedAuthor(entries, 0, "CreatorOne", null));
        Assert.False(GameBananaBlocklistMatcher.UpsertBlockedAuthor(
            entries, 4242, "CreatorOne", "https://images.gamebanana.com/img/av/1.png"));

        var upgraded = Assert.Single(entries);
        Assert.Equal(4242, upgraded.AuthorId);
        Assert.Equal("https://images.gamebanana.com/img/av/1.png", upgraded.AvatarUrl);

        Assert.True(GameBananaBlocklistMatcher.UpsertBlockedAuthor(entries, 9999, "SecondAuthor", null));
        Assert.Equal(9999, entries[0].AuthorId);

        Assert.True(GameBananaBlocklistMatcher.RemoveBlockedAuthor(entries, 4242, "CreatorOne"));
        Assert.Single(entries);
        Assert.Equal(9999, entries[0].AuthorId);
    }

    [Fact]
    public void ParseAddRemoveKeywords_HandlesMultipleDelimitersAndCaseInsensitiveDeduplication()
    {
        var keywords = new List<string>();

        var added = GameBananaBlocklistMatcher.AddKeywords(
            keywords, "  alpha, Beta，gamma;ALPHA；\n delta \r\n ");
        Assert.Equal(4, added);
        Assert.Equal(["alpha", "Beta", "gamma", "delta"], keywords);

        var secondAdd = GameBananaBlocklistMatcher.AddKeywords(keywords, "BETA, epsilon");
        Assert.Equal(1, secondAdd);
        Assert.Equal("epsilon", keywords[0]);

        Assert.True(GameBananaBlocklistMatcher.RemoveKeyword(keywords, "GAMMA"));
        Assert.False(GameBananaBlocklistMatcher.RemoveKeyword(keywords, "missing"));
        Assert.DoesNotContain("gamma", keywords, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiModProfile_DeserializesSubmitterIdIntoModPageInfo()
    {
        var profileJsonPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "TestData", "GameBanana", "ProfilePage_apiv13.json"));
        Assert.True(File.Exists(profileJsonPath), $"Expected fixture file at {profileJsonPath}");

        var json = File.ReadAllText(profileJsonPath);
        var profile = JsonSerializer.Deserialize(json, GameBananaApiJsonContext.Default.ApiModProfile);
        Assert.NotNull(profile);

        var pageInfo = new ModPageInfo(profile);
        Assert.Equal(4473230, pageInfo.AuthorId);
        Assert.Equal("Farewell in a Dream", pageInfo.AuthorName);
    }
}
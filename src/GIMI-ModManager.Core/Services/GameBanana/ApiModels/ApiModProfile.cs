using System.Text.Json.Serialization;

namespace GIMI_ModManager.Core.Services.GameBanana.ApiModels;

public class ApiModProfile
{
    [JsonPropertyName("_idRow")] public int ModId { get; init; } = -1;
    [JsonPropertyName("_sName")] public string? ModName { get; init; }
    [JsonPropertyName("_sText")] public string? Description { get; init; }

    [JsonPropertyName("_aSubmitter")] public ApiAuthor? Author { get; init; }
    [JsonPropertyName("_aPreviewContent")]
    public Dictionary<string, List<ApiPreviewImage>?>? PreviewContent { get; init; }
    [JsonPropertyName("_aCategory")] public ApiModCategory? Category { get; init; }
    [JsonPropertyName("_aSuperCategory")] public ApiModCategory? SuperCategory { get; init; }

    [JsonPropertyName("_sProfileUrl")] public string? ModPageUrl { get; init; }
    [JsonPropertyName("_nViewCount")] public int ViewCount { get; init; }
    [JsonPropertyName("_nDownloadCount")] public int DownloadCount { get; init; }
    [JsonPropertyName("_sVersion")] public string? Version { get; init; }
    [JsonPropertyName("_bHasContentRatings")] public bool HasContentRatings { get; init; }

    [JsonPropertyName("_aFiles")] public ICollection<ApiModFileInfo>? Files { get; init; }
}

public sealed class ApiModCategory
{
    [JsonPropertyName("_sName")] public string? Name { get; init; }
    [JsonPropertyName("_sProfileUrl")] public string? ProfileUrl { get; init; }
    [JsonPropertyName("_sIconUrl")] public string? IconUrl { get; init; }
}

public sealed class ApiAuthor
{
    [JsonPropertyName("_idRow")] public int Id { get; init; }
    [JsonPropertyName("_sName")] public string? AuthorName { get; init; }
    [JsonPropertyName("_sAvatarUrl")] public string? AvatarImageUrl { get; init; }
    [JsonPropertyName("_sProfileUrl")] public string? ProfileUrl { get; init; }
}
using GIMI_ModManager.Core.Services.GameBanana.Models;
using Newtonsoft.Json;

namespace GIMI_ModManager.WinUI.Models.Settings;

/// <summary>
/// App-scoped blocklist settings shared across all managed games.
/// </summary>
public class GameBananaBlocklistSettings
{
    [JsonIgnore] public const string Key = "GameBananaBlocklistSettings";

    public GbBlocklistDisplayPolicy DisplayPolicy { get; set; } = GbBlocklistDisplayPolicy.Blur;
    public List<GbBlockedAuthorEntry> BlockedAuthors { get; set; } = new();
    public List<string> BlockedKeywords { get; set; } = new();
}
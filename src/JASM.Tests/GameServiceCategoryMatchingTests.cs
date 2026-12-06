using GIMI_ModManager.Core.Contracts.Services;
using GIMI_ModManager.Core.GamesService;

namespace JASM.Tests;

public sealed class GameServiceCategoryMatchingTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "JASM_GameServiceCategoryMatchingTests_" + Guid.NewGuid().ToString("N"));

    private readonly string _assetsDir;
    private readonly string _settingsDir;

    public GameServiceCategoryMatchingTests()
    {
        _assetsDir = Path.Combine(_tempRoot, "Assets");
        _settingsDir = Path.Combine(_tempRoot, "Settings");
        Directory.CreateDirectory(_assetsDir);
        Directory.CreateDirectory(_settingsDir);
        Directory.CreateDirectory(Path.Combine(_assetsDir, "Images", "Characters"));
        Directory.CreateDirectory(Path.Combine(_assetsDir, "Languages", "zh-cn"));

        File.WriteAllText(Path.Combine(_assetsDir, "game.json"), """
            {
              "GameName": "Zenless Zone Zero",
              "GameShortName": "ZZZ",
              "RarityName": "Rank",
              "GameIcon": "Start_Game.png",
              "GameBananaUrl": "https://gamebanana.com/games/19567",
              "GameModelImporterUrl": "https://gamebanana.com/tools/17467",
              "GameModelImporterName": "ZZMI",
              "GameModelImporterShortName": "ZZMI",
              "GameModelImporterExeName": [ "3DMigoto Loader.exe" ]
            }
            """);

        File.WriteAllText(Path.Combine(_assetsDir, "elements.json"), """
            [
              { "InternalName": "Electric", "DisplayName": "Electric", "Image": "Electric.svg" }
            ]
            """);

        File.WriteAllText(Path.Combine(_assetsDir, "weaponClasses.json"), """
            [
              { "InternalName": "Attack", "DisplayName": "Attack" }
            ]
            """);

        File.WriteAllText(Path.Combine(_assetsDir, "regions.json"), """
            [
              { "InternalName": "Phaethon", "DisplayName": "Phaethon" }
            ]
            """);

        File.WriteAllText(Path.Combine(_assetsDir, "npcs.json"), "[]");
        File.WriteAllText(Path.Combine(_assetsDir, "objects.json"), "[]");
        File.WriteAllText(Path.Combine(_assetsDir, "weapons.json"), "[]");
    }

    private async Task<IGameService> CreateServiceAsync(
        string charactersJson,
        string? zhCnCharactersJson = null,
        string languageCode = "en-us",
        bool characterSkinsAsCharacters = false)
    {
        File.WriteAllText(Path.Combine(_assetsDir, "characters.json"), charactersJson);

        var zhFile = Path.Combine(_assetsDir, "Languages", "zh-cn", "characters.json");
        if (zhCnCharactersJson is not null)
        {
            File.WriteAllText(zhFile, zhCnCharactersJson);
        }
        else if (File.Exists(zhFile))
        {
            File.Delete(zhFile);
        }

        var localizer = new LanguageTestLocalizer(languageCode);
        var service = new GameService(new MockLogger(), localizer);
        await service.InitializeAsync(new InitializationOptions
        {
            AssetsDirectory = _assetsDir,
            LocalSettingsDirectory = _settingsDir,
            CharacterSkinsAsCharacters = characterSkinsAsCharacters
        });

        return service;
    }

    [Fact]
    public async Task MatchModdableObjectWithSkin_DirectParentCategoryMatch_ReturnsCharacter()
    {
        var service = await CreateServiceAsync(SingleSunbringerJson);

        var match = service.MatchModdableObjectWithSkin("Sunbringer", "Character Skins");

        Assert.NotNull(match);
        Assert.Equal("Sunbringer", match.Target.InternalName.Id, ignoreCase: true);
        Assert.Null(match.MatchedSkin);
        Assert.False(match.MatchedViaSuperCategory);
    }

    [Theory]
    [InlineData("en-us", "Eldreda Sunbringer", "EldredaSunbringer")]
    [InlineData("en-us", "Dracaene Sunbringer", "DracaeneSunbringer")]
    [InlineData("en-us", "Lindverne Sunbringer", "LindverneSunbringer")]
    [InlineData("en-us", "Sunbringer", "Sunbringer")]
    [InlineData("zh-cn", "Eldreda Sunbringer", "EldredaSunbringer")]
    [InlineData("zh-cn", "Dracaene Sunbringer", "DracaeneSunbringer")]
    [InlineData("zh-cn", "Lindverne Sunbringer", "LindverneSunbringer")]
    [InlineData("zh-cn", "Sunbringer", "Sunbringer")]
    public async Task MatchModdableObjectWithSkin_SplitFourCharacterModel_MatchesEachRoleUnderBothLocales(
        string languageCode,
        string categoryName,
        string expectedInternalName)
    {
        var service = await CreateServiceAsync(SplitSunbringerJson, SplitSunbringerZhJson, languageCode);

        var match = service.MatchModdableObjectWithSkin(categoryName, "Sunbringer");

        Assert.NotNull(match);
        Assert.Equal(expectedInternalName, match.Target.InternalName.Id, ignoreCase: true);
        Assert.Null(match.MatchedSkin);
        Assert.False(match.MatchedViaSuperCategory);
    }

    [Theory]
    [InlineData(false, "Sunbringer", "EldredaSkin")]
    [InlineData(true, "EldredaSkin", null)]
    public async Task MatchModdableObjectWithSkin_InGameSkinsModel_RespectsCharacterSkinsAsCharacters(
        bool characterSkinsAsCharacters,
        string expectedTargetId,
        string? expectedSkinId)
    {
        var service = await CreateServiceAsync(
            InGameSkinsSunbringerJson,
            InGameSkinsSunbringerZhJson,
            "zh-cn",
            characterSkinsAsCharacters);

        var match = service.MatchModdableObjectWithSkin("Eldreda Sunbringer", "Sunbringer");

        Assert.NotNull(match);
        Assert.Equal(expectedTargetId, match.Target.InternalName.Id, ignoreCase: true);
        Assert.Equal(expectedSkinId, match.MatchedSkin?.InternalName.Id, ignoreCase: true);
        Assert.False(match.MatchedViaSuperCategory);
    }

    [Fact]
    public async Task MatchModdableObjectWithSkin_WhenSubCategoryUnmapped_FallsBackToSuperCategory()
    {
        var service = await CreateServiceAsync(SingleSunbringerJson);

        var match = service.MatchModdableObjectWithSkin("Eldreda Sunbringer", "Sunbringer");

        Assert.NotNull(match);
        Assert.Equal("Sunbringer", match.Target.InternalName.Id, ignoreCase: true);
        Assert.Null(match.MatchedSkin);
        Assert.True(match.MatchedViaSuperCategory);
    }

    [Fact]
    public async Task MatchModdableObjectWithSkin_WeaponSubCategory_FallsBackToWeapons()
    {
        var service = await CreateServiceAsync(SingleSunbringerJson);

        var match = service.MatchModdableObjectWithSkin("Swords", "Weapons");

        Assert.NotNull(match);
        Assert.Equal("Weapons", match.Target.InternalName.Id, ignoreCase: true);
        Assert.True(match.MatchedViaSuperCategory);
    }

    [Theory]
    [InlineData("Unknown Character", "Character Skins")]
    [InlineData("Unknown Character", "Others")]
    [InlineData("Unknown Character", null)]
    public async Task MatchModdableObjectWithSkin_UnmatchedNonCharacterSuperCategory_ReturnsNull(
        string categoryName,
        string? superCategoryName)
    {
        var service = await CreateServiceAsync(SingleSunbringerJson);

        var match = service.MatchModdableObjectWithSkin(categoryName, superCategoryName);

        Assert.Null(match);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, true);
        }
    }

    private sealed class LanguageTestLocalizer(string languageCode) : ILanguageLocalizer
    {
        public event EventHandler? LanguageChanged
        {
            add { }
            remove { }
        }

        public ILanguage CurrentLanguage { get; } = new Language(languageCode);
        public ILanguage FallbackLanguage { get; } = new Language("en-us");
        public IReadOnlyList<ILanguage> AvailableLanguages { get; } = [new Language("en-us"), new Language("zh-cn")];

        public Task InitializeAsync() => Task.CompletedTask;
        public Task SetLanguageAsync(ILanguage language) => Task.CompletedTask;
        public Task SetLanguageAsync(string code) => Task.CompletedTask;
        public string GetLocalizedString(string uid) => uid;
        public string? GetLocalizedStringOrDefault(string uid, string? defaultValue = null, bool? useUidAsDefaultValue = null) => defaultValue ?? uid;
    }

    private const string SingleSunbringerJson = """
        [
          {
            "Keys": [ "Sunbringer" ],
            "ReleaseDate": "2026-10-30T00:00:00",
            "Image": "Sunbringer.png",
            "Rarity": 5,
            "Element": "Electric",
            "Class": "Attack",
            "ModFilesName": "Sunbringer",
            "InGameSkins": [],
            "InternalName": "Sunbringer",
            "DisplayName": "Sunbringer"
          }
        ]
        """;

    private const string SplitSunbringerJson = """
        [
          {
            "Keys": [ "Sunbringer" ],
            "ReleaseDate": "2026-10-30T00:00:00",
            "Image": "Sunbringer.png",
            "Rarity": 5,
            "Element": "Electric",
            "Class": "Attack",
            "ModFilesName": "Sunbringer",
            "IsMultiMod": true,
            "InGameSkins": [],
            "InternalName": "Sunbringer",
            "DisplayName": "Sunbringer"
          },
          {
            "Keys": [ "Eldreda", "Eldreda Sunbringer" ],
            "ReleaseDate": "2026-10-30T00:00:00",
            "Image": "Eldreda.png",
            "Rarity": 5,
            "Element": "Electric",
            "Class": "Attack",
            "ModFilesName": "Eldreda",
            "InGameSkins": [],
            "InternalName": "EldredaSunbringer",
            "DisplayName": "Eldreda Sunbringer"
          },
          {
            "Keys": [ "Dracaene", "Dracaene Sunbringer" ],
            "ReleaseDate": "2026-10-30T00:00:00",
            "Image": "Dracaene.png",
            "Rarity": 5,
            "Element": "Electric",
            "Class": "Attack",
            "ModFilesName": "Dracaene",
            "InGameSkins": [],
            "InternalName": "DracaeneSunbringer",
            "DisplayName": "Dracaene Sunbringer"
          },
          {
            "Keys": [ "Lindverne", "Lindverne Sunbringer" ],
            "ReleaseDate": "2026-10-30T00:00:00",
            "Image": "Lindverne.png",
            "Rarity": 5,
            "Element": "Electric",
            "Class": "Attack",
            "ModFilesName": "Lindverne",
            "InGameSkins": [],
            "InternalName": "LindverneSunbringer",
            "DisplayName": "Lindverne Sunbringer"
          }
        ]
        """;

    private const string SplitSunbringerZhJson = """
        [
          { "InternalName": "Sunbringer", "DisplayName": "挽昼" },
          { "InternalName": "EldredaSunbringer", "DisplayName": "艾尔妲·挽昼" },
          { "InternalName": "DracaeneSunbringer", "DisplayName": "德蕾琪娜·挽昼" },
          { "InternalName": "LindverneSunbringer", "DisplayName": "林德薇恩·挽昼" }
        ]
        """;

    private const string InGameSkinsSunbringerJson = """
        [
          {
            "Keys": [ "Sunbringer" ],
            "ReleaseDate": "2026-10-30T00:00:00",
            "Image": "Sunbringer.png",
            "Rarity": 5,
            "Element": "Electric",
            "Class": "Attack",
            "ModFilesName": "Sunbringer",
            "InGameSkins": [
              {
                "ModFilesName": "Eldreda",
                "Image": "Eldreda.png",
                "InternalName": "EldredaSkin",
                "DisplayName": "Eldreda"
              },
              {
                "ModFilesName": "Dracaene",
                "Image": "Dracaene.png",
                "InternalName": "DracaeneSkin",
                "DisplayName": "Dracaene"
              },
              {
                "ModFilesName": "Lindverne",
                "Image": "Lindverne.png",
                "InternalName": "LindverneSkin",
                "DisplayName": "Lindverne"
              }
            ],
            "InternalName": "Sunbringer",
            "DisplayName": "Sunbringer"
          }
        ]
        """;

    private const string InGameSkinsSunbringerZhJson = """
        [
          {
            "InternalName": "Sunbringer",
            "DisplayName": "挽昼",
            "InGameSkins": [
              { "InternalName": "EldredaSkin", "DisplayName": "艾尔妲" },
              { "InternalName": "DracaeneSkin", "DisplayName": "德蕾琪娜" },
              { "InternalName": "LindverneSkin", "DisplayName": "林德薇恩" }
            ]
          }
        ]
        """;
}

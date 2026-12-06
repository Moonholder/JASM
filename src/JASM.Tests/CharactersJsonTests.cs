using GIMI_ModManager.Core.Contracts.Services;
using GIMI_ModManager.Core.GamesService;
using Serilog;
using Serilog.Events;

namespace JASM.Tests;

public class CharactersJsonTests : IDisposable
{
    private readonly string AssetsUriPath =
        Path.GetFullPath("..\\..\\..\\..\\GIMI-ModManager.WinUI\\Assets\\Games\\Genshin");

    private readonly string _tmpDataDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Guid.NewGuid().ToString());

    private async Task<IGameService> InitGenshinService()
    {
        if (!Directory.Exists(AssetsUriPath))
            throw new FileNotFoundException("Assets file not found.", AssetsUriPath);
        var genshinService = new GameService(new MockLogger(), new MockLocalizer());
        await genshinService.InitializeAsync(new InitializationOptions
        {
            AssetsDirectory = AssetsUriPath,
            LocalSettingsDirectory = _tmpDataDirectory
        });
        return genshinService;
    }

    [Fact]
    public async Task CheckFor_DuplicateCharacterIds()
    {
        var genshinService = await InitGenshinService();
        var characters = genshinService.GetCharacters();

        var duplicateIds = characters.GroupBy(character => character.InternalName.Id).Where(g => g.Count() > 1);

        Assert.Empty(duplicateIds);
    }


    [Fact]
    public async Task CheckFor_DuplicateNames()
    {
        var genshinService = await InitGenshinService();
        var characters = genshinService.GetCharacters();

        var duplicateNames = characters.GroupBy(character => character.DisplayName.ToLower())
            .Where(g => g.Count() > 1);

        Assert.Empty(duplicateNames);
    }


    [Fact]
    public async Task CheckFor_DuplicateSubSkinNames()
    {
        var genshinService = await InitGenshinService();
        var characters = genshinService.GetCharacters();

        var subSkins = characters.SelectMany(character => character.Skins)
            .ToArray();

        foreach (var characterSkins in subSkins.GroupBy(subSkin => subSkin.InternalName))
        {
            Assert.True(
                characterSkins.Count() == 1,
                $"Duplicate subskin name: {characterSkins.First().InternalName} in characters: {string.Join(", ", characterSkins.Select(skin => skin.Character.InternalName))}");
        }

        Assert.DoesNotContain(subSkins.GroupBy(subSkin => subSkin.InternalName.Id), g => g.Count() > 1);
    }

    private async Task<IGameService> InitZzzService(
        string languageCode = "en-us",
        bool characterSkinsAsCharacters = false)
    {
        var zzzAssetsPath = Path.GetFullPath("..\\..\\..\\..\\GIMI-ModManager.WinUI\\Assets\\Games\\ZZZ");
        if (!Directory.Exists(zzzAssetsPath))
            throw new FileNotFoundException("ZZZ assets directory not found.", zzzAssetsPath);

        var settingsDir = Path.Combine(_tmpDataDirectory, $"{languageCode}_{characterSkinsAsCharacters}");
        Directory.CreateDirectory(settingsDir);

        var zzzService = new GameService(new MockLogger(), new LocaleMockLocalizer(languageCode));
        await zzzService.InitializeAsync(new InitializationOptions
        {
            AssetsDirectory = zzzAssetsPath,
            LocalSettingsDirectory = settingsDir,
            CharacterSkinsAsCharacters = characterSkinsAsCharacters
        });
        return zzzService;
    }

    [Theory]
    [InlineData("en-us", false)]
    [InlineData("en-us", true)]
    [InlineData("zh-cn", false)]
    [InlineData("zh-cn", true)]
    public async Task ZzzCharacters_HaveNoDuplicates_AcrossLocalesAndSkinModes(
        string languageCode,
        bool characterSkinsAsCharacters)
    {
        var zzzService = await InitZzzService(languageCode, characterSkinsAsCharacters);
        var characters = zzzService.GetCharacters();

        var duplicateIds = characters.GroupBy(c => c.InternalName.Id).Where(g => g.Count() > 1);
        Assert.Empty(duplicateIds);

        var duplicateNames = characters.GroupBy(c => c.DisplayName.Trim().ToLowerInvariant()).Where(g => g.Count() > 1);
        Assert.Empty(duplicateNames);

        var subSkins = characters.SelectMany(c => c.Skins).ToArray();
        var duplicateSubSkins = subSkins.GroupBy(s => s.InternalName.Id).Where(g => g.Count() > 1);
        Assert.Empty(duplicateSubSkins);
    }

    [Theory]
    [InlineData("en-us")]
    [InlineData("zh-cn")]
    public async Task ZzzSunbringerFamily_ExactAutoInstallMatching_WorksInBothLocales(string languageCode)
    {
        var zzzService = await InitZzzService(languageCode);

        var sunbringer = zzzService.MatchModdableObjectWithSkin("Sunbringer", "Character Skins");
        Assert.NotNull(sunbringer);
        Assert.Equal("Sunbringer", sunbringer.Target.InternalName.Id, ignoreCase: true);
        Assert.True(sunbringer.Target.IsMultiMod);
        Assert.False(sunbringer.MatchedViaSuperCategory);

        var eldreda = zzzService.MatchModdableObjectWithSkin("Eldreda Sunbringer", "Sunbringer");
        Assert.NotNull(eldreda);
        Assert.Equal("Eldreda", eldreda.Target.InternalName.Id, ignoreCase: true);
        Assert.False(eldreda.Target.IsMultiMod);
        Assert.False(eldreda.MatchedViaSuperCategory);

        var dracaene = zzzService.MatchModdableObjectWithSkin("Dracaene Sunbringer", "Sunbringer");
        Assert.NotNull(dracaene);
        Assert.Equal("Dracaene", dracaene.Target.InternalName.Id, ignoreCase: true);
        Assert.False(dracaene.Target.IsMultiMod);
        Assert.False(dracaene.MatchedViaSuperCategory);

        var lindverne = zzzService.MatchModdableObjectWithSkin("Lindverne Sunbringer", "Sunbringer");
        Assert.NotNull(lindverne);
        Assert.Equal("Lindverne", lindverne.Target.InternalName.Id, ignoreCase: true);
        Assert.False(lindverne.Target.IsMultiMod);
        Assert.False(lindverne.MatchedViaSuperCategory);
    }

    [Theory]
    [InlineData("en-us", "Moonlit Promenade", "Cosmic Beat")]
    [InlineData("zh-cn", "晴夜闲游", "银河律动")]
    public async Task ZzzSunbringerAndRobinSkins_HaveCleanNamesAndDisambiguation(
        string languageCode,
        string expectedMoonlitDisplay,
        string expectedRobinSkinDisplay)
    {
        var standardService = await InitZzzService(languageCode, characterSkinsAsCharacters: false);

        foreach (var charId in new[] { "Sunbringer", "Eldreda", "Dracaene", "Lindverne" })
        {
            var character = standardService.GetCharacterByIdentifier(charId);
            Assert.NotNull(character);
            var moonlitSkin = character.Skins.FirstOrDefault(s => !s.IsDefault);
            Assert.NotNull(moonlitSkin);
            Assert.Equal(expectedMoonlitDisplay, moonlitSkin.DisplayName);
        }

        var robin = standardService.GetCharacterByIdentifier("Robin");
        Assert.NotNull(robin);
        var cosmicBeat = robin.Skins.FirstOrDefault(s => s.InternalNameEquals("RobinCosmicBeat"));
        Assert.NotNull(cosmicBeat);
        Assert.Equal(expectedRobinSkinDisplay, cosmicBeat.DisplayName);

        if (languageCode == "zh-cn")
        {
            var splitSkinService = await InitZzzService(languageCode, characterSkinsAsCharacters: true);
            var eldredaMoonlit = splitSkinService.GetCharacterByIdentifier("EldredaMoonlitPromenade");
            Assert.NotNull(eldredaMoonlit);
            Assert.Equal("艾尔妲·挽昼 · 晴夜闲游", eldredaMoonlit.DisplayName);

            var sunbringerMoonlit = splitSkinService.GetCharacterByIdentifier("SunbringerMoonlitPromenade");
            Assert.NotNull(sunbringerMoonlit);
            Assert.Equal("挽昼 · 晴夜闲游", sunbringerMoonlit.DisplayName);
        }
    }

    private sealed class LocaleMockLocalizer(string languageCode) : ILanguageLocalizer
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

    public void Dispose()
    {
        if (Directory.Exists(_tmpDataDirectory))
            Directory.Delete(_tmpDataDirectory, true);
    }
}

public class MockLogger : ILogger
{
    public void Write(LogEvent logEvent)
    {
    }
}

public class MockLocalizer : ILanguageLocalizer
{
    public event EventHandler? LanguageChanged
    {
        add { }
        remove { }
    }

    public Task InitializeAsync()
    {
        CurrentLanguage = new Language("en-us");
        FallbackLanguage = new Language("en-us");
        AvailableLanguages = new List<ILanguage> { CurrentLanguage };
        return Task.CompletedTask;
    }

    public ILanguage CurrentLanguage { get; private set; } = new Language("en-us");
    public ILanguage FallbackLanguage { get; private set; } = new Language("en-us");
    public IReadOnlyList<ILanguage> AvailableLanguages { get; private set; } = new List<ILanguage>();

    public Task SetLanguageAsync(ILanguage language)
    {
        return Task.CompletedTask;
    }

    public Task SetLanguageAsync(string languageCode)
    {
        return Task.CompletedTask;
    }

    public string GetLocalizedString(string uid)
    {
        return uid;
    }

    public string? GetLocalizedStringOrDefault(string uid, string? defaultValue = null,
        bool? useUidAsDefaultValue = null)
    {
        return uid;
    }
}
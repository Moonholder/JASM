using FuzzySharp;
using GIMI_ModManager.Core.Contracts.Services;
using GIMI_ModManager.Core.GamesService.Exceptions;
using GIMI_ModManager.Core.GamesService.Interfaces;
using GIMI_ModManager.Core.GamesService.JsonModels;
using GIMI_ModManager.Core.GamesService.Models;
using GIMI_ModManager.Core.GamesService.Requests;
using GIMI_ModManager.Core.Helpers;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Serilog;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using System.Text.Json;
using JsonElement = GIMI_ModManager.Core.GamesService.JsonModels.JsonElement;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace GIMI_ModManager.Core.GamesService;

public class GameService : IGameService
{
    private readonly ILogger _logger;
    private readonly ILanguageLocalizer _localizer;

    private InitializationOptions _options = null!;
    private DirectoryInfo _assetsDirectory = null!;
    private DirectoryInfo? _languageOverrideDirectory;

    private GameSettingsManager _gameSettingsManager = null!;


    public GameInfo GameInfo { get; private set; } = null!;
    public string GameName => GameInfo.GameName;
    public string GameShortName => GameInfo.GameShortName;
    public string GameIcon => GameInfo.GameIcon;
    public string GameServiceSettingsFilePath => _gameSettingsManager.SettingsFilePath;
    public Uri GameBananaUrl => GameInfo.GameBananaUrl;
    public event EventHandler? Initialized;

    private readonly EnableableList<ICharacter> _characters = new();

    private readonly EnableableList<INpc> _npcs = new();
    private readonly EnableableList<IGameObject> _gameObjects = new();
    private readonly EnableableList<IWeapon> _weapons = new();

    private readonly List<IModdableObject> _duplicateInternalNames = new();

    private readonly List<ICategory> _categories = new();

    private Elements Elements { get; set; } = null!;

    private Classes Classes { get; set; } = null!;

    private Regions Regions { get; set; } = null!;

    private readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true
    };

    public GameService(ILogger logger, ILanguageLocalizer localizer)
    {
        _logger = logger;
        _localizer = localizer;
        _localizer.LanguageChanged += LanguageChangedHandler;
    }

    private bool _initialized;

    public Task InitializeAsync(string assetsDirectory, string localSettingsDirectory)
    {
        var options = new InitializationOptions
        {
            AssetsDirectory = assetsDirectory,
            LocalSettingsDirectory = localSettingsDirectory
        };

        return InitializeAsync(options);
    }


    public async Task InitializeAsync(InitializationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options, nameof(options));
        _options = options;

        if (_initialized)
            throw new InvalidOperationException("GameService is already initialized");

        _assetsDirectory = new DirectoryInfo(options.AssetsDirectory);
        if (!_assetsDirectory.Exists)
            throw new DirectoryNotFoundException($"Directory not found at path: {_assetsDirectory.FullName}");

        var settingsDirectory = new DirectoryInfo(options.LocalSettingsDirectory);
        settingsDirectory.Create();

        _gameSettingsManager = new GameSettingsManager(_logger, settingsDirectory);

        await InitializeGameInfoAsync().ConfigureAwait(false);

        var taskRegions = InitializeRegionsAsync();
        var taskElements = InitializeElementsAsync();
        var taskClasses = InitializeClassesAsync();

        await Task.WhenAll(taskRegions, taskElements, taskClasses).ConfigureAwait(false);

        var taskCharacters = InitializeCharactersAsync();
        var taskNpcs = InitializeNpcsAsync();
        var taskObjects = InitializeObjectsAsync();
        var taskWeapons = InitializeWeaponsAsync();

        await Task.WhenAll(taskCharacters, taskNpcs, taskObjects, taskWeapons).ConfigureAwait(false);

        await MapCategoriesLanguageOverrideAsync().ConfigureAwait(false);
        await InitializeCustomCharactersAsync().ConfigureAwait(false);

        CheckIfDuplicateInternalNameExists();

        _initialized = true;
        Initialized?.Invoke(this, EventArgs.Empty);
    }


    public static async Task<GameInfo?> GetGameInfoAsync(SupportedGames game, string? languageCode = null)
    {
        // Priority: AppData remote cache > bundled install directory
        var remoteAssetDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JASM", "GameAssets", game.ToString());
        var bundledAssetDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Games", game.ToString());

        var gameAssetDir = Directory.Exists(remoteAssetDir) && File.Exists(Path.Combine(remoteAssetDir, "game.json"))
            ? remoteAssetDir
            : bundledAssetDir;

        var defaultPath = Path.Combine(gameAssetDir, "game.json");

        var targetPath = defaultPath;

        if (!string.IsNullOrEmpty(languageCode) &&
            !languageCode.Equals("en-us", StringComparison.OrdinalIgnoreCase))
        {
            var langPath = Path.Combine(gameAssetDir, "Languages", languageCode, "game.json");
            if (File.Exists(langPath))
            {
                targetPath = langPath;
            }
        }

        if (!File.Exists(targetPath)) return null;

        try
        {
            var json = await File.ReadAllTextAsync(targetPath).ConfigureAwait(false);
            var info = JsonSerializer.Deserialize<JsonGame>(json, Serialization.GameAssetsJsonContext.Default.JsonGame);
            if (info is null) return null;
            return new GameInfo(info, new DirectoryInfo(gameAssetDir));
        }
        catch { return null; }
    }

    public async Task<ICollection<InternalName>> PreInitializedReadModObjectsAsync(string assetsDirectory)
    {
        if (_initialized)
        {
            _logger.Warning("GameService is already initialized");
            return GetAllModdableObjects(GetOnly.Both).Select(x => x.InternalName).ToList();
        }

        _assetsDirectory = new DirectoryInfo(assetsDirectory);
        if (!_assetsDirectory.Exists)
            throw new DirectoryNotFoundException($"Directory not found at path: {_assetsDirectory.FullName}");

        var modDirectories = new List<InternalName>();

        foreach (var predefinedCategory in Category.GetAllPredefinedCategories())
        {
            var jsonFilePath = Path.Combine(_assetsDirectory.FullName, predefinedCategory.InternalName.Id + ".json");
            if (!File.Exists(jsonFilePath))
                continue;
            try
            {
                var json = await File.ReadAllTextAsync(jsonFilePath).ConfigureAwait(false);
                var jsonBaseNameables = JsonSerializer.Deserialize<List<JsonBaseNameable>>(json,
                    Serialization.GameAssetsJsonContext.Default.ListJsonBaseNameable);

                jsonBaseNameables ??= new List<JsonBaseNameable>();

                foreach (var jsonBaseNameable in jsonBaseNameables)
                {
                    if (jsonBaseNameable.InternalName.IsNullOrEmpty())
                        continue;

                    var internalName = new InternalName(jsonBaseNameable.InternalName);
                    if (modDirectories.Contains(internalName))
                        continue;
                    modDirectories.Add(internalName);
                }
            }
            catch (Exception)
            {
                _logger.Warning("Error while reading {JsonFile} during PreInitializedReadModObjectsAsync",
                    jsonFilePath);
            }
        }

        return modDirectories;
    }

    // TODO: Not happy with this, should consider reworking custom characters and overrides
    public async Task SetCharacterOverrideAsync(ICharacter character, OverrideCharacterRequest request)
    {
        if (character.IsCustomModObject)
            throw new InvalidOperationException($"Use {nameof(EditCustomCharacterAsync)} to modify a custom character");

        if (!request.AnyValuesSet)
            throw new ArgumentException("No values were set for editing character");

        await _gameSettingsManager.SetCharacterOverrideAsync(character.InternalName, (@override) =>
        {
            if (request.DisplayName.IsSet)
                @override.DisplayName = request.DisplayName;

            if (request.IsMultiMod.IsSet)
                @override.IsMultiMod = request.IsMultiMod;

            if (request.Keys.IsSet)
                @override.Keys = request.Keys;
        }).ConfigureAwait(false);

        if (request.DisplayName.IsSet)
            character.DisplayName = request.DisplayName.ValueToSet;

        if (request.IsMultiMod.IsSet)
            character.IsMultiMod = request.IsMultiMod.ValueToSet;

        if (request.Keys.IsSet)
            character.Keys = request.Keys.ValueToSet;


        if (request.Image.IsSet)
        {
            var image = await _gameSettingsManager.SetCharacterImageOverrideAsync(character.InternalName, request.Image).ConfigureAwait(false);
            if (image != null)
                character.ImageUri = image;
            else
            {
                if (File.Exists(character.DefaultCharacter.ImageUri?.LocalPath))
                    character.ImageUri = character.DefaultCharacter.ImageUri;
            }
        }
    }

    public async Task DisableCharacterAsync(ICharacter character)
    {
        if (character.IsCustomModObject)
            throw new InvalidOperationException($"Use {nameof(EditCustomCharacterAsync)} to modify a custom character");

        await _gameSettingsManager.SetIsDisabledOverride(character.InternalName, true).ConfigureAwait(false);
        var internalCharacter =
            _characters.FirstOrDefault(x => x.ModdableObject.InternalName == character.InternalName);

        if (internalCharacter is not null)
            internalCharacter.IsEnabled = false;
        else
            throw new InvalidOperationException($"Character with internal name {character?.InternalName} not found");
    }

    public async Task EnableCharacterAsync(ICharacter character)
    {
        if (character.IsCustomModObject)
            throw new InvalidOperationException($"Use {nameof(EditCustomCharacterAsync)} to modify a custom character");

        await _gameSettingsManager.SetIsDisabledOverride(character.InternalName, false).ConfigureAwait(false);
        var internalCharacter =
            _characters.FirstOrDefault(x => x.ModdableObject.InternalName == character.InternalName);

        if (internalCharacter is not null)
            internalCharacter.IsEnabled = true;
        else
            throw new InvalidOperationException($"Character with internal name {character?.InternalName} not found");
    }

    public async Task ResetOverrideForCharacterAsync(ICharacter character)
    {
        if (character.IsCustomModObject)
            throw new InvalidOperationException($"Use {nameof(EditCustomCharacterAsync)} to modify a custom character");

        await _gameSettingsManager.RemoveOverride(character.InternalName).ConfigureAwait(false);
        character.DisplayName = character.DefaultCharacter.DisplayName;
        character.ImageUri = character.DefaultCharacter.ImageUri;
        character.Keys = character.DefaultCharacter.Keys;
        character.IsMultiMod = character.DefaultCharacter.IsMultiMod;
    }

    public List<IModdableObject> GetModdableObjects(ICategory category, GetOnly getOnlyStatus = GetOnly.Enabled)
    {
        if (category.ModCategory == ModCategory.Character)
            return _characters.GetOfType(getOnlyStatus).Cast<IModdableObject>().ToList();

        if (category.ModCategory == ModCategory.NPC)
            return _npcs.GetOfType(getOnlyStatus).Cast<IModdableObject>().ToList();

        if (category.ModCategory == ModCategory.Object)
            return _gameObjects.GetOfType(getOnlyStatus).Cast<IModdableObject>().ToList();

        if (category.ModCategory == ModCategory.Weapons)
            return _weapons.GetOfType(getOnlyStatus).Cast<IModdableObject>().ToList();

        throw new ArgumentException($"Category {category.InternalName} is not supported");
    }


    public List<IModdableObject> GetAllModdableObjects(GetOnly getOnlyStatus = GetOnly.Enabled)
    {
        var moddableObjects = new List<IModdableObject>();

        moddableObjects.AddRange(_characters.GetOfType(getOnlyStatus));
        moddableObjects.AddRange(_npcs.GetOfType(getOnlyStatus));
        moddableObjects.AddRange(_gameObjects.GetOfType(getOnlyStatus));
        moddableObjects.AddRange(_weapons.GetOfType(getOnlyStatus));

        return moddableObjects;
    }

    public List<T> GetAllModdableObjectsAsCategory<T>(GetOnly getOnlyStatus = GetOnly.Enabled) where T : IModdableObject
    {
        if (typeof(T) == typeof(ICharacter))
            return _characters.GetOfType(getOnlyStatus).Cast<T>().ToList();

        if (typeof(T) == typeof(INpc))
            return _npcs.GetOfType(getOnlyStatus).Cast<T>().ToList();

        if (typeof(T) == typeof(IGameObject))
            return _gameObjects.GetOfType(getOnlyStatus).Cast<T>().ToList();

        if (typeof(T) == typeof(IWeapon))
            return _weapons.GetOfType(getOnlyStatus).Cast<T>().ToList();


        throw new ArgumentException($"Type {typeof(T)} is not supported");
    }

    // TODO: Not happy with this, should consider reworking custom characters and overrides
    public async Task<ICharacter> CreateCharacterAsync(CreateCharacterRequest characterRequest)
    {
        if (characterRequest.InternalName?.Id == null || characterRequest.InternalName.Id.IsNullOrEmpty())
            throw new InvalidModdableObjectException("InternalName must not be null or empty");

        if (GetAllModdableObjects(GetOnly.Both).Any(m => m.InternalNameEquals(characterRequest.InternalName)))
            throw new InvalidModdableObjectException("A moddable object with the same internal name already exists. InternalName must be unique");


        var internalCreateRequest = new JsonCustomCharacter()
        {
            DisplayName = characterRequest.DisplayName,
            Keys = characterRequest.Keys?.ToArray(),
            Class = characterRequest.Class,
            Element = characterRequest.Element,
            Image = characterRequest.Image?.LocalPath,
            IsMultiMod = characterRequest.IsMultiMod,
            Region = characterRequest.Region?.ToArray(),
            ModFilesName = characterRequest.ModFilesName,
            Rarity = characterRequest.Rarity,
            ReleaseDate = characterRequest.ReleaseDate?.ToString("O")
        };

        FileInfo? sourceImage = null;
        if (characterRequest.Image is not null)
        {
            if (!characterRequest.Image.IsFile || !File.Exists(characterRequest.Image.LocalPath))
                throw new InvalidModdableObjectException("Image must be a valid existing filesystem file");

            var imageExtension = Path.GetExtension(characterRequest.Image.LocalPath);

            if (imageExtension.IsNullOrEmpty())
                throw new InvalidModdableObjectException("Image must have an extension");

            if (Constants.SupportedImageExtensions.All(x => x != imageExtension))
                throw new InvalidModdableObjectException("Image must have a supported extension. Supported extensions are: " +
                                                         string.Join(", ", Constants.SupportedImageExtensions));

            sourceImage = new FileInfo(characterRequest.Image.LocalPath);
        }


        Character character;
        try
        {
            character = Character
                .FromJson(characterRequest.InternalName, internalCreateRequest)
                .SetRegion(Regions.AllRegions)
                .SetElement(Elements.AllElements)
                .SetClass(Classes.AllClasses)
                .CreateCharacter();
        }
        catch (Exception e)
        {
            throw new InvalidModdableObjectException($"Failed to create character: {e.Message}", e);
        }


        // If character was successfully created, now we can copy the image to the correct folder if it exists

        if (sourceImage is not null)
        {
            try
            {
                var destinationImagePath = _gameSettingsManager.CreateCustomCharacterImagePath(character.InternalName, sourceImage.Extension);
                sourceImage.CopyTo(destinationImagePath.LocalPath, true);

                if (File.Exists(destinationImagePath.LocalPath))
                    character.ImageUri = destinationImagePath;
            }
            catch (Exception e)
            {
                throw new InvalidModdableObjectException($"Failed to copy custom image: {e.Message}", e);
            }
        }

        character.DefaultCharacter = character.Clone();

        try
        {
            await _gameSettingsManager.AddCustomCharacterAsync(character).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            throw new InvalidModdableObjectException($"Failed to save custom character: {e.Message}", e);
        }


        _characters.Add(character);

        return character;
    }

    private readonly JsonSerializerSettings _jsonCharacterExportSettings = new()
    {
        Formatting = Formatting.Indented,
        TypeNameHandling = TypeNameHandling.Auto,
        NullValueHandling = NullValueHandling.Ignore,
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        Converters = new List<JsonConverter> { new StringEnumConverter() }
    };

    public async Task<(string json, ICharacter character)> CreateJsonCharacterExportAsync(CreateCharacterRequest characterRequest)
    {
        var internalCreateRequest = new JsonCustomCharacter()
        {
            DisplayName = characterRequest.DisplayName,
            Keys = characterRequest.Keys?.ToArray(),
            Class = characterRequest.Class,
            Element = characterRequest.Element,
            Image = characterRequest.Image?.LocalPath,
            IsMultiMod = characterRequest.IsMultiMod,
            Region = characterRequest.Region?.ToArray(),
            ModFilesName = characterRequest.ModFilesName,
            Rarity = characterRequest.Rarity,
            ReleaseDate = characterRequest.ReleaseDate?.ToString("O")
        };

        if (characterRequest.Image is not null)
        {
            if (!characterRequest.Image.IsFile || !File.Exists(characterRequest.Image.LocalPath))
                throw new InvalidModdableObjectException("Image must be a valid existing filesystem file");

            var imageExtension = Path.GetExtension(characterRequest.Image.LocalPath);

            if (imageExtension.IsNullOrEmpty())
                throw new InvalidModdableObjectException("Image must have an extension");

            if (Constants.SupportedImageExtensions.All(x => x != imageExtension))
                throw new InvalidModdableObjectException("Image must have a supported extension. Supported extensions are: " +
                                                         string.Join(", ", Constants.SupportedImageExtensions));
        }


        Character character;
        try
        {
            character = Character
                .FromJson(characterRequest.InternalName, internalCreateRequest)
                .SetRegion(Regions.AllRegions)
                .SetElement(Elements.AllElements)
                .SetClass(Classes.AllClasses)
                .CreateCharacter();
        }
        catch (Exception e)
        {
            throw new InvalidModdableObjectException($"Failed to create character: {e.Message}", e);
        }

        var isValidImage = characterRequest.Image is not null && characterRequest.Image.IsFile && File.Exists(characterRequest.Image.LocalPath);


        var jsonCharacter = new JsonCharacter()
        {
            InternalName = character.InternalName.Id,
            DisplayName = character.DisplayName.IsNullOrEmpty() ? null : character.DisplayName,
            Keys = character.Keys.Count == 0 ? null : character.Keys.ToArray(),
            Class = Class.NoneClass().Equals(character.Class) ? null : character.Class.InternalName.Id,
            Element = Element.NoneElement().Equals(character.Element) ? null : character.Element.InternalName.Id,
            Region = character.Regions.Count == 0 ? null : character.Regions.Select(x => x.InternalName.Id).ToArray(),
            Image = isValidImage
                ? character.InternalName + Path.GetExtension(characterRequest.Image!.LocalPath)
                : null,
            IsMultiMod = character.IsMultiMod ? true : null,
            ModFilesName = character.ModFilesName.IsNullOrEmpty() ? null : character.ModFilesName,
            Rarity = character.Rarity,
            ReleaseDate = character.ReleaseDate?.ToString("O").Split('.').ElementAtOrDefault(0),
            InGameSkins = null
        };

        if (isValidImage)
            character.ImageUri = character.ImageUri = characterRequest.Image;

        var json = JsonConvert.SerializeObject(jsonCharacter, _jsonCharacterExportSettings);

        return (json, character);
    }

    // TODO: Not happy with this, should consider reworking custom characters and overrides
    public async Task<ICharacter> EditCustomCharacterAsync(InternalName internalName, EditCustomCharacterRequest characterRequest)
    {
        var character = GetAllModdableObjectsAsCategory<ICharacter>(GetOnly.Both)
            .Where(c => c.IsCustomModObject)
            .FirstOrDefault(c => c.InternalNameEquals(internalName));

        if (character is null)
            throw new ModObjectNotFoundException($"Character with internal name {internalName} not found");


        if (character is not Character customCharacter)
            throw new InvalidModdableObjectException("Currently only characters are supported");

        if (!characterRequest.AnyValuesSet)
        {
            _logger.Warning("No values were set for editing character {InternalName}", internalName);
            return customCharacter;
        }

        var revertsIfError = new List<Action>();

        if (characterRequest.DisplayName.IsSet)
        {
            revertsIfError.Add(() => character.DisplayName = character.DefaultCharacter.DisplayName);
            character.DisplayName = characterRequest.DisplayName;
        }

        if (characterRequest.IsMultiMod.IsSet)
        {
            revertsIfError.Add(() => character.IsMultiMod = character.DefaultCharacter.IsMultiMod);
            character.IsMultiMod = characterRequest.IsMultiMod;
        }

        if (characterRequest.Keys.IsSet)
        {
            revertsIfError.Add(() => character.Keys = character.DefaultCharacter.Keys);
            character.Keys = characterRequest.Keys.ValueToSet;
        }

        if (characterRequest.ReleaseDate.IsSet)
        {
            revertsIfError.Add(() => character.ReleaseDate = character.DefaultCharacter.ReleaseDate);
            character.ReleaseDate = characterRequest.ReleaseDate;
        }

        if (characterRequest.Rarity.IsSet)
        {
            revertsIfError.Add(() => character.Rarity = character.DefaultCharacter.Rarity);
            character.Rarity = characterRequest.Rarity;
        }

        if (characterRequest.Element.IsSet)
        {
            revertsIfError.Add(() => character.Element = character.DefaultCharacter.Element);
            character.Element = Elements.AllElements.FirstOrDefault(x => x.InternalNameEquals(characterRequest.Element), Element.NoneElement());
        }

        try
        {
            await _gameSettingsManager.ReplaceCustomCharacterAsync(character).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _logger.Error(e, "Failed to edit custom character {InternalName}", internalName);
            revertsIfError.ForEach(revert => revert());
            throw;
        }

        // No revert if error after this point
        if (characterRequest.Image.IsSet)
        {
            try
            {
                await _gameSettingsManager.SetCustomCharacterImageAsync(character, characterRequest.Image).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _logger.Error(e, "Failed to update image for custom character {InternalName}", internalName);
            }
        }

        customCharacter.DefaultCharacter = customCharacter.Clone();
        return customCharacter;
    }

    public async Task<ICharacter> DeleteCustomCharacterAsync(InternalName internalName)
    {
        var character = GetAllModdableObjectsAsCategory<ICharacter>(GetOnly.Both)
            .Where(c => c.IsCustomModObject)
            .FirstOrDefault(c => c.InternalNameEquals(internalName));

        if (character is null)
            throw new ModObjectNotFoundException($"Character with internal name {internalName} not found");


        await _gameSettingsManager.DeleteCustomCharacterAsync(character.InternalName).ConfigureAwait(false);

        var result = _characters.Remove(character);

        if (!result)
            _logger.Warning("Failed to remove character {InternalName} from internal GameService list", internalName);

        return character;
    }

    public ICharacter? QueryCharacter(string keywords, IEnumerable<ICharacter>? restrictToCharacters = null,
        int minScore = 100)
    {
        var searchResult = QueryCharacters(keywords, restrictToCharacters, minScore);

        return searchResult.Any(kv => kv.Value >= minScore) ? searchResult.MaxBy(x => x.Value).Key : null;
    }

    public ICharacter? GetCharacterByIdentifier(string internalName, bool includeDisabledCharacters = false)
    {
        var characters =
            GetAllModdableObjectsAsCategory<ICharacter>(includeDisabledCharacters ? GetOnly.Both : GetOnly.Enabled);

        return characters.FirstOrDefault(x => x.InternalNameEquals(internalName));
    }

    public IModdableObject? GetModdableObjectByIdentifier(InternalName? internalName,
        GetOnly getOnlyStatus = GetOnly.Enabled)
    {
        return GetAllModdableObjects(getOnlyStatus)
            .FirstOrDefault(x => internalName is { } name && x.InternalNameEquals(name));
    }


    public Dictionary<ICharacter, int> QueryCharacters(string searchQuery,
        IEnumerable<ICharacter>? restrictToCharacters = null, int minScore = 100,
        bool includeDisabledCharacters = false)
    {
        var searchResult = new Dictionary<ICharacter, int>();
        searchQuery = searchQuery.ToLower().Trim();

        var charactersToSearch = restrictToCharacters ?? (includeDisabledCharacters
            ? GetAllModdableObjectsAsCategory<ICharacter>(GetOnly.Both)
            : GetAllModdableObjectsAsCategory<ICharacter>());

        foreach (var character in charactersToSearch)
        {
            var result = CalculateObjectMatchScore(searchQuery, character);

            if (result < minScore) continue;

            searchResult.Add(character, result);
        }

        return searchResult;
    }


    public Dictionary<IModdableObject, int> QueryModdableObjects(string searchQuery, ICategory? category = null,
        int minScore = 100)
    {
        var searchResult = new Dictionary<IModdableObject, int>();
        searchQuery = searchQuery.ToLower().Trim();

        if (category?.ModCategory == ModCategory.Character)
            return QueryCharacters(searchQuery, GetAllModdableObjectsAsCategory<ICharacter>(), minScore)
                .ToDictionary(x => x.Key as IModdableObject, x => x.Value);

        var charactersToSearch = category is null
            ? GetAllModdableObjects()
            : GetModdableObjects(category);

        foreach (var moddableObject in charactersToSearch)
        {
            var result = CalculateObjectMatchScore(searchQuery, moddableObject);

            if (result < minScore) continue;

            searchResult.Add(moddableObject, result);
        }

        return searchResult;
    }

    public IModdableObject? MatchExactModdableObject(string? categoryName)
    {
        if (string.IsNullOrWhiteSpace(categoryName))
            return null;

        var leafCategory = ExtractLeafCategory(categoryName);
        var normalizedQuery = NormalizeCategoryToken(leafCategory);
        if (string.IsNullOrEmpty(normalizedQuery))
            return null;

        var allObjects = GetAllModdableObjects(GetOnly.Both);

        // Phase 1: Direct exact match against DisplayName, InternalName, ModFilesName, or any single Key
        foreach (var moddableObject in allObjects)
        {
            if (NormalizeCategoryToken(moddableObject.DisplayName) == normalizedQuery)
                return moddableObject;

            if (NormalizeCategoryToken(moddableObject.InternalName.Id) == normalizedQuery)
                return moddableObject;

            if (!string.IsNullOrEmpty(moddableObject.ModFilesName) &&
                NormalizeCategoryToken(moddableObject.ModFilesName) == normalizedQuery)
                return moddableObject;

            if (moddableObject is ICharacter character && character.Keys.Count > 0)
            {
                if (character.Keys.Any(k => NormalizeCategoryToken(k) == normalizedQuery))
                    return moddableObject;
            }
        }

        // Phase 2: Concatenated keys exact match (e.g. Keys: ["Jane", "Doe"] -> "janedoe")
        foreach (var moddableObject in allObjects)
        {
            if (moddableObject is ICharacter character && character.Keys.Count > 1)
            {
                if (NormalizeCategoryToken(string.Concat(character.Keys)) == normalizedQuery)
                    return moddableObject;

                var combinedWithDisplayName = character.DisplayName + string.Concat(character.Keys.Where(k => !k.Equals(character.DisplayName, StringComparison.OrdinalIgnoreCase)));
                if (NormalizeCategoryToken(combinedWithDisplayName) == normalizedQuery)
                    return moddableObject;
            }
        }

        // Phase 3: Token-set matching for multi-word categories (all query words covered by candidate)
        var queryWords = Regex.Split(leafCategory, @"[\s_\-:·・/\\.,]+")
            .Select(NormalizeCategoryToken)
            .Where(w => w.Length > 0)
            .Distinct()
            .ToList();

        if (queryWords.Count >= 2)
        {
            var matchedCandidates = new List<IModdableObject>();

            foreach (var moddableObject in allObjects)
            {
                var candidateTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                AddWordsToTokenSet(candidateTokens, moddableObject.DisplayName);
                AddWordsToTokenSet(candidateTokens, moddableObject.InternalName.Id);
                if (!string.IsNullOrEmpty(moddableObject.ModFilesName))
                    AddWordsToTokenSet(candidateTokens, moddableObject.ModFilesName);

                if (moddableObject is ICharacter character)
                {
                    foreach (var key in character.Keys)
                        AddWordsToTokenSet(candidateTokens, key);
                }

                if (queryWords.All(qw => candidateTokens.Contains(qw)))
                {
                    matchedCandidates.Add(moddableObject);
                }
            }

            if (matchedCandidates.Count == 1)
                return matchedCandidates[0];
        }

        return null;
    }

    public ModdableObjectMatchResult? MatchModdableObjectWithSkin(
        string? categoryName,
        string? superCategoryName = null)
    {
        if (!string.IsNullOrWhiteSpace(categoryName))
        {
            var directMatch = MatchExactModdableObject(categoryName);
            if (directMatch is not null)
                return new ModdableObjectMatchResult(directMatch);

            var skinMatch = MatchCharacterSkinByCategory(categoryName);
            if (skinMatch is not null)
                return skinMatch;
        }

        if (!string.IsNullOrWhiteSpace(superCategoryName))
        {
            var parentMatch = MatchExactModdableObject(superCategoryName);
            if (parentMatch is not null && !parentMatch.InternalNameEquals(OtherCharacterInternalName))
                return new ModdableObjectMatchResult(parentMatch, MatchedSkin: null, MatchedViaSuperCategory: true);
        }

        return null;
    }

    private ModdableObjectMatchResult? MatchCharacterSkinByCategory(string categoryName)
    {
        var leafCategory = ExtractLeafCategory(categoryName);
        var normalizedQuery = NormalizeCategoryToken(leafCategory);
        if (string.IsNullOrEmpty(normalizedQuery))
            return null;

        var characters = GetAllModdableObjectsAsCategory<ICharacter>(GetOnly.Both);
        var exactMatches = new List<(ICharacter Character, ICharacterSkin Skin)>();

        foreach (var character in characters)
        {
            foreach (var skin in character.Skins)
            {
                if (skin.IsDefault)
                    continue;

                if (IsExactSkinTokenMatch(normalizedQuery, character, skin))
                    exactMatches.Add((character, skin));
            }
        }

        if (exactMatches.Count == 1)
            return new ModdableObjectMatchResult(exactMatches[0].Character, exactMatches[0].Skin);

        var queryWords = Regex.Split(leafCategory, @"[\s_\-:·・/\\.,]+")
            .Select(NormalizeCategoryToken)
            .Where(w => w.Length > 0)
            .Distinct()
            .ToList();

        if (queryWords.Count < 2)
            return null;

        var tokenMatches = new List<(ICharacter Character, ICharacterSkin Skin)>();
        foreach (var character in characters)
        {
            foreach (var skin in character.Skins)
            {
                if (skin.IsDefault)
                    continue;

                var skinOwnTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                AddWordsToTokenSet(skinOwnTokens, skin.DisplayName);
                AddWordsToTokenSet(skinOwnTokens, skin.InternalName.Id);
                AddWordsToTokenSet(skinOwnTokens, skin.ModFilesName);

                var combinedTokens = new HashSet<string>(skinOwnTokens, StringComparer.OrdinalIgnoreCase);
                AddWordsToTokenSet(combinedTokens, character.DisplayName);
                AddWordsToTokenSet(combinedTokens, character.InternalName.Id);
                AddWordsToTokenSet(combinedTokens, character.ModFilesName);
                foreach (var key in character.Keys)
                    AddWordsToTokenSet(combinedTokens, key);

                // Require all query words in the combined set and at least one word specific to the skin
                // so a generic parent name alone cannot falsely match an arbitrary sub-skin.
                if (queryWords.All(qw => combinedTokens.Contains(qw)) &&
                    queryWords.Any(qw => skinOwnTokens.Contains(qw)))
                {
                    tokenMatches.Add((character, skin));
                }
            }
        }

        return tokenMatches.Count == 1
            ? new ModdableObjectMatchResult(tokenMatches[0].Character, tokenMatches[0].Skin)
            : null;
    }

    private static bool IsExactSkinTokenMatch(string normalizedQuery, ICharacter character, ICharacterSkin skin)
    {
        if (NormalizeCategoryToken(skin.DisplayName) == normalizedQuery ||
            NormalizeCategoryToken(skin.InternalName.Id) == normalizedQuery)
            return true;

        if (!string.IsNullOrEmpty(skin.ModFilesName) &&
            NormalizeCategoryToken(skin.ModFilesName) == normalizedQuery)
            return true;

        var charDisplay = NormalizeCategoryToken(character.DisplayName);
        var skinDisplay = NormalizeCategoryToken(skin.DisplayName);
        if (!string.IsNullOrEmpty(charDisplay) && !string.IsNullOrEmpty(skinDisplay) &&
            (normalizedQuery == charDisplay + skinDisplay || normalizedQuery == skinDisplay + charDisplay))
            return true;

        var charInternal = NormalizeCategoryToken(character.InternalName.Id);
        var skinInternal = NormalizeCategoryToken(skin.InternalName.Id);
        if (!string.IsNullOrEmpty(charInternal) && !string.IsNullOrEmpty(skinInternal) &&
            (normalizedQuery == charInternal + skinInternal || normalizedQuery == skinInternal + charInternal))
            return true;

        return false;
    }

    private static void AddWordsToTokenSet(HashSet<string> tokenSet, string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return;

        var words = Regex.Split(input, @"[\s_\-:·・/\\.,]+");
        foreach (var word in words)
        {
            var normalized = NormalizeCategoryToken(word);
            if (normalized.Length > 0)
                tokenSet.Add(normalized);
        }
    }

    private static string ExtractLeafCategory(string input)
    {
        var parts = input.Split(['>', '/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var leaf = parts.Length > 0 ? parts[^1] : input;
        return leaf.Trim(' ', '"', '\'', '`');
    }

    private static string NormalizeCategoryToken(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        return Regex.Replace(text, @"[^a-zA-Z0-9\u4e00-\u9fa5]", "").ToLowerInvariant();
    }

    private static int CalculateObjectMatchScore(string searchQuery, IModdableObject moddableObject)
    {
        var result = GetBaseSearchResult(searchQuery, moddableObject);

        if (moddableObject is ICharacter character)
        {
            if (character.Keys.Count > 0)
            {
                var bestKeyMatch = character.Keys.Max(key => Fuzz.Ratio(key, searchQuery));
                result += bestKeyMatch;
            }

            if (character.Keys.Any(key => key.Equals(searchQuery, StringComparison.CurrentCultureIgnoreCase)))
                result += 100;
        }

        return result;
    }

    private static int GetBaseSearchResult(string searchQuery, INameable character)
    {
        var loweredSearchQuery = searchQuery.ToLower();
        var bestScore = CalculateMatchScore(character.DisplayName.ToLower(), loweredSearchQuery);
        var internalNameScore = CalculateMatchScore(character.InternalName.Id.ToLower(), loweredSearchQuery);

        if (internalNameScore > bestScore)
            bestScore = internalNameScore;

        if (character is IModdableObject modObj && !string.IsNullOrEmpty(modObj.ModFilesName))
        {
            var fileNameScore = CalculateMatchScore(modObj.ModFilesName.ToLower(), loweredSearchQuery);
            if (fileNameScore > bestScore)
                bestScore = fileNameScore;
        }

        return bestScore;
    }

    private static int CalculateMatchScore(string loweredName, string loweredSearchQuery)
    {
        var result = 0;

        if (loweredName == loweredSearchQuery)
        {
            result += 100;
        }

        var loweredNameNoSpaces = loweredName.Replace(" ", "").Replace("_", "").Replace("-", "");
        var loweredSearchQueryNoSpaces = loweredSearchQuery.Replace(" ", "").Replace("_", "").Replace("-", "");

        if (loweredNameNoSpaces == loweredSearchQueryNoSpaces)
        {
            result += 100 + (loweredNameNoSpaces.Length * 15);
        }
        else if (loweredNameNoSpaces.Length >= 4 && loweredSearchQueryNoSpaces.Contains(loweredNameNoSpaces))
        {
            // Give a massive score based on how long the matched name is. 
            // This prevents short substring matches (like "Kazuha" matching 6 chars) 
            // from beating long consecutive weapon matches (like "Haran" matching 17 chars).
            result += 80 + (loweredNameNoSpaces.Length * 15);
        }

        // Exact match of word boundaries (useful for short names like "ui" or "x")
        if (loweredSearchQuery.Split([' ', '\t', '\n', '_', '-'], StringSplitOptions.RemoveEmptyEntries).Contains(loweredName))
        {
            result += 50;
        }

        if (loweredName.StartsWith(loweredSearchQuery) || loweredSearchQuery.StartsWith(loweredName))
        {
            result += 60;
        }

        if (loweredName.Contains(loweredSearchQuery) || loweredSearchQuery.Contains(loweredName))
        {
            result += 30;
        }

        var splitNames = loweredName.Split([' ', '\t', '\n', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        var bestResultOfNames = 0;

        foreach (var name in splitNames)
        {
            var sameStartChars = 0;
            foreach (var @char in loweredSearchQuery)
            {
                if (name.Length <= sameStartChars || name[sameStartChars] != @char)
                {
                    break;
                }
                sameStartChars++;
                if (sameStartChars > bestResultOfNames)
                {
                    bestResultOfNames = sameStartChars;
                }
            }
        }

        result += bestResultOfNames * 11;
        result += Fuzz.TokenSetRatio(loweredName, loweredSearchQuery);

        return result;
    }


    public List<IGameElement> GetElements() => Elements.AllElements.ToList();

    public List<IGameClass> GetClasses() => Classes.AllClasses.ToList();

    public List<IRegion> GetRegions() => Regions.AllRegions.ToList();

    [Obsolete($"Use {nameof(GetAllModdableObjectsAsCategory)} instead")]
    public List<ICharacter> GetCharacters(bool includeDisabled = false) =>
        includeDisabled ? _characters.GetOfType(GetOnly.Both).ToList() : _characters.WhereEnabled().ToList();

    [Obsolete($"Use {nameof(GetAllModdableObjectsAsCategory)} instead")]
    public List<ICharacter> GetDisabledCharacters() => _characters.WhereDisabled().ToList();

    public List<ICategory> GetCategories() => new(_categories);


    public bool IsMultiMod(IModdableObject moddableObject) =>
        moddableObject.IsMultiMod || IsMultiMod(moddableObject.InternalName);

    private static bool IsMultiMod(string modInternalName)
    {
        var legacyPredefinedMultiMod = new List<string> { "gliders", "weapons", "others" };

        return legacyPredefinedMultiMod.Any(name => name.Equals(modInternalName, StringComparison.OrdinalIgnoreCase));
    }

    private async Task InitializeGameInfoAsync()
    {
        const string gameFileName = "game.json";

        var gameFilePath = Path.Combine(_assetsDirectory.FullName, gameFileName);

        if (LanguageOverrideAvailable())
        {
            var specificPath = Path.Combine(_languageOverrideDirectory.FullName, gameFileName);

            if (File.Exists(specificPath))
            {
                gameFilePath = specificPath;
            }
            else
            {
                _logger.Debug($"Language specific game info not found at {specificPath}, falling back to default.");
            }
        }

        if (!File.Exists(gameFilePath))
            throw new FileNotFoundException($"{gameFileName} File not found at path: {gameFilePath}");

        var jsonGameInfo =
            JsonSerializer.Deserialize<JsonGame>(await File.ReadAllTextAsync(gameFilePath).ConfigureAwait(false),
                Serialization.GameAssetsJsonContext.Default.JsonGame);

        if (jsonGameInfo is null)
            throw new InvalidOperationException($"{gameFilePath} file is empty");

        GameInfo = new GameInfo(jsonGameInfo, _assetsDirectory);
    }

    private async Task InitializeRegionsAsync()
    {
        var regionFileName = "regions.json";
        var regionsFilePath = Path.Combine(_assetsDirectory.FullName, regionFileName);

        if (!File.Exists(regionsFilePath))
            throw new FileNotFoundException($"{regionFileName} File not found at path: {regionsFilePath}");

        var regions =
            JsonSerializer.Deserialize<List<JsonRegion>>(await File.ReadAllTextAsync(regionsFilePath).ConfigureAwait(false),
                Serialization.GameAssetsJsonContext.Default.ListJsonRegion) ?? throw new InvalidOperationException("Regions file is empty");

        Regions = Regions.InitializeRegions(regions);

        if (LanguageOverrideAvailable())
            await MapDisplayNames(regionFileName, Regions.AllRegions).ConfigureAwait(false);
    }

    private async Task InitializeCharactersAsync()
    {
        const string characterFileName = "characters.json";
        var imageFolderName = Path.Combine(_assetsDirectory.FullName, "Images", "Characters");
        var characterSkinPath = Path.Combine(_assetsDirectory.FullName, "Images", "AltCharacterSkins");

        var jsonCharacters = await SerializeAsync<JsonCharacter>(characterFileName).ConfigureAwait(false);
        var customSettings = await _gameSettingsManager.ReadSettingsAsync().ConfigureAwait(false);
        var defaultSkinName = _localizer.GetLocalizedStringOrDefault("/CharacterDetailsPage/DefaultSkinName", "Default");

        foreach (var jsonCharacter in jsonCharacters)
        {
            var character = Character
                .FromJson(jsonCharacter)
                .SetRegion(Regions.AllRegions)
                .SetElement(Elements.AllElements)
                .SetClass(Classes.AllClasses)
                .CreateCharacter(imageFolder: imageFolderName, characterSkinImageFolder: characterSkinPath);

            var defaultSkin = character.Skins.FirstOrDefault(s => s.IsDefault);
            defaultSkin?.DisplayName = defaultSkinName;

            _characters.Add(character);

            if (!_options.CharacterSkinsAsCharacters) continue;

            foreach (var skin in character.ClearAndReturnSkins())
            {
                var newCharacter = character.FromCharacterSkin(skin);
                var newCharDefaultSkin = newCharacter.Skins.FirstOrDefault(s => s.IsDefault);
                newCharDefaultSkin?.DisplayName = defaultSkinName;
                _characters.Add(newCharacter);
            }
        }



        _characters.Insert(0, getOthersCharacter());
        // Only add Gliders for games that support it (Genshin and WuWa)
        if (GameShortName.Equals("Genshin", StringComparison.OrdinalIgnoreCase) ||
            GameShortName.Equals("WuWa", StringComparison.OrdinalIgnoreCase))
        {
            _characters.Add(getGlidersCharacter());
        }
        _characters.Add(getWeaponsCharacter());

        if (LanguageOverrideAvailable())
            await MapDisplayNames(characterFileName, _characters.ToEnumerable()).ConfigureAwait(false);

        foreach (var enableableCharacter in _characters)
        {
            var character = enableableCharacter.ModdableObject;
            var characterOverride = customSettings.CharacterOverrides.FirstOrDefault(x =>
                x.Key.Equals(character.InternalName.Id, StringComparison.OrdinalIgnoreCase)).Value;

            if (characterOverride is null) continue;

            await MapCustomOverrides(character, characterOverride).ConfigureAwait(false);

            if (characterOverride?.IsDisabled is not null && characterOverride.IsDisabled.Value)
            {
                enableableCharacter.IsEnabled = false;
            }
        }

        _categories.Add(Category.CreateForCharacter());
    }

    private async Task InitializeNpcsAsync()
    {
        var npcFileName = "npcs.json";
        var imageFolderName = Path.Combine(_assetsDirectory.FullName, "Images", "Npcs");

        var jsonNpcs = await SerializeAsync<JsonNpc>(npcFileName).ConfigureAwait(false);

        foreach (var jsonNpc in jsonNpcs)
        {
            var npc = Npc.FromJson(jsonNpc, imageFolderName);

            _npcs.Add(npc);
        }

        if (LanguageOverrideAvailable())
            await MapDisplayNames(npcFileName, _npcs.ToEnumerable()).ConfigureAwait(false);

        if (_npcs.Any())
            _categories.Add(Category.CreateForNpc());
    }

    private async Task InitializeObjectsAsync()
    {
        var objectFileName = "objects.json";
        var imageFolderName = Path.Combine(_assetsDirectory.FullName, "Images",
            Path.GetFileNameWithoutExtension(objectFileName));

        var objects = await BaseModdableObjectMapper(objectFileName, imageFolderName, Category.CreateForObjects())
            .ConfigureAwait(false);

        if (LanguageOverrideAvailable())
            await MapDisplayNames(objectFileName, objects).ConfigureAwait(false);

        if (objects.Any())
        {
            _categories.Add(Category.CreateForObjects());
            foreach (var moddableObject in objects)
                _gameObjects.Add(new GameObject(moddableObject));
        }
        else
            _logger.Debug("No gameObjects found in {ObjectFileName}", objectFileName);
    }

    //private async Task InitializeGlidersAsync()
    private async Task InitializeWeaponsAsync()
    {
        if (!Classes.AllClasses.Any())
            throw new InvalidOperationException("Classes must be initialized before weapons");

        const string weaponFileName = "weapons.json";
        var imageFolderName = Path.Combine(_assetsDirectory.FullName, "Images", "Weapons");
        var jsonWeapons = await SerializeAsync<JsonWeapon>(weaponFileName).ConfigureAwait(false);

        foreach (var jsonWeapon in jsonWeapons)
        {
            var weapon = Weapon.FromJson(jsonWeapon, imageFolderName, jsonWeapon.Rarity, Classes.AllClasses);

            _weapons.Add(new Enableable<IWeapon>(weapon));
        }

        if (LanguageOverrideAvailable())
            await MapDisplayNames(weaponFileName, _weapons.ToEnumerable()).ConfigureAwait(false);

        if (_weapons.Any())
            _categories.Add(Category.CreateForWeapons());
    }
    //private async Task InitializeCustomAsync()


    private async Task InitializeClassesAsync()
    {
        const string classFileName = "weaponClasses.json";

        var classes = await SerializeAsync<JsonClasses>(classFileName).ConfigureAwait(false);

        Classes = new Classes("Classes");

        Classes.Initialize(classes, _assetsDirectory.FullName);

        if (LanguageOverrideAvailable())
            await MapDisplayNames(classFileName, Classes.AllClasses).ConfigureAwait(false);
    }

    private async Task InitializeElementsAsync()
    {
        const string elementsFileName = "elements.json";

        var elements = await SerializeAsync<JsonElement>(elementsFileName).ConfigureAwait(false);
        var noneDisplayName = _localizer.GetLocalizedStringOrDefault("Common_None", "None");
        Elements = new Elements("Elements", noneDisplayName);

        Elements.Initialize(elements, _assetsDirectory.FullName);

        if (LanguageOverrideAvailable())
            await MapDisplayNames(elementsFileName, Elements.AllElements).ConfigureAwait(false);
    }

    private async Task MapCategoriesLanguageOverrideAsync()
    {
        const string categoriesFileName = "categories.json";

        if (LanguageOverrideAvailable())
            await MapDisplayNames(categoriesFileName, GetCategories()).ConfigureAwait(false);
    }

    private async Task InitializeCustomCharactersAsync()
    {
        var allCharacters = GetAllModdableObjectsAsCategory<ICharacter>(GetOnly.Both).ToList();
        var otherModdableObjects = GetAllModdableObjects(GetOnly.Both).Except(allCharacters).ToList();

        var customSettings = await _gameSettingsManager.ReadSettingsAsync().ConfigureAwait(false);

        var customCharacters = customSettings.CustomCharacters;
        var defaultSkinName = _localizer.GetLocalizedStringOrDefault("/CharacterDetailsPage/DefaultSkinName", "Default");
        foreach (var (internalName, jsonCustomCharacter) in customCharacters)
        {
            // Check against legacy predefined multi mods
            if (getOthersCharacter().InternalName.Equals(internalName) ||
                getGlidersCharacter().InternalName.Equals(internalName) ||
                getWeaponsCharacter().InternalName.Equals(internalName))
            {
                _logger.Error("Internal name {InternalName} is reserved for predefined multi mods. However, a custom character was found using it.",
                    internalName);
                continue;
            }

            var otherModConflict = otherModdableObjects.FirstOrDefault(x => x.InternalNameEquals(internalName));

            if (otherModConflict is not null)
            {
                _logger.Warning(
                    "Internal name {InternalName} is used by another moddable object type. However, a custom character was found using it. JASM will prioritize custom character",
                    internalName);
                _duplicateInternalNames.Add(otherModConflict);

                switch (otherModConflict)
                {
                    case INpc npc:
                        _npcs.Remove(npc);
                        break;
                    case IGameObject gameObject:
                        _gameObjects.Remove(gameObject);
                        break;
                    case IWeapon weapon:
                        _weapons.Remove(weapon);
                        break;
#if DEBUG
                    default:
                        throw new InvalidOperationException(
                            $"Unknown moddable object type {otherModConflict.GetType()} for internal name {internalName}");
#endif
                }
            }

            var existingCharacter = allCharacters.FirstOrDefault(x => x.InternalNameEquals(internalName));

            // For characters category, custom characters override existing characters
            if (existingCharacter is not null)
            {
                _duplicateInternalNames.Add(existingCharacter);
                _characters.Remove(existingCharacter);

                _logger.Warning(
                    "Custom character found with internal name {InternalName}. However a predefined character also exists. JASM will prioritize custom character",
                    internalName);
            }

            var character = Character
                .FromJson(internalName, jsonCustomCharacter)
                .SetRegion(Regions.AllRegions)
                .SetElement(Elements.AllElements)
                .SetClass(Classes.AllClasses)
                .CreateCharacter(imageFolder: _gameSettingsManager.CustomCharacterImageFolder.FullName);

            var defaultSkin = character.Skins.FirstOrDefault(s => s.IsDefault);
            defaultSkin?.DisplayName = defaultSkinName;

            _characters.Add(character);
        }

        try
        {
            await _gameSettingsManager.CleanupUnusedImagesAsync().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Debugger.Break();
            _logger.Error(e, "Failed to cleanup unused images");
        }
    }

    [MemberNotNullWhen(true, nameof(_languageOverrideDirectory))]
    private bool LanguageOverrideAvailable()
    {
        var currentLanguage = _localizer.CurrentLanguage;

        _languageOverrideDirectory =
            new DirectoryInfo(Path.Combine(_assetsDirectory.FullName, "Languages", currentLanguage.LanguageCode));

        if (currentLanguage.LanguageCode == "en-us")
            return false;


        return _languageOverrideDirectory.Exists && _languageOverrideDirectory.GetFiles().Any();
    }


    private Task<IEnumerable<T>> SerializeAsync<T>(string fileName, bool throwIfNotFound = true)
    {
        var objFilePath = Path.Combine(_assetsDirectory.FullName, fileName);

        return SerializeFileAsync<T>(filePath: objFilePath, throwIfNotFound: throwIfNotFound);
    }

    private static readonly Dictionary<Type, System.Text.Json.Serialization.Metadata.JsonTypeInfo> _typeRegistry = new()
    {
        { typeof(JsonRegion), Serialization.GameAssetsJsonContext.Default.ListJsonRegion },
        { typeof(JsonCharacter), Serialization.GameAssetsJsonContext.Default.ListJsonCharacter },
        { typeof(JsonNpc), Serialization.GameAssetsJsonContext.Default.ListJsonNpc },
        { typeof(JsonWeapon), Serialization.GameAssetsJsonContext.Default.ListJsonWeapon  },
        { typeof(JsonClasses), Serialization.GameAssetsJsonContext.Default.ListJsonClasses },
        { typeof(JsonElement), Serialization.GameAssetsJsonContext.Default.ListJsonElement },
        { typeof(JsonBaseNameable), Serialization.GameAssetsJsonContext.Default.ListJsonBaseNameable },
        { typeof(JsonBaseModdableObject), Serialization.GameAssetsJsonContext.Default.ListJsonBaseModdableObject },
        { typeof(JsonCustom), Serialization.GameAssetsJsonContext.Default.ListJsonCustom }
    };

    private async Task<IEnumerable<T>> SerializeFileAsync<T>(string filePath, bool throwIfNotFound = true)
    {
        if (!File.Exists(filePath))
        {
            if (throwIfNotFound) throw new FileNotFoundException($"File not found: {filePath}");
            return Enumerable.Empty<T>();
        }

        var json = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);

        if (_typeRegistry.TryGetValue(typeof(T), out var typeInfo))
        {
            var result = JsonSerializer.Deserialize(json, typeInfo);
            return (IEnumerable<T>)(result ?? Enumerable.Empty<T>());
        }

        return JsonSerializer.Deserialize<IEnumerable<T>>(json, _jsonSerializerOptions) ?? Enumerable.Empty<T>();
    }

    public string OtherCharacterInternalName => "Others";

    private Character getOthersCharacter()
    {
        var character = new Character
        {
            //Id = _otherCharacterId,
            InternalName = new InternalName(OtherCharacterInternalName),
            DisplayName = OtherCharacterInternalName,
            ReleaseDate = DateTime.MinValue,
            Rarity = -1,
            Regions = new List<IRegion>(),
            Keys = new[] { "others", "unknown" },
            ImageUri = new Uri(Path.Combine(_assetsDirectory.FullName, "Images", "Characters", "Others.png")),
            Element = Elements.AllElements.First(),
            Class = Classes.AllClasses.First(),
            IsMultiMod = true
        };
        character.DefaultCharacter = character.Clone();
        AddDefaultSkin(character);
        return character;
    }

    public string GlidersCharacterInternalName => "Gliders";

    private Character getGlidersCharacter()
    {
        var character = new Character
        {
            //Id = _glidersCharacterId,
            InternalName = new InternalName(GlidersCharacterInternalName),
            DisplayName = GlidersCharacterInternalName,
            ReleaseDate = DateTime.MinValue,
            Rarity = -1,
            Regions = new List<IRegion>(),
            Keys = new[] { "gliders", "glider", "wings" },
            ImageUri = new Uri(Path.Combine(_assetsDirectory.FullName, "Images", "Characters",
                "Gliders.webp")),
            Element = Elements.AllElements.First(),
            Class = Classes.AllClasses.First(),
            IsMultiMod = true
        };
        character.DefaultCharacter = character.Clone();
        AddDefaultSkin(character);
        return character;
    }

    public string WeaponsCharacterInternalName => "Weapons";

    private Character getWeaponsCharacter()
    {
        var character = new Character
        {
            //Id = _weaponsCharacterId,
            InternalName = new InternalName(WeaponsCharacterInternalName),
            DisplayName = WeaponsCharacterInternalName,
            ReleaseDate = DateTime.MinValue,
            Rarity = -1,
            Regions = new List<IRegion>(),
            Keys = new[] { "weapon", "claymore", "sword", "polearm", "catalyst", "bow" },
            ImageUri = new Uri(Path.Combine(_assetsDirectory.FullName, "Images", "Characters",
                "Weapons.webp")),
            Element = Elements.AllElements.First(),
            Class = Classes.AllClasses.First(),
            IsMultiMod = true
        };
        character.DefaultCharacter = character.Clone();
        AddDefaultSkin(character);
        return character;
    }

    private void AddDefaultSkin(ICharacter character)
    {
        var defaultDisplayName = _localizer.GetLocalizedStringOrDefault("Common_Default", "Default");
        character.Skins.Add(new CharacterSkin(character)
        {
            InternalName = new InternalName("Default_" + character.InternalName),
            ModFilesName = "",
            DisplayName = defaultDisplayName,
            Rarity = character.Rarity,
            ReleaseDate = character.ReleaseDate,
            Character = character,
            IsDefault = true
        });
    }


    private async Task MapDisplayNames(string fileName, IEnumerable<INameable> nameables)
    {
        var filePath = Path.Combine(_languageOverrideDirectory!.FullName, fileName);

        if (!File.Exists(filePath))
        {
            _logger.Debug("File {FileName} not found at path: {FilePath}, no translation available", fileName,
                filePath);
            return;
        }

        var json = JsonSerializer.Deserialize<List<JsonOverride>>(await File.ReadAllTextAsync(filePath).ConfigureAwait(false),
            Serialization.GameAssetsJsonContext.Default.ListJsonOverride);

        if (json is null)
            return;

        Dictionary<string, int>? skinDisplayNameCounts = null;
        if (_options.CharacterSkinsAsCharacters)
        {
            skinDisplayNameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var parentOverride in json)
            {
                if (parentOverride.InGameSkins is null) continue;
                foreach (var skinOverride in parentOverride.InGameSkins)
                {
                    var trimmed = skinOverride.DisplayName?.Trim();
                    if (string.IsNullOrEmpty(trimmed)) continue;
                    skinDisplayNameCounts[trimmed] = skinDisplayNameCounts.TryGetValue(trimmed, out var count)
                        ? count + 1
                        : 1;
                }
            }
        }

        foreach (var nameable in nameables)
        {

            var jsonOverride = json.FirstOrDefault(x =>
                x.InternalName is not null &&
                nameable.InternalNameEquals(x.InternalName));
            string? parentDisplayName = null;
            var matchedFromSkinFallback = false;

            if (_options.CharacterSkinsAsCharacters && jsonOverride is null && nameable is ICharacter)
            {
                foreach (var parent in json)
                {
                    var matchedSkin = parent.InGameSkins?.FirstOrDefault(skin =>
                        skin.InternalName is not null && nameable.InternalNameEquals(skin.InternalName));
                    if (matchedSkin is not null)
                    {
                        jsonOverride = matchedSkin;
                        parentDisplayName = parent.DisplayName?.Trim();
                        matchedFromSkinFallback = true;
                        break;
                    }
                }
            }

            if (jsonOverride is null)
            {
                _logger.Debug("Nameable {NameableName} not found in {FilePath}", nameable.InternalName, filePath);
                continue;
            }

            if (!jsonOverride.DisplayName.IsNullOrEmpty())
            {
                var resolvedDisplayName = jsonOverride.DisplayName;
                var trimmedSkinName = resolvedDisplayName.Trim();
                if (matchedFromSkinFallback &&
                    skinDisplayNameCounts is not null &&
                    skinDisplayNameCounts.TryGetValue(trimmedSkinName, out var nameCount) &&
                    nameCount > 1 &&
                    !string.IsNullOrEmpty(parentDisplayName))
                {
                    resolvedDisplayName = $"{parentDisplayName} · {trimmedSkinName}";
                }

                nameable.DisplayName = resolvedDisplayName;
                nameable.DefaultCharacter?.DisplayName = resolvedDisplayName;
            }


            // if (nameable is IImageSupport imageSupportedValue && !jsonOverride.Image.IsNullOrEmpty())
            //     _logger.Warning("Image override is not implemented");

            if (nameable is ICategory category && !jsonOverride.DisplayNamePlural.IsNullOrEmpty())
            {
                category.DisplayNamePlural = jsonOverride.DisplayNamePlural;
            }

            if (nameable is not ICharacter character) continue;

            character.Skins.ForEach(skin =>
            {
                var skinOverride =
                    jsonOverride?.InGameSkins?.FirstOrDefault(x =>
                        x.InternalName is not null &&
                        skin.InternalNameEquals(x.InternalName));

                if (skinOverride is null)
                {
                    _logger.Debug("Skin {SkinName} not found in {FilePath}", skin.InternalName, filePath);
                    return;
                }

                if (skinOverride.DisplayName.IsNullOrEmpty()) return;

                skin.DisplayName = skinOverride.DisplayName;
                skin.DefaultCharacter?.DisplayName = skinOverride.DisplayName;

                if (skinOverride.Image.IsNullOrEmpty()) return;
                _logger.Warning("Image override is not implemented for character skins");
            });

            if (jsonOverride.RemoveExistingKeys is not null && jsonOverride.Keys is not null &&
                jsonOverride.Keys.Count != 0)
            {
                if (jsonOverride.RemoveExistingKeys.Value)
                {
                    character.Keys.Clear();
                }

                foreach (var jsonOverrideKey in jsonOverride.Keys)
                {
                    if (character.Keys.Contains(jsonOverrideKey)) continue;
                    character.Keys.Add(jsonOverrideKey);
                }
            }
        }
    }

    private async Task MapCustomOverrides(ICharacter character, JsonCharacterOverride @override)
    {
        if (!@override.DisplayName.IsNullOrEmpty())
            character.DisplayName = @override.DisplayName;

        if (@override.IsMultiMod is not null)
            character.IsMultiMod = @override.IsMultiMod.Value;

        if (@override.Keys is not null)
            character.Keys = @override.Keys.ToList();

        if (!@override.Image.IsNullOrEmpty())
        {
            // Used to save a full image path before, now only the filename is saved, need to check both cases

            var uri = Uri.TryCreate(@override.Image, UriKind.Absolute, out var urii) ? urii : null;

            if (uri is not null)
            {
                character.ImageUri = uri;
            }
            else
            {
                var imagePath = await _gameSettingsManager.GetCharacterImageOverrideAsync(character.InternalName).ConfigureAwait(false);
                character.ImageUri = imagePath;
            }
        }
    }

    private async void LanguageChangedHandler(object? sender, EventArgs args)
    {
        try
        {
            if (!_initialized)
                return;

            _logger.Debug("Language changed to {Language}", _localizer.CurrentLanguage.LanguageCode);

            _languageOverrideDirectory =
                new DirectoryInfo(Path.Combine(_assetsDirectory.FullName, "Languages",
                    _localizer.CurrentLanguage.LanguageCode));

            var langCode = _localizer.CurrentLanguage.LanguageCode;
            if (langCode.Equals("en-us", StringComparison.CurrentCultureIgnoreCase))
            {
                _languageOverrideDirectory = _assetsDirectory;
            }
            else
            {
                _languageOverrideDirectory = new DirectoryInfo(Path.Combine(_assetsDirectory.FullName, "Languages", langCode));
            }

            await MapDisplayNames("characters.json", _characters.ToEnumerable()).ConfigureAwait(false);
            await MapDisplayNames("npcs.json", _npcs.ToEnumerable()).ConfigureAwait(false);
            await MapDisplayNames("elements.json", Elements.AllElements).ConfigureAwait(false);
            await MapDisplayNames("weaponClasses.json", Classes.AllClasses).ConfigureAwait(false);
            await MapDisplayNames("regions.json", Regions.AllRegions).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Error handling language change.");
        }
    }

    private async Task<IModdableObject[]> BaseModdableObjectMapper(string jsonFileName, string imageFolder,
        ICategory category)
    {
        var jsonBaseModdableObjects = await SerializeAsync<JsonBaseModdableObject>(jsonFileName).ConfigureAwait(false);

        var list = new List<IModdableObject>();

        foreach (var jsonBaseModdableObject in jsonBaseModdableObjects)
        {
            var moddableObject = BaseModdableObject
                .FromJson(jsonBaseModdableObject, category, imageFolder);

            list.Add(moddableObject);
        }

        return list.ToArray();
    }

    private void CheckIfDuplicateInternalNameExists()
    {
        var allNameables = GetAllModdableObjects(GetOnly.Both);

        var duplicates = allNameables
            .GroupBy(x => x.InternalName)
            .Where(g => g.Count() > 1)
            .Select(y => y.Key)
            .ToList();

        if (duplicates.Any())
            throw new InvalidOperationException(
                $"Duplicate internal names found: {string.Join(", ", duplicates)}");
    }
}

public class Regions
{
    private readonly List<Region> _regions;
    public IReadOnlyCollection<IRegion> AllRegions => _regions;

    private Regions(List<Region> regions)
    {
        _regions = regions;
    }

    internal static Regions InitializeRegions(IEnumerable<JsonRegion> regions)
    {
        var regionsList = new List<Region>();
        foreach (var region in regions)
        {
            if (string.IsNullOrWhiteSpace(region.InternalName) ||
                string.IsNullOrWhiteSpace(region.DisplayName))
                throw new InvalidOperationException("Region has invalid data");

            regionsList.Add(new Region(region.InternalName, region.DisplayName));
        }

        return new Regions(regionsList);
    }

    internal void InitializeLanguageOverrides(IEnumerable<JsonRegion> regions)
    {
        foreach (var region in regions)
        {
            var regionToOverride = _regions.FirstOrDefault(x => x.InternalName == region.InternalName);
            if (regionToOverride == null)
            {
                Log.Debug("Region {RegionName} not found in regions list", region.InternalName);
                continue;
            }

            if (string.IsNullOrWhiteSpace(region.DisplayName))
            {
                Log.Warning("Region {RegionName} has invalid display name", region.InternalName);
                continue;
            }

            regionToOverride.DisplayName = region.DisplayName;
        }
    }
}

internal class Classes : BaseMapper<Class>
{
    public IReadOnlyList<IGameClass> AllClasses => Values;

    public Classes(string name) : base(name)
    {
        Values.Add(new Class()
        {
            DisplayName = "None",
            InternalName = new InternalName("None")
        });
    }
}

internal class Elements : BaseMapper<Element>
{
    public IReadOnlyList<IGameElement> AllElements => Values;

    public Elements(string name, string displayName) : base(name)
    {
        Values.Add(new Element()
        {
            DisplayName = displayName,
            InternalName = new InternalName("None")
        });
    }
}

internal abstract class BaseMapper<T> where T : class, INameable, new()
{
    public string Name { get; }
    protected readonly List<T> Values;

    protected BaseMapper(string name)
    {
        Values = new List<T>();
        Name = name;
    }

    internal void Initialize(IEnumerable<JsonBaseNameable> newValues, string assetsDirectory)
    {
        foreach (var value in newValues)
        {
            if (string.IsNullOrWhiteSpace(value.InternalName) ||
                string.IsNullOrWhiteSpace(value.DisplayName))
                throw new InvalidOperationException($"{Name} has invalid data");

            var newValue = new T()
            {
                DisplayName = value.DisplayName,
                InternalName = new InternalName(value.InternalName)
            };

            // check if T is of type IImageSupport
            if (newValue is IImageSupport imageSupport && value is JsonElement element &&
                !element.Image.IsNullOrEmpty())
            {
                var imageFolder = Path.Combine(assetsDirectory, "Images", Name);

                var imageUri = Uri.TryCreate(Path.Combine(imageFolder, element.Image), UriKind.Absolute,
                    out var uri)
                    ? uri
                    : null;

                if (imageUri is null)
                    Log.Warning("Image {Image} for {Name} {ElementName} is invalid", element.Image, Name,
                        newValue.DisplayName);

                if (!File.Exists(imageUri?.LocalPath ?? string.Empty))
                {
                    Log.Debug("Image {Image} for {Name} {ElementName} does not exist", element.Image, Name,
                        newValue.DisplayName);
                    return;
                }

                imageSupport.ImageUri = imageUri;
            }

            Values.Add(newValue);
        }
    }

    internal void InitializeLanguageOverrides(IEnumerable<JsonBaseNameable> overrideValues)
    {
        foreach (var value in overrideValues)
        {
            var regionToOverride = Values.FirstOrDefault(x => x.InternalName == value.InternalName);
            if (regionToOverride == null)
            {
                Log.Debug("Region {Name} not found in regions list", Name);
                continue;
            }

            if (string.IsNullOrWhiteSpace(value.DisplayName))
            {
                Log.Warning("Region {Name} has invalid display name", Name);
                continue;
            }

            regionToOverride.DisplayName = value.DisplayName;
        }
    }
}

internal sealed class Enableable<T> where T : IModdableObject
{
    public Enableable(T moddableObject, bool isEnabled = true)
    {
        ModdableObject = moddableObject;
        IsEnabled = isEnabled;
    }

    public bool IsEnabled { get; internal set; }
    public T ModdableObject { get; init; }

    public static implicit operator T(Enableable<T> enableable) => enableable.ModdableObject;

    public static implicit operator Enableable<T>(T moddableObject) => new(moddableObject);

    public override string ToString() => $"Enabled: {IsEnabled} | {ModdableObject.InternalName}";
}

internal sealed class EnableableList<T> : List<Enableable<T>> where T : IModdableObject
{
    public EnableableList(IEnumerable<Enableable<T>> enableables) : base(enableables)
    {
    }

    public EnableableList()
    {
    }

    public static implicit operator List<T>(EnableableList<T> enableableList) =>
        enableableList.Select(x => x.ModdableObject).ToList();

    public static implicit operator EnableableList<T>(List<T> moddableObjects) =>
        new(moddableObjects.Select(x => new Enableable<T>(x)));

    public IEnumerable<T> ToEnumerable() => this.Select(x => x.ModdableObject);

    public IEnumerable<T> WhereEnabled() => this.Where(x => x.IsEnabled).Select(x => x.ModdableObject);

    public IEnumerable<T> WhereDisabled() => this.Where(x => !x.IsEnabled).Select(x => x.ModdableObject);

    public IEnumerable<T> GetOfType(GetOnly type) => type switch
    {
        GetOnly.Enabled => WhereEnabled(),
        GetOnly.Disabled => WhereDisabled(),
        _ => ToEnumerable()
    };


    /// <inheritdoc cref="List{T}.Remove"/>
    public bool Remove(T moddableObject)
    {
        var enabledWrapper = this.FirstOrDefault(e => moddableObject.Equals(e.ModdableObject));

        if (enabledWrapper is null)
            return false;

        return base.Remove(enabledWrapper);
    }
}
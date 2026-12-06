using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkitWrapper;
using GIMI_ModManager.Core.Contracts.Entities;
using GIMI_ModManager.Core.Contracts.Services;
using GIMI_ModManager.Core.Entities.Mods.Helpers;
using GIMI_ModManager.Core.GamesService.Interfaces;
using GIMI_ModManager.Core.Helpers;
using GIMI_ModManager.Core.Services;
using GIMI_ModManager.Core.Services.GameBanana.Models;
using GIMI_ModManager.Core.Services.ModPresetService;
using GIMI_ModManager.Core.Services.ModPresetService.Models;
using GIMI_ModManager.WinUI.Contracts.Services;
using GIMI_ModManager.WinUI.Contracts.ViewModels;
using GIMI_ModManager.WinUI.Models.Settings;
using GIMI_ModManager.WinUI.Services;
using GIMI_ModManager.WinUI.Services.AppManagement;
using GIMI_ModManager.WinUI.Services.ModHandling;
using GIMI_ModManager.WinUI.Services.Notifications;
using Microsoft.UI.Dispatching;
using Serilog;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Win32;
using Windows.Win32.Media.Audio;
using static GIMI_ModManager.WinUI.ViewModels.CloseRequestedArgs;
using Constants = GIMI_ModManager.Core.Helpers.Constants;

namespace GIMI_ModManager.WinUI.ViewModels;

public partial class ModInstallerVM : ObservableRecipient, INavigationAware, IDisposable
{
    private readonly ILogger _logger;
    private readonly ImageHandlerService _imageHandlerService;
    private readonly NotificationManager _notificationManager;
    private readonly ModNotificationManager _modNotificationManager;
    private readonly IWindowManagerService _windowManagerService;
    private readonly ILocalSettingsService _localSettingsService;
    private readonly ISkinManagerService _skinManagerService;
    private readonly GameBananaService _gameBananaService;
    private readonly CharacterSkinService _characterSkinService;
    private readonly ModSettingsService _modSettingsService;
    private readonly Uri _placeholderImageUri;
    private readonly ModPresetService _modPresetService;
    private readonly ElevatorService _elevatorService;
    private readonly UserPreferencesService _userPreferencesService;
    private readonly ILanguageLocalizer _localizer;

    private ICharacterModList _characterModList = null!;
    private ICharacterSkin? _inGameSkin = null;
    private DispatcherQueue? _dispatcherQueue;
    private InstallOptions? _installOptions;


    private IAsyncRelayCommand? _addModDialogCommand;

    public IAsyncRelayCommand AddModDialogCommand
    {
        get => _addModDialogCommand ??= new AsyncRelayCommand(AddModAsync, canExecute: canAddMod);
        set => SetProperty(ref _addModDialogCommand, value);
    }

    public event EventHandler? DuplicateModDialog;
    public event EventHandler? InstallerFinished;
    public event EventHandler<CloseRequestedArgs>? CloseRequested;

    [ObservableProperty] private string _modCharacterName = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReRetrieveModInfoCommand))]
    private bool _isRetrievingModInfo;

    [ObservableProperty] private FileSystemItem? _lastSelectedShaderFixesFolder;

    private CancellationTokenSource _cts = new();
    private ModInstallation? _modInstallation;

    [ObservableProperty] private string _modFolderName = string.Empty;

    private ISkinMod? _duplicateMod;

    [ObservableProperty] private Uri? _duplicateModPath;

    [ObservableProperty] private string _duplicateModFolderName = string.Empty;
    [ObservableProperty] private string _duplicateModCustomName = string.Empty;

    [ObservableProperty] private Uri _modPreviewImagePath = App.GetService<ImageHandlerService>().PlaceholderImageUri;
    [ObservableProperty] private string _customName = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReRetrieveModInfoCommand))]
    private string _modUrl = string.Empty;

    [ObservableProperty] private string _author = string.Empty;
    [ObservableProperty] private string _description = string.Empty;

    [ObservableProperty] private ObservableCollection<RootFolder> _rootFolder = new();

    private string AddRenameText => _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/AddRenameText", "Rename and Add Mod");
    private string AddReplaceText => _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/AddReplaceText", "Overwrite Old Mod");
    [ObservableProperty] private string _primaryButtonText = string.Empty;

    [ObservableProperty] private bool _overwriteExistingMod;

    [ObservableProperty] private bool _canExecuteDialogCommand;

    [ObservableProperty] private bool _enableThisMod;
    [ObservableProperty] private string _enableModText = string.Empty;
    [ObservableProperty] private string _enableModToolTip = string.Empty;
    [ObservableProperty] private bool _alwaysOnTop;

    [ObservableProperty] private bool _replaceModToUpdateInPreset;
    [ObservableProperty] private bool _replaceDuplicateModInPreset;
    [ObservableProperty] private bool _autoSync3DMigotoConfig;
    [ObservableProperty] private bool _replaceOldMod = true;

    partial void OnReplaceOldModChanged(bool value)
    {
        if (value)
        {
            ReplaceModToUpdateInPreset = true;
        }
        OnPropertyChanged(nameof(AddButtonText));
        OnPropertyChanged(nameof(CanToggleReplaceModToUpdateInPreset));
    }

    public bool CanToggleReplaceModToUpdateInPreset => !ReplaceOldMod;
    public bool IsNotUpdatingMod => !IsUpdatingMod;

    public string AddButtonText
    {
        get
        {
            if (IsUpdatingMod)
            {
                return ReplaceOldMod
                    ? _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/UpdateModButtonText", "Update mod")
                    : _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/AddAsNewModButtonText", "Add as new mod");
            }

            return _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/AddModText", "Add mod");
        }
    }

    public string AddModHintText => IsUpdatingMod
        ? _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/UpdateModHintText", "Usually just pressing 'Update mod' works fine")
        : _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/AddModHintText", "Usually just pressing 'Add mod' works fine");

    public bool IsUpdatingMod => _installOptions?.ExistingModIdToUpdate is not null;
    private ISkinMod? _existingModToUpdate;

    public readonly string RootFolderIcon = "\uF89A";
    public readonly string ShaderFixesFolderIcon = "\uE710";
    public readonly string SelectedImageIcon = "\uE8B9";
    public readonly string SelectedMergeIniIcon = "\uE8A5";

    [ObservableProperty] private FileSystemItem? _lastSelectedRootFolder;

    [ObservableProperty] private FileSystemItem? _lastSelectedImageFile;

    [ObservableProperty] private string _imageSource = string.Empty;

    public ModInstallerVM(ILogger logger, ImageHandlerService imageHandlerService,
        NotificationManager notificationManager, IWindowManagerService windowManagerService,
        ModNotificationManager modNotificationManager, ILocalSettingsService localSettingsService,
        CharacterSkinService characterSkinService, ModSettingsService modSettingsService,
        ElevatorService elevatorService, UserPreferencesService userPreferencesService,
        GameBananaService gameBananaService, ModPresetService modPresetService, ISkinManagerService skinManagerService,
        ILanguageLocalizer localizer)
    {
        _logger = logger;
        _imageHandlerService = imageHandlerService;
        _placeholderImageUri = imageHandlerService.PlaceholderImageUri;
        _notificationManager = notificationManager;
        _windowManagerService = windowManagerService;
        _modNotificationManager = modNotificationManager;
        _localSettingsService = localSettingsService;
        _characterSkinService = characterSkinService;
        _modSettingsService = modSettingsService;
        _elevatorService = elevatorService;
        _userPreferencesService = userPreferencesService;
        _gameBananaService = gameBananaService;
        _modPresetService = modPresetService;
        _skinManagerService = skinManagerService;
        _localizer = localizer;
        _imageSource = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ImageSourceAuto", "Auto");
        _primaryButtonText = AddRenameText;
        PropertyChanged += OnPropertyChanged;
    }

    public async Task InitializeAsync(ICharacterModList characterModList, DirectoryInfo modToInstall,
        DispatcherQueue dispatcherQueue, ICharacterSkin? inGameSkin = null, InstallOptions? options = null)
    {
        _characterModList = characterModList;
        ModCharacterName = characterModList.Character.DisplayName;
        _modInstallation = ModInstallation.Start(modToInstall, _characterModList);
        _dispatcherQueue = dispatcherQueue;
        _dispatcherQueue?.TryEnqueue(() => AddModCommand.NotifyCanExecuteChanged());
        _installOptions = options;
        _inGameSkin = inGameSkin;
        OnPropertyChanged(nameof(IsUpdatingMod));
        OnPropertyChanged(nameof(IsNotUpdatingMod));
        OnPropertyChanged(nameof(CanToggleReplaceModToUpdateInPreset));
        OnPropertyChanged(nameof(AddModHintText));
        OnPropertyChanged(nameof(AddButtonText));

        RootFolder.Clear();
        RootFolder.Add(new RootFolder(modToInstall));

        var installerSettings = await _localSettingsService
            .ReadOrCreateSettingAsync<ModInstallerSettings>(ModInstallerSettings.Key);


        var isMultiMod = _characterModList.Character.IsMultiMod;
        EnableThisMod = installerSettings.EnableModOnInstall;
        if (isMultiMod)
        {
            EnableModText = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/EnableModText", "Enable this mod?");
            EnableModToolTip = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/EnableModCheckBox", "This will enable this mod upon installation.");
        }
        else
        {
            EnableModText = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/EnableOnlyText", "Enable this mod and disable the others?");
            EnableModToolTip = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/EnableOnlyCheckBox", "This will enable this mod and disable the character's other mods.");
        }
        AlwaysOnTop = installerSettings.ModInstallerWindowOnTop;

        var modPresetSetting = await _localSettingsService.ReadOrCreateSettingAsync<ModPresetSettings>(ModPresetSettings.Key);
        AutoSync3DMigotoConfig = modPresetSetting.AutoSyncMods & _elevatorService.ElevatorStatus == ElevatorStatus.Running;

        await Task.Run(async () =>
        {
            _existingModToUpdate = _installOptions?.ExistingModIdToUpdate is not null
                ? _skinManagerService.GetModById(_installOptions.ExistingModIdToUpdate.Value)
                : null;

            var modDir = _modInstallation.AutoSetModRootFolder();
            if (modDir is not null)
            {
                var fileSystemItem = RootFolder.First().GetByPath(modDir.FullName);
                if (fileSystemItem is not null)
                {
                    _ = dispatcherQueue.EnqueueAsync(async () =>
                    {
                        await SetRootFolderAsync(fileSystemItem);
                        if (LastSelectedRootFolder is not null)
                        {
                            LastSelectedRootFolder.IsExpanded = true;
                            LastSelectedRootFolder.IsSelected = true;
                        }
                    });
                }
                else if (string.Equals(modDir.FullName, RootFolder.First().Path, StringComparison.OrdinalIgnoreCase))
                {
                    _ = dispatcherQueue.EnqueueAsync(async () =>
                    {
                        var rootItem = new FileSystemItem(modDir, 6);
                        await SetRootFolderAsync(rootItem);
                    });
                }
            }

            var shaderFixesDir = _modInstallation.AutoSetShaderFixesFolder();
            if (shaderFixesDir is not null)
            {
                var fileSystemItem = RootFolder.First().GetByPath(shaderFixesDir.FullName);
                if (fileSystemItem is not null)
                    dispatcherQueue.TryEnqueue(() => { SetShaderFixesFolder(fileSystemItem); });
            }


            if (_existingModToUpdate is { } oldModToUpdate)
            {
                dispatcherQueue.TryEnqueue(() =>
                {
                    EnableThisMod = _characterModList.IsModEnabled(oldModToUpdate);
                    ReplaceOldMod = true;
                    ReplaceModToUpdateInPreset = true;
                    OnPropertyChanged(nameof(AddButtonText));
                    OnPropertyChanged(nameof(AddModHintText));
                    OnPropertyChanged(nameof(CanToggleReplaceModToUpdateInPreset));
                    OnPropertyChanged(nameof(IsNotUpdatingMod));
                });

                var oldModSettings = await oldModToUpdate.Settings.TryReadSettingsAsync(true).ConfigureAwait(false);

                if (oldModSettings is not null)
                {
                    var oldImage = oldModSettings.ImagePath;
                    StorageFile? imageFile;
                    try
                    {
                        imageFile = await _imageHandlerService.CopyImageToTmpFolder(oldImage).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        _logger.Error(e, "Failed to copy image from old mod");
                        imageFile = null;
                    }

                    dispatcherQueue.TryEnqueue(() =>
                    {
                        if (imageFile is not null)
                        {
                            ClearModPreviewImage();
                            ModPreviewImagePath = new Uri(imageFile.Path);
                            ImageSource = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ImageSourceExistingMod", "Image from existing mod");
                        }

                        CustomName = oldModSettings.CustomName ?? string.Empty;
                        Author = oldModSettings.Author ?? string.Empty;
                        Description = oldModSettings.Description ?? string.Empty;
                        ModUrl = oldModSettings.ModUrl?.ToString() ?? string.Empty;
                    });
                    return;
                }
            }

            if (options?.ModUrl is not null)
            {
                await dispatcherQueue.EnqueueAsync(async () =>
                {
                    ModUrl = options.ModUrl.ToString();
                    await GetModInfo(ModUrl, skipLocalImageFallback: true);
                });
            }

            if (ModPreviewImagePath == _placeholderImageUri)
            {
                var autoFoundImages = SkinModHelpers.DetectModPreviewImages(_modInstallation.ModFolder.FullName);

                if (autoFoundImages.Any())
                    dispatcherQueue.TryEnqueue(() =>
                    {
                        if (ModPreviewImagePath == _placeholderImageUri)
                        {
                            ModPreviewImagePath = autoFoundImages.First();
                            var fileSystemItem = RootFolder.FirstOrDefault()
                                ?.GetByPath(autoFoundImages.FirstOrDefault()?.LocalPath ?? "");
                            SetModPreviewImage(fileSystemItem);
                            ImageSource = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ImageSourceLocalFound", "Local image found in new mod");
                        }
                    });
            }
        }).ConfigureAwait(false);
    }

    private async void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ModUrl))
        {
            if (!CustomName.IsNullOrEmpty() && !Author.IsNullOrEmpty() && ModPreviewImagePath != _placeholderImageUri)
                return;
            await GetModInfo(ModUrl, skipLocalImageFallback: true);
        }
        else if (e.PropertyName == nameof(OverwriteExistingMod))
        {
            OnOverwriteExistingModChanged();
        }
        else if (e.PropertyName is nameof(ModFolderName) or
                 nameof(DuplicateModFolderName) or
                 nameof(CustomName) or
                 nameof(DuplicateModCustomName))
        {
            if (!OverwriteExistingMod)
                CanExecuteDialogCommand = canAddModAndRename();
            else
                CanExecuteDialogCommand = true;
        }
    }

    public void OnNavigatedTo(object parameter)
    {
    }

    public void OnNavigatedFrom()
    {
        _modInstallation?.Dispose();
    }


    private void SuccessfulInstall(ISkinMod newMod)
    {
        var modName = newMod.GetDisplayName();

        InstallerFinished?.Invoke(this, EventArgs.Empty);
        _logger.Debug("Mod {newModPath} was added to {modListPath}", newMod.FullPath,
            _characterModList.AbsModsFolderPath);
        _notificationManager.ShowNotification(
            string.Format(_localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ModInstalledTitle", "Mod '{0}' installed"), modName),
            string.Format(_localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ModInstalledMessage", "Mod '{0}' ({1}), was successfully added to {2} mod list"), modName, newMod.Name, _characterModList.Character.DisplayName),
            TimeSpan.FromSeconds(5));

        if (EnableThisMod)
        {
            if (_characterModList.Character.IsMultiMod)
                Task.Run(() => EnableModAsync(newMod));
            else
                Task.Run(() => EnableOnlyMod(newMod));
        }
        else
        {
            Task.Run(() =>
            {
                if (_characterModList.Mods.Count == 0) return;

                // False if all the mods are disabled or there are no mods other than the new one
                var anyEnabled = _characterModList.Mods
                    .Where(entry => entry.Mod.Id != newMod.Id)
                    .Any(entry => entry.IsEnabled);

                if (anyEnabled)
                    DisableMod(newMod);
            });
        }

        _dispatcherQueue?.TryEnqueue(() =>
        {
            CloseRequested?.Invoke(this, new CloseRequestedArgs(CloseReasons.Success));
        });

        App.MainWindow.DispatcherQueue.EnqueueAsync(() =>
            _modNotificationManager.AddModNotification(new ModNotification()
            {
                ModId = newMod.Id,
                CharacterInternalName = _characterModList.Character.InternalName,
                ModCustomName = newMod.Settings.TryGetSettings(out var settings)
                    ? settings.CustomName ?? newMod.Name
                    : newMod.Name,
                ModFolderName = newMod.Name,
                ShowOnOverview = true,
                AttentionType = AttentionType.Added,
                Message = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ModAddedSuccess", "Mod added successfully")
            }));
    }


    private bool _canSetRootFolder(object? fileSystemObject)
    {
        if (fileSystemObject is not FileSystemItem fileSystemItem || _modInstallation is null)
            return false;

        if (!fileSystemItem.IsFolder)
            return false;

        if (fileSystemItem.Path == LastSelectedRootFolder?.Path ||
            fileSystemItem.Path == LastSelectedShaderFixesFolder?.Path)
            return false;

        return true;
    }

    [RelayCommand(CanExecute = nameof(_canSetRootFolder))]
    private async Task SetRootFolderAsync(object? fileSystemObject)
    {
        if (fileSystemObject is not FileSystemItem fileSystemItem || _modInstallation is null)
            return;

        if (!fileSystemItem.IsFolder)
            return;

        if (LastSelectedRootFolder is not null)
            LastSelectedRootFolder.RightIcon = null;


        _modInstallation.SetRootModFolder(new DirectoryInfo(fileSystemItem.Path));
        var modSettings = await _modInstallation.TryReadModSettingsAsync();

        if (modSettings is not null)
        {
            if (CustomName.IsNullOrEmpty())
                CustomName = modSettings.CustomName ?? string.Empty;
            if (Author.IsNullOrEmpty())
                Author = modSettings.Author ?? string.Empty;
            if (Description.IsNullOrEmpty())
                Description = modSettings.Description ?? string.Empty;
            if (ModUrl.IsNullOrEmpty())
                ModUrl = modSettings.ModUrl?.ToString() ?? string.Empty;
        }

        fileSystemItem.RightIcon = RootFolderIcon;
        LastSelectedRootFolder = fileSystemItem;
        AddModCommand.NotifyCanExecuteChanged();
    }


    private bool _canSetShaderFixesFolder(object? fileSystemObject)
    {
        //TODO: Enable later
        return false;
    }

    [RelayCommand(CanExecute = nameof(_canSetShaderFixesFolder))]
    private void SetShaderFixesFolder(object? fileSystemObject)
    {
        //TODO: Enable later
    }

    private bool _canSetModPreviewImage(object? fileSystemObject)
    {
        if (fileSystemObject is not FileSystemItem fileSystemItem || _modInstallation is null || !fileSystemItem.IsFile)
            return false;

        if (!Constants.SupportedImageExtensions.Contains(Path.GetExtension(fileSystemItem.Name)))
            return false;

        if (fileSystemItem.Path == LastSelectedImageFile?.Path)
            return false;

        return true;
    }

    [RelayCommand(CanExecute = nameof(_canSetModPreviewImage))]
    private void SetModPreviewImage(object? fileSystemObject)
    {
        if (fileSystemObject is not FileSystemItem fileSystemItem || _modInstallation is null || !fileSystemItem.IsFile)
            return;

        if (!Constants.SupportedImageExtensions.Contains(Path.GetExtension(fileSystemItem.Name)))
            return;

        ModPreviewImagePath = new Uri(fileSystemItem.Path);
        fileSystemItem.RightIcon = SelectedImageIcon;
        if (LastSelectedImageFile is not null)
        {
            LastSelectedImageFile.RightIcon = null;
        }

        LastSelectedImageFile = fileSystemItem;
        ImageSource = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ImageSourceLocalSelected", "Local image selected from new mod");
    }

    [RelayCommand]
    private void ClearModPreviewImage()
    {
        ModPreviewImagePath = _placeholderImageUri;
        if (LastSelectedImageFile is not null)
        {
            LastSelectedImageFile.RightIcon = null;
            LastSelectedImageFile = null;
        }

        ImageSource = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ImageSourceManual", "Manual");
    }

    private bool _canCopyImage()
    {
        return ModPreviewImagePath != _placeholderImageUri &&
               File.Exists(ModPreviewImagePath.LocalPath);
    }

    [RelayCommand(CanExecute = nameof(_canCopyImage))]
    private async Task CopyImageAsync()
    {
        await ImageHandlerService
            .CopyImageToClipboardAsync(await StorageFile.GetFileFromPathAsync(ModPreviewImagePath.LocalPath))
            .ConfigureAwait(false);
    }


    private bool _canPasteModImage()
    {
        var package = Clipboard.GetContent();

        if (package is null)
            return false;

        if (package.Contains(StandardDataFormats.Bitmap))
            return true;

        if (!package.Contains(StandardDataFormats.StorageItems))
            return false;

        return true;
    }

    [RelayCommand(CanExecute = nameof(_canPasteModImage))]
    private async Task PasteModImageAsync()
    {
        Uri? imageUri;
        try
        {
            imageUri = await _imageHandlerService.GetImageFromClipboardAsync();
            ImageSource = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ImageSourceManual", "Manual");
        }
        catch (Exception e)
        {
            _logger.Error(e, "Failed retrieve image from clipboard");
            _notificationManager.ShowNotification("Failed retrieve image from clipboard", e.Message,
                TimeSpan.FromSeconds(5));
            return;
        }

        if (imageUri is not null)
        {
            ModPreviewImagePath = imageUri;
            if (LastSelectedImageFile is not null)
            {
                LastSelectedImageFile.RightIcon = null;
                LastSelectedImageFile = null;
            }
        }
    }

    [RelayCommand]
    private async Task PickImageAsync()
    {
        var window = _windowManagerService.GetWindow(_characterModList);

        var imageUri = await _imageHandlerService.PickImageAsync(window: window);
        if (imageUri is null || !File.Exists(imageUri.Path)) return;


        ModPreviewImagePath = new Uri(imageUri.Path);
        ImageSource = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ImageSourceManual", "Manual");
        if (LastSelectedImageFile is not null)
        {
            LastSelectedImageFile.RightIcon = null;
            LastSelectedImageFile = null;
        }
    }


    [MemberNotNullWhen(true, nameof(_modInstallation))]
    private bool canAddMod()
    {
        if (_modInstallation is null)
            return false;

        return true;
    }

    [RelayCommand(CanExecute = nameof(canAddMod))]
    private async Task AddModAsync()
    {
        if (!canAddMod())
            return;

        var skinModDupe = _modInstallation.AnyDuplicateName();

        if (IsUpdatingMod && ReplaceOldMod && _existingModToUpdate is not null)
        {
            if (skinModDupe is not null && skinModDupe.Id != _existingModToUpdate.Id)
            {
                ShowDuplicateModDialog(skinModDupe);
                return;
            }

            try
            {
                var modOptions = GetModOptions();
                var skinMod = await Task.Run(() => _modInstallation.AddAndReplaceAsync(_existingModToUpdate, modOptions));

                await Task.Run(() => HandleModPresetsAsync(skinMod));

                SuccessfulInstall(skinMod);
            }
            catch (Exception e)
            {
                _logger.Error(e, "Failed to add mod");
                ErrorOccurred(e);
            }
            finally
            {
                Finally();
            }

            return;
        }

        if (skinModDupe is not null)
        {
            ShowDuplicateModDialog(skinModDupe);
            return;
        }

        try
        {
            var skinMod = await Task.Run(() => _modInstallation.AddModAsync(GetModOptions()));

            await Task.Run(() => HandleModPresetsAsync(skinMod));

            SuccessfulInstall(skinMod);
        }
        catch (Exception e)
        {
            _logger.Error(e, "Failed to add mod");
            ErrorOccurred(e);
        }
        finally
        {
            Finally();
        }
    }

    private async Task AddModAndReplaceAsync()
    {
        if (_modInstallation is null)
            return;

        if (_duplicateMod is null)
            return;

        try
        {
            var modOptions = GetModOptions(ModFolderName);
            var skinMod = await Task.Run(() => _modInstallation.AddAndReplaceAsync(_duplicateMod, modOptions));

            await Task.Run(() => HandleModPresetsAsync(skinMod));
            SuccessfulInstall(skinMod);
        }
        catch (Exception e)
        {
            _logger.Error(e, "Failed to add mod");
            ErrorOccurred(e);
        }
        finally
        {
            Finally();
        }
    }

    private async Task HandleModPresetsAsync(ISkinMod newMod)
    {
        if (ReplaceDuplicateModInPreset && ReplaceModToUpdateInPreset)
            return;

        if (!ReplaceDuplicateModInPreset && !ReplaceModToUpdateInPreset)
            return;

        ISkinMod? oldMod = null;

        if (ReplaceDuplicateModInPreset)
        {
            oldMod = _duplicateMod;
        }
        else if (ReplaceModToUpdateInPreset && _installOptions?.ExistingModIdToUpdate != null && _existingModToUpdate?.Id == _installOptions.ExistingModIdToUpdate.Value)
        {
            oldMod = _existingModToUpdate;
        }

        try
        {
            if (oldMod is not null)
                await ReplaceModInPresetAsync(newMod, oldMod).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _logger.Error(e, "An uncaught exception occurred while updating mod entries in presets");
            return;
        }
    }

    private async Task ReplaceModInPresetAsync(ISkinMod newMod, ISkinMod oldMod)
    {
        // oldMod may have been deleted by now
        // new and old mod may also have been renamed

        var readOnlyPresets = new List<ModPreset>();

        ModPreset[] presets;
        try
        {
            presets = _modPresetService.GetPresets()
                .Where(p => p.Mods.Any(m => m.ModId == oldMod.Id))
                .Where(p =>
                {
                    var isReadOnly = p.IsReadOnly;

                    if (isReadOnly)
                        readOnlyPresets.Add(p);

                    return !isReadOnly;
                }).ToArray();
        }
        catch (Exception e)
        {
            _logger.Error(e, "Failed to get presets");

            _notificationManager.ShowNotification(
                _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/GetPresetFailedTitle", "Failed to get presets"), e.Message,
                TimeSpan.FromSeconds(5));

            return;
        }

        var presetsUpdated = new List<ModPreset>();
        foreach (var modPreset in presets)
        {
            try
            {
                var oldModEntry = modPreset.Mods.FirstOrDefault(m => m.ModId == oldMod.Id);
                if (oldModEntry is null)
                    continue;

                var modPreferences = oldMod.Settings.TryGetSettings(out var cachedModSettings)
                    ? cachedModSettings.Preferences
                    : null;

                await _modPresetService.ReplaceModEntryAsync(modPreset.Name, newMod.Id, oldMod.Id, modPreferences);
                presetsUpdated.Add(modPreset);
            }
            catch (Exception e)
            {
                _logger.Error(e, "Failed to update preset {presetName}", modPreset.Name);

                _notificationManager.ShowNotification(
                    string.Format(_localizer.GetLocalizedStringOrDefault("/ModInstallerPage/UpdatePresetFailedTitle", "Failed to update preset {0}"), modPreset.Name),
                    e.Message, TimeSpan.FromSeconds(5));
                return;
            }
        }

        var readOnlyPresetsWithMod = readOnlyPresets
            .Where(preset => preset.Mods.Any(mod => mod.ModId == oldMod.Id))
            .ToArray();

        // Mod is not in any presets
        if (readOnlyPresetsWithMod.Length == 0 && presetsUpdated.Count == 0)
            return;

        var readOnlyPresetsMessage = readOnlyPresetsWithMod.Length == 0
            ? ""
            : _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/PresetsReadOnlyNotUpdated", "The following presets were not updated because they are read-only: ") +
              string.Join(", ", readOnlyPresets.Select(p => p.Name));

        TimeSpan? notificationDuration = readOnlyPresetsMessage.Any() ? null : TimeSpan.FromSeconds(6);

        var presetsUpdatedMessage = presetsUpdated.Count == 0
            ? ""
            : _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ModUpdatedInPresets", "Mod has been updated in the following presets: ") +
              string.Join(", ", presets.Select(p => p.Name)) + "\n" +
              readOnlyPresetsMessage;

        var notification = new SimpleNotification(
            title: presetsUpdated.Count == 0
                ? _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ModNotUpdatedAnyPreset", "Mod did not update any presets")
                : _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ModUpdatedToPresets", "Mod updated to presets"),
            message: presetsUpdatedMessage,
            notificationDuration);

        _notificationManager.ShowNotification(notification);
    }

    [MemberNotNullWhen(true, nameof(_modInstallation), nameof(_duplicateMod))]
    private bool canAddModAndRename()
    {
        if (_modInstallation is null)
            return false;

        if (ModFolderName.IsNullOrEmpty() || DuplicateModFolderName.IsNullOrEmpty())
            return false;

        if (ModFolderName.Equals(DuplicateModFolderName, StringComparison.OrdinalIgnoreCase))
            return false;

        if (_duplicateMod is null)
            return false;


        if (!ModFolderHelpers.FolderNameEquals(DuplicateModFolderName, _duplicateMod.Name))
            foreach (var skinEntry in _characterModList.Mods)
            {
                if (ModFolderHelpers.FolderNameEquals(skinEntry.Mod.Name, DuplicateModFolderName))
                    return false;
            }

        if (!ModFolderHelpers.FolderNameEquals(ModFolderName, _modInstallation.ModFolder.Name))
            foreach (var skinEntry in _characterModList.Mods)
            {
                if (ModFolderHelpers.FolderNameEquals(skinEntry.Mod.Name, ModFolderName))
                    return false;
            }


        return true;
    }

    private void ShowDuplicateModDialog(ISkinMod skinModDupe)
    {
        _duplicateMod = skinModDupe;
        DuplicateModFolderName = ModFolderHelpers.GetFolderNameWithoutDisabledPrefix(skinModDupe.Name);
        DuplicateModPath = new Uri(skinModDupe.FullPath);
        OverwriteExistingMod = false;
        skinModDupe.Settings.TryGetSettings(out var skinSettings);

        DuplicateModCustomName = skinSettings is not null && !skinSettings.CustomName.IsNullOrEmpty()
            ? skinSettings.CustomName
            : string.Empty;

        ModFolderName = _modInstallation!.ModFolder.Name;

        AddModDialogCommand = new AsyncRelayCommand(AddModAndRenameAsync, canExecute: canAddModAndRename);
        DuplicateModDialog?.Invoke(this, EventArgs.Empty);
    }

    private async Task AddModAndRenameAsync()
    {
        if (!canAddModAndRename())
            return;
        try
        {
            var modOptions = GetModOptions(ModFolderName);
            var modToReplace = IsUpdatingMod && ReplaceOldMod && _existingModToUpdate is not null &&
                               _existingModToUpdate.Id != _duplicateMod.Id
                ? _existingModToUpdate
                : null;
            var skinMod = await Task.Run(() => _modInstallation.RenameAndAddAsync(modOptions,
                _duplicateMod, DuplicateModFolderName, DuplicateModCustomName, modToReplace));

            await Task.Run(() => HandleModPresetsAsync(skinMod));
            SuccessfulInstall(skinMod);
        }
        catch (Exception e)
        {
            _logger.Error(e, "Failed to add mod");
            ErrorOccurred(e);
        }
        finally
        {
            Finally();
        }
    }


    private bool _canRetrieveModInfo()
    {
        return !IsRetrievingModInfo && !ModUrl.IsNullOrEmpty() &&
               Uri.TryCreate(ModUrl, UriKind.Absolute, out var modPageUrl) &&
               (modPageUrl.Scheme == Uri.UriSchemeHttps &&
                modPageUrl.Host.Equals("gamebanana.com", StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand(CanExecute = nameof(_canRetrieveModInfo))]
    private async Task ReRetrieveModInfo()
    {
        await GetModInfo(ModUrl, overrideCurrent: true).ConfigureAwait(false);
    }


    private readonly Dictionary<Uri, ModPageInfo> _modPageDataCache = new();

    private async Task GetModInfo(string url, bool overrideCurrent = false, bool skipLocalImageFallback = false)
    {
        if (url.IsNullOrEmpty() || IsRetrievingModInfo)
            return;

        var isValidUrl = Uri.TryCreate(url, UriKind.Absolute, out var modPageUrl) &&
                         (modPageUrl.Scheme == Uri.UriSchemeHttps &&
                          modPageUrl.Host.Equals("gamebanana.com", StringComparison.OrdinalIgnoreCase));

        if (!isValidUrl || modPageUrl is null)
            return;

        IsRetrievingModInfo = true;
        var ct = _cts.Token;
        try
        {
            if (!_modPageDataCache.TryGetValue(modPageUrl, out var modInfo))
            {
                modInfo = await Task.Run(() => _gameBananaService.GetModInfoAsync(modPageUrl, ct), ct);

                _modPageDataCache.Add(modPageUrl, modInfo);
            }

            if ((overrideCurrent || CustomName.IsNullOrEmpty()) && !modInfo.ModName.IsNullOrEmpty())
                CustomName = modInfo.ModName;

            if ((overrideCurrent || Author.IsNullOrEmpty()) && !modInfo.AuthorName.IsNullOrEmpty())
                Author = modInfo.AuthorName;

            if (ModPreviewImagePath == _placeholderImageUri || overrideCurrent || skipLocalImageFallback)
            {
                var newImageUrl = modInfo.PreviewImages?.FirstOrDefault()?.Original;

                try
                {
                    if (newImageUrl is not null)
                    {
                        var newImage = await Task.Run(() => _imageHandlerService.DownloadImageAsync(newImageUrl, ct),
                            ct);
                        ModPreviewImagePath = new Uri(newImage.Path);
                        ImageSource = _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ImageSourceGB", "GB mod thumbnail");
                        if (LastSelectedImageFile is not null)
                        {
                            LastSelectedImageFile.RightIcon = null;
                            LastSelectedImageFile = null;
                        }
                    }
                }
                catch (Exception e)
                {
                    _logger.Error(e, "Failed to download image");
                    _notificationManager.ShowNotification("Failed to download image from modUrl", e.Message,
                        TimeSpan.FromSeconds(5));
                }
            }
        }
        catch (Exception e)
        {
            _logger.Error(e, "Failed to retrieve mod info");
        }
        finally
        {
            IsRetrievingModInfo = false;
        }
    }

    private void OnOverwriteExistingModChanged()
    {
        if (OverwriteExistingMod)
        {
            PrimaryButtonText = AddReplaceText;
            AddModDialogCommand = new AsyncRelayCommand(AddModAndReplaceAsync);
            CanExecuteDialogCommand = true;
        }
        else
        {
            PrimaryButtonText = AddRenameText;
            AddModDialogCommand = new AsyncRelayCommand(AddModAndRenameAsync, canExecute: canAddModAndRename);
            CanExecuteDialogCommand = canAddModAndRename();
        }
    }

    private AddModOptions GetModOptions(string? newModFolderName = null)
    {
        return new AddModOptions
        {
            NewModFolderName = newModFolderName,
            ModName = CustomName,
            ModUrl = ModUrl,
            Author = Author,
            Description = Description,
            CharacterSkinOverride = _inGameSkin?.InternalName ?? "default_" + _characterModList.Character.InternalName,
            ModImage = ModPreviewImagePath == _placeholderImageUri ? null : ModPreviewImagePath
        };
    }

    public void Dispose()
    {
        _modInstallation?.Dispose();
        _modInstallation = null;
        if (_cts.IsCancellationRequested) return;
        _cts.Cancel();
        _cts.Dispose();
    }

    private void ErrorOccurred(Exception e)
    {
        InstallerFinished?.Invoke(this, EventArgs.Empty);

        PInvoke.PlaySound("SystemAsterisk", null,
            SND_FLAGS.SND_ASYNC | SND_FLAGS.SND_ALIAS | SND_FLAGS.SND_NODEFAULT);

        _notificationManager.ShowNotification(
            _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ErrorOccurredTitle", "An error occurred"),
            _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/ErrorOccurredMessage", "An error occurred while adding the mod. Please check the logs for more details."),
            TimeSpan.FromSeconds(10));

        _dispatcherQueue?.TryEnqueue(() =>
        {
            CloseRequested?.Invoke(this, new CloseRequestedArgs(CloseReasons.Error, e));
        });
    }


    [RelayCommand]
    private async Task EnableOnlyToggleAsync()
    {
        EnableThisMod = !EnableThisMod;

        var settings = await _localSettingsService
            .ReadOrCreateSettingAsync<ModInstallerSettings>(ModInstallerSettings.Key)
            .ConfigureAwait(false);
        settings.EnableModOnInstall = EnableThisMod;
        await _localSettingsService.SaveSettingAsync(ModInstallerSettings.Key, settings)
            .ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task ToggleAlwaysOnTopAsync()
    {
        var settings = await _localSettingsService
            .ReadOrCreateSettingAsync<ModInstallerSettings>(ModInstallerSettings.Key)
            .ConfigureAwait(false);
        settings.ModInstallerWindowOnTop = AlwaysOnTop;
        await _localSettingsService.SaveSettingAsync(ModInstallerSettings.Key, settings)
            .ConfigureAwait(false);

        var window = _windowManagerService.GetWindow(_characterModList);

        _dispatcherQueue?.TryEnqueue(() => window?.SetIsAlwaysOnTop(AlwaysOnTop));
    }

    private async Task EnableOnlyMod(ISkinMod installedMod)
    {
        var modsToSync = new List<Guid>();

        if (_characterModList.Character is ICharacter { Skins.Count: <= 1 } ||
            _characterModList.Character is not ICharacter character)
        {
            var enabledMods = _characterModList.Mods
                .Where(mod => mod.IsEnabled && mod.Mod.Id != installedMod.Id)
                .ToArray();

            foreach (var mod in enabledMods)
            {
                DisableMod(mod.Mod);
                modsToSync.Add(mod.Mod.Id);
            }

            EnableMod(installedMod);

            _logger.Debug("Disabled {disabledMods} and enabled {enabledMod}",
                string.Join(',', enabledMods.Select(mod => mod.Mod.Name)),
                installedMod.Name);
        }
        else
        {
            var detectedSkin = await _characterSkinService.GetFirstSkinForModAsync(installedMod, character);

            if (_inGameSkin is null)
            {
                if (detectedSkin is not null)
                {
                    _inGameSkin = detectedSkin;
                }
                else
                {
                    _notificationManager.QueueNotification(
                        _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/CannotDetermineSkinTitle", "Cannot determine skin for new mod"),
                        _localizer.GetLocalizedStringOrDefault("/ModInstallerPage/CannotDetermineSkinMessage", "JASM cannot determine the in-game skin for this mod, therefore cannot determine which mods need to be disabled."));
                    return;
                }
            }

            var disabledModsNames = new List<string>();

            await foreach (var skinMod in _characterSkinService.GetModsForSkinAsync(_inGameSkin))
            {
                if (skinMod.Id == installedMod.Id)
                    continue;

                if (_characterModList.IsModEnabled(skinMod))
                {
                    _characterModList.DisableMod(skinMod.Id);
                    modsToSync.Add(skinMod.Id);
                    disabledModsNames.Add(skinMod.Name);
                }
            }

            if (detectedSkin is not null && !detectedSkin.InternalNameEquals(_inGameSkin.InternalName))
            {
                await _modSettingsService.SetCharacterSkinOverrideLegacy(installedMod.Id, _inGameSkin.InternalName);
            }

            EnableMod(installedMod);

            _logger.Debug("Disabled {disabledMods} and enabled {enabledMod}, also set skin override for mod to {SkinName}",
                string.Join(',', disabledModsNames),
                installedMod.Name, _inGameSkin.InternalName.Id);
        }


        if (AutoSync3DMigotoConfig)
        {
            try
            {
                await Task.Delay(500);
                await _elevatorService.RefreshGenshinMods();

                if (modsToSync.Count > 0)
                {
                    await Task.Delay(50);
                    await Parallel.ForEachAsync(modsToSync, async (modId, ct) =>
                    {
                        try
                        {
                            await _userPreferencesService.SyncPreferencesToModLocalFilesAsync(modId);
                        }
                        catch (Exception ex)
                        {
                            _logger.Error(ex, "Failed to sync preferences for mod ID {ModId}", modId);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Error during AutoSync sequence");
            }
        }
    }

    [RelayCommand]
    private void ToggleReplaceDuplicateModInPreset()
    {
        ReplaceDuplicateModInPreset = !ReplaceDuplicateModInPreset;
        ReplaceModToUpdateInPreset = false;
    }

    [RelayCommand]
    private void ToggleReplaceModToUpdateInPreset()
    {
        if (ReplaceOldMod)
        {
            ReplaceModToUpdateInPreset = true;
            return;
        }

        ReplaceModToUpdateInPreset = !ReplaceModToUpdateInPreset;
        ReplaceDuplicateModInPreset = false;
    }


    private void DisableMod(ISkinMod mod)
    {
        if (_characterModList.IsModEnabled(mod))
            _characterModList.DisableMod(mod.Id);
    }

    private async Task EnableModAsync(ISkinMod installedMod)
    {
        EnableMod(installedMod);
        _logger.Debug("Enabled {enabledMod} for multi-mod category {character}",
            installedMod.Name, _characterModList.Character.DisplayName);

        if (AutoSync3DMigotoConfig)
        {
            try
            {
                await Task.Delay(500);
                await _elevatorService.RefreshGenshinMods();

            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Failed to refresh mods for 3DMigoto: {message}", ex.Message);
            }
        }
    }

    private void EnableMod(ISkinMod mod)
    {
        if (!_characterModList.IsModEnabled(mod))
            _characterModList.EnableMod(mod.Id);
    }

    private void Finally()
    {
        _windowManagerService.MainWindow.DispatcherQueue.TryEnqueue(() =>
        {
            _windowManagerService.MainWindow.BringToFront();
        });
    }
}

public class CloseRequestedArgs : EventArgs
{
    public CloseReasons CloseReason { get; }
    public Exception? Exception { get; }

    public CloseRequestedArgs(CloseReasons closeReason, Exception? exception = null)
    {
        CloseReason = closeReason;
        Exception = exception;
    }


    public enum CloseReasons
    {
        Canceled,
        Success,
        Error
    }
}

public partial class RootFolder : ObservableObject
{
    private readonly DirectoryInfo _folder;
    public string Path => _folder.FullName;
    public string Name => _folder.Name;

    public RootFolder(DirectoryInfo folder)
    {
        _folder = folder;
        _folder.EnumerateFileSystemInfos().ForEach(fse => FileSystemItems.Add(new FileSystemItem(fse)));
    }

    [ObservableProperty] private ObservableCollection<FileSystemItem> _fileSystemItems = new();

    public FileSystemItem? GetByPath(string path)
    {
        foreach (var fileSystemItem in FileSystemItems)
        {
            if (fileSystemItem.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
                return fileSystemItem;

            var fs = fileSystemItem.GetByPath(path);

            if (fs is not null)
                return fs;
        }

        return null;
    }
}

public partial class FileSystemItem : ObservableObject
{
    private readonly FileSystemInfo _fileSystemInfo;
    public string Path => _fileSystemInfo.FullName;
    public string Name => _fileSystemInfo.Name;

    public bool IsFolder => _fileSystemInfo is DirectoryInfo;

    public bool IsFile => _fileSystemInfo is FileInfo;

    [ObservableProperty] private bool _isExpanded;

    [ObservableProperty] private bool _isSelected;

    [ObservableProperty] private ObservableCollection<FileSystemItem> _fileSystemItems = new();


    [ObservableProperty] private string? _leftIcon;
    [ObservableProperty] private string? _rightIcon;

    public FileSystemItem(FileSystemInfo fileSystemInfo, int recursionCount = 0)
    {
        _fileSystemInfo = fileSystemInfo;

        if (recursionCount < 1)
        {
            _isExpanded = true;
        }

        if (recursionCount > 5)
        {
            return;
        }

        if (fileSystemInfo is DirectoryInfo dir)
        {
            LeftIcon = "\uE8B7";
            dir.EnumerateFileSystemInfos()
                .ForEach(fse => FileSystemItems.Add(new FileSystemItem(fse, recursionCount + 1)));
        }
    }

    public FileSystemItem? GetByPath(string path)
    {
        foreach (var fileSystemItem in FileSystemItems)
        {
            if (fileSystemItem.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
                return fileSystemItem;

            var found = fileSystemItem.GetByPath(path);
            if (found != null) return found;
        }

        return null;
    }
}
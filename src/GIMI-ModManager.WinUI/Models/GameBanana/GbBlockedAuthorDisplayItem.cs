using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GIMI_ModManager.WinUI.Models.GameBanana;

public partial class GbBlockedAuthorDisplayItem : ObservableObject
{
    public int AuthorId { get; init; }
    public string AuthorName { get; init; } = string.Empty;
    public string AvatarUrl { get; init; } = string.Empty;
    public string SecondaryText { get; init; } = string.Empty;

    public string DisplayName => string.IsNullOrWhiteSpace(AuthorName)
        ? $"ID #{AuthorId}"
        : AuthorName;

    [ObservableProperty] private BitmapImage? _avatarImage;

    public void LoadAvatar()
    {
        if (AvatarImage is not null || string.IsNullOrEmpty(AvatarUrl))
            return;

        Helpers.RemoteImageLoader.LoadInto(AvatarUrl, 24, img => AvatarImage = img);
    }
}
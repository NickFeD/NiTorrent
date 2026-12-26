using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace NiTorrent.App.Views;

internal static class SettingsChanges
{
    public static async Task<bool> ConfirmAsync(Page owner, bool canEdit, Func<bool> dirty,
        IAsyncRelayCommand save, ICommand discard)
    {
        if (!dirty()) return true;
        if (!canEdit || save.IsRunning) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot,
            Title = "Сохранить изменения?",
            PrimaryButtonText = "Сохранить",
            SecondaryButtonText = "Отбросить",
            CloseButtonText = "Остаться",
            DefaultButton = ContentDialogButton.Close
        };
        switch (await dialog.ShowAsync())
        {
            case ContentDialogResult.Primary:
                await save.ExecuteAsync(null);
                break;
            case ContentDialogResult.Secondary:
                discard.Execute(null);
                break;
            default:
                return false;
        }
        return !dirty();
    }
}

using System.Windows;
using NextTransfer.App.Views;
using NextTransfer.Core;

namespace NextTransfer.App.Services;

/// <summary>Modal dialogs. Safe to call from any thread; always shown on the UI thread, owned by the main window.</summary>
public static class DialogService
{
    private static Window? Owner => Application.Current.MainWindow;

    public static Task<ConflictResolution> ResolveConflictAsync(ConflictInfo info) =>
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var dialog = new ConflictDialog(info) { Owner = Owner };
            dialog.ShowDialog();
            return dialog.Result;
        }).Task;

    public static string? Prompt(string title, string label, string initial, bool selectStem = false)
    {
        var dialog = new InputDialog(title, label, initial, selectStem) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.Value : null;
    }

    /// <summary>OK/Cancel question; destructive questions default to Cancel.</summary>
    public static bool Confirm(string title, string message, bool destructive = false) =>
        MessageBox.Show(Owner!, message, title, MessageBoxButton.OKCancel,
            destructive ? MessageBoxImage.Warning : MessageBoxImage.Question,
            destructive ? MessageBoxResult.Cancel : MessageBoxResult.OK) == MessageBoxResult.OK;

    public static void Error(string title, string message) =>
        MessageBox.Show(Owner!, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
}

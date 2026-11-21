using System.Windows;
using NextTransfer.App.ViewModels;

namespace NextTransfer.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow() => InitializeComponent();

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel { ParsedPort: null })
            return;
        DialogResult = true;
    }
}

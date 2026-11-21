using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NextTransfer.App.ViewModels;

namespace NextTransfer.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => PcPane.FocusList();
    }

    private MainViewModel Vm => (MainViewModel)DataContext;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var editing = Keyboard.FocusedElement is TextBox;
        switch (key)
        {
            case Key.Tab when Keyboard.Modifiers == ModifierKeys.None && !editing:
                e.Handled = true;
                var target = Vm.Pc.IsActive ? NextPane : PcPane;
                Vm.SetActive(Vm.Other(Vm.ActivePane));
                target.FocusList();
                break;
            case Key.F10 when Keyboard.Modifiers == ModifierKeys.None:
                // F10 is a system key (menu activation); handle it before Windows does.
                e.Handled = true;
                Close();
                break;
        }
    }

    private async void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var settings = Vm.CreateSettings();
        var window = new SettingsWindow { Owner = this, DataContext = settings };
        if (window.ShowDialog() == true)
            await Vm.ApplySettingsAsync(settings);
    }
}

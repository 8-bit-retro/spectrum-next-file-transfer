using System.Windows;
using System.Windows.Threading;
using NextTransfer.App.Services;
using NextTransfer.App.ViewModels;
using NextTransfer.App.Views;
using NextTransfer.Core;

namespace NextTransfer.App;

public partial class App : Application
{
    private ConnectionService? _service;
    private MainViewModel? _main;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        // Drag-out staging folders left by an earlier run (phase 7c).
        _ = Task.Run(() => new StagingArea(StagingArea.DefaultRoot).Purge(DateTime.UtcNow.AddMinutes(-10)));

        var settings = AppSettings.Load();
        ThemeService.Apply(settings.Theme);

        _service = new ConnectionService(Dispatcher, settings);
        _main = new MainViewModel(_service, settings);
        var window = new MainWindow { DataContext = _main };
        MainWindow = window;
        window.Show();

        _service.Start();
        await _main.InitialiseAsync();
        _ = _main.CheckForUpdatesAsync(); // background; never throws, never blocks start-up
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _main?.SaveState();
        // Folders from drags in the last few minutes may still be read by an Explorer copy; the next start-up purges them.
        new StagingArea(StagingArea.DefaultRoot).Purge(DateTime.UtcNow.AddMinutes(-10));
        if (_service is { } service)
        {
            // Engine and server shutdown is async; give it a bounded wait off the UI thread.
            try { Task.Run(async () => await service.DisposeAsync()).Wait(TimeSpan.FromSeconds(3)); }
            catch (AggregateException) { /* exiting anyway */ }
        }
        base.OnExit(e);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(MainWindow!, e.Exception.ToString(), "Unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using NextTransfer.App.Services;
using NextTransfer.Protocol;

namespace NextTransfer.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    public SettingsViewModel(AppSettings s)
    {
        TcpPort = s.TcpPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ChunkSize = s.ChunkSize;
        MaxBaud = s.MaxBaud;
        ReadReplyDelay = s.ReadReplyDelay;
        Theme = s.Theme;
        ShowHiddenFiles = s.ShowHiddenFiles;
        VerifyCrc = s.VerifyCrc;
        CheckForUpdates = s.CheckForUpdates;
    }

    public static IReadOnlyList<int> ChunkSizes { get; } =
        [.. new[] { 256, 512, 1024, 1536, 2048, 2560, 2920, 3072, 3584, 4096 }.Where(c => c <= ProtocolConstants.MaxChunkSize)];

    public static IReadOnlyList<int> ReadReplyDelays { get; } = [0, 5, 10, 15, 20, 30];

    public static IReadOnlyList<int> BaudRates { get; } = ProtocolConstants.BaudLadder;

    public static IReadOnlyList<ThemeChoice> Themes { get; } = Enum.GetValues<ThemeChoice>();

    /// <summary>Shown in the window's footer, for bug reports.</summary>
    public static string AppVersion { get; } = $"NextTransfer.exe {NextTransfer.Core.ReleaseVersion.Display(UpdateChecker.CurrentVersion)}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PortError))]
    public partial string TcpPort { get; set; }

    [ObservableProperty]
    public partial int ChunkSize { get; set; }

    [ObservableProperty]
    public partial int MaxBaud { get; set; }

    [ObservableProperty]
    public partial int ReadReplyDelay { get; set; }

    [ObservableProperty]
    public partial ThemeChoice Theme { get; set; }

    [ObservableProperty]
    public partial bool ShowHiddenFiles { get; set; }

    [ObservableProperty]
    public partial bool VerifyCrc { get; set; }

    [ObservableProperty]
    public partial bool CheckForUpdates { get; set; }

    public string? PortError => ParsedPort is null ? "Enter a port between 1 and 65535." : null;

    public int? ParsedPort => int.TryParse(TcpPort, out var p) && p is >= 1 and <= 65535 ? p : null;

    /// <summary>Copies values back; returns true if the port changed, so the listener must restart.</summary>
    public bool ApplyTo(AppSettings s)
    {
        var restart = s.TcpPort != ParsedPort;
        s.TcpPort = ParsedPort ?? s.TcpPort;
        s.ChunkSize = ChunkSize;
        s.MaxBaud = MaxBaud;
        s.ReadReplyDelay = ReadReplyDelay;
        s.Theme = Theme;
        s.ShowHiddenFiles = ShowHiddenFiles;
        s.VerifyCrc = VerifyCrc;
        s.CheckForUpdates = CheckForUpdates;
        return restart;
    }
}

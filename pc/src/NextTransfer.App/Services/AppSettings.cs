using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using NextTransfer.Protocol;

namespace NextTransfer.App.Services;

public enum ThemeChoice { System, Light, Dark }

/// <summary>User settings, persisted as JSON in %APPDATA%\NXFT\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string FilePath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NXFT", "settings.json");

    public int TcpPort { get; set; } = ProtocolConstants.TcpPort;
    /// <summary>4096: smaller chunks raise the READ request rate, which wedges the ESP's passthrough at 2 Mbaud (checkpoint 2b).</summary>
    public int ChunkSize { get; set; } = ProtocolConstants.MaxChunkSize;

    /// <summary>Highest Next↔ESP UART rate the app will negotiate (a rung of <see cref="ProtocolConstants.BaudLadder"/>).</summary>
    public int MaxBaud { get; set; } = ProtocolConstants.BaudLadder[^1];

    /// <summary>Delay (ms) the Next waits before each READ reply; a safety knob, 0 by default (checkpoint 2b).</summary>
    public int ReadReplyDelay { get; set; }
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public bool ShowHiddenFiles { get; set; }

    /// <summary>Compare CRC-32s of source and copy after each file (the Next reads its side back from the card).</summary>
    public bool VerifyCrc { get; set; }
    public string PcPath { get; set; } = string.Empty;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Validate(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings());
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Corrupt or unreadable settings fall back to defaults; the next Save() rewrites them.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not fatal: settings simply do not persist.
        }
    }

    private static AppSettings Validate(AppSettings s)
    {
        if (s.TcpPort is < 1 or > 65535)
            s.TcpPort = ProtocolConstants.TcpPort;
        s.ChunkSize = Math.Clamp(s.ChunkSize, 256, ProtocolConstants.MaxChunkSize);
        s.ReadReplyDelay = Math.Clamp(s.ReadReplyDelay, 0, 255);
        s.MaxBaud = ProtocolConstants.BaudLadder.Where(r => r <= s.MaxBaud).DefaultIfEmpty(ProtocolConstants.BaudLadder[0]).Max();
        return s;
    }
}

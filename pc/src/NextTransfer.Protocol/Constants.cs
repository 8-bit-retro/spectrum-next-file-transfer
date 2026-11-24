namespace NextTransfer.Protocol;

public static class ProtocolConstants
{
    public const byte Version = 1;
    public const byte StartOfFrame = 0xA5;
    public const int HeaderSize = 5;          // SOF, type, seq, len(2)
    public const int TrailerSize = 2;         // CRC-16
    public const int MaxPayload = 4352;
    public const int DefaultChunkSize = 2048;
    public const int MaxChunkSize = 4096;
    public const int TcpPort = 2350;
    public const int DiscoveryPort = 2351;
    public const byte ResponseFlag = 0x80;
    public const int MaxStringLength = 255;

    public static readonly int[] BaudLadder = [115200, 230400, 460800, 921600, 2000000];
}

public enum MessageType : byte
{
    // PC -> Next requests
    Hello = 0x01,
    Ping = 0x02,
    Drives = 0x03,
    List = 0x04,
    Stat = 0x05,
    MkDir = 0x06,
    Delete = 0x07,
    RmDir = 0x08,
    Rename = 0x09,
    OpenRead = 0x0A,
    Read = 0x0B,
    OpenWrite = 0x0C,
    Write = 0x0D,
    Close = 0x0E,
    Crc32 = 0x0F,
    SetBaud = 0x10,
    Echo = 0x11,
    Status = 0x12,
    Bye = 0x13,
    Stats = 0x14,

    // Next -> PC upcalls (only as the reply to Ping)
    PcDrives = 0x40,
    PcList = 0x41,
    Job = 0x42,
    Cancel = 0x43,
    PcMkDir = 0x44,
    PcDelete = 0x45,
    PcRename = 0x46,

    Pong = Ping | ProtocolConstants.ResponseFlag,
    Nak = 0xFE,
    Error = 0xFF,
}

public enum ErrorCode : byte
{
    None = 0,
    NotFound = 1,
    Exists = 2,
    AccessDenied = 3,
    DiskFull = 4,
    BadPath = 5,
    BadHandle = 6,
    NotEmpty = 7,
    Io = 8,
    Unsupported = 9,
    BadFrame = 10,
    Busy = 11,
    Cancelled = 12,
}

public enum Side : byte
{
    Next = 0,
    Pc = 1,
}

public enum JobOperation : byte
{
    Copy = 0,
    Move = 1,
}

/// <summary>Conflict policy carried by a JOB upcall (optional trailing byte; absent = Ask).</summary>
public enum JobConflictPolicy : byte
{
    Ask = 0,
    Overwrite = 1,
    Skip = 2,
    KeepBoth = 3,
}

/// <summary>Job state carried by STATUS (optional trailing byte; absent = Running).</summary>
public enum JobStatusState : byte
{
    Running = 0,
    Done = 1,
    Failed = 2,
    Cancelled = 3,
}

public enum CloseMode : byte
{
    Commit = 0,
    Abort = 1,
}

/// <summary>HELLO trailer capability bits (phase 6f).</summary>
[Flags]
public enum NextCaps : byte
{
    None = 0,
    /// <summary>OPEN_READ takes an offset; OPEN_WRITE takes flags + offset and can keep a partial file over a link loss.</summary>
    Resume = 0x01,
}

/// <summary>Optional OPEN_WRITE flags (phase 6f; only sent when the Next reports <see cref="NextCaps.Resume"/>).</summary>
[Flags]
public enum OpenWriteFlags : byte
{
    None = 0,
    /// <summary>Keep the partial file if the link drops (a later OPEN_WRITE with <see cref="Resume"/> continues it).</summary>
    Resumable = 0x01,
    /// <summary>Open the existing file and continue writing at the request's offset.</summary>
    Resume = 0x02,
}

[Flags]
public enum FatAttributes : byte
{
    None = 0,
    ReadOnly = 0x01,
    Hidden = 0x02,
    System = 0x04,
    Directory = 0x10,
    Archive = 0x20,
}

[Flags]
public enum DriveFlags : byte
{
    None = 0,
    ReadOnly = 0x01,
    Removable = 0x02,
    RamDrive = 0x04,
}

public static class MessageTypeExtensions
{
    public static MessageType ResponseOf(this MessageType request) =>
        (MessageType)((byte)request | ProtocolConstants.ResponseFlag);

    public static bool IsUpcall(this MessageType type) => (byte)type is >= 0x40 and <= 0x5F;
}

public sealed class ProtocolException(ErrorCode code, string message) : Exception(message)
{
    public ErrorCode Code { get; } = code;
}

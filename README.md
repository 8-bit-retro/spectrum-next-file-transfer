# Spectrum Next File Transfer (NXFT)

Wi-Fi file transfer between a Windows PC and a ZX Spectrum Next (KS1/KS2/KS3) via the Next's ESP8266 ESP-01.
Tested with the stock ESP-01 (ESP8266, AT firmware 1.2.0.0); other Wi-Fi modules are untested.

- **PC app** — WPF (.NET 11), Explorer-style dual pane (PC | Next), breadcrumbs, multi-select, drag & drop,
  transfer queue.
- **Next app** — `NXFT.NEX` (z88dk C + asm), its own dual-pane browser (Next | PC); can browse the PC and
  start transfers from the Next.

Both speak one protocol: [docs/protocol.md](docs/protocol.md). Plan: [docs/plan.md](docs/plan.md).
Progress and handover notes: [docs/status.md](docs/status.md).
Documentation: [user guide](docs/user-guide.md) (step-by-step, for non-technical users), [user manual](docs/user-manual.md) (reference, for Next owners), [architecture](docs/architecture.md) (for developers).

## Layout

```
docs/          protocol spec, plan, status
pc/            .NET solution (NextTransfer.slnx)
  src/NextTransfer.Protocol    frame codec, CRC-16/32, message encoders (no I/O)
  src/NextTransfer.Core        LocalFileSystem, NextFileSystem, NextLink, NextServer, TransferEngine
  src/NextTransfer.App         WPF app (NextTransfer.exe)
  src/NextTransfer.Simulator   fake Next (console app) for development without hardware
  tests/NextTransfer.Tests     unit + integration tests (xUnit)
next/          Next-side program NXFT.NEX (z88dk C + asm), build.ps1
tools/         cspect.ps1 (emulator launch), sync.ps1 (NextSync deploy)
```

## Build and test

Requires .NET SDK 11.

```powershell
cd pc
dotnet build
dotnet test          # ~1.5 min; integration tests run the simulator over loopback TCP
```

## Run the app

```powershell
cd pc
dotnet run --project src/NextTransfer.App
```

Left pane is this PC, right pane the Next (shows "Waiting for a Next on TCP 2350" until one connects). Tab
switches pane; F5 copy, F6 move, F7 new folder, F2 rename, Del delete, Ctrl+R refresh, F10 quit. Drag and
drop works between panes, within a pane onto a folder, and from Windows Explorer. Settings (gear button) are
saved to `%APPDATA%\NXFT\settings.json`.

## Run the simulator

```powershell
cd pc
dotnet run --project src/NextTransfer.Simulator -- --baud 115200
# options: --root DIR  --host H | --discover  --port N  --baud N (0 = unthrottled)
#          --corrupt P  --drop P  --chunk N
```

It connects to the PC app on TCP 2350, retrying every 2 s, and serves `%TEMP%\nxft-sim\{C,D,M}` as Next
drives, filling them with sample files on first run.

## Next side

Requires z88dk (built with v26997, 2026-11-11) in `C:\z88dk`.

```powershell
& .
extuild.ps1          # -> next/build/NXFT.nex, log in next/build/build.log
```

Put `NXFT.NEX` on the Next's SD card (e.g. `D:/NXFT/`) and run it from the browser; afterwards it can be
updated through the PC app itself. NXFT finds the PC by UDP broadcast (port 2351), then connects on TCP 2350.
Optional `/SYS/NXFT.CFG` on the same drive (or `C:/SYS/NXFT.CFG`):

```
ip=192.168.1.10     PC address if discovery gets no reply (saved automatically)
port=2350
drives=CD           only offer these drives; probing an unmapped letter hangs NextZXOS
```

BREAK (then Y) quits.

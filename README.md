# Spectrum Next File Transfer (NXFT)

Copy files between a Windows PC and a ZX Spectrum Next over Wi-Fi: no cables, no swapping SD cards.

![The NXFT PC app: PC files on the left, Next files on the right, transfer queue below](docs/images/pc-app-clean.png)

NXFT has two parts that work together: **`NextTransfer.exe`** on the PC and **`NXFT.NEX`** on the Next. Both show
two side-by-side panes (PC and Next), so you can send and fetch files from whichever machine you are sitting at.
Drag and drop works between the panes and with Windows Explorer; copies resume by themselves if the Wi-Fi link drops.

## Download

**[Download the latest release](https://github.com/8-bit-retro/spectrum-next-file-transfer/releases/latest)**:
`NXFT-x.y.z.zip` holds the PC app, the Next app, the user guide (PDF) and the licence.

## Requirements

- Windows 10 or 11, 64-bit. Nothing else to install: the exe is self-contained.
- A ZX Spectrum Next (KS1, KS2 or KS3) with its ESP-01 Wi-Fi module fitted and already joined to your Wi-Fi
  (2.4 GHz). Tested with the stock ESP-01 (ESP8266, AT firmware 1.2.0.0); other Wi-Fi modules are untested.
- The PC and the Next on the same home network.

## Quick start

1. Extract the zip (right-click → Properties → **Unblock** first, then **Extract All**).
2. Copy `NXFT.NEX` to the Next's SD card once (for example `D:/NXFT/NXFT.NEX` on a KS3), using a card reader.
3. Start `NextTransfer.exe` on the PC and allow it on **Private networks** when Windows Firewall asks.
4. Run `NXFT.NEX` from the Next's browser. It finds the PC by itself and both screens show **Connected**.

The **[user guide](docs/user-guide.pdf)** ([Markdown](docs/user-guide.md)) walks through every step with
pictures; the [user manual](docs/user-manual.md) is the shorter reference.

**SmartScreen:** the exe is not code-signed, so Windows may say *"Windows protected your PC"* the first time.
Click **More info**, then **Run anyway**.

**Updates:** the PC app checks for a new release at start-up and shows a link when one exists (can be turned off in
Settings). See [CHANGELOG.md](CHANGELOG.md) for what changed.

**Problems:** [open an issue](https://github.com/8-bit-retro/spectrum-next-file-transfer/issues/new/choose) and
attach `%APPDATA%\NXFT\app.log`.

## Licence

[MIT](LICENSE), © 2026 Tony Preston.

---

# Building from source

- **PC app**: WPF (.NET 11), Explorer-style dual pane (PC | Next), breadcrumbs, multi-select, drag & drop,
  transfer queue.
- **Next app**: `NXFT.NEX` (z88dk C + asm), its own dual-pane browser (Next | PC); can browse the PC and
  start transfers from the Next.

Both speak one protocol: [docs/protocol.md](docs/protocol.md). Plan: [docs/plan.md](docs/plan.md).
Progress and handover notes: [docs/status.md](docs/status.md).
Developer documentation: [architecture](docs/architecture.md), including the release process (§8).

### Layout

```
docs/          protocol spec, plan, status
pc/            .NET solution (NextTransfer.slnx)
  src/NextTransfer.Protocol    frame codec, CRC-16/32, message encoders (no I/O)
  src/NextTransfer.Core        LocalFileSystem, NextFileSystem, NextLink, NextServer, TransferEngine
  src/NextTransfer.App         WPF app (NextTransfer.exe)
  src/NextTransfer.Simulator   fake Next (console app) for development without hardware
  tests/NextTransfer.Tests     unit + integration tests (xUnit)
next/          Next-side program NXFT.NEX (z88dk C + asm), build.ps1
tools/         release.ps1 (build + GitHub release), md2html.py (guide PDF), guide_images.py,
              cspect.ps1 (emulator launch), sync.ps1 (NextSync deploy)
```

### Build and test

Requires .NET SDK 11.

```powershell
cd pc
dotnet build
dotnet test          # ~1.5 min; integration tests run the simulator over loopback TCP
```

### Run the app

```powershell
cd pc
dotnet run --project src/NextTransfer.App
```

Left pane is this PC, right pane the Next (shows "Waiting for a Next on TCP 2350" until one connects). Tab
switches pane; F5 copy, F6 move, F7 new folder, F2 rename, Del delete, Ctrl+R refresh, F10 quit. Drag and
drop works between panes, within a pane onto a folder, and from Windows Explorer. Settings (gear button) are
saved to `%APPDATA%\NXFT\settings.json`.

### Run the simulator

```powershell
cd pc
dotnet run --project src/NextTransfer.Simulator -- --baud 115200
# options: --root DIR  --host H | --discover  --port N  --baud N (0 = unthrottled)
#          --corrupt P  --drop P  --chunk N
```

It connects to the PC app on TCP 2350, retrying every 2 s, and serves `%TEMP%\nxft-sim\{C,D,M}` as Next
drives, filling them with sample files on first run.

### Next side

Requires z88dk (built with v26997, 2026-11-11) in `C:\z88dk`.

```powershell
& .\next\build.ps1          # -> next/build/NXFT.nex, log in next/build/build.log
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

### Releasing

```powershell
tools\release.ps1 -Version 0.9.8 -DryRun   # checks, builds and packages dist/NXFT-0.9.8.zip only
tools\release.ps1 -Version 0.9.8           # also tags v0.9.8 and creates the GitHub release
```

Bump `<Version>` in `pc/Directory.Build.props` and `NXFT_APP_VERSION` in `next/src/nxft.h` together, add the
`CHANGELOG.md` section, and rebuild `docs/user-guide.pdf` if the guide changed. Details: architecture.md §8.

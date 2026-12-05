# NXFT User Manual

NXFT copies files between your Windows PC and your ZX Spectrum Next over Wi-Fi. You work from either
machine: the PC shows two panes (your PC on the left, your Next on the right) and the Next shows the same
on its own screen.

> Status: the transfer features below are working on real hardware. Items marked **(planned)** are not
> built yet. This manual is updated as each stage is finished.

## 1. What you need

- A ZX Spectrum Next with its Wi-Fi module (ESP-01) fitted and **already connected to your Wi-Fi** through
  the normal NextZXOS Wi-Fi setup. (NXFT does not set up Wi-Fi for you.)
- A Windows PC on the **same home network** (same router) as the Next.
- Your router must be **2.4 GHz**. The Next's Wi-Fi module cannot use 5 GHz.
- An SD card in the Next with room for the NXFT program (about 40 KB).

## 2. One-off set-up

Download `NXFT-x.y.z.zip` from https://github.com/8-bit-retro/spectrum-next-file-transfer/releases/latest,
unblock it (Properties → **Unblock**) and extract it. It holds `NextTransfer.exe`, `NXFT.NEX`, the user guide
(PDF) and the licence.

### On the PC

1. Copy **NextTransfer.exe** to any folder on the PC and start it. It is a single file and needs nothing else
   installed. The first start takes a few seconds longer while it unpacks itself (into `%TEMP%\.net`).
2. If Windows Firewall asks whether to allow it, choose **Private networks** and allow. Without this the
   Next cannot find the PC.
3. The exe is not code-signed, so SmartScreen may say *"Windows protected your PC"* at first start: choose
   **More info** → **Run anyway**.

### On the Next

1. Copy **NXFT.NEX** to the SD card, for example into a folder called `NXFT` on the external card.
   On a KS3 Next the external card is `D:` (the internal card, `C:`, holds the operating system), so
   the program is `D:/NXFT/NXFT.NEX`. A KS1 or KS2 Next has only the external card, as `C:`, so it is
   `C:/NXFT/NXFT.NEX` there. This manual uses the KS3 letters.
2. From then on you can update it from the PC app itself by copying the new file over the old one.

## 3. Starting a session

1. Start NXFT on the PC. The right-hand pane says *Waiting for a Next on TCP 2350*.
2. On the Next, open the browser (or NextZXOS menu), find **NXFT.NEX** and run it.
3. The Next finds the PC by itself and connects. The right-hand pane on the PC fills with the Next's
   drives, and the Next's screen shows its own two panes.

If the Next cannot find the PC, press **P** on the Next and type the PC's IP address. NXFT remembers it.

**To quit on the Next, press BREAK and then Y.**

## 4. Using the PC app

The left pane is your PC, the right pane is the Next.

| To do this | Do this |
|---|---|
| Open a folder or drive | Double-click it, or select it and press Enter |
| Go up a level | Backspace, or click a folder name in the path bar above the list |
| Type a path | Click the empty part of the path bar, type, press Enter (Esc cancels) |
| Switch pane | Tab, or click in the other pane |
| Select several files | Ctrl+click, Shift+click, drag a box round them, or Ctrl+A for all |
| **Copy** to the other pane | Select, then press **F5** (or drag across) |
| **Move** to the other pane | Select, then press **F6** (or hold Shift while dragging) |
| New folder | **F7** |
| Rename | **F2** |
| Delete | **Del** |
| Refresh | Ctrl+R |
| Quit | F10 |

Good to know:

- You can also **drag files from Windows Explorer** onto either pane.
- You can **drag files and folders out to Windows Explorer** (or the desktop, or another program) from either
  pane. Items from the Next are first copied to a temporary folder on the PC, with a small progress window
  (press **Esc** or click **Cancel** to stop), and the drop finishes when they have all arrived. Dragging out of the Next pane
  always copies; the files stay on the Next.
- The **transfer queue** at the bottom shows progress, speed and a Cancel button for each job.
- If a file already exists at the destination you are asked whether to overwrite, skip or keep both.
  Tick *Do the same for all remaining conflicts in this job* to answer once; *Cancel job* stops the whole job.
- **Deleting on the PC** goes to the Recycle Bin. **Deleting on the Next is permanent.** The Next has no
  Recycle Bin, so the confirmation defaults to Cancel.
- Copying a whole drive makes a folder called `Next_C` (or `PC_C`) at the destination.
- Files over 4 GB cannot go to the Next (its SD card format cannot hold them). They are skipped with a warning.
- File names are adjusted for the Next where needed: characters it cannot store become `_`.
- The gear button opens **Settings**: TCP port, chunk size, max baud, read delay (section 6), CRC-32 verify
  (below), theme (System, Light or Dark) and whether hidden and system files are shown. **Read delay** is a
  pause before each reply when copying from the Next; leave it at 0 unless such copies stall.
- **Verify each file with CRC-32** (Settings, off by default) checks every copied file against the original: the
  Next reads its copy back from the card and both sides compare checksums. A file that does not match is copied
  once more; if it still does not match, the job stops with an error. It adds about 7 seconds per MB read on the
  Next. The queue shows how many files were verified.
- **Check for a new version at start-up** (Settings, on by default): one request to GitHub's releases API when
  the app starts, carrying nothing but the app's version in the User-Agent. If a newer release exists, the link
  *NXFT x.y.z is available* appears at the right of the key bar and opens the release page. Offline or blocked,
  nothing is shown and start-up is not delayed.

## 5. Using the Next

The Next screen shows two panes: the Next's own drives on the left and the PC's on the right. A key bar
at the bottom reminds you of the commands.

| Key | Action |
|---|---|
| Arrow keys | Move the cursor |
| Left / Right | Switch pane |
| SYMBOL SHIFT + arrows | Page up / top / end |
| ENTER | Open the folder or drive |
| DELETE | Go up to the parent folder |
| SPACE | Select or unselect the file under the cursor |
| A | Select all / none |
| **C** | **Copy** the selection to the other pane |
| **M** | **Move** the selection to the other pane |
| R | Rename |
| K | New folder |
| D | Delete (asks Y/N). Permanent on the Next, Recycle Bin on the PC |
| F | Refresh |
| O | Choose what happens if a file already exists: skip (default) / overwrite / keep both; shown at the end of the key bar |
| X | Cancel the running transfer |
| P | Type the PC's IP address by hand |
| BREAK | Quit (asks Y/N) |

The title bar shows the connection state. Transfers started on the Next are actually carried out by the
PC, so the PC app must be running. Progress appears on both screens, and both panes refresh when the
job ends.

Mouse support on the Next is **(planned)**.

## 6. How long will it take?

At the Wi-Fi module's standard speed (115,200 baud) the link moves about **9 KB per second**. From
version 0.7 NXFT raises the speed by itself when you connect (the PC app log shows *Negotiating link
speed…* and the rate it settled on, up to **Max baud**, 460,800 by default) and steps down again if the
link becomes unreliable. Measured on a real Next (Next→PC):

| Size | 115,200 baud | 460,800 baud (default) | 2,000,000 baud: clean / typical with stalls |
|---|---|---|---|
| 100 KB | 11 seconds | 4 seconds | 2 seconds / varies |
| 1 MB | 2 minutes | 45 seconds | 20 seconds / about 70 seconds |
| 10 MB | 20 minutes | 7½ minutes | 3½ / about 12 minutes |

At the standard speed this is a limit of the Next's Wi-Fi module, not your network. 2,000,000 baud is twice as
fast as 460,800 when it runs cleanly, but the Wi-Fi module's firmware (ESP AT 1.2) stalls often at that rate, and
each stall costs a reconnect; on average 460,800 finishes sooner. You can still choose 2,000,000 in the PC app's
Settings (**Max baud**); 115200 turns the speed-up off. The rate is remembered (`baud=` in `NXFT.CFG`). Max baud
takes effect on the next connection or re-probe; **Chunk size** takes effect at once. Leave it at **4096** (the
default): with smaller chunks, copies from the Next can stall at high speeds, and at 2,000,000 baud they can
stall even at 4096. If a copy ever stalls, NXFT
restarts the Wi-Fi module and reconnects by itself within about 20 seconds, and the copy **carries on from
where it stopped**: the transfer line shows "Link lost: waiting for the Next to reconnect…" and the finished
job lists each resume. You don't need to do anything. If the Next doesn't come back within a minute, or the link drops
ten times in a row without any data getting through, the copy fails; start it again. (Resuming needs NXFT 0.9.6 or later; with an older NXFT a stall fails the copy.) The current rate and chunk
size are shown in the connection statistics of the PC window. If the link has stepped down (for example
after Wi-Fi interference), the **re-probe** button (circular arrows, next to the connection indicator)
climbs the ladder again without reconnecting; it is greyed out while a transfer runs. Large transfers are best left running. You can keep using the PC while they run.

## 7. Settings file on the Next (optional)

NXFT saves what it learns in a small text file, `NXFT.CFG`, in the `SYS` folder of the drive NXFT runs from
(`D:/SYS/NXFT.CFG` on a KS3, `C:/SYS/NXFT.CFG` on a KS1 or KS2). If it is not there, for example when
NXFT is started from the GetIt download folder, NXFT looks in `D:/SYS` and then `C:/SYS`, and keeps saving to the
file it found.
You rarely need to touch it. Each line is optional:

```
ip=192.168.1.10     the PC's address, if automatic finding fails
port=2350
drives=CD           only offer these drive letters (default: every mapped drive except M:)
baud=921600         last link speed the PC confirmed (written by NXFT)
txpace=64,300       experimental (0.9.4): send in 64-byte blocks, 300 microsecond gap after each
flow=1              experimental (0.9.4): hardware flow control above 115200 (1 = RTS, 3 = RTS+CTS)
sleep=0             experimental (0.9.5): ESP Wi-Fi sleep mode (0 off, 1 light, 2 modem = ESP default)
```

`txpace`, `flow` and `sleep` are test settings for the Next→PC stall on some boards; none of them cured it on
an issue 5 board, so leave them out unless asked to try them. `sleep` takes effect at the next connection or
link speed change. At start-up NXFT shows the ESP's own sleep mode (e.g. `+SLEEP:2`). NXFT re-reads the file as soon as the PC copies a new `NXFT.CFG` over it, and shows the active
options as "Options: ..." on the message row. If `flow=` makes the link hang, delete that line.

At start-up NXFT asks NextZXOS which drive letters are mapped and offers those, from C: to P:. The RAM disk
`M:` is offered only if `drives=` lists it. While it reads the drives, the start-up screen shows which drive it
is on. If it stops on one drive, add `drives=` without that letter.

## 8. Troubleshooting

| Symptom | Try |
|---|---|
| PC says "Waiting for a Next" and the Next cannot connect | Check Windows Firewall allowed the app on private networks. Check both are on the same router. Press **P** on the Next and enter the PC's IP. |
| Next shows a Wi-Fi error at start-up | Set up Wi-Fi in NextZXOS first, then run NXFT again. |
| "Link lost" | The PC app was closed or Wi-Fi dropped. Start the PC app again. The Next reconnects by itself. |
| Next freezes at start-up on "Scanning X:" | Add `drives=` without that letter to `NXFT.CFG` (section 7). |
| Free space shows 0 on a Next drive | Known limitation. Transfers still work. |
| Copied files show today's date instead of the original | Known limitation: original file dates are not yet carried across on every route. |
| Transfer seems stuck | Large files take minutes (section 6). Look at the speed in the transfer queue. Press **X** on the Next, or Cancel on the PC, to stop. |

Everything shown in the PC app's Log tab is kept in `%APPDATA%\NXFT\app.log`, and a timing report for each
transfer in `%APPDATA%\NXFT\perf.log`. Include both if you report a problem.

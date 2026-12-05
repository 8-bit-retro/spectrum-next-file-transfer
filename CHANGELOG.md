# Changelog

One section per release, newest first. Both apps (`NextTransfer.exe` and `NXFT.NEX`) share the version number.
`tools/release.ps1` copies the section for the version it releases into the GitHub release notes.

## [0.9.8] - 2026-12-05

First public release.

### PC app (`NextTransfer.exe`)

- Explorer-style dual pane (PC | Next) with breadcrumbs, multi-select, rubber-band selection and a transfer queue.
- Copy, move, rename, new folder and delete on both machines; PC deletions go to the Recycle Bin.
- Drag and drop between the panes, from Windows Explorer into the app, and from the app out to Explorer.
- Whole folders and whole drives can be copied; same-drive moves are renames.
- Copies resume where they stopped after a Wi-Fi link drop.
- Optional CRC-32 check of every copied file (Settings, off by default).
- Link speed climbs automatically from 115200 baud up to the chosen maximum (default 460800) and steps down
  on errors.
- Light, dark and system themes.
- Checks GitHub for a newer release at start-up and shows a link when one exists (Settings, on by default).
- One self-contained exe for 64-bit Windows 10/11; nothing else to install.

### Next app (`NXFT.NEX`)

- Its own dual-pane browser (Next | PC): browse the PC's drives and start copies and moves from the Next.
- Finds the PC by UDP broadcast; optional `/SYS/NXFT.CFG` for a fixed PC address, port and drive list.
- Only probes drives that NextZXOS reports as mapped, so it no longer hangs on "reading drives…" when run
  from a drive other than the boot drive.
- Can be updated by copying a new `NXFT.NEX` over itself from either app.

### Known limitations

- Unsigned exe: SmartScreen asks for **More info → Run anyway** at first start.
- The stock ESP-01 (AT firmware 1.2.0.0) occasionally stalls; NXFT resumes automatically, which costs a few
  seconds each time.
- Original file dates are not always carried across; Next drives may show 0 free space.

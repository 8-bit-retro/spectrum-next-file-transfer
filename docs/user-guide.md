# NXFT User Guide

**NXFT** (Next File Transfer) moves files between your Windows PC and your ZX Spectrum Next over Wi-Fi.
No cables, no taking the SD card out, no swapping it between machines.

This guide takes you through it step by step. If you are new to NXFT, read it from the top: each part
builds on the one before.

**Contents**

1. [What NXFT does](#1-what-nxft-does)
2. [What you need](#2-what-you-need)
3. [Installing NXFT](#3-installing-nxft)
4. [Connecting the PC and the Next](#4-connecting-the-pc-and-the-next)
5. [Finding your way around the PC app](#5-finding-your-way-around-the-pc-app)
6. [Finding your way around the Next app](#6-finding-your-way-around-the-next-app)
7. [Worked examples](#7-worked-examples)
8. [Other things you can do](#8-other-things-you-can-do)
9. [Settings](#9-settings)
10. [How long will it take?](#10-how-long-will-it-take)
11. [If something goes wrong](#11-if-something-goes-wrong)
12. [Quick reference](#12-quick-reference)
13. [Document history](#13-document-history)

<div class="docinfo">
<table>
<tr><td>Document version</td><td>1.1, published 5 December 2026 (see <a href="#13-document-history">Document history</a>)</td></tr>
<tr><td>Applies to</td><td>Next app <code>NXFT.NEX</code> 0.9.8 and PC app <code>NextTransfer.exe</code> 0.9.8</td></tr>
<tr><td>Reporting errors</td><td>Email <a href="mailto:hello@8-bit-retro.co.uk">hello@8-bit-retro.co.uk</a> with the subject <b>NXFT [your issue]</b></td></tr>
</table>
<p>Created by Tony Preston and the ubiquitous Claude.</p>
</div>

---

## 1. What NXFT does

NXFT comes in two parts that work together:

| Part | Runs on | File name |
|---|---|---|
| The **PC app** | Your Windows PC | `NextTransfer.exe` |
| The **Next app** | Your Spectrum Next | `NXFT.NEX` |

Both apps show your files in **two side-by-side lists**, called *panes*: one pane shows the PC's files,
the other shows the Next's files. To copy something, you pick it in one pane and send it to the other.

You can drive everything from **either machine**:

- Sitting at the PC? Use the PC app to send files to the Next, or fetch files from it.
- Sitting at the Next? Use the Next app to do exactly the same, with the Next's keyboard.

You can also **drag files out of the PC app** into any ordinary Windows folder, and drag files from
Windows into the PC app.

> **One important rule:** the PC app must be running for anything to work, even when you start a copy
> from the Next. The PC does the actual copying behind the scenes; the Next just tells it what to do.

<!-- separate boxes -->

> **Take care when deleting on the Next.** Files you delete on the Next are **gone for good**: the Next
> has no Recycle Bin, whichever app you delete them from. (Files deleted on the PC go to the Windows
> **Recycle Bin**, so you can get them back.) See [section 8](#making-folders-renaming-and-deleting).

---

## 2. What you need

Before you start, check you have all of these:

- [ ] A **ZX Spectrum Next** with its **Wi-Fi module** fitted.
- [ ] The Next **already connected to your Wi-Fi**. You do this once in the Next's own Wi-Fi set-up
      (from the NextZXOS menu). NXFT does not set up Wi-Fi for you.
- [ ] A **Windows PC** (Windows 10 or 11) connected to the **same home network** (the same router) as the Next.
- [ ] Your Wi-Fi must offer **2.4 GHz**. The Next's Wi-Fi module cannot use 5 GHz. Most home routers
      offer both, so this is usually fine.
- [ ] A way to put **one file on the Next's SD card the first time** (for example, an SD card reader on
      your PC). After that, NXFT can update itself.
- [ ] The two NXFT files: **`NextTransfer.exe`** and **`NXFT.NEX`**. Both come in one download
      ([section 3.1](#31-download-nxft)).

> **Which Next do you have?** This guide is written for the **KS3** (Issue 5) Next, which has two SD cards: an
> **internal** card that holds the operating system (drive **`C:`** on the Next) and an **external** card
> for your own files (drive **`D:`**). NXFT and your games go on the external card, so this guide uses
> **`D:`** throughout.
>
> The **KS1 and KS2** (Issue 2 and 4) Next have only the one external card, and it is drive **`C:`**. If you have one of
> these, read **`C:`** wherever this guide says **`D:`** for a Next drive (for example `C:/NXFT` instead
> of `D:/NXFT`). Everything else is the same.

---

## 3. Installing NXFT

You install each part once. It takes about five minutes.

### 3.1 Download NXFT

1. Go to **https://github.com/8-bit-retro/spectrum-next-file-transfer/releases/latest**.
2. Under **Assets**, click **`NXFT-x.y.z.zip`** (`x.y.z` is the version number, for example `NXFT-0.9.8.zip`).
   It is saved in your **Downloads** folder.
3. In **File Explorer**, right-click the zip file and choose **Properties**. If there is an
   **Unblock** tick box at the bottom, tick it and click **OK**. (This stops Windows warning you
   about the files inside.)
4. Right-click the zip file again, choose **Extract All…**, and click **Extract**.

The new folder holds **`NextTransfer.exe`** (the PC app), **`NXFT.NEX`** (the Next app), this guide
as a PDF, and the licence.

### 3.2 Install the PC app

1. In **File Explorer** on your PC, create a folder where you will copy the `NextTransfer.exe` file
   (for example, `C:\NXFT`).
2. Copy **`NextTransfer.exe`** from the extracted folder into `C:\NXFT`.
3. Double-click **`C:\NXFT\NextTransfer.exe`** to start it.
   - The first start takes a few seconds longer than usual. That is normal.
   - If Windows shows a blue box saying *"Windows protected your PC"*, click **More info**, then **Run anyway**.
     Windows shows this for programs that are not signed with a paid certificate. NXFT is not, so this
     is expected the first time.
4. Windows may ask: *"Do you want to allow public and private networks to access this app?"*
   - Tick **Private networks**.
   - Click **Allow**.

   **This step matters.** Without it, the Next cannot find the PC.

5. The NXFT window opens. The left pane shows your PC's drives. The right pane says
   **"Waiting for a Next on TCP 2350"**. That means it is ready.

> **Tip:** to start the app more easily in future, right-click `C:\NXFT\NextTransfer.exe` and choose
> **Show more options → Send to → Desktop (create shortcut)**.

Nothing else needs installing on the PC. To remove NXFT later, just delete the `C:\NXFT` folder.

### 3.3 Install the Next app

You only do this the first time. Later versions can be copied across with NXFT itself.

1. Switch the Next off and take out its **external SD card** (on a KS1 or KS2, its only SD card).
2. Put the SD card into your PC's card reader. It appears in File Explorer as a new drive
   (for example `E:`).
3. On the SD card, make a folder called **`NXFT`**, so you have `E:\NXFT`.
4. Copy **`NXFT.NEX`** into `E:\NXFT`, so you have `E:\NXFT\NXFT.NEX`.
5. Eject the card safely (right-click the drive in File Explorer, choose **Eject**), put it back in the
   Next, and switch the Next on.

On the KS3 (Issue 5) Next, the external SD card will be drive `D:` by default, so you will see
**`D:/NXFT`**. On KS1 and KS2 machines (Issue 2 and 4), it will be **`C:/NXFT`** by default.

---

## 4. Connecting the PC and the Next

Do this every time you want to use NXFT.

### Step 1: Start the PC app

1. On the PC, double-click **`C:\NXFT\NextTransfer.exe`** (or its desktop shortcut).
2. Check the right-hand pane says **"Waiting for a Next on TCP 2350"**.

### Step 2: Start the Next app

1. On the Next, open the **Browser** from the NextZXOS main menu.
2. Go to drive **`D:`** and into the **`NXFT`** folder (`D:/NXFT`).
3. Move the highlight onto **`NXFT.NEX`** and press **ENTER**.

The Next screen shows a series of messages as it starts:

| Message | What it means |
|---|---|
| *Starting ESP...* | The Wi-Fi module is waking up. |
| *Looking for the PC...* | It is searching your network for the PC app. |
| *Connecting...* | It has found the PC. |
| *Connected* | Done. You are ready to go. |

### Step 3: Check both screens

- **On the PC:** the right-hand pane fills with the Next's drives (on a KS3, `C:` for the internal card,
  `D:` for the external card, and possibly others such as `M:`, the Next's RAM drive), and the connection box at the top
  of the window shows a green dot and **"Next"** followed by the Next's network address.
- **On the Next:** the screen shows two panes, the Next on the left and the PC on the right.

You are connected. Leave both apps running while you work.

> **If the Next says "No PC found (P = enter its IP)":** see
> [The Next cannot find the PC](#the-next-cannot-find-the-pc) in section 11. It takes a minute to fix and
> you only need to do it once.

### Finishing a session

- **On the Next:** press **BREAK**, then press **Y** to confirm.
- **On the PC:** close the window, or press **F10**.

---

## 5. Finding your way around the PC app

This is the PC app part-way through copying `music-demo.nex` from the PC to the Next's `D:/GAMES` folder.

![The PC app, with numbered areas](images/pc-app.png)

| | Area | What it is for |
|---|---|---|
| **(1)** | Action buttons | **Copy**, **Move**, **New folder**, **Rename** and **Delete**. They work on the files selected in the active pane: the one you last clicked in, which has a **blue border** (the PC pane in this picture). |
| **(2)** | Gear button | Opens **Settings** ([section 9](#9-settings)). |
| **(3)** | Connection box | A green dot and **Next** with its network address when the Next is connected. The small grey line underneath shows the link speed and error counts. Hover over it for more detail. |
| **(4)** | Re-try faster speeds | Asks the link to try its faster speeds again ([section 9.2](#92-the-connection-box-and-link-speed)). |
| **(5)** | Drive box | Select a drive on the PC. |
| **(6)** | Path bar | Where you are, for example `C: > Spectrum > Games`. Click any part to jump back to that folder. |
| **(7)** | Up and Refresh | The arrow goes up one folder; the circular arrow re-reads the list. |
| **(8)** | PC pane (left) | The files on your PC. |
| **(9)** | Next pane (right) | The files on the Next, here `D: > GAMES`. |
| **(10)** | Status line | How many folders and files are in the list, how many are selected, and the free space. |
| **(11)** | Transfers and Log tabs | **Transfers** lists every copy; the number in brackets says how many are running. **Log** shows the app's messages. |
| **(12)** | A transfer | What is being copied and where to, a progress bar, the speed and the time left, with a **Cancel** button. |
| **(13)** | Key reminder | The keyboard shortcuts. |

### Moving around

| To do this | Do this |
|---|---|
| Open a drive or folder | Double-click it |
| Go back up one folder | Press **Backspace**, or click the up-arrow button above the list |
| Jump to a folder in the path | Click its name in the path bar |
| Type a folder's address | Click the empty part of the path bar, type the address, press **Enter** |
| Pick one file | Click it |
| Pick several files | Hold **Ctrl** and click each one |
| Pick a run of files | Click the first, hold **Shift**, click the last |
| Pick everything in the folder | Press **Ctrl+A** |

### Doing things

Select the files first, then:

| To do this | Click | or press |
|---|---|---|
| **Copy** to the other pane | **Copy** | **F5** |
| **Move** to the other pane (copy, then delete the original) | **Move** | **F6** |
| Make a new folder | **New folder** | **F7** |
| Rename | **Rename** | **F2** |
| Delete | **Delete** | **Del** |
| Refresh the list | the circular-arrow button above the list | **Ctrl+R** |

**Copy and Move always send files to the folder that is open in the other pane.** So before you copy,
open the folder you want the files to go to in the other pane.

Copy and Move ask first, for example *"Copy 'music-demo.nex' to Next D:/GAMES?"*. Check the destination
and click **OK** (or press **Enter**).

> **Note:** the PC app is fully drag-and-drop capable. You can drag files between the PC and Next
> panes in the app. You can also drag files to and from the app and Windows File Explorer. This is
> covered in [section 7](#7-worked-examples), Examples 5 and 6.

---

## 6. Finding your way around the Next app

This is the Next app during [Example 3](#example-3-fetch-a-file-from-the-pc-to-the-next-working-at-the-next):
two files marked on the PC are being fetched into the Next's `D:/GAMES` folder.

![The Next app, with numbered areas](images/next-app.png)

| | Area | What it is for |
|---|---|---|
| **(1)** | Top line | The NXFT version, the connection state (**Connected**), and the PC's address and name. On the right: how much data has come in and gone out, and the error count. |
| **(2)** | Next pane heading | **Next** and the folder open in the left pane, here `D:/GAMES`. `(drives)` means you are looking at the list of drives. |
| **(3)** | PC pane heading | **PC** and the folder open in the right pane, here `C:\Spectrum\Games`. The pane you are working in has the brighter heading; here it is the PC pane. |
| **(4)** | Next pane (left) | The files on the Next. Folders are white and marked `<DIR>`; files show their size. The grey bar is where the highlight will be when you switch back to this pane. |
| **(5)** | Highlight | The bright cyan bar is the file you are on. Its red writing means it is also marked. |
| **(6)** | Marked file | Files marked with **SPACE** are shown in yellow. **C** and **M** work on the marked files, or on the highlighted file if nothing is marked. |
| **(7)** | Item count | How many items each pane holds, and how many are marked (and their total size). |
| **(8)** | Job line | The copy that is running: job number, files done, percentage, a progress bar and the file being copied. |
| **(9)** | Message line | The latest message, for example *"Job 1 queued on the PC"*. Errors appear here in red. |
| **(10)** | Key line | A reminder of the keys. The capital letter in each word is the key to press (for example **K** for mKdir). |
| **(11)** | If a file exists | What happens when a copied file already exists: **skip**, **over** or **both**. Press **O** to change it ([section 9.3](#93-when-a-file-already-exists)). |

The **left pane is the Next** and the **right pane is the PC**. This is the other way round from the
PC app.

Sizes are shown in bytes up to 99999, then in K, then in M (so a 48K game shows as `49179`).

### Moving around

| To do this | Press |
|---|---|
| Move the highlight up and down | **Up** / **Down** arrow keys |
| Switch to the other pane | **Left** / **Right** arrow keys |
| Page up or down, jump to top or end | **SYMBOL SHIFT** with the arrow keys |
| Open a drive or folder | **ENTER** |
| Go back up one folder | **DELETE** |

### Choosing files

- To work on **one file**, just move the highlight onto it.
- To work on **several files**, move onto each one and press **SPACE** to mark it. Press **SPACE**
  again to unmark it.
- Press **A** to mark everything in the folder (press **A** again to unmark everything).

### Doing things

| To do this | Press |
|---|---|
| **Copy** to the other pane | **C** |
| **Move** to the other pane | **M** |
| Make a new folder | **K** |
| Rename | **R** |
| Delete | **D**, then **Y** to confirm |
| Refresh the lists | **F** |
| Stop the copy that is running | **X** |
| Choose what happens if a file already exists | **O** (see [section 9.3](#93-when-a-file-already-exists)) |
| Type the PC's address by hand | **P** |
| Quit | **BREAK**, then **Y** |

As on the PC, **C and M send files to the folder that is open in the other pane.** If the other pane
only shows the list of drives, the Next says *"Open a destination folder in the other pane first"*.
Open a drive or folder there and try again.

---

## 7. Worked examples

These examples use the same files throughout so you can follow along. Before you start:

1. On the PC, make a folder **`C:\Spectrum\Games`** and put a game file in it, for example
   **`C:\Spectrum\Games\newgame.tap`**.
2. On the Next, the examples use a folder called **`D:/GAMES`**. If you do not have one, Example 1 shows
   you how to make it.
3. Make sure the PC and Next are connected ([section 4](#4-connecting-the-pc-and-the-next)).

### Example 1: Send a file from the PC to the Next (working at the PC)

**Goal:** copy `C:\Spectrum\Games\newgame.tap` on the PC to `D:/GAMES` on the Next.

**Choose where it goes (right-hand pane, the Next):**

1. In the **right-hand pane**, double-click the Next's **`D:`** drive.
2. If you can see a folder called **`GAMES`**, double-click it and skip to step 5.
3. If not, click once in the right-hand pane's file list, then press **F7** (or click **New folder**).
   Type **`GAMES`** and press **Enter**.
4. Double-click the new **`GAMES`** folder. The path bar now reads **`D: > GAMES`**.

**Choose what to send (left-hand pane, the PC):**

5. In the **left-hand pane**, double-click **`C:`**, then **`Spectrum`**, then **`Games`**. The path bar
   reads **`C: > Spectrum > Games`**.
6. Click **`newgame.tap`** once to select it.

**Send it:**

7. Press **F5** (or click **Copy**).
8. A box asks *"Copy 'newgame.tap' to Next D:/GAMES?"*. Click **OK**.
9. Watch the **Transfers** tab at the bottom: a progress bar shows how far it has got and how fast it
   is going. The Next's screen shows the progress too.
10. When it finishes, the right-hand pane refreshes and **`newgame.tap`** appears in **`D: > GAMES`**.

The file is now on the Next at **`D:/GAMES/newgame.tap`**.

> **Shortcut:** instead of steps 6 and 7, you can drag **`newgame.tap`** from the left pane and drop
> it on the right pane.

### Example 2: Fetch a file from the Next to the PC (working at the PC)

**Goal:** copy `D:/GAMES/MYGAME.TAP` from the Next into `C:\Spectrum\Games` on the PC.
(Use any file you already have on the Next in place of `MYGAME.TAP`.)

**Choose where it goes (left-hand pane, the PC):**

1. In the **left-hand pane**, open **`C:`**, then **`Spectrum`**, then **`Games`**, so the path bar reads
   **`C: > Spectrum > Games`**.

**Choose what to fetch (right-hand pane, the Next):**

2. In the **right-hand pane**, open the Next's **`D:`** drive, then **`GAMES`**.
3. Click **`MYGAME.TAP`** once to select it.

**Fetch it:**

4. Press **F5** (or click **Copy**).
5. A box asks *"Copy 'MYGAME.TAP' to PC C:\Spectrum\Games?"*. Click **OK**.
6. Watch the **Transfers** tab. When it finishes, **`MYGAME.TAP`** appears in the left-hand pane.

The file is now on the PC at **`C:\Spectrum\Games\MYGAME.TAP`**. The original stays on the Next.

### Example 3: Fetch a file from the PC to the Next (working at the Next)

**Goal:** copy `C:\Spectrum\Games\newgame.tap` from the PC into `D:/GAMES` on the Next, using only the
Next's keyboard.

Check the PC app is running (it does the copying) and that the Next shows **Connected** on its top line.

**Choose where it goes (left pane, the Next):**

1. Press **Left** to make sure the **left pane** (Next) is the bright one.
2. If the pane shows `(drives)`, move the highlight to **`D:`** and press **ENTER**.
   If it is already in another folder, press **DELETE** until you reach `(drives)`, then open **`D:`**.
3. Move the highlight to **`GAMES`** and press **ENTER**. The heading now reads **`Next D:/GAMES`**.

**Choose what to fetch (right pane, the PC):**

4. Press **Right** to switch to the **right pane** (PC).
5. Open **`C:`**, then **`Spectrum`**, then **`Games`** (highlight each one and press **ENTER**).
   The heading reads **`PC C:\Spectrum\Games`**.
6. Move the highlight onto **`newgame.tap`**.

**Fetch it:**

7. Press **C**.
8. The message line shows **"Job 1 queued on the PC"**, then the progress. The PC app's Transfers tab
   shows the same job.
9. When it finishes, the Next shows **"Job 1 done: 1 file(s)"** and both panes refresh.
   **`newgame.tap`** is now in the left pane.

The file is now on the Next at **`D:/GAMES/newgame.tap`**. You can quit NXFT and load it as usual.

### Example 4: Send a file from the Next to the PC (working at the Next)

**Goal:** copy `D:/GAMES/MYGAME.TAP` from the Next into `C:\Spectrum\Games` on the PC, using only the
Next's keyboard.

**Choose where it goes (right pane, the PC):**

1. Press **Right** to switch to the **right pane** (PC).
2. Open **`C:`**, then **`Spectrum`**, then **`Games`**. The heading reads **`PC C:\Spectrum\Games`**.

**Choose what to send (left pane, the Next):**

3. Press **Left** to switch to the **left pane** (Next).
4. Open **`D:`**, then **`GAMES`**, so the heading reads **`Next D:/GAMES`**.
5. Move the highlight onto **`MYGAME.TAP`**.
   To send several files, press **SPACE** on each one to mark it.

**Send it:**

6. Press **C**.
7. Watch the progress on the message line. When it says **"Job ... done"**, the right pane shows
   **`MYGAME.TAP`**.

The file is now on the PC at **`C:\Spectrum\Games\MYGAME.TAP`**.

### Example 5: Drag a file from the PC app into a Windows folder

**Goal:** copy `D:/GAMES/MYGAME.TAP` from the Next straight into a normal Windows folder or onto the
desktop, without going through the left-hand pane.

1. On the PC, open **File Explorer** and go to the folder you want, for example **`C:\Spectrum\Backup`**
   (make it first if you need to).
2. Arrange the windows so you can see **both** the NXFT window and the File Explorer window.
3. In NXFT's **right-hand pane**, open the Next's **`D:`** drive, then **`GAMES`**.
4. Press and hold the left mouse button on **`MYGAME.TAP`**.
5. Still holding the button, move the mouse over the **File Explorer** window (or the desktop).
6. A small window called **"Copying from the Next"** appears with a progress bar. **Keep holding the
   mouse button** while it fills up.
7. When the progress window closes, let go of the mouse button over the Explorer window.
8. **`MYGAME.TAP`** appears in **`C:\Spectrum\Backup`**.

Good to know:

- To stop part-way, press **Esc** or click **Cancel** in the progress window. Nothing is dropped.
- Dragging out of the Next pane **always copies**. The file stays on the Next.
- You can drag folders and several files at once in the same way. Larger amounts take longer, so for
  big copies Example 2 is more comfortable (you do not have to hold the mouse button down).
- You can drag files out of the **left-hand pane** (PC) too. That behaves just like dragging between two
  Explorer windows.

### Example 6: Drag files from Windows into the PC app

1. Open the destination folder in one of NXFT's panes, for example the Next's **`D:/GAMES`** in the
   right-hand pane.
2. In **File Explorer**, select the files you want, for example in **`C:\Spectrum\Games`**.
3. Drag them from Explorer and drop them on NXFT's **right-hand pane**.
4. They are copied to **`D:/GAMES`** on the Next. The Transfers tab shows the progress.

To drop into a particular folder in the pane, drop the files directly on that folder's name.

---

## 8. Other things you can do

### Copying a whole folder

Select a folder instead of a file and copy it in the same way. Everything inside it is copied too.

### Moving instead of copying

**Move** (PC: **F6**, Next: **M**) copies the files and then deletes the originals. Use it when you
want to tidy up, not just make a copy.

### Making folders, renaming and deleting

These work on both machines, from either app:

- **New folder:** PC **F7**, Next **K**. Type the name and press **Enter**.
- **Rename:** PC **F2**, Next **R**. Type the new name and press **Enter**.
- **Delete:** PC **Del**, Next **D** then **Y**.

> **Take care when deleting on the Next.** Files deleted on the PC go to the Windows **Recycle Bin**, so
> you can get them back. Files deleted on the Next are **gone for good**: the Next has no Recycle Bin.
> The PC app asks you to confirm, and its "Cancel" button is the default for this reason.

### Several copies at once

You can start more copies while one is running. They wait in the **Transfers** tab and run one after
another. Copies started on the Next appear there too. Click **Clear finished** to tidy the list.

### Stopping a copy

- **On the PC:** click **Cancel** next to the job in the Transfers tab.
- **On the Next:** press **X**.

### Updating NXFT on the Next

When you get a new `NXFT.NEX`, you do not need the card reader any more:

1. Put the new **`NXFT.NEX`** somewhere on the PC, for example **`C:\NXFT\NXFT.NEX`**.
2. Connect as normal ([section 4](#4-connecting-the-pc-and-the-next)).
3. In the PC app, open **`C:\NXFT`** in the left pane and **`D:/NXFT`** (the Next's `D:` drive, folder
   `NXFT`) in the right pane.
4. Copy **`NXFT.NEX`** across (**F5**, then **OK**) and choose **Overwrite** when asked.
5. On the Next, quit NXFT (**BREAK**, **Y**) and start it again. The top line shows the new version.

### Odd file names

The Next cannot store some characters that Windows allows (and files bigger than 4 GB). NXFT handles this
for you: unusual characters in names become `_`, and files over 4 GB are skipped with a warning in the
Transfers tab.

---

## 9. Settings

### 9.1 PC app settings

Click the **gear** button at the top right of the PC app. Make your changes and click **OK**.
**Cancel** closes the window without changing anything.

For most people **the defaults are right**, and you will never need to change them. They are explained
here so you know what they do.

**Connection**

| Setting | Default | What it does | When to change it |
|---|---|---|---|
| **TCP port** | 2350 | The "door" on the PC that the Next knocks on. | Only if another program already uses 2350. If you change it, change `port=` on the Next to match ([9.4](#94-the-next-settings-file-optional)). Changing it disconnects the Next. |
| **Chunk size** | 4096 | How much data is sent in each piece. | Leave it at 4096. Smaller pieces make copies from the Next less reliable. |
| **Max baud** | 460800 | The top speed NXFT will try on the Wi-Fi link. NXFT starts slow, then speeds up by itself until it reaches this speed. | Choose **115200** if copies keep dropping out (slow but very steady). **2000000** can be faster but often stalls; 460800 usually finishes sooner overall. Takes effect the next time the Next connects. |
| **Read delay (ms)** | 0 | A short pause before each reply when copying from the Next. | Leave at 0 unless copies from the Next keep stalling. |

**Transfers**

| Setting | Default | What it does |
|---|---|---|
| **Verify each file with CRC-32 after copying** | Off | After each file is copied, the PC and Next both check that the copy is identical to the original. If it is not, the file is copied again. Slower (about 7 extra seconds per MB), but gives you peace of mind for important files. The Transfers tab shows how many files were verified. |

**Appearance**

| Setting | Default | What it does |
|---|---|---|
| **Theme** | System | **Light**, **Dark**, or **System** (follow Windows). |
| **Show hidden and system files** | Off | Shows files Windows normally hides. |

**Updates**

| Setting | Default | What it does |
|---|---|---|
| **Check for a new version at start-up** | On | When the PC app starts, it asks GitHub once whether a newer NXFT exists. Nothing about you or your files is sent. If there is one, a link such as **NXFT 1.0.0 is available** appears at the bottom right of the window; click it to open the download page. Download it as in [section 3.1](#31-download-nxft), replace `NextTransfer.exe`, then copy the new `NXFT.NEX` to the Next ([Updating NXFT on the Next](#updating-nxft-on-the-next)). |

The PC app remembers your settings, and the folder you were last in, between sessions.

### 9.2 The connection box and link speed

The connection box at the top left of the PC app shows whether the Next is connected and how fast the
link is running. Hover the mouse over it for more detail.

Next to it is a **circular-arrows button**. If the link has slowed itself down (for example after some
Wi-Fi interference), click this to let NXFT try the faster speeds again. It is greyed out while a copy is
running.

### 9.3 When a file already exists

**On the PC app**, if a file you are copying already exists in the destination, a window called
**"File already exists"** shows both files and asks what to do:

- **Overwrite:** replace the existing file with the new one.
- **Skip:** leave the existing file alone and do not copy this one.
- **Keep both:** copy the new file with a slightly different name, so you have both.
- **Cancel job:** stop the whole copy.

Tick **"Do the same for all remaining conflicts in this job"** to answer once for every file.

**On the Next**, there is no question window. Instead you choose in advance: press **O** to step through
the choices. The current choice is shown at the end of the key line at the bottom of the screen:

| Shown | Meaning |
|---|---|
| **skip** (the default) | Leave the existing file alone. |
| **over** | Overwrite the existing file. |
| **both** | Keep both files. |

### 9.4 The Next settings file (optional)

NXFT keeps a small settings file on the Next called **`NXFT.CFG`**, in the **`SYS`** folder of the
drive NXFT runs from (usually **`D:/SYS/NXFT.CFG`**; if NXFT runs from somewhere else, such as the GetIt
download folder, it still finds the file in `D:/SYS` or `C:/SYS`). It writes this file by itself,
and **most people never need to touch it**. You might use it if:

- The Next cannot find the PC by itself. NXFT saves the address you type with **P** here, so you only
  type it once.
- You changed the **TCP port** in the PC app.
- The Next freezes when NXFT starts (see [section 11](#11-if-something-goes-wrong)).

The file is plain text, one setting per line. The useful ones are:

```
ip=192.168.1.10
port=2350
drives=CD
```

| Line | Meaning |
|---|---|
| `ip=` | The PC's network address. |
| `port=` | Must match **TCP port** in the PC app's settings. |
| `drives=` | Only show these Next drives (for example `CD` for drives `C:` and `D:`). |

The easiest way to edit it is from the PC: copy it to the PC with NXFT, open it in **Notepad**, change it,
save it, and copy it back with **Overwrite**. NXFT notices the new file straight away.

---

## 10. How long will it take?

The Next's Wi-Fi module is much slower than a modern PC's. As a rough guide, at the normal settings:

| File size | Typical time |
|---|---|
| A 48K game (about 50 KB) | 2–3 seconds |
| 100 KB | about 4 seconds |
| 1 MB | about 45 seconds |
| 10 MB | about 7–8 minutes |

The first copy after connecting can be a little slower while NXFT works out the best speed.

Sometimes the Wi-Fi link drops out briefly in the middle of a copy. **You do not need to do anything:**
the Transfers tab shows *"Link lost: waiting for the Next to reconnect…"*, NXFT reconnects by itself
within about 20 seconds, and the copy **carries on from where it stopped**. You can keep using the PC
while large copies run.

---

## 11. If something goes wrong

### The Next cannot find the PC

The Next says *"No PC found (P = enter its IP)"* or *"PC app not answering (P = IP)"*.

1. Check the PC app is running and its right-hand pane says **"Waiting for a Next on TCP 2350"**.
2. Check the PC and Next are on the **same Wi-Fi network / router**.
3. Check Windows Firewall is allowing NXFT:
   1. Press the **Windows** key, type **firewall**, and open **Allow an app through Windows Firewall**.
   2. Click **Change settings**.
   3. Find **NextTransfer** in the list and make sure the **Private** box is ticked. Click **OK**.
4. If it still cannot find the PC, tell the Next the PC's address by hand:
   1. On the PC, press the **Windows** key, type **cmd** and press **Enter**.
   2. In the black window, type **`ipconfig`** and press **Enter**.
   3. Look for **IPv4 Address** under your Wi-Fi or Ethernet adapter. It looks like `192.168.1.10`.
   4. On the Next, press **P**, type that address, and press **ENTER**.

NXFT remembers the address, so next time it connects by itself.

### Other problems

| What you see | What to do |
|---|---|
| The Next shows a Wi-Fi error as soon as NXFT starts | Set up Wi-Fi in NextZXOS first (section 2), then start NXFT again. |
| *"Link lost"* and it does not come back | The PC app may have been closed, or the PC has gone to sleep. Start the PC app again; the Next reconnects by itself. |
| The Next freezes when NXFT starts, on *"Scanning X:"* | Add a `drives=` line to `D:/SYS/NXFT.CFG` that leaves out that letter (for example `drives=CD`). You will need the card reader to do this the first time. |
| *"Open a destination folder in the other pane first"* (Next) | The other pane is showing the list of drives. Open a drive or folder there first. |
| *"Not connected to the PC"* (Next) | Wait for **Connected** on the top line, or check the PC app is running. |
| A copy seems stuck | Big files take minutes (section 10). Check the speed shown in the Transfers tab. To stop it, click **Cancel** on the PC or press **X** on the Next. |
| Copies keep dropping out | In the PC app's Settings, set **Max baud** to **115200**. Slower, but very steady. |
| A Next drive shows 0 free space | A known limitation. Copies still work. |
| Copied files show today's date | A known limitation: original dates are not always carried across. |

### Reporting a problem

The PC app keeps a log. To find it, press **Windows + R**, type **`%APPDATA%\NXFT`** and press **Enter**.
Send the files **`app.log`** and **`perf.log`** from that folder along with a description of what happened.
(`app.log` holds the same messages as the **Log** tab at the bottom of the PC app.)
Please also say which versions you have: the PC app's is at the bottom left of its **Settings** window,
the Next app's on the Next's top line.

---

## 12. Quick reference

### PC app

| Action | Key |
|---|---|
| Switch pane | **Tab** |
| Open folder | **Enter** or double-click |
| Up one folder | **Backspace** |
| Select all | **Ctrl+A** |
| Copy to other pane | **F5** |
| Move to other pane | **F6** |
| New folder | **F7** |
| Rename | **F2** |
| Delete | **Del** |
| Refresh | **Ctrl+R** |
| Quit | **F10** |

### Next app

| Action | Key |
|---|---|
| Move highlight | **Up** / **Down** |
| Switch pane | **Left** / **Right** |
| Open folder | **ENTER** |
| Up one folder | **DELETE** |
| Mark / unmark file | **SPACE** |
| Mark all / none | **A** |
| Copy to other pane | **C** |
| Move to other pane | **M** |
| New folder | **K** |
| Rename | **R** |
| Delete | **D**, then **Y** |
| Refresh | **F** |
| Stop copy | **X** |
| If file exists: skip / over / both | **O** |
| Enter PC address | **P** |
| Quit | **BREAK**, then **Y** |

---

## 13. Document history

Each new version of this guide lists its changes here, newest first.

| Version | Published | Changes since the previous version |
|---|---|---|
| 1.1 | 5 December 2026 | New section 3.1, *Download NXFT*; later parts of section 3 renumbered. Update-check setting (9.1). Both apps now share one version number (0.9.8). |
| 1.0 | 1 December 2026 | First published version. |

"""Build the annotated screenshots used in docs/user-guide.md.

Usage (needs Pillow):
    python tools/guide_images.py <ROMFONT> [<PC capture>]

<ROMFONT> is the 768-byte Spectrum ROM font (characters 32-127), the same bytes NXFT copies from
ROM 0x3D00 (for example C:/CSpect/CRoad/code/ROMFONT.FNT). It is not kept in the repository.

The Next image is rendered from NXFT's own drawing rules (next/src/ui.c, next/src/tile.c): an 80x32
tilemap of 8x8 cells, the tilemap palette, the custom divider/bar glyphs. Each tile pixel becomes 2x4
image pixels, so the 640x256 tilemap keeps the 4:3 shape it has on screen (1280x1024).

The PC image is a capture of the real app connected to the simulator (docs/images/src/pc-app-raw.png),
which this script only annotates. Outputs go to docs/images/: next-app.png and pc-app.png are
annotated for the guide; next-app-clean.png and pc-app-clean.png carry no markers.
"""
from __future__ import annotations

import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parent.parent
IMAGES = ROOT / "docs" / "images"

COLS, ROWS = 80, 32
PANE_W, NAME_W = 39, 30
SX, SY = 2, 4                      # image pixels per tile pixel

# Palette pairs (paper, ink) in RRRGGGBB, in the order of the C_* colour numbers in nxft.h.
PALETTE = [
    (0x01, 0xB6), (0x01, 0xFF), (0x1F, 0x00), (0x01, 0xFC), (0x1F, 0x80), (0x0A, 0xFF),
    (0x00, 0x92), (0x00, 0xFC), (0x01, 0xE0), (0x49, 0xFF), (0x10, 0xFF), (0x01, 0x6D),
    (0xFC, 0x00), (0x02, 0xFF),
]
(C_NORMAL, C_DIR, C_CURSOR, C_SEL, C_CURSEL, C_TITLE, C_KEYS, C_KEYHI, C_ERROR, C_CURIDLE,
 C_BAR, C_DIM, C_PROMPT, C_HEAD) = range(14)
G_VLINE, G_BLOCK, G_SHADE = 1, 2, 3

CALLOUT_FILL = (214, 48, 49)


def rgb(v: int) -> tuple[int, int, int]:
    """Next 8-bit RRRGGGBB to 24-bit; the 9th (blue) bit is B1 | B0, as the hardware does."""
    r, g, b2 = v >> 5, (v >> 2) & 7, v & 3
    b = (b2 << 1) | (1 if b2 else 0)
    return r * 255 // 7, g * 255 // 7, b * 255 // 7


class Screen:
    """The tilemap: one (character, colour) per cell, drawn with NXFT's t_put / t_tail rules."""

    def __init__(self) -> None:
        self.cells = [[(32, C_NORMAL)] * COLS for _ in range(ROWS)]

    def put(self, row: int, col: int, colour: int, s: str, width: int) -> None:
        s = s[:width].ljust(width)
        for i, ch in enumerate(s):
            if col + i < COLS:
                self.cells[row][col + i] = (ord(ch) if 32 <= ord(ch) <= 127 else ord("?"), colour)

    def tail(self, row: int, col: int, colour: int, s: str, width: int) -> None:
        if len(s) > width:
            self.put(row, col, colour, "..", 2)
            s, col, width = s[len(s) - (width - 2):], col + 2, width - 2
        self.put(row, col, colour, s, width)

    def glyph(self, row: int, col: int, colour: int, tile: int) -> None:
        self.cells[row][col] = (tile, colour)

    def render(self, font: bytes) -> Image.Image:
        tiles = {G_VLINE: bytes([0x10] * 8), G_BLOCK: bytes([0xFF] * 8),
                 G_SHADE: bytes(0x55 if i & 1 else 0xAA for i in range(8))}
        img = Image.new("RGB", (COLS * 8 * SX, ROWS * 8 * SY))
        px = img.load()
        for r in range(ROWS):
            for c in range(COLS):
                ch, colour = self.cells[r][c]
                bits = font[(ch - 32) * 8:(ch - 32) * 8 + 8] if ch >= 32 else tiles.get(ch, bytes(8))
                paper, ink = (rgb(v) for v in PALETTE[colour])
                for y in range(8):
                    for x in range(8):
                        col = ink if bits[y] & (0x80 >> x) else paper
                        for dy in range(SY):
                            for dx in range(SX):
                                px[(c * 8 + x) * SX + dx, (r * 8 + y) * SY + dy] = col
        return img


def fmt_size(v: int) -> str:
    """tile.c fmt_size: bytes below 100000, then K, then M."""
    if v < 100000:
        return str(v)
    return f"{v >> 10}K" if v < 100000 * 1024 else f"{v >> 20}M"


def draw_pane(s: Screen, side: int, active: bool, path: str, entries: list, cur: int) -> None:
    """ui.c draw_pane. entries: (name, size or None for a folder, marked)."""
    col = 40 if side else 0
    head = C_HEAD if active else C_DIM
    s.put(1, col, head, " PC   " if side else " Next ", 6)
    s.tail(1, col + 6, head, path, PANE_W - 6)
    for r in range(26):
        if r >= len(entries):
            s.put(2 + r, col, C_NORMAL, "", PANE_W)
            continue
        name, size, sel = entries[r]
        if r == cur:
            c = (C_CURSEL if sel else C_CURSOR) if active else C_CURIDLE
        else:
            c = C_SEL if sel else (C_DIR if size is None else C_NORMAL)
        sz = "<DIR>" if size is None else fmt_size(size)
        n = len(sz)
        s.put(2 + r, col, c, " ", 1)
        s.put(2 + r, col + 1, c, name, NAME_W - 1)
        s.put(2 + r, col + NAME_W, c, "", 9 - n - 1)
        s.put(2 + r, col + PANE_W - 1 - n, c, sz, n + 1)


def next_screen(font: bytes) -> tuple[Image.Image, Screen]:
    """Example 3 of the guide, mid-copy: two marked PC files being fetched into D:/GAMES."""
    s = Screen()
    title = " NXFT.NEX 0.9.7 | Connected | PC 192.168.1.193:2350 MYPC"
    s.put(0, 0, C_TITLE, title, COLS)
    stats = "In 31K Out 4K Err 0 "
    s.put(0, COLS - len(stats), C_TITLE, stats, len(stats))

    nxt = [("ADVENTURE", None, False), ("ARCADE", None, False), ("MYGAME.TAP", 49179, False),
           ("PUZZLE.NEX", 118784, False), ("RACER.TAP", 47604, False), ("SPACE.SNA", 49179, False)]
    pc = [("Adventure", None, False), ("Arcade", None, False), ("maze.tap", 41210, False),
          ("music-demo.nex", 2621440, False), ("newgame.tap", 53248, True),
          ("puzzle.nex", 118784, False), ("racer.sna", 49179, True)]
    draw_pane(s, 0, False, "D:/GAMES", nxt, 0)
    draw_pane(s, 1, True, "C:\\Spectrum\\Games", pc, 4)

    s.put(28, 0, C_DIM, f" {len(nxt)} items", PANE_W)
    sel = sum(e[1] for e in pc if e[2])
    s.put(28, 40, C_DIM, f" {len(pc)} items, 2 selected ({fmt_size(sel)})", PANE_W)
    for r in range(1, 29):
        s.glyph(r, 39, C_DIM, G_VLINE)

    job = " Job 1  0/2 files  37%  "
    s.put(29, 0, C_NORMAL, job, len(job))
    for i in range(20):
        s.glyph(29, len(job) + i, C_BAR, G_BLOCK if i < 37 // 5 else G_SHADE)
    s.put(29, len(job) + 20, C_NORMAL, " ", 1)
    s.tail(29, len(job) + 21, C_NORMAL, "newgame.tap", COLS - len(job) - 21)

    s.put(30, 0, C_NORMAL, " ", 1)
    s.put(30, 1, C_NORMAL, "Job 1 queued on the PC", COLS - 1)

    col = 0
    for word in ["ENT open ", "DEL up ", "SPC sel ", "All ", "Copy ", "Move ", "Rename ", "mKdir ",
                 "Delete ", "reFresh ", "X stop ", "O:", "skip"]:
        for ch in word:
            s.put(31, col, C_KEYHI if "A" <= ch <= "Z" else C_KEYS, ch, 1)
            col += 1
    s.put(31, col, C_KEYS, "", COLS - col)
    return s.render(font), s


def font_at(size: int) -> ImageFont.FreeTypeFont:
    for name in ("segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"):
        try:
            return ImageFont.truetype(name, size)
        except OSError:
            continue
    return ImageFont.load_default()


def callout(d: ImageDraw.ImageDraw, x: int, y: int, n: int, r: int = 22) -> None:
    d.ellipse((x - r - 3, y - r - 3, x + r + 3, y + r + 3), fill="white")
    d.ellipse((x - r, y - r, x + r, y + r), fill=CALLOUT_FILL)
    d.text((x, y), str(n), fill="white", font=font_at(int(r * 1.25)), anchor="mm")


def annotate_next(img: Image.Image) -> Image.Image:
    """Bezel around the screen; numbered markers in the bezel, level with the rows they label."""
    m = 72
    out = Image.new("RGB", (img.width + 2 * m, img.height + 2 * 24), (40, 40, 44))
    out.paste(img, (m, 24))
    d = ImageDraw.Draw(out)
    cell_h = 8 * SY
    left = [(1, 0), (2, 1), (4, 4), (7, 28), (8, 29), (9, 30), (10, 31)]
    right = [(3, 1), (5, 6), (6, 8), (11, 31)]
    for n, row in left:
        callout(d, m // 2, 24 + row * cell_h + cell_h // 2, n, 20)
    for n, row in right:
        callout(d, img.width + m + m // 2, 24 + row * cell_h + cell_h // 2, n, 20)
    return out


def clean_pc(img: Image.Image) -> Image.Image:
    """The capture with the simulator's SIM-x drive label blanked; a real Next shows its own."""
    img = img.copy()
    ImageDraw.Draw(img).rectangle((1064, 152, 1190, 186), fill=img.getpixel((1150, 168)))
    return img


def annotate_pc(img: Image.Image) -> Image.Image:
    """Markers placed in free space beside each area of the 1882x1141 capture."""
    img = clean_pc(img)
    d = ImageDraw.Draw(img)
    marks = [
        (1, 420, 50), (2, 800, 89), (3, 1045, 89), (4, 1830, 132), (5, 330, 168), (6, 440, 222),
        (7, 815, 168), (8, 470, 660), (9, 1400, 660), (10, 560, 761), (11, 330, 820),
        (12, 1010, 988), (13, 1215, 1115),
    ]
    for n, x, y in marks:
        callout(d, x, y, n)
    return img


def main(font_path: str, pc_raw: str | None = None) -> None:
    font = Path(font_path).read_bytes()
    if len(font) != 768:
        raise SystemExit(f"{font_path}: expected 768 bytes, got {len(font)}")
    IMAGES.mkdir(parents=True, exist_ok=True)
    img, _ = next_screen(font)
    raw = Path(pc_raw) if pc_raw else IMAGES / "src" / "pc-app-raw.png"
    pc = Image.open(raw).convert("RGB")
    outputs = {
        "next-app.png": annotate_next(img), "next-app-clean.png": img,
        "pc-app.png": annotate_pc(pc), "pc-app-clean.png": clean_pc(pc),
    }
    for name, image in outputs.items():
        image.save(IMAGES / name, optimize=True)
        print("wrote", IMAGES / name)


if __name__ == "__main__":
    main(*sys.argv[1:])

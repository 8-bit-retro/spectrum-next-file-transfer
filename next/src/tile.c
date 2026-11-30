/*
 * NXFT - 80x32 tilemap text screen (hardware tilemap, text mode: 1-bit tiles, 2 colours per cell).
 *
 * The tilemap and font are in page 11 (bank 5 + 0x2000), which is mapped into slot 3 only while
 * drawing; the work page is mapped back afterwards. Strings drawn must therefore be in main RAM.
 *
 * nextreg 0x6B = 0xC8: tilemap on, 80x32, attributes on, text mode. Each cell is two bytes: tile index,
 * attribute. In text mode attribute bits 7:1 are a palette offset; a tile pixel selects colour
 * (offset << 1) | pixel, so palette pair k = paper at 2k, ink at 2k+1. The ULA display is switched off
 * (nextreg 0x68 bit 7); its memory holds tx_frame.
 */
#include <string.h>
#include "nxft.h"

#define TMAP ((uint8_t *)0x6000)
#define TDEF ((uint8_t *)0x7400)
#define MAP_TILES() reg_write(0x53, 11)
#define ROM_FONT ((const uint8_t *)0x3D00)   /* chars 32..127 */

/* RRRGGGBB pairs: paper, ink. 0xE3 is the global transparency colour and must not appear. */
static const uint8_t palette[14 * 2] = {
    0x01, 0xB6,   /* C_NORMAL  grey on navy */
    0x01, 0xFF,   /* C_DIR     white on navy */
    0x1F, 0x00,   /* C_CURSOR  black on cyan */
    0x01, 0xFC,   /* C_SEL     yellow on navy */
    0x1F, 0x80,   /* C_CURSEL  dark red on cyan */
    0x0A, 0xFF,   /* C_TITLE   white on teal */
    0x00, 0x92,   /* C_KEYS    grey on black */
    0x00, 0xFC,   /* C_KEYHI   yellow on black */
    0x01, 0xE0,   /* C_ERROR   red on navy */
    0x49, 0xFF,   /* C_CURIDLE white on grey (cursor of the inactive pane) */
    0x10, 0xFF,   /* C_BAR     white on green */
    0x01, 0x6D,   /* C_DIM     dim grey on navy */
    0xFC, 0x00,   /* C_PROMPT  black on yellow */
    0x02, 0xFF,   /* C_HEAD    white on blue */
};

static uint8_t saved_68;

void t_init(void)
{
    uint8_t i;

    MAP_TILES();
    /* Font: tiles 32..127 from the ROM, 0..31 blank except a few line/block glyphs. */
    memset(TDEF, 0, 32 * 8);
    memcpy(TDEF + 32 * 8, ROM_FONT, 96 * 8);
    memset(TDEF + G_VLINE * 8, 0x10, 8);
    memset(TDEF + G_BLOCK * 8, 0xFF, 8);
    for (i = 0; i < 8; ++i)
        TDEF[G_SHADE * 8 + i] = (i & 1) ? 0x55 : 0xAA;

    MAP_WORK();
    for (i = 0; i < ROWS; ++i)
        t_put(i, 0, C_NORMAL, "", COLS);

    reg_write(0x43, 0x30);              /* write the first tilemap palette, auto-increment */
    reg_write(0x40, 0);
    for (i = 0; i < sizeof palette; ++i)
        reg_write(0x41, palette[i]);

    reg_write(0x6E, 0x20);              /* tilemap at bank 5 + 0x2000 (page 11) */
    reg_write(0x6F, 0x34);              /* tile definitions at bank 5 + 0x3400 */
    reg_write(0x2F, 0);                 /* no scroll */
    reg_write(0x30, 0);
    reg_write(0x31, 0);
    reg_write(0x1C, 0x08);              /* reset the tilemap clip index, full window */
    reg_write(0x1B, 0);
    reg_write(0x1B, 159);
    reg_write(0x1B, 0);
    reg_write(0x1B, 255);
    reg_write(0x4A, 0x01);              /* fallback colour = navy */
    saved_68 = reg_read(0x68);
    reg_write(0x68, saved_68 | 0x80);   /* ULA display off */
    reg_write(0x6B, 0xC8);
}

void t_exit(void)
{
    reg_write(0x6B, 0x00);
    /* Leave a clean ULA screen for NextZXOS: black ink on white paper. */
    memset((void *)0x4000, 0, 6144);
    memset((void *)0x5800, 0x38, 768);
    reg_write(0x68, saved_68 & 0x7F);
}

void t_put(uint8_t row, uint8_t col, uint8_t colour, const char *s, uint8_t width)
{
    uint8_t *p = TMAP + ((uint16_t)row * COLS + col) * 2;
    uint8_t a = colour << 1;
    uint8_t c;

    MAP_TILES();
    while (width--) {
        c = (uint8_t)*s;
        if (c)
            ++s;
        else
            c = ' ';
        if (c < 32 || c > 127)
            c = '?';
        *p++ = c;
        *p++ = a;
    }
    MAP_WORK();
}

void t_tail(uint8_t row, uint8_t col, uint8_t colour, const char *s, uint8_t width)
{
    uint16_t n = strlen(s);
    if (n > width) {
        t_put(row, col, colour, "..", 2);
        s += n - (width - 2);
        col += 2;
        width -= 2;
    }
    t_put(row, col, colour, s, width);
}

void t_glyph(uint8_t row, uint8_t col, uint8_t colour, uint8_t tile)
{
    uint8_t *p = TMAP + ((uint16_t)row * COLS + col) * 2;
    MAP_TILES();
    p[0] = tile;
    p[1] = colour << 1;
    MAP_WORK();
}

char *str_cpy(char *dst, const char *src)
{
    while ((*dst = *src++) != 0)
        ++dst;
    return dst;
}

char *fmt_u32(char *dst, uint32_t v)
{
    char tmp[10];
    uint8_t n = 0;
    do {
        tmp[n++] = (char)('0' + (uint8_t)(v % 10));
        v /= 10;
    } while (v);
    while (n)
        *dst++ = tmp[--n];
    *dst = 0;
    return dst;
}

char *fmt_ip(char *dst, const uint8_t *ip)
{
    uint8_t i;
    for (i = 0; i < 4; ++i) {
        if (i)
            *dst++ = '.';
        dst = fmt_u32(dst, ip[i]);
    }
    return dst;
}

char *fmt_size(char *dst, uint32_t v)
{
    if (v < 100000UL)
        return fmt_u32(dst, v);
    if (v < 100000UL * 1024) {
        dst = fmt_u32(dst, v >> 10);
        *dst++ = 'K';
    } else {
        dst = fmt_u32(dst, v >> 20);
        *dst++ = 'M';
    }
    *dst = 0;
    return dst;
}

/*
 * NXFT - minimal ULA status screen (32 x 24, ROM character set) and keyboard input.
 * Phase 5 replaces this with the 80-column tilemap browser.
 */
#include <string.h>
#include "nxft.h"

#define ROM_FONT ((const uint8_t *)0x3D00)   /* 48K ROM character set, chars 32..127 */
#define ATTR_BASE ((uint8_t *)0x5800)

__sfr __at 0xFE ULA_FE;
__sfr __banked __at 0xFEFE KEYS_FEFE;
__sfr __banked __at 0x7FFE KEYS_7FFE;
__sfr __banked __at 0xF7FE KEYS_F7FE;
__sfr __banked __at 0xEFFE KEYS_EFFE;
__sfr __banked __at 0xBFFE KEYS_BFFE;

/* Screen rows */
#define ROW_TITLE   0
#define ROW_STATUS  6
#define ROW_STATS1  9
#define ROW_STATS2  10
#define ROW_STATS3  11
#define ROW_EVENT   14
#define ROW_ERROR   17
#define ROW_HELP    23

struct stats stats;

static void put_char(uint8_t row, uint8_t col, uint8_t ch)
{
    const uint8_t *glyph;
    uint8_t *dst;
    uint8_t i;

    if (ch < 32 || ch > 127)
        ch = '?';
    glyph = ROM_FONT + (uint16_t)(ch - 32) * 8;
    dst = (uint8_t *)(0x4000u | ((uint16_t)(row & 0x18) << 8) | ((uint16_t)(row & 7) << 5) | col);
    for (i = 0; i < 8; ++i) {
        *dst = *glyph++;
        dst += 256;
    }
}

static void set_attr(uint8_t row, uint8_t attr)
{
    memset(ATTR_BASE + (uint16_t)row * 32, attr, 32);
}

void scr_line(uint8_t row, const char *s)
{
    uint8_t col = 0;
    while (col < 32 && *s)
        put_char(row, col++, (uint8_t)*s++);
    while (col < 32)
        put_char(row, col++, ' ');
}

void scr_init(void)
{
    /* Border black; white ink on black paper. */
    ULA_FE = 0;
    memset((void *)0x4000, 0, 6144);
    memset(ATTR_BASE, 0x07, 768);
    set_attr(ROW_TITLE, 0x4F);       /* bright white on blue */
    set_attr(ROW_STATUS, 0x46);      /* bright yellow */
    set_attr(ROW_ERROR, 0x42);       /* bright red */
    set_attr(ROW_HELP, 0x05);        /* cyan */
    scr_line(ROW_TITLE, " " NXFT_APP_VERSION "  Next <-> PC");
    scr_line(ROW_HELP, "BREAK (CAPS+SPACE) quits");
}

void scr_status(const char *s) { scr_line(ROW_STATUS, s); }
void scr_event(const char *s) { scr_line(ROW_EVENT, s); }
void scr_error(const char *s) { scr_line(ROW_ERROR, s); }

/* Rows 2..4 are free-form information lines used by main.c. */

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

void scr_stats(void)
{
    char buf[40];
    char *p;

    p = str_cpy(buf, "Requests ");
    p = fmt_u32(p, stats.requests);
    p = str_cpy(p, "  CRC errs ");
    fmt_u32(p, stats.crc_errors);
    scr_line(ROW_STATS1, buf);

    p = str_cpy(buf, "In  ");
    p = fmt_u32(p, stats.bytes_in);
    str_cpy(p, " bytes");
    scr_line(ROW_STATS2, buf);

    p = str_cpy(buf, "Out ");
    p = fmt_u32(p, stats.bytes_out);
    p = str_cpy(p, " bytes  Retries ");
    fmt_u32(p, stats.retries);
    scr_line(ROW_STATS3, buf);
}

/* ---- keyboard ---- */

uint8_t key_break(void)
{
    /* CAPS SHIFT: port 0xFEFE bit 0; SPACE: port 0x7FFE bit 0 (active low). */
    return !(KEYS_FEFE & 1) && !(KEYS_7FFE & 1);
}

/* Direct matrix scan (no ROM system variables): digits, '.', DELETE (12), ENTER (13). */
static uint8_t key_scan(void)
{
    static const char row_f7[5] = { '1', '2', '3', '4', '5' };
    static const char row_ef[5] = { '0', '9', '8', '7', '6' };
    uint8_t caps = !(KEYS_FEFE & 1);
    uint8_t r, i;

    r = KEYS_F7FE;
    for (i = 0; i < 5; ++i)
        if (!(r & (1 << i)))
            return (uint8_t)row_f7[i];
    r = KEYS_EFFE;
    for (i = 0; i < 5; ++i)
        if (!(r & (1 << i)))
            return (i == 0 && caps) ? 12 : (uint8_t)row_ef[i];
    if (!(KEYS_BFFE & 1))
        return 13;
    r = KEYS_7FFE;
    if (!(r & 2) && !(r & 4))   /* SYMBOL SHIFT + M */
        return '.';
    return 0;
}

uint8_t key_get(void)
{
    static uint8_t held;
    uint8_t k = key_scan();
    if (k == held)
        return 0;
    held = k;
    return k;
}

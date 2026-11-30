/*
 * NXFT - 8K pages from NextZXOS (IDE_BANK) and the pane store.
 *
 * Slot 3 (0x6000-0x7FFF) normally holds the work page (rx_frame and path buffers). The pane store
 * swaps its own pages into slot 3 and always maps the work page back before returning.
 * Page 11 (bank 5 upper half, BASIC's memory) holds the tilemap while NXFT runs: its contents are
 * copied to a saved page first and copied back on exit, and MMU3 = 11 is restored.
 *
 * Pane store, PANE_PAGES pages per pane. Page 0 starts with the index, u16 per entry:
 *   bit 15 selected, bits 14..13 page, bits 12..0 offset of the record in that page.
 * Records: attr u8, size u32, nlen u8, name[nlen] (no NUL). They follow the index in page 0
 * and fill pages 1.. completely.
 */
#include <string.h>
#include "nxft.h"

#define PANE_PAGES 4
#define SLOT ((uint8_t *)0x6000)
#define IDX ((uint16_t *)0x6000)
#define IDX_BYTES (MAX_ENTRIES * 2)
#define SEL_BIT 0x8000u
#define MAP(p) reg_write(0x53, (p))

uint8_t work_page;
static uint8_t pages[2][PANE_PAGES];
static uint8_t allocated;
static uint8_t alloc_list[2 + 2 * PANE_PAGES];   /* work, saved page 11, panes */
static uint16_t count[2];
static uint8_t put_page[2];
static uint16_t put_off[2];

static char nbuf[256];          /* the name being inserted, in main RAM (slot 3 changes underneath) */
static uint8_t nlen;

/*
 * IDE_BANK ($01BD) through M_P3DOS: H = 0 (ZX RAM), L = reason (1 alloc, 3 free), E = page.
 * NextZXOS needs the stack below 0xBFE0 for these calls, so a temporary one is used (TEMP_SP).
 */
static uint16_t saved_sp_bank;

uint16_t bank_alloc(void) __naked
{
    __asm
        push ix
        push iy
        ld (_saved_sp_bank),sp
        ld sp,TEMP_SP
        ld hl,0x0001
        exx
        ld de,0x01BD
        ld c,7
        rst 0x08
        defb 0x94
        ld sp,(_saved_sp_bank)
        pop iy
        pop ix
        ld h,0
        ld l,e
        ret c
        ld hl,0xFFFF
        ret
    __endasm;
}

void bank_free(uint8_t page) __z88dk_fastcall __naked
{
    (void)page;
    __asm
        push ix
        push iy
        ld (_saved_sp_bank),sp
        ld sp,TEMP_SP
        ld e,l
        ld hl,0x0003
        exx
        ld de,0x01BD
        ld c,7
        rst 0x08
        defb 0x94
        ld sp,(_saved_sp_bank)
        pop iy
        pop ix
        ret
    __endasm;
}

/* Copies page src to page dst through slot 3, 4K at a time, bouncing through tx_frame. */
static void copy_page(uint8_t src, uint8_t dst)
{
    uint8_t half;
    for (half = 0; half < 2; ++half) {
        MAP(src);
        memcpy(tx_frame, SLOT + half * 0x1000, 0x1000);
        MAP(dst);
        memcpy(SLOT + half * 0x1000, tx_frame, 0x1000);
    }
}

uint8_t mem_init(void)
{
    uint16_t p;
    uint8_t i;

    for (i = 0; i < sizeof alloc_list; ++i) {
#ifdef NXFT_FIXED_PAGES
        p = 0x60 + i;           /* emulator builds only: CSpect's esxDOS has no IDE_BANK */
#else
        p = bank_alloc();
        if (p > 0xFF)
            return 0;
#endif
        alloc_list[allocated++] = (uint8_t)p;
    }
    work_page = alloc_list[0];
    memcpy(pages, alloc_list + 2, sizeof pages);
    copy_page(11, alloc_list[1]);
    MAP_WORK();
    st_clear(0);
    st_clear(1);
    return 1;
}

void mem_exit(void)
{
    if (allocated == sizeof alloc_list)
        copy_page(alloc_list[1], 11);
    MAP(11);
#ifdef NXFT_FIXED_PAGES
    allocated = 0;
#else
    while (allocated)
        bank_free(alloc_list[--allocated]);
#endif
}

void st_clear(uint8_t pane)
{
    count[pane] = 0;
    put_page[pane] = 0;
    put_off[pane] = IDX_BYTES;
}

uint16_t st_count(uint8_t pane)
{
    return count[pane];
}

static uint16_t idx(uint8_t pane, uint16_t i)
{
    MAP(pages[pane][0]);
    return IDX[i];
}

/* Maps the record's page; returns a pointer to it. */
static uint8_t *rec(uint8_t pane, uint16_t v)
{
    MAP(pages[pane][(v >> 13) & 3]);
    return SLOT + (v & 0x1FFF);
}

static uint8_t upper(uint8_t c)
{
    return (c >= 'a' && c <= 'z') ? c - 32 : c;
}

/* <0 if (dir, nbuf) sorts before record r: folders first, then case-insensitive name. */
static int8_t cmp_new(uint8_t dir, const uint8_t *r)
{
    uint8_t rdir = r[0] & 0x10, rl = r[5], i, a, b;
    const uint8_t *rn = r + 6;

    if (dir != rdir)
        return dir ? -1 : 1;
    for (i = 0; i < nlen && i < rl; ++i) {
        a = upper((uint8_t)nbuf[i]);
        b = upper(rn[i]);
        if (a != b)
            return a < b ? -1 : 1;
    }
    return nlen < rl ? -1 : (nlen > rl ? 1 : 0);
}

uint8_t st_add(uint8_t pane, uint8_t attr, uint32_t size, const char *name, uint8_t sorted)
{
    uint16_t n = count[pane], lo, hi, mid, v;
    uint8_t *r, dir = attr & 0x10;
    uint8_t pg = put_page[pane];
    uint16_t off = put_off[pane];

    /* The caller's name may live in the work page: copy it out first. */
    nlen = (uint8_t)(strlen(name) > 255 ? 255 : strlen(name));
    memcpy(nbuf, name, nlen);

    if (n >= MAX_ENTRIES)
        return 0;
    if (off + 6 + nlen > 0x2000) {
        if (++pg >= PANE_PAGES)
            return 0;
        off = 0;
    }

    r = rec(pane, ((uint16_t)pg << 13) | off);
    r[0] = attr;
    *(uint32_t *)(r + 1) = size;
    r[5] = nlen;
    memcpy(r + 6, nbuf, nlen);
    v = ((uint16_t)pg << 13) | off;
    put_page[pane] = pg;
    put_off[pane] = off + 6 + nlen;

    /* Binary insertion: first position whose record sorts after the new one. */
    lo = n;
    if (sorted) {
        lo = 0;
        hi = n;
        while (lo < hi) {
            mid = (lo + hi) >> 1;
            if (cmp_new(dir, rec(pane, idx(pane, mid))) < 0)
                hi = mid;
            else
                lo = mid + 1;
        }
    }
    MAP(pages[pane][0]);
    if (lo < n)
        memmove(&IDX[lo + 1], &IDX[lo], (n - lo) * 2);
    IDX[lo] = v;
    count[pane] = n + 1;
    MAP_WORK();
    return 1;
}

void st_get(uint8_t pane, uint16_t i, struct ent *e)
{
    uint16_t v = idx(pane, i);
    uint8_t *r = rec(pane, v);
    e->sel = (v & SEL_BIT) ? 1 : 0;
    e->attr = r[0];
    e->size = *(uint32_t *)(r + 1);
    e->nlen = r[5];
    memcpy(e->name, r + 6, r[5]);
    e->name[r[5]] = 0;
    MAP_WORK();
}

uint8_t st_sel(uint8_t pane, uint16_t i)
{
    uint8_t s = (idx(pane, i) & SEL_BIT) ? 1 : 0;
    MAP_WORK();
    return s;
}

void st_set_sel(uint8_t pane, uint16_t i, uint8_t on)
{
    MAP(pages[pane][0]);
    if (on)
        IDX[i] |= SEL_BIT;
    else
        IDX[i] &= ~SEL_BIT;
    MAP_WORK();
}

uint16_t st_find(uint8_t pane, const char *name)
{
    uint16_t i;
    uint8_t *r, l;

    l = (uint8_t)strlen(name);
    memcpy(nbuf, name, l);
    for (i = 0; i < count[pane]; ++i) {
        r = rec(pane, idx(pane, i));
        if (r[5] == l && memcmp(r + 6, nbuf, l) == 0) {
            MAP_WORK();
            return i;
        }
    }
    MAP_WORK();
    return 0xFFFF;
}

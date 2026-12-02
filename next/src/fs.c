/*
 * NXFT - file system helpers over the NextZXOS esxDOS API (z88dk <arch/zxn/esxdos.h> wrappers).
 * Encodes DRIVES / LIST / STAT payloads straight into the reply buffer.
 */
#include <string.h>
#include <errno.h>
#include <arch/zxn/esxdos.h>
#include "nxft.h"

#define NO_HANDLE 0xFF

static struct esx_dirent_lfn __at(W_DIRENT) dirent;
static uint8_t list_handle = NO_HANDLE;
static char __at(W_LISTPATH) list_path[256];
static uint16_t list_pos;        /* entries (excluding . and ..) already sent */
static uint8_t list_pending;     /* dirent holds an entry not yet sent */

uint8_t fs_error(void)
{
    switch (errno) {
    case ESX_ENOENT:
        return E_NOTFOUND;
    case ESX_EEXIST:
        return E_EXISTS;
    case ESX_EACCES:
    case ESX_ERDONLY:
        return E_ACCESS;
    case ESX_ENOSPC:
        return E_DISKFULL;
    case ESX_EPATH:
    case ESX_EINVAL:
    case ESX_ENAMETOOLONG:
    case ESX_ENODRV:
    case ESX_ENOTDIR:
    case ESX_EISDIR:
        return E_BADPATH;
    case ESX_EDIRINUSE:
        return E_NOTEMPTY;
    case ESX_EINUSE:
        return E_BUSY;
    default:
        return E_IO;
    }
}

/* F_GETFREE ($B1) with an explicit drive letter in A. Returns free 512-byte blocks, 0 on error. */
static uint32_t getfree_drive(uint8_t letter) __z88dk_fastcall __naked
{
    (void)letter;
    __asm
        ld a,l
        rst 0x08
        defb 0xB1
        jr c,gf_fail
        ld l,e
        ld h,d
        ld e,c
        ld d,b
        ret
    gf_fail:
        ld hl,0
        ld e,l
        ld d,h
        ret
    __endasm;
}

/*
 * +3DOS DOS_SET_MESSAGE ($014E) through M_P3DOS: HL = 0 disables ALERT prompts ("drive not ready -
 * retry/cancel"), otherwise re-enables them with HL as the ALERT routine. Returns the previous routine.
 * Without this, probing an unmapped drive letter waits for a key behind our screen.
 * NextZXOS 128K calls need the stack below 0xBFE0, so a temporary one is used (TEMP_SP).
 */
static uint16_t saved_sp;

uint16_t p3_set_message(uint16_t alert) __z88dk_fastcall __naked
{
    (void)alert;
    __asm
        ld a,h
        or l
        jr z,sm_set             ; A = 0: disable
        ld a,0xFF               ; A = FF: enable with HL
    sm_set:
        ld (_saved_sp),sp
        ld sp,TEMP_SP
        exx
        ld de,0x014E
        ld c,7
        rst 0x08
        defb 0x94
        ld sp,(_saved_sp)
        ret
    __endasm;
}

static uint8_t *put_u16(uint8_t *p, uint16_t v)
{
    *(uint16_t *)p = v;
    return p + 2;
}

static uint8_t *put_u32(uint8_t *p, uint32_t v)
{
    *(uint32_t *)p = v;
    return p + 4;
}

static uint8_t *put_entry(uint8_t *p, uint8_t attr, uint32_t size, const struct dos_tm *tm, const char *name, uint8_t nlen)
{
    *p++ = attr & 0x37;
    p = put_u32(p, (attr & 0x10) ? 0 : size);
    p = put_u16(p, tm ? tm->date : 0);
    p = put_u16(p, tm ? tm->time : 0);
    *p++ = nlen;
    memcpy(p, name, nlen);
    return p + nlen;
}

static uint8_t name_len(const char *s)
{
    uint16_t n = strlen(s);
    return n > 255 ? 255 : (uint8_t)n;
}

/*
 * Drives are scanned once at start-up and cached: F_GETFREE can take seconds on a large FAT32
 * card, far longer than the PC's per-request timeout. Free space is therefore a start-up snapshot.
 */
struct drive {
    uint8_t letter;
    uint32_t free_kib;
};
static struct drive drives[16];
static uint8_t drive_count;

static void fmt_secs(char *p, uint16_t frames)
{
    p = fmt_u32(p, frames / FPS);
    *p++ = '.';
    *p++ = (char)('0' + (frames % FPS) * 10 / FPS);
    *p++ = 's';
    *p = 0;
}

/*
 * NextZXOS IDE_DOS_MAPPING ($00F7) through M_P3DOS: L = drive letter, BC = 18-byte description buffer
 * (must lie in 0x4000-0xBFE0: P3_MAPBUF; BSS is above 0xBFE0).
 * Returns MAP_YES / MAP_NO, or MAP_FAIL if the call is unavailable (e.g. esxDOS in an emulator).
 */
#define MAP_NO   0
#define MAP_YES  1
#define MAP_FAIL 0xFF

static uint8_t drive_mapping(uint8_t letter) __z88dk_fastcall __naked
{
    (void)letter;
    __asm
        ld (_saved_sp),sp
        ld sp,TEMP_SP
        ld h,0
        ld bc,P3_MAPBUF
        exx                     ; H'L' = letter, B'C' = buffer
        ld de,0x00F7
        ld c,7
        rst 0x08
        defb 0x94
        ld sp,(_saved_sp)       ; flags kept: Fc = 0 failed, Fz = 1 not mapped
        ld l,0xFF
        ret nc
        ld l,0
        ret z
        inc l
        ret
    __endasm;
}

/* Safe to touch: mapped, or C:/D: when the mapping cannot be read (an unmapped letter never returns). */
uint8_t fs_drive_ok(uint8_t letter) __z88dk_fastcall
{
    uint8_t m = drive_mapping(letter);
    if (m == MAP_FAIL)
        return letter == 'C' || letter == 'D';
    return m;
}

static uint8_t drive_wanted(uint8_t letter)
{
    if (cfg_drives[0]) {
        if (!strchr(cfg_drives, letter) && !strchr(cfg_drives, letter + 32))
            return 0;
    } else if (letter == 'M') {
        return 0;               /* RAM disk: only when listed in "drives=" */
    }
    return fs_drive_ok(letter);
}

void fs_scan_drives(void)
{
    static char root[] = "A:/";
    char line[40];
    char summary[40];
    char *s, *p;
    uint8_t letter, h;
    uint16_t t0, t;

    drive_count = 0;
    s = str_cpy(summary, "Drives");
    /* A: and B: are +3DOS floppy letters: probing them on real hardware never returns. Other letters
       are probed only if NextZXOS reports them mapped (and, if set, listed in NXFT.CFG "drives="). */
    for (letter = 'C'; letter <= 'P'; ++letter) {
        if (!drive_wanted(letter))
            continue;
        root[0] = letter;
        p = str_cpy(line, "Scanning ");
        str_cpy(p, root);
        scr_event(line);
        t_put(ROWS / 2 + 1, 0, C_NORMAL, line, COLS);   /* the UI is not up yet: show a stall */

        t0 = FRAMES;
        h = esx_f_opendir(root);
        t = FRAMES - t0;
        if (h == NO_HANDLE) {
            if (t > FPS) {             /* report slow probes of missing drives */
                *s++ = ' ';
                *s++ = (char)letter;
                *s++ = '-';
                fmt_secs(s, t);
                s += strlen(s);
            }
            continue;
        }
        esx_f_closedir(h);

        p = str_cpy(line, "Free space ");
        str_cpy(p, root);
        scr_event(line);
        t0 = FRAMES;
        drives[drive_count].letter = letter;
        drives[drive_count].free_kib = getfree_drive(letter) >> 1;   /* 512-byte blocks -> KiB */
        t = FRAMES - t0;
        ++drive_count;

        if (s - summary < 31 - 7) {
            *s++ = ' ';
            *s++ = (char)letter;
            *s++ = ':';
            fmt_secs(s, t);
            s += strlen(s);
        }
        scr_event(summary);
    }
    *s = 0;
    scr_event(summary);
}

uint8_t fs_drive_count(void)
{
    return drive_count;
}

uint8_t fs_drive_letter(uint8_t i)
{
    return drives[i].letter;
}

uint16_t fs_drives(uint8_t *out)
{
    uint8_t *p = out + 1;
    uint8_t i;

    for (i = 0; i < drive_count; ++i) {
        *p++ = drives[i].letter;
        *p++ = (drives[i].letter == 'M') ? 0x04 : 0x00;   /* M: is the NextZXOS RAM disk */
        p = put_u32(p, 0);                                  /* total size: not available from the API */
        p = put_u32(p, drives[i].free_kib);
        *p++ = 0;                                           /* no label */
    }
    out[0] = drive_count;
    return (uint16_t)(p - out);
}

void fs_list_reset(void)
{
    if (list_handle != NO_HANDLE)
        esx_f_closedir(list_handle);
    list_handle = NO_HANDLE;
    list_pending = 0;
}

static uint8_t read_next(void)
{
    const char *n;
    for (;;) {
        if (esx_f_readdir(list_handle, &dirent) != 1)
            return 0;
        n = (const char *)dirent.name;
        if (n[0] == '.' && (n[1] == 0 || (n[1] == '.' && n[2] == 0)))
            continue;
        return 1;
    }
}

uint8_t fs_list(const char *path, uint16_t offset, uint8_t *out, uint16_t *len)
{
    uint8_t *p = out + 2;
    uint16_t budget = MAX_PAYLOAD - 2;
    uint8_t count = 0, more = 0, nlen;
    struct esx_dirent_slice *slice;

    if (list_handle == NO_HANDLE || offset != list_pos || strcmp(path, list_path) != 0) {
        fs_list_reset();
        list_handle = esx_f_opendir_ex(path, ESX_DIR_USE_LFN);
        if (list_handle == NO_HANDLE)
            return fs_error();
        strcpy(list_path, path);
        list_pos = 0;
        while (list_pos < offset && read_next())
            ++list_pos;
    }

    for (;;) {
        if (!list_pending) {
            if (!read_next()) {
                fs_list_reset();
                break;
            }
            list_pending = 1;
        }
        nlen = name_len((const char *)dirent.name);
        if (count == 255 || (uint16_t)(10 + nlen) > budget) {
            more = 1;
            break;
        }
        slice = esx_slice_dirent(&dirent);
        p = put_entry(p, dirent.attr, slice->size, &slice->time, (const char *)dirent.name, nlen);
        budget -= 10 + nlen;
        list_pending = 0;
        ++list_pos;
        ++count;
    }

    out[0] = more;
    out[1] = count;
    *len = (uint16_t)(p - out);
    return 0;
}

static uint8_t same_name(const char *a, const char *b)
{
    char x, y;
    do {
        x = *a++;
        y = *b++;
        if (x >= 'a' && x <= 'z')
            x -= 32;
        if (y >= 'a' && y <= 'z')
            y -= 32;
        if (x != y)
            return 0;
    } while (x);
    return 1;
}

static uint8_t stat_in_parent(const char *path, const char *leaf, uint8_t *out, uint16_t *len)
{
    static char __at(W_PARENT) parent[256];
    uint16_t plen = (uint16_t)(leaf - path);
    uint8_t h, found = 0;
    struct esx_dirent_slice *slice;

    if (plen == 0 || plen > sizeof parent - 1)
        return E_BADPATH;
    memcpy(parent, path, plen);
    parent[plen] = 0;                 /* keeps the trailing '/', e.g. "D:/" or "D:/GAMES/" */
    if (plen > 3 && parent[plen - 1] == '/')
        parent[plen - 1] = 0;         /* "D:/GAMES" */

    fs_list_reset();                  /* dirent is shared with the LIST cache */
    h = esx_f_opendir_ex(parent, ESX_DIR_USE_LFN);
    if (h == NO_HANDLE)
        return fs_error();
    while (esx_f_readdir(h, &dirent) == 1) {
        if (same_name((const char *)dirent.name, leaf)) {
            slice = esx_slice_dirent(&dirent);
            *len = (uint16_t)(put_entry(out, dirent.attr, slice->size, &slice->time,
                                        (const char *)dirent.name, name_len((const char *)dirent.name)) - out);
            found = 1;
            break;
        }
    }
    esx_f_closedir(h);
    return found ? 0 : E_NOTFOUND;
}

uint8_t fs_stat(const char *path, uint8_t *out, uint16_t *len)
{
    static struct esx_stat st;
    const char *leaf = path;
    const char *s;

    for (s = path; *s; ++s)
        if (*s == '/' || *s == ':')
            leaf = s + 1;

    if (*leaf == 0) {
        /* Drive root, e.g. "C:/" - FAT has no directory entry for it. */
        *len = (uint16_t)(put_entry(out, 0x10, 0, 0, "", 0) - out);
        return 0;
    }
    if (esx_f_stat(path, &st) != NO_HANDLE) {
        *len = (uint16_t)(put_entry(out, st.attr, st.size, &st.time, leaf, name_len(leaf)) - out);
        return 0;
    }
    /* F_STAT fails on directories under NextZXOS: find the leaf in its parent instead. */
    return stat_in_parent(path, leaf, out, len);
}

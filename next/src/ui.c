/*
 * NXFT - dual-pane browser: Next (left) | PC (right).
 *
 * The PC pane is filled by PC_DRIVES / PC_LIST upcalls; PC files are changed by PC_MKDIR / PC_RENAME /
 * PC_DELETE upcalls; copy and move are JOB upcalls that the PC's transfer engine runs, reporting back
 * with STATUS. Next-side SD work (listing, mkdir, rename, delete) runs as a "task" in small steps:
 * while connected only between receiving a request and replying to it (main.c), so no bytes arrive
 * while the SD card is busy; offline it runs freely.
 */
#include <string.h>
#include <errno.h>
#include <arch/zxn/esxdos.h>
#include "nxft.h"

#define LIST_TOP  2
#define LIST_ROWS 26
#define ROW_FOOT  28
#define ROW_JOB   29
#define ROW_MSG   30
#define ROW_KEYS  31
#define PANE_W    39
#define NAME_W    (PANE_W - 9)

#define D_TITLE 0x01
#define D_PANE0 0x02
#define D_PANE1 0x04
#define D_FOOT  0x08
#define D_JOB   0x10
#define D_MSG   0x20
#define D_KEYS  0x40
#define D_ALL   0x7F

#define P_NONE  0
#define P_TEXT  1
#define P_YESNO 2

#define NO_HANDLE 0xFF

struct pane {
    uint8_t side;
    uint8_t loading;
    uint8_t failed;
    uint16_t cur, top;
    uint16_t nsel;
    uint32_t selbytes;
    uint16_t keep;              /* cursor to restore after a reload (when no focus name) */
    char path[256];
};

uint8_t link_up;
struct stats stats;

static struct pane __at(U_PANES) panes[2];
static uint8_t active;
static struct ent __at(U_ENT) e;
static uint8_t dirty = D_ALL;
static uint8_t quit;

static char link_text[40];
static char pc_text[40];
static char __at(U_MSG) msg[80];
static uint8_t msg_colour;

static uint8_t policy = 2;      /* JOB conflict: 1 overwrite, 2 skip, 3 keep both */

static uint8_t prompt;
static const char *prompt_label;
static void (*prompt_ok)(void);
static char __at(U_EDIT) edit[256];
static char __at(U_ASK) ask[80];   /* yes/no question */

/* The U_* areas in nxft.h are sized for these. */
typedef char u_panes_fit[(sizeof panes <= U_ENT - U_PANES) ? 1 : -1];
typedef char u_ent_fit[(sizeof e <= U_EDIT - U_ENT) ? 1 : -1];
static uint8_t edit_len, edit_max;

static uint16_t job_id;
static uint8_t job_active;
static uint16_t job_fdone, job_ftotal;
static uint32_t job_bdone, job_btotal;
static char job_name[64];
static uint8_t refresh_pending;

static uint8_t ip_ready;
static uint8_t ip_entered[4];

static uint8_t (*task)(void);
static uint8_t focus_pane = 0xFF;

#define FOCUS ((char *)W_FOCUS)
#define DPATH ((char *)W_DPATH)
#define TMP_A ((char *)W_PATH_A)   /* free for a task step: rpc.c decodes into them only afterwards */
#define TMP_B ((char *)W_PATH_B)
static struct esx_dirent_lfn __at(W_UDIRENT) ud;

static void load(uint8_t pn);

/* ------------------------------------------------------------------ messages */

static void set_msg(const char *s, uint8_t colour)
{
    uint8_t n = (uint8_t)(strlen(s) > 79 ? 79 : strlen(s));
    memcpy(msg, s, n);
    msg[n] = 0;
    msg_colour = colour;
    dirty |= D_MSG;
}

void scr_event(const char *s) { set_msg(s, C_NORMAL); }
void scr_error(const char *s) { set_msg(s, C_ERROR); }

void scr_status(const char *s)
{
    ui_link_text(s);
}

void ui_link_text(const char *s)
{
    uint8_t n = (uint8_t)(strlen(s) > 39 ? 39 : strlen(s));
    memcpy(link_text, s, n);
    link_text[n] = 0;
    dirty |= D_TITLE;
}

void ui_pc_text(const char *s)
{
    uint8_t n = (uint8_t)(strlen(s) > 39 ? 39 : strlen(s));
    memcpy(pc_text, s, n);
    pc_text[n] = 0;
    dirty |= D_TITLE;
}

void ui_stats(void)
{
    dirty |= D_TITLE;
}

static void error_payload(const uint8_t *p, uint16_t len)
{
    char s[80];
    uint8_t n;
    if (!p || len < 2) {
        scr_error("No answer from the PC");
        return;
    }
    n = p[1] > 78 ? 78 : p[1];
    if (2 + n > len)
        n = (uint8_t)(len - 2);
    memcpy(s, p + 2, n);
    s[n] = 0;
    scr_error(n ? s : err_text(p[0]));
}

/* ------------------------------------------------------------------ paths */

static char sep(uint8_t side)
{
    return side == SIDE_PC ? '\\' : '/';
}

/* dst = dir + sep + name (dst may be dir). 0 if too long. */
static uint8_t join(char *dst, const char *dir, const char *name, char s)
{
    uint16_t dl = strlen(dir), nl = strlen(name);
    if (dl + nl + 2 > 255)
        return 0;
    memmove(dst, dir, dl);
    if (dl && dst[dl - 1] != s)
        dst[dl++] = s;
    memcpy(dst + dl, name, nl + 1);
    return 1;
}

/* Cuts the last component off p into FOCUS. A root ("C:/") becomes "" (drive list). */
static void parent(char *p, char s)
{
    uint16_t n = strlen(p);
    if (n <= 3) {
        FOCUS[0] = p[0];
        FOCUS[1] = ':';
        FOCUS[2] = 0;
        p[0] = 0;
        return;
    }
    if (p[n - 1] == s)
        p[--n] = 0;
    while (n && p[n - 1] != s)
        --n;
    strcpy(FOCUS, p + n);
    p[n <= 3 ? 3 : n - 1] = 0;
}

static uint8_t valid_name(const char *s)
{
    if (!*s || (s[0] == '.' && (!s[1] || (s[1] == '.' && !s[2]))))
        return 0;
    for (; *s; ++s)
        if (strchr("\\/:*?\"<>|", *s))
            return 0;
    return 1;
}

static uint8_t *put_str(uint8_t *p, const char *s)
{
    uint8_t n = (uint8_t)strlen(s);
    *p++ = n;
    memcpy(p, s, n);
    return p + n;
}

/* The items an operation applies to: the selection, or the cursor entry if nothing is selected. */
static uint8_t marked(struct pane *p, uint8_t pn, uint16_t i)
{
    return p->nsel ? st_sel(pn, i) : (i == p->cur);
}

/* ------------------------------------------------------------------ drawing */

static void draw_title(void)
{
    char buf[128];
    char *p = str_cpy(buf, " " NXFT_APP_VERSION " | ");
    p = str_cpy(p, link_text);
    if (pc_text[0]) {
        p = str_cpy(p, " | ");
        p = str_cpy(p, pc_text);
    }
    t_put(0, 0, C_TITLE, buf, COLS);
    p = str_cpy(buf, "In ");
    p = fmt_size(p, stats.bytes_in);
    p = str_cpy(p, " Out ");
    p = fmt_size(p, stats.bytes_out);
    p = str_cpy(p, " Err ");
    p = fmt_u32(p, stats.crc_errors + stats.retries);
    if (stats.mmu_fixes) {
        p = str_cpy(p, " MMU ");
        p = fmt_u32(p, stats.mmu_fixes);
    }
    *p++ = ' ';
    *p = 0;
    t_put(0, (uint8_t)(COLS - (p - buf)), C_TITLE, buf, (uint8_t)(p - buf));
}

static void draw_pane(uint8_t pn)
{
    struct pane *p = &panes[pn];
    uint8_t col = pn ? 40 : 0, r, c, n;
    uint16_t i, count = st_count(pn);
    char sz[10];

    t_put(1, col, pn == active ? C_HEAD : C_DIM, pn ? " PC   " : " Next ", 6);
    t_tail(1, col + 6, pn == active ? C_HEAD : C_DIM, p->path[0] ? p->path : "(drives)", PANE_W - 6);

    for (r = 0; r < LIST_ROWS; ++r) {
        i = p->top + r;
        if (i >= count) {
            t_put(LIST_TOP + r, col, C_NORMAL, "", PANE_W);
            continue;
        }
        st_get(pn, i, &e);
        if (i == p->cur)
            c = pn == active ? (e.sel ? C_CURSEL : C_CURSOR) : C_CURIDLE;
        else
            c = e.sel ? C_SEL : ((e.attr & 0x10) ? C_DIR : C_NORMAL);
        if (!p->path[0])
            sz[0] = 0;
        else if (e.attr & 0x10)
            str_cpy(sz, "<DIR>");
        else
            fmt_size(sz, e.size);
        n = (uint8_t)strlen(sz);
        t_put(LIST_TOP + r, col, c, " ", 1);
        t_put(LIST_TOP + r, col + 1, c, e.name, NAME_W - 1);
        t_put(LIST_TOP + r, col + NAME_W, c, "", 9 - n - 1);
        t_put(LIST_TOP + r, col + PANE_W - 1 - n, c, sz, n + 1);
    }
}

static void draw_foot(void)
{
    char buf[48];
    char *s;
    uint8_t pn;
    struct pane *p;

    for (pn = 0; pn < 2; ++pn) {
        p = &panes[pn];
        if (p->loading) {
            s = str_cpy(buf, " Loading... ");
            fmt_u32(s, st_count(pn));
        } else if (pn == SIDE_PC && !link_up) {
            str_cpy(buf, " Not connected");
        } else if (p->failed) {
            str_cpy(buf, " Cannot read this folder");
        } else {
            s = buf;
            *s++ = ' ';
            s = fmt_u32(s, st_count(pn));
            s = str_cpy(s, st_count(pn) >= MAX_ENTRIES ? "+ items" : " items");
            if (p->nsel) {
                s = str_cpy(s, ", ");
                s = fmt_u32(s, p->nsel);
                s = str_cpy(s, " selected (");
                s = fmt_size(s, p->selbytes);
                str_cpy(s, ")");
            }
        }
        t_put(ROW_FOOT, pn ? 40 : 0, C_DIM, buf, PANE_W);
    }
    for (pn = 1; pn <= ROW_FOOT; ++pn)
        t_glyph(pn, 39, C_DIM, G_VLINE);
}

static void draw_job(void)
{
    char buf[COLS + 1];
    char *p;
    uint32_t a = job_bdone, b = job_btotal;
    uint8_t i, fill, pct;

    if (!job_active) {
        t_put(ROW_JOB, 0, C_NORMAL, "", COLS);
        return;
    }
    while (b > 0x00FFFFFFUL) {
        a >>= 8;
        b >>= 8;
    }
    pct = b ? (uint8_t)(a * 100 / b) : 0;
    p = str_cpy(buf, " Job ");
    p = fmt_u32(p, job_id);
    p = str_cpy(p, "  ");
    p = fmt_u32(p, job_fdone);
    *p++ = '/';
    p = fmt_u32(p, job_ftotal);
    p = str_cpy(p, " files  ");
    p = fmt_u32(p, pct);
    p = str_cpy(p, "%  ");
    t_put(ROW_JOB, 0, C_NORMAL, buf, (uint8_t)(p - buf));
    i = (uint8_t)(p - buf);
    fill = pct / 5;
    for (pct = 0; pct < 20; ++pct)
        t_glyph(ROW_JOB, i + pct, C_BAR, pct < fill ? G_BLOCK : G_SHADE);
    t_put(ROW_JOB, i + 20, C_NORMAL, " ", 1);
    t_tail(ROW_JOB, i + 21, C_NORMAL, job_name, (uint8_t)(COLS - i - 21));
}

static void draw_msg(void)
{
    char buf[COLS + 1];
    char *p;
    if (prompt) {
        p = str_cpy(buf, " ");
        p = str_cpy(p, prompt_label);
        if (prompt == P_TEXT) {
            *p++ = ' ';
            *p = 0;
            t_put(ROW_MSG, 0, C_PROMPT, buf, (uint8_t)(p - buf));
            t_tail(ROW_MSG, (uint8_t)(p - buf), C_PROMPT, edit, (uint8_t)(COLS - 1 - (p - buf)));
            t_glyph(ROW_MSG, (uint8_t)((p - buf) + (edit_len < COLS - 2 - (p - buf) ? edit_len : COLS - 2 - (p - buf))),
                    C_PROMPT, '_');
            return;
        }
        t_put(ROW_MSG, 0, C_PROMPT, buf, COLS);
        return;
    }
    t_put(ROW_MSG, 0, msg_colour, " ", 1);
    t_put(ROW_MSG, 1, msg_colour, msg, COLS - 1);
}

static void draw_keys(void)
{
    /* Upper-case letters are the keys (highlighted). Exactly 80 columns with the longest policy. */
    static const char *const keys[] = {
        "ENT open ", "DEL up ", "SPC sel ", "All ", "Copy ", "Move ", "Rename ", "mKdir ", "Delete ",
        "reFresh ", "X stop ", "O:"
    };
    static const char *const pol[4] = { "", "over", "skip", "both" };
    uint8_t col = 0, i;
    const char *s;
    char c[2];

    c[1] = 0;
    for (i = 0; i <= sizeof keys / sizeof keys[0]; ++i) {
        s = i < sizeof keys / sizeof keys[0] ? keys[i] : pol[policy];
        for (; *s && col < COLS; ++s, ++col) {
            c[0] = *s;
            t_put(ROW_KEYS, col, (*s >= 'A' && *s <= 'Z') ? C_KEYHI : C_KEYS, c, 1);
        }
    }
    if (col < COLS)
        t_put(ROW_KEYS, col, C_KEYS, "", COLS - col);
}

static void render(void)
{
    if (dirty & D_TITLE)
        draw_title();
    if (dirty & D_PANE0)
        draw_pane(0);
    if (dirty & D_PANE1)
        draw_pane(1);
    if (dirty & D_FOOT)
        draw_foot();
    if (dirty & D_JOB)
        draw_job();
    if (dirty & D_MSG)
        draw_msg();
    if (dirty & D_KEYS)
        draw_keys();
    dirty = 0;
}

/* ------------------------------------------------------------------ cursor */

static void pane_dirty(uint8_t pn)
{
    dirty |= (pn ? D_PANE1 : D_PANE0) | D_FOOT;
}

static void clamp(struct pane *p, uint16_t count)
{
    if (p->cur >= count)
        p->cur = count ? count - 1 : 0;
    if (p->cur < p->top)
        p->top = p->cur;
    if (p->cur >= p->top + LIST_ROWS)
        p->top = p->cur - LIST_ROWS + 1;
}

static void move(int16_t delta)
{
    struct pane *p = &panes[active];
    uint16_t count = st_count(active);
    int16_t c = (int16_t)p->cur + delta;
    if (!count)
        return;
    if (c < 0)
        c = 0;
    if (c >= (int16_t)count)
        c = (int16_t)count - 1;
    p->cur = (uint16_t)c;
    clamp(p, count);
    pane_dirty(active);
}

/* ------------------------------------------------------------------ loading */

static void loaded(uint8_t pn)
{
    struct pane *p = &panes[pn];
    uint16_t i;

    p->loading = 0;
    p->cur = p->keep;
    if (focus_pane == pn) {
        i = st_find(pn, FOCUS);
        if (i != 0xFFFF)
            p->cur = i;
        focus_pane = 0xFF;
    }
    p->top = p->cur > LIST_ROWS / 2 ? p->cur - LIST_ROWS / 2 : 0;
    clamp(p, st_count(pn));
    pane_dirty(pn);
}

/* -- Next: listing task, one directory entry per step -- */

static uint8_t list_h = NO_HANDLE;

static uint8_t task_list(void)
{
    const char *n;
    struct esx_dirent_slice *sl;

    if (list_h == NO_HANDLE) {
        list_h = esx_f_opendir_ex(panes[0].path, ESX_DIR_USE_LFN);
        if (list_h == NO_HANDLE) {
            scr_error(err_text(fs_error()));
            panes[0].failed = 1;
            loaded(0);
            return 1;
        }
        return 0;
    }
    if (esx_f_readdir(list_h, &ud) != 1) {
        esx_f_closedir(list_h);
        list_h = NO_HANDLE;
        loaded(0);
        return 1;
    }
    n = (const char *)ud.name;
    if (n[0] == '.' && (n[1] == 0 || (n[1] == '.' && n[2] == 0)))
        return 0;
    sl = esx_slice_dirent(&ud);
    if (!st_add(0, ud.attr, (ud.attr & 0x10) ? 0 : sl->size, n, 1)) {
        esx_f_closedir(list_h);
        list_h = NO_HANDLE;
        scr_error("Folder too large: only the first part is shown");
        loaded(0);
        return 1;
    }
    if ((st_count(0) & 31) == 0)
        dirty |= D_FOOT;
    return 0;
}

/* -- PC: PC_DRIVES / PC_LIST upcalls -- */

static uint16_t pc_offset;

static uint16_t build_none(uint8_t *out)
{
    (void)out;
    return 0;
}

static uint16_t build_pc_list(uint8_t *out)
{
    *(uint16_t *)out = pc_offset;
    return (uint16_t)(put_str(out + 2, panes[1].path) - out);
}

static void pc_failed(const uint8_t *p, uint16_t len)
{
    error_payload(p, len);
    panes[1].failed = link_up;
    loaded(1);
}

static void done_pc_drives(uint8_t ok, const uint8_t *p, uint16_t len)
{
    uint8_t n, i;
    const uint8_t *end = p + len;

    if (!ok) {
        pc_failed(p, len);
        return;
    }
    n = *p++;
    for (i = 0; i < n && p + 11 <= end; ++i) {
        e.name[0] = (char)p[0];
        e.name[1] = ':';
        e.name[2] = 0;
        st_add(1, 0x10, 0, e.name, 0);
        p += 11 + p[10];
    }
    loaded(1);
}

static void done_pc_list(uint8_t ok, const uint8_t *p, uint16_t len)
{
    uint8_t more, n, i, nl;
    const uint8_t *end = p + len;

    if (!ok) {
        if (pc_offset == 0 && panes[1].path[0] && p && len && p[0] == E_NOTFOUND) {
            /* Folder gone (e.g. after reconnecting): fall back to the drive list. */
            panes[1].path[0] = 0;
            load(1);
            return;
        }
        pc_failed(p, len);
        return;
    }
    more = p[0];
    n = p[1];
    p += 2;
    for (i = 0; i < n && p + 10 <= end; ++i) {
        nl = p[9];
        if (p + 10 + nl > end)
            break;
        memcpy(e.name, p + 10, nl);
        e.name[nl] = 0;
        if (!st_add(1, p[0], *(const uint32_t *)(p + 1), e.name, 0)) {
            scr_error("Folder too large: only the first part is shown");
            more = 0;
            break;
        }
        p += 10 + nl;
    }
    dirty |= D_FOOT;
    if (more) {
        pc_offset += n;
        up_request(MT_PC_LIST, build_pc_list, done_pc_list, 10, 0);
        return;
    }
    loaded(1);
}

static void load(uint8_t pn)
{
    struct pane *p = &panes[pn];
    uint8_t i;

    st_clear(pn);
    p->cur = p->top = 0;
    p->nsel = 0;
    p->selbytes = 0;
    p->failed = 0;
    p->loading = 1;
    pane_dirty(pn);

    if (pn == SIDE_NEXT) {
        if (!p->path[0]) {
            for (i = 0; i < fs_drive_count(); ++i) {
                e.name[0] = (char)fs_drive_letter(i);
                e.name[1] = ':';
                e.name[2] = 0;
                st_add(0, 0x10, 0, e.name, 0);
            }
            loaded(0);
            return;
        }
        if (list_h != NO_HANDLE) {
            esx_f_closedir(list_h);
            list_h = NO_HANDLE;
        }
        task = task_list;
        return;
    }
    if (!link_up) {
        p->loading = 0;
        return;
    }
    if (!p->path[0]) {
        up_request(MT_PC_DRIVES, build_none, done_pc_drives, 5, 0);
    } else {
        pc_offset = 0;
        up_request(MT_PC_LIST, build_pc_list, done_pc_list, 10, 0);
    }
}

/* Reload keeping the cursor on the same name. */
static void reload(uint8_t pn)
{
    struct pane *p = &panes[pn];
    p->keep = p->cur;
    if (st_count(pn) && focus_pane == 0xFF) {
        st_get(pn, p->cur, &e);
        strcpy(FOCUS, e.name);
        focus_pane = pn;
    }
    load(pn);
}

static uint8_t busy(void)
{
    return task != 0 || up_pending() != 0;
}

uint8_t task_busy(void)
{
    return task != 0;
}

void task_run(uint8_t frames)
{
    uint16_t t0 = FRAMES;
    while (task && (uint16_t)(FRAMES - t0) < frames)
        if (task())
            task = 0;
}

/* ------------------------------------------------------------------ Next-side changes */

static uint16_t op_i;            /* next store index for multi-item operations */
static uint8_t op_toplen;        /* delete: length of the item's own path */
static uint16_t op_done;

static uint8_t task_mkdir(void)
{
    if (esx_f_mkdir(DPATH) == 0xFF)
        scr_error(err_text(fs_error()));
    fs_list_reset();
    focus_pane = 0;
    load(0);
    return 0;                    /* load() replaced the task with the listing */
}

static uint8_t task_rename(void)
{
    join(TMP_B, panes[0].path, edit, '/');
    if (esx_f_rename(DPATH, TMP_B) == 0xFF)
        scr_error(err_text(fs_error()));
    else
        strcpy(FOCUS, edit);
    fs_list_reset();
    focus_pane = 0;
    load(0);
    return 0;
}

static void op_finish(uint8_t pn, const char *verb)
{
    char s[40];
    char *p = str_cpy(s, verb);
    p = fmt_u32(p, op_done);
    str_cpy(p, " item(s)");
    if (msg_colour != C_ERROR)
        scr_event(s);
    fs_list_reset();
    panes[pn].keep = panes[pn].cur;
    load(pn);
}

/* Next delete, one SD operation per step, one directory handle open at a time:
 * DPATH = current target. A folder is emptied depth-first by descending into its first entry. */
static uint8_t task_delete(void)
{
    struct pane *p = &panes[0];
    uint8_t h, found;
    const char *n;

    if (!DPATH[0]) {
        while (op_i < st_count(0) && !marked(p, 0, op_i))
            ++op_i;
        if (op_i >= st_count(0)) {
            op_finish(0, "Deleted ");
            return 0;
        }
        st_get(0, op_i++, &e);
        join(DPATH, p->path, e.name, '/');
        op_toplen = (uint8_t)strlen(DPATH);
        if (!(e.attr & 0x10)) {
            if (esx_f_unlink(DPATH) == 0xFF)
                goto fail;
            ++op_done;
            DPATH[0] = 0;
        }
        return 0;
    }

    h = esx_f_opendir_ex(DPATH, ESX_DIR_USE_LFN);
    if (h == NO_HANDLE)
        goto fail;
    found = 0;
    while (esx_f_readdir(h, &ud) == 1) {
        n = (const char *)ud.name;
        if (n[0] == '.' && (n[1] == 0 || (n[1] == '.' && n[2] == 0)))
            continue;
        found = 1;
        break;
    }
    esx_f_closedir(h);
    if (!found) {
        if (esx_f_rmdir(DPATH) == 0xFF)
            goto fail;
        if (strlen(DPATH) <= op_toplen) {
            ++op_done;
            DPATH[0] = 0;
        } else {
            parent(DPATH, '/');
        }
        return 0;
    }
    if (!join(DPATH, DPATH, (const char *)ud.name, '/'))
        goto fail;
    if (!(ud.attr & 0x10)) {
        if (esx_f_unlink(DPATH) == 0xFF)
            goto fail;
        parent(DPATH, '/');
    }
    return 0;

fail:
    strcpy(TMP_A, err_text(fs_error()));
    str_cpy(TMP_A + strlen(TMP_A), ": ");
    strcat(TMP_A, DPATH);
    scr_error(TMP_A);
    DPATH[0] = 0;
    op_finish(0, "Deleted ");
    return 0;
}

/* ------------------------------------------------------------------ PC-side changes (upcalls) */

static uint16_t build_dpath(uint8_t *out)
{
    return (uint16_t)(put_str(out, DPATH) - out);
}

static uint16_t build_rename(uint8_t *out)
{
    uint8_t *p = put_str(out, DPATH);
    join(TMP_A, panes[1].path, edit, '\\');
    return (uint16_t)(put_str(p, TMP_A) - out);
}

static void done_pc_change(uint8_t ok, const uint8_t *p, uint16_t len)
{
    if (!ok)
        error_payload(p, len);
    else
        strcpy(FOCUS, edit);
    focus_pane = 1;
    load(1);
}

static uint8_t next_pc_delete(void);

static void done_pc_delete(uint8_t ok, const uint8_t *p, uint16_t len)
{
    if (!ok) {
        error_payload(p, len);
        op_finish(1, "Deleted ");
        return;
    }
    ++op_done;
    if (!next_pc_delete())
        op_finish(1, "Deleted ");
}

static uint8_t next_pc_delete(void)
{
    struct pane *p = &panes[1];
    while (op_i < st_count(1) && !marked(p, 1, op_i))
        ++op_i;
    if (op_i >= st_count(1))
        return 0;
    st_get(1, op_i++, &e);
    join(DPATH, p->path, e.name, '\\');
    up_request(MT_PC_DELETE, build_dpath, done_pc_delete, 60, 1);
    return 1;
}

/* ------------------------------------------------------------------ jobs */

static uint8_t job_op, job_src;

static uint16_t build_job(uint8_t *out)
{
    struct pane *s = &panes[job_src];
    struct pane *d = &panes[job_src ^ 1];
    uint8_t *p = out, *count, n = 0;
    uint16_t i, total = st_count(job_src);

    *p++ = job_op;
    *p++ = s->side;
    *p++ = d->side;
    p = put_str(p, d->path);
    count = p++;
    for (i = 0; i < total && n < 255; ++i) {
        if (!marked(s, job_src, i))
            continue;
        st_get(job_src, i, &e);
        join(TMP_A, s->path, e.name, sep(s->side));
        if (p + 2 + strlen(TMP_A) > out + MAX_PAYLOAD - 1) {
            scr_error("Too many items: only the first part was sent");
            break;
        }
        p = put_str(p, TMP_A);
        ++n;
    }
    *count = n;
    *p++ = policy;
    return (uint16_t)(p - out);
}

static void done_job(uint8_t ok, const uint8_t *p, uint16_t len)
{
    char s[40];
    char *q;
    if (!ok) {
        error_payload(p, len);
        return;
    }
    q = str_cpy(s, "Job ");
    q = fmt_u32(q, *(const uint16_t *)p);
    str_cpy(q, " queued on the PC");
    scr_event(s);
}

static uint16_t build_cancel(uint8_t *out)
{
    *(uint16_t *)out = job_id;
    return 2;
}

static void done_cancel(uint8_t ok, const uint8_t *p, uint16_t len)
{
    if (!ok)
        error_payload(p, len);
}

void ui_job_status(uint16_t id, uint16_t fdone, uint16_t ftotal, uint32_t bdone, uint32_t btotal, const char *name, uint8_t state)
{
    char s[80];
    char *p;
    uint8_t n = (uint8_t)(strlen(name) > 63 ? 63 : strlen(name));

    job_id = id;
    job_fdone = fdone;
    job_ftotal = ftotal;
    job_bdone = bdone;
    job_btotal = btotal;
    memcpy(job_name, name, n);
    job_name[n] = 0;
    job_active = state == 0;
    dirty |= D_JOB;
    if (state) {
        p = str_cpy(s, "Job ");
        p = fmt_u32(p, id);
        if (state == 1) {
            p = str_cpy(p, " done: ");
            p = fmt_u32(p, fdone);
            str_cpy(p, " file(s)");
            scr_event(s);
        } else {
            p = str_cpy(p, state == 3 ? " cancelled " : " failed: ");
            str_cpy(p, job_name);
            scr_error(s);
        }
        refresh_pending = 1;
    }
}

/* ------------------------------------------------------------------ commands */

static void start_prompt(uint8_t kind, const char *label, void (*ok)(void), const char *initial, uint8_t max)
{
    prompt = kind;
    prompt_label = label;
    prompt_ok = ok;
    edit_max = max;
    edit_len = 0;
    if (initial) {
        edit_len = (uint8_t)(strlen(initial) > max ? max : strlen(initial));
        memcpy(edit, initial, edit_len);
    }
    edit[edit_len] = 0;
    dirty |= D_MSG;
}

static uint8_t current(struct pane *p)
{
    if (!st_count(active))
        return 0;
    st_get(active, p->cur, &e);
    return 1;
}

static void ok_quit(void)
{
    quit = 1;
}

static void ok_ip(void)
{
    if (parse_ip(edit, ip_entered)) {
        ip_ready = 1;
        scr_event("Connecting to the address entered...");
    } else {
        scr_error("Not an IPv4 address");
    }
}

static void ok_mkdir(void)
{
    struct pane *p = &panes[active];
    if (!valid_name(edit) || !join(DPATH, p->path, edit, sep(p->side))) {
        scr_error("Invalid name");
        return;
    }
    strcpy(FOCUS, edit);
    if (p->side == SIDE_NEXT) {
        task = task_mkdir;
    } else {
        focus_pane = 1;
        up_request(MT_PC_MKDIR, build_dpath, done_pc_change, 10, 1);
    }
}

static void ok_rename(void)
{
    struct pane *p = &panes[active];
    if (!valid_name(edit)) {
        scr_error("Invalid name");
        return;
    }
    if (!current(p) || !join(DPATH, p->path, e.name, sep(p->side)))
        return;
    if (p->side == SIDE_NEXT)
        task = task_rename;
    else
        up_request(MT_PC_RENAME, build_rename, done_pc_change, 10, 1);
}

static void ok_delete(void)
{
    struct pane *p = &panes[active];
    op_i = 0;
    op_done = 0;
    DPATH[0] = 0;
    if (p->side == SIDE_NEXT) {
        task = task_delete;
        scr_event("Deleting...");
    } else if (next_pc_delete()) {
        scr_event("Deleting on the PC...");
    }
}

static void toggle(struct pane *p, uint16_t i, uint8_t on)
{
    uint8_t was = st_sel(active, i);
    if (was == on)
        return;
    st_get(active, i, &e);
    st_set_sel(active, i, on);
    if (on) {
        ++p->nsel;
        p->selbytes += e.size;
    } else {
        --p->nsel;
        p->selbytes -= e.size;
    }
}

static void transfer(uint8_t op)
{
    struct pane *s = &panes[active], *d = &panes[active ^ 1];
    if (!link_up) {
        scr_error("Not connected to the PC");
        return;
    }
    if (!d->path[0]) {
        scr_error("Open a destination folder in the other pane first");
        return;
    }
    job_op = op;
    job_src = active;
    up_request(MT_JOB, build_job, done_job, 10, 1);
    (void)s;
}


/* Commands that change something; refused while a listing or another change is in progress. */
static void command(uint8_t k)
{
    struct pane *p = &panes[active];
    char *q;
    uint16_t i;
    uint8_t in_dir = p->path[0] != 0;

    if (p->side == SIDE_PC && !link_up && k != 'p') {
        scr_error("Not connected to the PC");
        return;
    }
    switch (k) {
    case K_ENTER:
        if (!current(p))
            break;
        if (!in_dir) {
            p->path[0] = e.name[0];
            p->path[1] = ':';
            p->path[2] = sep(p->side);
            p->path[3] = 0;
        } else if (e.attr & 0x10) {
            if (!join(p->path, p->path, e.name, sep(p->side))) {
                scr_error("Path too long");
                break;
            }
        } else {
            break;
        }
        p->keep = 0;
        load(active);
        break;
    case K_DELETE:
        if (!in_dir)
            break;
        parent(p->path, sep(p->side));
        focus_pane = active;
        p->keep = 0;
        load(active);
        break;
    case ' ':
        if (in_dir && current(p)) {
            toggle(p, p->cur, !e.sel);
            move(1);
        }
        break;
    case 'a':
        if (!in_dir)
            break;
        i = st_count(active);
        k = p->nsel ? 0 : 1;
        while (i--)
            toggle(p, i, k);
        pane_dirty(active);
        break;
    case 'c':
    case 'm':
        if (in_dir && current(p))
            transfer(k == 'm');
        break;
    case 'k':
        if (in_dir)
            start_prompt(P_TEXT, "New folder:", ok_mkdir, 0, 255);
        break;
    case 'r':
        if (in_dir && current(p))
            start_prompt(P_TEXT, "Rename to:", ok_rename, e.name, 255);
        break;
    case 'd':
        if (!in_dir || !current(p))
            break;
        q = ask;
        q = str_cpy(q, "Delete ");
        if (p->nsel) {
            q = fmt_u32(q, p->nsel);
            q = str_cpy(q, " items");
        } else {
            q = str_cpy(q, e.nlen > 30 ? "this item" : e.name);
        }
        str_cpy(q, p->side == SIDE_PC ? " (to the Recycle Bin)? Y/N" : " permanently? Y/N");
        start_prompt(P_YESNO, ask, ok_delete, 0, 0);
        break;
    case 'f':
        reload(active);
        break;
    }
}

/* Something may have started while the prompt was open (e.g. a reconnect listing the PC). */
static void confirm(void)
{
    if (busy() && prompt_ok != ok_quit && prompt_ok != ok_ip) {
        scr_error("Busy - please try again");
        return;
    }
    prompt_ok();
}

static void key(uint8_t k)
{
    if (prompt) {
        if (prompt == P_YESNO) {
            prompt = P_NONE;
            dirty |= D_MSG;
            if (k == 'y' || k == 'Y')
                confirm();
            return;
        }
        if (k == K_BREAK) {
            prompt = P_NONE;
        } else if (k == K_ENTER) {
            prompt = P_NONE;
            confirm();
        } else if (k == K_DELETE) {
            if (edit_len)
                edit[--edit_len] = 0;
        } else if (k >= 32 && k < 127 && edit_len < edit_max) {
            edit[edit_len++] = (char)k;
            edit[edit_len] = 0;
        }
        dirty |= D_MSG;
        return;
    }

    if (k >= 'A' && k <= 'Z')
        k += 32;
    switch (k) {
    case K_UP: move(-1); return;
    case K_DOWN: move(1); return;
    case K_PGUP: move(-LIST_ROWS); return;
    case K_PGDN: move(LIST_ROWS); return;
    case K_HOME: move(-32000); return;
    case K_END: move(32000); return;
    case K_LEFT:
    case K_RIGHT:
        active = k == K_RIGHT;
        dirty |= D_PANE0 | D_PANE1;
        return;
    case K_BREAK:
        start_prompt(P_YESNO, "Quit NXFT? Y/N", ok_quit, 0, 0);
        return;
    case 'o':
        policy = policy == 2 ? 1 : (policy == 1 ? 3 : 2);
        dirty |= D_KEYS;
        return;
    case 'x':
        if (job_active && link_up && !up_pending())
            up_request(MT_CANCEL, build_cancel, done_cancel, 5, 1);
        return;
    case 'p':
        if (link_up)
            scr_error("Already connected");
        else
            start_prompt(P_TEXT, "PC IP address:", ok_ip, 0, 15);
        return;
    }
    if (busy()) {
        scr_error("Busy - please wait");
        return;
    }
    command(k);
}

/* ------------------------------------------------------------------ entry points */

void ui_init(void)
{
    panes[0].side = SIDE_NEXT;
    panes[1].side = SIDE_PC;
    str_cpy(link_text, "Starting");
    load(0);
    render();
}

uint8_t ui_poll(void)
{
    uint8_t k = kbd_get();
    if (k)
        key(k);
    if (refresh_pending && !busy() && !prompt) {
        refresh_pending = 0;
        reload(0);
        if (link_up)
            reload(1);
    }
    if (dirty)
        render();
    return quit;
}

void ui_connected(void)
{
    link_up = 1;
    ui_link_text("Connected");
    load(1);
}

void ui_disconnected(void)
{
    link_up = 0;
    up_cancel();
    job_active = 0;
    st_clear(1);
    panes[1].loading = 0;
    panes[1].nsel = 0;
    dirty |= D_ALL;
}

uint8_t ui_want_ip(uint8_t *ip)
{
    if (!ip_ready)
        return 0;
    ip_ready = 0;
    memcpy(ip, ip_entered, 4);
    return 1;
}

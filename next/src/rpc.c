/*
 * NXFT - RPC executor for PC -> Next requests (protocol section 3).
 * Behavioural reference: pc/src/NextTransfer.Simulator/SimulatedNext.cs.
 * Every request is fully received, executed (SD I/O), then answered - never overlapping.
 */
#include <string.h>
#include <errno.h>
#include <arch/zxn/esxdos.h>
#include "nxft.h"

#define MAX_HANDLES 4
#define H_FREE  0
#define H_READ  1
#define H_WRITE 2

struct handle {
    uint8_t mode;
    uint8_t esx;
    uint8_t keep;               /* OW_RESUMABLE write: a link loss closes it without deleting (6f) */
    char *path;                 /* 256 bytes in the work page */
};

static struct handle handles[MAX_HANDLES];
static struct esx_stat open_st;
static uint8_t last_seq;
static uint8_t have_last;
static uint16_t chunk_size = 2048;
uint32_t rpc_baud;
uint8_t rpc_baud_failed;      /* set by main.c: the next ECHO reports the failed switch */

static const uint8_t *rp;     /* request payload read pointer */
static const uint8_t *rend;   /* end of request payload */
static uint8_t bad;           /* request payload was short */

static char __at(W_PATH_A) path_a[256];
static char __at(W_PATH_B) path_b[256];

static const uint32_t crc32_nibble[16] = {
    0x00000000UL, 0x1DB71064UL, 0x3B6E20C8UL, 0x26D930ACUL, 0x76DC4190UL, 0x6B6B51F4UL, 0x4DB26158UL, 0x5005713CUL,
    0xEDB88320UL, 0xF00F9344UL, 0xD6D6A3E8UL, 0xCB61B38CUL, 0x9B64C2B0UL, 0x86D3D2D4UL, 0xA00AE278UL, 0xBDBDF21CUL
};

uint32_t crc32_update(uint32_t crc, const uint8_t *p, uint16_t n)
{
    while (n--) {
        crc ^= *p++;
        crc = (crc >> 4) ^ crc32_nibble[(uint8_t)crc & 15];
        crc = (crc >> 4) ^ crc32_nibble[(uint8_t)crc & 15];
    }
    return crc;
}

/* ---- request payload readers ---- */

static uint8_t get_u8(void)
{
    if (rp + 1 > rend) {
        bad = 1;
        return 0;
    }
    return *rp++;
}

static uint16_t get_u16(void)
{
    uint16_t v;
    if (rp + 2 > rend) {
        bad = 1;
        return 0;
    }
    v = *(const uint16_t *)rp;
    rp += 2;
    return v;
}

static uint32_t get_u32(void)
{
    uint32_t v;
    if (rp + 4 > rend) {
        bad = 1;
        return 0;
    }
    v = *(const uint32_t *)rp;
    rp += 4;
    return v;
}

static void get_str(char *dst)
{
    uint8_t n = get_u8();
    if (rp + n > rend) {
        bad = 1;
        n = 0;
    }
    memcpy(dst, rp, n);
    dst[n] = 0;
    rp += n;
}

/* ---- reply helpers ---- */

static uint16_t reply_error(uint8_t code, const char *msg)
{
    uint8_t *p = TX_PAYLOAD;
    uint8_t n = (uint8_t)strlen(msg);
    p[0] = code;
    p[1] = n;
    memcpy(p + 2, msg, n);
    scr_error(msg);
    return 2 + n;
}

static struct handle *find_handle(uint8_t h, uint8_t mode)
{
    if (h == 0 || h > MAX_HANDLES || handles[h - 1].mode != mode)
        return 0;
    return &handles[h - 1];
}

static uint8_t path_in_use(const char *path)
{
    uint8_t i;
    for (i = 0; i < MAX_HANDLES; ++i)
        if (handles[i].mode != H_FREE && strcmp(handles[i].path, path) == 0)
            return 1;
    return 0;
}

static uint8_t alloc_handle(void)
{
    uint8_t i;
    for (i = 0; i < MAX_HANDLES; ++i)
        if (handles[i].mode == H_FREE)
            return i + 1;
    return 0;
}

/* Path ends in "SYS/NXFT.CFG" (any case)? */
static uint8_t is_cfg(const char *path)
{
    static const char tail[] = "SYS/NXFT.CFG";
    uint16_t n = (uint16_t)strlen(path);
    uint8_t i;
    char c;
    if (n < sizeof tail - 1)
        return 0;
    path += n - (sizeof tail - 1);
    for (i = 0; i < sizeof tail - 1; ++i) {
        c = path[i];
        if (c >= 'a' && c <= 'z')
            c -= 32;
        if (c == '\\')
            c = '/';
        if (c != tail[i])
            return 0;
    }
    return 1;
}

static void close_handle(struct handle *h, uint8_t abort)
{
    esx_f_close(h->esx);
    if (abort && h->mode == H_WRITE)
        esx_f_unlink(h->path);
    h->mode = H_FREE;
}

void rpc_reset(void)
{
    uint8_t i;
    for (i = 0; i < MAX_HANDLES; ++i)
        handles[i].path = (char *)(W_HPATH + (uint16_t)i * 256);
    for (i = 0; i < MAX_HANDLES; ++i)
        if (handles[i].mode != H_FREE)
            close_handle(&handles[i], !handles[i].keep);   /* a resumable write waits for the PC to resume it */
    fs_list_reset();
    have_last = 0;
    rpc_baud_failed = 0;
}

uint8_t rpc_writing(void)
{
    uint8_t i;
    for (i = 0; i < MAX_HANDLES; ++i)
        if (handles[i].mode == H_WRITE)
            return 1;
    return 0;
}

uint8_t rpc_transferring(void)
{
    uint8_t i;
    for (i = 0; i < MAX_HANDLES; ++i)
        if (handles[i].mode != H_FREE)
            return 1;
    return 0;
}

static void core_version(char *dst)
{
    uint8_t v = reg_read(0x01), sub = reg_read(0x0E);
    dst = fmt_u32(dst, v >> 4);
    *dst++ = '.';
    *dst++ = '0' + ((v & 15) / 10);
    *dst++ = '0' + ((v & 15) % 10);
    *dst++ = '.';
    *dst++ = '0' + (sub / 10);
    *dst++ = '0' + (sub % 10);
    *dst = 0;
}

static void show(const char *what, const char *path)
{
    char line[80];
    char *p = str_cpy(line, what);
    uint8_t room = (uint8_t)(78 - (p - line));
    uint16_t n = strlen(path);
    if (n > room)
        path += n - room;   /* keep the tail of long paths */
    str_cpy(p, path);
    scr_event(line);
}

const char *err_text(uint8_t code)
{
    switch (code) {
    case E_NOTFOUND: return "Not found";
    case E_EXISTS: return "Already exists";
    case E_ACCESS: return "Access denied";
    case E_DISKFULL: return "Disk full";
    case E_BADPATH: return "Bad path";
    case E_BADHANDLE: return "Bad handle";
    case E_NOTEMPTY: return "Directory not empty";
    case E_UNSUPPORTED: return "Not supported";
    case E_BUSY: return "Busy";
    case 12: return "Cancelled";
    default: return "I/O error";
    }
}

/* ---- dispatcher ---- */

uint8_t rpc_dispatch(void)
{
    uint8_t type = RX_TYPE, seq = RX_SEQ;
    uint8_t rtype = type | MT_RESPONSE;
    uint8_t result = RPC_CONTINUE;
    uint8_t err = 0;
    const char *msg = "";
    uint16_t len = 0;
    uint8_t *out = TX_PAYLOAD;
    struct handle *h;
    uint8_t i, mode;
    uint16_t n, want;
    uint32_t v, t0;
    uint8_t baud_failed;
    uint8_t oflags;

    if (type & MT_RESPONSE)
        return RPC_CONTINUE;      /* a late answer to an upcall we stopped waiting for */

    ++stats.requests;

    if (type != MT_HELLO && have_last && seq == last_seq) {
        proto_resend();
        return RPC_CONTINUE;
    }

    baud_failed = rpc_baud_failed;    /* reported by this request if it is the ECHO probe; cleared by any request */
    rpc_baud_failed = 0;
    rp = RX_PAYLOAD;
    rend = RX_PAYLOAD + RX_LEN;
    bad = 0;
    errno = 0;

    switch (type) {
    case MT_HELLO:
        rpc_reset();
        get_u8();                         /* PC protocol version; ours is reported back */
        want = get_u16();
        chunk_size = want > MAX_CHUNK ? MAX_CHUNK : (want < 256 ? 256 : want);
        out[0] = PROTO_VERSION;
        *(uint16_t *)&out[1] = chunk_size;
        *(uint16_t *)&out[3] = MAX_PAYLOAD;
        n = (uint16_t)strlen(NXFT_APP_VERSION);
        out[5] = (uint8_t)n;
        memcpy(&out[6], NXFT_APP_VERSION, n);
        len = 6 + n;
        core_version(path_a);
        n = (uint16_t)strlen(path_a);
        out[len++] = (uint8_t)n;
        memcpy(&out[len], path_a, n);
        len += n;
        out[len++] = reg_read(0x00);      /* machine id */
        *(uint32_t *)&out[len] = link_baud;   /* phase 6 trailer: current and stored rate */
        *(uint32_t *)&out[len + 4] = cfg_baud;
        out[len + 8] = CAPS_RESUME;           /* 6f: OPEN offsets / resumable writes */
        len += 9;
        scr_event("PC connected (HELLO)");
        break;

    case MT_PING:
        if (up_pending()) {
            rtype = up_type();
            len = up_send(seq);
        }
        break;

    case MT_DRIVES:
        len = fs_drives(out);
        break;

    case MT_LIST:
        n = get_u16();
        get_str(path_a);
        if (!bad) {
            show("List ", path_a);
            err = fs_list(path_a, n, out, &len);
        }
        break;

    case MT_STAT:
        get_str(path_a);
        if (!bad)
            err = fs_stat(path_a, out, &len);
        break;

    case MT_MKDIR:
        get_str(path_a);
        if (!bad) {
            show("Mkdir ", path_a);
            if (esx_f_mkdir(path_a) == 0xFF)
                err = fs_error();
            fs_list_reset();
        }
        break;

    case MT_DELETE:
    case MT_RMDIR:
        get_str(path_a);
        if (bad)
            break;
        if (path_in_use(path_a)) {
            err = E_BUSY;
            msg = "File is open";
            break;
        }
        show(type == MT_DELETE ? "Delete " : "Rmdir ", path_a);
        if ((type == MT_DELETE ? esx_f_unlink(path_a) : esx_f_rmdir(path_a)) == 0xFF)
            err = fs_error();
        fs_list_reset();
        break;

    case MT_RENAME:
        get_str(path_a);
        get_str(path_b);
        if (bad)
            break;
        show("Rename ", path_b);
        if (esx_f_rename(path_a, path_b) == 0xFF)
            err = fs_error();
        fs_list_reset();
        break;

    case MT_OPENREAD:
    case MT_OPENWRITE:
        if (type == MT_OPENWRITE) {
            get_u32();                    /* size: informational */
            get_u16();                    /* FAT date/time: not settable through the esx API */
            get_u16();
        }
        get_str(path_a);
        if (bad)
            break;
        oflags = 0;                           /* 6f: optional [flags u8 (write only)] offset u32 */
        v = 0;
        if (type == MT_OPENWRITE && rp + 5 <= rend)
            oflags = get_u8();
        if (rp + 4 <= rend)
            v = get_u32();
        i = alloc_handle();
        if (!i) {
            err = E_BUSY;
            msg = "Too many open files";
            break;
        }
        if (path_in_use(path_a)) {
            err = E_BUSY;
            msg = "File is open";
            break;
        }
        mode = (type == MT_OPENREAD) ? (ESX_MODE_R | ESX_MODE_OPEN_EXIST)
             : (oflags & OW_RESUME) ? (ESX_MODE_W | ESX_MODE_OPEN_EXIST) : (ESX_MODE_W | ESX_MODE_OPEN_CREAT_TRUNC);
        h = &handles[i - 1];
        h->esx = esx_f_open(path_a, mode);
        if (h->esx == 0xFF) {
            err = fs_error();
            break;
        }
        esx_f_fstat(h->esx, &open_st);
        if (v) {                              /* resume: continue from the PC's last confirmed byte */
            if (open_st.size < v) {
                esx_f_close(h->esx);
                err = E_BADPATH;
                msg = "Nothing to resume";
                break;
            }
            esx_f_seek(h->esx, v, ESX_SEEK_SET);
            if (errno) {
                esx_f_close(h->esx);
                err = fs_error();
                break;
            }
        }
        h->keep = oflags & OW_RESUMABLE;
        h->mode = (type == MT_OPENREAD) ? H_READ : H_WRITE;
        strcpy(h->path, path_a);
        out[0] = i;
        len = 1;
        if (type == MT_OPENREAD) {
            *(uint32_t *)&out[1] = open_st.size;
            len = 5;
            show("Send ", path_a);
        } else {
            show("Receive ", path_a);
        }
        fs_list_reset();
        break;

    case MT_READ:
        i = get_u8();
        want = get_u16();
        if (bad)
            break;
        mode = rp < rend ? *rp : READ_DELAY_MS_DEFAULT;   /* optional reply delay in ms (6d) */
        tx_delay = (uint32_t)mode * prof_lpf / (1000 / FPS);
        h = find_handle(i, H_READ);
        if (!h) {
            err = E_BADHANDLE;
            break;
        }
        if (want > MAX_CHUNK)
            want = MAX_CHUNK;
        t0 = now_ticks();
        len = esx_f_read(h->esx, out, want);
        prof_add(&prof.sd, t0);
        if (errno) {
            len = 0;
            err = fs_error();
        }
        break;

    case MT_WRITE:
        i = get_u8();
        if (bad)
            break;
        h = find_handle(i, H_WRITE);
        if (!h) {
            err = E_BADHANDLE;
            break;
        }
        want = (uint16_t)(rend - rp);
        t0 = now_ticks();
        n = esx_f_write(h->esx, (void *)rp, want);
        prof_add(&prof.sd, t0);
        if (errno || n != want) {
            err = errno ? fs_error() : E_DISKFULL;
            break;
        }
        *(uint16_t *)out = n;
        len = 2;
        break;

    case MT_CLOSE:
        i = get_u8();
        mode = get_u8();
        if (bad)
            break;
        h = find_handle(i, H_READ);
        if (!h)
            h = find_handle(i, H_WRITE);
        if (!h) {
            err = E_BADHANDLE;
            break;
        }
        if (h->mode == H_WRITE && mode != 1 && is_cfg(h->path)) {
            close_handle(h, 0);
            cfg_read();       /* the PC replaced NXFT.CFG: options (txpace, flow) take effect live */
            cfg_apply();
        } else
            close_handle(h, mode == 1);
        fs_list_reset();
        break;

    case MT_CRC32:
        get_str(path_a);
        if (bad)
            break;
        i = esx_f_open(path_a, ESX_MODE_R | ESX_MODE_OPEN_EXIST);
        if (i == 0xFF) {
            err = fs_error();
            break;
        }
        show("CRC32 ", path_a);
        v = 0xFFFFFFFFUL;
        while ((n = esx_f_read(i, out, MAX_CHUNK)) != 0 && !errno)
            v = crc32_update(v, out, n);
        esx_f_close(i);
        if (errno) {
            err = fs_error();
            break;
        }
        *(uint32_t *)out = v ^ 0xFFFFFFFFUL;
        len = 4;
        break;

    case MT_ECHO:
        if (baud_failed) {
            /* The switch failed and we are still at the old rate; TCP would let the ECHO verify regardless. */
            err = E_IO;
            msg = "Baud change failed";
            break;
        }
        len = RX_LEN;
        memcpy(out, RX_PAYLOAD, len);
        break;

    case MT_STATUS: {
        uint16_t id, total;
        uint32_t bdone;
        id = get_u16();
        n = get_u16();                    /* files done */
        total = get_u16();
        bdone = get_u32();
        v = get_u32();                    /* bytes total */
        get_str(path_a);
        if (bad)
            break;
        mode = rp < rend ? *rp : 0;       /* optional state byte (phase 5) */
        ui_job_status(id, n, total, bdone, v, path_a, mode);
        break;
    }

    case MT_BYE:
        result = RPC_BYE;
        scr_event("PC said goodbye");
        break;

    case MT_STATS: {
        /* ver, fps, lines per frame, then the prof counters, bytes and link errors. */
        uint8_t reset = rp < rend ? *rp & 1 : 0;
        out[0] = 1;
        out[1] = FPS;
        *(uint16_t *)&out[2] = prof_lpf;
        memcpy(&out[4], &prof, sizeof prof);
        len = 4 + sizeof prof;
        *(uint32_t *)&out[len] = stats.bytes_in;
        *(uint32_t *)&out[len + 4] = stats.bytes_out;
        *(uint16_t *)&out[len + 8] = stats.crc_errors;
        *(uint16_t *)&out[len + 10] = stats.retries;
        len += 12;
        if (reset)
            prof_reset();
        break;
    }

    case MT_SETBAUD:
        v = get_u32();
        if (bad)
            break;
        if (!esp_baud_valid(v)) {
            err = E_UNSUPPORTED;
            msg = "Unsupported rate";
            break;
        }
        rpc_baud = v;                     /* main.c switches after this OK has been sent */
        result = RPC_SETBAUD;
        break;

    default:
        err = E_UNSUPPORTED;
        msg = "Unknown request";
        break;
    }

    if (bad && !err) {
        err = E_BADFRAME;
        msg = "Malformed request";
    }
    if (err) {
        if (!*msg)
            msg = err_text(err);
        len = reply_error(err, msg);
        rtype = MT_ERROR;
    }

    proto_send(rtype, seq, len);
    last_seq = seq;
    have_last = 1;
    if (type == MT_PING && rtype != MT_PING + MT_RESPONSE && rtype != MT_ERROR)
        return up_wait(seq);
    return result;
}

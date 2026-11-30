/*
 * NXFT - upcalls (Next -> PC, protocol section 4). The Next may only send one as the reply to the
 * PC's PING; the PC answers with type | 0x80 (or ERROR) and the same seq.
 *
 * While waiting for that answer:
 *   PING with the same seq  -> the PC never saw the upcall: resend it (cached in tx_frame).
 *   request with a new seq  -> the PC's answer was lost: hand the request back for normal dispatch
 *                              and send the upcall again at the next PING - except "once" upcalls
 *                              (JOB), which the PC may already have acted on.
 */
#include "nxft.h"

static uint8_t type;            /* 0 = nothing pending */
static up_build_fn build_fn;
static up_done_fn done_fn;
static uint8_t timeout_s;
static uint8_t once;

void up_request(uint8_t t, up_build_fn build, up_done_fn done, uint8_t timeout, uint8_t only_once)
{
    type = t;
    build_fn = build;
    done_fn = done;
    timeout_s = timeout;
    once = only_once;
}

uint8_t up_pending(void)
{
    return type;
}

uint8_t up_type(void)
{
    return type;
}

static void finish(uint8_t ok, const uint8_t *p, uint16_t len)
{
    up_done_fn done = done_fn;
    type = 0;                   /* cleared first: the callback may queue the next upcall */
    if (done)
        done(ok, p, len);
}

void up_cancel(void)
{
    if (type)
        finish(0, 0, 0);
}

uint16_t up_send(uint8_t seq)
{
    (void)seq;
    return build_fn(TX_PAYLOAD);
}

uint8_t up_wait(uint8_t seq)
{
    uint16_t start = FRAMES;
    uint16_t limit = (uint16_t)timeout_s * FPS;
    uint8_t want = type | MT_RESPONSE;
    uint8_t r;

    for (;;) {
        r = proto_poll();
        if (r == RX_OK) {
            if (RX_SEQ == seq) {
                if (RX_TYPE == want || RX_TYPE == MT_ERROR) {
                    ++stats.requests;
                    finish(RX_TYPE == want, RX_PAYLOAD, RX_LEN);
                    return RPC_CONTINUE;
                }
                if (RX_TYPE == MT_PING) {
                    proto_resend();
                    start = FRAMES;
                }
                continue;
            }
            if (once)
                finish(0, 0, 0);
            return RPC_REDISPATCH;
        }
        /* RX_BAD: possibly the answer itself; the PC does not retry answers, so keep waiting. */
        if ((uint16_t)(FRAMES - start) > limit) {
            if (once)
                finish(0, 0, 0);
            return RPC_CONTINUE;
        }
    }
}

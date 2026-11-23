; NXFT - 32-bit unsigned division for sdcccall(0) callers.
;
; z88dk build v26997 links __divulong from libsrc/l/xcc (sdcccall(1) ABI: dividend in DE:HL, divisor on the stack),
; but NXFT is compiled for sdcccall(0) (both operands on the stack). The result was garbage whenever DE:HL did not
; happen to hold the dividend: NXFT 0.7 set the UART to ~10 Mbaud instead of 115200. This copy of libsrc/l/sdcc/
; __divulong.asm takes precedence, so the library module is never pulled in.

SECTION code_user

PUBLIC __divulong
PUBLIC __div32

EXTERN l_divu_32_32x32

; enter : stack = divisor (32-bit), dividend (32-bit), ret   (the caller pops the arguments)
; exit  : dehl = quotient, dehl' = remainder
__div32:
__divulong:
    pop af
    exx
    pop hl
    pop de                  ; dehl' = dividend
    exx
    pop hl
    pop de                  ; dehl = divisor
    push de
    push hl
    push de
    push hl
    push af
    jp l_divu_32_32x32

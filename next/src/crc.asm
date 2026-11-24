; NXFT - CRC-16/CCITT-FALSE (poly 0x1021, init 0xFFFF, no reflection, no xorout), table driven.
; Check value: crc16(0xFFFF, "123456789", 9) = 0x29B1.
; Tables: high bytes on one 256-byte page, low bytes on the next, so a table lookup is
; "ld d,page / ld e,index". They are built at start-up by crc16_init in ULA screen memory
; (0x4000-0x41FF, unused: the ULA display is off), saving 512 bytes plus alignment padding in main RAM.

SECTION code_user

PUBLIC _crc16
PUBLIC _crc16_init

defc _crc16_tab = 0x4000

; uint16_t crc16(uint16_t crc, const void *p, uint16_t n)
_crc16:
    ld hl,2
    add hl,sp
    ld e,(hl)
    inc hl
    ld d,(hl)
    inc hl
    push de                 ; crc
    ld e,(hl)
    inc hl
    ld d,(hl)               ; DE = p
    inc hl
    ld c,(hl)
    inc hl
    ld b,(hl)               ; BC = n
    pop hl                  ; HL = crc
    ld a,b
    or c
    ret z
crc_loop:
    ld a,(de)
    inc de
    xor h                   ; index = (crc >> 8) ^ byte
    push de
    ld e,a
    ld d,_crc16_tab / 256
    ld a,(de)
    xor l
    ld h,a                  ; new high = low ^ T_hi[index]
    inc d
    ld a,(de)
    ld l,a                  ; new low = T_lo[index]
    pop de
    dec bc
    ld a,b
    or c
    jr nz,crc_loop
    ret

; void crc16_init(void): T[i] = CRC of the byte i with an initial value of 0.
_crc16_init:
    ld de,_crc16_tab        ; D = high-byte page, E = index
init_entry:
    ld h,e
    ld l,0                  ; crc = i << 8
    ld b,8
init_bit:
    add hl,hl
    jr nc,init_next
    ld a,h
    xor 0x10
    ld h,a
    ld a,l
    xor 0x21
    ld l,a                  ; crc ^= 0x1021
init_next:
    djnz init_bit
    ld a,h
    ld (de),a
    inc d
    ld a,l
    ld (de),a
    dec d
    inc e
    jr nz,init_entry
    ret

; ---------------------------------------------------------------------------------------------
; CRC-32 (IEEE 802.3, reflected, poly 0xEDB88320), table driven, byte at a time.
; Check value: crc32_update(0xFFFFFFFF, "123456789", 9) ^ 0xFFFFFFFF = 0xCBF43926.
; The 1 KiB table is four 256-byte planes (byte 0..3 of each entry) at CRC32_TAB..+0x3FF, so a
; lookup is "ld l,index / ld h,plane". It lives in the RX frame buffer (work page), which is idle
; while a request is being handled: crc32_init must be called after the request has been parsed,
; and the table is only valid until the next frame is received.

PUBLIC _crc32_init
PUBLIC _crc32_update

defc CRC32_TAB = 0x6400              ; nxft.h CRC32_TAB; past any CRC32 request (path <= 256 B)

; void crc32_init(void): T[i] = CRC-32 register after shifting the byte i through 8 times.
_crc32_init:
    ld l,0
c32_gen:
    ld c,l
    xor a
    ld b,a
    ld e,a
    ld d,a                  ; DEBC = i
    ld h,8
c32_bit:
    srl d
    rr e
    rr b
    rr c
    jr nc,c32_nox
    ld a,d
    xor 0xED
    ld d,a
    ld a,e
    xor 0xB8
    ld e,a
    ld a,b
    xor 0x83
    ld b,a
    ld a,c
    xor 0x20
    ld c,a
c32_nox:
    dec h
    jr nz,c32_bit
    ld h,CRC32_TAB / 256
    ld (hl),c
    inc h
    ld (hl),b
    inc h
    ld (hl),e
    inc h
    ld (hl),d
    inc l
    jr nz,c32_gen
    ret

; uint32_t crc32_update(uint32_t crc, const uint8_t *p, uint16_t n)
; No pre/post inversion. Registers: DEBC = crc (C = byte 0), H = table plane, L = index;
; alternate set: HL' = p, BC' = n (saved and restored).
_crc32_update:
    exx
    push bc
    push de
    push hl
    ld hl,8
    add hl,sp               ; HL -> crc (after the 3 pushes and the return address)
    ld c,(hl)
    inc hl
    ld b,(hl)
    inc hl
    ld e,(hl)
    inc hl
    ld d,(hl)
    inc hl
    push de
    push bc
    ld e,(hl)
    inc hl
    ld d,(hl)               ; DE = p
    inc hl
    ld c,(hl)
    inc hl
    ld b,(hl)               ; BC = n
    ex de,hl                ; HL = p
    exx
    pop bc
    pop de                  ; DEBC = crc
    exx
    ld a,b
    or c
    exx
    jr z,c32_done
c32_loop:
    exx
    ld a,(hl)
    inc hl
    dec bc
    exx
    xor c
    ld l,a                  ; index = crc ^ byte (low byte)
    ld h,CRC32_TAB / 256
    ld a,b
    xor (hl)
    ld c,a                  ; byte 0 = byte 1 ^ T0[index]
    inc h
    ld a,e
    xor (hl)
    ld b,a                  ; byte 1 = byte 2 ^ T1[index]
    inc h
    ld a,d
    xor (hl)
    ld e,a                  ; byte 2 = byte 3 ^ T2[index]
    inc h
    ld d,(hl)               ; byte 3 = T3[index]
    exx
    ld a,b
    or c
    exx
    jr nz,c32_loop
c32_done:
    ld h,b
    ld l,c                  ; return DEHL
    exx
    pop hl
    pop de
    pop bc
    exx
    ret

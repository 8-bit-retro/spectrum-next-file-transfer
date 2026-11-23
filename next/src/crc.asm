; NXFT - CRC-16/CCITT-FALSE (poly 0x1021, init 0xFFFF, no reflection, no xorout), table driven.
; Check value: crc16(0xFFFF, "123456789", 9) = 0x29B1.
; Tables: high bytes on one 256-byte page, low bytes on the next, so a table lookup is
; "ld d,page / ld e,index". They are built at start-up by crc16_init in ULA screen memory
; (0x5200-0x53FF, unused: the ULA display is off), saving 512 bytes plus alignment padding in main RAM.

SECTION code_user

PUBLIC _crc16
PUBLIC _crc16_init

defc _crc16_tab = 0x5200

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

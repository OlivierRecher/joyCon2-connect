#!/usr/bin/env python3
"""Minimal pcapng reader that lists ATT PDUs (notifications 0x1B, write
commands 0x52, write requests 0x12) per handle. Used to pull real Joy-Con 2
traffic out of ndeadly's decrypted nRF52840 captures without Wireshark.

Usage: python3 tools/att_extract.py capture.pcapng
"""
import struct, sys, collections
def blocks(buf):
    off=0; le='<'
    while off+12<=len(buf):
        btype,blen=struct.unpack_from('<II',buf,off)
        if btype==0x0A0D0D0A:
            bom=buf[off+8:off+12]; le='<' if bom==b'\x4d\x3c\x2b\x1a' else '>'
            blen=struct.unpack_from(le+'I',buf,off+4)[0]
        yield btype, buf[off:off+blen], le
        off+=blen
def packets(path):
    buf=open(path,'rb').read()
    for t,b,le in blocks(buf):
        if t==6:
            caplen=struct.unpack_from(le+'I',b,20)[0]; yield b[28:28+caplen]
        elif t==3:
            yield b[12:]
def att(path):
    for p in packets(path):
        # find L2CAP ATT: len(2) cid=0x0004 opcode
        i=p.find(b'\x04\x00')
        while i>=2:
            l=struct.unpack_from('<H',p,i-2)[0]
            if 1<=l<=260 and i+2+l<=len(p)+3:
                pdu=p[i+2:i+2+l]
                if pdu and pdu[0] in (0x1b,0x52,0x12):
                    yield pdu[0], struct.unpack_from('<H',pdu,1)[0], pdu[3:]
                    break
            i=p.find(b'\x04\x00',i+1)
if __name__=='__main__':
    c=collections.Counter(); ex={}
    for op,h,v in att(sys.argv[1]):
        c[(op,h,len(v))]+=1; ex.setdefault((op,h,len(v)),[]).append(v.hex())
    for k,n in sorted(c.items()):
        print(f"op={k[0]:#04x} handle={k[1]:#06x} len={k[2]} count={n} ex={ex[k][min(5,n-1)]}")

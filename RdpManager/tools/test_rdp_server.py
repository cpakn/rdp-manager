"""Tiny RDP server for testing RDP Manager on localhost. No logon: any user is let in.

    python test_rdp_server.py <workdir> <port> [<port> ...]

Listens on 127.0.0.1 only, paints a coloured desktop and appends every event as a line to
<workdir>/<port>.log: "connect", "active", "end", "char <text>", "scan <hex>", "mouse <ms>",
what the client asked for ("client ...") and when it paused drawing ("drawing off"). Needs openssl once,
to make a throwaway certificate in <workdir>.
"""
import os, socket, ssl, struct, subprocess, sys, threading, time

WORK = sys.argv[1]
PORTS = [int(p) for p in sys.argv[2:]]
le16, le32 = (lambda v: struct.pack('<H', v)), (lambda v: struct.pack('<I', v))
be16 = lambda v: struct.pack('>H', v)


def log(port, line):
    with open(os.path.join(WORK, f'{port}.log'), 'a', encoding='utf-8') as f:
        f.write(line + '\n')


def recv_exact(s, n):
    b = b''
    while len(b) < n:
        c = s.recv(n - len(b))
        if not c:
            raise ConnectionError
        b += c
    return b


def recv_pdu(s):
    """-> ('tpkt', payload) or ('fast', header, payload)"""
    h = recv_exact(s, 2)
    if h[0] == 3:
        n = struct.unpack('>H', recv_exact(s, 2))[0]
        return 'tpkt', recv_exact(s, n - 4)
    if h[1] & 0x80:
        n = ((h[1] & 0x7f) << 8) | recv_exact(s, 1)[0]
        return 'fast', h[0], recv_exact(s, n - 3)
    return 'fast', h[0], recv_exact(s, h[1] - 2)


def tpkt(p):
    return b'\x03\x00' + be16(len(p) + 4) + p


def data(p):
    return tpkt(b'\x02\xf0\x80' + p)


def ber(tag, p):
    n = len(p)
    l = bytes([n]) if n < 128 else b'\x82' + be16(n)
    return tag + l + p


def sdi(p):                       # MCS send-data-indication on the I/O channel
    return data(b'\x68' + be16(1) + be16(1003) + b'\x70' + be16(0x8000 | len(p)) + p)


def share(pdutype2, p):
    body = le32(0x103ea) + b'\x00\x01' + le16(len(p) + 18) + bytes([pdutype2, 0]) + le16(0) + p
    return sdi(le16(len(body) + 6) + le16(0x17) + le16(1002) + body)


def cap(t, p):
    return le16(t) + le16(len(p) + 4) + p


def demand_active(w, h):
    caps = [
        cap(1, struct.pack('<HHHHHHHHHBB', 1, 3, 0x200, 0, 0, 0x0400, 0, 0, 0, 0, 0)),
        cap(2, struct.pack('<9HBBHH', 16, 1, 1, 1, w, h, 0, 1, 1, 0, 0, 1, 0)),
        cap(3, bytes(16) + le32(0) + struct.pack('<HHHHH', 1, 20, 0, 1, 0) + le16(0x002a) + bytes(32)
            + le16(0) + le16(0) + le32(0) + le32(230400) + le16(0) + le16(0) + le16(0) + le16(0)),
        cap(8, struct.pack('<HHH', 1, 25, 25)),
        cap(9, struct.pack('<HH', 1002, 0)),
        cap(13, struct.pack('<HHIIII', 0x15, 0, 0x409, 4, 0, 12) + bytes(64)),   # scancodes, mouseX, unicode
        cap(20, le32(0) + le32(1600)),
    ]
    blob = le16(len(caps)) + le16(0) + b''.join(caps)
    body = le32(0x103ea) + le16(4) + le16(len(blob)) + b'RDP\0' + blob + le32(0)
    return sdi(le16(len(body) + 6) + le16(0x11) + le16(1002) + body)


def paint(s, w, h, base):
    def px(r, g, b):
        return le16(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3))
    for y in range(0, h, 64):
        rects = []
        for x in range(0, w, 64):
            window = w // 6 < x < w * 2 // 3 and h // 6 < y < h * 2 // 3
            bar = y + 64 >= h
            k = 0.35 + 0.5 * (x + y) / (w + h)
            col = (225, 225, 228) if window else (28, 28, 32) if bar else tuple(int(c * k) for c in base)
            r, b = min(x + 63, w - 1), min(y + 63, h - 1)
            bits = px(*col) * 4096
            rects.append(struct.pack('<9H', x, y, r, b, 64, 64, 16, 0, len(bits)) + bits)
        for r in rects:
            s.sendall(share(2, le16(1) + le16(1) + r))


def serve(c, port, ctx, base):
    log(port, 'connect')
    try:
        _, cr = recv_pdu(c)
        i = cr.rfind(b'\x01\x00\x08\x00')
        asked = struct.unpack('<I', cr[i + 4:i + 8])[0] if i >= 0 else 0
        c.sendall(tpkt(b'\x0e\xd0\x00\x00\x12\x34\x00\x02\x00\x08\x00' + le32(1)))
        s = ctx.wrap_socket(c, server_side=True)

        _, ci = recv_pdu(s)
        i = ci.find(b'Duca') + 4
        i += 2 if ci[i] & 0x80 else 1
        w, h, nch = 1024, 768, 0
        while i + 4 <= len(ci):
            t, n = struct.unpack('<HH', ci[i:i + 4])
            if n < 4:
                break
            if t == 0xc001:
                w, h = struct.unpack('<HH', ci[i + 8:i + 12])
                early, ctype = struct.unpack('<H', ci[i + 144:i + 146])[0], ci[i + 210]
                log(port, f'client gfx={bool(early & 0x100)} autodetect={bool(early & 0x80)} '
                          f'32bpp={bool(early & 2)} type={ctype}')
            if t == 0xc00a:
                log(port, f'client udp={struct.unpack("<I", ci[i + 4:i + 8])[0]:#x}')
            if t == 0xc003:
                nch = struct.unpack('<I', ci[i + 4:i + 8])[0]
            i += n
        ids = b''.join(le16(1004 + k) for k in range(nch)) + (b'\0\0' if nch % 2 else b'')
        net = le16(1003) + le16(nch) + ids
        blocks = (le16(0x0c01) + le16(12) + le32(0x00080004) + le32(asked)
                  + le16(0x0c03) + le16(len(net) + 4) + net
                  + le16(0x0c02) + le16(12) + le32(0) + le32(0))
        gcc = (b'\x00\x05\x00\x14\x7c\x00\x01\x2a\x14\x76\x0a\x01\x01\x00\x01\xc0\x00McDn'
               + be16(0x8000 | len(blocks)) + blocks)
        ints = b''.join(ber(b'\x02', v) for v in (b'\x22', b'\x03', b'\x00', b'\x01', b'\x00', b'\x01', b'\x00\xff\xf8', b'\x02'))
        s.sendall(data(ber(b'\x7f\x66', b'\x0a\x01\x00' + b'\x02\x01\x00' + ber(b'\x30', ints) + ber(b'\x04', gcc))))

        active = False
        while True:
            p = recv_pdu(s)
            if p[0] == 'fast':
                continue
            m = p[1][3:]
            op = m[0] >> 2
            if os.environ.get('RDP_DEBUG'):
                log(port, f'mcs op={op} {m[:40].hex()} len={len(m)}')
            if op == 10:                                   # attach user
                s.sendall(data(b'\x2e\x00' + be16(60)))
            elif op == 14:                                 # channel join
                s.sendall(data(b'\x3e\x00' + m[1:3] + m[3:5] + m[3:5]))
            elif op == 8:                                  # disconnect ultimatum
                break
            elif op == 25:
                if struct.unpack('>H', m[3:5])[0] != 1003:
                    continue
                d = m[8:] if m[6] & 0x80 else m[7:]
                if not active and struct.unpack('<H', d[:2])[0] & 0x40 and len(d) > 60 and d[2:4] == b'\0\0':
                    s.sendall(sdi(le16(0x80) + le16(0) + b'\xff\x03' + le16(16) + le32(7) + le32(2) + le16(4) + le16(0)))
                    s.sendall(demand_active(w, h))
                    active = True
                    continue
                if struct.unpack('<H', d[2:4])[0] & 0xf != 7:
                    continue
                t2, b = d[14], d[18:]
                if t2 == 39:                               # font list: the client is ready
                    s.sendall(share(31, le16(1) + le16(1002)))
                    s.sendall(share(20, le16(4) + le16(0) + le32(0)))
                    s.sendall(share(20, le16(2) + le16(1061) + le32(1002)))
                    s.sendall(share(40, le16(0) + le16(0) + le16(3) + le16(4)))
                    log(port, f'active {w}x{h}')
                    paint(s, w, h, base)
                elif t2 == 33 and active:                  # refresh rect
                    paint(s, w, h, base)
                elif t2 == 35:                             # the client pauses / resumes drawing
                    log(port, 'drawing ' + ('on' if b[0] else 'off'))
                elif t2 == 28:
                    for k in range(struct.unpack('<H', b[:2])[0]):
                        e = b[4 + k * 12:16 + k * 12]
                        typ, flags, code = struct.unpack('<HHH', e[4:10])
                        if typ in (4, 5) and flags & 0x8000:   # key up
                            continue
                        if typ == 5:
                            log(port, 'char ' + chr(code))
                        elif typ == 0x8001:
                            log(port, f'mouse {time.perf_counter() * 1000:.0f}')
                        elif typ == 4:
                            log(port, f'scan {code:02x}')
    except (ConnectionError, OSError) as e:
        log(port, f'closed {type(e).__name__}')
    log(port, 'end')
    c.close()


cert, key = os.path.join(WORK, 'cert.pem'), os.path.join(WORK, 'key.pem')
if not os.path.exists(cert):
    subprocess.run(['openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '30', '-subj', '/CN=rdp-test',
                    '-keyout', key, '-out', cert], check=True, capture_output=True)
ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
ctx.load_cert_chain(cert, key)
COLORS = [(40, 110, 190), (60, 150, 90), (170, 100, 50)]


def listen(port, base):
    srv = socket.create_server(('127.0.0.1', port))
    while True:
        c, _ = srv.accept()
        threading.Thread(target=serve, args=(c, port, ctx, base), daemon=True).start()


ts = [threading.Thread(target=listen, args=(p, COLORS[i % 3])) for i, p in enumerate(PORTS)]
[t.start() for t in ts]

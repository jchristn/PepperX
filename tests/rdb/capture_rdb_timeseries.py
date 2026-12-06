"""Capture T-RDB time series vectors (TSDB-TYPE module values) from Redis 8.12.1 (localhost:6391, DB 15) under the
trdb:m11f:ts: prefix.

Usage: python3 capture_rdb_timeseries.py <out.json> [port]. Every key is deleted afterwards.

Each vector: name, det ("bytes": PepperX's encoding must equal Redis's DUMP; "masked": equal except the unused tail of
uncompressed chunks, which Redis leaves uninitialized; "value": history-dependent layout, compared by value), key (the
key name Redis records in the value), dump (Redis DUMP hex), meta, and samples ([timestamp, value text] read back with
TS.RANGE in RESP3, so doubles are exact; "nan", "inf", "-inf" spelled out).

Each legacy case: name, payload (a hand-built module value at an older encoding version, or a malformed one), reply
(what Redis's RESTORE answered), and when Redis accepted it, redump (Redis's DUMP of the restored key) and samples.
"""
import atexit, json, random, socket, struct, sys


class R:
    def __init__(s, port=6391, db=15):
        s.s = socket.create_connection(("127.0.0.1", port)); s.f = s.s.makefile('rb')
        s.cmd("HELLO", "3")
        s.cmd("SELECT", str(db))

    def cmd(s, *a):
        out = b"*%d\r\n" % len(a)
        for x in a:
            if isinstance(x, str): x = x.encode()
            elif isinstance(x, (int, float)): x = repr(x).encode() if isinstance(x, float) else str(x).encode()
            out += b"$%d\r\n%s\r\n" % (len(x), x)
        s.s.sendall(out); return s.read()

    def read(s):
        l = s.f.readline()[:-2]; t = l[:1]; r = l[1:]
        if t == b'+': return r.decode()
        if t == b'-': return Exception(r.decode())
        if t == b':': return int(r)
        if t == b',': return r.decode()
        if t == b'_': return None
        if t == b'#': return r == b't'
        if t in (b'$', b'='):
            n = int(r)
            if n < 0: return None
            return s.f.read(n + 2)[:-2]
        if t in (b'*', b'~', b'>'):
            n = int(r)
            if n < 0: return None
            return [s.read() for _ in range(n)]
        if t == b'%':
            n = int(r)
            return [s.read() for _ in range(2 * n)]
        if t == b'|':
            n = int(r)
            [s.read() for _ in range(2 * n)]
            return s.read()
        raise Exception("bad " + repr(l))


P = 'trdb:m11f:ts:'
r = R(port=int(sys.argv[2]) if len(sys.argv) > 2 else 6391)
keys = []
vectors = []


@atexit.register
def cleanup():
    for kk in keys:
        r.cmd('DEL', kk)


legacy = []


def ok(x):
    if isinstance(x, Exception):
        raise x
    return x


def key(name):
    k = P + name
    keys.append(k)
    r.cmd('DEL', k)
    return k


def text(v):
    if isinstance(v, str):
        return v
    return repr(float(v))


def samples_of(k):
    out = []
    for e in ok(r.cmd('TS.RANGE', k, '-', '+')):
        out.append([e[0], e[1] if isinstance(e[1], str) else text(e[1])])
    return out


def add(name, k, det, meta, inputs=None, suffix=False):
    # Appended series record the exact inputs (RESP3 doubles from TS.RANGE are rounded to 16 digits); the rest record
    # TS.RANGE, whose values are short decimals here.
    samples = samples_of(k) if inputs is None else [[t, v] for t, v in inputs]
    v = {'name': name, 'det': det, 'key': k, 'dump': ok(r.cmd('DUMP', k)).hex(), 'meta': meta, 'samples': samples}
    if suffix:
        v['suffix'] = True
    vectors.append(v)


def meta(retention=0, chunk=4096, uncompressed=False, policy=None, ignore_time=0, ignore_val=0.0, labels=()):
    return {'retention': retention, 'chunkSize': chunk, 'uncompressed': uncompressed, 'policy': policy,
            'ignoreTime': ignore_time, 'ignoreVal': ignore_val, 'labels': [list(x) for x in labels]}


def create(k, m):
    a = ['TS.CREATE', k]
    if m['retention']: a += ['RETENTION', m['retention']]
    if m['chunkSize'] != 4096: a += ['CHUNK_SIZE', m['chunkSize']]
    if m['uncompressed']: a += ['ENCODING', 'UNCOMPRESSED']
    if m['policy']: a += ['DUPLICATE_POLICY', m['policy']]
    if m['ignoreTime'] or m['ignoreVal']: a += ['IGNORE', m['ignoreTime'], m['ignoreVal']]
    if m['labels']:
        a.append('LABELS')
        for lk, lv in m['labels']: a += [lk, lv]
    ok(r.cmd(*a))


def series(name, m, samples, det='bytes'):
    k = key(name)
    create(k, m)
    for ts, v in samples:
        ok(r.cmd('TS.ADD', k, ts, v))
    # With retention, TS.RANGE hides samples a kept chunk still holds, so the inputs are recorded and the value holds a
    # suffix of them (whole chunks are trimmed).
    add(name, k, det, m, samples, suffix=bool(m['retention']))
    return k


rnd = random.Random(11)


def walk(n, start=1000, step=1000, jitter=0):
    out = []
    t = start
    for i in range(n):
        t += step + (rnd.randint(-jitter, jitter) if jitter else 0)
        out.append(t)
    return out


def values(n, kind):
    if kind == 'mixed':
        out = []
        for i in range(n):
            c = i % 7
            if c == 0: out.append(repr(rnd.uniform(-1e6, 1e6)))
            elif c == 1: out.append(str(rnd.randint(-100, 100)))
            elif c == 2: out.append(out[-1] if out else '1')
            elif c == 3: out.append(repr(rnd.random()))
            elif c == 4: out.append(repr(round(rnd.uniform(0, 100), 2)))
            elif c == 5: out.append('-0.5')
            else: out.append(repr(rnd.uniform(-1e-9, 1e-9)))
        return out
    return [repr(float(i % 13) * 1.25) for i in range(n)]


# ---------------- appended series (byte-identical) ----------------
k = key('empty')
ok(r.cmd('TS.CREATE', k))
add('empty', k, 'bytes', meta())
k = key('empty_uncompressed')
ok(r.cmd('TS.CREATE', k, 'ENCODING', 'UNCOMPRESSED'))
add('empty_uncompressed', k, 'masked', meta(uncompressed=True))
k = key('autocreate_one')
ok(r.cmd('TS.ADD', k, 100, 7))
add('autocreate_one', k, 'bytes', meta())
series('labels_two', meta(labels=(('a', 'b'), ('sensor', 't1'))), [(1000, '1.5'), (2000, '2.5')])

ts = walk(3000, jitter=40)
series('many_gorilla', meta(), list(zip(ts, values(3000, 'mixed'))))
ts = walk(400, step=10, jitter=3)
series('small_chunks', meta(chunk=128), list(zip(ts, values(400, 'steady'))))
# Every delta-of-delta bucket, the 64-bit form, and repeated timestamps deltas.
gaps = [0, 5, -3, 40, -60, 500, -900, 3000, -4000, 20000, -30000, 70000, 3000000000, -2999999999, 1, 1, 1, 2 ** 40,
        7, 7, 7]
t = 1
ts = []
d = 1
for g in gaps:
    d = max(1, d + g)
    t += d
    ts.append(t)
series('delta_buckets', meta(), [(x, repr(float(i))) for i, x in enumerate(ts)])
series('special_values', meta(), [(10, 'nan'), (20, '7'), (30, 'NaN'), (40, '-0'), (50, '0'), (60, 'nan'),
                                   (70, '1e308'), (80, '5e-324'), (90, '-1.7976931348623157e308')])
series('uncompressed_full', meta(chunk=160, uncompressed=True), [(i * 10, repr(i * 0.5)) for i in range(1, 101)])
series('uncompressed_partial', meta(chunk=160, uncompressed=True), [(i * 10, repr(i * 0.5)) for i in range(1, 96)],
       det='masked')
for pol in ('BLOCK', 'LAST', 'FIRST', 'MIN', 'MAX', 'SUM'):
    series('policy_' + pol.lower(), meta(policy=pol), [(1, '1'), (2, '2')])
series('ignore', meta(ignore_time=10, ignore_val=0.5), [(1, '1'), (5, '3')])
series('retention_trimmed', meta(retention=1000, chunk=64), [(i * 37, repr(i)) for i in range(1, 201)])
series('large_timestamps', meta(), [(2 ** 50, '1'), (2 ** 50 + 1, '2'), (2 ** 62, '3'), (2 ** 62 + 2 ** 40, '4')])

# Compaction: neither the source's rule nor the destination's source key is in a DUMP.
src = key('rule_source')
dst = key('rule_destination')
ok(r.cmd('TS.CREATE', src))
ok(r.cmd('TS.CREATE', dst))
ok(r.cmd('TS.CREATERULE', src, dst, 'AGGREGATION', 'twa', 10))
for i in range(1, 26):
    ok(r.cmd('TS.ADD', src, i * 3, repr(i * 1.5)))
add('rule_source', src, 'bytes', meta())
add('rule_destination', dst, 'bytes', meta())

# ---------------- history-dependent layouts (compared by value) ----------------
k = series('upsert_out_of_order', meta(policy='LAST', chunk=64), [(i * 10, repr(i)) for i in range(1, 60)], det='value')
for t in (15, 5, 205, 305, 405):
    ok(r.cmd('TS.ADD', k, t, '99', 'ON_DUPLICATE', 'LAST'))
vectors.pop()
add('upsert_out_of_order', k, 'value', meta(policy='LAST', chunk=64))
k = series('deleted_range', meta(chunk=64), [(i * 10, repr(i)) for i in range(1, 60)], det='value')
ok(r.cmd('TS.DEL', k, 100, 300))
vectors.pop()
add('deleted_range', k, 'value', meta(chunk=64))

# The key name inside the value is the key Redis loaded it from, even after RESTORE under another key.
copy = key('renamed_copy')
ok(r.cmd('RESTORE', copy, 0, bytes.fromhex(vectors[3]['dump'])))
renamed_dump = ok(r.cmd('DUMP', copy)).hex()

# ---------------- hand-built payloads ----------------
CH = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_"
CRC_TABLE = []
for i in range(256):
    c = i
    for _ in range(8):
        c = (c >> 1) ^ 0x95ac9329ac4bc9b5 if c & 1 else c >> 1
    CRC_TABLE.append(c)


def crc64(b):
    c = 0
    for x in b:
        c = CRC_TABLE[(c ^ x) & 0xff] ^ (c >> 8)
    return c


def L(n):
    if n < 64: return bytes([n])
    if n < 16384: return bytes([0x40 | (n >> 8), n & 0xff])
    if n < 2 ** 32: return b'\x80' + struct.pack('>I', n)
    return b'\x81' + struct.pack('>Q', n)


def module_payload(encver, items):
    mid = 0
    for c in 'TSDB-TYPE': mid = (mid << 6) | CH.index(c)
    body = b'\x07' + L((mid << 10) | encver)
    for kind, v in items:
        if kind == 'u': body += L(2) + L(v)
        elif kind == 'd': body += L(4) + struct.pack('<d', v)
        else:
            if isinstance(v, str): v = v.encode()
            body += L(5) + L(len(v)) + v
    body += L(0) + struct.pack('<H', 17)
    return body + struct.pack('<Q', crc64(body))


def parse_items(hexs):
    b = bytes.fromhex(hexs)[:-10]
    p = [1]

    def length():
        c = b[p[0]]; p[0] += 1; t = c >> 6
        if t == 0: return c & 63
        if t == 1: v = ((c & 63) << 8) | b[p[0]]; p[0] += 1; return v
        if c == 0x80: v = struct.unpack('>I', b[p[0]:p[0] + 4])[0]; p[0] += 4; return v
        if c == 0x81: v = struct.unpack('>Q', b[p[0]:p[0] + 8])[0]; p[0] += 8; return v
        raise Exception('encoded length')

    def lzf_d(src):
        out = bytearray(); i = 0
        while i < len(src):
            ctrl = src[i]; i += 1
            if ctrl < 32:
                out += src[i:i + ctrl + 1]; i += ctrl + 1
            else:
                ln = ctrl >> 5
                ref = len(out) - ((ctrl & 0x1f) << 8) - 1
                if ln == 7: ln += src[i]; i += 1
                ref -= src[i]; i += 1
                for _ in range(ln + 2): out.append(out[ref]); ref += 1
        return bytes(out)

    def string():
        c = b[p[0]]
        if c >> 6 == 3:
            p[0] += 1
            enc = c & 63
            if enc == 3:
                cl = length(); length(); d = b[p[0]:p[0] + cl]; p[0] += cl; return lzf_d(d)
            n = {0: 1, 1: 2, 2: 4}[enc]
            v = int.from_bytes(b[p[0]:p[0] + n], 'little', signed=True); p[0] += n
            return str(v).encode()
        n = length(); d = b[p[0]:p[0] + n]; p[0] += n; return d

    length()
    items = []
    while True:
        op = length()
        if op == 0: break
        if op == 2: items.append(('u', length()))
        elif op == 4: items.append(('d', struct.unpack('<d', b[p[0]:p[0] + 8])[0])); p[0] += 8
        elif op == 5: items.append(('s', string()))
        else: raise Exception('op %d' % op)
    return items


base_samples = [(10, 1.5), (20, 2.5), (30, -3.0), (45, 2.5)]
bk = key('legacy_base')
ok(r.cmd('TS.CREATE', bk, 'LABELS', 'room', 'kitchen'))
for t, v in base_samples:
    ok(r.cmd('TS.ADD', bk, t, v))
base_items = parse_items(ok(r.cmd('DUMP', bk)).hex())
# [0]key [1]ret [2]chunk [3]opt [4]lastTs [5]lastVal [6]total [7]dp [8]hasSrc [9]ignT [10]ignV [11]labels=1 [12..13]
# [14]rules=0 [15]chunks [16..] chunk
chunk_items = base_items[16:]
labels = [('u', 1), ('s', 'room'), ('s', 'kitchen')]
head = [('s', 'legacy'), ('u', 0)]
sample_list = [('u', len(base_samples))]
for t, v in base_samples:
    sample_list += [('u', t), ('d', v)]
gorilla_chunks = [('u', 1)] + chunk_items
tail = [('u', 45), ('d', 2.5), ('u', 4)]

rules_v9 = [('u', 3)]
rules_v9 += [('s', P + 'none1'), ('u', 10), ('u', 0), ('u', 13), ('u', 0), ('u', 1),
             ('d', 1.0), ('u', 5), ('d', 2.0), ('u', 0), ('u', 10), ('u', 1), ('u', 5), ('u', 1), ('u', 2), ('u', 0)]
rules_v9 += [('s', P + 'none2'), ('u', 10), ('u', 0), ('u', 9), ('u', 0), ('u', 1), ('d', 3.0), ('d', 5.0), ('u', 2)]
rules_v9 += [('s', P + 'none3'), ('u', 10), ('u', 5), ('u', 8), ('u', 0), ('u', 1), ('d', 3.0), ('d', 1.0)]
rules_v5 = [('u', 4)]
rules_v5 += [('s', P + 'none1'), ('u', 10), ('u', 3), ('u', 0), ('d', 4.0), ('u', 0)]
rules_v5 += [('s', P + 'none2'), ('u', 10), ('u', 1), ('u', 0), ('d', 1.0), ('d', 1.0), ('s', 'x')]
rules_v5 += [('s', P + 'none3'), ('u', 10), ('u', 6), ('u', 0), ('d', 1.0), ('u', 1)]
rules_v5 += [('s', P + 'none4'), ('u', 10), ('u', 4), ('u', 0), ('d', 6.0), ('d', 2.0), ('u', 0)]

cases = {
    'v0_samples': (0, head + [('u', 256)] + labels + [('u', 0)] + sample_list),
    'v1_samples_gorilla': (1, head + [('u', 4096), ('u', 2)] + labels + [('u', 0)] + sample_list),
    'v1_samples_uncompressed': (1, head + [('u', 256), ('u', 1)] + labels + [('u', 0)] + sample_list),
    'v2_chunks': (2, head + [('u', 4096), ('u', 2)] + tail + [('u', 0)] + labels + [('u', 0)] + gorilla_chunks),
    'v3_policy': (3, head + [('u', 4096), ('u', 2)] + tail + [('u', 4), ('u', 0)] + labels + [('u', 0)] + gorilla_chunks),
    'v5_rules': (5, head + [('u', 4096), ('u', 2)] + tail + [('u', 2), ('u', 0)] + labels + rules_v5 + gorilla_chunks),
    'v8_ignore': (8, head + [('u', 4096), ('u', 2)] + tail + [('u', 0), ('u', 0), ('u', 7), ('d', 0.25)] + labels
                  + [('u', 0)] + gorilla_chunks),
    'v9_rules_and_source': (9, head + [('u', 4096), ('u', 2)] + tail + [('u', 1), ('u', 1), ('s', P + 'origin'),
                                                                        ('u', 0), ('d', 0.0)] + labels + rules_v9
                            + gorilla_chunks),
    'bad_encver_10': (10, base_items),
    'bad_no_chunks': (9, base_items[:15] + [('u', 0)]),
    'bad_total_mismatch': (9, base_items[:6] + [('u', 5)] + base_items[7:]),
    'bad_chunk_size': (9, base_items[:2] + [('u', 4095)] + base_items[3:]),
    'bad_index': (9, base_items[:18] + [('u', 4096 * 8 + 1)] + base_items[19:]),
    'bad_rule_bucket': (9, base_items[:14] + [('u', 1), ('s', 'x'), ('u', 0), ('u', 0), ('u', 3), ('u', 0), ('u', 1),
                                               ('d', 0.0)] + base_items[15:]),
    'bad_rule_type': (9, base_items[:14] + [('u', 1), ('s', 'x'), ('u', 10), ('u', 0), ('u', 99), ('u', 0), ('u', 1),
                                             ('d', 0.0)] + base_items[15:]),
    'bad_truncated': (9, base_items[:-1]),
    'bad_item_kind': (9, base_items[:1] + [('u', 0)] + base_items[2:12] + [('u', 5)] + base_items[13:]),
}
for name, (encver, items) in cases.items():
    payload = module_payload(encver, items)
    lk = key('legacy_' + name)
    reply = r.cmd('RESTORE', lk, 0, payload, 'REPLACE')
    case = {'name': name, 'encver': encver, 'payload': payload.hex(),
            'reply': ('-' + str(reply)) if isinstance(reply, Exception) else reply}
    if not isinstance(reply, Exception):
        case['redump'] = ok(r.cmd('DUMP', lk)).hex()
        case['samples'] = samples_of(lk)
        info = ok(r.cmd('TS.INFO', lk))
        d = dict(zip(info[0::2], info[1::2]))
        case['info'] = {'chunkSize': d.get(b'chunkSize', d.get('chunkSize')),
                        'rules': len(d.get(b'rules', d.get('rules')) or []),
                        'sourceKey': None if d.get(b'sourceKey', d.get('sourceKey')) is None else 'set'}
    legacy.append(case)

out = {'redis': '8.12.1', 'prefix': P, 'renamedDump': renamed_dump, 'vectors': vectors, 'legacy': legacy}
with open(sys.argv[1], 'w') as f:
    json.dump(out, f, indent=1)
print('vectors', len(vectors), 'legacy', len(legacy))
for c in legacy:
    print(c['name'], c['reply'], c.get('info'))

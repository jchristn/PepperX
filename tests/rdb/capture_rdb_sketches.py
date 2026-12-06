"""Capture T-RDB-60 sketch module vectors (Bloom, Cuckoo, Count-min, Top-K, t-digest) from Redis 8.12.1.

Usage: python3 capture_rdb_sketches.py <out.json> [port]. Uses localhost:<port> (default 6391), DB 15, keys under
trdb:m11f:sk:, and deletes every key afterwards.

Each vector: name, type, dump (Redis DUMP hex), info (the type's INFO reply as a flat list), probes (per-item
answers), and type-specific extras (Top-K list, t-digest quantiles), all read from the dump restored under a
second key, so they describe the value as RESTORE loads it. Legacy vectors add 'legacy' (a hand-built payload
with an older encoding version that Redis's RESTORE accepted; 'dump' is Redis's DUMP after that RESTORE). Rejected
vectors hold payloads Redis refuses with 'ERR Bad data format'.
"""
import json, socket, struct, sys

P = 'trdb:m11f:sk:'


class R:
    def __init__(s, port=6391, db=15):
        s.s = socket.create_connection(("127.0.0.1", port)); s.f = s.s.makefile('rb')
        s.cmd("SELECT", str(db))

    def cmd(s, *a):
        out = b"*%d\r\n" % len(a)
        for x in a:
            if isinstance(x, str): x = x.encode()
            elif isinstance(x, (int, float)): x = str(x).encode()
            out += b"$%d\r\n%s\r\n" % (len(x), x)
        s.s.sendall(out); return s.read()

    def read(s):
        l = s.f.readline()[:-2]; t = l[:1]; r = l[1:]
        if t == b'+': return r.decode()
        if t == b'-': return Exception(r.decode())
        if t == b':': return int(r)
        if t == b'$':
            n = int(r)
            if n < 0: return None
            return s.f.read(n + 2)[:-2]
        if t == b'*':
            n = int(r)
            if n < 0: return None
            return [s.read() for _ in range(n)]
        raise Exception("bad " + repr(l))


def ok(x):
    if isinstance(x, Exception): raise x
    return x


def text(x):
    if isinstance(x, bytes): return x.decode('latin-1')
    if isinstance(x, list): return [text(i) for i in x]
    return x


# ---- payload building (legacy and rejected vectors) ----

def crc64(data):
    poly = 0x95ac9329ac4bc9b5  # Jones, reflected
    crc = 0
    for b in data:
        crc ^= b
        for _ in range(8):
            crc = (crc >> 1) ^ poly if crc & 1 else crc >> 1
    return crc


def rlen(n):
    if n < 64: return bytes([n])
    if n < 16384: return bytes([0x40 | (n >> 8), n & 0xff])
    if n <= 0xffffffff: return b'\x80' + struct.pack('>I', n)
    return b'\x81' + struct.pack('>Q', n)


CH = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_"


def module_id(name, ver):
    i = 0
    for c in name: i = (i << 6) | CH.index(c)
    return (i << 10) | ver


def payload(name, ver, items):
    body = b'\x07' + rlen(module_id(name, ver))
    for kind, v in items:
        if kind == 'u':
            body += rlen(2) + rlen(v & 0xffffffffffffffff)
        elif kind == 'd':
            body += rlen(4) + struct.pack('<d', v)
        elif kind == 'b':
            body += rlen(5) + rlen(len(v)) + v
        else:
            raise Exception(kind)
    body += rlen(0)
    body += struct.pack('<H', 17)
    return body + struct.pack('<Q', crc64(body))


def items_of(dump):
    """Module items of a DUMP payload (uncompressed strings only are needed by callers that rebuild)."""
    from_hex = dump
    r = Rd(from_hex[:-10])
    assert r.byte() == 7
    mid = r.length()[0]
    out = []
    while True:
        op = r.length()[0]
        if op == 0: break
        if op == 2: out.append(('u', r.length()[0]))
        elif op == 4: out.append(('d', struct.unpack('<d', r.take(8))[0]))
        elif op == 5: out.append(('b', r.string()))
        else: raise Exception('op %d' % op)
    return mid & 1023, out


class Rd:
    def __init__(s, b): s.b = b; s.p = 0
    def byte(s): v = s.b[s.p]; s.p += 1; return v
    def take(s, n): v = s.b[s.p:s.p + n]; s.p += n; return v
    def length(s):
        c = s.byte(); t = c >> 6
        if t == 0: return c & 63, False
        if t == 1: return ((c & 63) << 8) | s.byte(), False
        if c == 0x80: return struct.unpack('>I', s.take(4))[0], False
        if c == 0x81: return struct.unpack('>Q', s.take(8))[0], False
        return c & 63, True
    def string(s):
        n, enc = s.length()
        if not enc: return s.take(n)
        if n == 3:
            cl = s.length()[0]; ul = s.length()[0]; return lzf_d(s.take(cl), ul)
        raise Exception('int-encoded module string')


def lzf_d(src, outlen):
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
    assert len(out) == outlen
    return bytes(out)


# ---- capture ----

r = R(port=int(sys.argv[2]) if len(sys.argv) > 2 else 6391)
keys = []
vectors = []
PROBES = ['a', 'b', 'c', 'd', 'zz', 'nope', '', 'x\x00y', '\xff\xfe'] + ['i%d' % i for i in range(60)]


def k(name):
    key = P + name
    keys.append(key)
    r.cmd('DEL', key)
    return key


def run(key, cmds):
    for c in cmds:
        ok(r.cmd(c[0], key, *c[1:]))


def answers(t, key):
    a = {}
    if t == 'bloom':
        a['info'] = text(ok(r.cmd('BF.INFO', key)))
        a['probes'] = [[p.encode('latin-1').hex(), ok(r.cmd('BF.EXISTS', key, p.encode('latin-1')))] for p in PROBES]
    elif t == 'cuckoo':
        a['info'] = text(ok(r.cmd('CF.INFO', key)))
        a['probes'] = [[p.encode('latin-1').hex(), ok(r.cmd('CF.COUNT', key, p.encode('latin-1')))] for p in PROBES]
    elif t == 'cms':
        a['info'] = text(ok(r.cmd('CMS.INFO', key)))
        a['probes'] = [[p.encode('latin-1').hex(), ok(r.cmd('CMS.QUERY', key, p.encode('latin-1')))[0]] for p in PROBES]
    elif t == 'topk':
        a['info'] = text(ok(r.cmd('TOPK.INFO', key)))
        lst = ok(r.cmd('TOPK.LIST', key, 'WITHCOUNT'))
        a['list'] = [[lst[i].hex(), lst[i + 1]] for i in range(0, len(lst), 2)]
        a['probes'] = [[p.encode('latin-1').hex(), ok(r.cmd('TOPK.QUERY', key, p.encode('latin-1')))[0]] for p in PROBES]
    elif t == 'tdigest':
        a['info'] = text(ok(r.cmd('TDIGEST.INFO', key)))
        qs = ['0', '0.01', '0.1', '0.25', '0.5', '0.75', '0.9', '0.99', '1']
        a['quantiles'] = [[q, text(v)] for q, v in zip(qs, ok(r.cmd('TDIGEST.QUANTILE', key, *qs)))]
        a['min'] = text(ok(r.cmd('TDIGEST.MIN', key)))
        a['max'] = text(ok(r.cmd('TDIGEST.MAX', key)))
    return a


def vector(name, t, cmds, setup=None):
    key = k(name)
    if setup: setup(key)
    run(key, cmds)
    dump = ok(r.cmd('DUMP', key))
    v = {'name': name, 'type': t, 'dump': dump.hex()}
    # Answers come from the value as RESTORE loads it (a Top-K item cut at a NUL keeps its full length only until
    # it is reloaded; t-digest compresses while saving).
    loaded = k(name + ':loaded')
    ok(r.cmd('RESTORE', loaded, '0', dump))
    v.update(answers(t, loaded))
    vectors.append(v)
    return v


def adds(cmd, items, per=1):
    return [[cmd] + items[i:i + per] for i in range(0, len(items), per)]


items40 = ['i%d' % i for i in range(40)]

# Bloom
vector('bf-empty', 'bloom', [['BF.RESERVE', '0.01', '10']])
vector('bf-basic', 'bloom', [['BF.RESERVE', '0.01', '100'], ['BF.MADD', 'a', 'b', 'c']])
vector('bf-default', 'bloom', [['BF.ADD', 'a']])
vector('bf-scaling', 'bloom', [['BF.RESERVE', '0.001', '4', 'EXPANSION', '2']] + adds('BF.ADD', items40))
vector('bf-expansion3', 'bloom', [['BF.RESERVE', '0.05', '3', 'EXPANSION', '3']] + adds('BF.ADD', items40[:20]))
vector('bf-nonscaling', 'bloom', [['BF.RESERVE', '0.1', '50', 'NONSCALING'], ['BF.MADD'] + items40[:10]])
vector('bf-insert', 'bloom', [['BF.INSERT', 'CAPACITY', '7', 'ERROR', '0.2', 'ITEMS'] + items40[:25]])

# Cuckoo
vector('cf-basic', 'cuckoo', [['CF.RESERVE', '8'], ['CF.ADD', 'a']])
vector('cf-default', 'cuckoo', [['CF.ADD', 'a'], ['CF.ADD', 'b'], ['CF.ADD', 'a']])
vector('cf-multi', 'cuckoo', [['CF.RESERVE', '4', 'BUCKETSIZE', '1', 'MAXITERATIONS', '5', 'EXPANSION', '2']] + adds('CF.ADD', items40[:24]))
vector('cf-deletes', 'cuckoo', [['CF.RESERVE', '64']] + adds('CF.ADD', items40[:30]) + [['CF.DEL', 'i3'], ['CF.DEL', 'i7'], ['CF.DEL', 'i11']])
vector('cf-bucket4', 'cuckoo', [['CF.RESERVE', '100', 'BUCKETSIZE', '4', 'MAXITERATIONS', '30', 'EXPANSION', '1']] + adds('CF.ADDNX', items40) + [['CF.ADD', 'i1']])
vector('cf-noexpand', 'cuckoo', [['CF.RESERVE', '16', 'EXPANSION', '0'], ['CF.INSERT', 'NOCREATE', 'ITEMS', 'a', 'b', 'c']])

# Count-min
vector('cms-empty', 'cms', [['CMS.INITBYDIM', '5', '2']])
vector('cms-dim', 'cms', [['CMS.INITBYDIM', '10', '3'], ['CMS.INCRBY', 'a', '3', 'b', '5', 'c', '1']])
vector('cms-prob', 'cms', [['CMS.INITBYPROB', '0.01', '0.01'], ['CMS.INCRBY'] + [x for i in items40 for x in (i, str(len(i)))]])
vector('cms-cell1', 'cms', [['CMS.INITBYDIM', '8', '2', 'CELL_SIZE', '1'], ['CMS.INCRBY', 'a', '200', 'b', '7']])
vector('cms-cell2', 'cms', [['CMS.INITBYDIM', '8', '2', 'CELL_SIZE', '2'], ['CMS.INCRBY', 'a', '60000', 'b', '7']])
vector('cms-cell8', 'cms', [['CMS.INITBYDIM', '8', '2', 'CELL_SIZE', '8'], ['CMS.INCRBY', 'a', '9000000000', 'b', '7']])


def cms_merge(key):
    s1, s2 = k('cms-src1'), k('cms-src2')
    ok(r.cmd('CMS.INITBYDIM', s1, '16', '4')); ok(r.cmd('CMS.INCRBY', s1, 'a', '2', 'b', '3'))
    ok(r.cmd('CMS.INITBYDIM', s2, '16', '4')); ok(r.cmd('CMS.INCRBY', s2, 'b', '4', 'c', '9'))
    ok(r.cmd('CMS.INITBYDIM', key, '16', '4'))
    ok(r.cmd('CMS.MERGE', key, '2', s1, s2, 'WEIGHTS', '1', '3'))


vector('cms-merge', 'cms', [], setup=cms_merge)

# Top-K (Redis decays with random draws, so the state is captured, not rebuilt)
vector('tk-empty', 'topk', [['TOPK.RESERVE', '3']])
vector('tk-basic', 'topk', [['TOPK.RESERVE', '2', '4', '3', '0.9'], ['TOPK.ADD', 'a', 'b', 'a']])
vector('tk-many', 'topk', [['TOPK.RESERVE', '5', '8', '7', '0.9']] + [['TOPK.ADD'] + ['i%d' % (j % (i + 1)) for j in range(i)] for i in range(1, 30)])
vector('tk-binary', 'topk', [['TOPK.RESERVE', '4', '16', '4', '0.5'], ['TOPK.ADD', b'\xff\xfe'.decode('latin-1'), 'sp ace', '', 'x\x00y', b'\xff\xfe'.decode('latin-1')]])
vector('tk-incrby', 'topk', [['TOPK.RESERVE', '3', '50', '5', '1'], ['TOPK.INCRBY', 'a', '1000', 'b', '7', 'c', '0', 'd', '99']])

# t-digest
vector('td-empty', 'tdigest', [['TDIGEST.CREATE']])
vector('td-basic', 'tdigest', [['TDIGEST.CREATE', 'COMPRESSION', '10'], ['TDIGEST.ADD', '1', '2', '3']])
vector('td-unmerged', 'tdigest', [['TDIGEST.CREATE'], ['TDIGEST.ADD', '5', '-1.5', '1e10', '0.25']])
vector('td-many', 'tdigest', [['TDIGEST.CREATE', 'COMPRESSION', '50']] + [['TDIGEST.ADD'] + [repr((i * 37 % 101) / 7.0 + j) for j in range(10)] for i in range(60)])


def td_merge(key):
    s1, s2 = k('td-src1'), k('td-src2')
    ok(r.cmd('TDIGEST.CREATE', s1)); ok(r.cmd('TDIGEST.ADD', s1, *[str(i) for i in range(50)]))
    ok(r.cmd('TDIGEST.CREATE', s2, 'COMPRESSION', '20')); ok(r.cmd('TDIGEST.ADD', s2, *[str(i * 0.5) for i in range(80)]))
    ok(r.cmd('TDIGEST.MERGE', key, '2', s1, s2, 'COMPRESSION', '30'))


vector('td-merge', 'tdigest', [], setup=td_merge)
vector('td-reset', 'tdigest', [['TDIGEST.CREATE', 'COMPRESSION', '40'], ['TDIGEST.ADD', '1', '2', '3'], ['TDIGEST.RESET']])

# ---- legacy encodings Redis still loads ----

legacy = []
rejected = []
by_name = {v['name']: v for v in vectors}


def restore_case(name, t, pay):
    key = k(name)
    res = r.cmd('RESTORE', key, '0', pay)
    if isinstance(res, Exception):
        return str(res)
    v = {'name': name, 'type': t, 'legacy': pay.hex(), 'dump': ok(r.cmd('DUMP', key)).hex()}
    v.update(answers(t, key))
    legacy.append(v)
    return 'OK'


def must(res, name):
    if res != 'OK': raise Exception(name + ': ' + res)


_, bf = items_of(bytes.fromhex(by_name['bf-scaling']['dump']))
links = bf[4:]
must(restore_case('bf-enc3', 'bloom', payload('MBbloom--', 3, bf[:3] + links)), 'bf-enc3')
must(restore_case('bf-enc2', 'bloom', payload('MBbloom--', 2, bf[:3] + links)), 'bf-enc2')
must(restore_case('bf-enc1', 'bloom', payload('MBbloom--', 1, bf[:2] + links)), 'bf-enc1')
_, cf = items_of(bytes.fromhex(by_name['cf-deletes']['dump']))
must(restore_case('cf-enc3', 'cuckoo', payload('MBbloomCF', 3, cf[:3] + [cf[8]])), 'cf-enc3')
_, cfm = items_of(bytes.fromhex(by_name['cf-multi']['dump']))
nf = cfm[0][1]
datas = [cfm[7 + 2 * i + 1] for i in range(nf)]
must(restore_case('cf-enc2-multi', 'cuckoo', payload('MBbloomCF', 2, [cfm[0], ('u', 1), cfm[2]] + [('b', d[1][:2]) for d in datas])), 'cf-enc2-multi')
_, cms = items_of(bytes.fromhex(by_name['cms-dim']['dump']))
must(restore_case('cms-enc0', 'cms', payload('CMSk-TYPE', 0, cms[:3] + cms[4:])), 'cms-enc0')
_, td = items_of(bytes.fromhex(by_name['td-many']['dump']))
must(restore_case('td-enc9', 'tdigest', payload('TDIS-TYPE', 9, td)), 'td-enc9')


def reject(name, mod, ver, items):
    res = restore_case(name, 'none', payload(mod, ver, items))
    rejected.append({'name': name, 'payload': payload(mod, ver, items).hex(), 'redis': res})


_, bfb = items_of(bytes.fromhex(by_name['bf-basic']['dump']))
reject('bf-enc5', 'MBbloom--', 5, bfb)
reject('bf-nofilters', 'MBbloom--', 4, [bfb[0], ('u', 0)] + bfb[2:4])
reject('bf-size-mismatch', 'MBbloom--', 4, [('u', 9)] + bfb[1:])
reject('bf-link-over-capacity', 'MBbloom--', 4, bfb[:-1] + [('u', 1000)])
reject('bf-growth0', 'MBbloom--', 4, bfb[:3] + [('u', 0)] + bfb[4:])
reject('bf-bad-hashes', 'MBbloom--', 4, bfb[:6] + [('u', 3)] + bfb[7:])
reject('bf-enc0-bits', 'MBbloom--', 0, bfb[:2] + bfb[4:8] + bfb[10:])
_, cfb = items_of(bytes.fromhex(by_name['cf-basic']['dump']))
reject('cf-enc5', 'MBbloomCF', 5, cfb)
reject('cf-sub-not-pow2', 'MBbloomCF', 4, cfb[:7] + [('u', 3), ('b', cfb[8][1][:6])])
reject('cf-data-length', 'MBbloomCF', 4, cfb[:8] + [('b', cfb[8][1][:7])])
reject('cf-bucket0', 'MBbloomCF', 4, cfb[:4] + [('u', 0)] + cfb[5:])
reject('cf-expansion0-multi', 'MBbloomCF', 4, [('u', 2)] + cfb[1:6] + [('u', 0)] + cfb[7:] + cfb[7:])
_, cmb = items_of(bytes.fromhex(by_name['cms-dim']['dump']))
reject('cms-enc2', 'CMSk-TYPE', 2, cmb)
reject('cms-length', 'CMSk-TYPE', 1, cmb[:4] + [('b', cmb[4][1][:-1])])
reject('cms-cell3', 'CMSk-TYPE', 1, cmb[:3] + [('u', 3)] + cmb[4:])
reject('cms-counter', 'CMSk-TYPE', 1, cmb[:2] + [('u', 1 << 63)] + cmb[3:])
reject('cms-width0', 'CMSk-TYPE', 1, [('u', 0)] + cmb[1:4] + [('b', b'')])
_, tkb = items_of(bytes.fromhex(by_name['tk-basic']['dump']))
reject('tk-enc1', 'TopK-TYPE', 1, tkb)
reject('tk-k0', 'TopK-TYPE', 0, [('u', 0)] + tkb[1:6])
reject('tk-heap-length', 'TopK-TYPE', 0, tkb[:5] + [('b', tkb[5][1][:-1])] + tkb[6:])
reject('tk-item-no-nul', 'TopK-TYPE', 0, tkb[:6] + [('b', b'b')] + tkb[7:])
_, tdb = items_of(bytes.fromhex(by_name['td-basic']['dump']))
reject('td-cap', 'TDIS-TYPE', 0, tdb[:3] + [('u', 71)] + tdb[4:])
reject('td-unmerged', 'TDIS-TYPE', 0, tdb[:5] + [('u', 1)] + tdb[6:])
reject('td-weight-sum', 'TDIS-TYPE', 0, tdb[:7] + [('d', 4.0)] + tdb[8:])
reject('td-min-inf', 'TDIS-TYPE', 0, tdb[:1] + [('d', float('-inf'))] + tdb[2:])
reject('td-fractional-weight', 'TDIS-TYPE', 0, tdb[:12] + [('d', 0.5)] + tdb[13:])

for key in keys:
    r.cmd('DEL', key)

json.dump({'source': 'redis:8.12.1 (RedisBloom 8.12.0)', 'vectors': vectors, 'legacy': legacy, 'rejected': rejected},
          open(sys.argv[1], 'w'), indent=1)
print('vectors', len(vectors), 'legacy', len(legacy), 'rejected', len(rejected))
for x in rejected: print(x['name'], x['redis'])

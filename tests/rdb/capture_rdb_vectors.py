"""Capture T-RDB vectors from Redis 8.12.1 (localhost:6391, DB 15) under the trdb:a31d: prefix.

Usage: python3 capture_rdb_vectors.py <out.json> [port]. Writes the vectors to <out.json>. Every key is deleted afterwards.
Each vector: name, kind, det (PepperX encode must be byte-identical), dump (Redis DUMP hex),
value (logical value), and for legacy vectors 'legacy' (hand-built payload hex) whose RESTORE
Redis accepted and whose DUMP afterwards is 'dump'.
"""
import json, socket, struct, sys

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
            d = s.f.read(n + 2)[:-2]; return d
        if t == b'*':
            n = int(r)
            if n < 0: return None
            return [s.read() for _ in range(n)]
        if t == b'%':
            n = int(r)
            return [s.read() for _ in range(2*n)]
        raise Exception("bad " + repr(l))


P = 'trdb:a31d:'
r = R(port=int(sys.argv[2]) if len(sys.argv) > 2 else 6391)
vectors = []
keys = []
T0 = 4102444800000  # 2100-01-01, far future absolute expiries


def ok(x):
    if isinstance(x, Exception):
        raise x
    return x


def h(b):
    if isinstance(b, str):
        b = b.encode()
    return b.hex()


def dump(k):
    return ok(r.cmd('DUMP', k)).hex()


def key(name):
    k = P + name
    keys.append(k)
    r.cmd('DEL', k)
    return k


def add(name, kind, det, k, value, **extra):
    v = {'name': name, 'kind': kind, 'det': det, 'dump': dump(k), 'value': value}
    v.update(extra)
    vectors.append(v)


# ---------------- strings ----------------
def string_vec(name, data, det=True):
    k = key(name)
    ok(r.cmd('SET', k, data))
    add(name, 'string', det, k, {'bytes': h(data)})


string_vec('str_raw', b'hello')
string_vec('str_empty', b'')
string_vec('str_int8', b'12')
string_vec('str_int8_neg', b'-128')
string_vec('str_int16', b'12345')
string_vec('str_int32', b'1234567890')
string_vec('str_int32_min', b'-2147483648')
string_vec('str_int64_text', b'12345678901234')
string_vec('str_leading_zero', b'007')
string_vec('str_plus_sign', b'+5')
string_vec('str_binary', bytes(range(256)))
string_vec('str_lzf_100', b'a' * 100)
string_vec('str_lzf_21', b'abcabcabcabcabcabcabc')
string_vec('str_20_repeat', b'a' * 20)
string_vec('str_lzf_text', (b'The quick brown fox jumps over the lazy dog. ' * 40))
string_vec('str_incompressible', bytes((i * 151 + 17) % 256 for i in range(200)))
string_vec('str_long_lzf', bytes(i % 7 for i in range(20000)))

k = key('hll_sparse')
ok(r.cmd('PFADD', k, *['m%d' % i for i in range(50)]))
add('hll_sparse', 'string', True, k, {'bytes': h(ok(r.cmd('GET', k)))})
k = key('hll_dense')
ok(r.cmd('PFADD', k, *['m%d' % i for i in range(3000)]))
add('hll_dense', 'string', True, k, {'bytes': h(ok(r.cmd('GET', k)))})
k = key('bitmap_setbit')
for off in (0, 7, 100, 1000, 7999):
    ok(r.cmd('SETBIT', k, off, 1))
add('bitmap_setbit', 'string', True, k, {'bytes': h(ok(r.cmd('GET', k)))})


# ---------------- lists ----------------
def list_vec(name, elems, det=True):
    k = key(name)
    ok(r.cmd('RPUSH', k, *elems))
    add(name, 'list', det, k, {'elements': [h(e) for e in elems]})


list_vec('list_small', [b'a', b'b', b'1', b'-5', b'bin\x00\xff', b''])
list_vec('list_ints', [str(x).encode() for x in (0, 127, 128, -1, -64, -4096, 4095, 4096, -32768, 32767, 32768,
                                                    -8388608, 8388607, 8388608, -2147483648, 2147483647,
                                                    2147483648, -9223372036854775808, 9223372036854775807)]
         + [b'9223372036854775808', b'01', b'1.5', b' 1', b'-0'])
list_vec('list_strlen_forms', [b'x' * 63, b'y' * 64, b'z' * 4095, b'w' * 4096])
list_vec('list_medium', [b'element-%d' % i for i in range(200)])
list_vec('list_multi_node', [b'element-%05d' % i for i in range(2000)])
list_vec('list_plain_node', [b'a', b'b' * 10000, b'c', b'd'])
list_vec('list_compressible_node', [b'x' * 50 for _ in range(30)])
list_vec('list_boundary_8192', [b'q' * 8185])
list_vec('list_boundary_8193', [b'q' * 8186])


# ---------------- sets ----------------
def set_vec(name, members, det=True, ttl=None):
    k = key(name)
    ok(r.cmd('SADD', k, *members))
    tt = {}
    if ttl:
        for m, at in ttl:
            ok(r.cmd('SPEXPIREAT', k, at, 'MEMBERS', 1, m))
            tt[h(m)] = at
    add(name, 'set', det, k, {'members': [h(m) for m in members], 'ttl': tt})


set_vec('set_intset16', [b'3', b'1', b'2', b'-7'])
set_vec('set_intset32', [b'70000', b'1'])
set_vec('set_intset64', [b'5000000000', b'1', b'-5000000000'])
set_vec('set_intset_512', [str(i * 3).encode() for i in range(512)])
set_vec('set_ht_513_ints', [str(i * 3).encode() for i in range(513)], det=False)
set_vec('set_listpack', [b'apple', b'banana', b'1', b'cherry'])
set_vec('set_listpack_binary', [b'\x00\x01', b'\xff' * 10, b'tab\there'])
set_vec('set_listpack_128', [b'member-%d' % i for i in range(128)])
set_vec('set_ht_129', [b'member-%d' % i for i in range(129)], det=False)
set_vec('set_ht_long_member', [b'a', b'm' * 65], det=False)
set_vec('set_listpack_64', [b'a', b'm' * 64])
set_vec('set_ttl_listpack', [b'a', b'b', b'c', b'd'], ttl=[(b'c', T0 + 5000), (b'a', T0 + 1000)])
set_vec('set_ttl_ints', [b'1', b'2', b'3'], ttl=[(b'2', T0 + 7)])
set_vec('set_ttl_metadata', [b'member-%d' % i for i in range(140)], det=False,
        ttl=[(b'member-3', T0 + 300), (b'member-77', T0 + 100)])


# ---------------- sorted sets ----------------
def zset_vec(name, entries, det=True):
    k = key(name)
    args = []
    for m, s in entries:
        args += [s, m]
    ok(r.cmd('ZADD', k, *args))
    add(name, 'zset', det, k, {'entries': [[h(m), s] for m, s in entries]})


zset_vec('zset_small', [(b'a', '1'), (b'b', '2.5'), (b'c', '-3'), (b'd', '0'), (b'e', '1e20'),
                        (b'f', '0.1'), (b'g', 'inf'), (b'h', '-inf'), (b'i', '1'), (b'j', '-0.000001'),
                        (b'k', '9007199254740993'), (b'l', '123456789012345678')])
zset_vec('zset_128', [(b'member-%d' % i, str(i * 1.5)) for i in range(128)])
zset_vec('zset_skiplist_129', [(b'member-%d' % i, str(i * 1.5)) for i in range(129)])
zset_vec('zset_skiplist_long', [(b'a', '1'), (b'm' * 65, '2'), (b'z', '-1.25')])
zset_vec('zset_binary', [(b'\x00', '1'), (b'\xff\xfe', '2'), (b'5', '5')])


# ---------------- hashes ----------------
def hash_vec(name, fields, det=True, ttl=None):
    k = key(name)
    args = []
    for f, v in fields:
        args += [f, v]
    ok(r.cmd('HSET', k, *args))
    tt = {}
    if ttl:
        for f, at in ttl:
            ok(r.cmd('HPEXPIREAT', k, at, 'FIELDS', 1, f))
            tt[f] = at
    add(name, 'hash', det, k, {'fields': [[h(f), h(v), tt.get(f, 0)] for f, v in fields]})


hash_vec('hash_small', [(b'name', b'pepper'), (b'count', b'42'), (b'neg', b'-1'), (b'bin', b'\x00\xff'), (b'e', b'')])
hash_vec('hash_512', [(b'f%d' % i, b'v%d' % i) for i in range(512)])
hash_vec('hash_ht_513', [(b'f%d' % i, b'v%d' % i) for i in range(513)], det=False)
hash_vec('hash_ht_long_value', [(b'a', b'1'), (b'b', b'v' * 65)], det=False)
hash_vec('hash_ttl_listpack', [(b'a', b'1'), (b'b', b'2'), (b'c', b'3'), (b'd', b'4')],
         ttl=[(b'c', T0 + 5000), (b'a', T0 + 1000), (b'd', T0 + 1000)])
hash_vec('hash_ttl_metadata', [(b'f%d' % i, b'v%d' % i) for i in range(520)], det=False,
         ttl=[(b'f3', T0 + 300), (b'f77', T0 + 100)])
hash_vec('hash_ttl_long_value', [(b'a', b'x' * 70), (b'b', b'2')], det=False, ttl=[(b'b', T0 + 1)])


# ---------------- streams ----------------
def sid(s):
    return s.decode() if isinstance(s, bytes) else s


def stream_value(k, idmp=None):
    full = ok(r.cmd('XINFO', 'STREAM', k, 'FULL', 'COUNT', 0))
    d = dict(zip([sid(x) for x in full[0::2]], full[1::2]))
    entries = [[sid(e[0]), [h(x) for x in e[1]]] for e in d['entries']]
    groups = []
    for g in d['groups']:
        gd = dict(zip([sid(x) for x in g[0::2]], g[1::2]))
        pend = [[sid(p[0]), h(p[1]), p[2], p[3]] for p in gd['pending']]
        cons = []
        for c in gd['consumers']:
            cd = dict(zip([sid(x) for x in c[0::2]], c[1::2]))
            cons.append([h(cd['name']), cd['seen-time'], cd['active-time']])
        er = gd.get('entries-read')
        groups.append({'name': h(gd['name']), 'lastId': sid(gd['last-delivered-id']), 'entriesRead': er,
                       'pending': pend, 'consumers': cons, 'raw': repr(g)})
    return {'entries': entries, 'lastId': sid(d['last-generated-id']), 'maxDeletedId': sid(d['max-deleted-entry-id']),
            'entriesAdded': d['entries-added'], 'firstId': sid(d['recorded-first-entry-id']),
            'groups': groups, 'idmp': idmp, 'raw': repr(full)}


k = key('stream_small')
for i in range(3):
    ok(r.cmd('XADD', k, '1000-%d' % i, 'field', 'v%d' % i, 'n', str(i)))
add('stream_small', 'stream', True, k, stream_value(k))

k = key('stream_mixed_fields')
ok(r.cmd('XADD', k, '5-1', 'a', '1', 'b', '2'))
ok(r.cmd('XADD', k, '5-2', 'a', '3'))
ok(r.cmd('XADD', k, '6-0', 'c', 'x' * 30, 'd', '-17'))
ok(r.cmd('XADD', k, '7000000000000-5', 'a', '1', 'b', 'binary\x00'))
add('stream_mixed_fields', 'stream', True, k, stream_value(k))

k = key('stream_multi_node')
for i in range(250):
    ok(r.cmd('XADD', k, '100-%d' % (i + 1), 'f', 'value-%d' % i))
add('stream_multi_node', 'stream', True, k, stream_value(k))

k = key('stream_bytes_split')
for i in range(40):
    ok(r.cmd('XADD', k, '200-%d' % (i + 1), 'f', 'y' * 200))
add('stream_bytes_split', 'stream', True, k, stream_value(k))

k = key('stream_deleted')
for i in range(5):
    ok(r.cmd('XADD', k, '300-%d' % (i + 1), 'f', str(i)))
ok(r.cmd('XDEL', k, '300-2', '300-5'))
add('stream_deleted', 'stream', False, k, stream_value(k))

k = key('stream_empty')
ok(r.cmd('XGROUP', 'CREATE', k, 'g', '$', 'MKSTREAM'))
add('stream_empty', 'stream', True, k, stream_value(k))

k = key('stream_groups')
for i in range(6):
    ok(r.cmd('XADD', k, '400-%d' % (i + 1), 'f', str(i)))
ok(r.cmd('XGROUP', 'CREATE', k, 'g2', '0'))
ok(r.cmd('XGROUP', 'CREATE', k, 'g1', '0'))
ok(r.cmd('XGROUP', 'CREATE', k, 'g3', '$'))
ok(r.cmd('XREADGROUP', 'GROUP', 'g1', 'bob', 'COUNT', 2, 'STREAMS', k, '>'))
ok(r.cmd('XREADGROUP', 'GROUP', 'g1', 'alice', 'COUNT', 2, 'STREAMS', k, '>'))
ok(r.cmd('XACK', k, 'g1', '400-1'))
ok(r.cmd('XCLAIM', k, 'g1', 'alice', 0, '400-2'))
ok(r.cmd('XGROUP', 'CREATECONSUMER', k, 'g1', 'carol'))
ok(r.cmd('XREADGROUP', 'GROUP', 'g2', 'dave', 'STREAMS', k, '>'))
add('stream_groups', 'stream', True, k, stream_value(k))

k = key('stream_nack')
for i in range(4):
    ok(r.cmd('XADD', k, '500-%d' % (i + 1), 'f', str(i)))
ok(r.cmd('XGROUP', 'CREATE', k, 'g', '0'))
ok(r.cmd('XREADGROUP', 'GROUP', 'g', 'c1', 'STREAMS', k, '>'))
ok(r.cmd('XNACK', k, 'g', 'SILENT', 'IDS', 2, '500-3', '500-1'))
add('stream_nack', 'stream', True, k, stream_value(k))

k = key('stream_idmp')
ids = []
ids.append(sid(ok(r.cmd('XADD', k, 'IDMP', 'p2', 'iid-a', '*', 'f', '1'))))
ids.append(sid(ok(r.cmd('XADD', k, 'IDMP', 'p1', 'iid-b', '*', 'f', '2'))))
ids.append(sid(ok(r.cmd('XADD', k, 'IDMP', 'p1', 'iid-c', '*', 'f', '3'))))
dup = sid(ok(r.cmd('XADD', k, 'IDMP', 'p1', 'iid-b', '*', 'f', '4')))
idmp = {'duration': 100, 'max': 100,
        'producers': [[h('p1'), [[h('iid-b'), ids[1]], [h('iid-c'), ids[2]]]], [h('p2'), [[h('iid-a'), ids[0]]]]],
        'added': 3, 'dups': 1, 'dupReply': dup}
add('stream_idmp', 'stream', True, k, stream_value(k, idmp))


# ---------------- legacy payloads built by hand ----------------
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


def footer(body, ver=17):
    b = body + struct.pack('<H', ver)
    return b + struct.pack('<Q', crc64(b))


def L(n):
    if n < 64:
        return bytes([n])
    if n < 16384:
        return bytes([0x40 | (n >> 8), n & 0xff])
    if n < 2 ** 32:
        return b'\x80' + struct.pack('>I', n)
    return b'\x81' + struct.pack('>Q', n)


def S(b):
    if isinstance(b, str):
        b = b.encode()
    return L(len(b)) + b


def ziplist(items):
    body = b''
    prev = 0
    for it in items:
        if isinstance(it, int):
            if -128 <= it <= 127 and not 0 <= it <= 12:
                enc = b'\xfe' + struct.pack('<b', it)
            elif 0 <= it <= 12:
                enc = bytes([0xf1 + it])
            else:
                enc = b'\xc0' + struct.pack('<h', it)
        else:
            assert len(it) < 64
            enc = bytes([len(it)]) + it
        pl = bytes([prev]) if prev < 254 else b'\xfe' + struct.pack('<I', prev)
        entry = pl + enc
        tail = 10 + len(body)
        body += entry
        prev = len(entry)
    total = 10 + len(body) + 1
    return struct.pack('<IIH', total, tail if items else 10, len(items)) + body + b'\xff'


def zipmap(pairs):
    b = bytes([len(pairs)])
    for f, v in pairs:
        b += bytes([len(f)]) + f + bytes([len(v)]) + b'\x00' + v
    return b + b'\xff'


def lp(items):
    body = b''
    for it in items:
        if isinstance(it, int):
            assert 0 <= it <= 127
            e = bytes([it])
        else:
            assert len(it) < 64
            e = bytes([0x80 | len(it)]) + it
        body += e + bytes([len(e)])
    return struct.pack('<IH', 6 + len(body) + 1, len(items)) + body + b'\xff'


def legacy(name, kind, body, value, det=True, ver=17):
    k = key(name)
    payload = footer(body, ver)
    res = r.cmd('RESTORE', k, 0, payload)
    if isinstance(res, Exception):
        raise Exception(name + ': ' + str(res))
    v = {'name': name, 'kind': kind, 'det': det, 'dump': dump(k), 'value': value, 'legacy': payload.hex()}
    vectors.append(v)


legacy('legacy_list_plain', 'list', b'\x01' + L(3) + S('a') + S('12') + S('c'),
       {'elements': [h('a'), h('12'), h('c')]})
legacy('legacy_list_ziplist', 'list', b'\x0a' + S(ziplist([b'a', 5, -100, 1000, b'zz'])),
       {'elements': [h('a'), h('5'), h('-100'), h('1000'), h('zz')]}, ver=9)
legacy('legacy_list_quicklist', 'list', b'\x0e' + L(2) + S(ziplist([b'a', b'b'])) + S(ziplist([3])),
       {'elements': [h('a'), h('b'), h('3')]}, det=False, ver=9)
legacy('legacy_set_ht', 'set', b'\x02' + L(2) + S('x') + S('7'), {'members': [h('x'), h('7')], 'ttl': {}})
legacy('legacy_zset_text', 'zset', b'\x03' + L(3) + S('a') + bytes([3]) + b'1.5' + S('b') + b'\xfe' + S('c') + b'\xff',
       {'entries': [[h('a'), '1.5'], [h('b'), 'inf'], [h('c'), '-inf']]})
legacy('legacy_zset_ziplist', 'zset', b'\x0c' + S(ziplist([b'a', 1, b'b', b'2.5'])),
       {'entries': [[h('a'), '1'], [h('b'), '2.5']]}, ver=9)
legacy('legacy_hash_ht', 'hash', b'\x04' + L(2) + S('f') + S('v') + S('g') + S('1'),
       {'fields': [[h('f'), h('v'), 0], [h('g'), h('1'), 0]]})
legacy('legacy_hash_zipmap', 'hash', b'\x09' + S(zipmap([(b'f', b'v'), (b'n', b'10')])),
       {'fields': [[h('f'), h('v'), 0], [h('n'), h('10'), 0]]}, ver=9)
legacy('legacy_hash_ziplist', 'hash', b'\x0d' + S(ziplist([b'f', b'v', b'n', 10])),
       {'fields': [[h('f'), h('v'), 0], [h('n'), h('10'), 0]]}, ver=9)
legacy('legacy_hash_listpack_ex_pre_ga', 'hash', b'\x17' + S(lp([b'a', b'1', 0, b'b', b'2', 0])),
       {'fields': [[h('a'), h('1'), 0], [h('b'), h('2'), 0]]}, det=False, ver=12)
legacy('legacy_hash_metadata_pre_ga', 'hash', b'\x16' + L(2) + L(T0 + 9) + S('a') + S('1') + L(0) + S('b') + S('2'),
       {'fields': [[h('a'), h('1'), T0 + 9], [h('b'), h('2'), 0]]}, det=False, ver=12)
legacy('legacy_hash_template_lp', 'hash', b'\x1d' + L(0) + S(lp([b'a', b'b'])) + S(lp([1, b'x', b'y'])),
       {'fields': [[h('a'), h('x'), 0], [h('b'), h('y'), 0]]}, det=False)
legacy('legacy_hash_template_array', 'hash', b'\x1f' + L(1) + L(2) + S('a') + S('b') + S('x') + S('y'),
       {'fields': [[h('a'), h('x'), 0], [h('b'), h('y'), 0]]}, det=False)


def stream_body(ver, with_group=True):
    # one node, master 700-1, entries 700-1 (f=1) and 700-2 (f=2)
    node = lp([2, 0, 1, b'f', 0, 2, 0, 0, b'1', 4, 2, 0, 1, b'2', 4])
    t = {1: 0x0f, 2: 0x13, 3: 0x15, 4: 0x1a, 5: 0x1b}[ver]
    b = bytes([t]) + L(1) + S(struct.pack('>QQ', 700, 1)) + S(node)
    b += L(2) + L(700) + L(2)
    if ver >= 2:
        b += L(700) + L(1) + L(0) + L(0) + L(2)
    if not with_group:
        b += L(0)
    else:
        b += L(1) + S('grp') + L(700) + L(1)
        if ver >= 2:
            b += L(1)
        b += L(1) + struct.pack('>QQ', 700, 1) + struct.pack('<q', 1700000000123) + L(3)
        b += L(1) + S('cons') + struct.pack('<q', 1700000000456)
        if ver >= 3:
            b += struct.pack('<q', 1700000000123)
        b += L(1) + struct.pack('>QQ', 700, 1)
        if ver >= 5:
            b += L(0)
    if ver >= 4:
        b += L(100) + L(100) + L(0) + L(0) + L(0)
    return b


for ver in (1, 2, 3, 4, 5):
    name = 'legacy_stream_v%d' % ver
    k = key(name)
    payload = footer(stream_body(ver), 17)
    ok(r.cmd('RESTORE', k, 0, payload))
    val = stream_value(k)
    vectors.append({'name': name, 'kind': 'stream', 'det': False, 'dump': dump(k), 'value': val,
                    'legacy': payload.hex()})

# Version and checksum behaviour (Redis replies recorded)
k = key('errors')
good = footer(b'\x00' + S('x'))
errs = {}
errs['crc_zero'] = str(r.cmd('RESTORE', k, 0, good[:-8] + b'\x00' * 8, 'REPLACE'))
bad = bytearray(good); bad[-1] ^= 1
errs['crc_bad'] = str(r.cmd('RESTORE', k, 0, bytes(bad), 'REPLACE'))
errs['ver18'] = str(r.cmd('RESTORE', k, 0, footer(b'\x00' + S('x'), 18), 'REPLACE'))
errs['short'] = str(r.cmd('RESTORE', k, 0, b'\x00\x01x\x11\x00\x00\x00', 'REPLACE'))
errs['empty_list'] = str(r.cmd('RESTORE', k, 0, footer(b'\x12' + L(0)), 'REPLACE'))
errs['trailing'] = str(r.cmd('RESTORE', k, 0, footer(b'\x00' + S('x') + b'\x00'), 'REPLACE'))
errs['unknown_type'] = str(r.cmd('RESTORE', k, 0, footer(b'\x24' + S('x')), 'REPLACE'))
errs['dup_set'] = str(r.cmd('RESTORE', k, 0, footer(b'\x02' + L(2) + S('x') + S('x')), 'REPLACE'))

for kk in keys:
    r.cmd('DEL', kk)

for v in vectors:
    if isinstance(v['value'], dict):
        v['value'].pop('raw', None)
        for g in v['value'].get('groups', []):
            g.pop('raw', None)
out = {'redis': '8.12.1', 'prefix': P, 'errors': errs, 'vectors': vectors}
with open(sys.argv[1], 'w') as f:
    json.dump(out, f, indent=1)
print('vectors', len(vectors))
print(json.dumps(errs, indent=1))

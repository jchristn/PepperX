"""Capture T-RDB JSON module vectors from Redis 8.12.1 (localhost:6391, DB 15) under the trdb:m11f:js: prefix.

Usage: python3 capture_rdb_json.py <out.json> [port]. Every key is deleted afterwards.
Each vector: name, set (JSON.SET arguments after the key), dump (Redis DUMP hex), get (JSON.GET of the key),
det (PepperX's encoding of the JSON.GET text must be byte-identical to the dump).
Each legacy vector: name, encver, payload (hand-built DUMP hex for an older encoding version), accepted (whether
Redis's RESTORE took it), get (JSON.GET after the RESTORE, when accepted).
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
        raise Exception("bad " + repr(l))


P = 'trdb:m11f:js:'
r = R(port=int(sys.argv[2]) if len(sys.argv) > 2 else 6391)
keys = []


def ok(x):
    if isinstance(x, Exception):
        raise x
    return x


def key(name):
    k = P + name
    keys.append(k)
    r.cmd('DEL', k)
    return k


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


CH = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_"


def module_id(name, ver):
    v = 0
    for c in name:
        v = (v << 6) | CH.index(c)
    return (v << 10) | ver


def module(encver, items):
    body = b'\x07' + L(module_id('ReJSON-RL', encver))
    for kind, val in items:
        if kind == 'u':
            body += L(2) + L(val)
        elif kind == 's':
            # RedisModule_SaveSigned writes an unsigned item holding the two's complement bits.
            body += L(2) + L(val & 0xffffffffffffffff)
        elif kind == 'S':
            # A signed-integer opcode item, which no module writes (RedisModule_LoadSigned rejects it).
            body += L(1) + L(val & 0xffffffffffffffff)
        elif kind == 'd':
            body += L(4) + struct.pack('<d', val)
        elif kind == 'b':
            body += L(5) + S(val)
    return footer(body + L(0))


# ---------------- encver 4 (CBOR) ----------------
docs = [
    ('mixed', ['$', '{"a":1,"b":[1,2.5,"x"],"c":null,"d":true}']),
    ('str', ['$', '"hello"']),
    ('int', ['$', '42']),
    ('neg', ['$', '-7']),
    ('zero', ['$', '0']),
    ('float', ['$', '3.14']),
    ('true', ['$', 'true']),
    ('false', ['$', 'false']),
    ('null', ['$', 'null']),
    ('empty_obj', ['$', '{}']),
    ('empty_arr', ['$', '[]']),
    ('empty_str', ['$', '""']),
    ('i64_max', ['$', '9223372036854775807']),
    ('i64_min', ['$', '-9223372036854775808']),
    ('u64_max', ['$', '18446744073709551615']),
    ('int_widths', ['$', '{"a":23,"b":24,"c":255,"d":256,"e":65535,"f":65536,"g":4294967295,"h":4294967296,"i":-24,"j":-25,"k":-256,"l":-257,"m":-65537,"n":-4294967297,"u":18446744073709551615}']),
    ('floats', ['$', '{"h":0.5,"s":0.1,"f":100000.5,"big":1e300,"neg0":-0.0,"exp":1.5e-7,"one":1.0,"e20":1e20,"tiny":5e-324,"m":-2.75,"pi":3.141592653589793}']),
    ('unicode', ['$', '{"s":"caf\\u00e9 \\ud83d\\ude00 \\"q\\" \\\\ \\n\\t\\u0001","k\\u00f1":"v","emoji":"\U0001F600"}']),
    ('nesting', ['$', '{"a":{"b":{"c":[[1,[2,[3]]],{"d":[]}]}},"e":[{},[],[[]]]}']),
    ('key_order', ['$', '{"z":1,"a":2,"m":3,"b":{"y":1,"x":2}}']),
    ('arr_i8', ['$', '[1,2,3,-128,127]']),
    ('arr_u8', ['$', '[200,100,0]']),
    ('arr_i16', ['$', '[-200,300]']),
    ('arr_i8_u8', ['$', '[-1,255]']),
    ('arr_u16', ['$', '[40000,1]']),
    ('arr_i32', ['$', '[-40000,70000]']),
    ('arr_u32', ['$', '[3000000000,5]']),
    ('arr_i64', ['$', '[-1,3000000000,9223372036854775807]']),
    ('arr_u64', ['$', '[18446744073709551615,1]']),
    ('arr_f16', ['$', '[0.5,1.5,3.140625,-2.0]']),
    ('arr_bf16', ['$', '[1e10,2.0]']),
    ('arr_f32', ['$', '[100000.5,0.5]']),
    ('arr_f64', ['$', '[0.1,0.2,1e300]']),
    ('arr_int_float', ['$', '[1,2.5]']),
    ('arr_hetero', ['$', '[1,"a",null,true,{"x":[1,2]}]']),
    ('arr_u64_neg', ['$', '[18446744073709551615,-1]']),
    ('arr_nested_typed', ['$', '{"v":[[1,2],[0.5,0.25],[300,-300]]}']),
    ('large', ['$', json.dumps({'k%03d' % i: {'name': 'item number %d' % i, 'tags': ['alpha', 'beta', 'gamma'], 'n': i * 1000003, 'f': i / 8.0} for i in range(60)}, separators=(',', ':'))]),
    ('fpha_fp32', ['$', '[1.5,2.1,3.7]', 'FPHA', 'FP32']),
    ('fpha_bf16', ['$', '[1.5,2.1,3.7]', 'FPHA', 'BF16']),
    ('fpha_fp16', ['$', '[1.5,2.1,3.7]', 'FPHA', 'FP16']),
    ('fpha_fp64', ['$', '[1.5,2,3]', 'FPHA', 'FP64']),
]

vectors = []
for name, args in docs:
    k = key(name)
    res = r.cmd('JSON.SET', k, *args)
    if isinstance(res, Exception):
        print('skip', name, res)
        continue
    d = ok(r.cmd('DUMP', k)).hex()
    g = ok(r.cmd('JSON.GET', k)).decode()
    # FPHA BF16 and FP64 arrays read back through the envelope's text as half-precision arrays (same values).
    det = name not in ('fpha_bf16', 'fpha_fp64')
    vectors.append({'name': name, 'set': args, 'dump': d, 'get': g, 'det': det})

# A document built by edits (insertion order after deletes and appends).
k = key('edited')
ok(r.cmd('JSON.SET', k, '$', '{"a":1,"b":2,"c":[1,2,3]}'))
ok(r.cmd('JSON.DEL', k, '$.a'))
ok(r.cmd('JSON.SET', k, '$.a', '"back"'))
ok(r.cmd('JSON.ARRAPPEND', k, '$.c', '4.5'))
vectors.append({'name': 'edited', 'set': None, 'dump': ok(r.cmd('DUMP', k)).hex(), 'get': ok(r.cmd('JSON.GET', k)).decode(), 'det': True})

# ---------------- older encoding versions ----------------
def tree(v):
    """Encver 0 (RedisJSON 1.x node tree) items."""
    if v is None:
        return [('u', 0x1)]
    if isinstance(v, bool):
        return [('u', 0x10), ('b', b'1' if v else b'0')]
    if isinstance(v, int):
        return [('u', 0x8), ('s', v)]
    if isinstance(v, float):
        return [('u', 0x4), ('d', v)]
    if isinstance(v, str):
        return [('u', 0x2), ('b', v.encode())]
    if isinstance(v, list):
        out = [('u', 0x40), ('u', len(v))]
        for x in v:
            out += tree(x)
        return out
    out = [('u', 0x20), ('u', len(v))]
    for kk, x in v.items():
        out += [('u', 0x80), ('b', kk.encode())] + tree(x)
    return out


legacy_cases = [
    ('v3_text', 3, [('b', b'{"b":1,"a":[1,2.5,"x"],"c":null}')]),
    ('v3_scalar', 3, [('b', b'12')]),
    ('v3_typed', 3, [('b', b'[0.5,1.5]')]),
    ('v3_bad_json', 3, [('b', b'{"a":')]),
    ('v2_text', 2, [('b', b'{"x":[true,false]}'), ('u', 0)]),
    ('v2_aux', 2, [('b', b'{"x":1}'), ('u', 1), ('b', b'idx'), ('b', b'aux')]),
    ('v0_tree', 0, tree({'b': 1, 'a': [1, 2.5, 'x', None, True], 'c': {'z': 'q'}})),
    ('v0_float_int', 0, tree([1.0, -3, 0.1])),
    ('v1', 1, [('b', b'{"a":1}')]),
    ('v5', 5, [('b', b'\xa0')]),
    ('v4_extra_item', 4, [('b', b'\xa0'), ('u', 1)]),
    ('v4_bad_cbor', 4, [('b', b'\xa1')]),
    ('v4_bytes', 4, [('b', b'\x41\x00')]),
    ('v4_int_key', 4, [('b', b'\xa1\x01\x01')]),
    ('v4_neg_big', 4, [('b', b'\x3b\xff\xff\xff\xff\xff\xff\xff\xff')]),
    ('v4_nan', 4, [('b', b'\xf9\x7e\x00')]),
    ('v4_inf_in_arr', 4, [('b', b'\x82\x01\xf9\x7c\x00')]),
    ('v4_unknown_tag', 4, [('b', b'\xd8\x41\x42\x00\x00')]),
    ('v4_misaligned', 4, [('b', b'\xd8\x55\x43\x00\x00\x00')]),
    ('v4_indefinite', 4, [('b', b'\x9f\x01\x02\xff')]),
    ('v4_trailing', 4, [('b', b'\x01\x02')]),
    ('v4_simple', 4, [('b', b'\xf7')]),
    ('v4_text_kind', 4, [('u', 5)]),
    ('v0_signed_opcode', 0, [('u', 8), ('S', 5)]),
    ('v4_ind_str', 4, [('b', b'\x7f\x61\x61\x61\x62\xff')]),
    ('v4_ind_map', 4, [('b', b'\xbf\x61\x61\x01\xff')]),
    ('v4_dup_key', 4, [('b', b'\xa3\x61\x61\x01\x61\x62\x03\x61\x61\x02')]),
    ('v4_simple32', 4, [('b', b'\xf8\x20')]),
    ('v4_simple16', 4, [('b', b'\xf0')]),
    ('v4_tag_other', 4, [('b', b'\xc1\x01')]),
    ('v4_typed_not_bytes', 4, [('b', b'\xd8\x40\x01')]),
    ('v4_f32', 4, [('b', b'\xfa\x3f\xc0\x00\x00')]),
    ('v4_int_as_float', 4, [('b', b'\xfb\x40\x00\x00\x00\x00\x00\x00\x00')]),
    ('v4_u8_typed', 4, [('b', b'\xd8\x40\x43\x01\x02\x03')]),
    ('v4_bf16_typed', 4, [('b', b'\xda\x00\x01\x00\x00\x44\x80\x3f\x00\x40')]),
    ('v4_empty_typed', 4, [('b', b'\xd8\x55\x40')]),
    ('v4_nonminimal_int', 4, [('b', b'\x19\x00\x05')]),
    ('v4_empty_buffer', 4, [('b', b'')]),
    ('v4_invalid_utf8', 4, [('b', b'\x62\xff\xfe')]),
    ('v4_f64_typed_nan', 4, [('b', b'\xd8\x56\x48\x00\x00\x00\x00\x00\x00\xf8\x7f')]),
]
legacy = []
for name, ver, items in legacy_cases:
    k = key(name)
    payload = module(ver, items)
    res = r.cmd('RESTORE', k, 0, payload, 'REPLACE')
    entry = {'name': name, 'encver': ver, 'payload': payload.hex(), 'accepted': not isinstance(res, Exception)}
    if entry['accepted']:
        entry['get'] = ok(r.cmd('JSON.GET', k)).decode()
    else:
        entry['error'] = str(res)
    legacy.append(entry)

for kk in keys:
    r.cmd('DEL', kk)

out = {'redis': '8.12.1', 'prefix': P, 'vectors': vectors, 'legacy': legacy}
with open(sys.argv[1], 'w') as f:
    json.dump(out, f, indent=1)
print('vectors', len(vectors), 'legacy', len(legacy))
for e in legacy:
    print(e['name'], e['accepted'], e.get('get', e.get('error')))

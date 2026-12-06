"""Capture T-RDB vector set module vectors from Redis 8.12.1 (localhost:6391, DB 15) under the trdb:m11f:vs: prefix.

Usage: python3 capture_rdb_vectorsets.py <out.json> [port]. Every key is deleted afterwards.
Each vector: name, commands (VADD/VREM/VSETATTR arguments after the key), dump (Redis DUMP hex), and what the set
reads back: card, dim, info (VINFO as a flat list), elements ([element, [VEMB components as text], attributes or
null]). Each invalid entry: name, payload (a hand-edited DUMP hex), accepted, error.
"""
import json, random, socket, struct, sys


class R:
    def __init__(s, port=6391, db=15):
        s.s = socket.create_connection(("127.0.0.1", port)); s.f = s.s.makefile('rb')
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
        if t == b'$':
            n = int(r)
            if n < 0: return None
            d = s.f.read(n + 2)[:-2]; return d
        if t == b'*':
            n = int(r)
            if n < 0: return None
            return [s.read() for _ in range(n)]
        raise Exception("bad " + repr(l))


P = 'trdb:m11f:vs:'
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


def txt(x):
    if isinstance(x, bytes):
        return x.decode('latin1')
    if isinstance(x, list):
        return [txt(y) for y in x]
    return x


rnd = random.Random(11)


def vec(dim):
    return [round(rnd.uniform(-1, 1), 3) for _ in range(dim)]


def vadd(name, dim, n, opts=(), attrs=None, reduce=None):
    cmds = []
    for i in range(n):
        args = []
        if reduce:
            args += ['REDUCE', str(reduce)]
        v = vec(dim)
        args += ['VALUES', str(dim)] + [repr(x) for x in v] + ['%s:e%d' % (name, i)] + list(opts)
        if attrs and i in attrs:
            args += ['SETATTR', attrs[i]]
        cmds.append(['VADD'] + args)
    return cmds


cases = [
    ('q8_small', vadd('q8', 3, 5)),
    ('noquant', vadd('nq', 4, 6, ['NOQUANT'])),
    ('bin', vadd('bin', 70, 6, ['BIN'])),
    ('attrs_partial', vadd('at', 3, 6, attrs={1: '{"year":1999}', 4: '{"tag":"x","n":[1,2]}'})),
    ('reduce', vadd('rd', 8, 5, reduce=3)),
    ('m6', vadd('m6', 3, 12, ['M', '6'])),
    ('single', vadd('one', 2, 1)),
    ('levels', vadd('lv', 6, 120)),
    ('levels_noquant', vadd('lvn', 4, 60, ['NOQUANT'])),
]
dele = vadd('del', 3, 12) + [['VREM', 'del:e3'], ['VREM', 'del:e7'], ['VREM', 'del:e0']]
cases.append(('deleted', dele))
upd = vadd('up', 3, 6) + [['VADD', 'VALUES', '3', '0.5', '0.5', '0.5', 'up:e2']]
cases.append(('updated', upd))
sa = vadd('sa', 3, 4) + [['VSETATTR', 'sa:e0', '{"a":1}'], ['VSETATTR', 'sa:e0', '']]
cases.append(('attr_cleared', sa))

vectors = []
for name, cmds in cases:
    k = key(name)
    for c in cmds:
        ok(r.cmd(c[0], k, *c[1:]))
    d = ok(r.cmd('DUMP', k)).hex()
    card = ok(r.cmd('VCARD', k))
    dim = ok(r.cmd('VDIM', k))
    info = txt(ok(r.cmd('VINFO', k)))
    elements = []
    members = txt(ok(r.cmd('VRANDMEMBER', k, card)))
    for m in sorted(set(members)):
        emb = txt(ok(r.cmd('VEMB', k, m)))
        attr = r.cmd('VGETATTR', k, m)
        elements.append([m, emb, txt(attr) if attr is not None else None])
    vectors.append({'name': name, 'commands': cmds, 'dump': d, 'card': card, 'dim': dim, 'info': info, 'elements': elements})
    print(name, len(d) // 2, 'bytes', card, 'elements')

for kk in keys:
    r.cmd('DEL', kk)

out = {'redis': '8.12.1', 'prefix': P, 'vectors': vectors}
with open(sys.argv[1], 'w') as f:
    json.dump(out, f, indent=1)
print('vectors', len(vectors))

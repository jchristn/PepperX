#!/usr/bin/env python3
"""
pjdfstest-shim.py - a stand-in for the pjdfstest helper binary that drives the PepperX node filesystem REST API
(/v1.0/containers/{container}/fs) instead of the kernel.

The classic pjdfstest suite (tests/*/*.t) runs `pjdfstest [-U umask] [-u uid] [-g gid[,gid...]] syscall args [: syscall
args ...]` and compares what it prints (0, an errno name, or stat fields) with what POSIX expects. This script answers
the same way, but every syscall becomes one or more REST calls.

Paths. The tests run with their working directory inside a "mount" directory (PX_MOUNT, default /mnt/px) and pass
relative paths. A path below PX_MOUNT maps to the same path in the container named PX_CONTAINER: /mnt/px/a/b is the
key a/b. The mount directory holds only a local mirror of the folders (so the shell's `cd` works); every file,
attribute, and link lives in PepperX.

Multi-call. Installed under the names mkdir, rm, ln, dd, and touch (symlinks in a directory placed first on PATH), it
forwards the shell commands the tests run on paths below PX_MOUNT to PepperX as well (mkdir -p, rm -rf, ln -s, dd of=,
touch), and runs the real command for anything else.

What the shim does itself, as a kernel would: '.' and '..' as the last part of a path, a trailing '/', the
PATH_MAX check, the umask, the effective uid and gid set by -u and -g (they become the new object's Uid and Gid; no
permission is enforced), descriptors and their access modes, and following a link in the last part of a path for
open(). Everything else is the server's answer, translated to an errno.

Environment: PX_URL (default http://host.docker.internal:8000), PX_CONTAINER (default pjdfstest), PX_MOUNT (default
/mnt/px), PX_SHIM_BIN (the directory holding the multi-call links, skipped when looking for the real commands),
PX_SHIM_LOG (optional file that gets one line per REST call, for debugging), PX_SHIM_SPECIAL_AS_FILE (1: diagnostic
mode in which mkfifo, mknod, and bind create a regular file instead of a special file, for a node older than the
special kinds; never use it for the reported numbers).

Python 3 standard library only.
"""

import errno as _errno
import http.client
import json
import os
import re
import subprocess
import sys
import tempfile
import time
import urllib.parse

PX_URL = os.environ.get("PX_URL", "http://host.docker.internal:8000").rstrip("/")
PX_CONTAINER = os.environ.get("PX_CONTAINER", "pjdfstest")
PX_MOUNT = os.path.realpath(os.environ.get("PX_MOUNT", "/mnt/px"))
PX_SHIM_BIN = os.environ.get("PX_SHIM_BIN", "")
PX_SHIM_LOG = os.environ.get("PX_SHIM_LOG", "")

NAME_MAX = 255
PATH_MAX = 4096          # the kernel's limit on one path argument (Linux VFS), checked here
KEY_MAX = 1024           # the server's limit on a whole key (path from the container root); pathconf reports it
SYMLOOP_MAX = 40

O_RDONLY, O_WRONLY, O_RDWR = 0, 1, 2
O_ACCMODE = 3
OPEN_FLAGS = {
    "O_RDONLY": 0, "O_WRONLY": 1, "O_RDWR": 2, "O_NONBLOCK": 0o4000, "O_APPEND": 0o2000, "O_CREAT": 0o100,
    "O_TRUNC": 0o1000, "O_EXCL": 0o200, "O_DIRECT": 0o40000, "O_SYNC": 0o4010000, "O_FSYNC": 0o4010000,
    "O_NOFOLLOW": 0o400000, "O_NOCTTY": 0o400, "O_DIRECTORY": 0o200000,
}
F = {k: v for k, v in OPEN_FLAGS.items()}


class SysError(Exception):
    """A syscall failure: carries the errno name pjdfstest prints."""

    def __init__(self, name, detail=""):
        Exception.__init__(self, name + (": " + detail if detail else ""))
        self.name = name


class Unsupported(Exception):
    """A syscall the Linux pjdfstest build does not have (it exits 1 with nothing on stdout)."""


# ---------------------------------------------------------------------------------------------------------------------
# REST client
# ---------------------------------------------------------------------------------------------------------------------

class Px:
    def __init__(self):
        u = urllib.parse.urlsplit(PX_URL)
        self.host = u.hostname
        self.port = u.port or 80
        self.prefix = u.path.rstrip("/")
        self.conn = None
        self.base = self.prefix + "/v1.0/containers/" + urllib.parse.quote(PX_CONTAINER, safe="") + "/fs"

    def _conn(self):
        if self.conn is None:
            self.conn = http.client.HTTPConnection(self.host, self.port, timeout=60)
        return self.conn

    def request(self, method, path, body=None, raw=None, query=None):
        url = self.base + path
        if query:
            url += "?" + "&".join(k + "=" + urllib.parse.quote(str(v), safe="") for k, v in query.items() if v is not None)
        headers = {}
        data = None
        if raw is not None:
            data = raw
            headers["Content-Type"] = "application/octet-stream"
        elif body is not None:
            data = json.dumps(body).encode("utf-8")
            headers["Content-Type"] = "application/json"
        for attempt in range(3):
            try:
                c = self._conn()
                c.request(method, url, body=data, headers=headers)
                r = c.getresponse()
                payload = r.read()
                break
            except (http.client.HTTPException, ConnectionError, OSError):
                self.conn = None
                if attempt == 2:
                    raise SysError("EIO", "cannot reach " + PX_URL)
                time.sleep(0.2)
        if PX_SHIM_LOG:
            with open(PX_SHIM_LOG, "a") as log:
                log.write("%s %s %s -> %d %s\n" % (method, url, (data[:200] if isinstance(data, bytes) else ""), r.status, payload[:300]))
        if r.status >= 400:
            try:
                err = json.loads(payload.decode("utf-8"))
            except ValueError:
                err = {"Error": "Http" + str(r.status), "Message": payload[:200].decode("utf-8", "replace")}
            raise ApiError(r.status, err)
        if not payload:
            return None
        ctype = r.getheader("Content-Type", "")
        if "json" in ctype:
            return json.loads(payload.decode("utf-8"))
        return payload


class ApiError(Exception):
    def __init__(self, status, err):
        Exception.__init__(self, "%d %s: %s" % (status, err.get("Error"), err.get("Message")))
        self.status = status
        self.code = err.get("Error") or ""
        self.message = err.get("Message") or ""
        self.context = err.get("Context") or {}


def errno_of(e, op=""):
    """Translate a PepperX error to the errno name a POSIX filesystem would give."""
    c = e.code
    if c in ("NotFound", "StaleObject"):
        return "ENOENT"
    if c == "AlreadyExists":
        return "EEXIST"
    if c == "NotADirectory":
        return "ENOTDIR"
    if c == "IsADirectory":
        return "EPERM" if op == "link" else "EISDIR"
    if c == "NotEmpty":
        return "ENOTEMPTY"
    if c == "RenameCycle":
        return "EINVAL"
    if c == "InvalidKey":
        reason = e.context.get("Reason") if isinstance(e.context, dict) else None
        if reason == "LongPart":
            return "ENAMETOOLONG"
        return "EINVAL"
    if c == "TooManyLinks":
        return "EMLINK"
    if c == "NotSupportedInMode":
        return "EPERM"
    if c == "NotAFile":
        return "EPERM" if op == "link" else "EINVAL"
    if c == "TooLarge":
        # "Object key exceeds the maximum of 1024 bytes": the whole key (path from the container root) is too long
        return "ENAMETOOLONG" if "key" in e.message.lower() else "EFBIG"
    if c == "BadRequest":
        if "passes through more than" in e.message:
            return "ELOOP"
        return "EINVAL"
    if c in ("ShareModeConflict", "LockConflict"):
        return "EBUSY"
    return "EIO"


PX = Px()


def api(method, path, body=None, raw=None, query=None, op=""):
    try:
        return PX.request(method, path, body=body, raw=raw, query=query)
    except ApiError as e:
        raise SysError(errno_of(e, op), str(e))


# ---------------------------------------------------------------------------------------------------------------------
# Process state that the kernel would keep
# ---------------------------------------------------------------------------------------------------------------------

class State:
    euid = os.geteuid()
    egid = os.getegid()
    umask = 0
    fds = []
    chained = False
    client = None
    opens = []
    special_as_file = os.environ.get("PX_SHIM_SPECIAL_AS_FILE", "") == "1"


def join(a, b):
    if not a:
        return b
    if not b:
        return a
    return a + "/" + b


def parent_of(key):
    i = key.rfind("/")
    return key[:i] if i >= 0 else ""


def name_of(key):
    i = key.rfind("/")
    return key[i + 1:] if i >= 0 else key


def local_dir_key():
    cwd = os.path.realpath(os.getcwd())
    if cwd == PX_MOUNT:
        return ""
    if cwd.startswith(PX_MOUNT + "/"):
        return cwd[len(PX_MOUNT) + 1:]
    raise SysError("EXDEV", "the working directory %s is not below %s" % (cwd, PX_MOUNT))


def lexical(parts):
    out = []
    for p in parts:
        if p in ("", "."):
            continue
        if p == "..":
            if out:
                out.pop()
            continue
        out.append(p)
    return out


class Target:
    """A path split as the kernel sees it: the folder to look in (lexically normalized key), the last part as given,
    and whether a '/' followed it."""

    def __init__(self, folder, last, trailing):
        self.folder = folder
        self.last = last
        self.trailing = trailing


def split_target(path, base=None):
    """base: container key of the directory relative paths start from (None: the working directory)."""
    if path is None:
        raise SysError("EFAULT")
    if path == "":
        raise SysError("ENOENT")
    if len(path.encode("utf-8", "surrogateescape")) >= PATH_MAX:
        raise SysError("ENAMETOOLONG")
    if path.startswith("/"):
        real = os.path.normpath(path)
        mount = PX_MOUNT
        if real == mount:
            rel = ""
        elif real.startswith(mount + "/"):
            rel = path[len(mount) + 1:] if path.startswith(mount + "/") else real[len(mount) + 1:]
        else:
            raise SysError("EXDEV", "%s is not below %s" % (path, PX_MOUNT))
        start = ""
    else:
        rel = path
        start = local_dir_key() if base is None else base
    trailing = rel.endswith("/")
    parts = [p for p in rel.split("/")]
    while parts and parts[-1] == "":
        parts.pop()
    if not parts:
        # The path names the start folder itself ("/mnt/px" or "x/" collapsed); treat as "."
        return Target(start, ".", trailing)
    last = parts[-1]
    folder_parts = (start.split("/") if start else []) + parts[:-1]
    return Target("/".join(lexical(folder_parts)), last, trailing)


# ---------------------------------------------------------------------------------------------------------------------
# Lookups
# ---------------------------------------------------------------------------------------------------------------------

_resolve_cache = {}


def resolve(key, follow):
    k = (key, follow)
    if k in _resolve_cache:
        return _resolve_cache[k]
    r = api("GET", "/resolve", query={"path": key, "followSymlinks": "true" if follow else "false"})
    _resolve_cache[k] = r
    return r


def forget():
    _resolve_cache.clear()


def folder_of(t):
    """Resolve the folder part of a target, following links; answers (canonical key, object)."""
    if t.folder == "":
        return "", None
    r = resolve(t.folder, True)
    if r["Object"]["Kind"] != "Directory":
        raise SysError("ENOTDIR")
    return r["Path"], r["Object"]


def lookup(t, follow):
    """Resolve a whole target. follow applies to the last part (a trailing '/' always follows). Answers the resolution
    (Path, ParentId, Name, Object)."""
    folder, _ = folder_of(t)
    follow = follow or t.trailing
    if t.last == ".":
        r = resolve(folder, False) if folder else {"Path": "", "ParentId": 0, "Name": "", "Object": api("GET", "/objects/root")}
    elif t.last == "..":
        p = parent_of(folder)
        r = resolve(p, False) if p else {"Path": "", "ParentId": 0, "Name": "", "Object": api("GET", "/objects/root")}
    else:
        # A part over NAME_MAX is sent as is: the server's answer (NotFound today) is what the test sees.
        try:
            r = resolve(join(folder, t.last), follow)
        except SysError as e:
            if e.name != "ENOENT" or not import_local_file(join(folder, t.last)):
                raise
            r = resolve(join(folder, t.last), follow)
    if t.trailing and r["Object"]["Kind"] != "Directory":
        raise SysError("ENOTDIR")
    return r


def import_local_file(key):
    """open/00.t writes a file with a shell redirection (echo test > name), which lands in the local mirror. Move such
    a file into PepperX the first time a lookup misses it. Answers True when a file was imported."""
    p = os.path.join(PX_MOUNT, key)
    if not key or os.path.islink(p) or not os.path.isfile(p):
        return False
    with open(p, "rb") as fh:
        data = fh.read()
    os.unlink(p)
    made = create_entry(parent_of(key), name_of(key), "File", 0o644)
    if data:
        api("PUT", "/objects/" + str(made["ObjectId"]) + "/data", raw=data, query={"offset": 0, "stable": "true"})
    forget()
    return True


def try_lookup(t, follow):
    try:
        return lookup(t, follow)
    except SysError as e:
        if e.name == "ENOENT":
            return None
        raise


def oid(obj):
    return obj["ObjectId"]


# ---------------------------------------------------------------------------------------------------------------------
# Local mirror of folders (only so the shell's cd works)
# ---------------------------------------------------------------------------------------------------------------------

def mirror_mkdir(key):
    try:
        os.makedirs(os.path.join(PX_MOUNT, key), exist_ok=True)
    except OSError:
        pass


def mirror_rmdir(key):
    import shutil
    p = os.path.join(PX_MOUNT, key)
    if key and os.path.isdir(p) and not os.path.islink(p):
        shutil.rmtree(p, ignore_errors=True)


def mirror_rename(src, dst):
    import shutil
    s = os.path.join(PX_MOUNT, src)
    d = os.path.join(PX_MOUNT, dst)
    try:
        if os.path.isdir(d) and not os.path.islink(d):
            shutil.rmtree(d, ignore_errors=True)
        os.makedirs(os.path.dirname(d), exist_ok=True)
        if os.path.isdir(s):
            os.rename(s, d)
        else:
            os.makedirs(d, exist_ok=True)
    except OSError:
        pass


# ---------------------------------------------------------------------------------------------------------------------
# Attribute formatting
# ---------------------------------------------------------------------------------------------------------------------

_iso = re.compile(r"^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.(\d+))?(Z|[+-]\d{2}:?\d{2})?$")


def parse_time(s):
    """ISO 8601 to (seconds, nanoseconds) since the epoch."""
    if not s:
        return 0, 0
    m = _iso.match(s)
    if not m:
        return 0, 0
    import calendar
    y, mo, d, h, mi, se, frac, tz = m.groups()
    secs = calendar.timegm((int(y), int(mo), int(d), int(h), int(mi), int(se), 0, 0, 0))
    if tz and tz != "Z":
        sign = 1 if tz[0] == "+" else -1
        tz = tz[1:].replace(":", "")
        secs -= sign * (int(tz[:2]) * 3600 + int(tz[2:]) * 60)
    ns = int((frac or "0").ljust(9, "0")[:9])
    return secs, ns


def format_time(sec, nsec):
    """(seconds, nanoseconds) to ISO 8601 with 100 ns precision (what .NET keeps)."""
    t = time.gmtime(sec)
    return "%04d-%02d-%02dT%02d:%02d:%02d.%07dZ" % (t.tm_year, t.tm_mon, t.tm_mday, t.tm_hour, t.tm_min, t.tm_sec, nsec // 100)


def stat_field(obj, what):
    a = obj.get("FileAttributes") or obj.get("Attributes") or {}
    kind = obj.get("Kind") or a.get("Kind")
    if what == "type":
        return {"File": "regular", "Directory": "dir", "Symlink": "symlink", "StructuredValue": "regular",
                "Fifo": "fifo", "CharacterDevice": "char", "BlockDevice": "block", "Socket": "socket"}.get(kind, "unknown")
    if what == "mode":
        return "0%o" % (int(a.get("Mode") or "0", 8) & 0o7777)
    if what == "inode":
        return str(obj.get("ObjectId", 0))
    if what == "nlink":
        return str(a.get("LinkCount", 1))
    if what == "uid":
        return str(a.get("Uid", 0))
    if what == "gid":
        return str(a.get("Gid", 0))
    if what == "size":
        if kind == "Symlink":
            return str(len((obj.get("SymlinkTarget") or a.get("SymlinkTarget") or "").encode("utf-8")) or obj.get("SizeBytes", 0))
        return str(obj.get("SizeBytes", 0))
    if what == "blocks":
        return str((int(obj.get("SizeBytes", 0)) + 511) // 512)
    for name, field in (("atime", "AccessedUtc"), ("mtime", "ModifiedUtc"), ("ctime", "ChangedUtc"), ("birthtime", "BirthUtc")):
        if what == name:
            if name == "birthtime":
                return "unknown"  # Linux pjdfstest has no st_birthtime
            return str(parse_time(a.get(field))[0])
        if what == name + "_ns":
            if name == "birthtime":
                return "unknown"
            return str(parse_time(a.get(field))[1])
    if what in ("major", "minor"):
        field = "DeviceMajor" if what == "major" else "DeviceMinor"
        return str(obj.get(field) or a.get(field) or 0)
    if what == "flags":
        return "unknown"
    return "unknown"


def show_stats(obj, what):
    return ",".join(stat_field(obj, w) for w in what.split(","))


def full_object(r):
    """A resolution's Object is complete; refetch only when needed."""
    return r["Object"]


# ---------------------------------------------------------------------------------------------------------------------
# Syscalls
# ---------------------------------------------------------------------------------------------------------------------

def creation_ids():
    return State.euid, State.egid


def create_entry(folder, name, kind, mode=None, target=None, exclusive=True, device=None):
    body = {"Name": name, "Kind": kind, "Exclusive": exclusive}
    if device is not None:
        body["DeviceMajor"], body["DeviceMinor"] = device
    uid, gid = creation_ids()
    body["Uid"] = uid
    body["Gid"] = gid
    if mode is not None:
        body["Mode"] = "%04o" % (mode & 0o7777)
    if target is not None:
        body["SymlinkTarget"] = target
    parent = "root"
    if folder:
        parent = str(oid(resolve(folder, True)["Object"]))
    r = api("POST", "/objects/" + parent + "/entries", body=body)
    forget()
    return r


def check_new_name(t):
    """Kernel rules for a name about to be created."""
    if t.last in (".", ".."):
        raise SysError("EEXIST")


def sys_mkdir(path, mode, base=None):
    t = split_target(path, base)
    if t.last in (".", ".."):
        folder_of(t)
        raise SysError("EEXIST")
    folder, _ = folder_of(t)
    if try_lookup(Target(t.folder, t.last, False), False) is not None:
        raise SysError("EEXIST")
    create_entry(folder, t.last, "Directory", mode & 0o1777 & ~State.umask)
    mirror_mkdir(join(folder, t.last))
    return "0"


def sys_rmdir(path, base=None):
    t = split_target(path, base)
    if t.last == ".":
        folder_of(t)
        raise SysError("EINVAL")
    if t.last == "..":
        folder_of(t)
        raise SysError("ENOTEMPTY")
    folder, _ = folder_of(t)
    r = lookup(Target(t.folder, t.last, False), False)
    if r["Object"]["Kind"] != "Directory":
        raise SysError("ENOTDIR")
    parent = "root" if not folder else str(oid(resolve(folder, True)["Object"]))
    api("DELETE", "/objects/" + parent + "/entries", query={"name": t.last, "expectKind": "Directory"})
    forget()
    mirror_rmdir(join(folder, t.last))
    return "0"


def sys_unlink(path, base=None):
    t = split_target(path, base)
    if t.last in (".", ".."):
        folder_of(t)
        raise SysError("EISDIR")
    folder, _ = folder_of(t)
    r = lookup(Target(t.folder, t.last, False), False)
    if t.trailing:
        # unlink("file/") is ENOTDIR, unlink("dir/") is EISDIR
        if r["Object"]["Kind"] != "Directory":
            raise SysError("ENOTDIR")
    parent = "root" if not folder else str(oid(resolve(folder, True)["Object"]))
    api("DELETE", "/objects/" + parent + "/entries", query={"name": t.last, "expectKind": "File"})
    forget()
    return "0"


def sys_symlink(target, path, base=None):
    if target is None:
        raise SysError("EFAULT")
    t = split_target(path, base)
    if t.last in (".", ".."):
        folder_of(t)
        raise SysError("EEXIST")
    if len(target.encode("utf-8", "surrogateescape")) >= PATH_MAX:
        raise SysError("ENAMETOOLONG")
    folder, _ = folder_of(t)
    if try_lookup(Target(t.folder, t.last, False), False) is not None:
        raise SysError("EEXIST")
    if t.trailing:
        raise SysError("ENOENT")
    create_entry(folder, t.last, "Symlink", None, target=target)
    return "0"


def sys_link(src, dst, follow=False, sbase=None, dbase=None):
    s = split_target(src, sbase)
    d = split_target(dst, dbase)
    sr = lookup(s, follow)
    if sr["Object"]["Kind"] == "Directory":
        raise SysError("EPERM")
    if d.last in (".", ".."):
        folder_of(d)
        raise SysError("EEXIST")
    dfolder, _ = folder_of(d)
    if try_lookup(Target(d.folder, d.last, False), False) is not None:
        raise SysError("EEXIST")
    if d.trailing:
        raise SysError("ENOENT")
    api("POST", "/link", body={"ObjectId": oid(sr["Object"]), "TargetPath": join(dfolder, d.last)}, op="link")
    forget()
    return "0"


def sys_rename(src, dst, sbase=None, dbase=None):
    s = split_target(src, sbase)
    d = split_target(dst, dbase)
    if s.last in (".", "..") or d.last in (".", ".."):
        folder_of(s)
        folder_of(d)
        raise SysError("EINVAL" if s.last == "." or d.last == "." else "EBUSY")
    sfolder, _ = folder_of(s)
    sr = lookup(Target(s.folder, s.last, False), False)
    dfolder, _ = folder_of(d)
    dr = try_lookup(Target(d.folder, d.last, False), False)
    skind = sr["Object"]["Kind"]
    if (s.trailing or d.trailing) and skind != "Directory":
        raise SysError("ENOTDIR")
    if dr is not None and oid(dr["Object"]) == oid(sr["Object"]):
        # POSIX: both names are links to the same file; nothing happens
        return "0"
    spath = join(sfolder, s.last)
    dpath = join(dfolder, d.last)
    api("POST", "/rename", body={"SourcePath": spath, "TargetPath": dpath, "Replace": True})
    forget()
    if skind == "Directory":
        mirror_rename(spath, dpath)
    return "0"


SPECIAL_KINDS = {"f": "Fifo", "c": "CharacterDevice", "b": "BlockDevice", "s": "Socket"}


def sys_mknod_like(path, kind, base=None, mode=0o777, major=0, minor=0):
    """mkfifo, mknod, bind: an entry of a special kind, with device numbers for a device."""
    t = split_target(path, base)
    if t.last in (".", ".."):
        folder_of(t)
        raise SysError("EEXIST")
    folder, _ = folder_of(t)
    if try_lookup(Target(t.folder, t.last, False), False) is not None:
        raise SysError("EEXIST")
    if kind == "d":
        return sys_mkdir(path, 0o755, base)
    if kind == "o":
        return sys_open(path, "O_CREAT,O_EXCL", 0o644, base, record=False)
    if State.special_as_file:
        # Diagnostic only (PX_SHIM_SPECIAL_AS_FILE=1): stand a regular file in for the FIFO, device, or socket, so
        # the rest of a test that loops over file types still runs. lstat reports it as "regular".
        return sys_open(path, "O_CREAT,O_EXCL", 0o644, base, record=False)
    if kind not in SPECIAL_KINDS:
        raise SysError("EINVAL")
    if t.trailing:
        raise SysError("ENOENT")
    device = (int(major), int(minor)) if kind in ("c", "b") else None
    create_entry(folder, t.last, SPECIAL_KINDS[kind], mode & 0o7777 & ~State.umask, device=device)
    return "0"


def patch(obj_id, body):
    if obj_id in ("root",):
        pass
    r = api("PATCH", "/objects/" + str(obj_id), body=body)
    forget()
    return r


def target_id(r):
    return "root" if r["Path"] == "" else str(oid(r["Object"]))


def sys_chmod(path, mode, follow=True, base=None):
    r = lookup(split_target(path, base), follow)
    patch(target_id(r), {"Mode": "%04o" % (mode & 0o7777)})
    return "0"


def chown_body(uid, gid):
    body = {}
    if uid != -1 and uid != 0xFFFFFFFF:
        body["Uid"] = uid
    if gid != -1 and gid != 0xFFFFFFFF:
        body["Gid"] = gid
    return body


def sys_chown(path, uid, gid, follow=True, base=None):
    r = lookup(split_target(path, base), follow)
    body = chown_body(uid, gid)
    if not body:
        # chown(path, -1, -1): nothing to change; the call still succeeds
        return "0"
    patch(target_id(r), body)
    return "0"


def sys_truncate(path, size):
    r = lookup(split_target(path), True)
    if r["Object"]["Kind"] == "Directory":
        raise SysError("EISDIR")
    if size < 0:
        raise SysError("EINVAL")
    patch(target_id(r), {"SizeBytes": size})
    return "0"


def sys_stat(path, what, follow, base=None):
    r = lookup(split_target(path, base), follow)
    return show_stats(full_object(r), what)


def sys_open(path, flags_s, mode, base=None, record=True):
    flags = str2flags(flags_s)
    acc = flags & O_ACCMODE
    t = split_target(path, base)
    folder, _ = folder_of(t)
    hops = 0
    while True:
        cur = Target(t.folder, t.last, False) if not t.trailing else t
        existing = try_lookup(Target(cur.folder, cur.last, False), False) if cur.last not in (".", "..") else lookup(cur, False)
        if existing is None:
            if not (flags & F["O_CREAT"]):
                raise SysError("ENOENT")
            if t.trailing:
                raise SysError("EISDIR")
            folder, _ = folder_of(t)
            made = create_entry(folder, t.last, "File", mode & 0o7777 & ~State.umask)
            obj = {"ObjectId": made["ObjectId"], "Kind": "File"}
            key = join(folder, t.last)
            break
        kind = existing["Object"]["Kind"]
        if (flags & F["O_CREAT"]) and (flags & F["O_EXCL"]):
            raise SysError("EEXIST")
        if kind == "Symlink" and not t.trailing:
            if flags & F["O_NOFOLLOW"]:
                raise SysError("ELOOP")
            hops += 1
            if hops > SYMLOOP_MAX:
                raise SysError("ELOOP")
            target = existing["Object"].get("SymlinkTarget")
            if target is None:
                target = api("GET", "/objects/" + str(oid(existing["Object"])))["SymlinkTarget"]
            here = parent_of(existing["Path"])
            if target.startswith("/"):
                # As the server follows links: an absolute target starts at the container's root folder.
                t = split_target(target.lstrip("/") or ".", "")
            else:
                t = split_target(target, here)
            folder, _ = folder_of(t)
            continue
        if t.trailing and kind != "Directory":
            raise SysError("ENOTDIR")
        if kind == "Directory":
            if (flags & F["O_CREAT"]) or acc in (O_WRONLY, O_RDWR) or (flags & F["O_TRUNC"]):
                raise SysError("EISDIR")
        elif flags & F["O_DIRECTORY"]:
            raise SysError("ENOTDIR")
        if kind == "Socket" or (kind == "Fifo" and acc == O_WRONLY and flags & F["O_NONBLOCK"]):
            # The kernel's own answer, whatever the filesystem: a socket is not opened, and a FIFO without a reader is
            # not opened for writing without waiting.
            raise SysError("ENXIO")
        obj = existing["Object"]
        key = existing["Path"]
        if (flags & F["O_TRUNC"]) and kind == "File" and acc in (O_WRONLY, O_RDWR):
            if int(obj.get("SizeBytes", 0)) != 0:
                patch(oid(obj), {"SizeBytes": 0})
            else:
                # POSIX: O_TRUNC on a file that is already empty need not change times; nothing to send.
                pass
        break
    if record:
        State.fds.append({"id": obj["ObjectId"], "key": key, "kind": obj.get("Kind", "File"), "flags": flags, "pos": 0})
        register_open(obj["ObjectId"], acc)
    return "0"


def register_open(object_id, acc):
    """When more syscalls follow on the same command line, record the open in the node's protocol state (as Warden
    does for NFS and SMB clients), so an unlink or rename that follows sees a file held open. Released at exit."""
    if not State.chained or object_id in (0, None):
        return
    try:
        if State.client is None:
            State.client = "pjdfstest-%d-%d" % (os.getpid(), int(time.time() * 1000))
            api("POST", "/state/clients", body={"ClientId": State.client, "Protocol": "Nfs", "LeaseSeconds": 60})
        access = {O_RDONLY: "Read", O_WRONLY: "Write"}.get(acc, "Both")
        r = api("POST", "/state/opens", body={"ObjectId": object_id, "ClientId": State.client, "Access": access, "Deny": "None"})
        State.opens.append(r["OpenId"])
    except SysError:
        pass


def release_opens():
    for open_id in State.opens:
        try:
            api("DELETE", "/state/opens/" + urllib.parse.quote(open_id, safe=""))
        except SysError:
            pass
    State.opens = []


def str2flags(s):
    if s is None:
        return 0
    if s in ("none", "0"):
        return 0
    v = 0
    for f in re.split(r"[,|]", s):
        if f == "":
            continue  # strtok skips empty tokens
        if f not in OPEN_FLAGS:
            sys.stderr.write("unknown flag '%s'\n" % f)
            sys.exit(1)
        v |= OPEN_FLAGS[f]
    return v


def fd(n):
    if n == "AT_FDCWD":
        return None
    if n == "BADFD":
        raise SysError("EBADF")
    i = int(n, 0)
    if i < 0 or i >= len(State.fds):
        sys.stderr.write("invalid descriptor %d\n" % i)
        sys.exit(1)
    return State.fds[i]


def dir_base(n):
    """The container key relative paths start from for an *at() call."""
    d = fd(n)
    if d is None:
        return None
    if d["kind"] != "Directory":
        raise SysError("ENOTDIR")
    return d["key"]


def obj_path(d):
    return "root" if d["key"] == "" else str(d["id"])


def sys_ftruncate(n, size):
    d = fd(n)
    if d is None:
        raise SysError("EBADF")
    if d["kind"] == "Directory" or (d["flags"] & O_ACCMODE) == O_RDONLY:
        raise SysError("EINVAL")
    if size < 0:
        raise SysError("EINVAL")
    patch(d["id"], {"SizeBytes": size})
    return "0"


def sys_fstat(n, what):
    d = fd(n)
    if d is None:
        raise SysError("EBADF")
    obj = api("GET", "/objects/" + obj_path(d))
    return show_stats(obj, what)


def sys_fchmod(n, mode):
    d = fd(n)
    if d is None:
        raise SysError("EBADF")
    patch(obj_path(d), {"Mode": "%04o" % (mode & 0o7777)})
    return "0"


def sys_fchown(n, uid, gid):
    d = fd(n)
    if d is None:
        raise SysError("EBADF")
    body = chown_body(uid, gid)
    if body:
        patch(obj_path(d), body)
    return "0"


def sys_pwrite(n, data, off):
    d = fd(n)
    if d is None or (d["flags"] & O_ACCMODE) == O_RDONLY:
        raise SysError("EBADF")
    if d["kind"] == "Directory":
        raise SysError("EISDIR")
    api("PUT", "/objects/" + str(d["id"]) + "/data", raw=(data or "").encode("utf-8"), query={"offset": off, "stable": "true"})
    return "0"


def sys_write(n, data):
    d = fd(n)
    if d is None or (d["flags"] & O_ACCMODE) == O_RDONLY:
        raise SysError("EBADF")
    off = d["pos"]
    if d["flags"] & F["O_APPEND"]:
        off = int(api("GET", "/objects/" + str(d["id"])).get("SizeBytes", 0))
    b = (data or "").encode("utf-8")
    api("PUT", "/objects/" + str(d["id"]) + "/data", raw=b, query={"offset": off, "stable": "true"})
    d["pos"] = off + len(b)
    return "0"


def sys_pread(n, count, off):
    d = fd(n)
    if d is None or (d["flags"] & O_ACCMODE) == O_WRONLY:
        raise SysError("EBADF")
    if d["kind"] == "Directory":
        raise SysError("EISDIR")
    count = min(count, 1024)
    data = api("GET", "/objects/" + str(d["id"]) + "/data", query={"offset": off, "count": count}) or b""
    if isinstance(data, dict):
        data = b""
    return data.split(b"\0")[0].decode("utf-8", "replace")


def sys_pathconf(path, name, follow=True):
    if path is not None:
        lookup(split_target(path), follow)
    if name == "_PC_NAME_MAX":
        return str(NAME_MAX)
    if name == "_PC_PATH_MAX":
        return str(KEY_MAX)
    if name == "_PC_LINK_MAX":
        return "65000"
    if name == "_PC_SYMLINK_MAX":
        return "unlimited"
    sys.stderr.write("unknown name %s" % name)
    sys.exit(1)


UTIME_NOW = "UTIME_NOW"
UTIME_OMIT = "UTIME_OMIT"


def sys_utimensat(n, path, asec, ansec, msec, mnsec, flag):
    base = dir_base(n)
    follow = flag != "AT_SYMLINK_NOFOLLOW"
    r = lookup(split_target(path, base), follow)
    body = {}
    now = time.time()
    for field, sec, nsec in (("AccessedUtc", asec, ansec), ("ModifiedUtc", msec, mnsec)):
        if nsec == UTIME_OMIT:
            continue
        if nsec == UTIME_NOW:
            if field == "ModifiedUtc":
                body["ModifiedToServerTime"] = True
            else:
                body[field] = format_time(int(now), int((now % 1) * 1e9))
            continue
        ns = int(nsec, 10)
        if ns < 0 or ns > 999999999:
            raise SysError("EINVAL")
        body[field] = format_time(sec, ns)
    if body:
        patch(target_id(r), body)
    return "0"


# Argument kinds: S string, N number, D descriptor; trailing '?' optional.
SYSCALLS = {
    "open": "S S N?", "openat": "D S S N?", "create": "S N", "unlink": "S", "unlinkat": "D S S", "mkdir": "S N",
    "mkdirat": "D S N", "rmdir": "S", "link": "S S", "linkat": "D S D S S", "symlink": "S S", "symlinkat": "S D S",
    "rename": "S S", "renameat": "D S D S", "mkfifo": "S N", "mkfifoat": "D S N", "mknod": "S S N N N",
    "mknodat": "D S S N N N", "bind": "S", "connect": "S", "chmod": "S N", "fchmod": "D N",
    "fchmodat": "D S N S", "chown": "S N N", "fchown": "D N N", "lchown": "S N N", "fchownat": "D S N N S",
    "truncate": "S N", "ftruncate": "D N", "stat": "S S", "fstat": "D S", "lstat": "S S", "fstatat": "D S S S",
    "pathconf": "S S", "fpathconf": "D S", "pread": "D N N", "pwrite": "D S N", "write": "D S",
    "utimensat": "D S N S N S S",
}


def parse_args(spec, argv):
    kinds = spec.split()
    out = []
    i = 0
    for k in kinds:
        optional = k.endswith("?")
        k = k.rstrip("?")
        if i >= len(argv) or argv[i] == ":":
            if optional:
                break
            sys.stderr.write("too few arguments\n")
            sys.exit(1)
        a = argv[i]
        if k == "S":
            out.append(None if a == "NULL" else ("\0DEADCODE" if a == "DEADCODE" else a))
        elif k == "N":
            try:
                out.append(int(a, 0) if not re.match(r"^-?0\d", a) else int(a, 8))
            except ValueError:
                sys.stderr.write("invalid argument %d, number expected [%s]\n" % (i, a))
                sys.exit(1)
        else:
            out.append(a)
        i += 1
    if i < len(argv) and argv[i] != ":":
        sys.stderr.write("too many arguments [%s]\n" % argv[i])
        sys.exit(1)
    return out, i


def deadcode(*vals):
    for v in vals:
        if isinstance(v, str) and v == "\0DEADCODE":
            raise SysError("EFAULT")


def call(name, a):
    deadcode(*a)
    if name == "open":
        return sys_open(a[0], a[1], a[2] if len(a) > 2 else 0)
    if name == "openat":
        return sys_open(a[1], a[2], a[3] if len(a) > 3 else 0, base=dir_base(a[0]))
    if name == "create":
        return sys_open(a[0], "O_CREAT,O_EXCL", a[1], record=False)
    if name == "unlink":
        return sys_unlink(a[0])
    if name == "unlinkat":
        base = dir_base(a[0])
        if a[2] == "AT_REMOVEDIR":
            return sys_rmdir(a[1], base)
        return sys_unlink(a[1], base)
    if name == "mkdir":
        return sys_mkdir(a[0], a[1])
    if name == "mkdirat":
        return sys_mkdir(a[1], a[2], dir_base(a[0]))
    if name == "rmdir":
        return sys_rmdir(a[0])
    if name == "link":
        return sys_link(a[0], a[1])
    if name == "linkat":
        return sys_link(a[1], a[3], a[4] == "AT_SYMLINK_FOLLOW", dir_base(a[0]), dir_base(a[2]))
    if name == "symlink":
        return sys_symlink(a[0], a[1])
    if name == "symlinkat":
        return sys_symlink(a[0], a[2], dir_base(a[1]))
    if name == "rename":
        return sys_rename(a[0], a[1])
    if name == "renameat":
        return sys_rename(a[1], a[3], dir_base(a[0]), dir_base(a[2]))
    if name == "mkfifo":
        return sys_mknod_like(a[0], "f", mode=a[1])
    if name == "mkfifoat":
        return sys_mknod_like(a[1], "f", dir_base(a[0]), mode=a[2])
    if name == "mknod":
        return sys_mknod_like(a[0], a[1], None, a[2], a[3], a[4])
    if name == "mknodat":
        return sys_mknod_like(a[1], a[2], dir_base(a[0]), a[3], a[4], a[5])
    if name in ("bind", "connect"):
        if name == "connect":
            lookup(split_target(a[0]), True)
            raise SysError("ECONNREFUSED")
        return sys_mknod_like(a[0], "s")
    if name == "chmod":
        return sys_chmod(a[0], a[1])
    if name == "fchmod":
        return sys_fchmod(a[0], a[1])
    if name == "fchmodat":
        return sys_chmod(a[1], a[2], a[3] != "AT_SYMLINK_NOFOLLOW", dir_base(a[0]))
    if name == "chown":
        return sys_chown(a[0], a[1], a[2])
    if name == "fchown":
        return sys_fchown(a[0], a[1], a[2])
    if name == "lchown":
        return sys_chown(a[0], a[1], a[2], follow=False)
    if name == "fchownat":
        return sys_chown(a[1], a[2], a[3], a[4] != "AT_SYMLINK_NOFOLLOW", dir_base(a[0]))
    if name == "truncate":
        return sys_truncate(a[0], a[1])
    if name == "ftruncate":
        return sys_ftruncate(a[0], a[1])
    if name == "stat":
        return sys_stat(a[0], a[1], True)
    if name == "lstat":
        return sys_stat(a[0], a[1], False)
    if name == "fstat":
        return sys_fstat(a[0], a[1])
    if name == "fstatat":
        return sys_stat(a[1], a[3], a[2] != "AT_SYMLINK_NOFOLLOW", dir_base(a[0]))
    if name == "pathconf":
        return sys_pathconf(a[0], a[1])
    if name == "fpathconf":
        fd(a[0])
        return sys_pathconf(None, a[1])
    if name == "pread":
        return sys_pread(a[0], a[1], a[2])
    if name == "pwrite":
        return sys_pwrite(a[0], a[1], a[2])
    if name == "write":
        return sys_write(a[0], a[1])
    if name == "utimensat":
        return sys_utimensat(*a)
    raise Unsupported(name)


def fstest_main(argv):
    args = argv[1:]
    while args and args[0] in ("-U", "-u", "-g", "--"):
        if args[0] == "--":
            args = args[1:]
            break
        opt, val = args[0], args[1]
        args = args[2:]
        if opt == "-U":
            State.umask = int(val, 8) if val.startswith("0") else int(val, 0)
        elif opt == "-u":
            State.euid = int(val, 0)
        else:
            State.egid = int(val.split(",")[0], 0)
    if not args:
        sys.stderr.write("too few arguments\n")
        return 1
    State.chained = ":" in args
    try:
        return run_calls(args)
    finally:
        release_opens()


def run_calls(args):
    while True:
        name = args[0]
        if name not in SYSCALLS:
            sys.stderr.write("syscall '%s' not supported\n" % name)
            return 1
        a, used = parse_args(SYSCALLS[name], args[1:])
        try:
            out = call(name, a)
        except SysError as e:
            sys.stderr.write("%s failed: %s\n" % (name, e))
            sys.stdout.write(e.name + "\n")
            return 1
        except Unsupported:
            sys.stderr.write("syscall '%s' not supported\n" % name)
            return 1
        sys.stdout.write(out + "\n")
        sys.stdout.flush()
        args = args[1 + used:]
        if not args:
            return 0
        args = args[1:]  # the ':'
        if not args:
            return 0


# ---------------------------------------------------------------------------------------------------------------------
# Multi-call wrappers for shell commands the tests run on the mount
# ---------------------------------------------------------------------------------------------------------------------

def real_command(name):
    skip = os.path.realpath(PX_SHIM_BIN) if PX_SHIM_BIN else None
    for d in os.environ.get("PATH", "").split(":"):
        if not d:
            continue
        if skip and os.path.realpath(d) == skip:
            continue
        p = os.path.join(d, name)
        if os.path.isfile(p) and os.access(p, os.X_OK) and os.path.realpath(p) != os.path.realpath(__file__):
            return p
    return "/bin/" + name


def below_mount(path):
    a = os.path.normpath(os.path.join(os.getcwd(), path))
    return a == PX_MOUNT or a.startswith(PX_MOUNT + "/")


def key_of(path):
    a = os.path.normpath(os.path.join(os.getcwd(), path))
    return "" if a == PX_MOUNT else a[len(PX_MOUNT) + 1:]


def run_real(name, argv):
    return subprocess.call([real_command(name)] + argv)


def remove_tree(key):
    try:
        r = resolve(key, False)
    except SysError:
        return
    kind = r["Object"]["Kind"]
    parent = parent_of(key)
    pid = "root" if not parent else str(oid(resolve(parent, True)["Object"]))
    if kind == "Directory":
        while True:
            page = api("GET", "/objects/" + str(oid(r["Object"])) + "/entries", query={"maxResults": 1000})
            names = [o["Name"] for o in page.get("Objects", [])]
            if not names:
                break
            for n in names:
                forget()
                remove_tree(join(key, n))
            forget()
    try:
        api("DELETE", "/objects/" + pid + "/entries", query={"name": name_of(key)})
    except SysError:
        pass
    forget()


def wrap_mkdir(argv):
    rc = run_real("mkdir", argv)
    parents = False
    mode = None
    ops = []
    i = 0
    while i < len(argv):
        a = argv[i]
        if a == "-m":
            mode = int(argv[i + 1], 8)
            i += 2
            continue
        if a.startswith("-") and len(a) > 1 and not ops:
            parents = parents or "p" in a
        else:
            ops.append(a)
        i += 1
    for p in ops:
        if not below_mount(p):
            continue
        key = key_of(p)
        if not key:
            continue
        body = {"Path": key, "Kind": "Directory", "CreateParents": parents, "Exclusive": not parents}
        if mode is not None:
            body["Mode"] = "%04o" % mode
        try:
            api("POST", "/objects/root/entries", body=body)
        except SysError:
            rc = rc or 1
    return rc


def wrap_rm(argv):
    ops = [a for a in argv if not a.startswith("-")]
    local = [a for a in argv if a.startswith("-")] + [a for a in ops if not below_mount(a) or os.path.isdir(a)]
    rc = 0
    if any(not a.startswith("-") for a in local):
        rc = run_real("rm", local)
    for p in ops:
        if below_mount(p) and key_of(p):
            remove_tree(key_of(p))
            mirror_rmdir(key_of(p))
    return rc


def wrap_ln(argv):
    flags = [a for a in argv if a.startswith("-")]
    ops = [a for a in argv if not a.startswith("-")]
    if len(ops) != 2 or not below_mount(ops[1]):
        return run_real("ln", argv)
    try:
        if "-s" in "".join(flags):
            sys_symlink(ops[0], ops[1])
        else:
            sys_link(ops[0], ops[1])
    except SysError as e:
        sys.stderr.write("ln: %s\n" % e)
        return 1
    return 0


def wrap_dd(argv):
    of = None
    rest = []
    for a in argv:
        if a.startswith("of="):
            of = a[3:]
        else:
            rest.append(a)
    if of is None or not below_mount(of):
        return run_real("dd", argv)
    with tempfile.NamedTemporaryFile(delete=False) as tmp:
        tmpname = tmp.name
    try:
        rc = run_real("dd", rest + ["of=" + tmpname])
        with open(tmpname, "rb") as fh:
            data = fh.read()
        t = split_target(of)
        r = try_lookup(t, True)
        if r is None:
            folder, _ = folder_of(t)
            made = create_entry(folder, t.last, "File", 0o644)
            target = made["ObjectId"]
        else:
            target = oid(r["Object"])
            patch(target, {"SizeBytes": 0})
        if data:
            api("PUT", "/objects/" + str(target) + "/data", raw=data, query={"offset": 0, "stable": "true"})
        return rc
    except SysError as e:
        sys.stderr.write("dd: %s\n" % e)
        return 1
    finally:
        os.unlink(tmpname)


def wrap_touch(argv):
    ops = [a for a in argv if not a.startswith("-")]
    rc = 0
    others = [a for a in ops if not below_mount(a)]
    if others:
        rc = run_real("touch", [a for a in argv if a.startswith("-")] + others)
    for p in ops:
        if not below_mount(p):
            continue
        try:
            t = split_target(p)
            r = try_lookup(t, True)
            if r is None:
                folder, _ = folder_of(t)
                create_entry(folder, t.last, "File", 0o644)
            else:
                patch(target_id(r), {"ModifiedToServerTime": True})
        except SysError as e:
            sys.stderr.write("touch: %s\n" % e)
            rc = 1
    return rc


WRAPPERS = {"mkdir": wrap_mkdir, "rm": wrap_rm, "ln": wrap_ln, "dd": wrap_dd, "touch": wrap_touch}


def main():
    me = os.path.basename(sys.argv[0])
    if me in WRAPPERS:
        try:
            return WRAPPERS[me](sys.argv[1:])
        except SysError as e:
            sys.stderr.write("%s: %s\n" % (me, e))
            return 1
    return fstest_main(sys.argv)


if __name__ == "__main__":
    sys.exit(main())

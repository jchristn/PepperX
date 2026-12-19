#!/usr/bin/env python3
"""Runs the real client libraries that use Lua scripts against any number of targets (archive/EVAL_SUPPORT_PLAN.md E12.2).

    tests/ScriptClientMatrix.sh --target redis=127.0.0.1:6391 --target memory=127.0.0.1:6381 \\
                                --target durable=127.0.0.1:6379,127.0.0.1:6380

A target is NAME=[USER@]HOST:PORT[,HOST:PORT]. With a second address, producers and the first owner of each lock use the
first node, and consumers and the second owner use the second node. With a user, the password comes from
PEPPERX_RESP_PASSWORD_<NAME> (the name in capitals, "-" as "_") or PEPPERX_RESP_PASSWORD, never from the command line; so
PepperX.Warden is one more target:

    PEPPERX_RESP_PASSWORD_WARDEN=... tests/ScriptClientMatrix.sh --target warden=alice@127.0.0.1:6390

Every library runs in a container with no host directory mounted, from an image that is built here with the versions of
tests/clients.env. The database given with --db (default 11) is emptied before and after each library, because asynq
and Sidekiq have no key prefix; a database that holds keys at the start is refused unless --flush is given.

Exits 0 when everything passed, 1 when a check failed, 2 on bad arguments. Needs Python 3.10 or later, and Docker.
"""

import argparse
import json
import os
import re
import socket
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
TESTS = os.path.dirname(HERE)
LINUX = sys.platform.startswith("linux")

# name: (libraries in the summary, Dockerfile, build context, the keys of clients.env that the build needs)
CLIENTS = {
    "python": (["REDIS_PY"], "python.Dockerfile", "../redis-py", ["PYTHON_IMAGE", "REDIS_PY_VERSION"]),
    "node": (["IOREDIS", "BULLMQ", "REDLOCK"], "node.Dockerfile", "../script-clients", ["NODE_IMAGE"]),
    "dotnet": (["STACKEXCHANGE_REDIS", "DISTRIBUTEDLOCK_REDIS"], "dotnet/Dockerfile", "dotnet",
               ["DOTNET_SDK_IMAGE", "STACKEXCHANGE_REDIS_VERSION", "DISTRIBUTEDLOCK_REDIS_VERSION"]),
    "go": (["ASYNQ"], "go/Dockerfile", "go", ["GO_IMAGE", "ASYNQ_VERSION"]),
    "ruby": (["SIDEKIQ", "REDIS_CLIENT"], "ruby/Dockerfile", "ruby", ["RUBY_IMAGE", "SIDEKIQ_VERSION", "REDIS_CLIENT_VERSION"]),
    "java": (["REDISSON"], "java/Dockerfile", "java", ["MAVEN_IMAGE", "REDISSON_VERSION"]),
}


class Target:
    def __init__(self, text):
        name, equals, rest = text.partition("=")
        user, at, addresses = rest.rpartition("@")
        self.addresses = [self.split(a) for a in addresses.split(",")] if addresses else []
        if not equals or not re.fullmatch(r"[A-Za-z0-9_-]+", name) or len(self.addresses) not in (1, 2):
            raise argparse.ArgumentTypeError("expected NAME=[USER@]HOST:PORT[,HOST:PORT], got " + text)
        self.name = name
        self.user = user
        self.password = ""
        if user:
            variable = "PEPPERX_RESP_PASSWORD_" + name.upper().replace("-", "_")
            self.password = os.environ.get(variable) or os.environ.get("PEPPERX_RESP_PASSWORD") or ""
            if not self.password:
                raise argparse.ArgumentTypeError("target " + name + " has a user: set " + variable)

    @staticmethod
    def split(address):
        host, colon, port = address.rpartition(":")
        if not host or not port.isdigit():
            raise argparse.ArgumentTypeError("expected HOST:PORT, got " + address)
        return host, int(port)

    def arguments(self, database):
        """The arguments every check program takes."""
        seen = [(("host.docker.internal" if h in ("127.0.0.1", "localhost") and not LINUX else h), p) for h, p in self.addresses]
        result = ["--host", seen[0][0], "--port", str(seen[0][1]), "--db", str(database)]
        return result + ["--peer", "%s:%d" % seen[1]] if len(seen) == 2 else result

    def call(self, database, *commands):
        """Replies (as text) to commands sent on a new connection to the first address."""
        with socket.create_connection(self.addresses[0], timeout=60) as connection:
            stream = connection.makefile("rwb")
            replies = []
            first = [["AUTH", self.user, self.password]] if self.user else []
            for command in first + [["SELECT", str(database)]] + [list(c) for c in commands]:
                stream.write(b"*%d\r\n" % len(command) + b"".join(b"$%d\r\n%s\r\n" % (len(p.encode()), p.encode()) for p in command))
                stream.flush()
                reply = stream.readline().decode().rstrip()
                if not reply or reply.startswith("-"):
                    raise RuntimeError(self.name + ": " + command[0] + " answered " + (reply or "nothing"))
                replies.append(reply)
            return replies[-len(commands):]


def load_pins():
    pins = {}
    with open(os.path.join(TESTS, "clients.env"), encoding="utf-8") as f:
        for line in f:
            if "=" in line and not line.startswith("#"):
                key, _, value = line.strip().partition("=")
                pins[key] = value
    with open(os.path.join(TESTS, "script-clients", "package-lock.json"), encoding="utf-8") as f:
        packages = json.load(f)["packages"]
    for package in ("bullmq", "redlock", "ioredis"):
        locked = packages["node_modules/" + package]["version"]
        if pins.get(package.upper() + "_VERSION") != locked:
            sys.exit("tests/clients.env and tests/script-clients/package-lock.json name different versions of " + package)
    return pins


def build(name, pins, prefix):
    _, dockerfile, context, keys = CLIENTS[name]
    command = ["docker", "build", "--progress=plain", "-t", prefix + name, "-f", os.path.join(HERE, dockerfile)]
    for key in keys:
        command += ["--build-arg", key + "=" + pins[key]]
    result = subprocess.run(command + [os.path.normpath(os.path.join(HERE, context))], capture_output=True, text=True)
    if result.returncode != 0:
        print(result.stderr[-4000:], file=sys.stderr)
    return result.returncode == 0


def run(name, target, args):
    """The output of one library against one target, and whether it passed."""
    container = "%s%s-%s-%d" % (args.name_prefix, name, target.name.lower(), os.getpid())
    command = ["docker", "run", "--rm", "--name", container]
    command += ["--network", "host"] if LINUX else ["--add-host", "host.docker.internal:host-gateway"]
    environment = dict(os.environ)
    if target.user:
        # By name only: docker takes the values from its own environment, so they are never on a command line.
        command += ["-e", "PEPPERX_RESP_USER", "-e", "PEPPERX_RESP_PASSWORD"]
        environment.update(PEPPERX_RESP_USER=target.user, PEPPERX_RESP_PASSWORD=target.password)
    command += [args.name_prefix + name] + target.arguments(args.db)
    target.call(args.db, ["FLUSHDB"])
    try:
        result = subprocess.run(command, capture_output=True, text=True, env=environment, timeout=args.timeout)
        output, code = result.stdout + result.stderr, result.returncode
    except subprocess.TimeoutExpired as e:
        output, code = (e.stdout or b"").decode(errors="replace") + "\ntimed out after %d s" % args.timeout, -1
        subprocess.run(["docker", "rm", "-f", container], capture_output=True)
    finally:
        target.call(args.db, ["FLUSHDB"])
    return output, code


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--target", action="append", type=Target, required=True, metavar="NAME=[USER@]HOST:PORT[,HOST:PORT]")
    parser.add_argument("--client", action="append", choices=sorted(CLIENTS), help="run only this one (repeat for more)")
    parser.add_argument("--db", type=int, default=11, help="the database to use, emptied by the run (default 11)")
    parser.add_argument("--flush", action="store_true", help="also when that database holds keys")
    parser.add_argument("--timeout", type=int, default=900, help="seconds for one library on one target (default 900)")
    parser.add_argument("--name-prefix", default="pepperx-script-matrix-", help="prefix of image and container names")
    parser.add_argument("--keep-images", action="store_true", help="keep the images that were built")
    args = parser.parse_args()

    pins = load_pins()
    for target in args.target:
        if target.call(args.db, ["DBSIZE"])[0] != ":0" and not args.flush:
            print("Database %d of %s holds keys. Use another --db, or --flush to empty it." % (args.db, target.name), file=sys.stderr)
            return 2

    rows = []
    good = True
    for name in args.client or CLIENTS:
        libraries = ", ".join(key.lower().replace("_", "-") + " " + pins[key + "_VERSION"] for key in CLIENTS[name][0])
        if not build(name, pins, args.name_prefix):
            good = False
            rows.append([libraries] + ["image failed"] * len(args.target))
            continue
        row = [libraries]
        for target in args.target:
            print("== %s on %s" % (libraries, target.name), flush=True)
            started = time.monotonic()
            output, code = run(name, target, args)
            print(output.rstrip(), flush=True)
            summary = re.findall(r"^(\d+) passed, (\d+) failed$", output, re.MULTILINE)
            passed = code == 0 and len(summary) == 1
            good = good and passed
            row.append(("%s of %d" % (summary[0][0], sum(map(int, summary[0]))) if summary else "exit %d" % code) + " (%d s)" % (time.monotonic() - started))
        rows.append(row)
        if not args.keep_images:
            subprocess.run(["docker", "image", "rm", "-f", args.name_prefix + name], capture_output=True)

    print("\n| Libraries | " + " | ".join(t.name for t in args.target) + " |\n|" + "---|" * (len(args.target) + 1))
    for row in rows:
        print("| " + " | ".join(row) + " |")
    return 0 if good else 1


if __name__ == "__main__":
    sys.exit(main())

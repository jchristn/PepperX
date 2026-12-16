#!/usr/bin/env python3
"""Rebuild the third-party Redis Lua script corpus from pinned upstream commits.

Usage:
    python3 tests/scripting/fetch_corpus.py [--cache DIR] [--archives DIR] [--only NAME ...]

Scripts whose licence permits redistribution are written to
src/Test.Shared/Fixtures/scripting/corpus/<library>/. Scripts whose licence does not are written only to the directory
given by --cache, and are skipped when it is absent. The output is deterministic: a second run changes nothing.

Each repository is downloaded over HTTPS as a source archive of one commit and is read in memory. Upstream code is
parsed as text and never executed. Standard library only.
"""

import argparse
import ast
import hashlib
import io
import itertools
import pathlib
import posixpath
import re
import ssl
import sys
import tarfile
import urllib.request

# name: (repository, tag, commit, licence file, may be stored in this repository)
SOURCES = {
    "redis-py": ("redis/redis-py", "v8.2.1", "79639b6f82279cd1666bb5439f4c144631f09968", "LICENSE", True),
    "node-redlock": ("mike-marcacci/node-redlock", "v5.0.0-beta.2",
                     "54de94cfd7e311b8972455811436d45538fe85ed", "LICENSE", True),
    "redisson": ("redisson/redisson", "redisson-4.9.0", "964adb32a7b6faa19c6260c79b88162fd25b9f6e", "LICENSE.txt", True),
    "distributedlock": ("madelson/DistributedLock", "2.8.4",
                        "7dc378abe61215487335f7204e708e93ec40ffe2", "License.txt", True),
    "bullmq": ("taskforcesh/bullmq", "v6.7.15", "d4d536705f40f6d7da6b83e1cebd3d00c8174c6f", "LICENSE", True),
    "asynq": ("hibiken/asynq", "v0.26.0", "d704b68a426d1d3a6c707f9661d29296e1350775", "LICENSE", True),
    "laravel": ("laravel/framework", "v13.44.0", "9d3d8e77e2f91be5dfecdc64ede49337049e8abd", "LICENSE.md", True),
    "sidekiq": ("sidekiq/sidekiq", "v8.1.8", "1b9e2c30c168a1733c748872fce813f0c7938d6d", "LICENSE.txt", False),
    "kombu": ("celery/kombu", "v5.7.0", "703e96f22fb7a9c8da9a560b8b01f8766e654265", "LICENSE", True),
    "rate-limiter-flexible": ("animir/node-rate-limiter-flexible", "v11.8.0",
                              "c6b1252908c30b7869a4e26b0513d6927882e3c5", "LICENSE.md", True),
    "redis_rate": ("go-redis/redis_rate", "v10.0.1", "8eadf45ee4d9d7a53189c2a968ead40521a76322", "LICENSE", True),
    "redis-rate-limiting": ("cristipufu/aspnetcore-redis-rate-limiting", "1.2.1",
                            "790712da23ab537174538bfb448a593fb25cfa1b", "LICENSE", True),
}

# library: (repository, commit, file, name to store it as). Notices of third parties whose script a library includes.
NOTICES = {
    "redis_rate": ("rwz/redis-gcra", "d6723797d3353ff0e607eb96235b3ec5b1135fd7", "LICENSE.txt", "LICENSE.redis-gcra"),
}

ROOT = pathlib.Path(__file__).resolve().parents[2]
CORPUS = ROOT / "src" / "Test.Shared" / "Fixtures" / "scripting" / "corpus"


class Tree:
    """The files of one repository archive, by path relative to the repository root."""

    def __init__(self, data):
        self.files = {}
        with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as archive:
            for member in archive:
                if member.isfile() and "/" in member.name:
                    self.files[member.name.split("/", 1)[1]] = archive.extractfile(member).read()

    def text(self, path):
        """Decoded text with line endings normalized to LF, as a checkout on Linux has them."""
        return self.files[path].decode("utf-8-sig").replace("\r\n", "\n")

    def paths(self, prefix, suffix):
        return sorted(p for p in self.files if p.startswith(prefix) and p.endswith(suffix))


def tls_context():
    """Default verification. Some Python builds for macOS ship without root certificates, so use the system file."""
    context = ssl.create_default_context()
    if not context.cert_store_stats()["x509_ca"] and not context.get_ca_certs():
        for bundle in ("/etc/ssl/cert.pem", "/etc/ssl/certs/ca-certificates.crt"):
            if pathlib.Path(bundle).exists():
                context.load_verify_locations(bundle)
                break
    return context


def download(repository, commit, archives):
    path = archives / (repository.replace("/", "-") + "-" + commit + ".tar.gz") if archives else None
    if path and path.exists():
        return path.read_bytes()
    request = urllib.request.Request("https://codeload.github.com/%s/tar.gz/%s" % (repository, commit),
                                     headers={"User-Agent": "corpus-fetch"})
    with urllib.request.urlopen(request, timeout=300, context=tls_context()) as response:
        data = response.read()
    if path:
        archives.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
    return data


def add(scripts, name, text):
    """Add a script. A repeated name gets a numeric suffix; names are unique ignoring case."""
    taken = {key.lower() for key in scripts}
    unique = name
    for number in itertools.count(2):
        if unique.lower() not in taken:
            break
        unique = "%s-%d" % (name, number)
    scripts[unique] = text


# ---------------------------------------------------------------------------------------------------------------------
# Simple string constants


def python_constants(tree, path, pattern):
    """String constants assigned to a name at module or class level. The source is parsed, not run."""
    scripts = {}
    for node in ast.walk(ast.parse(tree.text(path))):
        if isinstance(node, ast.Assign) and isinstance(node.targets[0], ast.Name) \
                and re.fullmatch(pattern, node.targets[0].id) and isinstance(node.value, ast.Constant):
            add(scripts, node.targets[0].id, node.value.value)
    return scripts


def javascript_templates(tree, path, pattern):
    """Template literals assigned to a const. Only an escaped line end is expected; anything else is an error."""
    scripts = {}
    for name, body in re.findall(r"^const (\w+) = `([^`]*)`;", tree.text(path), re.M):
        if re.fullmatch(pattern, name):
            body = body.replace("\\\n", "")
            if "\\" in body or "${" in body:
                raise ValueError("unsupported template in %s: %s" % (path, name))
            add(scripts, name, body)
    return scripts


def go_scripts(tree, paths):
    scripts = {}
    for path in paths:
        text = tree.text(path)
        found = re.findall(r"^var (\w+) = redis\.NewScript\(`([^`]*)`\)", text, re.M)
        if len(found) != text.count("redis.NewScript("):
            raise ValueError("missed a script in " + path)
        for name, body in found:
            add(scripts, posixpath.basename(path)[:-3] + "." + name, body)
    return scripts


def php_nowdocs(tree, prefix):
    """Nowdoc strings labelled LUA, named after the enclosing function. Closing-label indentation is removed."""
    scripts = {}
    for path in tree.paths(prefix, ".php"):
        text = tree.text(path)
        for match in re.finditer(r"<<<'LUA'\n(.*?)\n([ \t]*)LUA\b", text, re.S):
            indent = match.group(2)
            body = "\n".join(line[len(indent):] if line.startswith(indent) else line.lstrip(" \t")
                             for line in match.group(1).split("\n"))
            function = re.findall(r"function (\w+)\(", text[:match.start()])[-1]
            area = path[len(prefix):].split("/")[0]
            add(scripts, "%s.%s.%s" % (area, posixpath.basename(path)[:-4], function), body)
    return scripts


def ruby_heredocs(tree, path):
    """Squiggly heredocs labelled LUA: the smallest indentation is removed from every line."""
    scripts = {}
    for name, body in re.findall(r"(\w+) = <<~LUA\n(.*?)^[ \t]*LUA$", tree.text(path), re.S | re.M):
        lines = body.split("\n")
        indent = min(len(line) - len(line.lstrip(" ")) for line in lines if line.strip())
        add(scripts, name, "\n".join(line[indent:] for line in lines))
    return scripts


# ---------------------------------------------------------------------------------------------------------------------
# BullMQ: a port of src/commands/script-loader.ts


def bullmq_scripts(tree):
    include = re.compile(r"^[-]{2,3}[ \t]*@include[ \t]+([\"'])(.+?)\1[; \t\n]*$", re.M)
    loaded = {}

    def token(path):
        return "@@" + hashlib.sha1(path.encode()).hexdigest()

    def load(path, stack=()):
        if path in stack:
            raise ValueError("circular include: " + path)
        if path in loaded:
            return loaded[path]
        content, children = tree.text(path), []
        while match := include.search(content):
            reference = match.group(2)
            if re.search(r"[*?\[\]{}<~]", reference):
                raise ValueError("unsupported include in " + path)
            child = posixpath.normpath(posixpath.join(posixpath.dirname(path),
                                                      reference if reference.endswith(".lua") else reference + ".lua"))
            if child in children:
                raise ValueError("duplicate include in " + path)
            children.append(child)
            load(child, stack + (path,))
            content = content.replace(match.group(0), token(child), 1)
        loaded[path] = (content, children)
        return loaded[path]

    def interpolate(path, processed):
        content, children = load(path)
        for child in children:
            emitted = child in processed
            fragment = interpolate(child, processed)
            # String.prototype.replace gives these sequences a meaning; none occurs at the pinned commit.
            if re.search(r"\$[$&`'\d<]", fragment):
                raise ValueError("replacement pattern in " + child)
            if not emitted:
                content = content.replace(token(child), fragment, 1)
            content = content.replace(token(child), "")
            processed.add(child)
        return content

    scripts = {}
    for path in tree.paths("src/commands/", ".lua"):
        if "/includes/" not in path:
            text = re.sub(r"^\s*[\r\n]", "", interpolate(path, set()), flags=re.M)
            # The build embeds the text in a JavaScript template literal without escaping it.
            if re.search(r"[\\`]|\$\{|@@", text):
                raise ValueError("text changed by the build in " + path)
            add(scripts, posixpath.basename(path)[:-4], text)
    return scripts


# ---------------------------------------------------------------------------------------------------------------------
# C#


def distributed_lock_scripts(tree):
    """Apply RedisScript<T>: holes become KEYS[n] or ARGV[n] by first use, then white space is collapsed."""
    prefix = "src/DistributedLock.Redis/Primitives/"
    suffix = re.search(r'LockIdSuffix = "(\w+)"', tree.text(prefix + "RedisReaderWriterLockPrimitives.cs")).group(1)
    scripts = {}
    for path in tree.paths(prefix, ".cs"):
        # A file can hold several classes, each with its own holes.
        for section in re.split(r"(?m)^(?=internal class )", tree.text(path))[1:]:
            owner = re.match(r"internal class (\w+)", section).group(1)
            kinds = {}
            for kind, names in re.findall(r"Func<\w+, (\w+)> (.*?);", section, re.S):
                for name in re.findall(r"(\w+) = p => ", names):
                    kinds[name] = "KEYS" if kind == "RedisKey" else "ARGV"
            fragments = dict(re.findall(r'var (\w+) = RedisScript<\w+>\.Fragment\(\$@"((?:[^"]|"")*)"\)', section))
            for name, body in re.findall(r'(\w+) = new\(\$@"((?:[^"]|"")*)"\)', section):
                body = re.sub(r"\{(\w+)\}", lambda m: fragments.get(m.group(1), m.group(0)), body)
                body = body.replace("{RedisWriterWaitingPrimitive.LockIdSuffix:r}", suffix)
                order = {"KEYS": [], "ARGV": []}

                def hole(match):
                    known = order[kinds[match.group(1)]]
                    if match.group(1) not in known:
                        known.append(match.group(1))
                    return "%s[%d]" % (kinds[match.group(1)], known.index(match.group(1)) + 1)

                body = re.sub(r"\{(\w+)\}", hole, body)
                if re.search(r'[{}]|""', body):
                    raise ValueError("unresolved hole in " + name)
                add(scripts, owner + "." + name, re.sub(r"\s+", " ", body.strip()))
    return scripts


def stackexchange_scripts(tree):
    """Apply StackExchange.Redis LuaScript.Prepare: each @name becomes ARGV[n] by first use, keys included."""
    scripts = {}
    for path in tree.paths("src/RedisRateLimiting/", ".cs"):
        for name, body in re.findall(r'LuaScript (\w+) = LuaScript\.Prepare\(\s*@"((?:[^"]|"")*)"\)', tree.text(path)):
            names = []

            def parameter(match):
                if match.group(1) not in names:
                    names.append(match.group(1))
                return "ARGV[%d]" % (names.index(match.group(1)) + 1)

            body = re.sub(r"(?<![\w@])@([a-zA-Z_]\w*)", parameter, body.replace('""', '"'))
            if "@" in body:
                raise ValueError("unresolved parameter in " + path)
            add(scripts, posixpath.basename(path)[:-3] + "." + name, body)
    return scripts


# ---------------------------------------------------------------------------------------------------------------------
# Redisson: evaluate the Java string concatenations that hold scripts

JAVA_TOKEN = re.compile(
    r'(?P<comment>//[^\n]*|/\*.*?\*/)|(?P<string>"(?:\\.|[^"\\\n])*")|(?P<char>\'(?:\\.|[^\'\\\n])*\')'
    r"|(?P<name>[A-Za-z_$][\w$]*)|(?P<number>\d[\w.]*)|(?P<symbol>\+=|\+\+|==|!=|<=|>=|->|::|&&|\|\||[^\s\w])", re.S)
JAVA_ESCAPES = {"n": "\n", "t": "\t", "r": "\r", '"': '"', "'": "'", "\\": "\\"}
REDIS_CALL = re.compile(r"redis\.p?call\s*\(")


class JavaFile:
    """Tokens of one source file, with the class and method that encloses each token."""

    def __init__(self, path, text):
        self.path = path
        self.tokens = [(m.lastgroup, m.group()) for m in JAVA_TOKEN.finditer(text) if m.lastgroup != "comment"]
        # The superclass, whose constants are in scope. Generic parameters can hold "extends" too, so they are skipped.
        name = posixpath.basename(path)[:-5]
        header = re.search(r"\bclass %s\b\s*(?:<[^{]*?>)?\s*extends\s+(\w+)" % name, text)
        self.parent = header.group(1) if header else None
        self.constants = {}
        self.method = []
        self.depth = []
        stack = []
        for index, (_, value) in enumerate(self.tokens):
            if value == "}" and stack:
                stack.pop()
            self.method.append(next((name for name in reversed(stack) if name), "static"))
            self.depth.append(len(stack))
            if value == "{":
                stack.append(self.declared_method(index))

    def declared_method(self, index):
        """Name of the method whose body opens at this brace, or None for any other block."""
        index -= 1
        while self.tokens[index][0] == "name" or self.tokens[index][1] in ",.":
            index -= 1
        if self.tokens[index][1] != ")":
            return None
        depth = 0
        while True:
            depth += {")": 1, "(": -1}.get(self.tokens[index][1], 0)
            index -= 1
            if depth == 0:
                break
        kind, name = self.tokens[index]
        before = self.tokens[index - 1]
        control = {"if", "for", "while", "switch", "catch", "synchronized", "try", "super", "this"}
        if kind != "name" or name in control or before[1] in ("new", ".", "return"):
            return None
        return name if before[0] == "name" or before[1] in (">", "]") else None


class JavaScripts:
    def __init__(self, files):
        self.files = files
        self.by_class = {posixpath.basename(f.path)[:-5]: f for f in files}
        self.scripts = {}
        self.used = set()
        for source in files:
            for index in range(len(source.tokens) - 3):
                words = [value for _, value in source.tokens[index:index + 4]]
                if words[0] == "final" and words[1] == "String" and words[3] == "=":
                    source.constants[words[2]] = index + 4

    def constant(self, source, name):
        seen = set()
        while source and source.path not in seen:
            if name in source.constants:
                return self.expression(source, source.constants[name])[0]
            seen.add(source.path)
            source = self.by_class.get(source.parent)
        return None

    def expression(self, source, index):
        """Value of the string concatenation that starts at a token, and the index after it. The value is None when
        an operand is not a literal or a constant."""
        parts = []
        literals = set()
        while True:
            kind, value = source.tokens[index]
            if kind == "string":
                parts.append(re.sub(r"\\(.)", lambda m: JAVA_ESCAPES[m.group(1)], value[1:-1]))
                literals.add((source.path, index))
            elif kind == "name":
                part = self.constant(source, value)
                if part is None:
                    return None, index
                parts.append(part)
            else:
                return None, index
            index += 1
            if source.tokens[index][1] != "+":
                if source.tokens[index][1] not in ",);":
                    return None, index
                self.used |= literals
                return "".join(parts), index
            index += 1

    def emit(self, source, index, text):
        if text not in self.scripts.values():
            add(self.scripts, posixpath.basename(source.path)[:-5] + "." + source.method[index], text)

    def extract(self):
        for source in self.files:
            variables = {}
            index = 0
            while index < len(source.tokens) - 1:
                kind, value = source.tokens[index]
                if value not in ("(", ",", "return", "=", "+="):
                    index += 1
                    continue
                target = source.tokens[index - 1][1] if value in ("=", "+=") else None
                if source.constants.get(target) == index + 1:
                    index += 1
                    continue
                text, end = self.expression(source, index + 1)
                if text is None:
                    index += 1
                    continue
                if target:
                    self.assign(source, variables, index, target, value, text)
                elif REDIS_CALL.search(text):
                    self.emit(source, index, text)
                index = end
            for variable in variables.values():
                self.emit_variable(source, variable)
        self.check()
        return self.scripts

    def assign(self, source, variables, index, target, operator, text):
        """Follow a local variable. An assignment in a nested block may or may not run, so both results are kept."""
        key = (source.method[index], target)
        declared = source.tokens[index - 2][1] == "String"
        if declared or key not in variables:
            # A new declaration replaces an earlier variable of the same name, whose scripts are complete by now.
            # A variable first assigned after its declaration is assigned in the branches of an if statement.
            self.emit_variable(source, variables.get(key))
            variables[key] = (index, source.depth[index] - (0 if declared else 1), [text])
            return
        where, depth, values = variables[key]
        changed = [value + text for value in values] if operator == "+=" else [text]
        variables[key] = (where, depth, (values if source.depth[index] > depth else []) + changed)

    def emit_variable(self, source, variable):
        for text in variable[2] if variable else []:
            if REDIS_CALL.search(text):
                self.emit(source, variable[0], text)

    def check(self):
        """Every literal that calls Redis must have been read as part of a script."""
        for source in self.files:
            for index, (kind, value) in enumerate(source.tokens):
                if kind == "string" and REDIS_CALL.search(value) and (source.path, index) not in self.used:
                    raise ValueError("not extracted from %s: %s" % (source.path, value))


def redisson_scripts(tree):
    paths = [p for p in tree.paths("", ".java") if "/src/main/java/" in p]
    return JavaScripts([JavaFile(p, tree.text(p)) for p in paths]).extract()


# ---------------------------------------------------------------------------------------------------------------------

EXTRACTORS = {
    "redis-py": lambda t: python_constants(t, "redis/lock.py", r"LUA_\w+_SCRIPT"),
    "node-redlock": lambda t: javascript_templates(t, "src/index.ts", r"\w+_SCRIPT"),
    "redisson": redisson_scripts,
    "distributedlock": distributed_lock_scripts,
    "bullmq": bullmq_scripts,
    "asynq": lambda t: go_scripts(t, ["internal/rdb/rdb.go", "internal/rdb/inspect.go", "x/rate/semaphore.go"]),
    "laravel": lambda t: php_nowdocs(t, "src/Illuminate/"),
    "sidekiq": lambda t: ruby_heredocs(t, "lib/sidekiq/scheduled.rb"),
    "kombu": lambda t: python_constants(t, "kombu/transport/redis.py", r"REFRESH_BINDING|SWEEP_BINDINGS"),
    "rate-limiter-flexible": lambda t: {
        name: javascript_templates(t, "lib/%s.js" % name, "incrTtlLuaScript")["incrTtlLuaScript"]
        for name in ("RateLimiterRedis", "RateLimiterUpstash", "RateLimiterValkey")},
    "redis_rate": lambda t: go_scripts(t, ["lua.go"]),
    "redis-rate-limiting": stackexchange_scripts,
}


def write(directory, scripts, notices):
    """Make the directory hold exactly these scripts and the licence files."""
    directory.mkdir(parents=True, exist_ok=True)
    wanted = {name + ".lua": text.encode("utf-8") for name, text in scripts.items()}
    wanted.update(notices)
    for path in directory.glob("*.lua"):
        if path.name not in wanted:
            path.unlink()
    for name, data in wanted.items():
        path = directory / name
        if not path.exists() or path.read_bytes() != data:
            path.write_bytes(data)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--cache", type=pathlib.Path, help="directory for scripts that must not be stored in this repository")
    parser.add_argument("--archives", type=pathlib.Path, help="directory that keeps the downloaded source archives")
    parser.add_argument("--only", nargs="+", choices=sorted(SOURCES), help="fetch only these libraries")
    options = parser.parse_args()
    if options.cache and options.cache.resolve().is_relative_to(CORPUS):
        parser.error("--cache must be outside the corpus folder")

    for library, (repository, tag, commit, licence, stored) in SOURCES.items():
        if options.only and library not in options.only:
            continue
        if not stored and not options.cache:
            print("%-24s skipped: its licence does not permit storing it here, pass --cache DIR" % library)
            continue
        tree = Tree(download(repository, commit, options.archives))
        scripts = EXTRACTORS[library](tree)
        if not scripts:
            raise ValueError("no scripts found for " + library)
        directory = (CORPUS if stored else options.cache) / library
        notices = {"LICENSE": tree.files[licence]}
        if library in NOTICES:
            repository, commit, path, name = NOTICES[library]
            notices[name] = Tree(download(repository, commit, options.archives)).files[path]
        write(directory, scripts, notices)
        print("%-24s %-16s %3d scripts -> %s" % (library, tag, len(scripts), directory))
    return 0


if __name__ == "__main__":
    sys.exit(main())

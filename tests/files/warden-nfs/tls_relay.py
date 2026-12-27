#!/usr/bin/env python3
"""RPC-with-TLS relay for the Linux kernel NFS client.

The Linux kernel speaks RPC-with-TLS (RFC 9289) only through tlshd and a kernel built with CONFIG_TLS, which Docker
Desktop's kernel lacks. This relay stands in for both: it listens in cleartext where the kernel connects, and for each
connection opens one to Warden, sends the AUTH_TLS probe (a NULL call with credential flavor 7), checks that Warden
answers with the STARTTLS verifier, upgrades the connection to TLS 1.3 with ALPN "sunrpc" and a client certificate, and
then copies bytes both ways. The record marking the kernel writes passes through unchanged. Every connection of one
relay carries the same client certificate, so one relay is one identity.

It also answers rpcbind (portmapper v2 GETPORT, rpcbind v3 and v4 GETADDR, over TCP and UDP) for NFS, MOUNT, and NLM
on its own address, so the kernel's lock manager finds NLM at the relay.

Usage:
  tls_relay.py --listen ADDR --server ADDR [--cert FILE --key FILE] [--ca FILE --server-name NAME]
               [--ports 2049,20048,32803] [--rpcbind-port 111]

Exits when killed. Logs one line per connection to stderr.
"""

import argparse
import os
import select
import socket
import ssl
import struct
import sys
import threading

AUTH_NONE = 0
AUTH_TLS = 7
RPC_CALL = 0
RPC_REPLY = 1
MSG_ACCEPTED = 0
SUCCESS = 0
PROG_UNAVAIL = 1
PROC_UNAVAIL = 3
LAST_FRAGMENT = 0x80000000
STARTTLS = b"STARTTLS"
PROBE_XID = 0x50584e46
PROGRAM_BY_PORT_INDEX = [100003, 100005, 100021]
VERSION_BY_PROGRAM = {100003: 3, 100005: 3, 100021: 4}
PMAP_PROGRAM = 100000
PMAPPROC_GETPORT = 3
RPCBPROC_GETADDR = 3
IPPROTO_TCP = 6
BUFFER = 65536


def log(message):
    sys.stderr.write("tls_relay: " + message + "\n")
    sys.stderr.flush()


def read_exact(sock, count):
    data = b""
    while len(data) < count:
        chunk = sock.recv(count - len(data))
        if not chunk:
            raise ConnectionError("connection closed after " + str(len(data)) + " of " + str(count) + " bytes")
        data += chunk
    return data


def read_record(sock):
    record = b""
    while True:
        (marker,) = struct.unpack(">I", read_exact(sock, 4))
        record += read_exact(sock, marker & 0x7FFFFFFF)
        if marker & LAST_FRAGMENT:
            return record


def probe(sock, program, version):
    # RFC 9289 section 4.1: NULL procedure, credential AUTH_TLS with an empty body, verifier AUTH_NONE.
    call = struct.pack(">IIIIII", PROBE_XID, RPC_CALL, 2, program, version, 0)
    call += struct.pack(">II", AUTH_TLS, 0) + struct.pack(">II", AUTH_NONE, 0)
    sock.sendall(struct.pack(">I", LAST_FRAGMENT | len(call)) + call)
    reply = read_record(sock)
    xid, kind, stat, flavor, length = struct.unpack(">IIIII", reply[:20])
    body = reply[20:20 + length]
    if xid != PROBE_XID or kind != RPC_REPLY or stat != MSG_ACCEPTED:
        raise ConnectionError("the server refused the AUTH_TLS probe")
    if flavor != AUTH_NONE or body != STARTTLS:
        raise ConnectionError("the server does not offer RPC-with-TLS")


def receive(sock):
    """Bytes now readable from a non-blocking socket: b"" at end of stream, None when nothing is ready (for TLS, a record
    that carried no application data, such as a TLS 1.3 session ticket)."""
    try:
        return sock.recv(BUFFER)
    except (ssl.SSLWantReadError, ssl.SSLWantWriteError, BlockingIOError):
        return None


def send_all(sock, data):
    view = memoryview(data)
    while view:
        try:
            sent = sock.send(view)
            view = view[sent:]
        except (ssl.SSLWantWriteError, ssl.SSLWantReadError, BlockingIOError):
            select.select([sock], [sock], [], 1.0)


def pump(plain, tls):
    # Non-blocking on both sides: a TLS record without application data (a session ticket) must not block the relay while
    # the kernel's next call waits, and bytes the TLS layer already decrypted (pending) are forwarded without waiting for
    # the socket to become readable again.
    plain.setblocking(False)
    tls.setblocking(False)
    try:
        while True:
            timeout = 0 if tls.pending() else None
            readable, _, _ = select.select([plain, tls], [], [], timeout)
            if tls.pending() and tls not in readable:
                readable.append(tls)
            for s in readable:
                other = tls if s is plain else plain
                data = receive(s)
                if data is None:
                    continue
                if not data:
                    return
                send_all(other, data)
    except (OSError, ssl.SSLError):
        return
    finally:
        for s in (plain, tls):
            try:
                s.close()
            except OSError:
                pass


def serve_port(args, context, port, program):
    listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    listener.bind((args.listen, port))
    listener.listen(64)
    while True:
        client, peer = listener.accept()
        threading.Thread(target=relay_one, args=(args, context, port, program, client, peer), daemon=True).start()


def relay_one(args, context, port, program, client, peer):
    try:
        upstream = socket.create_connection((args.server, port))
        probe(upstream, program, VERSION_BY_PROGRAM[program])
        tls = context.wrap_socket(upstream, server_hostname=args.server_name)
        if tls.version() != "TLSv1.3" or tls.selected_alpn_protocol() != "sunrpc":
            raise ConnectionError("negotiated " + str(tls.version()) + " with ALPN " + str(tls.selected_alpn_protocol()))
        log(args.listen + ":" + str(port) + " from " + str(peer[1]) + " -> " + args.server + ":" + str(port) + " over TLS 1.3")
        pump(client, tls)
    except Exception as ex:  # noqa: BLE001 - one connection's failure is logged and closes only that connection
        log(args.listen + ":" + str(port) + " refused: " + str(ex))
        client.close()


def rpcbind_reply(request, ports):
    xid, kind = struct.unpack(">II", request[:8])
    if kind != RPC_CALL:
        return None
    _, program, version, procedure = struct.unpack(">IIII", request[8:24])
    offset = 24
    for _ in range(2):  # credential, verifier
        _, length = struct.unpack(">II", request[offset:offset + 8])
        offset += 8 + ((length + 3) & ~3)
    head = struct.pack(">IIIII", xid, RPC_REPLY, MSG_ACCEPTED, AUTH_NONE, 0)
    if program != PMAP_PROGRAM:
        return head + struct.pack(">I", PROG_UNAVAIL)
    if procedure == 0:
        return head + struct.pack(">I", SUCCESS)
    if version == 2 and procedure == PMAPPROC_GETPORT:
        wanted, _, protocol, _ = struct.unpack(">IIII", request[offset:offset + 16])
        port = ports.get(wanted, 0) if protocol == IPPROTO_TCP else 0
        return head + struct.pack(">II", SUCCESS, port)
    if version in (3, 4) and procedure == RPCBPROC_GETADDR:
        wanted, _ = struct.unpack(">II", request[offset:offset + 8])
        offset += 8
        (netid_length,) = struct.unpack(">I", request[offset:offset + 4])
        netid = request[offset + 4:offset + 4 + netid_length].decode("ascii", "replace")
        port = ports.get(wanted, 0) if netid in ("tcp", "tcp6") else 0
        address = b""
        if port:
            # A universal address: h1.h2.h3.h4.p1.p2.
            address = (ports["address"] + "." + str(port >> 8) + "." + str(port & 0xFF)).encode("ascii")
        padded = address + b"\0" * ((4 - len(address) % 4) % 4)
        return head + struct.pack(">II", SUCCESS, len(address)) + padded
    return head + struct.pack(">I", PROC_UNAVAIL)


def serve_rpcbind_tcp(args, ports):
    listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    listener.bind((args.listen, args.rpcbind_port))
    listener.listen(16)
    while True:
        client, _ = listener.accept()
        threading.Thread(target=rpcbind_tcp_one, args=(client, ports), daemon=True).start()


def rpcbind_tcp_one(client, ports):
    try:
        while True:
            reply = rpcbind_reply(read_record(client), ports)
            if reply is None:
                return
            client.sendall(struct.pack(">I", LAST_FRAGMENT | len(reply)) + reply)
    except (OSError, ConnectionError, struct.error):
        return
    finally:
        client.close()


def serve_rpcbind_udp(args, ports):
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.bind((args.listen, args.rpcbind_port))
    while True:
        request, peer = sock.recvfrom(BUFFER)
        try:
            reply = rpcbind_reply(request, ports)
        except struct.error:
            reply = None
        if reply is not None:
            sock.sendto(reply, peer)


def main():
    parser = argparse.ArgumentParser(description="RPC-with-TLS relay for the Linux kernel NFS client")
    parser.add_argument("--listen", required=True, help="address the kernel connects to")
    parser.add_argument("--server", required=True, help="Warden's address")
    parser.add_argument("--server-name", default="localhost", help="name expected in the server's certificate (verified with --ca)")
    parser.add_argument("--ca", help="CA certificate PEM; when given, the server's certificate and name are verified")
    parser.add_argument("--cert", help="client certificate PEM")
    parser.add_argument("--key", help="client private key PEM")
    parser.add_argument("--ports", default="2049,20048,32803", help="NFS, MOUNT, and NLM ports, in that order")
    parser.add_argument("--rpcbind-port", type=int, default=111, help="rpcbind port on the listen address, 0 for none")
    args = parser.parse_args()

    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.minimum_version = ssl.TLSVersion.TLSv1_3
    if args.ca:
        context.load_verify_locations(args.ca)
    else:
        context.check_hostname = False
        context.verify_mode = ssl.CERT_NONE
    context.set_alpn_protocols(["sunrpc"])
    if args.cert:
        context.load_cert_chain(args.cert, args.key)

    port_list = [int(p) for p in args.ports.split(",")]
    ports = {"address": args.listen}
    for index, port in enumerate(port_list):
        ports[PROGRAM_BY_PORT_INDEX[index]] = port
        threading.Thread(target=serve_port, args=(args, context, port, PROGRAM_BY_PORT_INDEX[index]), daemon=True).start()
    if args.rpcbind_port:
        threading.Thread(target=serve_rpcbind_tcp, args=(args, ports), daemon=True).start()
        threading.Thread(target=serve_rpcbind_udp, args=(args, ports), daemon=True).start()
    log("listening on " + args.listen + " ports " + args.ports + " (rpcbind " + str(args.rpcbind_port) + "), relaying to " + args.server + " pid " + str(os.getpid()))
    threading.Event().wait()


if __name__ == "__main__":
    main()

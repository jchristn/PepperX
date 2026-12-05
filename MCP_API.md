# PepperX MCP API

PepperX is an MCP server, so an LLM agent can store, search, and retrieve objects as tool calls
without anyone writing an integration. Built on [Voltaic](https://www.nuget.org/packages/Voltaic).

Two transports, both serving the same 16 tools:

| Transport | Default | Endpoint |
|---|---|---|
| Streamable HTTP | port **8003** | `http://localhost:8003/mcp/rpc` (events at `/mcp/events`) |
| TCP JSON-RPC | port **8004** | JSON-RPC framed with a `Content-Length: N\r\n\r\n` header, as in LSP |

---

## Contents

- [Binding](#binding)
- [Connecting](#connecting)
- [Tools](#tools)
- [Arguments and results](#arguments-and-results)
- [Limits](#limits)
- [Errors](#errors)

---

## Binding

`Mcp.Hostname` defaults to `localhost`, which binds loopback only. That is the right default for a
developer machine and wrong for a container: the port is published but nothing outside can reach the
listener.

Set it to `*` to bind all interfaces:

```json
"Mcp": { "Enabled": true, "Hostname": "*", "HttpPort": 8003, "TcpPort": 8004 }
```

The shipped Docker configuration already does this. On Windows, binding all interfaces needs a
`netsh http add urlacl` reservation or an elevated process — which is why loopback remains the
default rather than the other way around.

---

## Connecting

### Claude Code / Claude Desktop

```bash
claude mcp add --transport http pepperx http://localhost:8003/mcp/rpc
```

Or in an MCP client configuration file:

```json
{
  "mcpServers": {
    "pepperx": {
      "type": "http",
      "url": "http://localhost:8003/mcp/rpc"
    }
  }
}
```

### By hand

MCP is JSON-RPC 2.0. Initialize, then call tools:

```bash
curl -s http://localhost:8003/mcp/rpc \
  -H 'Content-Type: application/json' \
  -H 'Accept: application/json, text/event-stream' \
  -d '{
    "jsonrpc": "2.0", "id": 1, "method": "initialize",
    "params": {
      "protocolVersion": "2025-03-26",
      "capabilities": {},
      "clientInfo": { "name": "probe", "version": "1.0" }
    }
  }'
```

The `Accept` header must include both `application/json` and `text/event-stream`; Streamable HTTP may
answer either way and a request that accepts only one is rejected.

List and call:

```bash
curl -s http://localhost:8003/mcp/rpc \
  -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
  -d '{"jsonrpc":"2.0","id":2,"method":"tools/list"}'

curl -s http://localhost:8003/mcp/rpc \
  -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
  -d '{
    "jsonrpc": "2.0", "id": 3, "method": "tools/call",
    "params": {
      "name": "pepperx_object_write",
      "arguments": {
        "container": "telemetry",
        "key": "notes/summary.txt",
        "dataBase64": "aGVsbG8gZnJvbSBNQ1A=",
        "contentType": "text/plain",
        "labels": ["note"],
        "tags": { "source": "agent" }
      }
    }
  }'
```

### Protocol revisions

The HTTP transport serves every published MCP revision: the handshake-era `2024-11-05` through
`2025-11-25`, and the stateless `2026-07-28`. Clients such as Claude Code 2.1.x open with
`server/discover`, pick `2026-07-28`, and call tools with no `initialize` and no session. That path
needs no configuration. `initialize` always negotiates a handshake-era revision (at most `2025-11-25`),
even when a client asks for `2026-07-28`, because that revision has no handshake.

Stateless requests must carry `MCP-Protocol-Version`, plus an `Mcp-Method` header that matches the body
(and `Mcp-Name` for `tools/call`), and `params._meta` must name the revision
(`io.modelcontextprotocol/protocolVersion`) and the client's capabilities
(`io.modelcontextprotocol/clientCapabilities`); without them the request gets `-32602`. Conforming
clients, Claude Code among them, send all of these. A missing or mismatched header returns HTTP 400 with error `-32020`.
An unknown revision returns `-32022` with the list of supported revisions.

---

## Tools

### Containers

| Tool | Required | Notes |
|---|---|---|
| `pepperx_container_create` | `name` | Optional `tags`, `defaultTtlSeconds` |
| `pepperx_container_read` | `container` | |
| `pepperx_container_list` | — | Optional `prefix` (container name), `maxResults`, `continuationToken` |
| `pepperx_container_enumerate` | — | Same as list. Filters containers by name only; label and tag filters are refused |
| `pepperx_container_update_tags` | `container`, `tags` | Replaces the whole tag map |
| `pepperx_container_set_default_ttl` | `container` | `defaultTtlSeconds`; omit or `null` to clear. Applies to later writes that give no expiry |
| `pepperx_container_delete` | `container` | `force: true` deletes its objects too |

### Objects

| Tool | Required | Notes |
|---|---|---|
| `pepperx_object_write` | `container`, `key` | `dataBase64`, `contentType`, `labels`, `tags`, `object`, `noOverwrite`, and at most one of `ttlSeconds`, `expiresUtc`, `noExpiry` |
| `pepperx_object_read` | `container`, `key` | Returns the payload base64-encoded |
| `pepperx_object_read_metadata` | `container`, `key` | Metadata only, no payload |
| `pepperx_object_update_metadata` | `container`, `key` | `labels`, `tags`, `object` |
| `pepperx_object_exists` | `container`, `key` | |
| `pepperx_object_delete` | `container`, `key` | |
| `pepperx_object_set_expiry` | `container`, `key` | `ttlSeconds` or `expiresUtc` to set (zero, negative, or past expires now), neither to clear; `condition`: `Always`, `IfNoExpiry`, `IfHasExpiry`, `IfGreater`, `IfLess` |
| `pepperx_object_enumerate` | `container` | `prefix`, `labelsFilter`, `tagsFilter`, `maxResults`, `continuationToken` |

### Search and admin

| Tool | Required | Notes |
|---|---|---|
| `pepperx_search` | — | `containers`, `prefix`, `labelsFilter`, `tagsFilter`, `maxResults`, `continuationToken` |
| `pepperx_stats` | — | Aggregate statistics |
| `pepperx_nodes` | — | Cluster nodes and liveness |

Objects carry `ExpiresUtc` in write results and metadata when they have an expiry, and an expired
object is reported as not found by every tool at once, as on the other protocols. See
[`REST_API.md`](REST_API.md#expiry) for the full expiry semantics.

`tools/list` returns exactly these 18 tools. `ping` is an MCP protocol method, not a tool, and answers
with an empty result (`{}`) on the handshake-era revisions; `2026-07-28` removed `ping`, so a stateless
`ping` gets `-32601`. Tools are invoked only through `tools/call`; sending a tool name as the
JSON-RPC method returns `-32601`.

Every tool publishes a full JSON Schema with per-argument descriptions, so an agent can discover how
to call it from `tools/list` alone. Prefer `pepperx_object_read_metadata` over `pepperx_object_read`
when you only need to know what an object is — it avoids pulling the payload into the context window.

---

## Arguments and results

### Argument names are camelCase

The published schemas declare camelCase (`dataBase64`, `labelsFilter`, `noOverwrite`) and arguments
are validated against them. An argument the schema does not declare is rejected before the tool runs,
with a tool error (`isError: true`) naming the argument (`... has unexpected property 'labelsFilter'`),
so the model can read the message and correct the call. This covers a typo, the
wrong casing, or a filter the tool does not support. A missing required argument, a value of the wrong
type, and a non-string tag value are rejected the same way. Either way the call fails loudly instead of
running with part of its input silently ignored.

### Filters are conjunctive

`labelsFilter: ["metric","cpu"]` matches objects carrying **both** labels, and `tagsFilter` requires
every listed pair to match. There is no "any of" — issue separate calls and merge if you need it.

### Paging

The enumerate, list, and search tools return one page at a time. When `EndOfResults` is `false`,
pass the returned `ContinuationToken` back as `continuationToken`, with the same filters, to fetch the
next page.

### Results are structured

Tool results carry the same JSON shapes the REST API returns, so
[`REST_API.md`](REST_API.md) documents the fields. `pepperx_object_read` additionally returns
`dataBase64` alongside the metadata.

---

## Limits

`Mcp.MaxInlineBytes` (8 MiB by default) caps what `pepperx_object_read` will return. Larger objects
return an error directing you to the REST API rather than base64-encoding tens of megabytes into a
JSON-RPC response — which would exhaust an agent's context window well before it exhausted the
server's memory.

Writes are bounded by the same limit, since the payload arrives base64-encoded in the request.

---

## Errors

Tool failures come back as MCP tool errors — a result with `isError: true` and a text explanation —
rather than JSON-RPC protocol errors:

```json
{
  "jsonrpc": "2.0",
  "id": 3,
  "result": {
    "content": [{ "type": "text", "text": "Object not found." }],
    "isError": true
  }
}
```

This is deliberate: an agent should see a failed tool call as something it can react to and retry
differently, not as a transport fault. Genuine protocol problems — an unknown method, a malformed
request, arguments that violate the schema — do return JSON-RPC errors.

---

## See also

- [`REST_API.md`](REST_API.md) — result shapes and the complete surface
- [`S3_API.md`](S3_API.md) · [`RESP_API.md`](RESP_API.md) · [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md)

# PepperX Caching

Each container in a Durable-mode PepperX controller has its own in-memory read cache. A read served from it
skips the extent file on disk, so hot objects come back from memory instead of storage. This document
explains what is cached, how to configure it, and how it stays correct across the controllers of a cluster.

The design history is in [`archive/CACHING_PLAN.md`](../archive/CACHING_PLAN.md). You do not need it to
use the cache.

## At a glance

- **Per container, per controller.** Every container has its own cache, with its own size limits and
  eviction policy, and each controller keeps its own copy in process memory.
- **On by default.** A new container caches with the LRU policy unless you create it with
  `"Cache": {"Enabled": false}`.
- **Strings only.** A plain object (a byte string, what REST, S3, and Redis `GET`/`SET` read and
  write) is cached. Structured values, such as hashes, lists, sets, sorted sets, streams, JSON, time
  series, vector sets, and the probabilistic types, bypass the cache. Their reads are queries against
  PostgreSQL member tables, not extent reads, so a cache would not save anything.
- **Never stale.** A cached hit is checked against the database before it is served, so a replace or
  delete on any controller is seen at once by every other controller.
- **Durable mode only.** A Memory-mode controller keeps every value in memory already and builds no cache.
  It accepts cache settings and stores them, but ignores them.

## How a read, write, and delete use the cache

| Operation | What happens |
|---|---|
| **Read** | PepperX looks up the object's current *active extent* in PostgreSQL, the same indexed lookup every read makes. If the cache holds that exact extent, the payload is served from memory with no read lease. Otherwise the read goes to storage, and a full read of an object within the size ceiling then adds it to the cache. |
| **Range read** | A range of a cached object is sliced from the cached payload. A range read that misses goes to storage and does not add the object. |
| **Metadata, exists** | Served from the cache with the same active-extent check. |
| **Write, replace** | Write-through: the object is stored and cached before the write is acknowledged. |
| **Delete** | The cache entry is removed first; then storage is tombstoned, drained, and destroyed as usual. |
| **Expiry** | An expired object is invisible whether or not it is cached; the sweeper removes it from storage. |

### Coherence across controllers

The cache never trusts itself. The active extent ID of `(container, key)` is the coherence token. A
controller may hold a cached copy of extent `A` while another controller replaces the object with extent `B`.
The next read on the first controller sees that the active extent is now `B`, treats its cached `A` as a
miss, evicts it, and reads `B` from storage. A deleted object has no active extent, so it is never
served from any controller's cache.

That lookup is the reason a hit is cheap but not free. It saves the payload read and the extent file
(and, for a value larger than `Cluster.LeaseFreeReadMaxBytes`, the read lease), and it keeps the
indexed metadata query. No cache-invalidation traffic passes between
controllers, so controllers can join and leave a cluster with nothing to configure.

## Settings

| Field | Type | Default for a new container | Meaning |
|---|---|---|---|
| `Enabled` | bool | `true` | Whether this container's strings are cached |
| `Policy` | string | `LRU` | `LRU` evicts the least recently used objects; `FIFO` evicts the oldest. Any other value is a `400` |
| `MaxObjects` | int | `1000` | Most objects resident at once, from 1 to `MaxObjectsCeiling` (10,000,000) |
| `MaxMemoryBytes` | long | `268435456` (256 MiB) | Memory cap for the cached payloads; `0` means no cap |
| `EvictCount` | int | `10` | How many objects to evict when the cache is full. A value above `MaxObjects` is lowered to it |
| `MaxCacheableObjectBytes` | long | `1048576` (1 MiB) | Objects larger than this are never cached; `0` means no ceiling |

The defaults in that column apply when a container is created with no `Cache` at all. A `Cache` object
that leaves a field out gets the field's empty value instead: `Enabled` `false`, `MaxMemoryBytes` `0`,
and the other defaults above. So `{"Cache": {"MaxObjects": 5000}}` creates a container with caching
off; name every field you care about, `Enabled` included.

A request is refused with `400` when a positive `MaxMemoryBytes` is smaller than
`MaxCacheableObjectBytes`, since no object could ever be admitted.

The limits apply on each controller separately. Two controllers with `MaxMemoryBytes` of 256 MiB can use up to
512 MiB together, 256 MiB each. Size the cache against each controller's memory, not the cluster's.

Settings are stored in the metadata database and also in the container's manifest, so a normal
rehydrate keeps them. A full `rehydrate --mode Rebuild` rebuilds the database from extent storage and
resets every container's cache to the enabled default.

## Configuring a container's cache

### When creating a container

```bash
curl -X PUT http://127.0.0.1:8000/v1.0/containers \
  -H 'Content-Type: application/json' \
  -d '{"Name": "sessions", "Cache": {"Enabled": true, "Policy": "LRU", "MaxObjects": 50000, "MaxMemoryBytes": 536870912, "EvictCount": 100, "MaxCacheableObjectBytes": 65536}}'
```

Leave `Cache` out to get the defaults. Pass `{"Enabled": false}` for a container whose objects are
read once, such as backups or large media, where caching would only push out objects that are read
again.

### Changing it later

```bash
curl -X PUT http://127.0.0.1:8000/v1.0/containers/sessions/cache \
  -H 'Content-Type: application/json' \
  -d '{"Enabled": true, "Policy": "FIFO", "MaxObjects": 10000, "MaxMemoryBytes": 0, "EvictCount": 50, "MaxCacheableObjectBytes": 1048576}'
```

The body replaces every setting, and a field it leaves out takes its empty value, as at creation:
`{"MaxObjects": 5}` alone turns the cache off. The change applies at once on the controller that receives it. Every read and write loads the container,
including its cache settings, from the database, so each other controller rebuilds its cache with the new
settings on its next read or write of that container. Rebuilding empties that controller's cache for the
container.

### From the dashboard

**Containers** → open a container → **Cache**. The panel shows the settings and this controller's hit rate,
cached-object count, and memory in use. A cap or ceiling of `0` means no limit. On a Memory-mode controller
the panel explains that there is no cache.

## Watching the cache

`GET /v1.0/containers/{container}/cache` returns the settings and the live statistics of the controller that
answered:

```json
{
  "Enabled": true,
  "Applicable": true,
  "Policy": "LRU",
  "MaxObjects": 1000,
  "MaxMemoryBytes": 268435456,
  "EvictCount": 10,
  "MaxCacheableObjectBytes": 1048576,
  "HitCount": 42,
  "MissCount": 8,
  "HitRate": 0.84,
  "CurrentCount": 37,
  "CurrentMemoryBytes": 5242880,
  "EvictionCount": 3
}
```

`Applicable` is `false` on a Memory-mode controller. Behind a load balancer, each request may be answered by
a different controller, so the numbers move between requests. Use these instead for the whole cluster:

- **Analytics:** the `CacheHits`, `CacheMisses`, and `CacheEvictions` gauges, per container and per
  controller ([ANALYTICS.md](ANALYTICS.md)).
- **Telemetry:** the `pepperx_object_cache_hits` and `pepperx_object_cache_misses` counters, and the
  cache hit ratio on the **PepperX - Services** Grafana dashboard ([TELEMETRY.md](TELEMETRY.md)).

## Tuning

- **Low hit rate and many evictions:** raise `MaxObjects` or `MaxMemoryBytes`, or lower
  `MaxCacheableObjectBytes` so that a few large objects stop crowding out many small ones.
- **High memory use:** set `MaxMemoryBytes`. With only `MaxObjects`, a container of large objects can
  use `MaxObjects × MaxCacheableObjectBytes` on every controller.
- **Read-once data:** turn the cache off for that container.
- **Scan-heavy reads:** `FIFO` keeps a long sequential scan from evicting the hot set any faster than
  `LRU` would, but neither policy can protect it completely. Read scans from a container with caching
  off if you can.
- **Do not add a second cache in front.** A cache in the load balancer (for example Switchboard's
  response cache) cannot see replaces and deletes made through other controllers or protocols, and would
  serve stale data. The PepperX cache stays coherent; an external one does not.

## See also

- [REST_API.md](REST_API.md#get-v10containerscontainercache): the cache endpoints
- [HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md): running several controllers behind a load balancer
- [MEMORY_MODE.md](MEMORY_MODE.md): Memory mode, which has no cache

# Controller configuration

| File | Used by |
|---|---|
| `node.json` | Every controller (the `node` service) of `compose.yaml`. All replicas mount the same file |
| `single.json` | The controller of `compose.single.yaml` |
| `memory.json` | The controller of `compose.memory.yaml` (Memory mode) |

Storage nodes have no file here: `compose.yaml` sets what they need in their environment
(`PEPPERX_STORAGE_NODE_*`). [docs/STORAGE.md](../../docs/STORAGE.md) lists every setting of a storage node.

`node.json` pins no `Cluster.NodeId`: each controller generates one at startup and registers it in the
database, so every replica started from the one file is a distinct cluster member. Three settings differ
from what a controller writes for itself when it starts with no settings file:

- `Storage.Distributed.Seeds` names the storage nodes, `storage-1` to `storage-6`. Add a name here when you add a storage
  node. The cluster key is not in the file: compose sets it from `PEPPERX_STORAGE_CLUSTER_KEY` in `.env`.
- `Database.Hostname` is `postgres`, the compose service name, rather than `localhost`.
- `Logging.FileLogging` is off. Container logs belong on stdout where `docker logs` and any log
  collector can see them; writing to a file inside a container hides them.

`single.json` is for one controller. Its `Seeds` is empty, so the controller keeps the data itself, on the volume at
`Storage.Distributed.InProcessStorageNode.Volumes`. Deletes are coordinated in the process
(`Cluster.DeleteCoordinationMode` is `Local`) and events are not shared through PostgreSQL
(`Notifications.ClusterFanout` is off). Set both as in `node.json` before you add a controller.

Settings that the compose files set through environment variables (telemetry, the cluster key, and the PROXY protocol
on RESP and MCP over TCP) override the file. See
[docs/OPERATIONS.md](../../docs/OPERATIONS.md#configuration) for the variables.

## Changing configuration

Edit the file and restart the controllers, one at a time so the cluster stays up:

```bash
cd docker
SB=http://127.0.0.1:9000 ./switchboard/rolling-restart.sh
```

The file is read once at startup. The dashboard's Settings page can edit a curated subset (log
level, checksum verification, delete-coordination mode, request-history options) and persist it here
via `PUT /v1.0/admin/settings`; its **Restart controller** button then exits the process so the container's
`restart: unless-stopped` policy brings it back up on the new file. For that write to succeed the
config file is bind-mounted read-write in `compose.yaml`, so saving settings modifies the
committed `config/node.json` in place. Every controller shares the file, so the change reaches the other
controllers on their next restart; restart them all (the rolling restart above) to apply it everywhere. Ports, hostnames, and database details are intentionally not
editable from the console: a wrong value would leave the controller unable to start after the restart.

## Object expiry and notifications

Two sections added in 0.1.3, both safe to leave at their defaults:

```json
"Expiry": {
  "SweeperEnabled": true,
  "SweepIntervalSeconds": 10,
  "SweepBatchSize": 500,
  "MaxBatchesPerPass": 20
},
"Notifications": {
  "Enabled": true,
  "ClusterFanout": true,
  "Channel": "pepperx_object_events",
  "SubscriberQueueSize": 1000,
  "MaxSubscriptionsPerConnection": 32,
  "PublishQueueSize": 10000
}
```

| Setting | Meaning |
|---|---|
| `Expiry.SweeperEnabled` | Run the background sweeper that deletes expired objects. Expired objects are invisible either way; turning it off only stops reclaiming their space |
| `Expiry.SweepIntervalSeconds` | Seconds between sweeps (1 to 3600) |
| `Expiry.SweepBatchSize` | Objects claimed per batch (1 to 10000) |
| `Expiry.MaxBatchesPerPass` | Batches per sweep before yielding until the next interval (1 to 1000) |
| `Notifications.Enabled` | Accept WebSocket `Subscribe` and publish object events |
| `Notifications.ClusterFanout` | Share events between controllers through PostgreSQL `LISTEN`/`NOTIFY`. Off: a subscriber sees only events from the controller it is connected to |
| `Notifications.Channel` | The PostgreSQL notification channel (letters, digits, underscore). Every controller of one cluster must use the same value |
| `Notifications.SubscriberQueueSize` | Events buffered per subscription before further events are dropped and an `Overflow` message reports how many (10 to 100000) |
| `Notifications.MaxSubscriptionsPerConnection` | Subscriptions one WebSocket connection may hold (1 to 1000) |
| `Notifications.PublishQueueSize` | Events buffered on a controller waiting to be sent to PostgreSQL (100 to 1000000) |

Environment overrides: `PEPPERX_EXPIRY_SWEEPER_ENABLED`, `PEPPERX_EXPIRY_SWEEP_INTERVAL_SECONDS`,
`PEPPERX_EXPIRY_SWEEP_BATCH_SIZE`, and `PEPPERX_NOTIFICATIONS_ENABLED`.

## Lua scripts

`Resp.Scripting` turns Lua scripts off or limits them. A controller uses the defaults when the block is absent, as it is in all three files:

```json
"Resp": {
  "Scripting": {
    "Enabled": true,
    "MaxDurationMs": 30000,
    "MaxMemoryBytes": 67108864,
    "MaxTotalMemoryBytes": 536870912,
    "MaxCacheBytes": 67108864,
    "FunctionDirectory": "",
    "AllowOnCommandInterface": false,
    "AllowOnMcp": false,
    "SharedPathEnabled": false
  }
}
```

Merge it into the `Resp` block of the file. `MaxTotalMemoryBytes` and `MaxCacheBytes` (which applies twice, to scripts and to
function libraries) come on top of the controller's other memory, so leave room for them in the container's memory limit.
`FunctionDirectory` is for Memory mode: mount a directory of `.lua` files and give its path inside the container. Every controller of a
cluster must have the same values.

[docs/RESP_API.md](../../docs/RESP_API.md#settings-and-limits) explains every setting and lists the environment variables
(`PEPPERX_RESP_SCRIPTING_*`), which override the file.

## What not to put here

These files are checked into the repository, so the credentials in them are public knowledge. For a real
deployment, keep your own settings file outside version control and mount that instead:

```yaml
volumes:
  - /etc/pepperx/production.json:/app/pepperx.json:ro
```

The database password, the S3 static keys, and the cluster key of the storage nodes (in `.env`) are the values worth
protecting. Everything else is topology.

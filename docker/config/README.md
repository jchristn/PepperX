# Node configuration

`node1.json` and `node2.json` are mounted read-only into the two nodes in `compose.yaml`. They are
identical except that neither pins a `Cluster.NodeId` — a node generates one at startup and registers
it in the database, so two nodes from the same file still appear as two distinct cluster members.

Both differ from the repository's root `pepperx.json` in two ways:

- `Database.Hostname` is `postgres`, the compose service name, rather than `localhost`.
- `Logging.FileLogging` is off. Container logs belong on stdout where `docker logs` and any log
  collector can see them; writing to a file inside a container just hides them.

## Changing configuration

Edit the file and restart that node:

```bash
docker compose restart node1
```

Settings are read once at startup. The dashboard's Settings page can edit a curated subset (log
level, checksum verification, delete-coordination mode, request-history options) and persist it here
via `PUT /v1.0/admin/settings`; its **Restart node** button then exits the process so the container's
`restart: unless-stopped` policy brings it back up on the new file. For that write to succeed the
config file is bind-mounted **read-write** in `compose.yaml` — saving settings therefore modifies the
committed `config/nodeN.json` in place. Ports, hostnames, and database details are intentionally not
editable from the console: a wrong value would leave the node unable to start after the restart.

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
| `Notifications.ClusterFanout` | Share events between nodes through PostgreSQL `LISTEN`/`NOTIFY`. Off: a subscriber sees only events from the node it is connected to |
| `Notifications.Channel` | The PostgreSQL notification channel (letters, digits, underscore). Every node of one cluster must use the same value |
| `Notifications.SubscriberQueueSize` | Events buffered per subscription before further events are dropped and an `Overflow` message reports how many (10 to 100000) |
| `Notifications.MaxSubscriptionsPerConnection` | Subscriptions one WebSocket connection may hold (1 to 1000) |
| `Notifications.PublishQueueSize` | Events buffered on a node waiting to be sent to PostgreSQL (100 to 1000000) |

Environment overrides: `PEPPERX_EXPIRY_SWEEPER_ENABLED`, `PEPPERX_EXPIRY_SWEEP_INTERVAL_SECONDS`,
`PEPPERX_EXPIRY_SWEEP_BATCH_SIZE`, and `PEPPERX_NOTIFICATIONS_ENABLED`.

## What not to put here

These files are checked into the repository, so the credentials in them are public knowledge. For a real
deployment, keep your own settings file outside version control and mount that instead:

```yaml
volumes:
  - /etc/pepperx/production.json:/app/pepperx.json:ro
```

The database password and the S3 static keys are the two values worth protecting. Everything else is
topology.

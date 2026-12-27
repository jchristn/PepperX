# Failover

Two PepperX nodes on one database, two Linux clients, and a floating address (HAProxy). A node is killed or paused while a client
holds a lock and writes, and another client asks for the same lock twice a second. Four protocols run at the same time, each
on a file of its own: NFSv3 with NLM, NFSv4.0, NFSv4.1, and SMB 3.1.1.

```bash
tests/files/run.sh failover
```

```bat
tests\files\run.bat failover
```

It needs a database that two nodes share, so there is no Memory mode. A run takes about 28 minutes. For a part of it:

```bash
tests/files/failover/run.sh --scenarios "kill long-pause" --protocols "4.1 smb"
```

`--lease`, `--grace`, and `--move-after` change the times; `run.sh --help` prints every option.

## Scenarios

| Scenario | What happens | What must be true |
|---|---|---|
| `coherence` | No node goes. An NFSv4 client of one node reads a file under a delegation, and a client of the other node changes it over SMB and over REST. Then an SMB client keeps a file open under a lease, and the NFS client changes it | Every open after a change reads what the change wrote, though the mounts keep attributes for ten minutes; the readers did have delegations and leases |
| `kill` | `docker kill` of the node. The floating address leads its client to the other node once grace has begun | The holder reclaims its lock and goes on writing; the competitor never gets the lock before the holder unlocks it |
| `client-died` | The node is killed and the holder loses its network | The competitor is refused until grace ends, then gets the lock |
| `short-pause` | `docker pause` for longer than the lease, resumed inside grace. The client keeps its address | As `kill`, with the node that came back; that node serves again |
| `long-pause` | `docker pause` until the competitor has the lock, then resumed | The holder is told that its lock is gone and writes nothing under it; the node serves again |

After every scenario each record the holder had committed (`fsync`) must be in the object, and every write that was not
committed before the failure must have been sent again or have been reported as an error. Every refusal must say that the
file is locked (`EAGAIN` or `EACCES`): another error grants no lock, but a program cannot tell what it means.

`expected-failures.txt` lists what cannot pass yet, with the reason. A listed check that passes fails the run.

## Results

Measured with the defaults, a lease of 90 seconds and a grace period of 90 seconds, on one machine. Seconds count from the kill
or the pause.

| | NFSv3 | NFSv4.0 | NFSv4.1 | SMB |
|---|---|---|---|---|
| `kill`: the holder goes on after | 145 to 153 | 145 to 153 | 145 to 153 | it gets an error (`EAGAIN` or `EHOSTDOWN`) |
| `kill`: the competitor gets the lock | after the unlock | after the unlock | after the unlock | 79 to 80, when the lease has lapsed |
| `client-died`: the competitor gets the lock | 165 to 172 | 176 to 183 | 176 to 183 | 71 to 79 |
| `short-pause` (88 to 94 long): the holder goes on, after the resume | 1 to 2 | 1 to 2 | 1 to 2 | it gets an error (`EAGAIN`) |
| `short-pause`: the competitor gets the lock | after the unlock | after the unlock | after the unlock | 70 |
| `long-pause` (180 to 206 long): the competitor gets the lock | 169 to 197 | 180 to 209 | 179 to 209 | 77 to 81 |
| `long-pause`: the holder's next call, after the resume | succeeds | `EIO` after 1 | `EIO` after 1 | an error after less than 1, or before the resume when the pause is longer than the client's 180 |
| `long-pause`: the node serves a new mount and lock, after the resume | 2 | 2 to 3 | 3 to 4 | 3 to 5 |

The ranges span two or three runs. Grace began 79 to 85 seconds after the kill. The competitors get their locks a few seconds after grace
ends because the Linux client waits up to 15 seconds between tries while a server is in grace. The holder's long wait after
a kill is the floating address: it leads NFS to the other node after 125 seconds, when grace has begun in every case.

### Can two clients hold one lock?

- **NFSv4.0 and NFSv4.1: no** in any scenario, provided clients move between the start and the end of grace
  ([docs/NFS.md](../../../docs/NFS.md#several-nodes-and-failover)).
- **SMB: no.** The first client's open is gone, and it is told so at its next request. It has to open the file again.
- **NFSv3: not after a kill or a short pause, yes after a long one.** A node tells the client to reclaim when half of the grace period
  is over (NSM, `SM_NOTIFY`), and it takes its lock back. When its server cannot be reached until another client has the lock, Linux logs
  `lockd: failed to reclaim lock` and tells no program, and NFSv3 writes carry no lock the node could check.

## Files

| File | What it is |
|---|---|
| `run.sh`, `run.bat` | Start the cluster of `../compose.yaml`, run the driver, remove everything |
| `driver.py` | The scenarios and checks. It controls the containers through the Docker socket |
| `locker.py` | The lock holder and the competitor. Each writes one JSON line per call, with its times |
| `haproxy.cfg` | The floating address: NFS moves late, SMB at once |
| `haproxy-pinned.cfg` | An address that stays with its node, for the pauses |
| `Dockerfile`, `client.sh`, `Dockerfile.driver` | The client and the driver |
| `expected-failures.txt` | Checks that fail, with reasons |

The results directory gets `summary.txt` with the timings, `checks.txt`, and a directory for each scenario with the event logs
of the clients and the logs of the nodes.

The clients mount from inside privileged containers, so their NFS and SMB state lives in the kernel of the Docker host. The
driver unmounts them before it removes them, also when it is interrupted. Do not remove a client container by hand while a
node is down: a mount left behind makes `sync` hang for every container of the machine.

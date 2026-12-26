# Storage layout walkthroughs

Checks [docs/MULTIPROTOCOL_STORAGE_LAYOUT.md](../../../docs/MULTIPROTOCOL_STORAGE_LAYOUT.md) against a running node: it performs the
document's walkthroughs over the real protocols, prints the rows, pieces, manifest records, and shard files they leave, and checks
every fact the document states about them. The tables in the document come from its output.

| File | What it is |
|---|---|
| `run.sh`, `run.bat` | Builds the image and runs the walkthroughs in a container against a node that runs already |
| `Dockerfile` | Python with clients for SMB, WebSockets, and PostgreSQL |
| `observe.py` | The walkthroughs. Each has a name, in brackets after its title in the output |
| `clients.py`, `nfs3.py` | The clients. The NFS client is a small one of its own, because the Linux client decides by itself when it sends `COMMIT` |

```bash
export PX_DB="host=host.docker.internal port=5432 dbname=pepperx user=pepperx password=..."
tests/files/storage-layout/run.sh --volume /data/volume1 --volume /data/volume2 --volume /data/volume3
```

```bat
set PX_DB=host=host.docker.internal port=5432 dbname=pepperx user=pepperx password=...
tests\files\storage-layout\run.bat --volume D:\volume1
```

- **The node** needs NFS, SMB, and REST and S3 without credentials. Use a node for tests: the script reads its database directly.
- **Default settings** are assumed, above all `Files.WriteBackMaxAgeMs` (5 seconds): a walkthrough counts pieces before the compactor
  gets to them. On a very busy machine a count can therefore be off; run that walkthrough again with `--only NAME`.
- **`--volume`** names a folder of a storage node (`Storage` volumes on this machine), mounted read only. Without it the rows are
  checked and the files are not.
- **Three storage nodes** are needed for the erasure coding walkthrough, which is left out otherwise.
- **Memory mode**: `run.sh --memory`. There are no rows or files, so only what clients read back is checked.
- The script makes its own containers, exports, shares, accounts, and a protection policy, and removes them.

The transcript goes to `./layout-results/walkthroughs.txt`. The exit code is 0 when every fact held.

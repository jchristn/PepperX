# Windows and macOS checks by hand

Before a release, someone runs these checks with a real Windows 11 24H2 and a real macOS, and fills in the tables at the end.
The harnesses in this directory cover Linux only. Allow about an hour and a half for both.

A check passes when what is described happens, with no error shown and no hang of more than 30 seconds. Write down the
message and the error code of anything else.

## Prepare the node

Use a machine the clients reach over the network, not the client itself. Windows and the Finder only connect to port 445,
which must be free: turn off file sharing on a Mac or Windows host. The commands need `bash` and `curl`.

1. Start PostgreSQL and a Durable node, from the root of the checkout. This node serves REST without credentials, so keep it on
   a network you trust.

   ```bash
   docker build -f docker/server/Dockerfile -t px-manual-server:local .
   docker network create px-manual
   docker run -d --name px-manual-db --network px-manual -e POSTGRES_USER=pepperx -e POSTGRES_PASSWORD=pepperx \
     -e POSTGRES_DB=pepperx postgres:17
   docker run -d --name px-manual --network px-manual -p 8000:8000 -p 8001:8001 -p 445:445 -p 2049:2049 \
     -e PEPPERX_DB_HOSTNAME=px-manual-db -e PEPPERX_DB_USERNAME=pepperx -e PEPPERX_DB_PASSWORD=pepperx \
     -e PEPPERX_DB_DATABASE=pepperx -e PEPPERX_NFS_ENABLED=true -e PEPPERX_SMB_ENABLED=true px-manual-server:local
   ```

2. Make a container whose names ignore case (what Windows and the Finder expect), an account, a share, and an export. Set
   `CLIENTS` to the clients' network.

   ```bash
   PX=http://localhost:8000; CLIENTS=192.168.1.0/24
   curl -X PUT $PX/v1.0/containers -H 'Content-Type: application/json' -d '{"Name":"manual","NameCase":"Insensitive"}'
   curl -X PUT $PX/v1.0/containers -H 'Content-Type: application/json' -d '{"Name":"manual-nfs"}'
   read -rs -p 'Password for alice (12 characters or more): ' PW
   curl -X POST $PX/v1.0/admin/smb/accounts -H 'Content-Type: application/json' -d @- <<< '{"Name":"alice","Uid":1000,"Gid":1000,"Password":"'"$PW"'"}'
   curl -X POST $PX/v1.0/admin/smb/shares -H 'Content-Type: application/json' \
     -d '{"Name":"manual","ContainerName":"manual","ClientNetworks":["'$CLIENTS'"],"Accounts":["alice"]}'
   curl -X POST $PX/v1.0/admin/nfs/exports -H 'Content-Type: application/json' \
     -d '{"Name":"manual-nfs","ContainerName":"manual-nfs","ClientNetworks":["'$CLIENTS'"],"Squash":"All","AnonymousUid":0,"AnonymousGid":0}'
   ```

   The export makes every client act as uid 0 (`Squash` `All`), because the root folder of a new container belongs to uid 0
   and a Mac's users have uids of their own.

3. Have ready: a folder of 1,000 small files, one file larger than 4 GiB, and a Word or Excel document. `SERVER` below is
   the host name or address of the node.

To check failover by hand as well, use two nodes; [docs/NFS.md](../../docs/NFS.md) and [docs/SMB.md](../../docs/SMB.md) say
what to expect.

## Windows 11 24H2, default settings

Do not change the security settings of Windows first: 24H2 requires signing and refuses guests, and W1 checks exactly that. Note
the build (`winver`) in the table.

| ID | Do | Expect |
|---|---|---|
| W1 | Explorer, address `\\SERVER\manual`; sign in as `alice` | The share opens. `Get-SmbConnection \| fl ServerName,Dialect,Encrypted,Signed` in an elevated PowerShell says 3.1.1, encrypted |
| W2 | `net use P: \\SERVER\manual /user:alice /persistent:yes`, type the password, sign out and in again | Drive P: is there and opens |
| W3 | Sign in with a wrong password | Refused as a wrong user name or password, without a hang |
| W4 | Copy the 1,000 files to P: with Explorer, then back to another folder; compare with `robocopy P:\files C:\copy /L /E /NJH` | No difference is listed |
| W5 | Copy the file larger than 4 GiB to P: and back; `Get-FileHash` on both | The hashes are the same |
| W6 | Rename a file, rename a folder with files in it, change only the case of a name, move a file between folders | Each works, and the view shows it without F5 |
| W7 | Create `a.txt`, then try to create `A.TXT` beside it | Windows says the name exists |
| W8 | Create a new text file, edit it in Notepad, save, close, open again | The text is there |
| W9 | Open the document in Word or Excel, edit, save, save again, close | It saves; no `~$` or `.tmp` file is left |
| W10 | Open the document on Windows, then on a second computer | The second is told that it is in use and by whom, or opens it read-only |
| W11 | Properties of a file: set Read-only, then clear it; look at the dates after a copy | The attribute stays; the modification date is that of the source |
| W12 | Delete a file and a folder with files in it | They go. Windows deletes files of a network drive for good |
| W13 | Keep the folder open in Explorer and add an object: `curl -X PUT "$PX/v1.0/containers/manual/object?key=new.txt" --data-binary hello` | `new.txt` appears within a few seconds without F5 |
| W14 | Put Windows to sleep for 5 minutes with P: open, wake it | P: works, if need be after one retry |
| W15 | `docker restart px-manual` while a large file is copied to P: | Explorer offers to retry, and the retry completes, or the copy goes on. Hashes agree |
| W16 | Properties of P: | A size and free space are shown, or none: note which |
| W17 | Optional, Windows Pro or Enterprise with "Client for NFS" (NFSv3 only): needs ports 111, 20048, and 32803 of the node published too. `mount -o anon \\SERVER\manual-nfs N:` | N: opens, and a copied file reads back the same |
| W18 | Change a file on P:, after `curl -X POST "$PX/v1.0/containers/manual/snapshots" -H 'Content-Type: application/json' -d '{"Name":"before"}'`. In Explorer open Properties, Previous Versions; open the version, then Restore | The version of the snapshot's time is listed and opens with the old content; Restore puts it back |
| W19 | Optional, on a PC in a domain (Active Directory or Samba AD), with Warden set up as [WARDEN_SMB.md](../../docs/WARDEN_SMB.md#kerberos) says: `net use Z: \\WARDEN\CONTAINER` without a user name | Z: opens without asking for a password; `klist` lists a `cifs/WARDEN` ticket |

## macOS

Note the version (`sw_vers`) in the table.

| ID | Do | Expect |
|---|---|---|
| M1 | Finder, Go, Connect to Server, `smb://SERVER/manual`; sign in as `alice` | The share opens. `smbutil statshares -m /Volumes/manual` says SMB_3.1.1 (or 3.0.2) and that signing or encryption is on |
| M2 | Copy the 1,000 files to the share in the Finder and back; `diff -r` the two folders | No difference, apart from `._` and `.DS_Store` files |
| M3 | Copy the file larger than 4 GiB to the share and back; `shasum -a 256` both | The sums are the same |
| M4 | Rename a file and a folder with files in it, change only the case of a name, move a file between folders | Each works |
| M5 | Give a file a tag and a comment in the Finder, eject the share, connect again | The tag and the comment are there (macOS keeps them in a `._` file) |
| M6 | Edit and save a document in TextEdit and in Preview (rotate a picture) | It saves, and opens again with the change |
| M7 | Keep the folder open in the Finder and add an object over REST, as in W13 | It appears, if need be after opening the folder again: note which |
| M8 | Delete a file and a folder | They go |
| M9 | Sleep for 5 minutes with the share open, wake | The share works or the Finder offers to connect again |
| M10 | `sudo mkdir -p /private/tmp/nfs4 && sudo mount -t nfs -o vers=4,resvport SERVER:/manual-nfs /private/tmp/nfs4`; copy the 1,000 files there and back, `diff -r` | It mounts (NFSv4.0), and there is no difference |
| M11 | In that mount: `git clone` a repository of a few thousand files, `git status`, `git fsck` | Clean |
| M12 | Optional, needs ports 111, 20048, and 32803 of the node published too: the same with `vers=3` | The same |
| M13 | Over NFS and over SMB: names with accents (`café.txt`, `Über`) made on macOS, then listed on Windows and over REST | The same names everywhere, once each |

## Clean up

```bash
docker rm -f px-manual px-manual-db; docker network rm px-manual
```

## Results

Add rows, do not replace them. Result: pass, fail, or skipped with the reason. The plan wants the table of a release in
`docs/FILES.md`, once that document exists, with the date.

| Date | By | PepperX commit | Client and build | Checks | Result | Notes |
|---|---|---|---|---|---|---|
| | | | Windows 11 24H2, build | W1 to W17 | not run | |
| | | | macOS, version | M1 to M13 | not run | |

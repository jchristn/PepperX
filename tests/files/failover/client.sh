#!/bin/sh
# Starts what NFSv3 locks need on a client (rpcbind and statd), then waits for docker exec.
rpcbind -w 2>/dev/null || rpcbind
rpc.statd 2>/dev/null
exec sleep infinity

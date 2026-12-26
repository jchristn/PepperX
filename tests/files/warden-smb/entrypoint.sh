#!/bin/sh
# Copies the read-only sources, builds the test runner, starts a Kerberos KDC, and runs the WardenSmbClients suite, which starts Warden and calls
# run-inside.sh. Results go to /results.
set -eu
mkdir -p /work /results
cd /repo && tar --exclude='*/bin' --exclude='*/obj' -cf - src sdk/csharp | tar -C /work -xf -
cd /work/src
dotnet build Test.Automated -c Release -v q -nologo
export PX_WARDEN_SMB_CLIENTS_KDC=/run/px-kdc
/opt/pxwsmb/start-kdc.sh "${PX_WARDEN_SMB_CLIENTS_KDC}"
export PX_WARDEN_SMB_CLIENTS_SCRIPT=/opt/pxwsmb/run-inside.sh
export PX_WARDEN_SMB_CLIENTS_DIR=/results
exec dotnet run --project Test.Automated -c Release --no-build -- --suite WardenSmbClients --results /results/suite.json

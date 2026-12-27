#!/bin/sh
# Copies the read-only sources, builds the test runner, starts a Kerberos KDC, and runs the WardenNfsKernel suite, which starts
# Warden and calls run-inside.sh. Results go to /results.
set -eu
mkdir -p /work /results
cd /repo && tar --exclude='*/bin' --exclude='*/obj' -cf - src sdk/csharp | tar -C /work -xf -
cd /work/src
dotnet build Test.Automated -c Release -v q -nologo
export PX_WARDEN_NFS_KERNEL_KDC=/run/px-kdc
/opt/pxwnfs/start-kdc.sh "${PX_WARDEN_NFS_KERNEL_KDC}"
export PX_WARDEN_NFS_KERNEL_SCRIPT=/opt/pxwnfs/run-inside.sh
export PX_WARDEN_NFS_KERNEL_DIR=/results
exec dotnet run --project Test.Automated -c Release --no-build -- --suite WardenNfsKernel --results /results/suite.json

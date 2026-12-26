namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenNFS.Client;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Test.Shared.FileProtocols;
    using Test.Shared.Suites;
    using Touchstone.Core;

    /// <summary>
    /// How long open, lock, unlock, and close take through Warden (FP9.8, FP10.6), one call at a time, in front of a node on
    /// PostgreSQL. Runs only when <c>PEPPERX_BENCH</c> is set; <c>PEPPERX_BENCH_STATE_CALLS</c> sets the number of rounds
    /// (default 300). The NFS case needs RPC-with-TLS, so it runs on Linux.
    /// </summary>
    public static class WardenStateBenchSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "WardenStateBench";

        #endregion

        #region Private-Members

        private const int _DefaultRounds = 300;
        private const int _WarmUp = 20;
        private const string _Key = "ledger.txt";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Warden open, lock, and close latency (FP9.8, FP10.6)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(SuiteId, "Smb", "SMB open, lock, unlock, close", SmbAsync, null, Skip()),
                    new TestCaseDescriptor(SuiteId, "Nfs", "NFSv4.0 open, lock, unlock, close, and NLM lock and unlock", NfsAsync, null, Skip() ?? WardenNfsFixture.TlsSkip)
                });
        }

        #endregion

        #region Private-Methods

        private static string? Skip()
        {
            if (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("PEPPERX_BENCH"))) return "Set PEPPERX_BENCH to measure";
            return PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
        }

        private static async Task SmbAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct, o => o.NodeTarget = TestTargetEnum.Durable).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant tenant = await h.TenantAsync("bench", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@bench.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", _Key, "0123456789", ct).ConfigureAwait(false);
                await f.SmbAsync(tenant.Id, true, true, false, SmbEncryptionEnum.Off, ct).ConfigureAwait(false);
                await using (SmbTestClient client = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false))
                {
                    Smb2LockElement[] take = new[] { new Smb2LockElement { Offset = 0, Length = 5, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } };
                    Smb2LockElement[] release = new[] { new Smb2LockElement { Offset = 0, Length = 5, Flags = Smb2LockFlags.Unlock } };
                    Samples open = new Samples("SMB open"), locked = new Samples("SMB lock"), unlocked = new Samples("SMB unlock"), closed = new Samples("SMB close");
                    for (int i = -_WarmUp; i < Rounds(); i++)
                    {
                        OpenCifsClientOpenHandle handle = await open.TimeAsync(i, () => client.OpenAsync(_Key, SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct)).ConfigureAwait(false);
                        await locked.TimeAsync(i, async () => { await client.Connection.LockAsync(handle, take, ct).ConfigureAwait(false); return true; }).ConfigureAwait(false);
                        await unlocked.TimeAsync(i, async () => { await client.Connection.LockAsync(handle, release, ct).ConfigureAwait(false); return true; }).ConfigureAwait(false);
                        await closed.TimeAsync(i, async () => { await client.Connection.CloseAsync(handle, false, ct).ConfigureAwait(false); return true; }).ConfigureAwait(false);
                    }

                    foreach (Samples samples in new[] { open, locked, unlocked, closed }) samples.Emit();
                }
            }
        }

        private static async Task NfsAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct, o => o.NodeTarget = TestTargetEnum.Durable).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant tenant = await h.TenantAsync("bench", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@bench.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                WardenRestReply created = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", WardenHarness.Headers(admin), "{\"Name\":\"open\"}", ct).ConfigureAwait(false);
                Check.Equal(201, created.Status, "create: " + created);
                WardenRestReply written = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/open/object?key=" + _Key, WardenHarness.Headers(admin), new StringContent("0123456789", Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                Check.True(written.Status < 300, "write: " + written);
                await f.NfsAsync(tenant.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                X509Certificate2 certificate = (await f.RegisterAsync(admin.Credential, "bench", ct).ConfigureAwait(false)).Key;

                await using (NfsTestMount mount = await f.MountAsync("/open", certificate, ct).ConfigureAwait(false))
                await using (NfsLockClient locks = await f.LockClientAsync(certificate, ct).ConfigureAwait(false))
                {
                    byte[] handle = (await mount.HandleAsync(_Key, ct).ConfigureAwait(false)).Handle!;
                    Samples taken = new Samples("NLM lock"), freed = new Samples("NLM unlock");
                    for (int i = -_WarmUp; i < Rounds(); i++)
                    {
                        Check.Equal(OpenNfsNlmV4Status.Granted, await taken.TimeAsync(i, () => locks.LockAsync(handle, "bench", 7, 0, 5, true, false, ct)).ConfigureAwait(false), "NLM lock");
                        Check.Equal(OpenNfsNlmV4Status.Granted, await freed.TimeAsync(i, () => locks.UnlockAsync(handle, "bench", 7, 0, 5, ct)).ConfigureAwait(false), "NLM unlock");
                    }

                    taken.Emit();
                    freed.Emit();
                    await V40Async(mount.Client, ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task V40Async(OpenNfsClient client, CancellationToken ct)
        {
            OpenNfsV40SetClientIdResult id = await client.Sessions.SetClientIdV40Async("pepperx-bench", RandomNumberGenerator.GetBytes(8), ct).ConfigureAwait(false);
            Check.True(id.IsSuccess, "SETCLIENTID " + id.Status);
            Check.True((await client.Sessions.ConfirmClientIdV40Async(id.ClientId, id.ConfirmationVerifier.ToArray(), ct).ConfigureAwait(false)).IsSuccess, "SETCLIENTID_CONFIRM");
            byte[] root = (await client.Directories.GetRootV40Async(ct).ConfigureAwait(false)).ObjectFileHandle.ToArray();
            byte[] folder = (await client.Directories.LookupV40Async(root, "open", ct).ConfigureAwait(false)).ObjectFileHandle.ToArray();
            byte[] file = (await client.Directories.LookupV40Async(folder, _Key, ct).ConfigureAwait(false)).ObjectFileHandle.ToArray();
            Samples open = new Samples("NFSv4.0 open"), locked = new Samples("NFSv4.0 lock"), unlocked = new Samples("NFSv4.0 unlock"), closed = new Samples("NFSv4.0 close");
            uint sequence = 1;
            for (int i = -_WarmUp; i < Rounds(); i++)
            {
                uint openSequence = sequence++;
                OpenNfsV40OpenResult opened = await open.TimeAsync(i, () => client.Files.OpenExistingV40Async(folder, id.ClientId, "bench-open", _Key, OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, openSequence, ct)).ConfigureAwait(false);
                Check.True(opened.IsSuccess, "OPEN " + opened.Status);
                OpenNfsV40StateId state = opened.StateId!;
                if (opened.RequiresConfirmation) state = (await client.Files.ConfirmOpenV40Async(file, state, sequence++, ct).ConfigureAwait(false)).StateId!;
                uint lockSequence = sequence++;
                string owner = "bench-lock-" + i.ToString(CultureInfo.InvariantCulture);
                OpenNfsV40LockResult taken = await locked.TimeAsync(i, () => client.Locks.LockFromOpenV40Async(file, state, lockSequence, id.ClientId, owner, 1, OpenNfsV40LockType.Write, 0, 5, false, ct)).ConfigureAwait(false);
                Check.True(taken.IsSuccess, "LOCK " + taken.Status);
                OpenNfsV40LockResult freed = await unlocked.TimeAsync(i, () => client.Locks.UnlockV40Async(file, taken.StateId!, 2, OpenNfsV40LockType.Write, 0, 5, ct)).ConfigureAwait(false);
                Check.True(freed.IsSuccess, "LOCKU " + freed.Status);
                uint closeSequence = sequence++;
                OpenNfsV40StateIdResult done = await closed.TimeAsync(i, () => client.Files.CloseV40Async(file, state, closeSequence, ct)).ConfigureAwait(false);
                Check.True(done.IsSuccess, "CLOSE " + done.Status);
            }

            foreach (Samples samples in new[] { open, locked, unlocked, closed }) samples.Emit();
        }

        private static int Rounds()
        {
            string? value = Environment.GetEnvironmentVariable("PEPPERX_BENCH_STATE_CALLS");
            return Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rounds) && rounds > 0 ? rounds : _DefaultRounds;
        }

        #endregion

        #region Private-Types

        private sealed class Samples
        {
            private readonly string _Name;
            private readonly List<double> _Milliseconds = new List<double>();

            internal Samples(string name)
            {
                _Name = name;
            }

            internal async Task<T> TimeAsync<T>(int round, Func<Task<T>> call)
            {
                long started = Stopwatch.GetTimestamp();
                T result = await call().ConfigureAwait(false);
                if (round >= 0) _Milliseconds.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                return result;
            }

            internal void Emit()
            {
                ObjectLatencyBenchSuite.Emit(_Name + ", " + _Milliseconds.Count.ToString(CultureInfo.InvariantCulture) + " calls: p50 " + ObjectLatencyBenchSuite.Percentile(_Milliseconds, 50).ToString("F2", CultureInfo.InvariantCulture)
                    + " ms, p95 " + ObjectLatencyBenchSuite.Percentile(_Milliseconds, 95).ToString("F2", CultureInfo.InvariantCulture) + " ms, p99 " + ObjectLatencyBenchSuite.Percentile(_Milliseconds, 99).ToString("F2", CultureInfo.InvariantCulture) + " ms");
            }
        }

        #endregion
    }
}

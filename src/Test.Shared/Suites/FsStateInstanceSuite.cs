namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using OpenNFS.Server;
    using OpenNFS.Server.State;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// File protocol state of servers outside the cluster (archive/FILE_PROTOCOLS_PLAN.md FP9.8, FP10.6): registration, tokens, and
    /// fencing over REST; order of late requests; restart and grace; and locks and share modes between NFS and SMB, whichever
    /// server holds them.
    /// </summary>
    public static class FsStateInstanceSuite
    {
        #region Private-Members

        private const string _SuiteId = "FsStateInstances";
        private const string _Json = "application/json";
        private const string _TokenHeader = "x-pepperx-state-token";
        private const uint _ReadData = 0x1;
        private const uint _WriteData = 0x2;
        private const uint _ShareAll = 0x7;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(_SuiteId, "File protocol state of servers outside the cluster (FP9.8, FP10.6)", new List<TestCaseDescriptor>
            {
                Case("Register", "Registration checks the secret, and only the newest token works", RegisterAsync),
                Case("Names", "An instance names only itself, its own clients, and Warden identities", NamesAsync),
                Case("NfsLocks", "NFS locks of two instances conflict, and one cannot release the other's", NfsLocksAsync),
                Case("LateRequests", "A request that arrives late changes nothing", LateRequestsAsync),
                Case("Restart", "A restarted NFS instance's locks wait for their client in the grace period", RestartAsync),
                Case("RestartNlm", "Locks of NFSv3 clients, which have no client record, are held for reclaim after a restart too, and go with their instance", RestartNlmAsync),
                Case("SmbShare", "SMB opens of two instances obey share modes, and a restart releases them", SmbShareAsync),
                Case("LocksAcross", "An NFS lock and an SMB lock on the same bytes are never both held", LocksAcrossAsync),
                Case("ShareAcross", "Share modes hold between NFS and SMB", ShareAcrossAsync),
                Case("RaceAcross", "NFS and SMB ask for the same bytes at once: one wins", RaceAcrossAsync),
                Case("ContainerRoutes", "The container's state routes cannot touch what an instance holds", ContainerRoutesAsync),
                new TestCaseDescriptor(_SuiteId, "Lease", "An instance that stops renewing is fenced and stops conflicting", LeaseAsync,
                    skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable")
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<FsApiClient, RestTestServer, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_SuiteId, id, name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                FsApiClient fs = await FsApiClient.CreateAsync(server.Client, null, ct).ConfigureAwait(false);
                await body(fs, server, ct).ConfigureAwait(false);
            });
        }

        private static string NewId()
        {
            return "warden-" + Guid.NewGuid().ToString("N");
        }

        private static string NewSecret()
        {
            return Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        }

        private static async Task<FsApiReply> CallAsync(FsApiClient fs, HttpMethod method, string path, object? body, string? stateToken, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, "/v1.0/fs/state/instances/" + path))
            {
                if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, _Json);
                if (stateToken != null) request.Headers.Add(_TokenHeader, stateToken);
                using (HttpResponseMessage response = await fs.Http.SendAsync(request, ct).ConfigureAwait(false)) return await FsApiReply.FromAsync(response, ct).ConfigureAwait(false);
            }
        }

        private static async Task<FsApiReply> RegisterAsync(FsApiClient fs, string id, string protocol, string secret, CancellationToken ct)
        {
            return (await CallAsync(fs, HttpMethod.Put, id, new { Protocol = protocol, Secret = secret, LeaseSeconds = 120 }, null, ct).ConfigureAwait(false)).Expect(200, "register " + protocol);
        }

        private static async Task RemoveAsync(FsApiClient fs, string id, string protocol, string token, CancellationToken ct)
        {
            (await CallAsync(fs, HttpMethod.Delete, id + "?protocol=" + protocol, null, token, ct).ConfigureAwait(false)).Expect(204, "remove");
        }

        private static async Task<FsApiReply> NfsAsync(FsApiClient fs, string id, string token, Dictionary<string, object?> body, CancellationToken ct)
        {
            return (await CallAsync(fs, HttpMethod.Post, id + "/nfs", body, token, ct).ConfigureAwait(false)).Expect(200, "nfs " + body["Operation"]);
        }

        private static async Task<FsApiReply> SmbAsync(FsApiClient fs, string id, string token, Dictionary<string, object?> body, CancellationToken ct)
        {
            return (await CallAsync(fs, HttpMethod.Post, id + "/smb", body, token, ct).ConfigureAwait(false)).Expect(200, "smb " + body["Operation"]);
        }

        private static Dictionary<string, object?> LockBody(string operation, FsApiClient fs, string id, long objectId, string who, long sequence, ulong offset, ulong length, bool exclusive, string? reclaimKey = null)
        {
            return new Dictionary<string, object?>
            {
                ["Operation"] = operation,
                ["Container"] = fs.Container,
                ["ObjectId"] = objectId,
                ["ClientId"] = id + "|" + who,
                ["Identity"] = "warden:t1:" + who,
                ["LockOwner"] = new { Caller = who, ProcessId = 1, Handle = Convert.ToHexString(Encoding.UTF8.GetBytes(who)) },
                ["Ranges"] = new object[] { new { Offset = offset, Length = length, Exclusive = exclusive } },
                ["ReclaimKey"] = reclaimKey,
                ["Sequence"] = sequence
            };
        }

        private static Dictionary<string, object?> ClientBody(string id, string who)
        {
            return new Dictionary<string, object?> { ["Operation"] = "SetClient", ["ClientId"] = id + "|" + who, ["Identity"] = "warden:t1:" + who, ["ClientProtocol"] = "nfs4", ["ExpiresInMs"] = 600000 };
        }

        private static Dictionary<string, object?> OpenBody(FsApiClient fs, string id, long objectId, string who, long sequence, int access, int deny)
        {
            return new Dictionary<string, object?>
            {
                ["Operation"] = "AddOpen",
                ["Container"] = fs.Container,
                ["ObjectId"] = objectId,
                ["ClientId"] = id + "|" + who,
                ["OpenId"] = id + "|open-" + who,
                ["OpenOwner"] = who,
                ["Access"] = access,
                ["Deny"] = deny,
                ["Sequence"] = sequence
            };
        }

        private static object SmbOpenOf(string id, string name, uint access, uint share)
        {
            return new { OpenId = id + "|" + name, DesiredAccess = access, ShareAccess = share, ClientGuid = Guid.NewGuid().ToString("N") };
        }

        private static async Task<FsApiReply> ReplaceAsync(FsApiClient fs, string id, string token, long objectId, long sequence, object[] opens, object[] locks, CancellationToken ct, long? version = null)
        {
            long at = version ?? (await SmbAsync(fs, id, token, new Dictionary<string, object?> { ["Operation"] = "Read", ["Container"] = fs.Container, ["ObjectId"] = objectId }, ct).ConfigureAwait(false)).Long("Version");
            return await SmbAsync(fs, id, token, new Dictionary<string, object?>
            {
                ["Operation"] = "Replace",
                ["Container"] = fs.Container,
                ["ObjectId"] = objectId,
                ["Version"] = at,
                ["Sequence"] = sequence,
                ["Opens"] = opens,
                ["Locks"] = locks
            }, ct).ConfigureAwait(false);
        }

        private static string Outcome(FsApiReply reply)
        {
            return reply.Str("Outcome") ?? "Done";
        }

        private static async Task RegisterAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string id = NewId();
            string secret = NewSecret();
            FsApiReply first = await RegisterAsync(fs, id, "Nfs", secret, ct).ConfigureAwait(false);
            string token = first.Str("Token")!;
            Check.Equal(120L, first.Long("LeaseSeconds"), "lease");
            Check.False(first.Json.GetProperty("Restarted").GetBoolean(), "a new instance");
            (await CallAsync(fs, HttpMethod.Post, id + "/renew?protocol=Nfs", null, token, ct).ConfigureAwait(false)).Expect(200, "renew");
            (await CallAsync(fs, HttpMethod.Post, id + "/renew?protocol=Smb", null, token, ct).ConfigureAwait(false)).ExpectError(412, "PreconditionFailed", "another protocol");
            (await CallAsync(fs, HttpMethod.Post, id + "/renew?protocol=Nfs", null, "00", ct).ConfigureAwait(false)).ExpectError(412, "PreconditionFailed", "a wrong token");
            (await CallAsync(fs, HttpMethod.Post, id + "/renew?protocol=Nfs", null, null, ct).ConfigureAwait(false)).ExpectError(412, "PreconditionFailed", "no token");
            (await CallAsync(fs, HttpMethod.Put, id, new { Protocol = "Nfs", Secret = NewSecret() }, null, ct).ConfigureAwait(false)).ExpectError(409, "Conflict", "another secret");
            (await CallAsync(fs, HttpMethod.Put, id, new { Protocol = "Nfs", Secret = "short" }, null, ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "a short secret");
            (await CallAsync(fs, HttpMethod.Post, id + "/renew?protocol=Nfs", null, token, ct).ConfigureAwait(false)).Expect(200, "a refused registration changes nothing");

            string next = (await RegisterAsync(fs, id, "Nfs", secret, ct).ConfigureAwait(false)).Str("Token")!;
            Check.True(token != next, "a new token");
            (await CallAsync(fs, HttpMethod.Post, id + "/renew?protocol=Nfs", null, token, ct).ConfigureAwait(false)).ExpectError(412, "PreconditionFailed", "the earlier token");
            (await CallAsync(fs, HttpMethod.Post, id + "/nfs", ClientBody(id, "late"), token, ct).ConfigureAwait(false)).ExpectError(412, "PreconditionFailed", "a change with the earlier token");
            await RemoveAsync(fs, id, "Nfs", next, ct).ConfigureAwait(false);
            (await CallAsync(fs, HttpMethod.Post, id + "/nfs", ClientBody(id, "late"), next, ct).ConfigureAwait(false)).ExpectError(412, "PreconditionFailed", "after the removal");
        }

        private static async Task NamesAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            (await CallAsync(fs, HttpMethod.Put, "node-a", new { Protocol = "Nfs", Secret = NewSecret() }, null, ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "a controller's name");
            string id = NewId();
            string token = (await RegisterAsync(fs, id, "Nfs", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            long file = await fs.NewFileAsync("names", ct).ConfigureAwait(false);
            Dictionary<string, object?> client = ClientBody(id, "a");
            client["ClientId"] = NewId() + "|a";
            (await CallAsync(fs, HttpMethod.Post, id + "/nfs", client, token, ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "another instance's client");
            client = ClientBody(id, "a");
            client["Identity"] = "nfs4.1:00";
            (await CallAsync(fs, HttpMethod.Post, id + "/nfs", client, token, ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "a controller client's identity");
            Dictionary<string, object?> open = OpenBody(fs, id, file, "a", 1, 1, 0);
            open["OpenId"] = "elsewhere|open";
            (await CallAsync(fs, HttpMethod.Post, id + "/nfs", open, token, ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "another instance's open");
            await RemoveAsync(fs, id, "Nfs", token, ct).ConfigureAwait(false);

            string smb = NewId();
            token = (await RegisterAsync(fs, smb, "Smb", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            (await CallAsync(fs, HttpMethod.Post, smb + "/smb", new { Operation = "Replace", Container = fs.Container, ObjectId = file, Version = 0, Sequence = 1, Opens = new object[] { SmbOpenOf(id, "x", _ReadData, _ShareAll) } }, token, ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "another instance's SMB open");
            (await CallAsync(fs, HttpMethod.Post, smb + "/smb", new { Operation = "Replace", Container = fs.Container, ObjectId = file, Version = 0, Sequence = 1, Opens = new object[] { new { OpenId = smb + "|x", DesiredAccess = 1, ShareAccess = 7, OplockLevel = 1, ClientGuid = Guid.NewGuid().ToString("N") } } }, token, ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "an oplock");
            await RemoveAsync(fs, smb, "Smb", token, ct).ConfigureAwait(false);
        }

        private static async Task NfsLocksAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string one = NewId();
            string two = NewId();
            string t1 = (await RegisterAsync(fs, one, "Nfs", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            string t2 = (await RegisterAsync(fs, two, "Nfs", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            long file = await fs.NewFileAsync("locks", ct).ConfigureAwait(false);
            await NfsAsync(fs, one, t1, ClientBody(one, "a"), ct).ConfigureAwait(false);
            await NfsAsync(fs, two, t2, ClientBody(two, "b"), ct).ConfigureAwait(false);

            Check.True((await NfsAsync(fs, one, t1, LockBody("AcquireLock", fs, one, file, "a", 1, 0, 10, true), ct).ConfigureAwait(false)).Json.GetProperty("Value").GetBoolean(), "A locks");
            FsApiReply refused = await NfsAsync(fs, two, t2, LockBody("AcquireLock", fs, two, file, "b", 1, 5, 1, false), ct).ConfigureAwait(false);
            Check.Equal("Conflict", Outcome(refused), "B is refused");
            Check.Equal("a", refused.Json.GetProperty("Holder").GetProperty("Caller").GetString(), "the holder");
            Check.Equal(10L, refused.Json.GetProperty("Held").GetProperty("Length").GetInt64(), "its range");
            Check.Equal("Conflict", Outcome(await NfsAsync(fs, two, t2, LockBody("TestLock", fs, two, file, "b", 0, 5, 1, false), ct).ConfigureAwait(false)), "B's test");

            // The same owner named through the other instance is another owner: it neither owns nor releases A's lock.
            Check.Equal("Conflict", Outcome(await NfsAsync(fs, two, t2, LockBody("AcquireLock", fs, two, file, "a", 1, 0, 10, true), ct).ConfigureAwait(false)), "A's names through B");
            Dictionary<string, object?> none = LockBody("SetLocks", fs, two, file, "a", 2, 0, 0, false);
            none["Ranges"] = Array.Empty<object>();
            await NfsAsync(fs, two, t2, none, ct).ConfigureAwait(false);
            Check.Equal("Conflict", Outcome(await NfsAsync(fs, two, t2, LockBody("AcquireLock", fs, two, file, "b", 2, 0, 10, true), ct).ConfigureAwait(false)), "A still holds");

            none = LockBody("SetLocks", fs, one, file, "a", 2, 0, 0, false);
            none["Ranges"] = Array.Empty<object>();
            await NfsAsync(fs, one, t1, none, ct).ConfigureAwait(false);
            Check.Equal("Done", Outcome(await NfsAsync(fs, two, t2, LockBody("AcquireLock", fs, two, file, "b", 3, 0, 10, true), ct).ConfigureAwait(false)), "after A's release");
            await RemoveAsync(fs, two, "Nfs", t2, ct).ConfigureAwait(false);
            Check.Equal("Done", Outcome(await NfsAsync(fs, one, t1, LockBody("AcquireLock", fs, one, file, "a", 3, 0, 10, true), ct).ConfigureAwait(false)), "after B's instance left");
            await RemoveAsync(fs, one, "Nfs", t1, ct).ConfigureAwait(false);
        }

        private static int Recorded(TelemetryCapture capture, string protocol, string operation)
        {
            return capture.Of("pepperx.files.operation.duration").FindAll(m => m.Matches("pepperx.protocol", protocol, "pepperx.operation", operation)).Count;
        }

        private static async Task LateRequestsAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string id = NewId();
            string token = (await RegisterAsync(fs, id, "Nfs", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            long file = await fs.NewFileAsync("late", ct).ConfigureAwait(false);
            using TelemetryCapture capture = new TelemetryCapture();
            await NfsAsync(fs, id, token, ClientBody(id, "a"), ct).ConfigureAwait(false);
            Dictionary<string, object?> none = LockBody("SetLocks", fs, id, file, "a", 2, 0, 0, false);
            none["Ranges"] = Array.Empty<object>();
            await NfsAsync(fs, id, token, none, ct).ConfigureAwait(false);
            Check.Equal("Stale", Outcome(await NfsAsync(fs, id, token, LockBody("AcquireLock", fs, id, file, "a", 1, 0, 10, true), ct).ConfigureAwait(false)), "a lock sent before the release");
            await NfsAsync(fs, id, token, ClientBody(id, "b"), ct).ConfigureAwait(false);
            Check.Equal("Done", Outcome(await NfsAsync(fs, id, token, LockBody("AcquireLock", fs, id, file, "b", 1, 0, 10, true), ct).ConfigureAwait(false)), "nothing was held");

            Dictionary<string, object?> close = OpenBody(fs, id, file, "a", 2, 1, 0);
            close["Operation"] = "RemoveOpen";
            await NfsAsync(fs, id, token, close, ct).ConfigureAwait(false);
            Check.Equal("Stale", Outcome(await NfsAsync(fs, id, token, OpenBody(fs, id, file, "a", 1, 1, 3), ct).ConfigureAwait(false)), "an open sent before its close");
            foreach (string once in new string[] { "LOCKU", "LOCK", "CLOSE" }) Check.Equal(1, Recorded(capture, "nfs", once), once + " is recorded once, and not again when it comes late");
            Check.Equal(0, Recorded(capture, "nfs", "OPEN"), "an open that came too late is not recorded");
            await RemoveAsync(fs, id, "Nfs", token, ct).ConfigureAwait(false);

            string smb = NewId();
            token = (await RegisterAsync(fs, smb, "Smb", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            Check.Equal("Done", Outcome(await ReplaceAsync(fs, smb, token, file, 5, new object[] { SmbOpenOf(smb, "x", _ReadData, _ShareAll) }, Array.Empty<object>(), ct).ConfigureAwait(false)), "open");
            Check.Equal("Stale", Outcome(await ReplaceAsync(fs, smb, token, file, 4, Array.Empty<object>(), Array.Empty<object>(), ct).ConfigureAwait(false)), "an earlier change");
            Check.Equal("Changed", Outcome(await ReplaceAsync(fs, smb, token, file, 6, Array.Empty<object>(), Array.Empty<object>(), ct, 0).ConfigureAwait(false)), "a change of another version");
            object[] opens = new object[] { SmbOpenOf(smb, "x", _ReadData, _ShareAll) };
            object[] locks = new object[] { new { OpenId = smb + "|x", Offset = 0, Length = 1, Exclusive = false } };
            Check.Equal("Changed", Outcome(await ReplaceAsync(fs, smb, token, file, 7, opens, locks, ct, 0).ConfigureAwait(false)), "a lock decided on another version");
            Check.Equal(0, Recorded(capture, "smb", "LOCK"), "is not recorded, because the server decides it again");
            Check.Equal("Done", Outcome(await ReplaceAsync(fs, smb, token, file, 8, opens, locks, ct).ConfigureAwait(false)), "a lock");
            Check.Equal(1, Recorded(capture, "smb", "LOCK"), "is recorded once");
            Check.Equal("Done", Outcome(await ReplaceAsync(fs, smb, token, file, 9, Array.Empty<object>(), Array.Empty<object>(), ct).ConfigureAwait(false)), "close");
            Check.Equal(1, Recorded(capture, "smb", "LOCK"), "a close is no unlock");
            await RemoveAsync(fs, smb, "Smb", token, ct).ConfigureAwait(false);
        }

        private static async Task RestartNlmAsync(FsApiClient fs, RestTestServer _, CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, false, false, false, settings => settings.Nfs.GracePeriodSeconds = 60, ct).ConfigureAwait(false))
            {
                fs = await FsApiClient.CreateAsync(server.Client, null, ct).ConfigureAwait(false);
                string id = NewId();
                string other = NewId();
                string secret = NewSecret();
                string token = (await RegisterAsync(fs, id, "Nfs", secret, ct).ConfigureAwait(false)).Str("Token")!;
                string theirs = (await RegisterAsync(fs, other, "Nfs", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
                long file = await fs.NewFileAsync("nlm", ct).ConfigureAwait(false);
                Check.Equal("Done", Outcome(await NfsAsync(fs, id, token, LockBody("AcquireLock", fs, id, file, "a", 1, 0, 10, true), ct).ConfigureAwait(false)), "the first lock");
                Check.Equal("Conflict", Outcome(await NfsAsync(fs, other, theirs, LockBody("AcquireLock", fs, other, file, "b", 1, 0, 10, true), ct).ConfigureAwait(false)), "held");
                await RemoveAsync(fs, id, "Nfs", token, ct).ConfigureAwait(false);
                Check.Equal("Done", Outcome(await NfsAsync(fs, other, theirs, LockBody("AcquireLock", fs, other, file, "b", 2, 0, 10, true), ct).ConfigureAwait(false)), "gone with its instance");

                id = NewId();
                token = (await RegisterAsync(fs, id, "Nfs", secret, ct).ConfigureAwait(false)).Str("Token")!;
                Check.Equal("Done", Outcome(await NfsAsync(fs, id, token, LockBody("AcquireLock", fs, id, file, "a", 1, 100, 10, true), ct).ConfigureAwait(false)), "another lock");
                FsApiReply again = await RegisterAsync(fs, id, "Nfs", secret, ct).ConfigureAwait(false);
                Check.True(again.Json.GetProperty("Restarted").GetBoolean(), "the lock is held for reclaim");
                Check.True(again.Json.GetProperty("Grace").GetProperty("RemainingMs").GetInt64() > 1000, "in a grace period");
            }
        }

        private static async Task RestartAsync(FsApiClient fs, RestTestServer _, CancellationToken ct)
        {
            // A grace period holds for the whole cluster, so this case has a server of its own.
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, false, false, false, settings => settings.Nfs.GracePeriodSeconds = 60, ct).ConfigureAwait(false))
            {
                fs = await FsApiClient.CreateAsync(server.Client, null, ct).ConfigureAwait(false);
                string id = NewId();
                string other = NewId();
                string secret = NewSecret();
                string token = (await RegisterAsync(fs, id, "Nfs", secret, ct).ConfigureAwait(false)).Str("Token")!;
                string theirs = (await RegisterAsync(fs, other, "Nfs", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
                long file = await fs.NewFileAsync("grace", ct).ConfigureAwait(false);
                const string key = "0A0B";
                await NfsAsync(fs, id, token, ClientBody(id, "a"), ct).ConfigureAwait(false);
                await NfsAsync(fs, other, theirs, ClientBody(other, "b"), ct).ConfigureAwait(false);
                await NfsAsync(fs, id, token, LockBody("AcquireLock", fs, id, file, "a", 1, 0, 10, true, key), ct).ConfigureAwait(false);

                using TelemetryCapture capture = new TelemetryCapture();
                FsApiReply again = await RegisterAsync(fs, id, "Nfs", secret, ct).ConfigureAwait(false);
                token = again.Str("Token")!;
                Check.Equal(1.0, capture.Sum("pepperx.files.grace_periods"), "one grace period is counted");
                Check.True(again.Json.GetProperty("Restarted").GetBoolean(), "state was held");
                long generation = again.Json.GetProperty("Grace").GetProperty("Generation").GetInt64();
                Check.True(again.Json.GetProperty("Grace").GetProperty("RemainingMs").GetInt64() > 1000, "time to reclaim");

                Dictionary<string, object?> outdated = LockBody("AcquireLock", fs, other, file, "b", 1, 50, 1, true);
                outdated["GraceGeneration"] = generation - 1;
                FsApiReply told = await NfsAsync(fs, other, theirs, outdated, ct).ConfigureAwait(false);
                Check.Equal("Grace", Outcome(told), "a server that does not know of the grace period yet");
                Check.Equal(generation, told.Json.GetProperty("Grace").GetProperty("Generation").GetInt64(), "is told of it");

                Dictionary<string, object?> ask = new Dictionary<string, object?> { ["Operation"] = "CanReclaimLock", ["Container"] = fs.Container, ["ObjectId"] = file, ["Identity"] = "warden:t1:a", ["ReclaimKey"] = key };
                Check.True((await NfsAsync(fs, id, token, ask, ct).ConfigureAwait(false)).Json.GetProperty("Value").GetBoolean(), "the client may reclaim");
                ask["Identity"] = "warden:t2:a";
                Check.False((await NfsAsync(fs, id, token, ask, ct).ConfigureAwait(false)).Json.GetProperty("Value").GetBoolean(), "the same client name of another tenant may not");
                Check.Equal(1.0, capture.Sum("pepperx.files.reclaims", "pepperx.status", "ok"), "a reclaim is counted");
                Check.Equal(1.0, capture.Sum("pepperx.files.reclaims", "pepperx.status", "refused"), "and a refused one");
                ask["Operation"] = "ConflictsWithReclaim";
                ask["Write"] = true;
                ask["Ranges"] = new object[] { new { Offset = 0, Length = 1 } };
                Check.True((await NfsAsync(fs, id, token, ask, ct).ConfigureAwait(false)).Json.GetProperty("Value").GetBoolean(), "its writes wait");

                string smb = NewId();
                string s = (await RegisterAsync(fs, smb, "Smb", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
                object open = SmbOpenOf(smb, "x", _ReadData | _WriteData, _ShareAll);
                await ReplaceAsync(fs, smb, s, file, 1, new object[] { open }, Array.Empty<object>(), ct).ConfigureAwait(false);
                Check.Equal("Changed", Outcome(await ReplaceAsync(fs, smb, s, file, 2, new object[] { open }, new object[] { new { OpenId = smb + "|x", Offset = 0, Length = 1, Exclusive = true } }, ct).ConfigureAwait(false)), "SMB cannot take the bytes that wait");

                await NfsAsync(fs, id, token, ClientBody(id, "a"), ct).ConfigureAwait(false);
                Dictionary<string, object?> reclaim = LockBody("AcquireLock", fs, id, file, "a", 1, 0, 10, true, key);
                reclaim["GraceGeneration"] = generation;
                Check.Equal("Done", Outcome(await NfsAsync(fs, id, token, reclaim, ct).ConfigureAwait(false)), "reclaim, with the new process's own sequence");
                Check.True((await NfsAsync(fs, id, token, new Dictionary<string, object?> { ["Operation"] = "EndGrace", ["GraceGeneration"] = generation }, ct).ConfigureAwait(false)).Json.GetProperty("Value").GetBoolean(), "end");
                Check.Equal("Conflict", Outcome(await NfsAsync(fs, other, theirs, LockBody("AcquireLock", fs, other, file, "b", 2, 0, 1, true), ct).ConfigureAwait(false)), "the reclaimed lock holds");
            }
        }

        private static async Task SmbShareAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string one = NewId();
            string two = NewId();
            string secret = NewSecret();
            string t1 = (await RegisterAsync(fs, one, "Smb", secret, ct).ConfigureAwait(false)).Str("Token")!;
            string t2 = (await RegisterAsync(fs, two, "Smb", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            long file = await fs.NewFileAsync("share", ct).ConfigureAwait(false);
            FsApiReply held = await ReplaceAsync(fs, one, t1, file, 1, new object[] { SmbOpenOf(one, "x", _ReadData | _WriteData, 0) }, new object[] { new { OpenId = one + "|x", Offset = 0, Length = 10, Exclusive = true } }, ct).ConfigureAwait(false);
            Check.Equal(1, held.Json.GetProperty("Opens").GetArrayLength(), "the open");
            Check.Equal(1, held.Json.GetProperty("Locks").GetArrayLength(), "the lock");

            // The other instance leaves out what it does not hold; it stays.
            FsApiReply kept = await ReplaceAsync(fs, two, t2, file, 1, Array.Empty<object>(), Array.Empty<object>(), ct).ConfigureAwait(false);
            Check.Equal(1, kept.Json.GetProperty("Opens").GetArrayLength(), "the first instance's open stays");
            FsApiReply over = await ReplaceAsync(fs, two, t2, file, 2, new object[] { SmbOpenOf(two, "y", _ReadData, _ShareAll) }, Array.Empty<object>(), ct).ConfigureAwait(false);
            Check.True(Outcome(over) != "Done", "an open against the share mode");

            await RegisterAsync(fs, one, "Smb", secret, ct).ConfigureAwait(false);
            Check.Equal("Done", Outcome(await ReplaceAsync(fs, two, t2, file, 3, new object[] { SmbOpenOf(two, "y", _ReadData, _ShareAll) }, Array.Empty<object>(), ct).ConfigureAwait(false)), "after the first server restarted");
            await RemoveAsync(fs, two, "Smb", t2, ct).ConfigureAwait(false);
        }

        private static async Task LocksAcrossAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string nfs = NewId();
            string smb = NewId();
            string n = (await RegisterAsync(fs, nfs, "Nfs", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            string s = (await RegisterAsync(fs, smb, "Smb", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            long file = await fs.NewFileAsync("across", ct).ConfigureAwait(false);
            await NfsAsync(fs, nfs, n, ClientBody(nfs, "a"), ct).ConfigureAwait(false);
            object open = SmbOpenOf(smb, "x", _ReadData | _WriteData, _ShareAll);
            object Bytes(int offset, bool exclusive) => new { OpenId = smb + "|x", Offset = offset, Length = 10, Exclusive = exclusive };

            await NfsAsync(fs, nfs, n, LockBody("AcquireLock", fs, nfs, file, "a", 1, 0, 10, true), ct).ConfigureAwait(false);
            await ReplaceAsync(fs, smb, s, file, 1, new object[] { open }, Array.Empty<object>(), ct).ConfigureAwait(false);
            FsApiReply seen = await SmbAsync(fs, smb, s, new Dictionary<string, object?> { ["Operation"] = "Read", ["Container"] = fs.Container, ["ObjectId"] = file }, ct).ConfigureAwait(false);
            Check.Equal(1, seen.Json.GetProperty("Locks").GetArrayLength(), "SMB sees the NFS lock");
            Check.Equal("Changed", Outcome(await ReplaceAsync(fs, smb, s, file, 2, new object[] { open }, new object[] { Bytes(5, false) }, ct).ConfigureAwait(false)), "an SMB lock over it");
            Check.Equal("Done", Outcome(await ReplaceAsync(fs, smb, s, file, 3, new object[] { open }, new object[] { Bytes(20, true) }, ct).ConfigureAwait(false)), "an SMB lock beside it");
            FsApiReply refused = await NfsAsync(fs, nfs, n, LockBody("AcquireLock", fs, nfs, file, "a", 2, 25, 1, false), ct).ConfigureAwait(false);
            Check.Equal("Conflict", Outcome(refused), "an NFS lock over the SMB one");
            Check.Equal(20L, refused.Json.GetProperty("Held").GetProperty("Offset").GetInt64(), "the SMB range");
            Check.Equal("Conflict", Outcome(await NfsAsync(fs, nfs, n, LockBody("TestLock", fs, nfs, file, "a", 0, 25, 1, false), ct).ConfigureAwait(false)), "an NFS test");

            // The controller's own SMB server reads the same state.
            string containerId = JsonDocument.Parse(await fs.Http.GetStringAsync("/v1.0/containers/" + fs.Container, ct).ConfigureAwait(false)).RootElement.GetProperty("Id").GetString()!;
            OpenCifsSharedFileState own = await server.Server.FileState!.Smb.GetFileStateAsync(new OpenCifsSharedFileKey(containerId, (ulong)file), ct).ConfigureAwait(false);
            Check.True(OpenCifsSharedByteRangeLock.Conflicts(own.Locks, 0, 1, true, true, "someone"), "the controller's SMB server sees the NFS lock");

            await RemoveAsync(fs, smb, "Smb", s, ct).ConfigureAwait(false);
            Check.Equal("Done", Outcome(await NfsAsync(fs, nfs, n, LockBody("AcquireLock", fs, nfs, file, "a", 3, 25, 1, false), ct).ConfigureAwait(false)), "after the SMB server left");
            await RemoveAsync(fs, nfs, "Nfs", n, ct).ConfigureAwait(false);
        }

        private static async Task ShareAcrossAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string nfs = NewId();
            string smb = NewId();
            string n = (await RegisterAsync(fs, nfs, "Nfs", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            string s = (await RegisterAsync(fs, smb, "Smb", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            long file = await fs.NewFileAsync("modes", ct).ConfigureAwait(false);
            await NfsAsync(fs, nfs, n, ClientBody(nfs, "a"), ct).ConfigureAwait(false);

            Check.Equal("Done", Outcome(await NfsAsync(fs, nfs, n, OpenBody(fs, nfs, file, "a", 1, 1, 2), ct).ConfigureAwait(false)), "NFS reads and denies writes");
            Check.Equal("ShareConflict", Outcome(await ReplaceAsync(fs, smb, s, file, 1, new object[] { SmbOpenOf(smb, "w", _WriteData, _ShareAll) }, Array.Empty<object>(), ct).ConfigureAwait(false)), "SMB may not write");
            Check.Equal("Done", Outcome(await ReplaceAsync(fs, smb, s, file, 2, new object[] { SmbOpenOf(smb, "r", _ReadData, 1) }, Array.Empty<object>(), ct).ConfigureAwait(false)), "SMB reads and shares reads");
            Dictionary<string, object?> writer = OpenBody(fs, nfs, file, "b", 1, 2, 0);
            await NfsAsync(fs, nfs, n, ClientBody(nfs, "b"), ct).ConfigureAwait(false);
            Check.Equal("Conflict", Outcome(await NfsAsync(fs, nfs, n, writer, ct).ConfigureAwait(false)), "an NFS writer against both");

            Dictionary<string, object?> close = OpenBody(fs, nfs, file, "a", 2, 1, 2);
            close["Operation"] = "RemoveOpen";
            await NfsAsync(fs, nfs, n, close, ct).ConfigureAwait(false);
            writer["Sequence"] = 2;
            Check.Equal("Conflict", Outcome(await NfsAsync(fs, nfs, n, writer, ct).ConfigureAwait(false)), "an NFS writer against SMB alone");
            await ReplaceAsync(fs, smb, s, file, 3, Array.Empty<object>(), Array.Empty<object>(), ct).ConfigureAwait(false);
            writer["Sequence"] = 3;
            Check.Equal("Done", Outcome(await NfsAsync(fs, nfs, n, writer, ct).ConfigureAwait(false)), "after SMB closed");
            await RemoveAsync(fs, smb, "Smb", s, ct).ConfigureAwait(false);
            await RemoveAsync(fs, nfs, "Nfs", n, ct).ConfigureAwait(false);
        }

        private static async Task RaceAcrossAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string nfs = NewId();
            string smb = NewId();
            string n = (await RegisterAsync(fs, nfs, "Nfs", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            string s = (await RegisterAsync(fs, smb, "Smb", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            await NfsAsync(fs, nfs, n, ClientBody(nfs, "a"), ct).ConfigureAwait(false);
            for (int i = 0; i < 25; i++)
            {
                long file = await fs.NewFileAsync("race" + i, ct).ConfigureAwait(false);
                object open = SmbOpenOf(smb, "x" + i, _ReadData | _WriteData, _ShareAll);
                long version = (await ReplaceAsync(fs, smb, s, file, 1, new object[] { open }, Array.Empty<object>(), ct).ConfigureAwait(false)).Long("Version");
                Task<FsApiReply> byNfs = NfsAsync(fs, nfs, n, LockBody("AcquireLock", fs, nfs, file, "a", 1, 0, 10, true), ct);
                Task<FsApiReply> bySmb = ReplaceAsync(fs, smb, s, file, 2, new object[] { open }, new object[] { new { OpenId = smb + "|x" + i, Offset = 0, Length = 10, Exclusive = true } }, ct, version);
                FsApiReply[] both = await Task.WhenAll(byNfs, bySmb).ConfigureAwait(false);
                Check.Equal(1, both.Count(r => Outcome(r) == "Done"), "one of the two in round " + i);
            }
            await RemoveAsync(fs, smb, "Smb", s, ct).ConfigureAwait(false);
            await RemoveAsync(fs, nfs, "Nfs", n, ct).ConfigureAwait(false);
        }

        private static async Task ContainerRoutesAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            string id = NewId();
            string token = (await RegisterAsync(fs, id, "Nfs", NewSecret(), ct).ConfigureAwait(false)).Str("Token")!;
            (await fs.PostAsync("/state/clients", "{\"ClientId\":\"" + id + "|a\",\"Protocol\":\"Nfs\"}", ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "an instance's client");
            (await fs.PostAsync("/state/clients", "{\"ClientId\":\"c1\",\"Protocol\":\"Nfs\",\"Owner\":\"warden:t1:a\"}", ct).ConfigureAwait(false)).ExpectError(400, "BadRequest", "an instance's identity");
            await RemoveAsync(fs, id, "Nfs", token, ct).ConfigureAwait(false);
        }

        private static async Task LeaseAsync(CancellationToken ct)
        {
            await using (FsStateNodes nodes = await FsStateNodes.CreateAsync(ct).ConfigureAwait(false))
            {
                await RegisterStoreAsync(nodes, ct).ConfigureAwait(false);
            }
        }

        private static async Task RegisterStoreAsync(FsStateNodes nodes, CancellationToken ct)
        {
            byte[] secret = new byte[32];
            FileStateGuard one = new FileStateGuard("warden-one", Encoding.ASCII.GetBytes("token-token-token-token-token-01"));
            FileStateGuard two = new FileStateGuard("warden-two", Encoding.ASCII.GetBytes("token-token-token-token-token-02"));
            TimeSpan lease = TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds);
            string file = "fs-test:/" + Guid.NewGuid().ToString("N");
            foreach (FileStateGuard guard in new FileStateGuard[] { one, two })
            {
                FileStateService node = ReferenceEquals(guard, one) ? nodes.A : nodes.B;
                Check.True((await node.Owners!.TakeAsync("Nfs", guard.InstanceId, secret, guard.TokenHash, ct).ConfigureAwait(false)).Accepted, "take");
                Check.True(await node.Owners.LeaseAsync("Nfs", guard, lease, true, ct).ConfigureAwait(false), "lease");
                await node.Nfs.UpsertClientAsync(new NfsStateClient(guard.InstanceId + "|c", "warden:t:" + guard.InstanceId, guard.InstanceId, "nfs4", nodes.Clock.GetUtcNow().AddHours(1)), guard, ct).ConfigureAwait(false);
            }
            NfsStateLock Wanted(FileStateGuard guard) => new NfsStateLock(file, guard.InstanceId + "|c", guard.InstanceId, new NfsLockOwner("c", new byte[] { 1 }, 1), new NfsLockRange(0, 10), true);

            Check.True((await nodes.A.Nfs.TryAcquireLockAsync(Wanted(one), null, null, nodes.Clock.GetUtcNow(), one, ct).ConfigureAwait(false)).Granted, "one locks through node A");
            Check.False((await nodes.B.Nfs.TryAcquireLockAsync(Wanted(two), null, null, nodes.Clock.GetUtcNow(), two, ct).ConfigureAwait(false)).Granted, "two is refused through node B");

            nodes.Clock.Advance(TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds - 1));
            Check.True(await nodes.A.Owners!.LeaseAsync("Nfs", two, lease, false, ct).ConfigureAwait(false), "two renews, through the other node");
            nodes.Clock.Advance(TimeSpan.FromSeconds(2));
            Check.False(await nodes.A.Owners.LeaseAsync("Nfs", one, lease, false, ct).ConfigureAwait(false), "one renews too late");
            Exception? fenced = null;
            try
            {
                await nodes.A.Nfs.TryAcquireLockAsync(Wanted(one), null, null, nodes.Clock.GetUtcNow(), one, ct).ConfigureAwait(false);
            }
            catch (FileStateRefusedException ex)
            {
                fenced = ex;
            }
            Check.NotNull(fenced, "one may change nothing any more");

            await nodes.B.RunMaintenanceAsync(ct).ConfigureAwait(false);
            NfsGracePeriod? grace = await nodes.B.Nfs.GetGracePeriodAsync(ct).ConfigureAwait(false);
            Check.True(grace != null && grace.IsActive(nodes.Clock.GetUtcNow()), "the dead instance's clients get a grace period");
            for (int waited = 0; waited <= FsStateNodes.GraceSeconds; waited += 10)
            {
                nodes.Clock.Advance(TimeSpan.FromSeconds(10));
                Check.True(await nodes.B.Owners!.LeaseAsync("Nfs", two, lease, false, ct).ConfigureAwait(false), "two stays");
            }
            await nodes.B.RunMaintenanceAsync(ct).ConfigureAwait(false);
            Check.True((await nodes.B.Nfs.TryAcquireLockAsync(Wanted(two), null, null, nodes.Clock.GetUtcNow(), two, ct).ConfigureAwait(false)).Granted, "after the grace period the lock is free");
        }

        #endregion
    }
}

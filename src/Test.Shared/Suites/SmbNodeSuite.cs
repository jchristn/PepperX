namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenNFS.Client;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Smb;
    using PepperX.Server;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;
    using FileAttributes = OpenCIFS.Protocol.FileAttributes;

    /// <summary>
    /// SMB on a controller (archive/FILE_PROTOCOLS_PLAN.md FP8.5): the listener, shares and accounts over REST, a Windows-style
    /// copy, rename, and edit of a tree through a real SMB client, DOS attributes and Windows times, case-insensitive
    /// containers, share modes, byte-range locks, delete-on-close, guest and account access, F22 durability (buffered
    /// writes, FLUSH and close commit, WriteThroughAlways), cross-protocol visibility with the object API, the SMB file tree
    /// writer, and two controllers on one database (share modes, oplock breaks, and a killed controller's state released
    /// after its lease).
    /// </summary>
    public static class SmbNodeSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases skipped on the Memory target, with the reason.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "ShareModeAcrossNodes", "Two controllers on one database exist only in Durable mode" },
            { "OplockBreakAcrossNodes", "Two controllers on one database exist only in Durable mode" },
            { "NotifyAcrossNodes", "Two controllers on one database exist only in Durable mode" },
            { "KilledNodeReleases", "Two controllers on one database exist only in Durable mode" },
            { "LapsedInstanceServesAgain", "Two controllers on one database exist only in Durable mode; LapsedInstanceAlone covers one controller in both modes" },
            { "SharesSurviveRestart", "Memory mode keeps shares in memory; they are lost on restart by design (F6)" }
        };

        #endregion

        #region Private-Members

        private const string _SuiteId = "SmbNode";
        private const string _User = "alice";
        private const string _Password = "correct-horse-battery";
        private const string _Loopback = "127.0.0.0/8";
        private const string _Json = "application/json";
        private const int _MinimumLeaseSeconds = 15;
        private const int _DurableHandles = 100;
        private const uint _DeleteAccess = 0x00010000U;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable target; retarget for Memory with <see cref="MemorySkips"/>).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "File protocols: SMB on a controller",
                cases: new List<TestCaseDescriptor>
                {
                    Case("ListenerAndSettings", "The listener starts, logs, and shows in the settings and protocol list", ListenerAndSettingsAsync),
                    Case("ShareRoutes", "Shares over REST: create, read, list, update, delete, and validation", ShareRoutesAsync),
                    Case("AccountRoutes", "Accounts over REST: create, password, generate, read, list, delete; no hash returned", AccountRoutesAsync),
                    Case("SettingsValidation", "SMB settings: ranges, dialect order, environment overrides, and live or restart", SettingsValidationAsync),
                    Case("CopyRenameEditTree", "A client copies, renames, edits, lists, and deletes a tree", CopyRenameEditTreeAsync),
                    Case("DosAttributesAndTimes", "DOS attributes and Windows times map to object attributes", DosAttributesAndTimesAsync),
                    Case("WriteMovesTime", "LastWriteTime moves after a write, at a flush, and at close, and a frozen time stays", WriteMovesTimeAsync),
                    Case("WriteTimePrecision", "The write time shown before a commit has the microseconds PostgreSQL keeps, so the commit does not change it", WriteTimePrecisionAsync),
                    Case("SizeDuringClose", "A listing or an open while a file is being committed gives the size with the writes, never the one before", SizeDuringCloseAsync),
                    Case("AllocationSize", "A requested allocation size is reported until the last close", AllocationSizeAsync),
                    Case("FolderTimes", "Creating, renaming, and deleting names moves the folder's times; the root keeps a set time", FolderTimesAsync),
                    Case("CaseInsensitiveContainer", "A case-insensitive container answers names in any case; a sensitive one does not", CaseInsensitiveContainerAsync),
                    Case("ShareModes", "Share modes conflict between two clients", ShareModesAsync),
                    Case("ByteRangeLocks", "Byte-range locks conflict between two clients and release on close", ByteRangeLocksAsync),
                    Case("FailedLockReleases", "A LOCK of several ranges that fails keeps none of them", FailedLockReleasesAsync),
                    Case("RenameWaitsForLeaseBreak", "A rename waits for a lease break and accepts its acknowledgement", RenameWaitsForLeaseBreakAsync),
                    Case("DurableReconnect", "Durable handles are reclaimed right after the connection is lost", DurableReconnectAsync),
                    Case("MaxCredits", "A connection holds up to Smb.MaxCredits credits, live for new connections", MaxCreditsAsync),
                    Case("DeleteOnClose", "Delete-on-close and delete-pending remove the file at the last close", DeleteOnCloseAsync),
                    Case("FlushCommits", "A flushed write is visible to the object API before close (F22)", FlushCommitsAsync),
                    Case("WriteThroughAlways", "A WriteThroughAlways share commits every write (F22)", WriteThroughAlwaysAsync),
                    Case("ObjectWriteVisible", "An object written over REST reads back over SMB", ObjectWriteVisibleAsync),
                    Case("NotifyOtherProtocols", "A client that watches a folder hears of changes over REST, S3, RESP, NFS, and another share", NotifyOtherProtocolsAsync),
                    Case("NotifySharedFolder", "A share of a folder reports paths from that folder, and what enters and leaves it", NotifySharedFolderAsync),
                    Case("NotifyOnce", "A change through a share is reported to its watchers once", NotifyOnceAsync),
                    Case("GuestAccess", "Any user name and password sign in as a guest unless Smb.AllowGuest is off; an account needs its password; read-only or read-write per share", GuestAccessAsync),
                    Case("NfsState", "Locks and share modes of NFS clients hold against SMB clients, and the other way round", NfsStateAsync),
                    Case("AccessRefusals", "Wrong password, unlisted account, outside ClientNetworks, and read-only shares are refused", AccessRefusalsAsync),
                    Case("ShareRevoked", "A deleted share answers STATUS_NETWORK_NAME_DELETED to connected clients", ShareRevokedAsync),
                    Case("NamedStreamsRefused", "Alternate data streams are refused (no named streams)", NamedStreamsRefusedAsync),
                    Case("OwnerFromAccount", "Files a session creates are owned by its account's uid and gid", OwnerFromAccountAsync),
                    Case("AnalyticsRecorded", "SMB commands and connections reach analytics", AnalyticsRecordedAsync),
                    Case("TreeWriter", "The SMB file tree writer writes a container read back by the services", TreeWriterAsync),
                    Case("SharesSurviveRestart", "Shares and accounts survive a restart and the account still signs in", SharesSurviveRestartAsync),
                    Case("ShareModeAcrossNodes", "A share mode on one controller refuses an open on another", ShareModeAcrossNodesAsync),
                    Case("OplockBreakAcrossNodes", "An open on one controller breaks a batch oplock held through another", OplockBreakAcrossNodesAsync),
                    Case("NotifyAcrossNodes", "A client that watches a folder hears of changes made through another controller", NotifyAcrossNodesAsync),
                    Case("KilledNodeReleases", "A killed controller's opens are released after its instance lease", KilledNodeReleasesAsync),
                    Case("LapsedInstanceServesAgain", "A controller whose instance lease lapsed while it ran closes its connections and serves new ones", LapsedInstanceServesAgainAsync),
                    Case("LapsedInstanceAlone", "The only controller, held up past its lease, closes its connections, forgets their opens, and serves new ones", LapsedInstanceAloneAsync)
                });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_SuiteId, caseId, caseId + " " + displayName, body);
        }

        // One controller with SMB on a free loopback port and an account; guest optional.
        private static async Task<RestTestServer> StartAsync(bool guest, CancellationToken token, Action<PepperXSettings>? more = null)
        {
            RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, false, false, false, settings =>
            {
                settings.Smb.Enabled = true;
                settings.Smb.Hostname = "127.0.0.1";
                settings.Smb.Port = FreePort();
                settings.Smb.AllowGuest = guest;
                more?.Invoke(settings);
            }, token).ConfigureAwait(false);
            try
            {
                await server.Server.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = _User, Uid = 1000, Gid = 1000, Password = _Password }, token).ConfigureAwait(false);
                return server;
            }
            catch
            {
                await server.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        private static int Port(RestTestServer server)
        {
            return server.Settings!.Smb.Port;
        }

        private static async Task<string> NewContainerAsync(HttpClient http, bool insensitive, CancellationToken token)
        {
            string name = "smb-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            string body = "{\"Name\":\"" + name + "\"" + (insensitive ? ",\"NameCase\":\"Insensitive\"" : String.Empty) + "}";
            using (HttpContent content = new StringContent(body, Encoding.UTF8, _Json))
            {
                HttpResponseMessage response = await http.PutAsync("/v1.0/containers", content, token).ConfigureAwait(false);
                if ((int)response.StatusCode >= 300) throw new InvalidOperationException("Container create answered " + (int)response.StatusCode + ": " + await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            }
            return name;
        }

        private static async Task<SmbShare> NewShareAsync(PepperXServer server, string container, CancellationToken token, Action<SmbShareRequest>? configure = null)
        {
            SmbShareRequest request = new SmbShareRequest
            {
                Name = container,
                ContainerName = container,
                ClientNetworks = new List<string> { _Loopback },
                Accounts = new List<string> { _User }
            };
            configure?.Invoke(request);
            SmbShare share = await server.SmbShares!.CreateAsync(request, token).ConfigureAwait(false);
            if (server.Smb != null) await server.Smb.RefreshAsync(token).ConfigureAwait(false);
            return share;
        }

        private static Task<SmbTestClient> ConnectAsync(RestTestServer server, string share, CancellationToken token)
        {
            return SmbTestClient.ConnectAsync(Port(server), share, _User, _Password, token);
        }

        private static async Task<FsApiReply> SendAsync(HttpClient http, HttpMethod method, string path, string? json, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, path))
            {
                if (json != null) request.Content = new StringContent(json, Encoding.UTF8, _Json);
                HttpResponseMessage response = await http.SendAsync(request, token).ConfigureAwait(false);
                return await FsApiReply.FromAsync(response, token).ConfigureAwait(false);
            }
        }

        private static async Task<byte[]?> GetObjectAsync(HttpClient http, string container, string key, CancellationToken token)
        {
            HttpResponseMessage response = await http.GetAsync("/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if ((int)response.StatusCode >= 300) throw new InvalidOperationException("GET object " + key + " answered " + (int)response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        }

        private static async Task PutObjectAsync(HttpClient http, string container, string key, byte[] data, CancellationToken token)
        {
            using (ByteArrayContent content = new ByteArrayContent(data))
            {
                HttpResponseMessage response = await http.PutAsync("/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), content, token).ConfigureAwait(false);
                if ((int)response.StatusCode >= 300) throw new InvalidOperationException("PUT object " + key + " answered " + (int)response.StatusCode);
            }
        }

        private static async Task ExpectStatusAsync(Func<Task> action, NtStatus expected, string what)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (OpenCifsStatusException ex)
            {
                Check.Equal(expected, ex.Status, what);
                return;
            }
            catch (OpenCifsClientException ex)
            {
                Check.True(ex.Message.Contains(expected.ToString(), StringComparison.OrdinalIgnoreCase) || ex.ToString().Contains(expected.ToString(), StringComparison.OrdinalIgnoreCase), what + ": expected " + expected + ", got " + ex.GetType().Name + ": " + ex.Message);
                return;
            }
            throw new InvalidOperationException(what + ": expected " + expected + ", but it succeeded.");
        }

        private static async Task ExpectFailureAsync(Func<Task> action, string what)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (OpenCifsClientException)
            {
                return;
            }
            throw new InvalidOperationException(what + ": expected a failure, but it succeeded.");
        }

        private static byte[] Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        private static string Text(byte[]? data)
        {
            return data == null ? "<missing>" : Encoding.UTF8.GetString(data);
        }

        private static int FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static async Task ListenerAndSettingsAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            Check.NotNull(server.Server.Smb, "the server runs an SMB listener");
            Check.True(server.Server.Smb!.IsRunning, "the listener is running");
            string log = await System.IO.File.ReadAllTextAsync(server.LogPath, ct).ConfigureAwait(false);
            Check.True(log.Contains("SMB listening on 127.0.0.1:" + Port(server) + " (dialects 2.0.2 to 3.1.1, guest off, 1 accounts)", StringComparison.Ordinal)
                || log.Contains("SMB listening on 127.0.0.1:" + Port(server), StringComparison.Ordinal), "the start is logged");

            FsApiReply settings = (await SendAsync(server.Client, HttpMethod.Get, "/v1.0/admin/settings", null, ct).ConfigureAwait(false)).Expect(200, "settings");
            JsonElement smb = settings.Json.GetProperty("Smb");
            Check.True(smb.GetProperty("Enabled").GetBoolean(), "Smb.Enabled shows");
            Check.Equal(Port(server), smb.GetProperty("Port").GetInt32(), "Smb.Port shows");
            Check.False(settings.Body.Contains("AccountKey\":\"", StringComparison.Ordinal), "the account key is never shown");
            JsonElement endpoint = settings.Json.GetProperty("Protocols").EnumerateArray().First(p => p.GetProperty("Name").GetString() == "SMB");
            Check.Equal("smb", endpoint.GetProperty("Scheme").GetString(), "the SMB endpoint has scheme smb");
            Check.True(endpoint.GetProperty("Enabled").GetBoolean(), "the SMB endpoint is enabled");

            // Without Smb.Enabled no listener runs, but shares and accounts are still managed.
            await using RestTestServer off = await RestTestServer.StartAsync(TestTarget.Current, false, false, false, false, null, ct).ConfigureAwait(false);
            Check.True(off.Server.Smb == null, "no listener when SMB is off");
            Check.NotNull(off.Server.SmbShares, "shares are managed when SMB is off");
        }

        private static async Task ShareRoutesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await NewContainerAsync(http, false, ct).ConfigureAwait(false);
            await server.Server.Namespace!.CreateAsync(container, "projects", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
            await server.Server.Namespace!.CreateAsync(container, "note.txt", new FsCreateRequest { Kind = FsEntryKindEnum.File }, ct).ConfigureAwait(false);

            FsApiReply created = (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares",
                "{\"Name\":\"Projects\",\"ContainerName\":\"" + container + "\",\"Path\":\"projects\",\"ClientNetworks\":[\"127.0.0.0/8\"],\"Accounts\":[\"alice\"]}", ct).ConfigureAwait(false)).Expect(201, "create share");
            string id = created.Str("Id")!;
            Check.True(id.StartsWith("shr_", StringComparison.Ordinal), "share IDs start with shr_");
            Check.Equal("projects", created.Str("Path"), "the share path");
            Check.Equal("Preferred", created.Str("Encryption"), "encryption defaults to Preferred");
            Check.Equal("ReadWrite", created.Str("GuestAccess"), "guest access defaults to ReadWrite");

            (await SendAsync(http, HttpMethod.Get, "/v1.0/admin/smb/shares/" + id, null, ct).ConfigureAwait(false)).Expect(200, "read share");
            FsApiReply list = (await SendAsync(http, HttpMethod.Get, "/v1.0/admin/smb/shares?container=" + container, null, ct).ConfigureAwait(false)).Expect(200, "list shares");
            Check.Equal(1, list.Json.GetProperty("Objects").GetArrayLength(), "one share in the container");
            FsApiReply enumerate = (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares/enumerate", "{\"Prefix\":\"proj\"}", ct).ConfigureAwait(false)).Expect(200, "enumerate shares");
            Check.Equal(1, enumerate.Json.GetProperty("Objects").GetArrayLength(), "the prefix ignores case");

            (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares", "{\"Name\":\"PROJECTS\",\"ContainerName\":\"" + container + "\",\"ClientNetworks\":[\"127.0.0.0/8\"]}", ct).ConfigureAwait(false)).ExpectError(409, "Conflict", "a name taken ignoring case");
            (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares", "{\"Name\":\"x\",\"ContainerName\":\"" + container + "\",\"ClientNetworks\":[\"not-a-network\"]}", ct).ConfigureAwait(false)).Expect(400, "a bad network");
            (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares", "{\"Name\":\"x\",\"ContainerName\":\"" + container + "\"}", ct).ConfigureAwait(false)).Expect(400, "no networks");
            (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares", "{\"Name\":\"x\",\"ContainerName\":\"no-such-container-x\",\"ClientNetworks\":[\"127.0.0.0/8\"]}", ct).ConfigureAwait(false)).Expect(404, "a missing container");
            (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares", "{\"Name\":\"x\",\"ContainerName\":\"" + container + "\",\"Path\":\"note.txt\",\"ClientNetworks\":[\"127.0.0.0/8\"]}", ct).ConfigureAwait(false)).ExpectError(409, "NotADirectory", "a file as the share folder");
            (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares", "{\"Name\":\"x\",\"ContainerName\":\"" + container + "\",\"ClientNetworks\":[\"127.0.0.0/8\"],\"Accounts\":[\"nobody-here\"]}", ct).ConfigureAwait(false)).Expect(404, "an unknown account");
            (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares", "{\"Name\":\"bad/name\",\"ContainerName\":\"" + container + "\",\"ClientNetworks\":[\"127.0.0.0/8\"]}", ct).ConfigureAwait(false)).Expect(400, "a bad name");
            (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares", "{\"Name\":\"x\",\"ContainerName\":\"" + container + "\",\"ClientNetworks\":[\"127.0.0.0/8\"],\"Bogus\":1}", ct).ConfigureAwait(false)).Expect(400, "an unknown field");

            FsApiReply listed = (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares", "{\"Name\":\"listed\",\"ContainerName\":\"" + container + "\",\"ClientNetworks\":[\"127.0.0.1\"],\"Accounts\":[\"" + _User + "\"]}", ct).ConfigureAwait(false)).Expect(201, "a share for one account, from one address");
            Check.Equal("127.0.0.1/32", listed.Json.GetProperty("ClientNetworks")[0].GetString(), "a bare address is one host");
            Check.False(listed.Body.Contains("Accounts does not keep guests out", StringComparison.Ordinal), "no guest warning while guests are off");
            (await SendAsync(http, HttpMethod.Put, "/v1.0/admin/settings", "{\"SmbAllowGuest\":true}", ct).ConfigureAwait(false)).Expect(200, "guests on");
            FsApiReply guests = (await SendAsync(http, HttpMethod.Put, "/v1.0/admin/smb/shares/" + listed.Str("Id"), "{\"Name\":\"listed\",\"ContainerName\":\"" + container + "\",\"ClientNetworks\":[\"127.0.0.1\"],\"Accounts\":[\"" + _User + "\"]}", ct).ConfigureAwait(false)).Expect(200, "the same share with guests on");
            Check.True(guests.Body.Contains("Accounts does not keep guests out", StringComparison.Ordinal), "a warning that guests still get in");
            (await SendAsync(http, HttpMethod.Put, "/v1.0/admin/settings", "{\"SmbAllowGuest\":false}", ct).ConfigureAwait(false)).Expect(200, "guests off again");

            FsApiReply open = (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares", "{\"Name\":\"wide\",\"ContainerName\":\"" + container + "\",\"ClientNetworks\":[\"0.0.0.0/0\"],\"GuestAccess\":\"ReadOnly\"}", ct).ConfigureAwait(false)).Expect(201, "a share open to every address");
            Check.True(open.Body.Contains("Warnings", StringComparison.Ordinal), "warnings for an open network and guests off");

            FsApiReply updated = (await SendAsync(http, HttpMethod.Put, "/v1.0/admin/smb/shares/" + id,
                "{\"Name\":\"Projects\",\"ContainerName\":\"" + container + "\",\"Path\":\"projects\",\"ClientNetworks\":[\"127.0.0.0/8\"],\"ReadOnly\":true,\"WriteThroughAlways\":true}", ct).ConfigureAwait(false)).Expect(200, "update share");
            Check.True(updated.Json.GetProperty("ReadOnly").GetBoolean(), "ReadOnly updated");
            Check.True(updated.Json.GetProperty("WriteThroughAlways").GetBoolean(), "WriteThroughAlways updated");

            // The share follows its folder through a rename.
            await server.Server.Namespace!.RenameAsync(container, "projects", "work", false, ct).ConfigureAwait(false);
            FsApiReply moved = (await SendAsync(http, HttpMethod.Get, "/v1.0/admin/smb/shares/" + id, null, ct).ConfigureAwait(false)).Expect(200, "read after rename");
            Check.Equal("work", moved.Str("Path"), "the share path follows a folder rename");

            (await SendAsync(http, HttpMethod.Delete, "/v1.0/admin/smb/shares/" + id, null, ct).ConfigureAwait(false)).Expect(204, "delete share");
            (await SendAsync(http, HttpMethod.Get, "/v1.0/admin/smb/shares/" + id, null, ct).ConfigureAwait(false)).Expect(404, "deleted share");

            // A share goes with its container.
            FsApiReply doomed = (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/shares", "{\"Name\":\"doomed\",\"ContainerName\":\"" + container + "\",\"ClientNetworks\":[\"127.0.0.0/8\"]}", ct).ConfigureAwait(false)).Expect(201, "share to be orphaned");
            await SendAsync(http, HttpMethod.Delete, "/v1.0/containers/" + container + "?force=true", null, ct).ConfigureAwait(false);
            bool gone = await TestWait.UntilAsync(async () => (await SendAsync(http, HttpMethod.Get, "/v1.0/admin/smb/shares/" + doomed.Str("Id"), null, ct).ConfigureAwait(false)).Status == 404, ct).ConfigureAwait(false);
            Check.True(gone, "a share goes when its container is deleted");
        }

        private static async Task AccountRoutesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            FsApiReply created = (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/accounts", "{\"Name\":\"Bob\",\"Uid\":1001,\"Gid\":1001,\"Groups\":[2000],\"Password\":\"a-long-password-1\"}", ct).ConfigureAwait(false)).Expect(201, "create account");
            Check.True(created.Json.GetProperty("HasPassword").GetBoolean(), "HasPassword");
            Check.Equal("Api", created.Str("Source"), "Source Api");
            Check.False(created.Body.Contains("Hash", StringComparison.OrdinalIgnoreCase) || created.Body.Contains("a-long-password-1", StringComparison.Ordinal), "no password or hash returned");

            (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/accounts", "{\"Name\":\"BOB\",\"Password\":\"a-long-password-1\"}", ct).ConfigureAwait(false)).ExpectError(409, "Conflict", "a name taken ignoring case");
            (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/accounts", "{\"Name\":\"carol\",\"Password\":\"short\"}", ct).ConfigureAwait(false)).Expect(400, "a short password");
            (await SendAsync(http, HttpMethod.Post, "/v1.0/admin/smb/accounts", "{\"Name\":\"bad name\",\"Password\":\"a-long-password-1\"}", ct).ConfigureAwait(false)).Expect(400, "a bad name");
            (await SendAsync(http, HttpMethod.Get, "/v1.0/admin/smb/accounts/bob", null, ct).ConfigureAwait(false)).Expect(200, "read ignoring case");

            FsApiReply generated = (await SendAsync(http, HttpMethod.Put, "/v1.0/admin/smb/accounts/bob/password", "{\"Generate\":true}", ct).ConfigureAwait(false)).Expect(200, "generate a password");
            string password = generated.Str("Password")!;
            Check.True(password.Length >= 12, "a generated password is long");
            (await SendAsync(http, HttpMethod.Put, "/v1.0/admin/smb/accounts/bob/password", "{}", ct).ConfigureAwait(false)).Expect(400, "neither password nor generate");
            FsApiReply set = (await SendAsync(http, HttpMethod.Put, "/v1.0/admin/smb/accounts/bob/password", "{\"Password\":\"another-long-one\"}", ct).ConfigureAwait(false)).Expect(200, "set a password");
            Check.True(set.Str("Password") == null, "a set password is not echoed");

            FsApiReply updated = (await SendAsync(http, HttpMethod.Put, "/v1.0/admin/smb/accounts/bob", "{\"Uid\":2001,\"Gid\":2001}", ct).ConfigureAwait(false)).Expect(200, "update account");
            Check.Equal(2001L, updated.Json.GetProperty("Uid").GetInt64(), "uid updated");

            FsApiReply list = (await SendAsync(http, HttpMethod.Get, "/v1.0/admin/smb/accounts", null, ct).ConfigureAwait(false)).Expect(200, "list accounts");
            Check.Equal(2, list.Json.GetProperty("Objects").GetArrayLength(), "alice and bob");

            // The new password signs in, the old one does not.
            string container = await NewContainerAsync(http, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct, r => r.Accounts = new List<string> { "bob" }).ConfigureAwait(false);
            await using (SmbTestClient bob = await SmbTestClient.ConnectAsync(Port(server), container, "bob", "another-long-one", ct).ConfigureAwait(false))
            {
                await bob.Share.Files.WriteAllBytesAsync("hello.txt", Bytes("hi"), ct).ConfigureAwait(false);
            }
            await ExpectFailureAsync(async () => { await using SmbTestClient old = await SmbTestClient.ConnectAsync(Port(server), container, "bob", password, ct).ConfigureAwait(false); }, "the replaced password").ConfigureAwait(false);

            (await SendAsync(http, HttpMethod.Delete, "/v1.0/admin/smb/accounts/bob", null, ct).ConfigureAwait(false)).Expect(204, "delete account");
            (await SendAsync(http, HttpMethod.Get, "/v1.0/admin/smb/accounts/bob", null, ct).ConfigureAwait(false)).Expect(404, "deleted account");
        }

        private static Task SettingsValidationAsync(CancellationToken ct)
        {
            SmbSettings smb = new SmbSettings { MinDialect = "3.1.1", MaxDialect = "2.1" };
            Check.False(smb.Validate(out string? error), "min above max is refused");
            Check.True(error != null && error.Contains("Smb.MinDialect 3.1.1 is above Smb.MaxDialect 2.1", StringComparison.Ordinal), "the dialect message names both");
            smb = new SmbSettings { MinDialect = "1.0" };
            Check.False(smb.Validate(out _), "SMB 1 is refused");
            smb = new SmbSettings();
            smb.Port = 0;
            Check.True(smb.Port >= 1, "Port is clamped to 1 to 65535");
            smb.MinAccountPasswordLength = 2;
            Check.Equal(SmbSettings.MinPasswordLengthFloor, smb.MinAccountPasswordLength, "the password length floor");
            Check.Equal(8192, smb.MaxCredits, "the default credits of a connection");
            smb.MaxCredits = 0;
            Check.Equal(1, smb.MaxCredits, "the credit floor");
            smb.MaxCredits = 100000;
            Check.Equal(SmbSettings.MaxCreditsCeiling, smb.MaxCredits, "the credit ceiling");
            Check.Equal("PEPPERX_SMB_ACCOUNT_PASSWORD_SCAN_DEPT", SmbSettings.PasswordVariable("scan.dept"), "the password variable name");

            string[] names = new string[] { "PEPPERX_SMB_ENABLED", "PEPPERX_SMB_PORT", "PEPPERX_PUBLIC_SMB_PORT", "PEPPERX_SMB_MAX_DIALECT", "PEPPERX_SMB_ALLOW_GUEST", "PEPPERX_SMB_MAX_CREDITS", "PEPPERX_SMB_ACCOUNTS" };
            Dictionary<string, string?> previous = names.ToDictionary(n => n, Environment.GetEnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable("PEPPERX_SMB_ENABLED", "true");
                Environment.SetEnvironmentVariable("PEPPERX_SMB_PORT", "24245");
                Environment.SetEnvironmentVariable("PEPPERX_SMB_MAX_DIALECT", "3.0.2");
                Environment.SetEnvironmentVariable("PEPPERX_SMB_ALLOW_GUEST", "true");
                Environment.SetEnvironmentVariable("PEPPERX_SMB_MAX_CREDITS", "512");
                Environment.SetEnvironmentVariable("PEPPERX_SMB_ACCOUNTS", "scanner:1500:1500:2000;2001");
                PepperXSettings settings = new PepperXSettings();
                SettingsManager.ApplyEnvironmentOverrides(settings);
                Check.True(settings.Smb.Enabled, "PEPPERX_SMB_ENABLED");
                Check.Equal(24245, settings.Smb.Port, "PEPPERX_SMB_PORT");
                Check.Equal("3.0.2", settings.Smb.MaxDialect, "PEPPERX_SMB_MAX_DIALECT");
                Check.True(settings.Smb.AllowGuest, "PEPPERX_SMB_ALLOW_GUEST");
                Check.Equal(512, settings.Smb.MaxCredits, "PEPPERX_SMB_MAX_CREDITS");
                Check.Equal(1, settings.Smb.Accounts.Count, "PEPPERX_SMB_ACCOUNTS");
                Check.Equal(1500L, settings.Smb.Accounts[0].Uid, "account uid");
                Check.Equal(2, settings.Smb.Accounts[0].Groups.Count, "account groups");
                Check.Equal(24245, ServerSettingsResponse.FromSettings(settings, "n").Protocols.Single(p => p.Name == "SMB").PublicPort, "the listener's port when no public port is set");
                Environment.SetEnvironmentVariable("PEPPERX_PUBLIC_SMB_PORT", "10445");
                SettingsManager.ApplyEnvironmentOverrides(settings);
                ProtocolEndpoint endpoint = ServerSettingsResponse.FromSettings(settings, "n").Protocols.Single(p => p.Name == "SMB");
                Check.Equal(24245, endpoint.Port, "the listener keeps its port");
                Check.Equal(10445, endpoint.PublicPort, "PEPPERX_PUBLIC_SMB_PORT");
                Environment.SetEnvironmentVariable("PEPPERX_PUBLIC_SMB_PORT", "70000");
                Check.Throws<ArgumentException>(() => SettingsManager.ApplyEnvironmentOverrides(new PepperXSettings()), "an out-of-range public port is refused");
                Environment.SetEnvironmentVariable("PEPPERX_PUBLIC_SMB_PORT", null);
                Environment.SetEnvironmentVariable("PEPPERX_SMB_PORT", "70000");
                Check.Throws<ArgumentException>(() => SettingsManager.ApplyEnvironmentOverrides(new PepperXSettings()), "an out-of-range port in the environment is refused");
            }
            finally
            {
                foreach (KeyValuePair<string, string?> pair in previous) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
            return Task.CompletedTask;
        }

        private static async Task CopyRenameEditTreeAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);

            // Copy a tree in.
            await client.Share.Directories.CreateAsync("docs", ct).ConfigureAwait(false);
            await client.Share.Directories.CreateAsync("docs\\2026", ct).ConfigureAwait(false);
            byte[] big = new byte[3 * 1024 * 1024 + 17];
            new Random(8).NextBytes(big);
            await client.Share.Files.WriteAllBytesAsync("docs\\2026\\report.bin", big, ct).ConfigureAwait(false);
            await client.Share.Files.WriteAllBytesAsync("docs\\readme.txt", Bytes("first draft"), ct).ConfigureAwait(false);
            await client.Share.Files.WriteAllBytesAsync("empty.txt", new byte[0], ct).ConfigureAwait(false);

            byte[] back = await client.Share.Files.ReadAllBytesAsync("docs\\2026\\report.bin", ct).ConfigureAwait(false);
            Check.True(back.AsSpan().SequenceEqual(big), "a 3 MiB file reads back the same over SMB");
            byte[]? viaRest = await GetObjectAsync(server.Client, container, "docs/2026/report.bin", ct).ConfigureAwait(false);
            Check.True(viaRest != null && viaRest.AsSpan().SequenceEqual(big), "the same bytes over the object API after close");

            // Edit in place: a write in the middle, then an append, the way an editor saves a range.
            await client.WriteAtAsync("docs\\readme.txt", 6, Bytes("DRAFT"), ct).ConfigureAwait(false);
            await client.WriteAtAsync("docs\\readme.txt", 11, Bytes(" v2"), ct).ConfigureAwait(false);
            Check.Equal("first DRAFT v2", Text(await client.Share.Files.ReadAllBytesAsync("docs\\readme.txt", ct).ConfigureAwait(false)), "edits in place");

            // Rename a file, replace an existing one, and rename a folder with files in it.
            await client.Share.Files.RenameAsync("docs\\readme.txt", "docs\\README.md", false, ct).ConfigureAwait(false);
            await client.Share.Files.WriteAllBytesAsync("docs\\old.md", Bytes("old"), ct).ConfigureAwait(false);
            await ExpectStatusAsync(() => client.Share.Files.RenameAsync("docs\\README.md", "docs\\old.md", false, ct), NtStatus.ObjectNameCollision, "rename onto an existing name without replace").ConfigureAwait(false);
            await client.Share.Files.RenameAsync("docs\\README.md", "docs\\old.md", true, ct).ConfigureAwait(false);
            Check.Equal("first DRAFT v2", Text(await client.Share.Files.ReadAllBytesAsync("docs\\old.md", ct).ConfigureAwait(false)), "replace-if-exists renames over");
            await client.Share.Directories.RenameAsync("docs\\2026", "docs\\archive", false, ct).ConfigureAwait(false);
            Check.True(await client.Share.Metadata.ExistsAsync("docs\\archive\\report.bin", ct).ConfigureAwait(false), "a renamed folder keeps its files");
            Check.True(await GetObjectAsync(server.Client, container, "docs/archive/report.bin", ct).ConfigureAwait(false) != null, "the object key follows the rename");

            // List.
            OpenCifsClientDirectoryEntry[] entries = await client.Share.Directories.EnumerateAsync("docs", null, ct).ConfigureAwait(false);
            string[] names = entries.Select(e => e.FileName).Where(n => n != "." && n != "..").OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Check.Equal("archive,old.md", String.Join(",", names), "the folder lists its entries");
            OpenCifsClientDirectoryEntry archive = entries.First(e => e.FileName == "archive");
            Check.True(archive.IsDirectory, "a folder lists as a directory");
            OpenCifsClientFileMetadata meta = await client.Share.Metadata.GetAttributesAsync("docs\\archive\\report.bin", ct).ConfigureAwait(false);
            Check.Equal((ulong)big.Length, meta.EndOfFile, "the size");

            // Truncate, delete a file, refuse to delete a folder that is not empty, then delete it.
            await client.Share.Files.SetLengthAsync("docs\\old.md", 5, ct).ConfigureAwait(false);
            Check.Equal("first", Text(await client.Share.Files.ReadAllBytesAsync("docs\\old.md", ct).ConfigureAwait(false)), "truncated");
            await ExpectStatusAsync(() => client.Share.Directories.DeleteAsync("docs\\archive", ct), NtStatus.DirectoryNotEmpty, "a folder that is not empty").ConfigureAwait(false);
            await client.Share.Files.DeleteAsync("docs\\archive\\report.bin", ct).ConfigureAwait(false);
            await client.Share.Directories.DeleteAsync("docs\\archive", ct).ConfigureAwait(false);
            Check.False(await client.Share.Metadata.ExistsAsync("docs\\archive", ct).ConfigureAwait(false), "the folder is gone");
            Check.True(await GetObjectAsync(server.Client, container, "docs/archive/report.bin", ct).ConfigureAwait(false) == null, "the object is gone");
            await ExpectStatusAsync(() => client.Share.Files.ReadAllBytesAsync("nope.txt", ct), NtStatus.ObjectNameNotFound, "a missing file").ConfigureAwait(false);
            string tooLong = String.Join("\\", Enumerable.Repeat(new string('d', 200), 6));
            await ExpectStatusAsync(() => client.Share.Files.WriteAllBytesAsync(tooLong, Bytes("x"), ct), NtStatus.ObjectNameInvalid, "a path longer than Storage.MaxKeyBytes is a bad name, not a full disk").ConfigureAwait(false);
        }

        private static async Task DosAttributesAndTimesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await client.Share.Files.WriteAllBytesAsync("a.txt", Bytes("x"), ct).ConfigureAwait(false);

            DateTime written = new DateTime(2024, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            DateTime accessed = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            await client.Share.Metadata.SetBasicInfoAsync("a.txt", FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive, null, accessed, written, null, ct).ConfigureAwait(false);
            OpenCifsClientFileMetadata meta = await client.Share.Metadata.GetAttributesAsync("a.txt", ct).ConfigureAwait(false);
            Check.True((meta.FileAttributes & FileAttributes.Hidden) != 0, "Hidden kept");
            Check.True((meta.FileAttributes & FileAttributes.System) != 0, "System kept");
            Check.Equal(written, meta.LastWriteTimeUtc, "the last write time");
            Check.Equal(accessed, meta.LastAccessTimeUtc, "the last access time");
            Check.True(meta.CreationTimeUtc.HasValue, "a creation time");

            FileResolution resolved = await server.Server.FileSystem!.ResolveAsync(container, "a.txt", false, ct).ConfigureAwait(false);
            List<string> dos = resolved.Object.FileAttributes?.DosAttributes ?? new List<string>();
            Check.True(dos.Contains("Hidden") && dos.Contains("System"), "the object attributes carry the DOS names: " + String.Join(",", dos));
            Check.Equal(written, resolved.Object.FileAttributes?.ModifiedUtc, "the object modified time is the Windows last write time");

            // Read-only refuses writes until cleared.
            await client.Share.Metadata.SetBasicInfoAsync("a.txt", FileAttributes.ReadOnly, null, null, null, null, ct).ConfigureAwait(false);
            meta = await client.Share.Metadata.GetAttributesAsync("a.txt", ct).ConfigureAwait(false);
            Check.True((meta.FileAttributes & FileAttributes.ReadOnly) != 0, "ReadOnly kept");
            Check.True((meta.FileAttributes & FileAttributes.Hidden) == 0, "setting attributes replaces them");
            await client.Share.Metadata.SetBasicInfoAsync("a.txt", FileAttributes.Normal, null, null, null, null, ct).ConfigureAwait(false);

            // Folders report as directories, and the attributes survive a write.
            await client.Share.Directories.CreateAsync("dir", ct).ConfigureAwait(false);
            OpenCifsClientFileMetadata dir = await client.Share.Metadata.GetAttributesAsync("dir", ct).ConfigureAwait(false);
            Check.True(dir.IsDirectory && (dir.FileAttributes & FileAttributes.Directory) != 0, "a folder has the directory attribute");
        }

        private static Task WriteTimePrecisionAsync(CancellationToken ct)
        {
            // The clock of macOS has microseconds and that of Linux 100 ns, so the odd digit is given here.
            DateTime now = new DateTime(2026, 12, 26, 5, 20, 54, DateTimeKind.Utc).AddTicks(2245863);
            DateTime kept = now.AddTicks(-3);
            SmbOpenFile file = new SmbOpenFile();
            file.Open();
            Check.Equal(kept, file.NoteWrite(now, true)!.Value, "the time a background commit gives");
            Check.Equal(kept, file.ShownWriteTime(now.AddSeconds(2))!.Value, "the time shown before the commit");
            Check.Equal(kept, file.BeginCommit(now.AddSeconds(2)).ModifiedUtc!.Value, "the time the commit gives");
            file.NoteWrite(now.AddSeconds(2), true);
            Check.Equal(kept.AddSeconds(3), file.BeginCommit(now.AddSeconds(3)).ModifiedUtc!.Value, "the time of a commit after a later write");
            Check.Equal(DateTimeKind.Utc, file.BeginCommit(now.AddSeconds(3)).ModifiedUtc!.Value.Kind, "in UTC");
            return Task.CompletedTask;
        }

        private static async Task SizeDuringCloseAsync(CancellationToken ct)
        {
            // Linux takes the size of a listing for a file it has closed, and reads zeros past it: a listing that read the row
            // before the commit of a close and looked for buffered writes after it gave size 0.
            const int files = 30;
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient writer = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await using SmbTestClient reader = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await writer.Share.Directories.CreateAsync("many", ct).ConfigureAwait(false);
            int listings = 0;
            for (int round = 0; round < 4; round++)
            {
                List<OpenCifsClientOpenHandle> opens = new List<OpenCifsClientOpenHandle>();
                for (int i = 0; i < files; i++)
                {
                    OpenCifsClientOpenHandle open = await writer.OpenAsync(SmbTestClient.Native("many/r" + round + "-" + i), SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
                    await writer.Connection.WriteAsync(open, Bytes("content"), 0, ct).ConfigureAwait(false);
                    opens.Add(open);
                }
                Task closing = Task.Run(async () =>
                {
                    foreach (OpenCifsClientOpenHandle open in opens) await writer.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
                }, ct);
                bool last;
                do
                {
                    last = closing.IsCompleted;
                    OpenCifsClientDirectoryEntry[] entries = await reader.Share.Directories.EnumerateAsync("many", null, ct).ConfigureAwait(false);
                    listings++;
                    string wrong = String.Join(", ", entries.Where(e => e.FileName.StartsWith('r') && e.EndOfFile != 7).Select(e => e.FileName + "=" + e.EndOfFile));
                    Check.Equal("", wrong, "sizes in listing " + listings);
                }
                while (!last);
                await closing.ConfigureAwait(false);
            }

            FileCommitLog log = new FileCommitLog(4);
            long mark = log.Mark;
            log.Note(1);
            Check.True(log.Since(1, mark), "committed after the mark");
            Check.True(!log.Since(2, mark), "another file was not");
            Check.True(!log.Since(1, log.Mark), "nor since a later mark");
            for (long id = 10; id < 40; id++) log.Note(id);
            Check.True(!log.Since(1, mark), "an old commit is forgotten");
            Check.True(log.Since(39, log.Mark - 1), "a recent one is not");
        }

        private static async Task<DateTime> WriteTimeAsync(SmbTestClient client, OpenCifsClientOpenHandle open, CancellationToken ct)
        {
            byte[] basic = await client.Connection.QueryInfoAsync(open, FileInformationClass.BasicInformation, cancellationToken: ct).ConfigureAwait(false);
            return DateTime.FromFileTimeUtc(BitConverter.ToInt64(basic, 16));
        }

        private static async Task<long> AllocationAsync(SmbTestClient client, OpenCifsClientOpenHandle open, CancellationToken ct)
        {
            byte[] standard = await client.Connection.QueryInfoAsync(open, FileInformationClass.StandardInformation, cancellationToken: ct).ConfigureAwait(false);
            return BitConverter.ToInt64(standard, 0);
        }

        private static async Task WriteMovesTimeAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);

            OpenCifsClientOpenHandle open = await client.OpenAsync("times.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
            DateTime created = await WriteTimeAsync(client, open, ct).ConfigureAwait(false);
            await client.Connection.WriteAsync(open, Bytes("one"), 0, ct).ConfigureAwait(false);
            bool moved = await TestWait.UntilAsync(async () => await WriteTimeAsync(client, open, ct).ConfigureAwait(false) > created, ct, TimeSpan.FromSeconds(4)).ConfigureAwait(false);
            Check.True(moved, "a write moves LastWriteTime without a flush");
            DateTime shown = await WriteTimeAsync(client, open, ct).ConfigureAwait(false);
            await client.Connection.FlushAsync(open, ct).ConfigureAwait(false);
            Check.Equal(shown, await WriteTimeAsync(client, open, ct).ConfigureAwait(false), "a flush keeps the time that was shown");
            FileResolution resolved = await server.Server.FileSystem!.ResolveAsync(container, "times.txt", false, ct).ConfigureAwait(false);
            Check.True(Math.Abs((resolved.Object.FileAttributes!.ModifiedUtc!.Value - shown).TotalMilliseconds) < 1, "and the object has it");
            await client.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);

            // A time set on an open handle is not moved by that handle's later writes ([MS-FSA] 2.1.5.14.2).
            DateTime set = new DateTime(2024, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            open = await client.OpenAsync("times.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await client.Connection.WriteAsync(open, Bytes("two"), 0, ct).ConfigureAwait(false);
            await client.Connection.SetBasicInfoAsync(open, new FileBasicInformation { LastWriteTime = (ulong)set.ToFileTimeUtc() }, ct).ConfigureAwait(false);
            await client.Connection.WriteAsync(open, Bytes("three"), 0, ct).ConfigureAwait(false);
            await client.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
            Check.Equal(set, (await client.Share.Metadata.GetAttributesAsync("times.txt", ct).ConfigureAwait(false)).LastWriteTimeUtc, "a set time outlasts a write through the same open");
            Check.Equal("three", Text(await GetObjectAsync(server.Client, container, "times.txt", ct).ConfigureAwait(false)), "whose bytes are kept");
        }

        private static async Task AllocationSizeAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle open = await client.OpenAsync("disk.img", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
            Check.Equal(0L, await AllocationAsync(client, open, ct).ConfigureAwait(false), "an empty file has no allocation");
            await client.Connection.SetAllocationSizeAsync(open, 1000000, ct).ConfigureAwait(false);
            Check.Equal(1003520L, await AllocationAsync(client, open, ct).ConfigureAwait(false), "the requested allocation in clusters of 4096");
            await client.Connection.WriteAsync(open, Bytes("x"), 0, ct).ConfigureAwait(false);
            Check.Equal(1003520L, await AllocationAsync(client, open, ct).ConfigureAwait(false), "a write inside it keeps it");
            await client.Connection.SetAllocationSizeAsync(open, 0, ct).ConfigureAwait(false);
            Check.Equal(0L, await AllocationAsync(client, open, ct).ConfigureAwait(false), "an allocation of 0 truncates");
            await client.Connection.SetAllocationSizeAsync(open, 8192, ct).ConfigureAwait(false);
            await client.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
            open = await client.OpenAsync("disk.img", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            Check.Equal(0L, await AllocationAsync(client, open, ct).ConfigureAwait(false), "the last close frees what was not used");
            await client.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
        }

        private static async Task FolderTimesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            DateTime old = new DateTime(2024, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            foreach (string folder in new string[] { "box", String.Empty })
            {
                string prefix = folder.Length == 0 ? String.Empty : folder + "\\";
                if (folder.Length > 0) await client.Share.Directories.CreateAsync(folder, ct).ConfigureAwait(false);
                await MovesAsync("creating a file", () => client.Share.Files.WriteAllBytesAsync(prefix + "f", Bytes("x"), ct)).ConfigureAwait(false);
                await MovesAsync("creating a folder", () => client.Share.Directories.CreateAsync(prefix + "sub", ct)).ConfigureAwait(false);
                await MovesAsync("renaming a file", async () =>
                {
                    OpenCifsClientOpenHandle open = await client.OpenAsync(prefix + "f", SmbTestClient.ReadWrite | _DeleteAccess, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                    await client.Connection.SetRenameAsync(open, prefix + "g", false, ct).ConfigureAwait(false);
                    await client.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
                await MovesAsync("deleting a file", () => client.Share.Files.DeleteAsync(prefix + "g", ct)).ConfigureAwait(false);
                await MovesAsync("deleting a folder", () => client.Share.Directories.DeleteAsync(prefix + "sub", ct)).ConfigureAwait(false);

                async Task MovesAsync(string what, Func<Task> change)
                {
                    await SetAsync(folder).ConfigureAwait(false);
                    Check.Equal(old, await TimeAsync(folder).ConfigureAwait(false), "the folder '" + folder + "' keeps a set time");
                    await change().ConfigureAwait(false);
                    Check.True(await TimeAsync(folder).ConfigureAwait(false) > old, what + " moves the last write time of '" + folder + "'");
                }
            }

            async Task<OpenCifsClientOpenHandle> FolderAsync(string path)
            {
                return await client.OpenAsync(path, 0x00000180U, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct, Smb2OplockLevel.None, Smb2CreateOptions.DirectoryFile).ConfigureAwait(false);
            }

            async Task SetAsync(string path)
            {
                OpenCifsClientOpenHandle open = await FolderAsync(path).ConfigureAwait(false);
                await client.Connection.SetBasicInfoAsync(open, new FileBasicInformation { LastWriteTime = (ulong)old.ToFileTimeUtc() }, ct).ConfigureAwait(false);
                await client.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
            }

            async Task<DateTime> TimeAsync(string path)
            {
                OpenCifsClientOpenHandle open = await FolderAsync(path).ConfigureAwait(false);
                DateTime time = await WriteTimeAsync(client, open, ct).ConfigureAwait(false);
                await client.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
                return time;
            }
        }

        private static async Task CaseInsensitiveContainerAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string insensitive = await NewContainerAsync(server.Client, true, ct).ConfigureAwait(false);
            string sensitive = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, insensitive, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, sensitive, ct).ConfigureAwait(false);

            await using (SmbTestClient client = await ConnectAsync(server, insensitive, ct).ConfigureAwait(false))
            {
                await client.Share.Directories.CreateAsync("Reports", ct).ConfigureAwait(false);
                await client.Share.Files.WriteAllBytesAsync("Reports\\Q1.txt", Bytes("q1"), ct).ConfigureAwait(false);
                Check.Equal("q1", Text(await client.Share.Files.ReadAllBytesAsync("REPORTS\\q1.TXT", ct).ConfigureAwait(false)), "any case opens the file");
                await client.Share.Files.WriteAllBytesAsync("reports\\q1.txt", Bytes("Q1!"), ct).ConfigureAwait(false);
                OpenCifsClientDirectoryEntry[] entries = await client.Share.Directories.EnumerateAsync("Reports", null, ct).ConfigureAwait(false);
                string[] names = entries.Select(e => e.FileName).Where(n => n != "." && n != "..").ToArray();
                Check.Equal("Q1.txt", String.Join(",", names), "an overwrite in another case keeps one name, as first written");
                await client.Share.Files.RenameAsync("Reports\\Q1.txt", "Reports\\q1.txt", false, ct).ConfigureAwait(false);
                entries = await client.Share.Directories.EnumerateAsync("Reports", null, ct).ConfigureAwait(false);
                names = entries.Select(e => e.FileName).Where(n => n != "." && n != "..").ToArray();
                Check.Equal("q1.txt", String.Join(",", names), "a rename that changes only case is allowed");
            }

            await using (SmbTestClient client = await ConnectAsync(server, sensitive, ct).ConfigureAwait(false))
            {
                await client.Share.Files.WriteAllBytesAsync("Name.txt", Bytes("a"), ct).ConfigureAwait(false);
                await ExpectStatusAsync(() => client.Share.Files.ReadAllBytesAsync("NAME.TXT", ct), NtStatus.ObjectNameNotFound, "a case-sensitive container does not fold names").ConfigureAwait(false);
                await client.Share.Files.WriteAllBytesAsync("NAME.TXT", Bytes("b"), ct).ConfigureAwait(false);
                Check.Equal("a", Text(await client.Share.Files.ReadAllBytesAsync("Name.txt", ct).ConfigureAwait(false)), "two names that differ in case are two files");
            }
        }

        private static async Task ShareModesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient a = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await a.Share.Files.WriteAllBytesAsync("locked.docx", Bytes("doc"), ct).ConfigureAwait(false);

            OpenCifsClientOpenHandle held = await a.OpenAsync("locked.docx", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await ExpectStatusAsync(() => b.OpenAsync("locked.docx", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "an exclusive open refuses another").ConfigureAwait(false);
            await a.Connection.CloseAsync(held, false, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle after = await b.OpenAsync("locked.docx", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await b.Connection.CloseAsync(after, false, ct).ConfigureAwait(false);

            // Shared reads coexist; a writer is refused while a reader denies write.
            OpenCifsClientOpenHandle reader = await a.OpenAsync("locked.docx", SmbTestClient.ReadOnly, 0x1U, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle reader2 = await b.OpenAsync("locked.docx", SmbTestClient.ReadOnly, 0x1U, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await ExpectStatusAsync(() => b.OpenAsync("locked.docx", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "a writer while readers deny write").ConfigureAwait(false);
            await a.Connection.CloseAsync(reader, false, ct).ConfigureAwait(false);
            await b.Connection.CloseAsync(reader2, false, ct).ConfigureAwait(false);
        }

        private static async Task NfsStateAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient smb = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await smb.Share.Files.WriteAllBytesAsync("shared.dat", new byte[4096], ct).ConfigureAwait(false);
            FileSystemApiService files = server.Server.FileSystem!;
            long id = (await files.ResolveAsync(container, "shared.dat", false, ct).ConfigureAwait(false)).Object!.ObjectId;
            string instance = "warden-" + Guid.NewGuid().ToString("N");
            string token = (await files.RegisterInstanceAsync(instance, new FileStateInstanceRequest { Protocol = FileStateProtocolEnum.Nfs, Secret = new string('s', 32) }, ct).ConfigureAwait(false)).Token!;
            long sequence = 0;
            Task<FileNfsStateResult> Nfs(FileNfsStateOperationEnum operation, int access, int deny, ulong offset, ulong length)
            {
                return files.NfsStateAsync(instance, new FileNfsStateRequest
                {
                    Operation = operation,
                    Container = container,
                    ObjectId = id,
                    ClientId = instance + "|c",
                    Identity = "warden:t:c",
                    OpenId = instance + "|o",
                    OpenOwner = "c",
                    Access = access,
                    Deny = deny,
                    LockOwner = new FileNfsLockOwner { Caller = "c", Handle = "01" },
                    Ranges = length == 0 ? new List<FileStateRange>() : new List<FileStateRange> { new FileStateRange { Offset = offset, Length = length, Exclusive = true } },
                    Sequence = Interlocked.Increment(ref sequence)
                }, token, ct);
            }

            await Nfs(FileNfsStateOperationEnum.SetClient, 0, 0, 0, 0).ConfigureAwait(false);
            Check.Equal(FileNfsStateOutcomeEnum.Done, (await Nfs(FileNfsStateOperationEnum.AddOpen, 1, 2, 0, 0).ConfigureAwait(false)).Outcome, "an NFS open that denies writes");
            await ExpectStatusAsync(() => smb.OpenAsync("shared.dat", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "an SMB writer").ConfigureAwait(false);
            await ExpectStatusAsync(() => smb.OpenAsync("shared.dat", SmbTestClient.ReadOnly, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "an SMB reader that shares nothing").ConfigureAwait(false);
            OpenCifsClientOpenHandle reader = await smb.OpenAsync("shared.dat", SmbTestClient.ReadOnly, 0x1U, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await Nfs(FileNfsStateOperationEnum.RemoveOpen, 0, 0, 0, 0).ConfigureAwait(false);
            Check.Equal(FileNfsStateOutcomeEnum.Conflict, (await Nfs(FileNfsStateOperationEnum.AddOpen, 2, 0, 0, 0).ConfigureAwait(false)).Outcome, "an NFS writer against the SMB reader that shares reads");
            await smb.Connection.CloseAsync(reader, false, ct).ConfigureAwait(false);
            Check.Equal(FileNfsStateOutcomeEnum.Done, (await Nfs(FileNfsStateOperationEnum.AddOpen, 2, 0, 0, 0).ConfigureAwait(false)).Outcome, "an NFS writer after the close");

            OpenCifsClientOpenHandle writer = await smb.OpenAsync("shared.dat", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            Check.Equal(FileNfsStateOutcomeEnum.Done, (await Nfs(FileNfsStateOperationEnum.AcquireLock, 0, 0, 0, 100).ConfigureAwait(false)).Outcome, "an NFS lock");
            await ExpectStatusAsync(() => smb.Connection.LockAsync(writer, new Smb2LockElement[] { ExclusiveNow(50, 1) }, ct), NtStatus.LockNotGranted, "an SMB lock over it").ConfigureAwait(false);
            await ExpectStatusAsync(() => smb.Connection.WriteAsync(writer, new byte[] { 1 }, 10, ct), NtStatus.FileLockConflict, "an SMB write into it").ConfigureAwait(false);
            await smb.Connection.LockAsync(writer, new Smb2LockElement[] { ExclusiveNow(200, 10) }, ct).ConfigureAwait(false);
            Check.Equal(FileNfsStateOutcomeEnum.Conflict, (await Nfs(FileNfsStateOperationEnum.AcquireLock, 0, 0, 205, 1).ConfigureAwait(false)).Outcome, "an NFS lock over the SMB one");

            // An SMB lock that waits gets the bytes when the NFS client lets go.
            Task waiting = smb.Connection.LockAsync(writer, new Smb2LockElement[] { new Smb2LockElement { Offset = 50, Length = 1, Flags = Smb2LockFlags.ExclusiveLock } }, ct);
            await Task.Delay(300, ct).ConfigureAwait(false);
            Check.False(waiting.IsCompleted, "the SMB lock waits");
            await Nfs(FileNfsStateOperationEnum.SetLocks, 0, 0, 0, 0).ConfigureAwait(false);
            await waiting.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            await smb.Connection.CloseAsync(writer, false, ct).ConfigureAwait(false);
            await files.RemoveInstanceAsync(instance, FileStateProtocolEnum.Nfs, token, ct).ConfigureAwait(false);
        }

        private static async Task ByteRangeLocksAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient a = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await a.Share.Files.WriteAllBytesAsync("db.dat", new byte[4096], ct).ConfigureAwait(false);

            OpenCifsClientOpenHandle ha = await a.OpenAsync("db.dat", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle hb = await b.OpenAsync("db.dat", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await a.Connection.LockAsync(ha, new Smb2LockElement[] { new Smb2LockElement { Offset = 0, Length = 100, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } }, ct).ConfigureAwait(false);
            await ExpectStatusAsync(() => b.Connection.LockAsync(hb, new Smb2LockElement[] { new Smb2LockElement { Offset = 50, Length = 10, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } }, ct), NtStatus.LockNotGranted, "an overlapping lock").ConfigureAwait(false);
            await b.Connection.LockAsync(hb, new Smb2LockElement[] { new Smb2LockElement { Offset = 200, Length = 10, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } }, ct).ConfigureAwait(false);
            await ExpectStatusAsync(() => b.Connection.WriteAsync(hb, new byte[] { 1 }, 10, ct), NtStatus.FileLockConflict, "a write into another's locked range").ConfigureAwait(false);
            await a.Connection.CloseAsync(ha, false, ct).ConfigureAwait(false);
            await b.Connection.LockAsync(hb, new Smb2LockElement[] { new Smb2LockElement { Offset = 50, Length = 10, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } }, ct).ConfigureAwait(false);
            await b.Connection.CloseAsync(hb, false, ct).ConfigureAwait(false);
        }

        private static Smb2LockElement ExclusiveNow(ulong offset, ulong length)
        {
            return new Smb2LockElement { Offset = offset, Length = length, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately };
        }

        private static async Task FailedLockReleasesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient a = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle ha = await a.OpenAsync("ranges.db", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.OpenIf, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle hb = await b.OpenAsync("ranges.db", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await a.Connection.LockAsync(ha, new Smb2LockElement[] { ExclusiveNow(20, 10) }, ct).ConfigureAwait(false);

            // Ranges 0 and 10 are free and range 20 is held, so B gets none of the three.
            await ExpectStatusAsync(() => b.Connection.LockAsync(hb, new Smb2LockElement[] { ExclusiveNow(0, 10), ExclusiveNow(10, 10), ExclusiveNow(20, 10) }, ct), NtStatus.LockNotGranted, "a LOCK with one held range fails").ConfigureAwait(false);
            await a.Connection.LockAsync(ha, new Smb2LockElement[] { ExclusiveNow(0, 10) }, ct).ConfigureAwait(false);
            await a.Connection.LockAsync(ha, new Smb2LockElement[] { ExclusiveNow(10, 10) }, ct).ConfigureAwait(false);
            await a.Connection.CloseAsync(ha, false, ct).ConfigureAwait(false);
            await b.Connection.CloseAsync(hb, false, ct).ConfigureAwait(false);
        }

        private static async Task RenameWaitsForLeaseBreakAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            // A new share grants nothing until every controller has learned of it (FP13).
            await Task.Delay(PostgresqlCachingGrantIndex.NewShareWait, ct).ConfigureAwait(false);
            await using SmbTestClient a = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await a.Share.Files.WriteAllBytesAsync("draft.txt", Bytes("draft"), ct).ConfigureAwait(false);
            Smb2LeaseState rh = Smb2LeaseState.ReadCaching | Smb2LeaseState.HandleCaching;
            OpenCifsClientOpenHandle held = await a.Connection.OpenAsync(a.Tree, "draft.txt", SmbTestClient.ReadOnly, FileAttributes.Normal, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, Smb2CreateOptions.NonDirectoryFile, ct, Smb2OplockLevel.Lease, false, rh).ConfigureAwait(false);
            Check.Equal(rh, held.LeaseState, "client A holds a read and handle lease");
            OpenCifsClientOpenHandle renamer = await b.OpenAsync("draft.txt", SmbTestClient.ReadWrite | _DeleteAccess, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);

            Task rename = b.Connection.SetRenameAsync(renamer, "final.txt", false, ct);
            OpenCifsClientLeaseBreakNotification notice = await a.Connection.WaitForLeaseBreakAsync(ct).ConfigureAwait(false);
            Check.True((notice.NewLeaseState & Smb2LeaseState.HandleCaching) == 0, "the break takes handle caching away: " + notice.NewLeaseState);
            Check.True(notice.WasAcknowledged, "the acknowledgement is accepted while the rename waits");
            await rename.ConfigureAwait(false);
            await b.Connection.CloseAsync(renamer, false, ct).ConfigureAwait(false);
            await a.Connection.CloseAsync(held, false, ct).ConfigureAwait(false);
            Check.Equal("draft", Text(await b.Share.Files.ReadAllBytesAsync("final.txt", ct).ConfigureAwait(false)), "the file has its new name");
        }

        private static async Task DurableReconnectAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            // A new share grants nothing until every controller has learned of it (FP13).
            await Task.Delay(PostgresqlCachingGrantIndex.NewShareWait, ct).ConfigureAwait(false);
            using CuttableRelay relay = new CuttableRelay(Port(server));

            // SMB 2.1 asks for durable handles of version 1, which any client of the same account reclaims with a batch oplock.
            SmbTestClient lost = await SmbTestClient.ConnectAsync(relay.Port, container, _User, _Password, ct, SmbDialect.Smb21).ConfigureAwait(false);
            List<OpenCifsClientOpenHandle> handles = new List<OpenCifsClientOpenHandle>();
            for (int i = 0; i < _DurableHandles; i++)
            {
                OpenCifsClientOpenHandle open = await lost.Connection.OpenAsync(lost.Tree, "open-" + i + ".txt", SmbTestClient.ReadWrite, FileAttributes.Normal, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, Smb2CreateOptions.NonDirectoryFile, ct, Smb2OplockLevel.Batch, true).ConfigureAwait(false);
                Check.True(open.IsDurable, "handle " + i + " is durable");
                handles.Add(open);
            }
            await lost.Connection.WriteAsync(handles[0], Bytes("before"), 0, ct).ConfigureAwait(false);
            relay.Cut();

            // The last handle opened is asked for first: it is the last one the server lets go of.
            await using SmbTestClient again = await SmbTestClient.ConnectAsync(Port(server), container, _User, _Password, ct, SmbDialect.Smb21).ConfigureAwait(false);
            for (int i = handles.Count - 1; i >= 0; i--)
            {
                OpenCifsClientOpenHandle back = await again.Connection.ReconnectDurableOpenAsync(again.Tree, handles[i], ct).ConfigureAwait(false);
                if (i == 0) await again.Connection.WriteAsync(back, Bytes(" and after"), 6, ct).ConfigureAwait(false);
                await again.Connection.CloseAsync(back, false, ct).ConfigureAwait(false);
            }
            Check.Equal("before and after", Text(await GetObjectAsync(server.Client, container, "open-0.txt", ct).ConfigureAwait(false)), "a reclaimed handle keeps its unflushed write and takes more");
            await lost.DisposeAsync().ConfigureAwait(false);
        }

        private static async Task MaxCreditsAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using (SmbTestClient many = await ConnectAsync(server, container, ct).ConfigureAwait(false))
            {
                int credits = await many.Connection.RequestMaximumCreditsAsync(ct).ConfigureAwait(false);
                Check.True(credits > 1000, "the default allows thousands of waiting requests: " + credits);
            }
            FsApiReply reply = await SendAsync(server.Client, HttpMethod.Put, "/v1.0/admin/settings", "{\"SmbMaxCredits\":100}", ct).ConfigureAwait(false);
            Check.Equal(200, reply.Status, "SmbMaxCredits is accepted");
            Check.True(reply.Body.Contains("Smb.MaxCredits", StringComparison.Ordinal), "and reported as applied");
            await using (SmbTestClient few = await ConnectAsync(server, container, ct).ConfigureAwait(false))
            {
                int credits = await few.Connection.RequestMaximumCreditsAsync(ct).ConfigureAwait(false);
                Check.True(credits > 0 && credits <= 100, "a new connection has the new limit: " + credits);
            }
            reply = await SendAsync(server.Client, HttpMethod.Put, "/v1.0/admin/settings", "{\"SmbMaxCredits\":65536}", ct).ConfigureAwait(false);
            Check.Equal(400, reply.Status, "a value above 65535 is refused");
        }

        private static async Task DeleteOnCloseAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient a = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await ConnectAsync(server, container, ct).ConfigureAwait(false);

            // A temporary file with delete-on-close.
            OpenCifsClientOpenHandle temp = await a.OpenAsync("~$temp.tmp", SmbTestClient.ReadWrite | 0x00010000U, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct, Smb2OplockLevel.None, Smb2CreateOptions.NonDirectoryFile | Smb2CreateOptions.DeleteOnClose).ConfigureAwait(false);
            await a.Connection.WriteAsync(temp, Bytes("scratch"), 0, ct).ConfigureAwait(false);
            Check.True(await b.Share.Metadata.ExistsAsync("~$temp.tmp", ct).ConfigureAwait(false), "visible while open");
            await a.Connection.CloseAsync(temp, false, ct).ConfigureAwait(false);
            Check.False(await b.Share.Metadata.ExistsAsync("~$temp.tmp", ct).ConfigureAwait(false), "gone at close");
            Check.True(await GetObjectAsync(server.Client, container, "~$temp.tmp", ct).ConfigureAwait(false) == null, "no object left");

            // Delete-pending set on an open: the file goes at the last close.
            await a.Share.Files.WriteAllBytesAsync("pending.txt", Bytes("p"), ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle first = await a.OpenAsync("pending.txt", SmbTestClient.ReadWrite | 0x00010000U, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle second = await b.OpenAsync("pending.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await a.Connection.SetDeletePendingAsync(first, true, ct).ConfigureAwait(false);
            await a.Connection.CloseAsync(first, false, ct).ConfigureAwait(false);
            await b.Connection.CloseAsync(second, false, ct).ConfigureAwait(false);
            Check.False(await a.Share.Metadata.ExistsAsync("pending.txt", ct).ConfigureAwait(false), "gone after the last close");
        }

        private static async Task FlushCommitsAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct, s => s.Files.WriteBackMaxAgeMs = PepperX.Core.Settings.FilesSettings.MaxWriteBackAgeMs).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);

            OpenCifsClientOpenHandle open = await client.OpenAsync("ledger.csv", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
            await client.Connection.WriteAsync(open, Bytes("a,b,c\n"), 0, ct).ConfigureAwait(false);
            byte[]? before = await GetObjectAsync(server.Client, container, "ledger.csv", ct).ConfigureAwait(false);
            Check.True(before == null || before.Length == 0, "a buffered write is not committed before FLUSH (F22): saw " + Text(before));
            await client.Connection.FlushAsync(open, ct).ConfigureAwait(false);
            Check.Equal("a,b,c\n", Text(await GetObjectAsync(server.Client, container, "ledger.csv", ct).ConfigureAwait(false)), "FLUSH commits before it answers");

            await client.Connection.WriteAsync(open, Bytes("d,e,f\n"), 6, ct).ConfigureAwait(false);
            await client.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
            Check.Equal("a,b,c\nd,e,f\n", Text(await GetObjectAsync(server.Client, container, "ledger.csv", ct).ConfigureAwait(false)), "close commits before it answers");

            // An open with FILE_WRITE_THROUGH commits each write.
            OpenCifsClientOpenHandle through = await client.OpenAsync("journal.log", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct, Smb2OplockLevel.None, Smb2CreateOptions.NonDirectoryFile | Smb2CreateOptions.WriteThrough).ConfigureAwait(false);
            await client.Connection.WriteAsync(through, Bytes("entry"), 0, ct).ConfigureAwait(false);
            Check.Equal("entry", Text(await GetObjectAsync(server.Client, container, "journal.log", ct).ConfigureAwait(false)), "a write-through open commits each write");
            await client.Connection.CloseAsync(through, false, ct).ConfigureAwait(false);
        }

        private static async Task WriteThroughAlwaysAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct, s => s.Files.WriteBackMaxAgeMs = PepperX.Core.Settings.FilesSettings.MaxWriteBackAgeMs).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct, r => r.WriteThroughAlways = true).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle open = await client.OpenAsync("safe.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
            await client.Connection.WriteAsync(open, Bytes("committed"), 0, ct).ConfigureAwait(false);
            Check.Equal("committed", Text(await GetObjectAsync(server.Client, container, "safe.txt", ct).ConfigureAwait(false)), "WriteThroughAlways commits without FLUSH");
            await client.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
        }

        private static async Task ObjectWriteVisibleAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await PutObjectAsync(server.Client, container, "inbox/order-1.json", Bytes("{\"id\":1}"), ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            Check.Equal("{\"id\":1}", Text(await client.Share.Files.ReadAllBytesAsync("inbox\\order-1.json", ct).ConfigureAwait(false)), "an object written over REST reads over SMB");
            OpenCifsClientDirectoryEntry[] entries = await client.Share.Directories.EnumerateAsync("inbox", null, ct).ConfigureAwait(false);
            Check.True(entries.Any(e => e.FileName == "order-1.json"), "and lists");

            // A replace over REST is seen by the next SMB read.
            await PutObjectAsync(server.Client, container, "inbox/order-1.json", Bytes("{\"id\":2}"), ct).ConfigureAwait(false);
            Check.Equal("{\"id\":2}", Text(await client.Share.Files.ReadAllBytesAsync("inbox\\order-1.json", ct).ConfigureAwait(false)), "a replaced object reads anew");

            // The filesystem API sees an SMB write after close.
            await client.Share.Files.WriteAllBytesAsync("inbox\\order-2.json", Bytes("{\"id\":3}"), ct).ConfigureAwait(false);
            FileResolution resolved = await server.Server.FileSystem!.ResolveAsync(container, "inbox/order-2.json", false, ct).ConfigureAwait(false);
            Check.Equal(8L, resolved.Object.SizeBytes, "the filesystem API sees the committed size");
        }

        private static async Task GuestAccessAsync(CancellationToken ct)
        {
            // Guests off: a guest session is refused.
            await using (RestTestServer closed = await StartAsync(false, ct).ConfigureAwait(false))
            {
                string c = await NewContainerAsync(closed.Client, false, ct).ConfigureAwait(false);
                await NewShareAsync(closed.Server, c, ct, r => r.GuestAccess = SmbGuestAccessEnum.ReadWrite).ConfigureAwait(false);
                await ExpectFailureAsync(async () => { await using SmbTestClient g = await SmbTestClient.ConnectAsync(Port(closed), c, null, null, ct).ConfigureAwait(false); }, "a guest with Smb.AllowGuest off").ConfigureAwait(false);
            }

            await using RestTestServer server = await StartAsync(true, ct).ConfigureAwait(false);
            string readOnly = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            string readWrite = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            string none = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, readOnly, ct, r => { r.GuestAccess = SmbGuestAccessEnum.ReadOnly; r.Accounts = null; }).ConfigureAwait(false);
            await NewShareAsync(server.Server, readWrite, ct, r => { r.GuestAccess = SmbGuestAccessEnum.ReadWrite; r.Accounts = null; r.Encryption = SmbEncryptionEnum.Off; }).ConfigureAwait(false);
            Check.True(new SmbSettings().AllowGuest, "guests are allowed by default");
            await NewShareAsync(server.Server, none, ct, r => { r.Accounts = null; r.GuestAccess = SmbGuestAccessEnum.None; }).ConfigureAwait(false);
            await PutObjectAsync(server.Client, readOnly, "public.txt", Bytes("open"), ct).ConfigureAwait(false);

            await using (SmbTestClient guest = await SmbTestClient.ConnectAsync(Port(server), readOnly, null, null, ct).ConfigureAwait(false))
            {
                Check.Equal("open", Text(await guest.Share.Files.ReadAllBytesAsync("public.txt", ct).ConfigureAwait(false)), "a guest reads a read-only guest share");
                await ExpectStatusAsync(() => guest.Share.Files.WriteAllBytesAsync("new.txt", Bytes("x"), ct), NtStatus.AccessDenied, "a guest cannot write a read-only guest share").ConfigureAwait(false);
            }
            await using (SmbTestClient guest = await SmbTestClient.ConnectAsync(Port(server), readWrite, null, null, ct).ConfigureAwait(false))
            {
                await guest.Share.Files.WriteAllBytesAsync("drop.txt", Bytes("dropped"), ct).ConfigureAwait(false);
            }
            await using (SmbTestClient anyone = await SmbTestClient.ConnectAsync(Port(server), readWrite, "nobody-made-this", "any password", ct, encryption: false, signing: false).ConfigureAwait(false))
            {
                Check.Equal("dropped", Text(await anyone.Share.Files.ReadAllBytesAsync("drop.txt", ct).ConfigureAwait(false)), "any user name and password sign in");
            }
            await ExpectFailureAsync(async () => { await using SmbTestClient c = await SmbTestClient.ConnectAsync(Port(server), readWrite, _User, "wrong-password-here", ct).ConfigureAwait(false); }, "an account with a wrong password").ConfigureAwait(false);
            FileResolution dropped = await server.Server.FileSystem!.ResolveAsync(readWrite, "drop.txt", false, ct).ConfigureAwait(false);
            Check.Equal(server.Settings!.Smb.GuestUid, dropped.Object.FileAttributes?.Uid ?? -1, "a guest's file is owned by Smb.GuestUid");
            await ExpectFailureAsync(async () => { await using SmbTestClient g = await SmbTestClient.ConnectAsync(Port(server), none, null, null, ct).ConfigureAwait(false); }, "a guest on a share without guest access").ConfigureAwait(false);
            string log = await System.IO.File.ReadAllTextAsync(server.LogPath, ct).ConfigureAwait(false);
            Check.False(log.Contains("unknown account 'guest'", StringComparison.OrdinalIgnoreCase), "a guest sign-in is not logged as a refused account");
        }

        private static async Task AccessRefusalsAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            string other = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            string far = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            string readOnly = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await server.Server.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = "mallory", Password = "mallory-password" }, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, other, ct, r => r.Accounts = new List<string> { "mallory" }).ConfigureAwait(false);
            await NewShareAsync(server.Server, far, ct, r => r.ClientNetworks = new List<string> { "10.99.0.0/16" }).ConfigureAwait(false);
            await NewShareAsync(server.Server, readOnly, ct, r => r.ReadOnly = true).ConfigureAwait(false);
            await PutObjectAsync(server.Client, readOnly, "fixed.txt", Bytes("fixed"), ct).ConfigureAwait(false);

            await ExpectFailureAsync(async () => { await using SmbTestClient c = await SmbTestClient.ConnectAsync(Port(server), container, _User, "wrong-password-here", ct).ConfigureAwait(false); }, "a wrong password").ConfigureAwait(false);
            await ExpectFailureAsync(async () => { await using SmbTestClient c = await SmbTestClient.ConnectAsync(Port(server), container, "nobody", "whatever-password", ct).ConfigureAwait(false); }, "an unknown user").ConfigureAwait(false);
            await ExpectFailureAsync(async () => { await using SmbTestClient c = await ConnectAsync(server, other, ct).ConfigureAwait(false); }, "an account the share does not list").ConfigureAwait(false);
            await ExpectFailureAsync(async () => { await using SmbTestClient c = await ConnectAsync(server, far, ct).ConfigureAwait(false); }, "an address outside ClientNetworks").ConfigureAwait(false);
            await ExpectFailureAsync(async () => { await using SmbTestClient c = await ConnectAsync(server, "no-such-share", ct).ConfigureAwait(false); }, "an unknown share").ConfigureAwait(false);
            await using (SmbTestClient c = await ConnectAsync(server, readOnly, ct).ConfigureAwait(false))
            {
                Check.Equal("fixed", Text(await c.Share.Files.ReadAllBytesAsync("fixed.txt", ct).ConfigureAwait(false)), "a read-only share reads");
                await ExpectStatusAsync(() => c.Share.Files.WriteAllBytesAsync("fixed.txt", Bytes("changed"), ct), NtStatus.AccessDenied, "a read-only share refuses writes").ConfigureAwait(false);
                await ExpectStatusAsync(() => c.Share.Files.DeleteAsync("fixed.txt", ct), NtStatus.AccessDenied, "a read-only share refuses deletes").ConfigureAwait(false);
            }
            string log = await System.IO.File.ReadAllTextAsync(server.LogPath, ct).ConfigureAwait(false);
            Check.True(log.Contains("SMB session from", StringComparison.Ordinal) && log.Contains("refused", StringComparison.Ordinal), "refusals are logged");
        }

        private static async Task ShareRevokedAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            SmbShare share = await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await client.Share.Files.WriteAllBytesAsync("a.txt", Bytes("a"), ct).ConfigureAwait(false);
            (await SendAsync(server.Client, HttpMethod.Delete, "/v1.0/admin/smb/shares/" + share.Id, null, ct).ConfigureAwait(false)).Expect(204, "delete the share");
            await ExpectStatusAsync(() => client.Share.Files.ReadAllBytesAsync("a.txt", ct), NtStatus.NetworkNameDeleted, "a connected client after the share is deleted").ConfigureAwait(false);
            Check.True(await GetObjectAsync(server.Client, container, "a.txt", ct).ConfigureAwait(false) != null, "the files stay");
        }

        private static async Task NamedStreamsRefusedAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await client.Share.Files.WriteAllBytesAsync("photo.jpg", Bytes("jpeg"), ct).ConfigureAwait(false);
            await ExpectFailureAsync(() => client.Share.Files.WriteAllBytesAsync("photo.jpg:Zone.Identifier", Bytes("[ZoneTransfer]"), ct), "a named stream").ConfigureAwait(false);
            Check.Equal("jpeg", Text(await client.Share.Files.ReadAllBytesAsync("photo.jpg", ct).ConfigureAwait(false)), "the file is untouched");
        }

        private static async Task OwnerFromAccountAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await client.Share.Directories.CreateAsync("mine", ct).ConfigureAwait(false);
            await client.Share.Files.WriteAllBytesAsync("mine\\file.txt", Bytes("x"), ct).ConfigureAwait(false);
            FileResolution file = await server.Server.FileSystem!.ResolveAsync(container, "mine/file.txt", false, ct).ConfigureAwait(false);
            FileResolution folder = await server.Server.FileSystem!.ResolveAsync(container, "mine", false, ct).ConfigureAwait(false);
            Check.Equal(1000L, file.Object.FileAttributes?.Uid ?? -1, "a file is owned by the account uid");
            Check.Equal(1000L, folder.Object.FileAttributes?.Uid ?? -1, "a folder is owned by the account uid");
        }

        private static async Task AnalyticsRecordedAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await client.Share.Files.WriteAllBytesAsync("a.txt", Bytes("abc"), ct).ConfigureAwait(false);
            await client.Share.Files.ReadAllBytesAsync("a.txt", ct).ConfigureAwait(false);
            Check.True(server.Server.Smb!.ActiveConnectionCount >= 1, "an open connection counts");
            Check.True(server.Server.Analytics != null, "analytics runs");
            PepperX.Core.Analytics.AnalyticsSeriesHandle write = server.Server.Analytics!.Recorder.GetSeries(AnalyticsProtocolEnum.Smb, "WRITE");
            Check.False(write.IsOverflow, "the SMB WRITE series exists");
            Check.Equal(AnalyticsProtocolEnum.Smb, write.Protocol, "the series is SMB");
        }

        private static async Task TreeWriterAsync(CancellationToken ct)
        {
            // A server without Smb.Enabled: the writer starts its own listener.
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, false, false, false, null, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await using (IFileTreeWriter? writer = SmbFileTreeWriter.Create(server))
            {
                Check.NotNull(writer, "an SMB writer for a server with SMB records");
                Check.True(FileTreeWriters.All(server).Exists(w => w.Name == "smb"), "the SMB writer is registered");
                await writer!.MakeDirectoryAsync(container, "a", ct).ConfigureAwait(false);
                await writer.MakeDirectoryAsync(container, "a/b", ct).ConfigureAwait(false);
                await writer.WriteAsync(container, "a/b/one.txt", 0, Bytes("hello"), ct).ConfigureAwait(false);
                await writer.WriteAsync(container, "a/b/one.txt", 10, Bytes("tail"), ct).ConfigureAwait(false);
                await writer.WriteAsync(container, "a/two.txt", 0, Bytes("12345678"), ct).ConfigureAwait(false);
                await writer.TruncateAsync(container, "a/two.txt", 3, ct).ConfigureAwait(false);
                await writer.WriteAsync(container, "a/gone.txt", 0, Bytes("x"), ct).ConfigureAwait(false);
                await writer.RemoveAsync(container, "a/gone.txt", ct).ConfigureAwait(false);
            }
            byte[]? one = await GetObjectAsync(server.Client, container, "a/b/one.txt", ct).ConfigureAwait(false);
            Check.True(one != null && one.Length == 14 && Text(one).StartsWith("hello", StringComparison.Ordinal) && one[7] == 0, "a write past the end leaves a hole of zeros");
            Check.Equal("123", Text(await GetObjectAsync(server.Client, container, "a/two.txt", ct).ConfigureAwait(false)), "truncated");
            Check.True(await GetObjectAsync(server.Client, container, "a/gone.txt", ct).ConfigureAwait(false) == null, "removed");
            List<SmbShare> left = await server.Server.SmbShares!.ListAsync(ct).ConfigureAwait(false);
            Check.Equal(0, left.Count, "the writer removes its shares");
        }

        private static async Task SharesSurviveRestartAsync(CancellationToken ct)
        {
            string dbName = await PostgresTestFixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
            string root = StorageTestHelper.NewRoot();
            string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pepperx-smb-" + Guid.NewGuid().ToString("N") + ".log");
            using SyslogLogging.LoggingModule logging = new SyslogLogging.LoggingModule(logPath, SyslogLogging.FileLoggingMode.SingleLogFile, false);
            try
            {
                PepperXSettings settings = new PepperXSettings();
                settings.Database = TestEnvironment.SettingsFor(dbName);
                TestStorage.HostInProcess(settings, root);
                settings.Rest.Hostname = "127.0.0.1";
                settings.Rest.Port = FreePort();
                settings.S3.Enabled = false;
                settings.Websocket.Enabled = false;
                settings.Smb.Enabled = true;
                settings.Smb.Hostname = "127.0.0.1";
                settings.Smb.Port = FreePort();
                PepperXServer first = new PepperXServer(settings, logging);
                await first.StartAsync(ct).ConfigureAwait(false);
                string container = "smb-restart";
                try
                {
                    await CreateContainerAsync(settings, container, ct).ConfigureAwait(false);
                    await first.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = _User, Password = _Password }, ct).ConfigureAwait(false);
                    await NewShareAsync(first, container, ct).ConfigureAwait(false);
                }
                finally
                {
                    await first.StopAsync().ConfigureAwait(false);
                }
                PepperXServer second = new PepperXServer(settings, logging);
                await second.StartAsync(ct).ConfigureAwait(false);
                try
                {
                    Check.Equal(1, (await second.SmbShares!.ListAsync(ct).ConfigureAwait(false)).Count, "the share survives a restart");
                    await using SmbTestClient client = await SmbTestClient.ConnectAsync(settings.Smb.Port, container, _User, _Password, ct).ConfigureAwait(false);
                    await client.Share.Files.WriteAllBytesAsync("after.txt", Bytes("restart"), ct).ConfigureAwait(false);
                }
                finally
                {
                    await second.StopAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                await PostgresTestFixture.DropDatabaseAsync(dbName).ConfigureAwait(false);
                StorageTestHelper.Cleanup(root);
            }
        }

        private static async Task CreateContainerAsync(PepperXSettings settings, string container, CancellationToken ct)
        {
            using (HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + settings.Rest.Port) })
            using (HttpContent content = new StringContent("{\"Name\":\"" + container + "\"}", Encoding.UTF8, _Json))
            {
                HttpResponseMessage response = await http.PutAsync("/v1.0/containers", content, ct).ConfigureAwait(false);
                if ((int)response.StatusCode >= 300) throw new InvalidOperationException("Container create answered " + (int)response.StatusCode);
            }
        }

        private static Task<TwoNodeCluster> TwoNodesAsync(CancellationToken ct)
        {
            return TwoNodeCluster.StartAsync(settings =>
            {
                settings.Smb.Enabled = true;
                settings.Smb.Hostname = "127.0.0.1";
                settings.Smb.Port = FreePort();
                settings.Files.LockLeaseSeconds = _MinimumLeaseSeconds;
            }, ct);
        }

        private static async Task<string> TwoNodeShareAsync(TwoNodeCluster cluster, CancellationToken ct)
        {
            string container = "smb-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            await CreateContainerAsync(cluster.SettingsA, container, ct).ConfigureAwait(false);
            await cluster.NodeA.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = _User, Password = _Password }, ct).ConfigureAwait(false);
            await NewShareAsync(cluster.NodeA, container, ct).ConfigureAwait(false);
            // Node B learns of the share at its next refresh; refresh now.
            await cluster.NodeB.Smb!.RefreshAsync(ct).ConfigureAwait(false);
            return container;
        }

        private static async Task ShareModeAcrossNodesAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            string container = await TwoNodeShareAsync(cluster, ct).ConfigureAwait(false);
            await using SmbTestClient a = await SmbTestClient.ConnectAsync(cluster.SettingsA.Smb.Port, container, _User, _Password, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbTestClient.ConnectAsync(cluster.SettingsB.Smb.Port, container, _User, _Password, ct).ConfigureAwait(false);
            await a.Share.Files.WriteAllBytesAsync("budget.xlsx", Bytes("cells"), ct).ConfigureAwait(false);
            Check.Equal("cells", Text(await b.Share.Files.ReadAllBytesAsync("budget.xlsx", ct).ConfigureAwait(false)), "node B reads what node A wrote");

            OpenCifsClientOpenHandle held = await a.OpenAsync("budget.xlsx", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await ExpectStatusAsync(() => b.OpenAsync("budget.xlsx", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "an exclusive open on node A refuses node B").ConfigureAwait(false);
            await a.Connection.CloseAsync(held, false, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle after = await b.OpenAsync("budget.xlsx", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await ExpectStatusAsync(() => a.OpenAsync("budget.xlsx", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "and the other way").ConfigureAwait(false);
            await b.Connection.CloseAsync(after, false, ct).ConfigureAwait(false);

            // Byte-range locks across controllers.
            OpenCifsClientOpenHandle ha = await a.OpenAsync("budget.xlsx", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle hb = await b.OpenAsync("budget.xlsx", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await a.Connection.LockAsync(ha, new Smb2LockElement[] { new Smb2LockElement { Offset = 0, Length = 10, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } }, ct).ConfigureAwait(false);
            await ExpectStatusAsync(() => b.Connection.LockAsync(hb, new Smb2LockElement[] { new Smb2LockElement { Offset = 5, Length = 1, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } }, ct), NtStatus.LockNotGranted, "a lock on node A refuses node B").ConfigureAwait(false);
            await a.Connection.CloseAsync(ha, false, ct).ConfigureAwait(false);
            await b.Connection.CloseAsync(hb, false, ct).ConfigureAwait(false);
        }

        private static async Task OplockBreakAcrossNodesAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            string container = await TwoNodeShareAsync(cluster, ct).ConfigureAwait(false);
            // A new share grants nothing until every controller has learned of it (FP13).
            await Task.Delay(PostgresqlCachingGrantIndex.NewShareWait, ct).ConfigureAwait(false);
            await using SmbTestClient a = await SmbTestClient.ConnectAsync(cluster.SettingsA.Smb.Port, container, _User, _Password, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbTestClient.ConnectAsync(cluster.SettingsB.Smb.Port, container, _User, _Password, ct).ConfigureAwait(false);
            await a.Share.Files.WriteAllBytesAsync("cached.txt", Bytes("v1"), ct).ConfigureAwait(false);

            OpenCifsClientOpenHandle held = await a.OpenAsync("cached.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct, Smb2OplockLevel.Batch).ConfigureAwait(false);
            Check.True(held.OplockLevel == Smb2OplockLevel.Batch || held.OplockLevel == Smb2OplockLevel.Exclusive, "node A grants a batch or exclusive oplock: " + held.OplockLevel);

            // Node B's open waits while node A's client is asked to give the oplock up.
            Task<OpenCifsClientOpenHandle> open = b.OpenAsync("cached.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct);
            using (CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                wait.CancelAfter(TimeSpan.FromSeconds(30));
                OpenCifsClientOplockBreakNotification notice = await a.Connection.WaitForOplockBreakAsync(wait.Token).ConfigureAwait(false);
                Check.True(notice.NewOplockLevel == Smb2OplockLevel.LevelII || notice.NewOplockLevel == Smb2OplockLevel.None, "the break lowers the oplock: " + notice.NewOplockLevel);
            }
            OpenCifsClientOpenHandle second = await open.ConfigureAwait(false);
            await b.Connection.CloseAsync(second, false, ct).ConfigureAwait(false);
            await a.Connection.CloseAsync(held, false, ct).ConfigureAwait(false);
        }

        private static Task<SmbWatcher> WatchAsync(int port, string share, string folder, CancellationToken ct)
        {
            return SmbWatcher.StartAsync(port, share, folder, _User, _Password, ct);
        }

        private static async Task DeleteObjectAsync(HttpClient http, string container, string key, CancellationToken token)
        {
            HttpResponseMessage response = await http.DeleteAsync("/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), token).ConfigureAwait(false);
            if ((int)response.StatusCode >= 300) throw new InvalidOperationException("DELETE object " + key + " answered " + (int)response.StatusCode);
        }

        private static async Task CommandAsync(HttpClient http, string container, string key, string command, CancellationToken token, params string[] arguments)
        {
            string body = JsonSerializer.Serialize(new { Command = command, Arguments = arguments });
            FsApiReply reply = await SendAsync(http, HttpMethod.Post, "/v1.0/containers/" + container + "/command?key=" + Uri.EscapeDataString(key), body, token).ConfigureAwait(false);
            Check.True(reply.Status < 300, command + " answered " + reply.Status);
        }

        private static async Task NotifyOtherProtocolsAsync(CancellationToken ct)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, settings =>
            {
                settings.Smb.Enabled = true;
                settings.Smb.Hostname = "127.0.0.1";
                settings.Smb.Port = FreePort();
                NfsNodeSuite.EnableNfs(settings);
            }, ct).ConfigureAwait(false);
            await server.Server.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = _User, Password = _Password }, ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await NewContainerAsync(http, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct, request => request.Name = container + "-2").ConfigureAwait(false);
            await PutObjectAsync(http, container, "docs/old.txt", Bytes("old"), ct).ConfigureAwait(false);
            await using SmbWatcher watcher = await WatchAsync(Port(server), container, String.Empty, ct).ConfigureAwait(false);

            List<string> seen = await watcher.ExpectAsync("a REST write", () => PutObjectAsync(http, container, "docs/rest.txt", Bytes("1"), ct), ct, "Added docs\\rest.txt").ConfigureAwait(false);
            Check.True(!seen.Contains("Added docs"), "a folder that was there is not reported as new");
            await watcher.ExpectAsync("a REST replacement", () => PutObjectAsync(http, container, "docs/rest.txt", Bytes("22"), ct), ct, "Modified docs\\rest.txt").ConfigureAwait(false);
            await watcher.ExpectAsync("a write that makes its folders", () => PutObjectAsync(http, container, "new/deep/a.txt", Bytes("1"), ct), ct, "Added new", "Added new\\deep", "Added new\\deep\\a.txt").ConfigureAwait(false);
            await watcher.ExpectAsync("a delete that takes its folders", () => DeleteObjectAsync(http, container, "new/deep/a.txt", ct), ct, "Removed new\\deep\\a.txt", "Removed new\\deep", "Removed new").ConfigureAwait(false);

            AmazonS3Config config = new AmazonS3Config { ServiceURL = server.S3ServiceUrl, ForcePathStyle = true, AuthenticationRegion = "us-east-1" };
            using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config))
            {
                await watcher.ExpectAsync("an S3 upload", () => s3.PutObjectAsync(new PutObjectRequest { BucketName = container, Key = "docs/s3.txt", ContentBody = "s3" }, ct), ct, "Added docs\\s3.txt").ConfigureAwait(false);
                await watcher.ExpectAsync("an S3 copy", () => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = container, SourceKey = "docs/s3.txt", DestinationBucket = container, DestinationKey = "docs/copy.txt" }, ct), ct, "Added docs\\copy.txt").ConfigureAwait(false);
                await watcher.ExpectAsync("an S3 delete", () => s3.DeleteObjectAsync(container, "docs/s3.txt", ct), ct, "Removed docs\\s3.txt").ConfigureAwait(false);
            }

            await watcher.ExpectAsync("a data-type command", () => CommandAsync(http, container, "docs/tags", "SADD", ct, "a", "b"), ct, "Added docs\\tags").ConfigureAwait(false);
            await watcher.ExpectAsync("a second command", () => CommandAsync(http, container, "docs/tags", "SADD", ct, "c"), ct, "Modified docs\\tags").ConfigureAwait(false);

            NfsExport export = await server.Server.NfsExports!.CreateAsync(new NfsExportRequest { Name = container, ContainerName = container, ClientNetworks = new List<string> { "127.0.0.1" }, Squash = NfsSquashEnum.None }, ct).ConfigureAwait(false);
            await using (NfsTestMount nfs = await NfsTestMount.MountAsync("127.0.0.1", server.Settings!.Nfs.Port, server.Settings!.Nfs.MountPort, "/" + export.Name, 0, 0, ct).ConfigureAwait(false))
            {
                await watcher.ExpectAsync("an NFS create", () => nfs.CreateFileAsync("docs/nfs.txt", ct), ct, "Added docs\\nfs.txt").ConfigureAwait(false);
                await watcher.ExpectAsync("an NFS write and commit", async () =>
                {
                    await nfs.WriteAsync("docs/nfs.txt", 0, Bytes("nfs"), OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false);
                }, ct, "Modified docs\\nfs.txt").ConfigureAwait(false);
                await watcher.ExpectAsync("an NFS rename", () => nfs.RenameAsync("docs/nfs.txt", "docs/renamed.txt", ct), ct, "RenamedOldName docs\\nfs.txt", "RenamedNewName docs\\renamed.txt").ConfigureAwait(false);
                await watcher.ExpectAsync("an NFS folder", () => nfs.MakeDirectoryAsync("made", ct), ct, "Added made").ConfigureAwait(false);
                await watcher.ExpectAsync("an NFS folder rename", () => nfs.RenameAsync("made", "moved", ct), ct, "RenamedOldName made", "RenamedNewName moved").ConfigureAwait(false);
                await watcher.ExpectAsync("an NFS rmdir", () => nfs.RemoveDirectoryAsync("moved", ct), ct, "Removed moved").ConfigureAwait(false);
                await watcher.ExpectAsync("an NFS remove", () => nfs.RemoveAsync("docs/renamed.txt", ct), ct, "Removed docs\\renamed.txt").ConfigureAwait(false);
            }

            await using (SmbTestClient other = await SmbTestClient.ConnectAsync(Port(server), container + "-2", _User, _Password, ct).ConfigureAwait(false))
            {
                await watcher.ExpectAsync("a write through another share", () => other.Share.Files.WriteAllBytesAsync("docs\\share.txt", Bytes("s"), ct), ct, "Added docs\\share.txt").ConfigureAwait(false);
                await watcher.ExpectAsync("a delete through another share", () => other.Share.Files.DeleteAsync("docs\\share.txt", ct), ct, "Removed docs\\share.txt").ConfigureAwait(false);
            }
        }

        private static async Task NotifySharedFolderAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await NewContainerAsync(http, false, ct).ConfigureAwait(false);
            await PutObjectAsync(http, container, "team/plans/q1.txt", Bytes("1"), ct).ConfigureAwait(false);
            await PutObjectAsync(http, container, "other/x.txt", Bytes("x"), ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct, request => request.Path = "team").ConfigureAwait(false);
            await using SmbWatcher watcher = await WatchAsync(Port(server), container, String.Empty, ct).ConfigureAwait(false);
            List<string> seen = await watcher.ExpectAsync("writes in and beside the folder", async () =>
            {
                await PutObjectAsync(http, container, "other/y.txt", Bytes("y"), ct).ConfigureAwait(false);
                await PutObjectAsync(http, container, "teams.txt", Bytes("y"), ct).ConfigureAwait(false);
                await PutObjectAsync(http, container, "team/plans/q2.txt", Bytes("2"), ct).ConfigureAwait(false);
            }, ct, "Added plans\\q2.txt").ConfigureAwait(false);
            Check.True(seen.TrueForAll(line => line.EndsWith("plans\\q2.txt", StringComparison.Ordinal)), "only the shared folder is reported: " + String.Join(", ", seen));

            await watcher.ExpectAsync("a file that moves in", () => MoveAsync(http, container, "other/x.txt", "team/x.txt", ct), ct, "Added x.txt").ConfigureAwait(false);
            await watcher.ExpectAsync("a file that moves out", () => MoveAsync(http, container, "team/x.txt", "other/x.txt", ct), ct, "Removed x.txt").ConfigureAwait(false);
        }

        private static async Task MoveAsync(HttpClient http, string container, string from, string to, CancellationToken token)
        {
            string body = JsonSerializer.Serialize(new { SourcePath = from, TargetPath = to });
            FsApiReply reply = await SendAsync(http, HttpMethod.Post, "/v1.0/containers/" + container + "/fs/rename", body, token).ConfigureAwait(false);
            Check.True(reply.Status < 300, "rename answered " + reply.Status);
        }

        private static async Task NotifyOnceAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectAsync(server, container, ct).ConfigureAwait(false);
            await using SmbWatcher watcher = await WatchAsync(Port(server), container, String.Empty, ct).ConfigureAwait(false);
            List<string> seen = await watcher.ExpectAsync("a client's create and delete", async () =>
            {
                await client.Share.Files.WriteAllBytesAsync("mine.txt", Bytes("1"), ct).ConfigureAwait(false);
                await client.Share.Files.DeleteAsync("mine.txt", ct).ConfigureAwait(false);
                await PutObjectAsync(server.Client, container, "last.txt", Bytes("1"), ct).ConfigureAwait(false);
            }, ct, "Added last.txt").ConfigureAwait(false);
            // OQ10: a folder an object write made stays when a file client removes its last file, and goes with an object delete. The
            // client of another share, which hears of everything from the notifier, is told of the folder once, too.
            await NewShareAsync(server.Server, container, ct, request => request.Name = container + "-2").ConfigureAwait(false);
            await using (SmbWatcher second = await WatchAsync(Port(server), container + "-2", String.Empty, ct).ConfigureAwait(false))
            {
                await second.ExpectAsync("an object write in a new folder", () => PutObjectAsync(server.Client, container, "brief/a.txt", Bytes("1"), ct), ct, "Added brief", "Added brief\\a.txt").ConfigureAwait(false);
                List<string> told = await watcher.ExpectAsync("a client's delete of a folder's last file", async () =>
                {
                    await client.Share.Files.DeleteAsync("brief\\a.txt", ct).ConfigureAwait(false);
                    await PutObjectAsync(server.Client, container, "after.txt", Bytes("1"), ct).ConfigureAwait(false);
                }, ct, "Removed brief\\a.txt", "Added after.txt").ConfigureAwait(false);
                Check.False(told.Contains("Removed brief"), "the folder stays: " + String.Join(", ", told));
                bool heard = await TestWait.UntilAsync(() => Task.FromResult(second.Snapshot().Contains("Added after.txt")), ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                List<string> other = second.Snapshot();
                Check.True(heard && other.Contains("Removed brief\\a.txt"), "the other share hears of the delete: " + String.Join(", ", other));
                Check.Equal(1, other.Count(line => line == "Added brief"), "the folder appeared once, with the write: " + String.Join(", ", other));
                Check.False(other.Contains("Removed brief"), "and never went: " + String.Join(", ", other));
                await second.ExpectAsync("an object delete of a folder's last key", async () =>
                {
                    await PutObjectAsync(server.Client, container, "short/b.txt", Bytes("1"), ct).ConfigureAwait(false);
                    await DeleteObjectAsync(server.Client, container, "short/b.txt", ct).ConfigureAwait(false);
                }, ct, "Removed short\\b.txt", "Removed short").ConfigureAwait(false);
            }

            Check.Equal(1, seen.Count(line => line == "Added mine.txt"), "one Added: " + String.Join(", ", seen));
            Check.Equal(1, seen.Count(line => line == "Removed mine.txt"), "one Removed: " + String.Join(", ", seen));
        }

        private static async Task NotifyAcrossNodesAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            string container = await TwoNodeShareAsync(cluster, ct).ConfigureAwait(false);
            using HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + cluster.SettingsA.Rest.Port) };
            await using SmbWatcher watcher = await WatchAsync(cluster.SettingsB.Smb.Port, container, String.Empty, ct).ConfigureAwait(false);
            await watcher.ExpectAsync("a REST write on node A", () => PutObjectAsync(http, container, "new/a.txt", Bytes("1"), ct), ct, "Added new", "Added new\\a.txt").ConfigureAwait(false);
            await using (SmbTestClient a = await SmbTestClient.ConnectAsync(cluster.SettingsA.Smb.Port, container, _User, _Password, ct).ConfigureAwait(false))
            {
                await watcher.ExpectAsync("an SMB write on node A", () => a.Share.Files.WriteAllBytesAsync("new\\smb.txt", Bytes("s"), ct), ct, "Added new\\smb.txt").ConfigureAwait(false);
                await watcher.ExpectAsync("an SMB delete on node A", () => a.Share.Files.DeleteAsync("new\\smb.txt", ct), ct, "Removed new\\smb.txt").ConfigureAwait(false);
            }
            await watcher.ExpectAsync("a rename on node A", () => MoveAsync(http, container, "new", "renamed", ct), ct, "RenamedOldName new", "RenamedNewName renamed").ConfigureAwait(false);
            await watcher.ExpectAsync("a REST delete on node A", () => DeleteObjectAsync(http, container, "renamed/a.txt", ct), ct, "Removed renamed\\a.txt").ConfigureAwait(false);
            await watcher.ExpectAsync("a write on node A", () => PutObjectAsync(http, container, "brief/b.txt", Bytes("1"), ct), ct, "Added brief", "Added brief\\b.txt").ConfigureAwait(false);
            await watcher.ExpectAsync("a delete on node A that takes the folder", () => DeleteObjectAsync(http, container, "brief/b.txt", ct), ct, "Removed brief\\b.txt", "Removed brief").ConfigureAwait(false);
        }

        private static async Task LapsedInstanceServesAgainAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            string container = await TwoNodeShareAsync(cluster, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbTestClient.ConnectAsync(cluster.SettingsB.Smb.Port, container, _User, _Password, ct).ConfigureAwait(false);
            for (int round = 1; round <= 2; round++)
            {
                SmbTestClient a = await SmbTestClient.ConnectAsync(cluster.SettingsA.Smb.Port, container, _User, _Password, ct).ConfigureAwait(false);
                await a.Share.Files.WriteAllBytesAsync("lapsed.txt", Bytes("round " + round), ct).ConfigureAwait(false);
                await a.OpenAsync("lapsed.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                string instance = cluster.NodeA.Smb!.InstanceId;

                // The controller was too slow to renew; its next renewal finds the lease gone.
                await NfsCluster.ExecAsync(cluster, "UPDATE fs_state_instances SET expires_utc = now() - interval '1 second' WHERE instance_id = '" + instance + "';", ct).ConfigureAwait(false);
                int expected = round;
                bool again = await TestWait.UntilAsync(() => Task.FromResult(cluster.NodeA.Smb!.LapsedRestarts == expected && cluster.NodeA.Smb!.IsRunning), ct, TimeSpan.FromSeconds(_MinimumLeaseSeconds * 3)).ConfigureAwait(false);
                Check.True(again, "the listener started again after lapse " + round);
                Check.False(String.Equals(instance, cluster.NodeA.Smb!.InstanceId, StringComparison.Ordinal), "as a new instance");
                bool closed = false;
                try
                {
                    await a.Share.Files.ReadAllBytesAsync("lapsed.txt", ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    closed = true;
                }
                Check.True(closed, "the old connection, whose opens are no longer protected, was closed");
                try
                {
                    await a.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                }

                await using SmbTestClient fresh = await SmbTestClient.ConnectAsync(cluster.SettingsA.Smb.Port, container, _User, _Password, ct).ConfigureAwait(false);
                Check.Equal("round " + round, Text(await fresh.Share.Files.ReadAllBytesAsync("lapsed.txt", ct).ConfigureAwait(false)), "a new connection reads what was written");
                OpenCifsClientOpenHandle held = await fresh.OpenAsync("lapsed.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                await ExpectStatusAsync(() => b.OpenAsync("lapsed.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "its opens are held against the other controller").ConfigureAwait(false);
                await fresh.Connection.CloseAsync(held, false, ct).ConfigureAwait(false);
            }
        }

        private static async Task LapsedInstanceAloneAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(false, ct, settings => settings.Files.LockLeaseSeconds = _MinimumLeaseSeconds).ConfigureAwait(false);
            string container = await NewContainerAsync(server.Client, false, ct).ConfigureAwait(false);
            await NewShareAsync(server.Server, container, ct).ConfigureAwait(false);
            SmbTestClient old = await SmbTestClient.ConnectAsync(Port(server), container, _User, _Password, ct).ConfigureAwait(false);
            await old.Share.Files.WriteAllBytesAsync("lapsed.txt", Bytes("before"), ct).ConfigureAwait(false);
            await old.OpenAsync("lapsed.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            string instance = server.Server.Smb!.InstanceId;

            // A process that stood still for longer than the lease (a suspended machine) finds its instance expired.
            await server.Server.FileState!.Smb.UnregisterInstanceAsync(instance, ct).ConfigureAwait(false);
            bool again = await TestWait.UntilAsync(() => Task.FromResult(server.Server.Smb!.LapsedRestarts == 1 && server.Server.Smb!.IsRunning), ct, TimeSpan.FromSeconds(_MinimumLeaseSeconds * 3)).ConfigureAwait(false);
            Check.True(again, "the listener started again");
            Check.False(String.Equals(instance, server.Server.Smb!.InstanceId, StringComparison.Ordinal), "as a new instance");
            bool closed = false;
            try
            {
                await old.Share.Files.ReadAllBytesAsync("lapsed.txt", ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                closed = true;
            }
            Check.True(closed, "the old connection was closed");
            try
            {
                await old.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
            }

            await using SmbTestClient fresh = await SmbTestClient.ConnectAsync(Port(server), container, _User, _Password, ct).ConfigureAwait(false);
            Check.Equal("before", Text(await fresh.Share.Files.ReadAllBytesAsync("lapsed.txt", ct).ConfigureAwait(false)), "a new connection reads what was written");
            await fresh.OpenAsync("lapsed.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await using SmbTestClient other = await SmbTestClient.ConnectAsync(Port(server), container, _User, _Password, ct).ConfigureAwait(false);
            await ExpectStatusAsync(() => other.OpenAsync("lapsed.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "the new instance's opens are held").ConfigureAwait(false);
        }

        private static async Task KilledNodeReleasesAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            string container = await TwoNodeShareAsync(cluster, ct).ConfigureAwait(false);
            SmbTestClient a = await SmbTestClient.ConnectAsync(cluster.SettingsA.Smb.Port, container, _User, _Password, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbTestClient.ConnectAsync(cluster.SettingsB.Smb.Port, container, _User, _Password, ct).ConfigureAwait(false);
            await a.Share.Files.WriteAllBytesAsync("held.txt", Bytes("held"), ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle held = await a.OpenAsync("held.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await ExpectStatusAsync(() => b.OpenAsync("held.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "held by node A").ConfigureAwait(false);

            // Kill node A's SMB: it stops reaching the shared state, and its controller stops renewing leases.
            DateTime killed = DateTime.UtcNow;
            await cluster.NodeA.Smb!.AbortAsync().ConfigureAwait(false);
            await cluster.NodeA.FileState!.DisposeAsync().ConfigureAwait(false);
            await a.DisposeAsync().ConfigureAwait(false);
            await ExpectStatusAsync(() => b.OpenAsync("held.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "still held before the lease lapses").ConfigureAwait(false);

            // After the lease, node B's janitor releases node A's state.
            await TestWait.UntilUtcAsync(killed.AddSeconds(_MinimumLeaseSeconds + 1), ct).ConfigureAwait(false);
            bool released = await TestWait.UntilAsync(async () =>
            {
                await cluster.NodeB.FileState!.RunMaintenanceAsync(ct).ConfigureAwait(false);
                try
                {
                    OpenCifsClientOpenHandle open = await b.OpenAsync("held.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                    await b.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
                    return true;
                }
                catch (OpenCifsClientException)
                {
                    return false;
                }
            }, ct, TimeSpan.FromSeconds(_MinimumLeaseSeconds * 2)).ConfigureAwait(false);
            Check.True(released, "node A's exclusive open is released after its instance lease");
            Check.Equal("held", Text(await b.Share.Files.ReadAllBytesAsync("held.txt", ct).ConfigureAwait(false)), "the data is intact");
        }

        #endregion
    }
}

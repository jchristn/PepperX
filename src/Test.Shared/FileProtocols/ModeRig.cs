namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Settings;
    using PepperX.Core.Smb;
    using Test.Shared.Suites;

    /// <summary>
    /// One controller, in Durable or Memory mode, with one container reachable over REST, the filesystem API, data type commands, NFS,
    /// and SMB, whose answers are put in a form that does not depend on the mode: object IDs become numbers in order of appearance, and
    /// times, other identifiers, cursors, and stored hashes (a Durable file written in pieces has none) are left out. Two of them given the same operations must answer the same.
    /// </summary>
    public sealed class ModeRig : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The mode.
        /// </summary>
        public TestTargetEnum Mode { get; }

        /// <summary>
        /// The controller.
        /// </summary>
        public RestTestServer Server { get; }

        /// <summary>
        /// The filesystem API on the container.
        /// </summary>
        public FsApiClient Files { get; }

        /// <summary>
        /// The container over NFSv3.
        /// </summary>
        public NfsTestMount Nfs { get; }

        /// <summary>
        /// The container over SMB.
        /// </summary>
        public SmbTestClient Smb { get; }

        #endregion

        #region Private-Members

        private const string _Loopback = "127.0.0.1";
        private const string _User = "alice";
        private const string _Password = "correct-horse-battery";
        private static readonly HashSet<string> _LeftOut = new HashSet<string>(StringComparer.Ordinal)
        {
            "ContinuationToken", "Cookie", "Md5", "Sha256", "Etag", "ETag", "Version", "VersionId", "VersionSequence", "WriteVerifier", "ChangeCounter", "RequestId", "TotalMs", "ContainerId",
            "ContainerName", "StorageLocation", "ExtentId", "Id", "Timestamp", "LastUpdate"
        };
        private readonly Dictionary<long, int> _Objects = new Dictionary<long, int>();

        #endregion

        #region Constructors-and-Factories

        private ModeRig(TestTargetEnum mode, RestTestServer server, FsApiClient files, NfsTestMount nfs, SmbTestClient smb)
        {
            Mode = mode;
            Server = server;
            Files = files;
            Nfs = nfs;
            Smb = smb;
        }

        /// <summary>
        /// Start a controller with an empty container.
        /// </summary>
        /// <param name="mode">Mode.</param>
        /// <param name="container">More fields of the container's create request, as JSON without braces, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The rig.</returns>
        public static async Task<ModeRig> StartAsync(TestTargetEnum mode, string? container, CancellationToken token)
        {
            RestTestServer server = await RestTestServer.StartAsync(mode, false, false, false, false, settings =>
            {
                NfsNodeSuite.EnableNfs(settings);
                settings.Smb.Enabled = true;
                settings.Expiry.SweepIntervalSeconds = 5;
                settings.Smb.Hostname = _Loopback;
                settings.Smb.Port = NfsNodeSuite.FreePort();
            }, token).ConfigureAwait(false);
            try
            {
                FsApiClient files = await FsApiClient.CreateAsync(server.Client, container, token).ConfigureAwait(false);
                await server.Server.NfsExports!.CreateAsync(new NfsExportRequest { Name = files.Container, ContainerName = files.Container, ClientNetworks = new List<string> { _Loopback }, Squash = NfsSquashEnum.None }, token).ConfigureAwait(false);
                await server.Server.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = _User, Uid = 0, Gid = 0, Password = _Password }, token).ConfigureAwait(false);
                await server.Server.SmbShares!.CreateAsync(new SmbShareRequest { Name = files.Container, ContainerName = files.Container, ClientNetworks = new List<string> { _Loopback + "/32" }, Accounts = new List<string> { _User } }, token).ConfigureAwait(false);
                await server.Server.Smb!.RefreshAsync(token).ConfigureAwait(false);
                PepperXSettings settings = server.Settings!;
                NfsTestMount nfs = await NfsTestMount.MountAsync(_Loopback, settings.Nfs.Port, settings.Nfs.MountPort, "/" + files.Container, 0, 0, token).ConfigureAwait(false);
                SmbTestClient smb = await SmbTestClient.ConnectAsync(settings.Smb.Port, files.Container, _User, _Password, token).ConfigureAwait(false);
                return new ModeRig(mode, server, files, nfs, smb);
            }
            catch
            {
                await server.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Call the filesystem API and describe its answer.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="path">Path under the container's <c>/fs</c>.</param>
        /// <param name="json">Body, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer.</returns>
        public async Task<string> FsAsync(HttpMethod method, string path, string? json, CancellationToken token)
        {
            FsApiReply reply = await Files.SendAsync(method, path, json, token).ConfigureAwait(false);
            return Describe(reply);
        }

        /// <summary>
        /// Call a route of the container and describe its answer.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="path">Path under the container.</param>
        /// <param name="body">Body, or null.</param>
        /// <param name="json">Whether the body is JSON.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer.</returns>
        public async Task<string> RestAsync(HttpMethod method, string path, byte[]? body, bool json, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, "/v1.0/containers/" + Files.Container + path))
            {
                if (body != null)
                {
                    request.Content = new ByteArrayContent(body);
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(json ? "application/json" : "application/octet-stream");
                }
                return Describe(await FsApiReply.FromAsync(await Files.Http.SendAsync(request, token).ConfigureAwait(false), token).ConfigureAwait(false));
            }
        }

        /// <summary>
        /// Write an object over REST.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="data">Payload.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer.</returns>
        public Task<string> PutAsync(string key, byte[] data, CancellationToken token)
        {
            return RestAsync(HttpMethod.Put, "/object?key=" + Uri.EscapeDataString(key), data, false, token);
        }

        /// <summary>
        /// Delete an object over REST.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer.</returns>
        public Task<string> DeleteAsync(string key, CancellationToken token)
        {
            return RestAsync(HttpMethod.Delete, "/object?key=" + Uri.EscapeDataString(key), null, false, token);
        }

        /// <summary>
        /// Run a data type command.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="command">Command.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="arguments">Arguments after the key.</param>
        /// <returns>The answer.</returns>
        public Task<string> CommandAsync(string key, string command, CancellationToken token, params string[] arguments)
        {
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(new { Command = command, Arguments = arguments });
            return RestAsync(HttpMethod.Post, "/command?key=" + Uri.EscapeDataString(key), body, true, token);
        }

        /// <summary>
        /// Describe an NFS answer.
        /// </summary>
        /// <param name="call">The call.</param>
        /// <returns>Its status, with the size, kind, and link count when it has attributes.</returns>
        public static async Task<string> NfsAsync(Task<NfsTestResult> call)
        {
            NfsTestResult result = await call.ConfigureAwait(false);
            string text = result.Status.ToString();
            // A hash of one field and value ("f", "v") counts 2 bytes in Durable mode and 66 in Memory mode.
            ulong size = result.Attributes?.SizeBytes ?? 0;
            if (size == 66) size = 2;
            if (result.Attributes != null) text += " " + result.Attributes.FileType + " size " + (result.Attributes.FileType.ToString().Contains("Dir", StringComparison.OrdinalIgnoreCase) ? "-" : size) + " links " + result.Attributes.LinkCount;
            if (result.Data != null) text += " data " + Hash(result.Data);
            if (result.Names != null) text += " [" + String.Join(", ", result.Names) + "]";
            return text;
        }

        /// <summary>
        /// Describe an SMB answer: done, or the status it was refused with.
        /// </summary>
        /// <param name="call">The call; it answers what to say when it is done.</param>
        /// <returns>The answer.</returns>
        public static async Task<string> SmbAsync(Func<Task<string>> call)
        {
            try
            {
                return await call().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
            {
                return ex.GetType().Name + " " + ex.Message;
            }
        }

        /// <summary>
        /// The whole tree as file clients see it, and the keys as object clients see them.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One line per name and per key.</returns>
        public async Task<List<string>> TreeAsync(CancellationToken token)
        {
            List<string> lines = new List<string>();
            Queue<(string Path, string Id)> folders = new Queue<(string Path, string Id)>();
            folders.Enqueue((String.Empty, "root"));
            while (folders.Count > 0)
            {
                (string path, string id) = folders.Dequeue();
                FsApiReply page = await Files.GetAsync("/objects/" + id + "/entries?maxResults=1000&includeAttributes=true", token).ConfigureAwait(false);
                page.Expect(200, "list " + path);
                foreach (JsonElement entry in page.Json.GetProperty("Objects").EnumerateArray())
                {
                    string at = path.Length == 0 ? entry.GetProperty("Name").GetString()! : path + "/" + entry.GetProperty("Name").GetString();
                    string content = String.Empty;
                    if (entry.GetProperty("Kind").GetString() == "File")
                    {
                        using (HttpResponseMessage data = await Files.ReadAsync(entry.GetProperty("ObjectId").GetInt64(), null, null, token).ConfigureAwait(false))
                            content = " " + (int)data.StatusCode + " " + Hash(await data.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
                    }
                    lines.Add("file " + at + content + " " + Normal(entry));
                    if (entry.GetProperty("Kind").GetString() == "Directory") folders.Enqueue((at, entry.GetProperty("ObjectId").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)));
                }
            }
            using (HttpResponseMessage response = await Files.Http.GetAsync("/v1.0/containers/" + Files.Container + "/objects?maxResults=1000", token).ConfigureAwait(false))
            {
                FsApiReply keys = await FsApiReply.FromAsync(response, token).ConfigureAwait(false);
                foreach (JsonElement key in keys.Expect(200, "list keys").Json.GetProperty("Objects").EnumerateArray()) lines.Add("key " + Normal(key));
            }
            return lines;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await Smb.DisposeAsync().ConfigureAwait(false);
            await Nfs.DisposeAsync().ConfigureAwait(false);
            await Server.DisposeAsync().ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static string Hash(byte[] data)
        {
            return data.Length + "/" + Convert.ToHexString(SHA256.HashData(data)).Substring(0, 12);
        }

        private string Describe(FsApiReply reply)
        {
            if (reply.Json.ValueKind == JsonValueKind.Undefined) return reply.Status + (reply.Body.Length > 0 ? " " + Hash(Encoding.UTF8.GetBytes(reply.Body)) : String.Empty);
            return reply.Status + " " + Normal(reply.Json);
        }

        private int Alias(long objectId)
        {
            int number;
            if (!_Objects.TryGetValue(objectId, out number)) _Objects[objectId] = number = _Objects.Count + 1;
            return number;
        }

        private string Normal(JsonElement json)
        {
            JsonNode node = JsonNode.Parse(json.GetRawText())!;
            Clean(node);
            return Regex.Replace(node.ToJsonString(), "\\(object [0-9]+\\)", "(object)").Replace(Files.Container, "<container>", StringComparison.Ordinal).Replace("\\u0027this container\\u0027", "\\u0027<container>\\u0027", StringComparison.Ordinal);
        }

        private void Clean(JsonNode? node)
        {
            if (node is JsonArray array)
            {
                foreach (JsonNode? item in array) Clean(item);
                return;
            }
            if (node is not JsonObject map) return;
            // The size and content type of a data type value, which is not a file, are each mode's own (MEMORY_MODE.md); so is the
            // stored form of OBJECT ENCODING.
            map.Remove("EncodingHint");
            if (map["ValueType"] is JsonNode type && type.GetValue<string>() != "String")
            {
                foreach (string own in new string[] { "SizeBytes", "MemberBytes", "ContentType" }) map.Remove(own);
            }
            List<KeyValuePair<string, JsonNode?>> fields = new List<KeyValuePair<string, JsonNode?>>(map);
            fields.Sort((a, b) => String.CompareOrdinal(a.Key, b.Key));
            map.Clear();
            foreach (KeyValuePair<string, JsonNode?> field in fields)
            {
                if (_LeftOut.Contains(field.Key) || field.Key.EndsWith("Utc", StringComparison.Ordinal) || field.Value == null) continue;
                if ((field.Key.EndsWith("ObjectId", StringComparison.Ordinal) || field.Key == "ParentId") && field.Value.GetValueKind() == JsonValueKind.Number) map[field.Key] = "#" + Alias(field.Value.GetValue<long>());
                else
                {
                    Clean(field.Value);
                    map[field.Key] = field.Value;
                }
            }
        }

        #endregion
    }
}

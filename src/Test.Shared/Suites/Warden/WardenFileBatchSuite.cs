namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Deleting several files and folders at once, and reading them as one zip archive, through Warden (archive/FILE_PROTOCOLS_PLAN.md FP28):
    /// REST, WebSockets, and MCP, with the checks of tenant, container, and role.
    /// </summary>
    public static class WardenFileBatchSuite
    {
        private const string _SuiteId = "WardenFileBatch";
        private const string _All = "{\"Entries\":[{\"Path\":\"docs\"}]}";

        /// <summary>
        /// Build the suite (Durable target; retarget for Memory).
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(_SuiteId, "Batch delete and zip archives through Warden (FP28)", new List<TestCaseDescriptor>
            {
                Case("Rest", "REST: an administrator deletes and reads an archive under the container's own name; a viewer reads one only; another tenant finds nothing", RestAsync),
                Case("Container", "A credential of one container is refused in another, also with a delete's job ID", ContainerAsync),
                Case("Sockets", "WebSockets and MCP: a viewer is refused each operation, and an editor deletes", SocketsAsync),
                Case("ShareModes", "A tenant cannot turn off the share modes of files that others have open", ShareModesAsync),
                Case("Streamed", "A large archive arrives while it is written, and a broken one is seen to be broken", StreamedAsync)
            });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<WardenHarness, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_SuiteId, id, name, async ct =>
            {
                WardenHarnessOptions options = new WardenHarnessOptions { NodeTarget = TestTarget.Current };
                await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false)) await body(h, ct).ConfigureAwait(false);
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static async Task RestAsync(WardenHarness h, CancellationToken ct)
        {
            Tenant a = await h.TenantAsync("batch-a", ct).ConfigureAwait(false);
            Tenant b = await h.TenantAsync("batch-b", ct).ConfigureAwait(false);
            CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@batch-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
            CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@batch-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
            CredentialSecret other = await h.CredentialAsync(b.Id, "admin@batch-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
            await FillAsync(h, admin, "files", ct).ConfigureAwait(false);

            // The archive of the whole container has the name the tenant knows, not the one the node has.
            WardenRestReply zip = await SendAsync(h, viewer, HttpMethod.Post, "/files/fs/zip", "{\"Entries\":[{\"Path\":\"\"}]}", 200, ct).ConfigureAwait(false);
            Check.True(zip.Headers.Contains("filename=\"files.zip\"; filename*=UTF-8''files.zip", StringComparison.Ordinal), zip.Headers);
            using (ZipArchive read = new ZipArchive(new MemoryStream(zip.Bytes))) Check.Equal("docs/|docs/a|docs/sub/|docs/sub/b|keep", String.Join("|", read.Entries.Select(e => e.FullName)), "a viewer reads an archive");
            WardenRestReply missing = await SendAsync(h, viewer, HttpMethod.Post, "/files/fs/zip", "{\"Entries\":[{\"Path\":\"none\"}]}", 404, ct).ConfigureAwait(false);
            string backend = (await h.Server.Namespace!.ResolveAsync(a.Id, "files", ct).ConfigureAwait(false))!.BackendName;
            Check.False(missing.Body.Contains(backend, StringComparison.Ordinal) || zip.Headers.Contains(backend, StringComparison.Ordinal), "the node's name of the container stays inside: " + missing);

            long before = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
            await SendAsync(h, viewer, HttpMethod.Post, "/files/fs/delete", _All, 403, ct).ConfigureAwait(false);
            await h.ExpectAuditedAsync(viewer.Credential.Id, before, "a viewer's delete", ct).ConfigureAwait(false);
            await SendAsync(h, other, HttpMethod.Post, "/files/fs/delete", _All, 404, ct).ConfigureAwait(false);
            await SendAsync(h, other, HttpMethod.Post, "/files/fs/zip", _All, 404, ct).ConfigureAwait(false);
            await SendAsync(h, viewer, HttpMethod.Get, "/files/object?key=docs%2Fsub%2Fb", null, 200, ct).ConfigureAwait(false);

            string job = await DeleteAsync(h, admin, "files", ct).ConfigureAwait(false);
            await SendAsync(h, viewer, HttpMethod.Get, "/files/object?key=docs%2Fsub%2Fb", null, 404, ct).ConfigureAwait(false);
            await SendAsync(h, viewer, HttpMethod.Get, "/files/object?key=keep", null, 200, ct).ConfigureAwait(false);
            foreach (HttpMethod method in new HttpMethod[] { HttpMethod.Get, HttpMethod.Delete })
            {
                await SendAsync(h, admin, method, "/files/fs/delete/" + job, null, 200, ct).ConfigureAwait(false);
                await SendAsync(h, viewer, method, "/files/fs/delete/" + job, null, 403, ct).ConfigureAwait(false);
                await SendAsync(h, other, method, "/files/fs/delete/" + job, null, 404, ct).ConfigureAwait(false);
            }

            // Another tenant's container of the same name is another container, and does not know the job.
            await FillAsync(h, other, "files", ct).ConfigureAwait(false);
            await SendAsync(h, other, HttpMethod.Get, "/files/fs/delete/" + job, null, 404, ct).ConfigureAwait(false);
            await SendAsync(h, other, HttpMethod.Get, "/files/object?key=docs%2Fa", null, 200, ct).ConfigureAwait(false);
        }

        private static async Task ContainerAsync(WardenHarness h, CancellationToken ct)
        {
            Tenant a = await h.TenantAsync("batch-a", ct).ConfigureAwait(false);
            CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@batch-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
            await FillAsync(h, admin, "one", ct).ConfigureAwait(false);
            await FillAsync(h, admin, "two", ct).ConfigureAwait(false);
            string one = (await h.Server.Namespace!.ResolveAsync(a.Id, "one", ct).ConfigureAwait(false))!.Id;
            CredentialSecret editor = await h.CredentialAsync(a.Id, "editor@batch-a.example", BuiltInRoles.Editor, one, ct).ConfigureAwait(false);

            await SendAsync(h, editor, HttpMethod.Post, "/two/fs/delete", _All, 403, ct).ConfigureAwait(false);
            await SendAsync(h, editor, HttpMethod.Post, "/two/fs/zip", _All, 403, ct).ConfigureAwait(false);
            string job = await DeleteAsync(h, admin, "two", ct).ConfigureAwait(false);
            await SendAsync(h, editor, HttpMethod.Get, "/two/fs/delete/" + job, null, 403, ct).ConfigureAwait(false);
            await SendAsync(h, editor, HttpMethod.Get, "/one/fs/delete/" + job, null, 404, ct).ConfigureAwait(false);
            await SendAsync(h, editor, HttpMethod.Delete, "/one/fs/delete/" + job, null, 404, ct).ConfigureAwait(false);
            await DeleteAsync(h, editor, "one", ct).ConfigureAwait(false);
        }

        private static async Task SocketsAsync(WardenHarness h, CancellationToken ct)
        {
            Tenant a = await h.TenantAsync("batch-a", ct).ConfigureAwait(false);
            CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@batch-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
            CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@batch-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
            CredentialSecret editor = await h.CredentialAsync(a.Id, "editor@batch-a.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
            await FillAsync(h, admin, "files", ct).ConfigureAwait(false);
            string job = "{\"JobId\":\"" + await DeleteAsync(h, admin, "files", ct).ConfigureAwait(false) + "\"}";
            await FillAsync(h, admin, "files", ct).ConfigureAwait(false);

            await using (WardenWsClient refused = await WardenWsClient.ConnectAsync(h.WsUrl, WardenHarness.Headers(viewer), ct).ConfigureAwait(false))
            await using (WardenWsClient ws = await WardenWsClient.ConnectAsync(h.WsUrl, WardenHarness.Headers(editor), ct).ConfigureAwait(false))
            {
                foreach ((string operation, string body) in new (string, string)[] { ("FileDeleteRead", job), ("FileDeleteCancel", job), ("FileDelete", _All) })
                {
                    string request = "{\"RequestId\":\"$id\",\"Operation\":\"" + operation + "\",\"Container\":\"files\",\"Body\":" + body + "}";
                    Check.Equal(403, StatusOf(await refused.RequestAsync(request, ct).ConfigureAwait(false)), "a viewer's " + operation);
                    string answer = await ws.RequestAsync(request, ct).ConfigureAwait(false);
                    Check.Equal(200, StatusOf(answer), operation + ": " + answer);
                }
            }
            await SendAsync(h, viewer, HttpMethod.Get, "/files/object?key=docs%2Fa", null, 404, ct).ConfigureAwait(false);

            await FillAsync(h, admin, "files", ct).ConfigureAwait(false);
            WardenMcpHttpClient none = h.Mcp(WardenHarness.Headers(viewer));
            WardenMcpHttpClient mcp = h.Mcp(WardenHarness.Headers(editor));
            await none.InitializeAsync(ct).ConfigureAwait(false);
            await mcp.InitializeAsync(ct).ConfigureAwait(false);
            string jobId = job.Replace("JobId", "jobId", StringComparison.Ordinal).Replace("{", "{\"container\":\"files\",", StringComparison.Ordinal);
            foreach ((string tool, string arguments) in new (string, string)[] { ("pepperx_file_delete_read", jobId), ("pepperx_file_delete_cancel", jobId), ("pepperx_file_delete", "{\"container\":\"files\",\"paths\":[\"docs\"]}") })
            {
                Check.True(WardenMcpHttpClient.Failed(await none.CallAsync(tool, arguments, ct).ConfigureAwait(false)), "a viewer's " + tool);
                WardenRestReply answer = await mcp.CallAsync(tool, arguments, ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(answer), tool + ": " + answer);
            }
            await SendAsync(h, viewer, HttpMethod.Get, "/files/object?key=docs%2Fa", null, 404, ct).ConfigureAwait(false);
        }

        private static async Task ShareModesAsync(WardenHarness h, CancellationToken ct)
        {
            Tenant a = await h.TenantAsync("batch-a", ct).ConfigureAwait(false);
            CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@batch-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
            await FillAsync(h, admin, "files", ct).ConfigureAwait(false);
            string backend = (await h.Server.Namespace!.ResolveAsync(a.Id, "files", ct).ConfigureAwait(false))!.BackendName;
            string fs = h.Node.BaseUrl + "/v1.0/containers/" + backend + "/fs";
            WardenRestReply found = await h.HttpAsync(HttpMethod.Get, fs + "/resolve?path=keep", null, null, ct).ConfigureAwait(false);
            long id = 0;
            using (JsonDocument file = found.Json()) id = file.RootElement.GetProperty("Object").GetProperty("ObjectId").GetInt64();
            WardenRestReply client = await h.HttpAsync(HttpMethod.Post, fs + "/state/clients", null, Json("{\"ClientId\":\"laptop\",\"Protocol\":\"Smb\"}"), ct).ConfigureAwait(false);
            Check.Equal(201, client.Status, "client: " + client);
            WardenRestReply open = await h.HttpAsync(HttpMethod.Post, fs + "/state/opens", null, Json("{\"ObjectId\":" + id + ",\"ClientId\":\"laptop\",\"Access\":\"Both\",\"Deny\":\"Both\"}"), ct).ConfigureAwait(false);
            Check.Equal(201, open.Status, "open: " + open);

            foreach (string? named in new string?[] { null, "*", "laptop" })
            {
                Dictionary<string, string> headers = new Dictionary<string, string>(WardenHarness.Headers(admin));
                if (named != null) headers["X-PepperX-FS-Client"] = named;
                WardenRestReply write = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/files/object?key=keep", headers, Json("mine"), ct).ConfigureAwait(false);
                Check.Equal(409, write.Status, "a write that names '" + named + "': " + write);
            }
        }

        private static StringContent Json(string body)
        {
            return new StringContent(body, Encoding.UTF8, "application/json");
        }

        private static async Task StreamedAsync(WardenHarness h, CancellationToken ct)
        {
            if (TestTarget.Current == TestTargetEnum.Memory) return;
            Tenant a = await h.TenantAsync("batch-a", ct).ConfigureAwait(false);
            CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@batch-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
            await FillAsync(h, admin, "files", ct).ConfigureAwait(false);
            // Enough that the answer has begun when the next file fails.
            WardenRestReply first = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/files/object?key=docs%2Fa", WardenHarness.Headers(admin), new ByteArrayContent(RandomNumberGenerator.GetBytes(500 * 1024)), ct).ConfigureAwait(false);
            Check.True(first.Status < 300, "write: " + first);
            byte[] data = new byte[24 * 1024 * 1024];
            new Random(28).NextBytes(data);
            WardenRestReply put = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/files/object?key=docs%2Fz", WardenHarness.Headers(admin), new ByteArrayContent(data), ct).ConfigureAwait(false);
            Check.True(put.Status < 300, "write: " + put);
            WardenRestReply zip = await SendAsync(h, admin, HttpMethod.Post, "/files/fs/zip", _All, 200, ct).ConfigureAwait(false);
            using (ZipArchive read = new ZipArchive(new MemoryStream(zip.Bytes)))
            using (MemoryStream content = new MemoryStream())
            {
                await using (Stream entry = read.GetEntry("docs/z")!.Open()) await entry.CopyToAsync(content, ct).ConfigureAwait(false);
                Check.True(content.ToArray().AsSpan().SequenceEqual(data), "a large file");
            }

            foreach (string path in Directory.EnumerateFiles(h.Node.Settings!.Storage.Disk.RootDirectory, "*", SearchOption.AllDirectories))
            {
                if (new FileInfo(path).Length < 1024 * 1024) continue;
                using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) file.SetLength(file.Length / 2);
            }
            await Check.ThrowsAsync<HttpRequestException>(() => SendAsync(h, admin, HttpMethod.Post, "/files/fs/zip", _All, 200, ct), "an archive that was cut short").ConfigureAwait(false);
        }

        private static async Task FillAsync(WardenHarness h, CredentialSecret who, string container, CancellationToken ct)
        {
            WardenRestReply made = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", WardenHarness.Headers(who), "{\"Name\":\"" + container + "\"}", ct).ConfigureAwait(false);
            Check.True(made.Status == 201 || made.Status == 409, "create: " + made);
            foreach (string key in new string[] { "docs/a", "docs/sub/b", "keep" })
            {
                WardenRestReply put = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), WardenHarness.Headers(who), new StringContent(key, Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                Check.True(put.Status < 300, "write: " + put);
            }
        }

        private static async Task<string> DeleteAsync(WardenHarness h, CredentialSecret who, string container, CancellationToken ct)
        {
            WardenRestReply reply = await SendAsync(h, who, HttpMethod.Post, "/" + container + "/fs/delete", _All, 200, ct).ConfigureAwait(false);
            using (JsonDocument status = reply.Json())
            {
                Check.Equal(4L, status.RootElement.GetProperty("Deleted").GetInt64(), "two files and two folders: " + reply);
                return status.RootElement.GetProperty("JobId").GetString()!;
            }
        }

        private static async Task<WardenRestReply> SendAsync(WardenHarness h, CredentialSecret who, HttpMethod method, string path, string? json, int status, CancellationToken ct)
        {
            WardenRestReply reply = await h.RestAsync(method, "/v1.0/containers" + path, WardenHarness.Headers(who), json, ct).ConfigureAwait(false);
            Check.Equal(status, reply.Status, method + " " + path + ": " + (reply.Status == 200 ? "200" : reply.ToString()));
            return reply;
        }

        private static int StatusOf(string answer)
        {
            using (JsonDocument json = JsonDocument.Parse(answer)) return json.RootElement.GetProperty("StatusCode").GetInt32();
        }
    }
}

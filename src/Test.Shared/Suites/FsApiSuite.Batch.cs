namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// The routes that take several files and folders at once (archive/FILE_PROTOCOLS_PLAN.md FP28).
    /// </summary>
    public static partial class FsApiSuite
    {
        private static List<TestCaseDescriptor> BatchCases()
        {
            return new List<TestCaseDescriptor>
            {
                Case("T-FSAPI-26", "Delete: files and folders with everything in them, by path and by folder and name; what is not there is listed", async (fs, ct) =>
                {
                    foreach (string key in new string[] { "a/1", "a/b/2", "c/3", "c/4", "d", "\u00e9" }) await PutObjectAsync(fs, key, key, ct);
                    long c = (await fs.GetAsync("/resolve?path=c", ct)).Expect(200, "resolve").Json.GetProperty("Object").GetProperty("ObjectId").GetInt64();
                    FsApiReply reply = (await fs.PostAsync("/delete", "{\"Entries\":[{\"Path\":\"a\",\"ExpectKind\":\"Directory\"},{\"ParentId\":" + c + ",\"Name\":\"3\"},{\"Name\":\"missing\"},{\"Path\":\"d\",\"ExpectKind\":\"Directory\"},{\"PathBase64\":\"w6k=\"}]}", ct)).Expect(200, "delete");
                    Check.Equal("Completed", reply.Str("State"), "state");
                    Check.Equal(6L, reply.Long("Deleted"), "a, a/1, a/b, a/b/2, c/3, and the one by its bytes: " + reply.Body);
                    Check.Equal(2L, reply.Long("Failed"), "failed");
                    Check.Equal("d NotADirectory,missing NotFound", String.Join(",", reply.Json.GetProperty("Failures").EnumerateArray().Select(f => f.GetProperty("Path").GetString() + " " + f.GetProperty("Error").GetString()).OrderBy(f => f, StringComparer.Ordinal)), "failures");
                    Check.Equal("c,d", Names((await fs.GetAsync("/objects/root/entries", ct)).Expect(200, "list")), "what is left");
                    string job = "/delete/" + reply.Str("JobId");
                    Check.Equal(6L, (await fs.GetAsync(job, ct)).Expect(200, "read").Long("Deleted"), "its status can be read");
                    Check.Equal("Completed", (await fs.SendAsync(HttpMethod.Delete, job, null, ct)).Expect(200, "cancel one that has ended").Str("State"), "and is not changed");
                    FsApiClient other = await FsApiClient.CreateAsync(fs.Http, null, ct);
                    (await other.GetAsync(job, ct)).ExpectError(404, "NotFound", "another container's delete");
                    (await other.SendAsync(HttpMethod.Delete, job, null, ct)).ExpectError(404, "NotFound", "nor can it be stopped");
                }),

                Case("T-FSAPI-27", "Delete: a malformed request deletes nothing", async (fs, ct) =>
                {
                    await PutObjectAsync(fs, "a", "x", ct);
                    foreach (string bad in new string[] { "{}", "{\"Entries\":[]}", "{\"Entries\":[{\"Path\":\"a\"},{}]}", "{\"Entries\":[{\"Path\":\"a\"},{\"Path\":\"\"}]}", "{\"Entries\":[{\"Path\":\"a\"},{\"Path\":\"b\",\"Name\":\"b\"}]}", "{\"Entries\":[{\"Path\":\"a\"}],\"Force\":true}", "{\"Entries\":[{\"Path\":\"a\",\"ExpectKind\":\"Symlink\"}]}", "{\"Entries\":[" + String.Join(",", Enumerable.Repeat("{\"Path\":\"a\"}", 1001)) + "]}" })
                        (await fs.PostAsync("/delete", bad, ct)).Expect(400, bad.Length > 200 ? "more than 1000" : bad);
                    (await fs.PostAsync("/delete", "{\"Entries\":[{\"Path\":\"a\"},{\"Path\":\"b//c\"}]}", ct)).ExpectError(400, "InvalidKey", "a path that cannot be");
                    (await fs.GetAsync("/resolve?path=a", ct)).Expect(200, "still there");
                }),

                Case("T-FSAPI-28", "Delete: a long one answers 202, goes on, and stops when it is told to", async (fs, ct) =>
                {
                    // More names than Durable mode deletes in the 2 seconds that the call waits.
                    await FillAsync(fs, "big/f", 6000, ct);
                    await PutObjectAsync(fs, "keep", "x", ct);
                    FsApiReply started = (await fs.PostAsync("/delete", "{\"Entries\":[{\"Path\":\"big\"}]}", ct)).Expect(202, "goes on");
                    Check.Equal("Running", started.Str("State"), "state");
                    string job = "/delete/" + started.Str("JobId");
                    (await fs.SendAsync(HttpMethod.Delete, job, null, ct)).Expect(200, "stop");
                    FsApiReply ended = await EndedAsync(fs, job, ct);
                    Check.Equal("Cancelled", ended.Str("State"), "stopped");
                    long deleted = ended.Long("Deleted");
                    Check.True(deleted > 0 && deleted < 6000, "in the middle: " + deleted);
                    (await fs.GetAsync("/resolve?path=big", ct)).Expect(200, "the folder stays, with the rest");
                    FsApiReply again = (await fs.PostAsync("/delete", "{\"Entries\":[{\"Path\":\"big\"}]}", ct)).Expect(202, "the rest");
                    ended = await EndedAsync(fs, "/delete/" + again.Str("JobId"), ct);
                    Check.Equal("Completed", ended.Str("State"), "ended: " + ended.Body);
                    Check.Equal(6001L, deleted + ended.Long("Deleted"), "every name was counted once");
                    Check.Equal("keep", Names((await fs.GetAsync("/objects/root/entries", ct)).Expect(200, "list")), "what is left");
                }),

                Case("T-FSAPI-29", "Zip: files and folders, a hash is listed, and the file name of the answer", async (fs, ct) =>
                {
                    byte[] large = new byte[3 * 1024 * 1024];
                    new Random(28).NextBytes(large);
                    long id = await fs.NewFileAsync("d/large.bin", ct);
                    for (int at = 0; at < large.Length; at += 1024 * 1024) (await fs.WriteAsync(id, at, large.AsSpan(at, 1024 * 1024).ToArray(), true, ct)).Expect(200, "write");
                    await PutObjectAsync(fs, "d/a \"\u00e9\".txt", "hello", ct);
                    using (HttpContent command = new StringContent("{\"Command\":\"HSET\",\"Key\":\"d/hash\",\"Arguments\":[\"f\",\"v\"]}", Encoding.UTF8, "application/json"))
                        Check.Equal(200, (int)(await fs.Http.PostAsync("/v1.0/containers/" + fs.Container + "/command", command, ct)).StatusCode, "a hash");
                    using (HttpResponseMessage response = await ZipAsync(fs, "{\"Entries\":[{\"Path\":\"d\"}]}", ct))
                    {
                        Check.Equal(200, (int)response.StatusCode, "status");
                        Check.Equal("application/zip", response.Content.Headers.ContentType!.MediaType, "type");
                        Check.Equal("attachment; filename=\"d.zip\"; filename*=UTF-8''d.zip", Header(response, "Content-Disposition"), "name");
                        Check.True(response.Content.Headers.ContentLength == null, "its length is not known");
                        using (ZipArchive zip = new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync(ct))))
                        {
                            Check.Equal("d/|d/a \"\u00e9\".txt|d/large.bin|NOT INCLUDED.txt", String.Join("|", zip.Entries.Select(e => e.FullName)), "entries");
                            using (MemoryStream content = new MemoryStream())
                            {
                                await using (Stream entry = zip.GetEntry("d/large.bin")!.Open()) await entry.CopyToAsync(content, ct);
                                Check.True(content.ToArray().AsSpan().SequenceEqual(large), "content");
                            }
                            using (StreamReader note = new StreamReader(zip.GetEntry("NOT INCLUDED.txt")!.Open())) Check.True((await note.ReadToEndAsync(ct)).Contains("d/hash", StringComparison.Ordinal), "the hash is listed");
                        }
                    }
                    using (HttpResponseMessage response = await ZipAsync(fs, "{\"Entries\":[{\"Path\":\"d/a \\\"\u00e9\\\".txt\"}]}", ct))
                        Check.Equal("attachment; filename=\"a ___.txt.zip\"; filename*=UTF-8''a%20%22%C3%A9%22.txt.zip", Header(response, "Content-Disposition"), "a name that needs quoting");
                    (await fs.PostAsync("/zip", "{\"Entries\":[{\"Path\":\"none\"}]}", ct)).ExpectError(404, "NotFound", "missing");
                    (await fs.PostAsync("/zip", "{\"Entries\":[{\"Path\":\"d\",\"ExpectKind\":\"File\"}]}", ct)).ExpectError(409, "IsADirectory", "kind");
                    (await fs.PostAsync("/zip", "{\"Entries\":[]}", ct)).ExpectError(400, "BadRequest", "nothing");
                }),

                Case("T-FSAPI-30", "Zip: the body ends once, and the connection takes the next request", async (fs, ct) =>
                {
                    await PutObjectAsync(fs, "a", "hello", ct);
                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync(fs.Http.BaseAddress!.Host, fs.Http.BaseAddress.Port, ct);
                        const string body = "{\"Entries\":[{\"Path\":\"a\"}]}";
                        string root = "/v1.0/containers/" + fs.Container;
                        string sent = "POST " + root + "/fs/zip HTTP/1.1\r\nHost: x\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\n\r\n" + body
                            + "GET " + root + "/fs/resolve?path=a HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n";
                        NetworkStream stream = tcp.GetStream();
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(sent), ct);
                        using (MemoryStream all = new MemoryStream())
                        {
                            await stream.CopyToAsync(all, ct);
                            string text = Encoding.Latin1.GetString(all.ToArray());
                            int end = text.IndexOf("\r\n0\r\n\r\n", StringComparison.Ordinal);
                            Check.True(end > 0, "a last chunk");
                            Check.True(text.Substring(end + 7).StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "the next answer follows it at once: " + text.Substring(end + 7, Math.Min(200, text.Length - end - 7)));
                        }
                    }
                }),

                new TestCaseDescriptor(SuiteId, "T-FSAPI-31", "T-FSAPI-31 Zip: a file that cannot be read to its end breaks the connection", CutShortAsync)
            };
        }

        private static async Task CutShortAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(false, false, ct).ConfigureAwait(false))
            {
                FsApiClient fs = await FsApiClient.CreateAsync(server.Client, null, ct).ConfigureAwait(false);
                // Enough that the answer has begun when the next file fails.
                await PutObjectAsync(fs, "a", Convert.ToBase64String(RandomNumberGenerator.GetBytes(300 * 1024)), ct).ConfigureAwait(false);
                using (HttpContent content = new ByteArrayContent(new byte[6 * 1024 * 1024]))
                    (await fs.Http.PutAsync("/v1.0/containers/" + fs.Container + "/object?key=b", content, ct).ConfigureAwait(false)).EnsureSuccessStatusCode();
                int broken = 0;
                foreach (string path in Directory.EnumerateFiles(server.Settings!.Storage.Disk.RootDirectory, "*", SearchOption.AllDirectories))
                {
                    if (new FileInfo(path).Length < 1024 * 1024) continue;
                    using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) file.SetLength(file.Length / 2);
                    broken++;
                }
                Check.True(broken > 0, "the file's data was found");
                using (HttpResponseMessage response = await ZipAsync(fs, "{\"Entries\":[{\"Path\":\"a\"},{\"Path\":\"b\"}]}", ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)response.StatusCode, "it had begun");
                    await Check.ThrowsAsync<HttpRequestException>(() => response.Content.ReadAsByteArrayAsync(ct), "and is seen to be cut short").ConfigureAwait(false);
                }
                (await fs.GetAsync("/resolve?path=a", ct).ConfigureAwait(false)).Expect(200, "the server goes on");
            }
        }

        // Empty files, several requests at a time.
        private static async Task FillAsync(FsApiClient fs, string prefix, int count, CancellationToken ct)
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, (count + 99) / 100), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (part, token) =>
            {
                IEnumerable<string> keys = Enumerable.Range(part * 100, Math.Min(100, count - (part * 100))).Select(i => "{\"Command\":\"SET\",\"Key\":\"" + prefix + i.ToString("D6") + "\",\"Arguments\":[\"\"]}");
                using (HttpContent content = new StringContent("{\"Commands\":[" + String.Join(",", keys) + "]}", Encoding.UTF8, "application/json"))
                using (HttpResponseMessage response = await fs.Http.PostAsync("/v1.0/containers/" + fs.Container + "/transaction", content, token).ConfigureAwait(false))
                    if (!response.IsSuccessStatusCode) throw new InvalidOperationException("transaction: " + await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            }).ConfigureAwait(false);
        }

        private static async Task<FsApiReply> EndedAsync(FsApiClient fs, string job, CancellationToken ct)
        {
            for (int i = 0; i < 1200; i++)
            {
                FsApiReply status = (await fs.GetAsync(job, ct).ConfigureAwait(false)).Expect(200, "status");
                if (status.Str("State") != "Running" && status.Str("State") != "Queued") return status;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            throw new TimeoutException("The delete did not end.");
        }

        private static async Task<HttpResponseMessage> ZipAsync(FsApiClient fs, string json, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/v1.0/containers/" + fs.Container + "/fs/zip"))
            {
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                return await fs.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            }
        }
    }
}

namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// Boots an in-process server and verifies the native REST surface end to end.
    /// </summary>
    public static class RestApiSuite
    {

        /// <summary>
        /// Build the REST API suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestSuiteDescriptor("RestApi", "REST API", new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("RestApi", "Unavailable", "REST API (database unavailable)", _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable")
                });
            }

            return new TestSuiteDescriptor(
                suiteId: "RestApi",
                displayName: "REST API",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("RestApi", "Health", "Health endpoints respond", async ct =>
                    {
                        HttpResponseMessage root = await (await ClientAsync(ct)).GetAsync("/", ct);
                        Check.True(root.IsSuccessStatusCode, "GET / ok");
                        string body = await root.Content.ReadAsStringAsync(ct);
                        Check.True(body.Contains("PepperX", StringComparison.Ordinal), "product name present");
                    }),

                    new TestCaseDescriptor("RestApi", "ContainerCrud", "Container create, read, list, delete", async ct =>
                    {
                        string name = DbTest.NewContainerName();
                        HttpResponseMessage create = await (await ClientAsync(ct)).PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                        Check.Equal(HttpStatusCode.Created, create.StatusCode, "container created");

                        HttpResponseMessage read = await (await ClientAsync(ct)).GetAsync("/v1.0/containers/" + name, ct);
                        Check.True(read.IsSuccessStatusCode, "container read");

                        HttpResponseMessage list = await (await ClientAsync(ct)).GetAsync("/v1.0/containers", ct);
                        Check.True((await list.Content.ReadAsStringAsync(ct)).Contains(name, StringComparison.Ordinal), "container listed");

                        HttpResponseMessage delete = await (await ClientAsync(ct)).DeleteAsync("/v1.0/containers/" + name, ct);
                        Check.Equal(HttpStatusCode.NoContent, delete.StatusCode, "container deleted");
                    }),

                    new TestCaseDescriptor("RestApi", "MultipartUploads", "In-progress multipart uploads list and abort routes are wired", async ct =>
                    {
                        string name = DbTest.NewContainerName();
                        await (await ClientAsync(ct)).PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);

                        // A container with no uploads returns an empty, well-formed page (not a 404).
                        HttpResponseMessage list = await (await ClientAsync(ct)).GetAsync("/v1.0/containers/" + name + "/multipart-uploads", ct);
                        Check.True(list.IsSuccessStatusCode, "empty uploads list ok");
                        Check.True((await list.Content.ReadAsStringAsync(ct)).Contains("uploads", StringComparison.OrdinalIgnoreCase), "uploads page shape");

                        // Abort is idempotent: aborting an unknown upload succeeds (204).
                        HttpResponseMessage abort = await (await ClientAsync(ct)).DeleteAsync("/v1.0/containers/" + name + "/multipart-uploads/mpu_does_not_exist", ct);
                        Check.Equal(HttpStatusCode.NoContent, abort.StatusCode, "abort unknown upload is no-op");

                        // Listing uploads for a missing container is a 404.
                        HttpResponseMessage missing = await (await ClientAsync(ct)).GetAsync("/v1.0/containers/no-such-container-xyz/multipart-uploads", ct);
                        Check.Equal(HttpStatusCode.NotFound, missing.StatusCode, "missing container 404");

                        await (await ClientAsync(ct)).DeleteAsync("/v1.0/containers/" + name, ct);
                    }),

                    new TestCaseDescriptor("RestApi", "HeadContentLength", "HEAD on a string object sends the Content-Length a GET would", async ct =>
                    {
                        HttpClient client = await ClientAsync(ct);
                        string name = DbTest.NewContainerName();
                        await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                        try
                        {
                            await client.PutAsync("/v1.0/containers/" + name + "/object?key=h", new ByteArrayContent(Encoding.UTF8.GetBytes("hello world")), ct);
                            using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, "/v1.0/containers/" + name + "/object?key=h"))
                            using (HttpResponseMessage response = await client.SendAsync(head, ct))
                            {
                                Check.Equal(HttpStatusCode.OK, response.StatusCode, "HEAD 200");
                                Check.Equal(11L, response.Content.Headers.ContentLength ?? -1, "Content-Length is the object size");
                            }
                        }
                        finally
                        {
                            await client.DeleteAsync("/v1.0/containers/" + name + "?force=true", ct);
                        }
                    }),

                    new TestCaseDescriptor("RestApi", "UserMetadataRfc2047", "A user metadata value or content header that is not US-ASCII is sent RFC 2047 encoded on GET and HEAD (ASCII as stored); a raw PUT with an RFC 2047 encoded x-pepperx-user-* value (B or Q) stores it decoded; a malformed encoded word is stored as sent", async ct =>
                    {
                        HttpClient client = await ClientAsync(ct);
                        string name = DbTest.NewContainerName();
                        await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                        string obj = "/v1.0/containers/" + name + "/object?key=";
                        try
                        {
                            string title = "café ☕ 東京";
                            string encodedTitle = "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(title)) + "?=";
                            string disposition = "attachment; filename=\"résumé.txt\"";
                            string body = JsonSerializer.Serialize(new { DataBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("x")), UserMetadata = new Dictionary<string, string> { { "title", title }, { "plain", "ascii ok" } }, ContentDisposition = disposition });
                            Check.Equal(HttpStatusCode.Created, (await client.PostAsync(obj + "accent", Json(body), ct)).StatusCode, "JSON write 201");

                            HttpResponseMessage get = await client.GetAsync(obj + "accent", ct);
                            Check.Equal(encodedTitle, HeaderValue(get, "x-pepperx-user-title"), "GET sends the non-ASCII value RFC 2047 encoded");
                            Check.Equal("ascii ok", HeaderValue(get, "x-pepperx-user-plain"), "GET sends an ASCII value as stored");
                            Check.Equal("=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(disposition)) + "?=", HeaderValue(get, "Content-Disposition"), "GET sends a non-ASCII content header RFC 2047 encoded");
                            using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, obj + "accent"))
                            using (HttpResponseMessage headResponse = await client.SendAsync(head, ct))
                            {
                                Check.Equal(encodedTitle, HeaderValue(headResponse, "x-pepperx-user-title"), "HEAD sends the non-ASCII value RFC 2047 encoded");
                            }

                            // Raw PUT: B and Q encoded words are stored decoded; a malformed one is stored as sent.
                            using (HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, obj + "raw"))
                            {
                                put.Content = new ByteArrayContent(Encoding.UTF8.GetBytes("y"));
                                put.Headers.TryAddWithoutValidation("x-pepperx-user-title", encodedTitle);
                                put.Headers.TryAddWithoutValidation("x-pepperx-user-q", "=?utf-8?Q?caf=C3=A9_au_lait?=");
                                put.Headers.TryAddWithoutValidation("x-pepperx-user-split", "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("café")) + "?= =?UTF-8?Q?_=E2=98=95?=");
                                put.Headers.TryAddWithoutValidation("x-pepperx-user-bad", "=?UTF-8?B?not base64!?=");
                                put.Headers.TryAddWithoutValidation("x-pepperx-user-partly", "x =?UTF-8?B?Y2Fmw6k=?=");
                                Check.Equal(HttpStatusCode.Created, (await client.SendAsync(put, ct)).StatusCode, "raw PUT 201");
                            }

                            string metaBody = await (await client.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=raw", ct)).Content.ReadAsStringAsync(ct);
                            using (JsonDocument doc = JsonDocument.Parse(metaBody))
                            {
                                JsonElement user = doc.RootElement.GetProperty("UserMetadata");
                                Check.Equal(title, user.GetProperty("title").GetString(), "a B encoded value is stored decoded");
                                Check.Equal("café au lait", user.GetProperty("q").GetString(), "a Q encoded value is stored decoded");
                                Check.Equal("café ☕", user.GetProperty("split").GetString(), "adjacent encoded words are joined");
                                Check.Equal("=?UTF-8?B?not base64!?=", user.GetProperty("bad").GetString(), "a malformed encoded word is stored as sent");
                                Check.Equal("x =?UTF-8?B?Y2Fmw6k=?=", user.GetProperty("partly").GetString(), "a partly encoded value is stored as sent");
                            }

                            Check.Equal(encodedTitle, HeaderValue(await client.GetAsync(obj + "raw", ct), "x-pepperx-user-title"), "GET of the raw write returns it encoded again");
                        }
                        finally
                        {
                            await client.DeleteAsync("/v1.0/containers/" + name + "?force=true", ct);
                        }
                    }),

                    new TestCaseDescriptor("RestApi", "MultipartLifecycle","Multipart initiate, upload part, copy part, list parts, complete, and read over REST", async ct =>
                    {
                        HttpClient client = await ClientAsync(ct);
                        string name = DbTest.NewContainerName();
                        await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);

                        // A small source object for the copy-part step.
                        byte[] copied = Encoding.UTF8.GetBytes("COPIED");
                        await client.PutAsync("/v1.0/containers/" + name + "/object?key=src", new ByteArrayContent(copied), ct);

                        // Initiate.
                        HttpResponseMessage init = await client.PostAsync("/v1.0/containers/" + name + "/multipart-uploads?key=assembled&contentType=application/octet-stream", Json("{}"), ct);
                        Check.Equal(HttpStatusCode.Created, init.StatusCode, "initiate 201");
                        string uploadId = await JsonStringAsync(init, "UploadId", ct);
                        Check.True(uploadId.StartsWith("mpu_", StringComparison.Ordinal), "upload id returned");

                        // Part 1: a 5 MiB inline body (satisfies the non-final minimum part size).
                        byte[] part1 = new byte[5 * 1024 * 1024];
                        for (int i = 0; i < part1.Length; i++) part1[i] = 0x41;
                        HttpResponseMessage up1 = await client.PutAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts/1", new ByteArrayContent(part1), ct);
                        Check.Equal(HttpStatusCode.OK, up1.StatusCode, "upload part 1 200");
                        string etag1 = await JsonStringAsync(up1, "ETag", ct);

                        // Part 2 (last): copied from the source object via the copy-source header.
                        HttpRequestMessage copyReq = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts/2");
                        copyReq.Headers.TryAddWithoutValidation("x-pepperx-copy-source", name + "/src");
                        HttpResponseMessage up2 = await client.SendAsync(copyReq, ct);
                        Check.Equal(HttpStatusCode.OK, up2.StatusCode, "upload part 2 (copy) 200");
                        string etag2 = await JsonStringAsync(up2, "ETag", ct);

                        // List parts shows both.
                        HttpResponseMessage parts = await client.GetAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts", ct);
                        string partsBody = await parts.Content.ReadAsStringAsync(ct);
                        Check.True(partsBody.Contains("\"PartNumber\":1", StringComparison.Ordinal) && partsBody.Contains("\"PartNumber\":2", StringComparison.Ordinal), "both parts listed");

                        // Complete.
                        string completeBody = "{\"Parts\":[{\"PartNumber\":1,\"ETag\":\"" + etag1 + "\"},{\"PartNumber\":2,\"ETag\":\"" + etag2 + "\"}]}";
                        HttpResponseMessage complete = await client.PostAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/complete", Json(completeBody), ct);
                        Check.Equal(HttpStatusCode.OK, complete.StatusCode, "complete 200");

                        // Read the assembled object: 5 MiB of 'A' followed by "COPIED".
                        HttpResponseMessage obj = await client.GetAsync("/v1.0/containers/" + name + "/object?key=assembled", ct);
                        byte[] assembled = await obj.Content.ReadAsByteArrayAsync(ct);
                        Check.Equal(part1.Length + copied.Length, assembled.Length, "assembled length");
                        Check.Equal("COPIED", Encoding.UTF8.GetString(assembled, part1.Length, copied.Length), "assembled tail is the copied part");

                        await client.DeleteAsync("/v1.0/containers/" + name + "?force=true", ct);
                    }),

                    new TestCaseDescriptor("RestApi", "MultipartPartManagement", "Per-part metadata (with SHA-256) and discrete part deletion over REST", async ct =>
                    {
                        HttpClient client = await ClientAsync(ct);
                        string name = DbTest.NewContainerName();
                        await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);

                        HttpResponseMessage init = await client.PostAsync("/v1.0/containers/" + name + "/multipart-uploads?key=k", Json("{}"), ct);
                        string uploadId = await JsonStringAsync(init, "UploadId", ct);

                        await client.PutAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts/1", new ByteArrayContent(Encoding.UTF8.GetBytes("part-one")), ct);
                        await client.PutAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts/2", new ByteArrayContent(Encoding.UTF8.GetBytes("part-two")), ct);

                        // Single-part metadata carries both hashes.
                        HttpResponseMessage getPart = await client.GetAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts/1", ct);
                        Check.Equal(HttpStatusCode.OK, getPart.StatusCode, "get part 1 200");
                        string partBody = await getPart.Content.ReadAsStringAsync(ct);
                        Check.True(partBody.Contains("\"Md5\"", StringComparison.Ordinal) && partBody.Contains("\"Sha256\"", StringComparison.Ordinal), "part metadata carries md5 and sha256");

                        string listBody = await (await client.GetAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts", ct)).Content.ReadAsStringAsync(ct);
                        Check.True(listBody.Contains("\"PartNumber\":1", StringComparison.Ordinal) && listBody.Contains("\"PartNumber\":2", StringComparison.Ordinal), "both parts listed");

                        // Delete part 1 discretely; part 2 remains.
                        HttpResponseMessage del = await client.DeleteAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts/1", ct);
                        Check.Equal(HttpStatusCode.NoContent, del.StatusCode, "delete part 1 204");
                        Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts/1", ct)).StatusCode, "part 1 gone");
                        Check.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts/2", ct)).StatusCode, "part 2 remains");
                        Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts/99", ct)).StatusCode, "missing part 404");

                        await client.DeleteAsync("/v1.0/containers/" + name + "?force=true", ct);
                    }),

                    new TestCaseDescriptor("RestApi", "MultipartAbort", "An initiated upload lists, aborts, and then cannot complete over REST", async ct =>
                    {
                        HttpClient client = await ClientAsync(ct);
                        string name = DbTest.NewContainerName();
                        await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);

                        HttpResponseMessage init = await client.PostAsync("/v1.0/containers/" + name + "/multipart-uploads?key=pending", Json("{}"), ct);
                        string uploadId = await JsonStringAsync(init, "UploadId", ct);

                        string listed = await (await client.GetAsync("/v1.0/containers/" + name + "/multipart-uploads", ct)).Content.ReadAsStringAsync(ct);
                        Check.True(listed.Contains("pending", StringComparison.Ordinal), "in-progress upload listed");

                        HttpResponseMessage abort = await client.DeleteAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId, ct);
                        Check.Equal(HttpStatusCode.NoContent, abort.StatusCode, "abort 204");

                        string after = await (await client.GetAsync("/v1.0/containers/" + name + "/multipart-uploads", ct)).Content.ReadAsStringAsync(ct);
                        Check.False(after.Contains("pending", StringComparison.Ordinal), "upload gone after abort");

                        HttpResponseMessage complete = await client.PostAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/complete", Json("{\"Parts\":[]}"), ct);
                        Check.Equal(HttpStatusCode.NotFound, complete.StatusCode, "complete after abort 404");

                        await client.DeleteAsync("/v1.0/containers/" + name + "?force=true", ct);
                    }),

                    new TestCaseDescriptor("RestApi", "ContainerDeleteWithInProgressUpload", "Force-deleting a container purges its in-progress multipart uploads", async ct =>
                    {
                        HttpClient client = await ClientAsync(ct);
                        string name = DbTest.NewContainerName();
                        await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);

                        await client.PostAsync("/v1.0/containers/" + name + "/multipart-uploads?key=leftover", Json("{}"), ct);

                        // Previously this returned 500 due to the multipart_uploads -> containers foreign key.
                        HttpResponseMessage delete = await client.DeleteAsync("/v1.0/containers/" + name + "?force=true", ct);
                        Check.Equal(HttpStatusCode.NoContent, delete.StatusCode, "container deleted despite in-progress upload");

                        HttpResponseMessage gone = await client.GetAsync("/v1.0/containers/" + name, ct);
                        Check.Equal(HttpStatusCode.NotFound, gone.StatusCode, "container gone");
                    }),

                    new TestCaseDescriptor("RestApi", "ObjectLifecycle", "Object write, read (slashed key), metadata, delete", async ct =>
                    {
                        string name = DbTest.NewContainerName();
                        await (await ClientAsync(ct)).PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);

                        string key = Uri.EscapeDataString("a/b/c.bin");
                        HttpResponseMessage write = await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + name + "/object?key=" + key,
                            new StringContent("payload-data", Encoding.UTF8, "text/plain"), ct);
                        Check.Equal(HttpStatusCode.Created, write.StatusCode, "object written");

                        HttpResponseMessage read = await (await ClientAsync(ct)).GetAsync("/v1.0/containers/" + name + "/object?key=" + key, ct);
                        Check.Equal("payload-data", await read.Content.ReadAsStringAsync(ct), "payload round-trips");

                        HttpResponseMessage meta = await (await ClientAsync(ct)).GetAsync("/v1.0/containers/" + name + "/object/metadata?key=" + key, ct);
                        Check.True((await meta.Content.ReadAsStringAsync(ct)).Contains("a/b/c.bin", StringComparison.Ordinal), "metadata key present");

                        HttpResponseMessage delete = await (await ClientAsync(ct)).DeleteAsync("/v1.0/containers/" + name + "/object?key=" + key, ct);
                        Check.Equal(HttpStatusCode.NoContent, delete.StatusCode, "object deleted");

                        HttpResponseMessage gone = await (await ClientAsync(ct)).GetAsync("/v1.0/containers/" + name + "/object?key=" + key, ct);
                        Check.Equal(HttpStatusCode.NotFound, gone.StatusCode, "object gone");
                    }),

                    new TestCaseDescriptor("RestApi", "ContainerCache", "Container cache settings round-trip and reject bad input", async ct =>
                    {
                        string name = DbTest.NewContainerName();
                        await (await ClientAsync(ct)).PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);

                        // A container created without cache settings defaults to caching enabled (D9).
                        HttpResponseMessage get = await (await ClientAsync(ct)).GetAsync("/v1.0/containers/" + name + "/cache", ct);
                        Check.True(get.IsSuccessStatusCode, "cache settings served");
                        string body = await get.Content.ReadAsStringAsync(ct);
                        Check.True(body.Contains("\"Enabled\":true", StringComparison.Ordinal), "caching enabled by default");
                        Check.True(body.Contains("\"HitCount\"", StringComparison.Ordinal), "live statistics included");

                        // Replace the settings.
                        HttpResponseMessage put = await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + name + "/cache",
                            Json("{\"Enabled\":true,\"Policy\":\"FIFO\",\"MaxObjects\":321,\"MaxMemoryBytes\":0,\"EvictCount\":7,\"MaxCacheableObjectBytes\":2048}"), ct);
                        Check.True(put.IsSuccessStatusCode, "cache update accepted");
                        string updated = await put.Content.ReadAsStringAsync(ct);
                        Check.True(updated.Contains("\"Policy\":\"FIFO\"", StringComparison.Ordinal), "policy applied");
                        Check.True(updated.Contains("\"MaxObjects\":321", StringComparison.Ordinal), "capacity applied");

                        // The change is durable across reads.
                        HttpResponseMessage after = await (await ClientAsync(ct)).GetAsync("/v1.0/containers/" + name + "/cache", ct);
                        Check.True((await after.Content.ReadAsStringAsync(ct)).Contains("\"MaxObjects\":321", StringComparison.Ordinal), "cache change durable");

                        // Invalid input (evict > max objects) is rejected with 400.
                        HttpResponseMessage bad = await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + name + "/cache",
                            Json("{\"Enabled\":true,\"Policy\":\"LRU\",\"MaxObjects\":10,\"EvictCount\":100,\"MaxCacheableObjectBytes\":1048576}"), ct);
                        Check.Equal((int)HttpStatusCode.BadRequest, (int)bad.StatusCode, "invalid cache settings rejected with 400");

                        // A missing container is a 404.
                        HttpResponseMessage missing = await (await ClientAsync(ct)).GetAsync("/v1.0/containers/no-such-container-xyz/cache", ct);
                        Check.Equal((int)HttpStatusCode.NotFound, (int)missing.StatusCode, "missing container is 404");
                    }),

                    new TestCaseDescriptor("RestApi", "RespIndex", "A container's RESP index is assignable, unique, and clearable", async ct =>
                    {
                        // A random, per-invocation index: it is globally unique and the shared server DB is
                        // reused across cases (and the xUnit adapter runs each case twice), so a fixed value
                        // would collide with the other run.
                        int idx = Random.Shared.Next(1_000_000, int.MaxValue);
                        string a = DbTest.NewContainerName();
                        string b = DbTest.NewContainerName();
                        await (await ClientAsync(ct)).PutAsync("/v1.0/containers", Json("{\"Name\":\"" + a + "\"}"), ct);
                        await (await ClientAsync(ct)).PutAsync("/v1.0/containers", Json("{\"Name\":\"" + b + "\"}"), ct);

                        HttpResponseMessage assign = await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + a + "/resp-index", Json("{\"Index\":" + idx + "}"), ct);
                        Check.True(assign.IsSuccessStatusCode, "index assigned");
                        Check.True((await assign.Content.ReadAsStringAsync(ct)).Contains("\"RespDatabaseIndex\":" + idx, StringComparison.Ordinal), "index echoed on the container");

                        // The same index on another container conflicts.
                        HttpResponseMessage conflict = await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + b + "/resp-index", Json("{\"Index\":" + idx + "}"), ct);
                        Check.Equal((int)HttpStatusCode.Conflict, (int)conflict.StatusCode, "duplicate index is 409");

                        // A negative index is rejected.
                        HttpResponseMessage negative = await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + a + "/resp-index", Json("{\"Index\":-1}"), ct);
                        Check.Equal((int)HttpStatusCode.BadRequest, (int)negative.StatusCode, "negative index is 400");

                        // Clearing frees the index for another container.
                        HttpResponseMessage clear = await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + a + "/resp-index", Json("{\"Index\":null}"), ct);
                        Check.True(clear.IsSuccessStatusCode, "index cleared");
                        HttpResponseMessage reassign = await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + b + "/resp-index", Json("{\"Index\":" + idx + "}"), ct);
                        Check.True(reassign.IsSuccessStatusCode, "freed index reassignable");
                    }),

                    new TestCaseDescriptor("RestApi", "MultipartExpiryPerContainer", "Per-container multipart expiry is settable and drives an upload's expiry window", async ct =>
                    {
                        // Create a container with an explicit 3-day expiry; the response echoes it.
                        string a = DbTest.NewContainerName();
                        HttpResponseMessage createA = await (await ClientAsync(ct)).PutAsync(
                            "/v1.0/containers", Json("{\"Name\":\"" + a + "\",\"MultipartUploadExpiryDays\":3}"), ct);
                        Check.True(createA.IsSuccessStatusCode, "container created");
                        Check.True((await createA.Content.ReadAsStringAsync(ct)).Contains("\"MultipartUploadExpiryDays\":3", StringComparison.Ordinal), "expiry echoed on create");

                        // A container created without the field inherits: the serializer omits null-valued
                        // properties, so the field is absent (not written as null) on the response.
                        string b = DbTest.NewContainerName();
                        HttpResponseMessage createB = await (await ClientAsync(ct)).PutAsync("/v1.0/containers", Json("{\"Name\":\"" + b + "\"}"), ct);
                        Check.False((await createB.Content.ReadAsStringAsync(ct)).Contains("\"MultipartUploadExpiryDays\"", StringComparison.Ordinal), "unset expiry is omitted");

                        // The dedicated endpoint sets and clears the override.
                        HttpResponseMessage set = await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + b + "/multipart-expiry", Json("{\"Days\":10}"), ct);
                        Check.True(set.IsSuccessStatusCode, "expiry set");
                        Check.True((await set.Content.ReadAsStringAsync(ct)).Contains("\"MultipartUploadExpiryDays\":10", StringComparison.Ordinal), "set value echoed");

                        HttpResponseMessage clear = await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + b + "/multipart-expiry", Json("{\"Days\":null}"), ct);
                        Check.False((await clear.Content.ReadAsStringAsync(ct)).Contains("\"MultipartUploadExpiryDays\"", StringComparison.Ordinal), "cleared back to inherit (field omitted)");

                        // Behavior: an upload initiated in the 3-day container expires ~3 days after it starts.
                        HttpResponseMessage initiate = await (await ClientAsync(ct)).PostAsync(
                            "/v1.0/containers/" + a + "/multipart-uploads?key=big.bin", Json("{}"), ct);
                        Check.True(initiate.IsSuccessStatusCode, "upload initiated");

                        HttpResponseMessage list = await (await ClientAsync(ct)).GetAsync("/v1.0/containers/" + a + "/multipart-uploads?maxUploads=10", ct);
                        using (JsonDocument doc = JsonDocument.Parse(await list.Content.ReadAsStringAsync(ct)))
                        {
                            JsonElement upload = doc.RootElement.GetProperty("Uploads")[0];
                            DateTime initiated = upload.GetProperty("InitiatedUtc").GetDateTime();
                            DateTime expires = upload.GetProperty("ExpiresUtc").GetDateTime();
                            double days = (expires - initiated).TotalDays;
                            Check.True(days > 2.9 && days < 3.1, "upload window reflects the container's 3-day expiry (was " + days.ToString("0.00") + ")");
                        }
                    }),

                    new TestCaseDescriptor("RestApi", "Enumerate", "Object enumeration filters by label", async ct =>
                    {
                        string name = DbTest.NewContainerName();
                        await (await ClientAsync(ct)).PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                        await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + name + "/object?key=red", new StringContent("x"), ct);
                        await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + name + "/object?key=blue&", new StringContent("y"), ct);
                        await (await ClientAsync(ct)).PostAsync("/v1.0/containers/" + name + "/object?key=tagged",
                            Json("{\"ContentType\":\"text/plain\",\"Labels\":[\"special\"],\"DataBase64\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("z")) + "\"}"), ct);

                        HttpResponseMessage search = await (await ClientAsync(ct)).PostAsync("/v1.0/containers/" + name + "/objects/enumerate",
                            Json("{\"Labels\":[\"special\"]}"), ct);
                        string body = await search.Content.ReadAsStringAsync(ct);
                        Check.True(body.Contains("\"TotalRecords\":1", StringComparison.Ordinal), "label filter returns one");
                        Check.True(body.Contains("tagged", StringComparison.Ordinal), "correct object");
                    }),

                    new TestCaseDescriptor("RestApi", "RequestHistory", "Requests are captured", async ct =>
                    {
                        await (await ClientAsync(ct)).GetAsync("/v1.0/api/health", ct);
                        await Task.Delay(500, ct);
                        HttpResponseMessage list = await (await ClientAsync(ct)).GetAsync("/v1.0/api/request-history?pathContains=/v1.0/api/health", ct);
                        string body = await list.Content.ReadAsStringAsync(ct);
                        Check.True(body.Contains("\"TotalCount\":", StringComparison.Ordinal), "history page shape");
                    }),

                    new TestCaseDescriptor("RestApi", "OpenApi", "OpenAPI document is served", async ct =>
                    {
                        HttpResponseMessage spec = await (await ClientAsync(ct)).GetAsync("/openapi.json", ct);
                        Check.True(spec.IsSuccessStatusCode, "openapi served");
                        string body = await spec.Content.ReadAsStringAsync(ct);
                        Check.True(body.Contains("/v1.0/containers", StringComparison.Ordinal), "paths present");
                        Check.True(body.Contains("PepperX REST API", StringComparison.Ordinal), "title present");
                    }),

                    new TestCaseDescriptor("RestApi", "Cors", "CORS origin header is sent exactly once", async ct =>
                    {
                        // The dashboard fetches these two from a different origin. Watson's OpenAPI
                        // handler emits its own Access-Control-Allow-Origin, so adding ours as well
                        // produced "*, *" -- which browsers reject as a malformed origin list, and
                        // which curl and server-side clients never notice.
                        foreach (string path in new[] { "/openapi.json", "/v1.0/admin/stats" })
                        {
                            HttpResponseMessage response = await (await ClientAsync(ct)).GetAsync(path, ct);
                            Check.True(
                                response.Headers.TryGetValues("Access-Control-Allow-Origin", out IEnumerable<string>? origins),
                                "CORS header present on " + path);

                            List<string> values = new List<string>(origins!);
                            Check.Equal(1, values.Count, "single CORS origin header on " + path);
                            Check.Equal("*", values[0], "permissive CORS origin on " + path);
                        }
                    }),

                    new TestCaseDescriptor("RestApi", "CorsRequestedHeaders", "A preflight allows the headers the browser asks for, such as a gateway API key header", async ct =>
                    {
                        // The dashboard's API Explorer can send a gateway credential in any header (a
                        // Switchboard API key header, for example). The preflight must allow it, or the
                        // browser never sends the request.
                        HttpRequestMessage preflight = new HttpRequestMessage(HttpMethod.Options, "/v1.0/containers");
                        preflight.Headers.TryAddWithoutValidation("Origin", "http://localhost:3000");
                        preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "GET");
                        preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "x-gateway-key, authorization");
                        HttpResponseMessage response = await (await ClientAsync(ct)).SendAsync(preflight, ct);
                        string allowed = response.Headers.TryGetValues("Access-Control-Allow-Headers", out IEnumerable<string>? values) ? String.Join(",", values) : String.Empty;
                        Check.True(allowed.Contains("x-gateway-key", StringComparison.OrdinalIgnoreCase), "requested custom header allowed");
                        Check.True(allowed.Contains("x-pepperx-ttl-seconds", StringComparison.OrdinalIgnoreCase), "PepperX's own headers still allowed");

                        string fixedOnly = PepperX.Server.PepperXServer.AllowedHeaders(null);
                        Check.Equal(fixedOnly, PepperX.Server.PepperXServer.AllowedHeaders("Authorization, content-type"), "already-allowed headers are not repeated");
                        Check.Equal(fixedOnly + ", x-a", PepperX.Server.PepperXServer.AllowedHeaders("x-a, x-a, bad header, x\r\ny, " + new string('h', 129)), "only valid, new, distinct header names are added");
                    }),

                    new TestCaseDescriptor("RestApi", "ResponseHeaders", "Responses do not echo request headers", async ct =>
                    {
                        // Watson seeds responses with default headers that are request headers by
                        // nature. Echoing them back is not merely untidy: "Connection: close" on a
                        // keep-alive connection makes strict HTTP parsers reject the whole response
                        // (Node refused every object read with "Data after Connection: close"), and
                        // "Host" leaks the node's internal hostname to every caller.
                        HttpResponseMessage response = await (await ClientAsync(ct)).GetAsync("/v1.0/api/health", ct);

                        foreach (string header in new[] { "Accept", "Accept-Language", "Accept-Charset", "Cache-Control", "User-Agent" })
                        {
                            Check.False(response.Headers.Contains(header), "no echoed " + header + " header");
                        }
                    }),

                    new TestCaseDescriptor("RestApi", "ObjectFraming", "Object reads are length-declared and single-terminated", async ct =>
                    {
                        // The read path hand-rolled chunked framing and then returned null, so the
                        // typed-route wrapper appended a second terminator. curl tolerated the extra
                        // bytes; Node's parser rejected the response outright. A length-declared send
                        // avoids the whole class of problem, so the framing is asserted directly.
                        string container = DbTest.NewContainerName();
                        await (await ClientAsync(ct)).PutAsync("/v1.0/containers", Json("{\"Name\":\"" + container + "\"}"), ct);

                        byte[] payload = Encoding.UTF8.GetBytes("framing check payload");
                        using (ByteArrayContent content = new ByteArrayContent(payload))
                        {
                            await (await ClientAsync(ct)).PutAsync("/v1.0/containers/" + container + "/object?key=framed.bin", content, ct);
                        }

                        HttpResponseMessage read = await (await ClientAsync(ct)).GetAsync("/v1.0/containers/" + container + "/object?key=framed.bin", ct);
                        Check.True(read.IsSuccessStatusCode, "object read succeeded");
                        Check.Equal(false, read.Headers.TransferEncodingChunked ?? false, "response is not chunked");
                        Check.Equal((long)payload.Length, read.Content.Headers.ContentLength ?? -1, "content length declares the payload size");

                        byte[] received = await read.Content.ReadAsByteArrayAsync(ct);
                        Check.Equal(payload.Length, received.Length, "exactly the payload came back, with no trailing bytes");
                    }),

                    new TestCaseDescriptor("RestApi", "SettingsUpdate", "A settings update persists and reads back", async ct =>
                    {
                        // The update endpoint persists a partial change; only the supplied fields move.
                        // Verifying the read-back rather than the file keeps the test independent of where
                        // the node happens to store its settings.
                        HttpResponseMessage before = await (await ClientAsync(ct)).GetAsync("/v1.0/admin/settings", ct);
                        string beforeBody = await before.Content.ReadAsStringAsync(ct);
                        bool startedEnabled = beforeBody.Contains("\"RequestHistoryEnabled\":true", StringComparison.Ordinal);

                        // Flip retention to a distinctive value and toggle checksum verification.
                        HttpResponseMessage put = await (await ClientAsync(ct)).PutAsync(
                            "/v1.0/admin/settings",
                            Json("{\"RequestHistoryRetentionDays\":99,\"VerifyChecksumOnRead\":true,\"LogMinimumSeverity\":\"Warn\"}"),
                            ct);
                        Check.True(put.IsSuccessStatusCode, "update accepted");

                        string updated = await put.Content.ReadAsStringAsync(ct);
                        Check.True(updated.Contains("\"RequestHistoryRetentionDays\":99", StringComparison.Ordinal), "retention changed");
                        Check.True(updated.Contains("\"VerifyChecksumOnRead\":true", StringComparison.Ordinal), "checksum flag changed");
                        Check.True(updated.Contains("\"LogMinimumSeverity\":\"Warn\"", StringComparison.Ordinal), "log level changed");

                        // Unsupplied fields must not move: the request-history enabled flag is untouched.
                        Check.Equal(
                            startedEnabled,
                            updated.Contains("\"RequestHistoryEnabled\":true", StringComparison.Ordinal),
                            "unspecified fields are left alone");

                        // A fresh read reflects the persisted change.
                        HttpResponseMessage after = await (await ClientAsync(ct)).GetAsync("/v1.0/admin/settings", ct);
                        string afterBody = await after.Content.ReadAsStringAsync(ct);
                        Check.True(afterBody.Contains("\"RequestHistoryRetentionDays\":99", StringComparison.Ordinal), "change is durable across reads");
                    }),

                    new TestCaseDescriptor("RestApi", "SettingsS3", "S23.4: settings carry an S3 block (region, anonymous, base domains, CORS origins, default checksum, chunk signatures, encryption attestation, user metadata limit) with no credentials; the five editable fields update, apply live except base domains (at the next start), and invalid values are 400 with nothing changed", async ct =>
                    {
                        HttpClient client = await ClientAsync(ct);
                        JsonElement s3 = await S3SettingsAsync(client, ct);
                        foreach (string field in new[] { "Region", "AllowAnonymous", "BaseDomains", "CorsOrigins", "DefaultChecksumAlgorithm", "VerifyChunkSignatures", "AttestEncryptionAtRest", "MaxUserMetadataBytes" })
                        {
                            Check.True(s3.TryGetProperty(field, out _), "S3." + field + " present");
                        }
                        Check.False(s3.GetRawText().Contains("Key", StringComparison.Ordinal), "no credentials in the S3 block");

                        string originalChecksum = s3.GetProperty("DefaultChecksumAlgorithm").GetString() ?? "Crc64Nvme";
                        bool originalVerify = s3.GetProperty("VerifyChunkSignatures").GetBoolean();
                        bool originalAttest = s3.GetProperty("AttestEncryptionAtRest").GetBoolean();
                        int originalLimit = s3.GetProperty("MaxUserMetadataBytes").GetInt32();
                        string originalDomains = s3.GetProperty("BaseDomains").GetRawText();
                        try
                        {
                            HttpResponseMessage put = await client.PutAsync("/v1.0/admin/settings", Json("{\"S3BaseDomains\":[\"*.S3.Example.com.\"],\"S3DefaultChecksumAlgorithm\":\"None\",\"S3VerifyChunkSignatures\":" + Bool(!originalVerify) + ",\"S3AttestEncryptionAtRest\":" + Bool(!originalAttest) + ",\"MaxUserMetadataBytes\":4096}"), ct);
                            string body = await put.Content.ReadAsStringAsync(ct);
                            Check.True(put.IsSuccessStatusCode, "update accepted: " + body);
                            using (JsonDocument doc = JsonDocument.Parse(body))
                            {
                                JsonElement updated = doc.RootElement.GetProperty("S3");
                                Check.Equal("[\"s3.example.com\"]", updated.GetProperty("BaseDomains").GetRawText(), "base domain normalized");
                                Check.Equal("None", updated.GetProperty("DefaultChecksumAlgorithm").GetString(), "default checksum changed");
                                Check.Equal(!originalVerify, updated.GetProperty("VerifyChunkSignatures").GetBoolean(), "chunk signatures changed");
                                Check.Equal(!originalAttest, updated.GetProperty("AttestEncryptionAtRest").GetBoolean(), "attestation changed");
                                Check.Equal(4096, updated.GetProperty("MaxUserMetadataBytes").GetInt32(), "user metadata limit changed");
                                string live = doc.RootElement.GetProperty("AppliedLive").GetRawText();
                                string restart = doc.RootElement.GetProperty("RestartRequired").GetRawText();
                                foreach (string name in new[] { "S3.DefaultChecksumAlgorithm", "S3.VerifyChunkSignatures", "S3.AttestEncryptionAtRest", "Storage.MaxUserMetadataBytes" })
                                {
                                    Check.True(live.Contains("\"" + name + "\"", StringComparison.Ordinal), name + " applies live: " + live);
                                }
                                Check.True(restart.Contains("\"S3.BaseDomains\"", StringComparison.Ordinal), "S3.BaseDomains waits for a restart: " + restart);
                            }

                            // Live: a string written over REST now gets no default checksum.
                            string container = DbTest.NewContainerName();
                            Check.Equal(HttpStatusCode.Created, (await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + container + "\"}"), ct)).StatusCode, "container created");
                            try
                            {
                                Check.True((await client.PutAsync("/v1.0/containers/" + container + "/object?key=plain", new StringContent("abc"), ct)).IsSuccessStatusCode, "string written");
                                string meta = await (await client.GetAsync("/v1.0/containers/" + container + "/object/metadata?key=plain", ct)).Content.ReadAsStringAsync(ct);
                                Check.False(meta.Contains("\"ChecksumAlgorithm\"", StringComparison.Ordinal), "S3.DefaultChecksumAlgorithm None is live: " + meta);
                            }
                            finally
                            {
                                await client.DeleteAsync("/v1.0/containers/" + container, CancellationToken.None);
                            }

                            foreach (string bad in new[] { "{\"S3DefaultChecksumAlgorithm\":\"Sha256\"}", "{\"MaxUserMetadataBytes\":9000}", "{\"MaxUserMetadataBytes\":-1}", "{\"S3BaseDomains\":[\"http://s3.example.com\"]}", "{\"S3BaseDomains\":[\"10.0.0.1\"]}" })
                            {
                                HttpResponseMessage refused = await client.PutAsync("/v1.0/admin/settings", Json(bad), ct);
                                Check.Equal(400, (int)refused.StatusCode, "refused: " + bad);
                            }
                            JsonElement after = await S3SettingsAsync(client, ct);
                            Check.Equal("None", after.GetProperty("DefaultChecksumAlgorithm").GetString(), "a refused update changes nothing");
                            Check.Equal(4096, after.GetProperty("MaxUserMetadataBytes").GetInt32(), "a refused update changes nothing (limit)");
                        }
                        finally
                        {
                            await client.PutAsync("/v1.0/admin/settings", Json("{\"S3BaseDomains\":" + originalDomains + ",\"S3DefaultChecksumAlgorithm\":\"" + originalChecksum + "\",\"S3VerifyChunkSignatures\":" + Bool(originalVerify) + ",\"S3AttestEncryptionAtRest\":" + Bool(originalAttest) + ",\"MaxUserMetadataBytes\":" + originalLimit + "}"), CancellationToken.None);
                        }
                    }),

                    new TestCaseDescriptor("RestApi", "MultipartChecksumFields", "S23.3: the REST upload list reports an upload's ChecksumAlgorithm and ChecksumType and the parts list each part's Checksum, for an upload started over S3 with x-amz-checksum-algorithm; an upload without one omits them", async ct =>
                    {
                        RestTestServer server = await SharedServer.GetAsync(ct);
                        Check.True(server.S3ServiceUrl != null, "the shared server has an S3 listener");
                        string name = DbTest.NewContainerName();
                        HttpClient client = server.Client;
                        Check.Equal(HttpStatusCode.Created, (await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct)).StatusCode, "container created");
                        try
                        {
                            using (HttpClient s3 = new HttpClient())
                            {
                                HttpRequestMessage create = new HttpRequestMessage(HttpMethod.Post, server.S3ServiceUrl + "/" + name + "/with-crc?uploads");
                                create.Headers.TryAddWithoutValidation("x-amz-checksum-algorithm", "CRC32");
                                HttpResponseMessage created = await s3.SendAsync(create, ct);
                                string xml = await created.Content.ReadAsStringAsync(ct);
                                Check.Equal(200, (int)created.StatusCode, "CreateMultipartUpload: " + xml);
                                string uploadId = System.Xml.Linq.XDocument.Parse(xml).Root!.Elements().First(e => e.Name.LocalName == "UploadId").Value;

                                byte[] part = Encoding.UTF8.GetBytes("part-one-bytes");
                                HttpResponseMessage up = await s3.PutAsync(server.S3ServiceUrl + "/" + name + "/with-crc?partNumber=1&uploadId=" + uploadId, new ByteArrayContent(part), ct);
                                Check.Equal(200, (int)up.StatusCode, "UploadPart");
                                string expected = up.Headers.TryGetValues("x-amz-checksum-crc32", out IEnumerable<string>? values) ? values.First() : String.Empty;
                                Check.True(expected.Length > 0, "UploadPart returned the part's CRC32");

                                Check.True((await client.PostAsync("/v1.0/containers/" + name + "/multipart-uploads?key=plain", Json("{}"), ct)).IsSuccessStatusCode, "REST upload without an algorithm");

                                string listed = await (await client.GetAsync("/v1.0/containers/" + name + "/multipart-uploads", ct)).Content.ReadAsStringAsync(ct);
                                using (JsonDocument doc = JsonDocument.Parse(listed))
                                {
                                    JsonElement uploads = doc.RootElement.GetProperty("Uploads");
                                    JsonElement withCrc = uploads.EnumerateArray().First(u => u.GetProperty("Key").GetString() == "with-crc");
                                    JsonElement plain = uploads.EnumerateArray().First(u => u.GetProperty("Key").GetString() == "plain");
                                    Check.Equal("Crc32", withCrc.GetProperty("ChecksumAlgorithm").GetString(), "upload ChecksumAlgorithm: " + listed);
                                    Check.Equal("Composite", withCrc.GetProperty("ChecksumType").GetString(), "upload ChecksumType: " + listed);
                                    Check.False(plain.TryGetProperty("ChecksumAlgorithm", out _), "no ChecksumAlgorithm without one: " + listed);
                                    Check.False(plain.TryGetProperty("ChecksumType", out _), "no ChecksumType without one: " + listed);
                                }

                                string parts = await (await client.GetAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts", ct)).Content.ReadAsStringAsync(ct);
                                using (JsonDocument doc = JsonDocument.Parse(parts))
                                {
                                    Check.Equal(expected, doc.RootElement.GetProperty("Parts")[0].GetProperty("Checksum").GetString(), "part Checksum: " + parts);
                                }
                                string one = await (await client.GetAsync("/v1.0/containers/" + name + "/multipart-uploads/" + uploadId + "/parts/1", ct)).Content.ReadAsStringAsync(ct);
                                Check.True(one.Contains("\"Checksum\":\"" + expected + "\"", StringComparison.Ordinal), "single part Checksum: " + one);
                            }
                        }
                        finally
                        {
                            await client.DeleteAsync("/v1.0/containers/" + name, CancellationToken.None);
                        }
                    }),

                    new TestCaseDescriptor("RestApi", "RawSettingsRoundTrip", "The full settings document round-trips", async ct =>
                    {
                        // The raw endpoint is the whole file so every field is editable. Read it, change
                        // a deeply nested value the curated update does not cover, write it back, and
                        // confirm the change is reflected -- proving the entirety is editable, not a
                        // subset.
                        HttpResponseMessage get = await (await ClientAsync(ct)).GetAsync("/v1.0/admin/settings/raw", ct);
                        Check.True(get.IsSuccessStatusCode, "raw settings served");
                        string raw = await get.Content.ReadAsStringAsync(ct);
                        Check.True(raw.Contains("\"Rest\"", StringComparison.Ordinal), "full document includes protocol sections");

                        // Flip a nested value the partial update has no field for.
                        string mutated = raw.Replace("\"Region\":\"us-west-1\"", "\"Region\":\"eu-central-1\"", StringComparison.Ordinal);
                        Check.True(!ReferenceEquals(mutated, raw) && mutated != raw, "found the region to change");

                        HttpResponseMessage put = await (await ClientAsync(ct)).PutAsync("/v1.0/admin/settings/raw", Json(mutated), ct);
                        Check.True(put.IsSuccessStatusCode, "full document accepted");

                        HttpResponseMessage after = await (await ClientAsync(ct)).GetAsync("/v1.0/admin/settings/raw", ct);
                        string afterBody = await after.Content.ReadAsStringAsync(ct);
                        Check.True(afterBody.Contains("eu-central-1", StringComparison.Ordinal), "nested change persisted");
                    }),

                    new TestCaseDescriptor("RestApi", "RawSettingsRejectsGarbage", "A malformed settings document is refused", async ct =>
                    {
                        // Validation is the deserialize: a body that cannot become settings is rejected
                        // before anything is written, so a typo cannot leave a node with a file it can no
                        // longer start from.
                        HttpResponseMessage put = await (await ClientAsync(ct)).PutAsync("/v1.0/admin/settings/raw", Json("{ not valid"), ct);
                        Check.Equal((int)HttpStatusCode.BadRequest, (int)put.StatusCode, "garbage rejected with 400");
                    }),

                    new TestCaseDescriptor("RestApi", "Settings", "Settings expose protocols without credentials", async ct =>
                    {
                        HttpResponseMessage response = await (await ClientAsync(ct)).GetAsync("/v1.0/admin/settings", ct);
                        Check.True(response.IsSuccessStatusCode, "settings served");

                        string body = await response.Content.ReadAsStringAsync(ct);
                        foreach (string protocol in new[] { "REST", "S3", "RESP", "WebSockets", "MCP" })
                        {
                            Check.True(body.Contains("\"" + protocol + "\"", StringComparison.Ordinal), protocol + " listed");
                        }

                        Check.True(body.Contains("\"NodeId\"", StringComparison.Ordinal), "node identity present");
                        Check.True(body.Contains("\"DatabaseName\"", StringComparison.Ordinal), "database named");

                        // The whole point of a separate response type rather than serializing settings
                        // directly: the database password and S3 static keys must not travel to an
                        // unauthenticated dashboard.
                        // Smb.MinAccountPasswordLength is a number: the one name with the word that may appear.
                        Check.False(body.Replace("\"MinAccountPasswordLength\"", String.Empty, StringComparison.Ordinal).Contains("Password", StringComparison.OrdinalIgnoreCase), "no password field");
                        Check.False(body.Contains("SecretKey", StringComparison.OrdinalIgnoreCase), "no S3 secret");
                        Check.False(body.Contains("AccessKey", StringComparison.OrdinalIgnoreCase), "no S3 access key");
                    })
                });
        }

        private static async Task<HttpClient> ClientAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            return server.Client;
        }

        private static string? HeaderValue(HttpResponseMessage response, string name)
        {
            if (response.Headers.NonValidated.TryGetValues(name, out HeaderStringValues values)) return values.ToString();
            if (response.Content.Headers.NonValidated.TryGetValues(name, out HeaderStringValues contentValues)) return contentValues.ToString();
            return null;
        }

        private static string Bool(bool value)
        {
            return value ? "true" : "false";
        }

        private static async Task<JsonElement> S3SettingsAsync(HttpClient client, CancellationToken ct)
        {
            string body = await (await client.GetAsync("/v1.0/admin/settings", ct).ConfigureAwait(false)).Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using (JsonDocument doc = JsonDocument.Parse(body))
            {
                return doc.RootElement.GetProperty("S3").Clone();
            }
        }

        private static StringContent Json(string json)
        {
            return new StringContent(json, Encoding.UTF8, "application/json");
        }

        private static async Task<string> JsonStringAsync(HttpResponseMessage response, string property, CancellationToken ct)
        {
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using (JsonDocument doc = JsonDocument.Parse(body))
            {
                return doc.RootElement.GetProperty(property).GetString() ?? String.Empty;
            }
        }
    }
}

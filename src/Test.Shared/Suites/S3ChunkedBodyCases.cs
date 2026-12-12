namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// <c>aws-chunked</c> uploads on a node, raw over HTTP (S00.2 in <c>S3_IMPROVEMENTS_PLAN.md</c>): a well-framed body
    /// is stored decoded, and a body that ends before its terminal chunk, or breaks the framing, is refused with
    /// <c>400</c> and commits nothing. Part of <see cref="S3ProtocolSuite"/>.
    /// </summary>
    public static class S3ChunkedBodyCases
    {
        private const string SuiteId = "S3Protocol";

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Test cases.</returns>
        public static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "AwsChunkedTruncated", "An aws-chunked PutObject without its terminal chunk is 400 IncompleteBody and leaves the key as it was", async ct =>
                {
                    RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                    string bucket = DbTest.NewContainerName();
                    string url = server.S3ServiceUrl + "/" + bucket;
                    using (HttpClient http = new HttpClient())
                    {
                        using (HttpResponseMessage created = await http.PutAsync(url, new ByteArrayContent(Array.Empty<byte>()), ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)created.StatusCode, "bucket created");
                        }

                        using (HttpResponseMessage ok = await PutChunkedAsync(http, url + "/k", "5\r\nhello\r\n6\r\n world\r\n0\r\n\r\n", ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)ok.StatusCode, "a complete aws-chunked body is accepted: " + await ok.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                        }

                        Check.Equal("hello world", await ReadAsync(http, url + "/k", ct).ConfigureAwait(false), "stored decoded");

                        using (HttpResponseMessage truncated = await PutChunkedAsync(http, url + "/k", "5\r\nother\r\n", ct).ConfigureAwait(false))
                        {
                            string xml = await truncated.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(400, (int)truncated.StatusCode, "truncated body status: " + xml);
                            Check.True(xml.Contains("<Code>IncompleteBody</Code>"), "truncated body code: " + xml);
                        }

                        Check.Equal("hello world", await ReadAsync(http, url + "/k", ct).ConfigureAwait(false), "a truncated overwrite changes nothing");

                        using (HttpResponseMessage cut = await PutChunkedAsync(http, url + "/new", "5\r\nhel", ct).ConfigureAwait(false))
                        {
                            Check.Equal(400, (int)cut.StatusCode, "a body cut inside a chunk is refused");
                        }

                        using (HttpResponseMessage malformed = await PutChunkedAsync(http, url + "/new", "zz\r\nhello\r\n0\r\n\r\n", ct).ConfigureAwait(false))
                        {
                            Check.Equal(400, (int)malformed.StatusCode, "a body with a broken chunk size is refused");
                        }

                        using (HttpResponseMessage missing = await http.GetAsync(url + "/new", ct).ConfigureAwait(false))
                        {
                            Check.Equal(404, (int)missing.StatusCode, "no refused upload created the key");
                        }

                        using (HttpResponseMessage deleted = await http.DeleteAsync(url + "/k", ct).ConfigureAwait(false))
                        {
                            Check.Equal(204, (int)deleted.StatusCode, "object deleted");
                        }

                        using (HttpResponseMessage dropped = await http.DeleteAsync(url, ct).ConfigureAwait(false))
                        {
                            Check.Equal(204, (int)dropped.StatusCode, "bucket deleted");
                        }
                    }
                })
            };
        }

        private static async Task<HttpResponseMessage> PutChunkedAsync(HttpClient http, string url, string framed, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url))
            {
                request.Headers.TryAddWithoutValidation("x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER");
                request.Content = new ByteArrayContent(Encoding.ASCII.GetBytes(framed));
                request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "aws-chunked");
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task<string> ReadAsync(HttpClient http, string url, CancellationToken ct)
        {
            using (HttpResponseMessage response = await http.GetAsync(url, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)response.StatusCode, "read " + url);
                return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
        }
    }
}

namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Reflection;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Shared.ExternalClients;
    using Touchstone.Core;

    /// <summary>
    /// T-EXT: the real third-party clients (D42, M20-09), per target. Each case drives a client people use (the
    /// AWS CLI, the MinIO client, <c>redis-cli</c>, <c>redis-benchmark</c>, cURL with jq, websocat, redis-py,
    /// ioredis, and Newman) against a server with every listener enabled, and asserts the client's exact output.
    /// A tool comes from <c>PEPPERX_CLIENT_&lt;TOOL&gt;</c>, the PATH, or its pinned image in
    /// <c>tests/clients.env</c> (see <see cref="ExternalToolResolver"/>); a case whose tool is unavailable is skipped
    /// with a reason naming the tool.
    /// </summary>
    public static partial class ExternalClientSuite
    {
        private const string BaseId = "ExternalClient";

        /// <summary>
        /// Build the suite for a target.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            string suite = TestTarget.SuiteId(BaseId, target);
            string? databaseSkip = target == TestTargetEnum.Durable && !PostgresTestFixture.IsAvailable() ? "PostgreSQL test database unavailable" : null;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            void Add(string id, string name, ExternalToolEnum[] tools, Func<Ctx, Task> body)
            {
                string? skip = databaseSkip ?? ExternalToolResolver.SkipReason(tools);

                // S17: virtual-hosted addressing needs *.s3.localhost to reach this host, which a docker image cannot resolve.
                if (skip == null && id == "T-EXT-85" && Tool(ExternalToolEnum.Aws).Mode == ExternalToolModeEnum.Docker)
                {
                    skip = "aws runs from its docker image, which cannot resolve *.s3.localhost to this host; install the AWS CLI or set PEPPERX_CLIENT_AWS";
                }
                cases.Add(new TestCaseDescriptor(suite, id, TestTarget.DisplayName(id + ": " + name, target), async ct =>
                {
                    RestTestServer server = await ExternalClientServer.GetAsync(target, ct).ConfigureAwait(false);
                    using (Ctx ctx = new Ctx(server, target, ct))
                    {
                        await body(ctx).ConfigureAwait(false);
                    }
                }, skipReason: skip));
            }

            AddAwsCases(Add);
            AddMcCases(Add);
            AddRedisCliCases(Add);
            AddHttpCases(Add);
            AddWebsocketCases(Add);
            AddInteropCases(Add);
            AddKeyCases(Add);
            AddVersioningCases(Add);
            AddS3BaselineCases(Add);
            AddFileTreeCases(Add);

            return new TestSuiteDescriptor(suite, TestTarget.DisplayName("External clients (D42, T-EXT)", target), cases, null, async ct =>
            {
                await ExternalClientServer.ShutdownAsync(target).ConfigureAwait(false);
            });
        }

        #region Shared-Helpers

        private static ExternalToolEnum[] Tools(params ExternalToolEnum[] tools)
        {
            return tools;
        }

        private static ExternalTool Tool(ExternalToolEnum tool)
        {
            return ExternalToolResolver.Resolve(tool);
        }

        private static void Ok(ExternalRunResult result, string what)
        {
            if (result.ExitCode != 0) throw new Exception("Assertion failed: " + what + " exits 0: " + result.Describe());
        }

        private static void Same(string expected, string actual, string what)
        {
            if (!String.Equals(expected, actual, StringComparison.Ordinal))
                throw new Exception("Assertion failed: " + what + "\n--- expected ---\n" + expected + "\n--- actual ---\n" + actual + "\n--- first difference at " + FirstDifference(expected, actual) + " ---");
        }

        private static void SameBytes(byte[] expected, byte[] actual, string what)
        {
            if (expected.Length != actual.Length) throw new Exception("Assertion failed: " + what + " (expected " + expected.Length + " bytes, got " + actual.Length + ")");
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i]) throw new Exception("Assertion failed: " + what + " (first difference at byte " + i + ")");
            }
        }

        private static int FirstDifference(string a, string b)
        {
            int n = Math.Min(a.Length, b.Length);
            for (int i = 0; i < n; i++)
            {
                if (a[i] != b[i]) return i;
            }
            return n;
        }

        private static string Md5Hex(byte[] data)
        {
            return Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();
        }

        private static string MultipartEtag(byte[] data, int partSize)
        {
            List<byte> digests = new List<byte>();
            int parts = 0;
            for (int offset = 0; offset < data.Length; offset += partSize)
            {
                int length = Math.Min(partSize, data.Length - offset);
                digests.AddRange(MD5.HashData(new ReadOnlySpan<byte>(data, offset, length)));
                parts++;
            }
            return Md5Hex(digests.ToArray()) + "-" + parts.ToString(CultureInfo.InvariantCulture);
        }

        private static byte[] Pattern(int length, int seed)
        {
            byte[] data = new byte[length];
            new Random(seed).NextBytes(data);
            return data;
        }

        private static JsonElement Json(string text, string what)
        {
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(text))
                {
                    return doc.RootElement.Clone();
                }
            }
            catch (JsonException e)
            {
                throw new Exception("Assertion failed: " + what + " is JSON (" + e.Message + "): " + text);
            }
        }

        private static string Str(JsonElement element, string property)
        {
            JsonElement value;
            if (!element.TryGetProperty(property, out value)) throw new Exception("Assertion failed: property " + property + " present in " + element.GetRawText());
            return value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
        }

        private static string Fixture(string name)
        {
            Assembly assembly = typeof(ExternalClientSuite).Assembly;
            string resource = "Fixtures/redis-cli/" + name;
            using (Stream? stream = assembly.GetManifestResourceStream(resource))
            {
                if (stream == null) throw new InvalidOperationException("Missing embedded fixture " + resource);
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd().Replace("\r\n", "\n");
                }
            }
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// One case's server, target, work directory, and unique names.
        /// </summary>
        private sealed class Ctx : IDisposable
        {
            public RestTestServer Server { get; }

            public TestTargetEnum Target { get; }

            public CancellationToken Token { get; }

            public int RestPort { get; }

            public int S3Port { get; }

            public string Work
            {
                get
                {
                    if (_Work == null)
                    {
                        _Work = Path.Combine(Path.GetTempPath(), "pepperx-ext-" + Guid.NewGuid().ToString("N").Substring(0, 12));
                        Directory.CreateDirectory(_Work);
                    }
                    return _Work;
                }
            }

            private string? _Work;

            public Ctx(RestTestServer server, TestTargetEnum target, CancellationToken token)
            {
                Server = server;
                Target = target;
                Token = token;
                RestPort = new Uri(server.BaseUrl).Port;
                S3Port = new Uri(server.S3ServiceUrl ?? throw new InvalidOperationException("S3 is not enabled")).Port;
            }

            public string Unique(string prefix)
            {
                return prefix + "-" + Guid.NewGuid().ToString("N").Substring(0, 10);
            }

            public string WriteFile(string name, byte[] data)
            {
                string path = Path.Combine(Work, name);
                string? dir = Path.GetDirectoryName(path);
                if (dir != null) Directory.CreateDirectory(dir);
                File.WriteAllBytes(path, data);
                return path;
            }

            public byte[] ReadFile(string name)
            {
                return File.ReadAllBytes(Path.Combine(Work, name));
            }

            public void Dispose()
            {
                if (_Work == null) return;
                try
                {
                    Directory.Delete(_Work, true);
                }
                catch (Exception)
                {
                    // A file a container wrote as another user may linger in the temp directory.
                }
            }
        }

        #endregion
    }
}

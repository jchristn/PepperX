namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.ConsoleApp;
    using Touchstone.Core;

    /// <summary>
    /// Runs the S3 example (<see cref="S3Example"/>, the same code as <c>dotnet run --project src/Sdk.ConsoleApp -- s3</c>)
    /// with AWSSDK.S3 against the S3 endpoint at <c>PEPPERX_S3_URL</c> (default <c>http://127.0.0.1:8001</c>), signing with
    /// <c>PEPPERX_S3_ACCESS_KEY</c> and <c>PEPPERX_S3_SECRET_KEY</c> (default <c>PEPPERX_ACCESS_KEY</c> and
    /// <c>PEPPERX_SECRET_KEY</c>, else placeholders for an anonymous node) in <c>PEPPERX_S3_REGION</c> (default
    /// <c>us-west-1</c>), path-style unless <c>PEPPERX_S3_ADDRESSING=virtual</c>. When the REST node at <c>PEPPERX_URL</c>
    /// answers, the example also reads the S3-written object over REST. Skips when the S3 endpoint does not answer.
    /// </summary>
    public static class S3Suites
    {
        #region Private-Members

        private const string L = "SdkS3Live";
        private static bool? _Available = null;
        private static string _SkipReason = String.Empty;

        #endregion

        #region Public-Members

        /// <summary>
        /// S3 endpoint under test.
        /// </summary>
        public static string S3Url
        {
            get
            {
                return Env("PEPPERX_S3_URL") ?? "http://127.0.0.1:8001";
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the live suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor(L, "SDK: S3 example with AWSSDK.S3 (live)", new List<TestCaseDescriptor>
            {
                Case("Example", "The S3 example: metadata, content headers, SHA256 checksum, lock, compare and swap, 304, presigned GET, REST read", async ct =>
                {
                    string accessKey = Env("PEPPERX_S3_ACCESS_KEY") ?? Env("PEPPERX_ACCESS_KEY") ?? "pepperx";
                    string secretKey = Env("PEPPERX_S3_SECRET_KEY") ?? Env("PEPPERX_SECRET_KEY") ?? "pepperx-secret";
                    string region = Env("PEPPERX_S3_REGION") ?? "us-west-1";
                    bool virtualHosted = String.Equals(Env("PEPPERX_S3_ADDRESSING"), "virtual", StringComparison.OrdinalIgnoreCase);
                    using (StringWriter output = new StringWriter())
                    using (PepperXRestClient rest = SdkSuites.Rest())
                    {
                        try
                        {
                            await S3Example.RunAsync(S3Url, accessKey, secretKey, region, virtualHosted, output, SdkSuites.IsAvailable() ? rest : null, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            throw new Exception(ex.GetType().Name + ": " + ex.Message + "\nExample output:\n" + output, ex);
                        }

                        string text = output.ToString();
                        SdkSuites.Assert(text.Contains("412 PreconditionFailed", StringComparison.Ordinal), "the lock and the stale compare and swap were refused");
                        SdkSuites.Assert(text.Contains("Deleted the objects and the bucket", StringComparison.Ordinal), "cleaned up");
                        if (SdkSuites.IsAvailable()) SdkSuites.Assert(text.Contains("PepperX REST read: UserMetadata owner=ada", StringComparison.Ordinal), "one namespace over REST");
                    }
                })
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!IsAvailable())
            {
                return new TestCaseDescriptor(L, caseId, displayName, _ => Task.CompletedTask, skip: true, skipReason: _SkipReason);
            }

            return new TestCaseDescriptor(L, caseId, displayName, ct => body(ct));
        }

        private static bool IsAvailable()
        {
            if (_Available.HasValue) return _Available.Value;
            try
            {
                using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
                using (HttpResponseMessage response = http.GetAsync(S3Url).GetAwaiter().GetResult())
                {
                    // Any HTTP answer (an anonymous ListBuckets, or a 403 for a missing signature) means S3 is listening.
                    _Available = true;
                }
            }
            catch (Exception ex)
            {
                _SkipReason = "PepperX S3 endpoint unavailable at " + S3Url + " (" + ex.GetType().Name + ": " + ex.Message + "); set PEPPERX_S3_URL";
                _Available = false;
            }

            return _Available.Value;
        }

        private static string? Env(string name)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            return String.IsNullOrEmpty(value) ? null : value;
        }

        #endregion
    }
}

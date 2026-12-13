namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Threading.Tasks;
    using PepperX.Core.S3;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// S20.3: the CORS rules the node (<c>S3.CorsOrigins</c>) and Warden share (<see cref="S3Cors"/>), with no server.
    /// Part of <see cref="S3CoreSuite"/>.
    /// </summary>
    internal static class S3CorsCoreCases
    {
        #region Private-Members

        private const string SuiteId = "S3Core";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "CorsOrigins", "S20.3: S3Cors.AllowOrigin echoes a listed origin (ignoring case and a trailing /), answers * for *, and nothing for another origin, a look-alike, or none; Validate (S3.CorsOrigins at startup) takes * and scheme://host[:port] and refuses a bare host, a path, a query, a wildcard host, another scheme, user info, and a blank entry, naming the field", _ => OriginsAsync()),
                new TestCaseDescriptor(SuiteId, "CorsPreflightRules", "S20.3: S3Cors.EvaluatePreflight allows the S3 methods and request headers (Authorization, Content-*, x-amz-*, If-*, Range, amz-sdk-*), echoes the requested headers, sets Max-Age and Vary, and refuses another origin, another method, a header S3 does not take, and a header that is not a token; Apply merges Vary and leaves a * answer unvaried; ExposeUserMetadata adds x-amz-meta-* names", _ => PreflightAsync())
            };
        }

        #endregion

        #region Private-Methods

        private static Task OriginsAsync()
        {
            List<string> allowed = new List<string> { "https://App.Example.com/", "http://localhost:5173" };
            Check.Equal("https://app.example.com", S3Cors.AllowOrigin(allowed, "https://app.example.com"), "a listed origin is echoed as sent");
            Check.Equal("http://localhost:5173", S3Cors.AllowOrigin(allowed, "http://localhost:5173"), "with its port");
            Check.Equal(null, S3Cors.AllowOrigin(allowed, "http://localhost:5174"), "another port");
            Check.Equal(null, S3Cors.AllowOrigin(allowed, "https://app.example.com.evil.test"), "a look-alike");
            Check.Equal(null, S3Cors.AllowOrigin(allowed, "http://app.example.com"), "another scheme");
            Check.Equal(null, S3Cors.AllowOrigin(allowed, null), "no origin");
            Check.Equal(null, S3Cors.AllowOrigin(new List<string>(), "https://app.example.com"), "an empty list allows nothing");
            Check.Equal("*", S3Cors.AllowOrigin(new List<string> { "https://x.test", "*" }, "https://anything.test"), "* allows any origin");

            foreach (string bad in new[] { "app.example.com", "https://app.example.com/path", "https://app.example.com?x=1", "https://*.example.com", "ftp://files.example.com", "https://user@app.example.com", " ", "null" })
            {
                S3Settings settings = new S3Settings();
                settings.CorsOrigins = new List<string> { bad };
                string? error;
                Check.False(settings.Validate(out error), "S3.CorsOrigins '" + bad + "' is refused");
                Check.True(error != null && error.Contains("S3.CorsOrigins", StringComparison.Ordinal), "the error names the field: " + error);
            }

            S3Settings good = new S3Settings();
            good.CorsOrigins = new List<string> { "*", "https://app.example.com", "http://localhost:5173/", "http://127.0.0.1:8080", "http://[::1]:3000" };
            string? none;
            Check.True(good.Validate(out none), "valid origins: " + none);
            Check.Equal(0, new S3Settings().CorsOrigins.Count, "S3.CorsOrigins defaults to empty (no CORS)");
            return Task.CompletedTask;
        }

        private static Task PreflightAsync()
        {
            List<string> allowed = new List<string> { "https://app.example.com" };
            string requested = "Authorization, Content-Type, Content-MD5, x-amz-date, x-amz-checksum-sha256, x-amz-meta-a, If-Match, Range, amz-sdk-invocation-id";
            NameValueCollection? headers = S3Cors.EvaluatePreflight(allowed, "https://app.example.com", "PUT", requested);
            Check.True(headers != null, "an S3 upload preflight is allowed");
            Check.Equal("https://app.example.com", headers!.Get("Access-Control-Allow-Origin"), "the origin is echoed");
            Check.Equal(S3Cors.AllowedMethods, headers.Get("Access-Control-Allow-Methods"), "the S3 methods");
            Check.Equal(requested, headers.Get("Access-Control-Allow-Headers"), "the requested headers are echoed");
            Check.Equal("600", headers.Get("Access-Control-Max-Age"), "Max-Age");
            Check.Equal("Origin, Access-Control-Request-Headers, Access-Control-Request-Method", headers.Get("Vary"), "Vary");
            Check.Equal(S3Cors.ExposedHeaders, headers.Get("Access-Control-Expose-Headers"), "the exposed headers");
            Check.Equal(S3Cors.DefaultAllowedHeaders, S3Cors.EvaluatePreflight(allowed, "https://app.example.com", "GET", null)!.Get("Access-Control-Allow-Headers"), "no requested headers: the defaults");

            foreach (string method in new[] { "GET", "PUT", "POST", "DELETE", "HEAD" })
            {
                Check.True(S3Cors.EvaluatePreflight(allowed, "https://app.example.com", method, null) != null, method + " is allowed");
            }

            Check.Equal(null, S3Cors.EvaluatePreflight(allowed, "https://other.example.com", "PUT", null), "another origin");
            Check.Equal(null, S3Cors.EvaluatePreflight(allowed, "https://app.example.com", "PATCH", null), "PATCH");
            Check.Equal(null, S3Cors.EvaluatePreflight(allowed, "https://app.example.com", "put", null), "a method is case-sensitive");
            Check.Equal(null, S3Cors.EvaluatePreflight(allowed, "https://app.example.com", "PUT", "content-type, x-custom"), "a header S3 does not take");
            Check.Equal(null, S3Cors.EvaluatePreflight(allowed, "https://app.example.com", "PUT", "x-amz-meta a"), "a header that is not a token");

            foreach (string name in new[] { "authorization", "Content-Type", "content-disposition", "x-amz-content-sha256", "x-amz-checksum-crc64nvme", "X-Amz-Meta-Color", "if-none-match", "If-Modified-Since", "range", "cache-control", "expires", "amz-sdk-request" })
            {
                Check.True(S3Cors.IsAllowedRequestHeader(name), name + " is an S3 request header");
            }

            foreach (string name in new[] { "x-custom", "cookie", "x-amz-", "content-", "if-", "", "x amz" })
            {
                Check.False(S3Cors.IsAllowedRequestHeader(name), "'" + name + "' is not");
            }

            NameValueCollection response = new NameValueCollection(StringComparer.OrdinalIgnoreCase) { { "Vary", "Accept-Encoding" } };
            Check.True(S3Cors.Apply(response, allowed, "https://app.example.com", S3Cors.ExposedHeaders), "Apply for a listed origin");
            Check.Equal("Accept-Encoding, Origin", response.Get("Vary"), "an existing Vary keeps its values");
            response.Set("x-amz-meta-color", "blue");
            response.Set("X-Amz-Meta-Size", "1");
            S3Cors.ExposeUserMetadata(response);
            string exposed = response.Get("Access-Control-Expose-Headers") ?? String.Empty;
            Check.True(exposed.StartsWith(S3Cors.ExposedHeaders, StringComparison.Ordinal) && exposed.Contains("x-amz-meta-color", StringComparison.Ordinal) && exposed.Contains("X-Amz-Meta-Size", StringComparison.Ordinal), "the user metadata names are exposed: " + exposed);

            NameValueCollection star = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            Check.True(S3Cors.Apply(star, new List<string> { "*" }, "https://x.test", S3Cors.ExposedHeaders), "Apply for *");
            Check.Equal("*", star.Get("Access-Control-Allow-Origin"), "*");
            Check.Equal(null, star.Get("Vary"), "a * answer does not vary by origin");

            NameValueCollection untouched = new NameValueCollection(StringComparer.OrdinalIgnoreCase) { { "x-amz-meta-a", "1" } };
            S3Cors.ExposeUserMetadata(untouched);
            Check.Equal(null, untouched.Get("Access-Control-Expose-Headers"), "no CORS answer, nothing exposed");
            Check.False(S3Cors.Apply(new NameValueCollection(), allowed, "https://other.example.com", S3Cors.ExposedHeaders), "Apply for another origin adds nothing");
            return Task.CompletedTask;
        }

        #endregion
    }
}

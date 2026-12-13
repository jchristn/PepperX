namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.S3;
    using Touchstone.Core;

    /// <summary>
    /// S20: the POST upload code the node and Warden share (<see cref="S3PostPolicy"/>, <see cref="S3PostForm"/>), with no
    /// server. Part of <see cref="S3CoreSuite"/>.
    /// </summary>
    internal static class S3PostCoreCases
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
                new TestCaseDescriptor(SuiteId, "PostPolicyParse", "S20: S3PostPolicy decodes expiration and conditions (object and array forms), combines content-length-ranges, and refuses bad base64, bad JSON, a missing expiration, an unknown operator (Amazon S3's message), an object condition with two properties (S01.4 POST-11), and a field without $ as InvalidPolicyDocument", _ => ParseAsync()),
                new TestCaseDescriptor(SuiteId, "PostPolicyEvaluate", "S20: S3PostPolicy.Evaluate: eq and starts-with by field name without regard to case, $bucket against the bucket posted to, an empty starts-with matching anything, Content-Type's per-value rule, extra fields (policy, x-amz-signature, file, x-ignore-* exempt), expiration; CheckLength's EntityTooLarge and EntityTooSmall", _ => EvaluateAsync()),
                new TestCaseDescriptor(SuiteId, "PostFormParse", "S20: S3PostForm.Parse reads the fields before the file (case-insensitive names), finds the file's bytes, ignores fields after it, substitutes ${filename} with the base name, and refuses a body that is not a form, one without a file or a key, and fields over 20 KB; SignV4 matches the AWS signing chain", _ => FormAsync())
            };
        }

        #endregion

        #region Private-Methods

        private static Task ParseAsync()
        {
            S3PostPolicy policy = S3PostPolicy.Parse(S3PostFormBuilder.Policy(new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc), "{\"bucket\":\"b\"}", "{\"acl\":\"private\"}", "[\"starts-with\",\"$key\",\"u/\"]", "[\"content-length-range\",10,100]", "[\"content-length-range\",\"20\",50]"));
            Check.Equal(new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc), policy.ExpirationUtc, "expiration");
            Check.Equal(5, policy.Conditions.Count, "every condition");
            Check.Equal("acl", policy.Conditions[1].Field, "the second object condition");
            Check.Equal("[\"starts-with\", \"$key\", \"u/\"]", policy.Conditions[2].ToString(), "the condition as Amazon S3 quotes it");
            Check.Equal(20L, policy.MinimumLength, "the largest minimum");
            Check.Equal(50L, policy.MaximumLength, "the smallest maximum");

            Refused("not base64!", "InvalidPolicyDocument", "bad base64");
            Refused(Convert.ToBase64String(Encoding.UTF8.GetBytes("{not json")), "InvalidPolicyDocument", "bad JSON");
            Refused(Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"conditions\":[]}")), "InvalidPolicyDocument", "no expiration");
            Refused(S3PostFormBuilder.Policy(DateTime.UtcNow, "[\"ends-with\",\"$key\",\"x\"]"), "InvalidPolicyDocument", "an unknown operator");
            RefusedWith(S3PostFormBuilder.Policy(DateTime.UtcNow, "[\"sounds-like\",\"$key\",\"x\"]"), "Invalid Policy: Invalid Condition: unknown operation 'sounds-like'.", "S01.4 POST-10: Amazon S3's message for an unknown operator");
            RefusedWith(S3PostFormBuilder.Policy(DateTime.UtcNow, "{\"bucket\":\"b\",\"x-amz-meta-probe\":\"expected\"}"), "Invalid Policy: Invalid Simple-Condition: Simple-Conditions must have exactly one property specified.", "S01.4 POST-11: an object condition with two properties");
            RefusedWith(S3PostFormBuilder.Policy(DateTime.UtcNow, "{}"), "Invalid Policy: Invalid Simple-Condition: Simple-Conditions must have exactly one property specified.", "an object condition with no property");
            Refused(S3PostFormBuilder.Policy(DateTime.UtcNow, "[\"eq\",\"key\",\"x\"]"), "InvalidPolicyDocument", "a field without $");
            Refused(S3PostFormBuilder.Policy(DateTime.UtcNow, "[\"content-length-range\",-1,5]"), "InvalidPolicyDocument", "a negative range");
            return Task.CompletedTask;
        }

        private static Task EvaluateAsync()
        {
            DateTime now = DateTime.UtcNow;
            S3PostPolicy policy = S3PostPolicy.Parse(S3PostFormBuilder.Policy(now.AddMinutes(5), "{\"bucket\":\"photos\"}", "[\"starts-with\",\"$Key\",\"u/\"]", "[\"starts-with\",\"$Content-Type\",\"image/\"]", "[\"starts-with\",\"$x-amz-meta-tag\",\"\"]", "[\"content-length-range\",2,4]"));
            NameValueCollection fields = Fields("key", "u/a.png", "content-type", "image/png, image/gif", "policy", "p", "x-amz-signature", "s", "X-Ignore-Note", "n");
            policy.Evaluate(fields, "photos", now);

            Denied(() => policy.Evaluate(fields, "videos", now), "AccessDenied", "Policy Condition failed: [\"eq\", \"$bucket\", \"photos\"]", "$bucket");
            Denied(() => policy.Evaluate(Fields("key", "v/a.png", "Content-Type", "image/png"), "photos", now), "AccessDenied", "[\"starts-with\", \"$Key\", \"u/\"]", "starts-with $key");
            Denied(() => policy.Evaluate(Fields("key", "u/a.png", "Content-Type", "image/png,text/html"), "photos", now), "AccessDenied", "$Content-Type", "each Content-Type value");
            Denied(() => policy.Evaluate(Fields("key", "u/a.png", "Content-Type", "image/png", "acl", "private"), "photos", now), "AccessDenied", "Extra input fields: acl", "an extra field");
            Denied(() => policy.Evaluate(fields, "photos", now.AddMinutes(6)), "AccessDenied", "Policy expired.", "expired");

            policy.CheckLength(3, true);
            policy.CheckLength(1, false);
            Denied(() => policy.CheckLength(5, false), "EntityTooLarge", "maximum", "over the range while streaming");
            Denied(() => policy.CheckLength(1, true), "EntityTooSmall", "minimum", "under the range at the end");

            // S01.4 POST-9: Amazon S3 adds ProposedSize and MaxSizeAllowed or MinSizeAllowed.
            try
            {
                policy.CheckLength(30, true);
                throw new Exception("Assertion failed: 30 bytes over a 2..4 range was not refused");
            }
            catch (S3PostException large)
            {
                Check.Equal("Your proposed upload exceeds the maximum allowed size", large.Message, "EntityTooLarge message");
                Check.Equal("ProposedSize=30;MaxSizeAllowed=4", String.Join(";", large.Elements.ConvertAll(e => e.Key + "=" + e.Value)), "EntityTooLarge elements");
            }

            try
            {
                policy.CheckLength(1, true);
                throw new Exception("Assertion failed: 1 byte under a 2..4 range was not refused");
            }
            catch (S3PostException small)
            {
                Check.Equal("Your proposed upload is smaller than the minimum allowed size", small.Message, "EntityTooSmall message");
                Check.Equal("ProposedSize=1;MinSizeAllowed=2", String.Join(";", small.Elements.ConvertAll(e => e.Key + "=" + e.Value)), "EntityTooSmall elements");
            }

            // S01.4 POST-1: the policy is evaluated against the fields after ${filename} is replaced.
            S3PostPolicy named = S3PostPolicy.Parse(S3PostFormBuilder.Policy(now.AddMinutes(5), "[\"eq\",\"$key\",\"u/a.txt\"]"));
            NameValueCollection sent = Fields("key", "u/${filename}");
            named.Evaluate(S3PostForm.Substituted(sent, "a.txt"), "b", now);
            Check.Equal("u/${filename}", sent["key"], "Substituted leaves the sent fields as they were");
            Denied(() => named.Evaluate(sent, "b", now), "AccessDenied", "u/a.txt", "the unsubstituted key fails an eq naming the file");
            S3PostPolicy literal = S3PostPolicy.Parse(S3PostFormBuilder.Policy(now.AddMinutes(5), "[\"eq\",\"$key\",\"u/${filename}\"]"));
            Denied(() => literal.Evaluate(S3PostForm.Substituted(sent, "a.txt"), "b", now), "AccessDenied", "Policy Condition failed", "an eq naming the literal ${filename} fails");

            S3PostPolicy eq = S3PostPolicy.Parse(S3PostFormBuilder.Policy(now.AddMinutes(5), "{\"key\":\"k\"}", "[\"eq\",\"$success_action_status\",\"201\"]"));
            eq.Evaluate(Fields("KEY", "k", "success_action_status", "201"), "b", now);
            Denied(() => eq.Evaluate(Fields("key", "K", "success_action_status", "201"), "b", now), "AccessDenied", "[\"eq\", \"$key\", \"k\"]", "eq is case-sensitive on the value");
            Denied(() => eq.Evaluate(Fields("key", "k"), "b", now), "AccessDenied", "success_action_status", "a missing field fails its eq");
            return Task.CompletedTask;
        }

        private static Task FormAsync()
        {
            S3PostFormBuilder builder = new S3PostFormBuilder { File = Encoding.UTF8.GetBytes("file\r\n--not-a-boundary\r\nbytes"), FileName = "C:\\Users\\ada\\pic.png" };
            builder.Add("Key", "u/${filename}").Add("Content-Type", "image/png").Add("x-amz-meta-note", "line one\r\nline two");
            builder.After.Add(new KeyValuePair<string, string>("after", "ignored"));
            string boundary = "XyZ" + Guid.NewGuid().ToString("N");
            byte[] body = builder.Body(boundary);
            S3PostForm form = S3PostForm.Parse(body, "multipart/form-data; boundary=\"" + boundary + "\"");
            Check.Equal("u/${filename}", form.Fields["key"], "a field by any case");
            Check.Equal("line one\r\nline two", form.Fields["x-amz-meta-note"], "a value with a line break");
            Check.True(form.Fields["after"] == null, "a field after the file is ignored");
            Check.Equal("file\r\n--not-a-boundary\r\nbytes", Encoding.UTF8.GetString(body, form.FileOffset, form.FileLength), "the file's bytes");
            Check.Equal("u/pic.png", form.Key(), "${filename} is the base name after the last backslash");
            Check.Equal("a/b.txt", S3PostForm.Substitute("a/${filename}", "/tmp/x/b.txt"), "and after the last slash");
            Check.Equal("plain", S3PostForm.Substitute("plain", "f"), "no variable, no change");

            // S01.4 POST-2, POST-3, POST-4: the credential checks Amazon S3 makes on a form.
            S3PostException? malformed = S3PostForm.CredentialRefusal("not-a-credential", "s3");
            Check.True(malformed != null && malformed.Code == "InvalidArgument" && malformed.StatusCode == 400, "a malformed credential is 400 InvalidArgument");
            Check.Equal("the Credential is mal-formed; expecting \"<YOUR-AKID>/YYYYMMDD/REGION/SERVICE/aws4_request\".", malformed!.Message, "Amazon S3's message for a malformed credential");
            S3PostException? service = S3PostForm.CredentialRefusal("AKID/20261212/us-west-1/ec2/aws4_request", "s3");
            Check.Equal("incorrect service \"ec2\". This endpoint belongs to \"s3\".", service?.Message, "Amazon S3's message for another service");
            Check.True(S3PostForm.CredentialRefusal("AKID/20261212/us-west-1/s3/aws4_request", "s3") == null, "a well-formed s3 credential passes (the date is not compared with x-amz-date)");

            FormRefused(Encoding.UTF8.GetBytes("key=x"), "application/x-www-form-urlencoded", "MalformedPOSTRequest", "not a form");
            S3PostFormBuilder noKey = new S3PostFormBuilder();
            noKey.Add("Content-Type", "text/plain");
            FormRefused(noKey.Body(boundary), "multipart/form-data; boundary=" + boundary, "InvalidArgument", "no key");
            FormRefused(Encoding.UTF8.GetBytes("--" + boundary + "\r\nContent-Disposition: form-data; name=\"key\"\r\n\r\nk\r\n--" + boundary + "--\r\n"), "multipart/form-data; boundary=" + boundary, "InvalidArgument", "no file");
            S3PostFormBuilder big = new S3PostFormBuilder();
            big.Add("key", "k").Add("x-amz-meta-big", new string('a', 21000));
            FormRefused(big.Body(boundary), "multipart/form-data; boundary=" + boundary, "MaxPostPreDataLengthExceeded", "fields over 20 KB");

            // The signing chain, as the independent test builder computes it.
            S3PostFormBuilder signed = new S3PostFormBuilder();
            DateTime when = new DateTime(2026, 12, 12, 1, 2, 3, DateTimeKind.Utc);
            signed.SignV4("cG9saWN5", "AKID", "secret", "us-west-1", when);
            string expected = signed.Fields.Find(f => f.Key == "x-amz-signature").Value;
            Check.Equal(expected, S3PostForm.SignV4("cG9saWN5", "secret", "20261212", "us-west-1", "s3"), "SignV4");
            return Task.CompletedTask;
        }

        private static NameValueCollection Fields(params string[] nameValues)
        {
            NameValueCollection fields = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < nameValues.Length; i += 2) fields.Add(nameValues[i], nameValues[i + 1]);
            return fields;
        }

        private static void Refused(string policy, string code, string label)
        {
            Denied(() => S3PostPolicy.Parse(policy), code, null, label);
        }

        private static void RefusedWith(string policy, string message, string label)
        {
            try
            {
                S3PostPolicy.Parse(policy);
            }
            catch (S3PostException ex)
            {
                Check.Equal("InvalidPolicyDocument", ex.Code, label + ": code");
                Check.Equal(message, ex.Message, label + ": message");
                return;
            }

            throw new Exception("Assertion failed: " + label + ": nothing was refused");
        }

        private static void FormRefused(byte[] body, string contentType, string code, string label)
        {
            Denied(() => S3PostForm.Parse(body, contentType), code, null, label);
        }

        private static void Denied(Action action, string code, string? message, string label)
        {
            try
            {
                action();
            }
            catch (S3PostException ex)
            {
                Check.Equal(code, ex.Code, label + ": " + ex.Message);
                if (message != null) Check.True(ex.Message.Contains(message, StringComparison.Ordinal), label + ": message '" + ex.Message + "'");
                return;
            }

            throw new Exception("Assertion failed: " + label + ": nothing was refused");
        }

        #endregion
    }
}

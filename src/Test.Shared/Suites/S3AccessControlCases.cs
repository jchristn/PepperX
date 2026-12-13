namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Enums;
    using PepperX.Core.S3;
    using Touchstone.Core;

    /// <summary>
    /// ACLs and Object Ownership on a node (S16 in <c>S3_IMPROVEMENTS_PLAN.md</c>, D1): every bucket answers as an
    /// Amazon S3 bucket with Object Ownership <c>BucketOwnerEnforced</c>. ACL reads return the owner with
    /// <c>FULL_CONTROL</c>; ACL writes that ask for exactly that succeed and change nothing; any other ACL is
    /// <c>400 AccessControlListNotSupported</c> and stores nothing. Part of <see cref="S3ProtocolSuite"/>, so it runs in
    /// Durable and Memory mode.
    /// </summary>
    public static class S3AccessControlCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string Ns = "xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"";
        private const string Xsi = "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";
        private const string AccessKey = "acl-access";
        private const string SecretKey = "acl-secret";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Test cases.</returns>
        public static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "AclCore", "S3AccessControl decides canned ACLs, grant headers, policies, and ownership; S3Operations routes ?acl and ?ownershipControls and takes versionId on the object ACL operations", ct => CoreAsync(ct)),
                new TestCaseDescriptor(SuiteId, "AclReads", "GetBucketAcl and GetObjectAcl return the owner with one FULL_CONTROL grant; a missing bucket, key, or version is 404; GetBucketOwnershipControls is BucketOwnerEnforced", ct => ReadsAsync(ct)),
                new TestCaseDescriptor(SuiteId, "AclWrites", "PutBucketAcl and PutObjectAcl accept private, bucket-owner-full-control, and an owner-only policy; refuse anything else with 400 AccessControlListNotSupported, MalformedACLError, UnexpectedContent, or MissingSecurityHeader; PutBucketOwnershipControls accepts only BucketOwnerEnforced", ct => WritesAsync(ct)),
                new TestCaseDescriptor(SuiteId, "AclWriteHeaders", "x-amz-acl and x-amz-grant-* on PutObject, CopyObject, CreateMultipartUpload, and CreateBucket, and x-amz-object-ownership on CreateBucket: the defaults succeed, anything else is refused before anything is stored", ct => WriteHeadersAsync(ct)),
                new TestCaseDescriptor(SuiteId, "AclSdk", "AWSSDK.S3: the ACL and ownership calls, a canned ACL on PutObject, and a tool's probe sequence (Terraform's aws_s3_bucket read order), unsigned and with S3.AllowAnonymous false", ct => SdkAsync(ct))
            };
        }

        #endregion

        #region Private-Methods

        private static Task CoreAsync(CancellationToken ct)
        {
            string? offending;
            Check.Equal(S3AclVerdictEnum.Accepted, S3AccessControl.CheckHeaders(null, new string[] { "Content-Type" }, out offending), "no ACL headers");
            Check.Equal(S3AclVerdictEnum.Accepted, S3AccessControl.CheckHeaders("private", null, out offending), "private");
            Check.Equal(S3AclVerdictEnum.Accepted, S3AccessControl.CheckHeaders(" bucket-owner-full-control ", null, out offending), "bucket-owner-full-control");
            foreach (string canned in new string[] { "public-read", "public-read-write", "authenticated-read", "aws-exec-read", "bucket-owner-read", "log-delivery-write" })
            {
                Check.Equal(S3AclVerdictEnum.NotSupported, S3AccessControl.CheckHeaders(canned, null, out offending), canned);
                Check.Equal("x-amz-acl", offending, canned + " names x-amz-acl");
            }

            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckHeaders("Private", null, out offending), "canned ACLs are case-sensitive");
            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckHeaders("everyone", null, out offending), "an undefined canned ACL");
            Check.Equal(S3AclVerdictEnum.NotSupported, S3AccessControl.CheckHeaders("private", new string[] { "X-Amz-Grant-Read" }, out offending), "a grant header beats a default canned ACL");
            Check.Equal("x-amz-grant-read", offending, "the grant header is named");
            Check.True(S3AccessControl.HasAclHeaders(new string[] { "x-amz-grant-full-control" }) && S3AccessControl.HasAclHeaders(new string[] { "X-Amz-Acl" }) && !S3AccessControl.HasAclHeaders(new string[] { "x-amz-date" }), "HasAclHeaders");

            Check.Equal(S3AclVerdictEnum.Accepted, S3AccessControl.CheckPolicy(Bytes(Policy("abc", Grant("abc", "FULL_CONTROL")))), "owner-only policy");
            Check.Equal(S3AclVerdictEnum.Accepted, S3AccessControl.CheckPolicy(Bytes(Policy("abc", Grant("abc", "FULL_CONTROL") + Grant("abc", "FULL_CONTROL")))), "the same grant twice");
            Check.Equal(S3AclVerdictEnum.Accepted, S3AccessControl.CheckPolicy(Bytes(S3AccessControl.PolicyXml("pepperx", "pepperx"))), "the policy a read returns");
            Check.Equal(S3AclVerdictEnum.NotSupported, S3AccessControl.CheckPolicy(Bytes(Policy("abc", Grant("other", "FULL_CONTROL")))), "another grantee");
            Check.Equal(S3AclVerdictEnum.NotSupported, S3AccessControl.CheckPolicy(Bytes(Policy("abc", Grant("abc", "READ")))), "a lesser permission");
            Check.Equal(S3AclVerdictEnum.NotSupported, S3AccessControl.CheckPolicy(Bytes(Policy("abc", Grant("abc", "FULL_CONTROL") + AllUsersRead()))), "a public grant");
            Check.Equal(S3AclVerdictEnum.NotSupported, S3AccessControl.CheckPolicy(Bytes(Policy("abc", String.Empty))), "no grant");
            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckPolicy(Bytes("<AccessControlPolicy " + Ns + "><AccessControlList/></AccessControlPolicy>")), "no owner");
            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckPolicy(Bytes("<AccessControlPolicy " + Ns + "><Owner><ID>abc</ID></Owner></AccessControlPolicy>")), "no list");
            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckPolicy(Bytes("<AccessControlPolicy><Owner><ID>abc</ID></Owner><AccessControlList><Grant><Permission>FULL_CONTROL</Permission></Grant></AccessControlList></AccessControlPolicy>")), "a grant without a grantee");
            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckPolicy(Bytes("<Policy/>")), "another root");
            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckPolicy(Bytes("<AccessControlPolicy>")), "not XML");
            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckPolicy(Array.Empty<byte>()), "empty");
            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckPolicy(Bytes("<!DOCTYPE x [<!ENTITY e \"x\">]><AccessControlPolicy/>")), "a DTD is refused");

            Check.Equal(S3AclVerdictEnum.Accepted, S3AccessControl.CheckOwnershipControls(Bytes(Ownership("BucketOwnerEnforced"))), "BucketOwnerEnforced");
            Check.Equal(S3AclVerdictEnum.NotSupported, S3AccessControl.CheckOwnershipControls(Bytes(Ownership("ObjectWriter"))), "ObjectWriter");
            Check.Equal(S3AclVerdictEnum.NotSupported, S3AccessControl.CheckOwnershipControls(Bytes(Ownership("BucketOwnerPreferred"))), "BucketOwnerPreferred");
            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckOwnershipControls(Bytes(Ownership("Nobody"))), "an undefined value");
            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckOwnershipControls(Bytes("<OwnershipControls " + Ns + "></OwnershipControls>")), "no rule");
            Check.Equal(S3AclVerdictEnum.Malformed, S3AccessControl.CheckOwnershipControls(Bytes("<OwnershipControls " + Ns + "><Rule><ObjectOwnership>BucketOwnerEnforced</ObjectOwnership></Rule><Rule><ObjectOwnership>BucketOwnerEnforced</ObjectOwnership></Rule></OwnershipControls>")), "two rules");
            Check.Equal(S3AclVerdictEnum.Accepted, S3AccessControl.CheckObjectOwnership(null), "no ownership header");
            Check.True(S3AccessControl.PolicyXml("a&b", "<n>").Contains("<ID>a&amp;b</ID><DisplayName>&lt;n&gt;</DisplayName>", StringComparison.Ordinal), "PolicyXml escapes");

            Check.Equal("GetBucketAcl", Match("GET", S3RequestLevelEnum.Bucket, "acl").Operation, "GetBucketAcl");
            Check.Equal("PutBucketAcl", Match("PUT", S3RequestLevelEnum.Bucket, "acl").Operation, "PutBucketAcl");
            Check.Equal("GetObjectAcl", Match("GET", S3RequestLevelEnum.Object, "acl").Operation, "GetObjectAcl");
            Check.Equal("PutObjectAcl", Match("PUT", S3RequestLevelEnum.Object, "acl").Operation, "PutObjectAcl");
            Check.Equal("GetObjectAcl", Match("GET", S3RequestLevelEnum.Object, "acl&versionId=v1").Operation, "GetObjectAcl takes a versionId");
            Check.Equal("PutObjectAcl", Match("PUT", S3RequestLevelEnum.Object, "acl&versionId=v1").Operation, "PutObjectAcl takes a versionId");
            Check.Equal("GetBucketOwnershipControls", Match("GET", S3RequestLevelEnum.Bucket, "ownershipControls").Operation, "GetBucketOwnershipControls");
            Check.Equal("PutBucketOwnershipControls", Match("PUT", S3RequestLevelEnum.Bucket, "ownershipControls").Operation, "PutBucketOwnershipControls");
            Check.Equal("ownershipControls", Match("DELETE", S3RequestLevelEnum.Bucket, "ownershipControls").UnsupportedParameter, "DeleteBucketOwnershipControls is unsupported");
            Check.Equal("acl", Match("DELETE", S3RequestLevelEnum.Bucket, "acl").UnsupportedParameter, "DELETE ?acl is unsupported");
            Check.Equal("acl", Match("HEAD", S3RequestLevelEnum.Object, "acl").UnsupportedParameter, "HEAD ?acl is unsupported");
            Check.Equal("ACL", Match("GET", S3RequestLevelEnum.Bucket, "ACL").UnsupportedParameter, "only the exact spelling selects GetBucketAcl");
            Check.Equal("acl", Match("GET", S3RequestLevelEnum.Service, "acl").UnsupportedParameter, "no ACL on the service");
            Check.Equal("GetBucketOwnershipControls", Match("GET", S3RequestLevelEnum.Object, "ownershipControls").Operation, "ownership controls on an object URL are the bucket's, as on Amazon S3");
            Check.Equal("ownershipControls", Match("DELETE", S3RequestLevelEnum.Object, "ownershipControls").UnsupportedParameter, "DeleteBucketOwnershipControls on an object URL is unsupported too");
            Check.True(S3Operations.TakesVersionId("GetObjectAcl") && S3Operations.TakesVersionId("PutObjectAcl"), "TakesVersionId");
            return Task.CompletedTask;
        }

        private static async Task ReadsAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string url = server.S3ServiceUrl!;
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    await ExpectOkAsync(http, HttpMethod.Put, url + "/" + bucket + "/dir/k%20ey", Bytes("v"), null, "PutObject", ct).ConfigureAwait(false);

                    foreach (string target in new string[] { "/" + bucket + "?acl", "/" + bucket + "/dir/k%20ey?acl", "/" + bucket + "/dir/k%20ey?acl&versionId=null" })
                    {
                        using (HttpResponseMessage response = await SendAsync(http, HttpMethod.Get, url + target, null, null, ct).ConfigureAwait(false))
                        {
                            string xml = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(200, (int)response.StatusCode, target + ": " + xml);
                            Check.Equal("application/xml", response.Content.Headers.ContentType?.MediaType, target + " content type");
                            Check.True(xml.Contains("<AccessControlPolicy " + Ns + ">", StringComparison.Ordinal), target + " root: " + xml);
                            Check.True(xml.Contains("<Owner><ID>pepperx</ID><DisplayName>pepperx</DisplayName></Owner>", StringComparison.Ordinal), target + " owner: " + xml);
                            Check.True(xml.Contains("<Grantee " + Xsi + " xsi:type=\"CanonicalUser\"><ID>pepperx</ID><DisplayName>pepperx</DisplayName></Grantee><Permission>FULL_CONTROL</Permission>", StringComparison.Ordinal), target + " one FULL_CONTROL grant to the owner: " + xml);
                            Check.Equal(1, Count(xml, "<Grant>"), target + " one grant");
                            if (target.EndsWith("versionId=null", StringComparison.Ordinal)) Check.Equal("null", Header(response, "x-amz-version-id"), "a named version is echoed");
                        }
                    }

                    await ExpectAsync(http, HttpMethod.Get, url + "/" + bucket + "/missing?acl", null, null, 404, "NoSuchKey", "GetObjectAcl of a missing key", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Get, url + "/" + bucket + "/dir/k%20ey?acl&versionId=0000000000zzzzzzzzzzzzzzzzzzzzzz", null, null, 404, "NoSuchVersion", "GetObjectAcl of a missing version", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Get, url + "/" + bucket + "/dir/k%20ey?acl&versionId=", null, null, 400, "InvalidArgument", "GetObjectAcl with an empty versionId", ct).ConfigureAwait(false);
                    string missing = DbTest.NewContainerName();
                    await ExpectAsync(http, HttpMethod.Get, url + "/" + missing + "?acl", null, null, 404, "NoSuchBucket", "GetBucketAcl of a missing bucket", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Get, url + "/" + missing + "/k?acl", null, null, 404, "NoSuchBucket", "GetObjectAcl in a missing bucket", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Get, url + "/" + missing + "?ownershipControls", null, null, 404, "NoSuchBucket", "GetBucketOwnershipControls of a missing bucket", ct).ConfigureAwait(false);

                    string ownership = await GetTextAsync(http, url + "/" + bucket + "?ownershipControls", ct).ConfigureAwait(false);
                    Check.True(ownership.Contains("<OwnershipControls " + Ns + "><Rule><ObjectOwnership>BucketOwnerEnforced</ObjectOwnership></Rule></OwnershipControls>", StringComparison.Ordinal), "GetBucketOwnershipControls: " + ownership);

                    // A delete marker's ACL is 405, as for its tags.
                    await ExpectOkAsync(http, HttpMethod.Put, url + "/" + bucket + "?versioning", Bytes("<VersioningConfiguration " + Ns + "><Status>Enabled</Status></VersioningConfiguration>"), null, "enable versioning", ct).ConfigureAwait(false);
                    string? marker;
                    using (HttpResponseMessage deleted = await SendAsync(http, HttpMethod.Delete, url + "/" + bucket + "/dir/k%20ey", null, null, ct).ConfigureAwait(false))
                    {
                        marker = Header(deleted, "x-amz-version-id");
                    }

                    Check.True(!String.IsNullOrEmpty(marker), "a delete marker");
                    await ExpectAsync(http, HttpMethod.Get, url + "/" + bucket + "/dir/k%20ey?acl", null, null, 404, "NoSuchKey", "GetObjectAcl of a deleted key", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Get, url + "/" + bucket + "/dir/k%20ey?acl&versionId=" + marker, null, null, 405, "MethodNotAllowed", "GetObjectAcl of a delete marker", ct).ConfigureAwait(false);
                    await ExpectOkAsync(http, HttpMethod.Get, url + "/" + bucket + "/dir/k%20ey?acl&versionId=null", null, null, "GetObjectAcl of the noncurrent null version", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Head, url + "/" + bucket + "?acl", null, null, 501, null, "HEAD ?acl", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Delete, url + "/" + bucket + "?ownershipControls", null, null, 501, "NotImplemented", "DeleteBucketOwnershipControls", ct).ConfigureAwait(false);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task WritesAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string url = server.S3ServiceUrl!;
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    await ExpectOkAsync(http, HttpMethod.Put, url + "/" + bucket + "/k", Bytes("v"), null, "PutObject", ct).ConfigureAwait(false);
                    foreach (string target in new string[] { "/" + bucket + "?acl", "/" + bucket + "/k?acl" })
                    {
                        string label = target.Contains("/k?", StringComparison.Ordinal) ? "PutObjectAcl" : "PutBucketAcl";
                        string read = await GetTextAsync(http, url + target, ct).ConfigureAwait(false);
                        await ExpectOkAsync(http, HttpMethod.Put, url + target, null, Headers("x-amz-acl", "private"), label + " private", ct).ConfigureAwait(false);
                        await ExpectOkAsync(http, HttpMethod.Put, url + target, null, Headers("x-amz-acl", "bucket-owner-full-control"), label + " bucket-owner-full-control", ct).ConfigureAwait(false);
                        await ExpectOkAsync(http, HttpMethod.Put, url + target, Bytes(read), null, label + " with the policy it read", ct).ConfigureAwait(false);
                        await ExpectOkAsync(http, HttpMethod.Put, url + target, Bytes(Policy("tenant-guid", Grant("tenant-guid", "FULL_CONTROL"))), Headers("Content-MD5", Md5(Bytes(Policy("tenant-guid", Grant("tenant-guid", "FULL_CONTROL"))))), label + " with an owner-only policy and Content-MD5", ct).ConfigureAwait(false);

                        await ExpectAsync(http, HttpMethod.Put, url + target, null, Headers("x-amz-acl", "public-read"), 400, "AccessControlListNotSupported", label + " public-read", ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Put, url + target, null, Headers("x-amz-grant-full-control", "id=\"pepperx\""), 400, "AccessControlListNotSupported", label + " x-amz-grant-full-control", ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Put, url + target, null, Headers("x-amz-acl", "nonsense"), 400, "InvalidArgument", label + " an undefined canned ACL", ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Put, url + target, Bytes(Policy("pepperx", Grant("pepperx", "FULL_CONTROL") + AllUsersRead())), null, 400, "AccessControlListNotSupported", label + " a public policy", ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Put, url + target, Bytes(Policy("pepperx", Grant("someone", "FULL_CONTROL"))), null, 400, "AccessControlListNotSupported", label + " a policy for another grantee", ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Put, url + target, Bytes("<AccessControlPolicy><Owner></Owner></AccessControlPolicy>"), null, 400, "MalformedACLError", label + " a malformed policy", ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Put, url + target, Bytes(read), Headers("x-amz-acl", "private"), 400, "UnexpectedContent", label + " with a header and a body", ct).ConfigureAwait(false);
                        // Amazon S3 asks for x-amz-acl when there is neither (S3Server 8.3.0 answers it before the callback).
                        await ExpectAsync(http, HttpMethod.Put, url + target, null, null, 400, "MissingSecurityHeader", label + " with neither", ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Put, url + target, Bytes(read), Headers("Content-MD5", Md5(Bytes("other"))), 400, "BadDigest", label + " with a wrong Content-MD5", ct).ConfigureAwait(false);
                        Check.Equal(read, await GetTextAsync(http, url + target, ct).ConfigureAwait(false), label + ": the ACL is unchanged");
                    }

                    await ExpectAsync(http, HttpMethod.Put, url + "/" + bucket + "/missing?acl", null, Headers("x-amz-acl", "private"), 404, "NoSuchKey", "PutObjectAcl of a missing key", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, url + "/" + bucket + "/k?acl&versionId=0000000000zzzzzzzzzzzzzzzzzzzzzz", null, Headers("x-amz-acl", "private"), 404, "NoSuchVersion", "PutObjectAcl of a missing version", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, url + "/" + DbTest.NewContainerName() + "?acl", null, Headers("x-amz-acl", "private"), 404, "NoSuchBucket", "PutBucketAcl of a missing bucket", ct).ConfigureAwait(false);

                    string ownershipUrl = url + "/" + bucket + "?ownershipControls";
                    await ExpectOkAsync(http, HttpMethod.Put, ownershipUrl, Bytes(Ownership("BucketOwnerEnforced")), Headers("Content-MD5", Md5(Bytes(Ownership("BucketOwnerEnforced")))), "PutBucketOwnershipControls BucketOwnerEnforced", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, ownershipUrl, Bytes(Ownership("ObjectWriter")), null, 400, "InvalidRequest", "PutBucketOwnershipControls ObjectWriter", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, ownershipUrl, Bytes(Ownership("BucketOwnerPreferred")), null, 400, "InvalidRequest", "PutBucketOwnershipControls BucketOwnerPreferred", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, ownershipUrl, Bytes(Ownership("Everyone")), null, 400, "MalformedXML", "PutBucketOwnershipControls with an undefined value", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, ownershipUrl, Bytes("<OwnershipControls"), null, 400, "MalformedXML", "PutBucketOwnershipControls that does not parse", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, ownershipUrl, null, null, 400, "MissingRequestBodyError", "PutBucketOwnershipControls without a body", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, ownershipUrl, Bytes(Ownership("BucketOwnerEnforced")), Headers("Content-MD5", Md5(Bytes("other"))), 400, "BadDigest", "PutBucketOwnershipControls with a wrong Content-MD5", ct).ConfigureAwait(false);
                    Check.True((await GetTextAsync(http, ownershipUrl, ct).ConfigureAwait(false)).Contains("BucketOwnerEnforced", StringComparison.Ordinal), "ownership is unchanged");
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task WriteHeadersAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string url = server.S3ServiceUrl!;
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    await ExpectOkAsync(http, HttpMethod.Put, url + "/" + bucket + "/src", Bytes("source"), null, "PutObject source", ct).ConfigureAwait(false);
                    foreach (string canned in new string[] { "private", "bucket-owner-full-control" })
                    {
                        await ExpectOkAsync(http, HttpMethod.Put, url + "/" + bucket + "/put-" + canned, Bytes("v"), Headers("x-amz-acl", canned), "PutObject " + canned, ct).ConfigureAwait(false);
                        await ExpectOkAsync(http, HttpMethod.Put, url + "/" + bucket + "/copy-" + canned, null, Headers("x-amz-acl", canned, "x-amz-copy-source", "/" + bucket + "/src"), "CopyObject " + canned, ct).ConfigureAwait(false);
                        await ExpectOkAsync(http, HttpMethod.Post, url + "/" + bucket + "/mp-" + canned + "?uploads", null, Headers("x-amz-acl", canned), "CreateMultipartUpload " + canned, ct).ConfigureAwait(false);
                    }

                    foreach (KeyValuePair<string, string> header in new Dictionary<string, string> { { "x-amz-acl", "public-read" }, { "x-amz-grant-read", "uri=\"http://acs.amazonaws.com/groups/global/AllUsers\"" }, { "x-amz-grant-write-acp", "id=\"pepperx\"" } })
                    {
                        string label = header.Key + ": " + header.Value;
                        await ExpectAsync(http, HttpMethod.Put, url + "/" + bucket + "/refused", Bytes("v"), Headers(header.Key, header.Value), 400, "AccessControlListNotSupported", "PutObject " + label, ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Put, url + "/" + bucket + "/refused", null, Headers(header.Key, header.Value, "x-amz-copy-source", "/" + bucket + "/src"), 400, "AccessControlListNotSupported", "CopyObject " + label, ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Post, url + "/" + bucket + "/refused?uploads", null, Headers(header.Key, header.Value), 400, "AccessControlListNotSupported", "CreateMultipartUpload " + label, ct).ConfigureAwait(false);
                        string refusedBucket = DbTest.NewContainerName();
                        await ExpectAsync(http, HttpMethod.Put, url + "/" + refusedBucket, null, Headers(header.Key, header.Value), 400, "AccessControlListNotSupported", "CreateBucket " + label, ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Head, url + "/" + refusedBucket, null, null, 404, null, "the refused CreateBucket created nothing (" + label + ")", ct).ConfigureAwait(false);
                    }

                    await ExpectAsync(http, HttpMethod.Put, url + "/" + bucket + "/refused", Bytes("v"), Headers("x-amz-acl", "bogus"), 400, "InvalidArgument", "PutObject with an undefined canned ACL", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Get, url + "/" + bucket + "/refused", null, null, 404, "NoSuchKey", "no refused write stored the key", ct).ConfigureAwait(false);
                    string uploads = await GetTextAsync(http, url + "/" + bucket + "?uploads", ct).ConfigureAwait(false);
                    Check.False(uploads.Contains("<Key>refused</Key>", StringComparison.Ordinal), "no refused CreateMultipartUpload started an upload: " + uploads);

                    // UploadPart takes no ACL in Amazon S3; a header there is ignored, as Amazon S3 ignores it.
                    string init = await SendTextAsync(http, HttpMethod.Post, url + "/" + bucket + "/mp?uploads", null, null, ct).ConfigureAwait(false);
                    string uploadId = Element(init, "UploadId");
                    await ExpectOkAsync(http, HttpMethod.Put, url + "/" + bucket + "/mp?partNumber=1&uploadId=" + Uri.EscapeDataString(uploadId), Bytes("part"), Headers("x-amz-acl", "public-read"), "UploadPart ignores x-amz-acl", ct).ConfigureAwait(false);
                    await ExpectOkAsync(http, HttpMethod.Delete, url + "/" + bucket + "/mp?uploadId=" + Uri.EscapeDataString(uploadId), null, null, "AbortMultipartUpload", ct).ConfigureAwait(false);

                    string owned = DbTest.NewContainerName();
                    await ExpectOkAsync(http, HttpMethod.Put, url + "/" + owned, null, Headers("x-amz-acl", "private", "x-amz-object-ownership", "BucketOwnerEnforced"), "CreateBucket private, BucketOwnerEnforced", ct).ConfigureAwait(false);
                    await DataTypeApi.DeleteContainerAsync(owned, ct).ConfigureAwait(false);
                    string writer = DbTest.NewContainerName();
                    await ExpectAsync(http, HttpMethod.Put, url + "/" + writer, null, Headers("x-amz-object-ownership", "ObjectWriter"), 400, "InvalidRequest", "CreateBucket ObjectWriter", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, url + "/" + writer, null, Headers("x-amz-object-ownership", "Anyone"), 400, "InvalidArgument", "CreateBucket with an undefined ownership", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Head, url + "/" + writer, null, null, 404, null, "the refused CreateBucket created nothing", ct).ConfigureAwait(false);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task SdkAsync(CancellationToken ct)
        {
            RestTestServer shared = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            await SdkCasesAsync(shared.S3ServiceUrl!, "pepperx", "pepperx", ct).ConfigureAwait(false);

            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
            }, ct).ConfigureAwait(false))
            {
                await SdkCasesAsync(server.S3ServiceUrl!, AccessKey, SecretKey, ct).ConfigureAwait(false);
            }
        }

        private static async Task SdkCasesAsync(string url, string accessKey, string secretKey, CancellationToken ct)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = url,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1",
                MaxErrorRetry = 0
            };

            using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config))
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                try
                {
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "v" }, ct).ConfigureAwait(false);

                    // The probe order of Terraform's aws_s3_bucket read (ACL, then versioning, then ownership, location, and tags).
                    GetBucketAclResponse acl = await s3.GetBucketAclAsync(new GetBucketAclRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                    Check.Equal("pepperx", acl.Owner.Id, "GetBucketAcl owner");
                    Check.Equal(1, acl.Grants.Count, "one grant");
                    Check.Equal("pepperx", acl.Grants[0].Grantee.CanonicalUser, "the grant is the owner's");
                    Check.Equal(GranteeType.CanonicalUser, acl.Grants[0].Grantee.Type, "a CanonicalUser grantee");
                    Check.Equal(S3Permission.FULL_CONTROL, acl.Grants[0].Permission, "FULL_CONTROL");
                    GetBucketVersioningResponse versioning = await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                    Check.True(versioning.VersioningConfig.Status == null || versioning.VersioningConfig.Status == VersionStatus.Off, "never versioned");
                    GetBucketOwnershipControlsResponse ownership = await s3.GetBucketOwnershipControlsAsync(new GetBucketOwnershipControlsRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                    Check.Equal(ObjectOwnership.BucketOwnerEnforced, ownership.OwnershipControls.Rules[0].ObjectOwnership, "BucketOwnerEnforced");
                    await s3.GetBucketLocationAsync(new GetBucketLocationRequest { BucketName = bucket }, ct).ConfigureAwait(false);

                    GetObjectAclResponse objectAcl = await s3.GetObjectAclAsync(new GetObjectAclRequest { BucketName = bucket, Key = "k" }, ct).ConfigureAwait(false);
                    Check.Equal("pepperx", objectAcl.Owner.Id, "GetObjectAcl owner");
                    Check.Equal(S3Permission.FULL_CONTROL, objectAcl.Grants[0].Permission, "GetObjectAcl FULL_CONTROL");

                    await s3.PutBucketAclAsync(new PutBucketAclRequest { BucketName = bucket, ACL = S3CannedACL.Private }, ct).ConfigureAwait(false);
                    await s3.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = "k", ACL = S3CannedACL.BucketOwnerFullControl }, ct).ConfigureAwait(false);
                    S3AccessControlList back = new S3AccessControlList { Owner = acl.Owner, Grants = acl.Grants };
                    await s3.PutBucketAclAsync(new PutBucketAclRequest { BucketName = bucket, AccessControlPolicy = back }, ct).ConfigureAwait(false);
                    await s3.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = "k", AccessControlPolicy = back }, ct).ConfigureAwait(false);
                    await s3.PutBucketOwnershipControlsAsync(new PutBucketOwnershipControlsRequest { BucketName = bucket, OwnershipControls = new OwnershipControls { Rules = new List<OwnershipControlsRule> { new OwnershipControlsRule { ObjectOwnership = ObjectOwnership.BucketOwnerEnforced } } } }, ct).ConfigureAwait(false);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "private", ContentBody = "v", CannedACL = S3CannedACL.Private }, ct).ConfigureAwait(false);

                    await ExpectSdkAsync(() => s3.PutBucketAclAsync(new PutBucketAclRequest { BucketName = bucket, ACL = S3CannedACL.PublicRead }, ct), 400, "AccessControlListNotSupported", "PutBucketAcl public-read").ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = "k", ACL = S3CannedACL.AuthenticatedRead }, ct), 400, "AccessControlListNotSupported", "PutObjectAcl authenticated-read").ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "public", ContentBody = "v", CannedACL = S3CannedACL.PublicRead }, ct), 400, "AccessControlListNotSupported", "PutObject public-read").ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "k", DestinationBucket = bucket, DestinationKey = "public", CannedACL = S3CannedACL.PublicReadWrite }, ct), 400, "AccessControlListNotSupported", "CopyObject public-read-write").ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "public", CannedACL = S3CannedACL.PublicRead }, ct), 400, "AccessControlListNotSupported", "CreateMultipartUpload public-read").ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.PutBucketOwnershipControlsAsync(new PutBucketOwnershipControlsRequest { BucketName = bucket, OwnershipControls = new OwnershipControls { Rules = new List<OwnershipControlsRule> { new OwnershipControlsRule { ObjectOwnership = ObjectOwnership.ObjectWriter } } } }, ct), 400, "InvalidRequest", "PutBucketOwnershipControls ObjectWriter").ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.GetObjectMetadataAsync(bucket, "public", ct), 404, null, "no refused write stored 'public'").ConfigureAwait(false);
                }
                finally
                {
                    ListObjectsV2Response listed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct).ConfigureAwait(false);
                    if (listed.S3Objects != null)
                    {
                        foreach (S3Object obj in listed.S3Objects) await s3.DeleteObjectAsync(bucket, obj.Key, CancellationToken.None).ConfigureAwait(false);
                    }

                    await s3.DeleteBucketAsync(bucket, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        private static async Task ExpectSdkAsync(Func<Task> call, int status, string? code, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, (int)ex.StatusCode, label + ": status (" + ex.ErrorCode + ": " + ex.Message + ")");
                if (code != null) Check.Equal(code, ex.ErrorCode, label + ": code");
                return;
            }

            throw new Exception("Assertion failed: " + label + " succeeded");
        }

        private static S3OperationMatch Match(string method, S3RequestLevelEnum level, string query)
        {
            return S3Operations.Match(method, level, S3Operations.ParseQuery(query), false);
        }

        private static string Policy(string ownerId, string grants)
        {
            return "<AccessControlPolicy " + Ns + "><Owner><ID>" + ownerId + "</ID></Owner><AccessControlList>" + grants + "</AccessControlList></AccessControlPolicy>";
        }

        private static string Grant(string id, string permission)
        {
            return "<Grant><Grantee " + Xsi + " xsi:type=\"CanonicalUser\"><ID>" + id + "</ID></Grantee><Permission>" + permission + "</Permission></Grant>";
        }

        private static string AllUsersRead()
        {
            return "<Grant><Grantee " + Xsi + " xsi:type=\"Group\"><URI>http://acs.amazonaws.com/groups/global/AllUsers</URI></Grantee><Permission>READ</Permission></Grant>";
        }

        private static string Ownership(string value)
        {
            return "<OwnershipControls " + Ns + "><Rule><ObjectOwnership>" + value + "</ObjectOwnership></Rule></OwnershipControls>";
        }

        private static byte[] Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        private static string Md5(byte[] body)
        {
            return Convert.ToBase64String(MD5.HashData(body));
        }

        private static Dictionary<string, string> Headers(params string[] pairs)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) headers[pairs[i]] = pairs[i + 1];
            return headers;
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, byte[]? body, IDictionary<string, string>? headers, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (body != null) request.Content = new ByteArrayContent(body);
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers)
                    {
                        if (request.Headers.TryAddWithoutValidation(header.Key, header.Value)) continue;
                        if (request.Content == null) request.Content = new ByteArrayContent(Array.Empty<byte>());
                        request.Content.Headers.Remove(header.Key);
                        request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }

                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task<string> SendTextAsync(HttpClient http, HttpMethod method, string url, byte[]? body, IDictionary<string, string>? headers, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, body, headers, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(200, (int)response.StatusCode, method + " " + url + ": " + text);
                return text;
            }
        }

        private static async Task ExpectAsync(HttpClient http, HttpMethod method, string url, byte[]? body, IDictionary<string, string>? headers, int status, string? code, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, body, headers, ct).ConfigureAwait(false))
            {
                string xml = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, label + ": status: " + xml);
                if (code != null) Check.True(xml.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": code " + code + ": " + xml);
            }
        }

        private static async Task ExpectOkAsync(HttpClient http, HttpMethod method, string url, byte[]? body, IDictionary<string, string>? headers, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, body, headers, ct).ConfigureAwait(false))
            {
                int status = (int)response.StatusCode;
                Check.True(status == 200 || status == 204, label + ": status " + status + ": " + await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
        }

        private static async Task<string> GetTextAsync(HttpClient http, string url, CancellationToken ct)
        {
            return await SendTextAsync(http, HttpMethod.Get, url, null, null, ct).ConfigureAwait(false);
        }

        private static string? Header(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            return null;
        }

        private static string Element(string xml, string name)
        {
            int start = xml.IndexOf("<" + name + ">", StringComparison.Ordinal);
            int end = xml.IndexOf("</" + name + ">", StringComparison.Ordinal);
            Check.True(start >= 0 && end > start, name + " in " + xml);
            return xml.Substring(start + name.Length + 2, end - start - name.Length - 2);
        }

        private static int Count(string text, string needle)
        {
            int count = 0;
            int at = text.IndexOf(needle, StringComparison.Ordinal);
            while (at >= 0)
            {
                count++;
                at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal);
            }

            return count;
        }

        #endregion
    }
}

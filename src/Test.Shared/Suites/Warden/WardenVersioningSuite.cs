namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Warden's groundwork for object versioning (V13 in <c>S3_VERSIONING_PLAN.md</c>, decision D3): the
    /// <c>ObjectVersion</c> resource type and the built-in roles that hold it, the scope map rows of the versioning
    /// routes, operations, and tools, the inspection of S3 <c>DeleteObjects</c> bodies, the audit detail of permanent
    /// deletes, the rewriting of <c>ListVersionsResult</c>, and the data plane refusing a permanent delete to a principal
    /// without <c>ObjectVersion:Delete</c>.
    /// </summary>
    public static class WardenVersioningSuite
    {
        private const string _SuiteId = "WardenVersioning";
        private const string _Container = "wvt_container_x";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden versioning (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "SeededRoles", p + ": only the administrator built-in roles hold ObjectVersion:Delete, and a seed refreshes an older database", _ => SeededRolesAsync()),
                    new TestCaseDescriptor(_SuiteId, "ScopeMap", "the versioning routes, operations, and tools classify as D3 says; a version ID makes a delete ObjectVersion:Delete", _ => ScopeMapAsync()),
                    new TestCaseDescriptor(_SuiteId, "DeleteObjectsBody", "a DeleteObjects body names a version when any entry has a VersionId, and when it cannot be read", _ => DeleteObjectsBodyAsync()),
                    new TestCaseDescriptor(_SuiteId, "AuditDetail", "audit records of a permanent delete name its version IDs, within the column width", _ => AuditDetailAsync()),
                    new TestCaseDescriptor(_SuiteId, "ListVersionsRewrite", "ListVersionsResult names the frontend bucket", _ => ListVersionsRewriteAsync()),
                    new TestCaseDescriptor(_SuiteId, "DataPlane", "an editor deletes (and DeleteObjects without versions) but cannot permanently delete a version on REST, S3, WebSockets, or MCP", ct => DataPlaneAsync(ct))
                });
        }

        #region Roles

        private static async Task SeededRolesAsync()
        {
            await using (WardenAuthorizationFixture f = await WardenAuthorizationFixture.OpenAsync().ConfigureAwait(false))
            {
                Tenant t = await f.Identity.TenantAsync("versioning").ConfigureAwait(false);
                HashSet<string> holders = new HashSet<string>(StringComparer.Ordinal) { BuiltInRoles.TenantAdmin, BuiltInRoles.ContainerAdmin };
                Dictionary<string, string> users = new Dictionary<string, string>(StringComparer.Ordinal);
                int n = 0;
                foreach (BuiltInRoleDefinition def in BuiltInRoles.All)
                {
                    User user = new User();
                    user.FirstName = "Version";
                    user.LastName = "Tester";
                    user.Email = "v" + n++ + "@example.com";
                    user = await f.Identity.Users.CreateAsync(t.Id, user, "correct horse battery").ConfigureAwait(false);
                    UserRoleAssignment a = new UserRoleAssignment();
                    a.UserId = user.Id;
                    a.RoleName = def.Name;
                    a.ResourceScope = def.IntendedScope;
                    a.ResourceId = def.IntendedScope == ResourceScopeEnum.Resource ? _Container : null;
                    a.InheritsToChildren = true;
                    await f.Identity.Assignments.AssignAsync(t.Id, a).ConfigureAwait(false);
                    users[def.Name] = user.Id;
                }

                await f.SyncAsync().ConfigureAwait(false);
                foreach (BuiltInRoleDefinition def in BuiltInRoles.All)
                {
                    AuthorizationResultEnum result = (await f.Evaluator.EvaluateAsync(t.Id, PrincipalTypeEnum.User, users[def.Name], ResourceTypeEnum.ObjectVersion, OperationTypeEnum.Delete, _Container, false).ConfigureAwait(false)).Result;
                    if (holders.Contains(def.Name)) Check.Equal(AuthorizationResultEnum.Permitted, result, def.Name + " holds ObjectVersion:Delete");
                    else Check.True(result != AuthorizationResultEnum.Permitted, def.Name + " does not hold ObjectVersion:Delete (" + result + ")");
                }

                // The editor deletes objects (leaving markers in a versioned container) but cannot remove a version.
                AuthorizationResultEnum editorDelete = (await f.Evaluator.EvaluateAsync(t.Id, PrincipalTypeEnum.User, users[BuiltInRoles.Editor], ResourceTypeEnum.Object, OperationTypeEnum.Delete, _Container, false).ConfigureAwait(false)).Result;
                Check.Equal(AuthorizationResultEnum.Permitted, editorDelete, "Editor holds Object:Delete");
                Check.True(OperationScopeMap.ResourceScopable.Contains(ResourceTypeEnum.ObjectVersion), "ObjectVersion takes container-scoped grants");

                // An older database: the container administrator's permission without ObjectVersion is refreshed by the
                // seeder at startup, in place and under the same ID.
                BuiltInRoleDefinition admin = BuiltInRoles.Find(BuiltInRoles.ContainerAdmin)!;
                DatabaseDriverBase db = f.Database;
                Permission? seeded = await db.Permissions.ReadBuiltInAsync(admin.PermissionId(0)).ConfigureAwait(false);
                Check.NotNull(seeded, "the container administrator's permission is seeded");
                Check.True(seeded!.ResourceTypes.Contains(ResourceTypeEnum.ObjectVersion), "seeded with ObjectVersion");
                seeded.ResourceTypes.Remove(ResourceTypeEnum.ObjectVersion);
                await db.Permissions.UpdateAsync(seeded).ConfigureAwait(false);
                Permission? old = await db.Permissions.ReadBuiltInAsync(admin.PermissionId(0)).ConfigureAwait(false);
                Check.False(old!.ResourceTypes.Contains(ResourceTypeEnum.ObjectVersion), "the older shape is stored");
                int changes = await new BuiltInRoleSeeder(db).SeedAsync().ConfigureAwait(false);
                Check.True(changes >= 1, "the seed writes the refreshed permission (" + changes + ")");
                Permission? refreshed = await db.Permissions.ReadBuiltInAsync(admin.PermissionId(0)).ConfigureAwait(false);
                Check.True(refreshed!.ResourceTypes.Contains(ResourceTypeEnum.ObjectVersion), "refreshed with ObjectVersion");
                Check.Equal(0, await new BuiltInRoleSeeder(db).SeedAsync().ConfigureAwait(false), "a second seed changes nothing");

                foreach (BuiltInRoleDefinition def in BuiltInRoles.All)
                {
                    if (def.Name == BuiltInRoles.TenantAdmin || def.Name == BuiltInRoles.ContainerAdmin) continue;
                    for (int i = 0; i < def.Permissions.Count; i++)
                    {
                        Permission? p = await db.Permissions.ReadBuiltInAsync(def.PermissionId(i)).ConfigureAwait(false);
                        Check.False(p!.ResourceTypes.Contains(ResourceTypeEnum.ObjectVersion) || p.ResourceTypes.Contains(ResourceTypeEnum.All), def.Name + " permission " + i + " names neither ObjectVersion nor All");
                    }
                }
            }
        }

        #endregion

        #region Scope-Map

        private static Task ScopeMapAsync()
        {
            Dictionary<string, string>? parameters;

            // REST (S3_VERSIONING_PLAN.md Appendix).
            Rest("GET", "/v1.0/containers/c1/versioning", "ContainerVersioningRead", ResourceTypeEnum.Container, OperationTypeEnum.Read);
            Rest("PUT", "/v1.0/containers/c1/versioning", "ContainerVersioningUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update);
            Rest("GET", "/v1.0/containers/c1/retention", "ContainerRetentionRead", ResourceTypeEnum.Container, OperationTypeEnum.Read);
            Rest("PUT", "/v1.0/containers/c1/retention", "ContainerRetentionUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update);
            Rest("GET", "/v1.0/containers/c1/versions?prefix=a&maxResults=5", "ObjectVersionList", ResourceTypeEnum.Object, OperationTypeEnum.Read);
            Rest("POST", "/v1.0/containers/c1/versions/enumerate", "ObjectVersionEnumerate", ResourceTypeEnum.Object, OperationTypeEnum.Read);
            Rest("POST", "/v1.0/containers/c1/object/restore?key=k&versionId=v", "ObjectVersionRestore", ResourceTypeEnum.Object, OperationTypeEnum.Update);
            Rest("GET", "/v1.0/containers/c1/object?key=k&versionId=v", "ObjectRead", ResourceTypeEnum.Object, OperationTypeEnum.Read);
            Rest("HEAD", "/v1.0/containers/c1/object?key=k&versionId=v", "ObjectExists", ResourceTypeEnum.Object, OperationTypeEnum.Read);
            Rest("GET", "/v1.0/containers/c1/object/metadata?key=k&versionId=v", "ObjectReadMetadata", ResourceTypeEnum.Object, OperationTypeEnum.Read);
            OperationScope delete = OperationScopeMap.ClassifyRest("DELETE", "/v1.0/containers/c1/object?key=k", out parameters);
            Expect(delete, "ObjectDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "REST DELETE without a version ID");
            Expect(OperationScopeMap.WithVersionId(delete, false), "ObjectDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "REST DELETE without a version ID, refined");
            OperationScope permanent = OperationScopeMap.WithVersionId(delete, true);
            Expect(permanent, "ObjectVersionDelete", ResourceTypeEnum.ObjectVersion, OperationTypeEnum.Delete, "REST DELETE with a version ID");
            Check.Equal("container", permanent.ResourceParameter, "the permanent delete keeps its container parameter");
            Check.Equal(delete.Gate, permanent.Gate, "the permanent delete keeps its gate");
            OperationScope read = OperationScopeMap.ClassifyRest("GET", "/v1.0/containers/c1/object?key=k", out parameters);
            Check.True(ReferenceEquals(read, OperationScopeMap.WithVersionId(read, true)), "a version ID leaves a read unchanged");
            Check.True(ReferenceEquals(OperationScopeMap.Unmapped, OperationScopeMap.WithVersionId(OperationScopeMap.Unmapped, true)), "a version ID leaves an unmapped scope unmapped");

            // WebSockets.
            Ws("ContainerVersioningRead", ResourceTypeEnum.Container, OperationTypeEnum.Read);
            Ws("ContainerVersioningUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update);
            Ws("ContainerRetentionRead", ResourceTypeEnum.Container, OperationTypeEnum.Read);
            Ws("ContainerRetentionUpdate", ResourceTypeEnum.Container, OperationTypeEnum.Update);
            Ws("ObjectVersionList", ResourceTypeEnum.Object, OperationTypeEnum.Read);
            Ws("ObjectVersionRestore", ResourceTypeEnum.Object, OperationTypeEnum.Update);
            Expect(OperationScopeMap.WithVersionId(OperationScopeMap.ClassifyWebSocket("ObjectDelete"), true), "ObjectVersionDelete", ResourceTypeEnum.ObjectVersion, OperationTypeEnum.Delete, "WebSocket ObjectDelete with VersionId");
            Expect(OperationScopeMap.WithVersionId(OperationScopeMap.ClassifyWebSocket("ObjectRead"), true), "ObjectRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "WebSocket ObjectRead with VersionId");

            // MCP.
            Mcp("pepperx_container_set_versioning", ResourceTypeEnum.Container, OperationTypeEnum.Update);
            Mcp("pepperx_container_set_retention", ResourceTypeEnum.Container, OperationTypeEnum.Update);
            Mcp("pepperx_object_versions", ResourceTypeEnum.Object, OperationTypeEnum.Read);
            Mcp("pepperx_object_restore_version", ResourceTypeEnum.Object, OperationTypeEnum.Update);
            Expect(OperationScopeMap.WithVersionId(OperationScopeMap.ClassifyMcp("tools/call", "pepperx_object_delete"), true), "ObjectVersionDelete", ResourceTypeEnum.ObjectVersion, OperationTypeEnum.Delete, "pepperx_object_delete with versionId");
            Expect(OperationScopeMap.WithVersionId(OperationScopeMap.ClassifyMcp("tools/call", "pepperx_object_read"), true), "ObjectRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "pepperx_object_read with versionId");

            // S3 operation names (PepperX.Core.S3.S3Operations names them once V6 to V8 land).
            S3("GetBucketVersioning", ResourceTypeEnum.Container, OperationTypeEnum.Read);
            S3("PutBucketVersioning", ResourceTypeEnum.Container, OperationTypeEnum.Update);
            S3("ListObjectVersions", ResourceTypeEnum.Object, OperationTypeEnum.Read);
            S3("GetBucketLifecycleConfiguration", ResourceTypeEnum.Container, OperationTypeEnum.Read);
            S3("PutBucketLifecycleConfiguration", ResourceTypeEnum.Container, OperationTypeEnum.Update);
            S3("DeleteBucketLifecycle", ResourceTypeEnum.Container, OperationTypeEnum.Update);
            Expect(OperationScopeMap.S3VersionDelete, "ObjectVersionDelete", ResourceTypeEnum.ObjectVersion, OperationTypeEnum.Delete, "DeleteObjects with a versioned entry");
            Check.Equal("bucket", OperationScopeMap.S3VersionDelete.ResourceParameter, "the DeleteObjects addition names the bucket");

            // The S3 classifier: versionId (any spelling) makes DeleteObject permanent; reads stay reads.
            S3ClassifiedRequest plain = S3RequestClassifier.Classify("DELETE", "/photos/a.txt", SigV4.QueryValues(""), null);
            Check.Equal("ObjectDelete", plain.Scope.RequestType, "DeleteObject without a version ID");
            Check.True(plain.VersionId == null, "no version ID");
            S3ClassifiedRequest nullVersion = S3RequestClassifier.Classify("DELETE", "/photos/a.txt", SigV4.QueryValues("versionId=null"), null);
            Check.Equal("DeleteObject", nullVersion.Operation, "DeleteObject of the null version");
            Expect(nullVersion.Scope, "ObjectVersionDelete", ResourceTypeEnum.ObjectVersion, OperationTypeEnum.Delete, "DeleteObject?versionId=null");
            Check.Equal("null", nullVersion.VersionId, "the version ID is kept for the audit");
            S3ClassifiedRequest versionRead = S3RequestClassifier.Classify("GET", "/photos/a.txt", SigV4.QueryValues("versionId=null"), null);
            Expect(versionRead.Scope, "ObjectRead", ResourceTypeEnum.Object, OperationTypeEnum.Read, "GetObject?versionId=null");
            S3ClassifiedRequest deleteObjects = S3RequestClassifier.Classify("POST", "/photos", SigV4.QueryValues("delete"), null);
            Expect(deleteObjects.Scope, "ObjectDelete", ResourceTypeEnum.Object, OperationTypeEnum.Delete, "DeleteObjects before its body is inspected");
            return Task.CompletedTask;
        }

        private static void Rest(string method, string path, string requestType, ResourceTypeEnum type, OperationTypeEnum op)
        {
            OperationScope scope = OperationScopeMap.ClassifyRest(method, path, out Dictionary<string, string>? parameters);
            Expect(scope, requestType, type, op, "REST " + method + " " + path);
            Check.True(parameters != null && parameters.TryGetValue("container", out string? c) && c == "c1", "REST " + method + " " + path + " yields its container");
            Check.Equal("container", scope.ResourceParameter, "REST " + method + " " + path + " authorizes on its container");
        }

        private static void Ws(string operation, ResourceTypeEnum type, OperationTypeEnum op)
        {
            OperationScope scope = OperationScopeMap.ClassifyWebSocket(operation);
            Expect(scope, operation, type, op, "WebSocket " + operation);
            Check.Equal("container", scope.ResourceParameter, "WebSocket " + operation + " authorizes on its container");
        }

        private static void Mcp(string tool, ResourceTypeEnum type, OperationTypeEnum op)
        {
            OperationScope scope = OperationScopeMap.ClassifyMcp("tools/call", tool);
            Check.True(scope.IsMapped, "MCP " + tool + " is mapped");
            Check.Equal(type, scope.ResourceType, "MCP " + tool + " resource type");
            Check.Equal(op, scope.OperationType, "MCP " + tool + " operation");
            Check.Equal("container", scope.ResourceParameter, "MCP " + tool + " authorizes on its container");
        }

        private static void S3(string operation, ResourceTypeEnum type, OperationTypeEnum op)
        {
            OperationScope scope = OperationScopeMap.ClassifyS3(operation);
            Check.True(scope.IsMapped, "S3 " + operation + " is mapped");
            Check.Equal(type, scope.ResourceType, "S3 " + operation + " resource type");
            Check.Equal(op, scope.OperationType, "S3 " + operation + " operation");
            Check.Equal("bucket", scope.ResourceParameter, "S3 " + operation + " authorizes on its bucket");
        }

        private static void Expect(OperationScope scope, string requestType, ResourceTypeEnum type, OperationTypeEnum op, string what)
        {
            Check.True(scope.IsMapped, what + " is mapped (" + scope + ")");
            Check.Equal(requestType, scope.RequestType, what + " request type");
            Check.Equal(type, scope.ResourceType, what + " resource type");
            Check.Equal(op, scope.OperationType, what + " operation");
        }

        #endregion

        #region Delete-Objects-Body

        private static Task DeleteObjectsBodyAsync()
        {
            const string Plain = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Delete xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Object><Key>a</Key></Object><Object><Key>b</Key></Object><Quiet>true</Quiet></Delete>";
            const string Versioned = "<Delete xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Object><Key>a</Key></Object><Object><Key>b</Key><VersionId>3HL4kqtJlcpXroDTDmJ</VersionId></Object><Object><Key>c</Key><VersionId>null</VersionId></Object></Delete>";

            List<string> ids = new List<string>();
            Check.False(Names(Plain, false, ids), "no entry names a version");
            Check.Equal(0, ids.Count, "no version IDs");
            Check.False(S3DeleteObjectsBody.NamesVersion(ReadOnlyMemory<byte>.Empty, false, ids), "an empty body names none");

            ids.Clear();
            Check.True(Names(Versioned, false, ids), "an entry names a version");
            Check.Equal(2, ids.Count, "both version IDs found");
            Check.Equal("3HL4kqtJlcpXroDTDmJ", ids[0], "first version ID");
            Check.Equal("null", ids[1], "the null version counts");

            // Conservative readings: any spelling, any namespace, an attribute, an empty element, CDATA, comments around.
            Check.True(Names("<Delete><Object><Key>a</Key><versionid>v</versionid></Object></Delete>", false, new List<string>()), "lower-case element");
            Check.True(Names("<x:Delete xmlns:x=\"urn:x\"><x:Object><x:Key>a</x:Key><x:VersionId>v</x:VersionId></x:Object></x:Delete>", false, new List<string>()), "prefixed element");
            Check.True(Names("<Delete><Object VersionId=\"v\"><Key>a</Key></Object></Delete>", false, new List<string>()), "an attribute");
            Check.True(Names("<Delete><Object><Key>a</Key><VersionId/></Object></Delete>", false, new List<string>()), "an empty element");
            ids.Clear();
            Check.True(Names("<Delete><Object><Key>a</Key><VersionId><![CDATA[cdata-v]]></VersionId><!-- c --></Object></Delete>", false, ids), "CDATA content");
            Check.Equal("cdata-v", ids[0], "CDATA read");
            Check.False(Names("<Delete><!-- <VersionId>v</VersionId> --><Object><Key>VersionId</Key></Object></Delete>", false, new List<string>()), "a comment or a key that reads VersionId is not a version");

            // Unreadable bodies count as naming a version.
            Check.True(Names("<Delete><Object><Key>a</Key></Object>", false, new List<string>()), "truncated XML");
            Check.True(Names("not xml at all", false, new List<string>()), "not XML");
            Check.True(Names("<!DOCTYPE Delete [<!ENTITY v \"x\">]><Delete><Object><Key>&v;</Key></Object></Delete>", false, new List<string>()), "a document type definition is refused");

            // aws-chunked bodies are decoded first.
            string chunked = Chunked(Plain);
            Check.False(Names(chunked, true, new List<string>()), "chunked body without versions");
            Check.True(Names(Chunked(Versioned), true, new List<string>()), "chunked body with versions");
            Check.True(Names(chunked, false, new List<string>()), "a chunked body read as XML does not parse");
            Check.True(Names("zz;chunk-signature=x\r\nabc\r\n0\r\n\r\n", true, new List<string>()), "a malformed chunk size");
            Check.True(S3DeleteObjectsBody.IsAwsChunked("aws-chunked, gzip", null), "Content-Encoding aws-chunked");
            Check.True(S3DeleteObjectsBody.IsAwsChunked(null, "STREAMING-UNSIGNED-PAYLOAD-TRAILER"), "a streaming payload hash");
            Check.False(S3DeleteObjectsBody.IsAwsChunked("gzip", "UNSIGNED-PAYLOAD"), "neither");

            // The version IDs kept are bounded.
            StringBuilder many = new StringBuilder("<Delete>");
            for (int i = 0; i < 20; i++) many.Append("<Object><Key>k").Append(i).Append("</Key><VersionId>v").Append(i).Append("</VersionId></Object>");
            many.Append("</Delete>");
            ids.Clear();
            Check.True(S3DeleteObjectsBody.NamesVersion(Encoding.UTF8.GetBytes(many.ToString()), false, ids, 5), "many versions");
            Check.Equal(5, ids.Count, "at most the maximum kept");
            return Task.CompletedTask;
        }

        private static bool Names(string body, bool chunked, List<string> ids)
        {
            return S3DeleteObjectsBody.NamesVersion(Encoding.UTF8.GetBytes(body), chunked, ids);
        }

        private static string Chunked(string body)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            int half = bytes.Length / 2;
            string first = Encoding.UTF8.GetString(bytes, 0, half);
            string second = Encoding.UTF8.GetString(bytes, half, bytes.Length - half);
            return half.ToString("x", System.Globalization.CultureInfo.InvariantCulture) + ";chunk-signature=abc\r\n" + first + "\r\n"
                + (bytes.Length - half).ToString("x", System.Globalization.CultureInfo.InvariantCulture) + ";chunk-signature=def\r\n" + second + "\r\n"
                + "0;chunk-signature=0\r\nx-amz-checksum-crc32:AAAAAA==\r\n\r\n";
        }

        #endregion

        #region Audit

        private static Task AuditDetailAsync()
        {
            Check.True(VersionDeleteAudit.Describe(null) == null, "no version IDs, no description");
            Check.Equal("version ID abc", VersionDeleteAudit.Describe(new List<string> { "abc" }), "one version ID");
            Check.Equal("version ID (empty)", VersionDeleteAudit.Describe(new List<string> { "" }), "an empty version ID");
            Check.Equal("2 version IDs: a, b", VersionDeleteAudit.Describe(new List<string> { "a", "b" }), "two version IDs");

            List<string> many = new List<string>();
            for (int i = 0; i < 1000; i++) many.Add(i.ToString("D32", System.Globalization.CultureInfo.InvariantCulture));
            string text = VersionDeleteAudit.Describe(many)!;
            Check.True(text.Length <= VersionDeleteAudit.MaxDescriptionLength, "within the column (" + text.Length + ")");
            Check.True(text.StartsWith("1000 version IDs: ", StringComparison.Ordinal), "counts them all: " + text);
            Check.True(text.EndsWith(" more)", StringComparison.Ordinal), "says how many are left out: " + text);
            string longId = VersionDeleteAudit.Describe(new List<string> { new string('v', 500) })!;
            Check.True(longId.Length <= VersionDeleteAudit.MaxDescriptionLength, "a long client-sent ID is shortened");

            RequestContext context = new RequestContext();
            context.Protocol = ProtocolEnum.S3;
            context.TenantId = "ten_a";
            for (int i = 0; i < VersionDeleteAudit.MaxVersionIds + 5; i++) VersionDeleteAudit.Add(context, "v" + i);
            Check.Equal(VersionDeleteAudit.MaxVersionIds, context.VersionIds.Count, "a context keeps at most the maximum");

            RequestContext one = new RequestContext();
            one.TenantId = "ten_a";
            one.RequestType = OperationScopeMap.VersionDeleteRequestType;
            VersionDeleteAudit.Add(one, "3HL4kqtJlcpXroDTDmJ");
            AuditRecord denial = AuditRecordFactory.FromContext(AuditEventTypeEnum.AuthorizationDenied, one);
            Check.Equal("version ID 3HL4kqtJlcpXroDTDmJ", denial.StatusDescription, "a denial names the version ID");
            AuditRecord deleted = VersionDeleteAudit.Record(one, "ten_a", "ctr_1", 204);
            Check.Equal(AuditEventTypeEnum.ObjectVersionDeleted, deleted.EventType, "event type");
            Check.Equal("ctr_1", deleted.ResourceId, "the container");
            Check.Equal("objectVersion", deleted.ResourceType, "resource type");
            Check.Equal("objectVersion:delete", deleted.RequiredPermission, "permission");
            Check.Equal(204, deleted.StatusCode, "status");
            Check.Equal("version ID 3HL4kqtJlcpXroDTDmJ", deleted.StatusDescription, "the version ID");
            Check.True(AuditRecordFactory.FromContext(AuditEventTypeEnum.AuthorizationDenied, new RequestContext()).StatusDescription == null, "other requests carry no description");
            return Task.CompletedTask;
        }

        #endregion

        #region Rewrite

        private static Task ListVersionsRewriteAsync()
        {
            Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.Ordinal) { { "wx-abc123", "photos" } };
            string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><ListVersionsResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Name>wx-abc123</Name><Prefix></Prefix><KeyMarker></KeyMarker><VersionIdMarker></VersionIdMarker><MaxKeys>1000</MaxKeys><IsTruncated>false</IsTruncated>"
                + "<Version><Key>wx-abc123</Key><VersionId>v1</VersionId><IsLatest>true</IsLatest></Version><DeleteMarker><Key>k</Key><VersionId>v0</VersionId><IsLatest>false</IsLatest></DeleteMarker></ListVersionsResult>";
            string rewritten = S3ResponseRewriter.RewriteXml(xml, names);
            Check.True(rewritten.Contains("<Name>photos</Name>", StringComparison.Ordinal), "the bucket is the frontend name: " + rewritten);
            Check.True(rewritten.Contains("<Key>wx-abc123</Key>", StringComparison.Ordinal), "a key that happens to read like a backend name is left alone");
            Check.False(rewritten.Contains("<Name>wx-", StringComparison.Ordinal), "no backend name remains in Name");
            Check.True(S3RequestClassifier.Classify("GET", "/b", SigV4.QueryValues("list-type=2"), null).RewritesBody, "lists rewrite bodies");
            return Task.CompletedTask;
        }

        #endregion

        #region Data-Plane

        private static async Task DataPlaneAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                Dictionary<string, string> editor = WardenHarness.Headers(s.EditorA);

                // REST: a permanent delete is refused with ObjectVersion:Delete and audited with its version ID.
                WardenRestReply refused = await h.RestAsync(HttpMethod.Delete, "/v1.0/containers/open/object?key=k&versionId=3HL4kqtJlcpXroDTDmJ", editor, null, ct).ConfigureAwait(false);
                Check.Equal(403, refused.Status, "REST permanent delete as editor: " + refused);
                Check.True(refused.Body.Contains("objectVersion:delete", StringComparison.Ordinal), "the denial names objectVersion:delete: " + refused.Body);
                await ExpectDenialAsync(h, s.EditorA.Credential.Id, "version ID 3HL4kqtJlcpXroDTDmJ", ct).ConfigureAwait(false);
                WardenRestReply spelled = await h.RestAsync(HttpMethod.Delete, "/v1.0/containers/open/object?key=k&VERSIONID=x", editor, null, ct).ConfigureAwait(false);
                Check.Equal(403, spelled.Status, "any spelling of versionId: " + spelled);

                // REST: the ordinary delete still works for the editor.
                WardenRestReply deleted = await h.RestAsync(HttpMethod.Delete, "/v1.0/containers/open/object?key=k", editor, null, ct).ConfigureAwait(false);
                Check.True(deleted.Status >= 200 && deleted.Status < 300, "REST delete as editor: " + deleted);

                using (AmazonS3Client s3 = h.S3Client(s.EditorA))
                using (AmazonS3Client admin = h.S3Client(s.AdminA))
                {
                    await admin.PutObjectAsync(new PutObjectRequest { BucketName = "open", Key = "a", ContentBody = "a" }, ct).ConfigureAwait(false);
                    await admin.PutObjectAsync(new PutObjectRequest { BucketName = "open", Key = "b", ContentBody = "b" }, ct).ConfigureAwait(false);

                    // DeleteObjects without version IDs: the body was read, found plain, and forwarded intact.
                    DeleteObjectsResponse plain = await s3.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = "open", Objects = new List<KeyVersion> { new KeyVersion { Key = "a" }, new KeyVersion { Key = "b" } } }, ct).ConfigureAwait(false);
                    Check.Equal(2, plain.DeletedObjects?.Count ?? 0, "DeleteObjects without versions deletes both");

                    // DeleteObjects naming a version: refused for the editor.
                    AmazonS3Exception? denied = null;
                    try
                    {
                        await s3.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = "open", Objects = new List<KeyVersion> { new KeyVersion { Key = "a" }, new KeyVersion { Key = "b", VersionId = "3HL4kqtJlcpXroDTDmJ" } } }, ct).ConfigureAwait(false);
                    }
                    catch (AmazonS3Exception ex)
                    {
                        denied = ex;
                    }

                    Check.NotNull(denied, "DeleteObjects with a version ID is refused for the editor");
                    Check.Equal(403, (int)denied!.StatusCode, "403");
                    await ExpectDenialAsync(h, s.EditorA.Credential.Id, "version ID 3HL4kqtJlcpXroDTDmJ", ct).ConfigureAwait(false);
                }

                // WebSockets and MCP: ObjectDelete with a VersionId is refused for the editor.
                await using (WardenWsClient socket = await h.WebsocketAsync(editor, ct).ConfigureAwait(false))
                {
                    string reply = await socket.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectDelete\",\"Container\":\"open\",\"Key\":\"k\",\"VersionId\":\"wsv1\"}", ct).ConfigureAwait(false);
                    Check.True(reply.Contains("\"StatusCode\":403", StringComparison.Ordinal), "WebSocket permanent delete as editor: " + reply);
                    await ExpectDenialAsync(h, s.EditorA.Credential.Id, "version ID wsv1", ct).ConfigureAwait(false);
                }

                // A tenant administrator's permanent delete of the null version (the only version of an object in an
                // unversioned container) goes through and is audited as ObjectVersionDeleted, on REST and S3.
                Dictionary<string, string> adminHeaders = WardenHarness.Headers(s.AdminA);
                WardenRestReply written = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/open/object?key=n1", adminHeaders, new StringContent("null version", Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                Check.True(written.Status >= 200 && written.Status < 300, "write n1: " + written);
                WardenRestReply nullDelete = await h.RestAsync(HttpMethod.Delete, "/v1.0/containers/open/object?key=n1&versionId=null", adminHeaders, null, ct).ConfigureAwait(false);
                Check.True(nullDelete.Status >= 200 && nullDelete.Status < 300, "REST permanent delete as tenant administrator: " + nullDelete);
                await ExpectDeletedAsync(h, s.AdminA.Credential.Id, ProtocolEnum.Rest, s.Open.Id, ct).ConfigureAwait(false);
                using (AmazonS3Client adminS3 = h.S3Client(s.AdminA))
                {
                    await adminS3.PutObjectAsync(new PutObjectRequest { BucketName = "open", Key = "n2", ContentBody = "n" }, ct).ConfigureAwait(false);
                    await adminS3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = "open", Key = "n2", VersionId = "null" }, ct).ConfigureAwait(false);
                    await ExpectDeletedAsync(h, s.AdminA.Credential.Id, ProtocolEnum.S3, s.Open.Id, ct).ConfigureAwait(false);
                }

                WardenMcpHttpClient mcp = h.Mcp(editor);
                WardenRestReply init = await mcp.InitializeAsync(ct).ConfigureAwait(false);
                Check.Equal(200, init.Status, "initialize: " + init);
                WardenRestReply tool = await mcp.CallAsync("pepperx_object_delete", "{\"container\":\"open\",\"key\":\"k\",\"versionId\":\"mcpv1\"}", ct).ConfigureAwait(false);
                Check.True(WardenMcpHttpClient.Failed(tool), "MCP permanent delete as editor: " + tool);
                await ExpectDenialAsync(h, s.EditorA.Credential.Id, "version ID mcpv1", ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectDeletedAsync(WardenHarness h, string principalId, ProtocolEnum protocol, string containerId, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                AuditFilter filter = new AuditFilter();
                filter.EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.ObjectVersionDeleted };
                EnumerationQuery query = new EnumerationQuery();
                query.MaxResults = 1000;
                EnumerationResult<AuditRecord> page = await h.Server.Audit!.EnumerateSystemAsync(filter, query, ct).ConfigureAwait(false);
                foreach (AuditRecord record in page.Objects)
                {
                    if (record.PrincipalId != principalId && record.CredentialId != principalId) continue;
                    if (record.Protocol != protocol) continue;
                    Check.Equal(containerId, record.ResourceId, protocol + ": the container");
                    Check.Equal("version ID null", record.StatusDescription, protocol + ": the version ID");
                    Check.True(record.StatusCode >= 200 && record.StatusCode < 300, protocol + ": the node's status");
                    return;
                }

                await Task.Delay(50, ct).ConfigureAwait(false);
            }

            throw new Exception("Assertion failed: no ObjectVersionDeleted record on " + protocol);
        }

        private static async Task ExpectDenialAsync(WardenHarness h, string principalId, string description, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                AuditFilter filter = new AuditFilter();
                filter.EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.AuthorizationDenied };
                EnumerationQuery query = new EnumerationQuery();
                query.MaxResults = 1000;
                EnumerationResult<AuditRecord> page = await h.Server.Audit!.EnumerateSystemAsync(filter, query, ct).ConfigureAwait(false);
                foreach (AuditRecord record in page.Objects)
                {
                    if (record.PrincipalId != principalId && record.CredentialId != principalId) continue;
                    if (record.RequiredPermission != "objectVersion:delete") continue;
                    if (record.StatusDescription == description) return;
                }

                await Task.Delay(50, ct).ConfigureAwait(false);
            }

            throw new Exception("Assertion failed: no ObjectVersion:Delete denial audited with '" + description + "'");
        }

        #endregion
    }
}

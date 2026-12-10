namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.Rest;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// W8 without a node: response rewriting (backend names to frontend names, foreign rows dropped, error text),
    /// payload classification of commands and transactions, the decision body routes, path canonicalization, the
    /// container list query, the OpenAPI rewrite, and the REST protocol settings.
    /// </summary>
    public static class WardenRestSuite
    {
        private const string _SuiteId = "WardenRest";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden REST data plane",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "RewriteJson", "JSON bodies: names, IDs, RESP indexes mapped; foreign rows dropped; nothing backend-shaped survives", _ => RewriteJsonAsync()),
                    new TestCaseDescriptor(_SuiteId, "RewriteText", "Error text and headers: mapped names replaced at token boundaries; other backend names hidden", _ => RewriteTextAsync()),
                    new TestCaseDescriptor(_SuiteId, "Payload", "Commands and transactions are classified from the body; unknown commands are unmapped", _ => PayloadAsync()),
                    new TestCaseDescriptor(_SuiteId, "Routes", "Body routes cover every payload route; canonical paths carry the backend name", _ => RoutesAsync()),
                    new TestCaseDescriptor(_SuiteId, "ListQuery", "Container list queries filter, sort, and validate", _ => ListQueryAsync()),
                    new TestCaseDescriptor(_SuiteId, "OpenApi", "The OpenAPI rewrite adds Warden's schemes and token routes and marks system-only routes", _ => OpenApiAsync()),
                    new TestCaseDescriptor(_SuiteId, "Settings", "DataPlane.RestProtocol validates its ranges and sets the endpoint's body hooks", _ => SettingsAsync())
                });
        }

        private static Dictionary<string, RestContainerRef> Map(params FrontendContainer[] containers)
        {
            RestRequestState state = new RestRequestState();
            foreach (FrontendContainer container in containers) state.Touch(container, container.Name == "images" ? 4 : null);
            return state.Containers;
        }

        private static FrontendContainer Container(string name, string backend)
        {
            FrontendContainer container = new FrontendContainer();
            container.Name = name;
            container.BackendName = backend;
            container.State = ContainerStateEnum.Active;
            return container;
        }

        private static Task RewriteJsonAsync()
        {
            RestJsonRewriter rewriter = new RestJsonRewriter("wx-");
            FrontendContainer images = Container("images", "wx-0123456789abcdefghij");
            Dictionary<string, RestContainerRef> map = Map(images);

            string container = rewriter.RewriteJson("{\"Id\":\"ctr_node\",\"Name\":\"wx-0123456789abcdefghij\",\"RespDatabaseIndex\":9,\"ObjectCount\":2}", map, true);
            JsonObject parsed = (JsonObject)JsonNode.Parse(container)!;
            Check.Equal("images", parsed["Name"]!.GetValue<string>(), "Name mapped");
            Check.Equal(images.Id, parsed["Id"]!.GetValue<string>(), "Id is Warden's container ID");
            Check.Equal(4, parsed["RespDatabaseIndex"]!.GetValue<int>(), "the tenant's RESP index");
            Check.Equal(2, parsed["ObjectCount"]!.GetValue<int>(), "other fields kept");

            string search = rewriter.RewriteJson("{\"Objects\":[{\"ContainerName\":\"wx-0123456789abcdefghij\",\"ContainerId\":\"ctr_a\",\"Key\":\"k1\"},{\"ContainerName\":\"wx-zzzzzzzzzzzzzzzzzzzz\",\"ContainerId\":\"ctr_b\",\"Key\":\"k2\"}]}", map, true);
            Check.False(search.Contains("wx-", StringComparison.Ordinal), "nothing backend-shaped survives: " + search);
            Check.True(search.Contains("\"ContainerName\":\"images\"", StringComparison.Ordinal), "mapped row kept: " + search);
            Check.True(search.Contains("\"ContainerId\":\"" + images.Id + "\"", StringComparison.Ordinal), "ContainerId mapped: " + search);
            Check.False(search.Contains("\"k2\"", StringComparison.Ordinal), "foreign row dropped: " + search);

            string keyed = rewriter.RewriteJson("{\"Breakdown\":{\"wx-0123456789abcdefghij\":5,\"wx-zzzzzzzzzzzzzzzzzzzz\":7},\"Names\":[\"wx-0123456789abcdefghij\",\"wx-zzzzzzzzzzzzzzzzzzzz\"]}", map, true);
            Check.False(keyed.Contains("wx-", StringComparison.Ordinal), "keys and arrays cleaned: " + keyed);
            Check.True(keyed.Contains("\"images\":5", StringComparison.Ordinal), "mapped key: " + keyed);
            Check.False(keyed.Contains(":7", StringComparison.Ordinal), "foreign key removed: " + keyed);

            string untouched = "{\"Key\":\"hello\"}";
            Check.True(ReferenceEquals(untouched, rewriter.RewriteJson(untouched, map, true)) || rewriter.RewriteJson(untouched, map, true) == untouched, "bodies with no names unchanged");
            string notJson = rewriter.RewriteJson("container wx-0123456789abcdefghij missing", map, true);
            Check.Equal("container images missing", notJson, "non-JSON falls back to text");

            // An object write's reply names no container: the node's ContainerId becomes the request's container's.
            string write = "{\"ExtentId\":\"ext_1\",\"Key\":\"k1\",\"ContainerId\":\"ctr_node\",\"SizeBytes\":2}";
            JsonObject written = (JsonObject)JsonNode.Parse(rewriter.RewriteJson(write, map, true))!;
            Check.Equal(images.Id, written["ContainerId"]!.GetValue<string>(), "the only container's ID replaces the node's");
            FrontendContainer archive = Container("archive", "wx-aaaaaaaaaaaaaaaaaaaa");
            Dictionary<string, RestContainerRef> two = Map(images, archive);
            RestContainerRef target = two["wx-aaaaaaaaaaaaaaaaaaaa"];
            written = (JsonObject)JsonNode.Parse(rewriter.RewriteJson(write, two, true, target))!;
            Check.Equal(archive.Id, written["ContainerId"]!.GetValue<string>(), "the request's container when several are named (a copy)");
            string blank = rewriter.RewriteJson(write, two, true);
            Check.False(blank.Contains("ctr_", StringComparison.Ordinal), "a backend ID with no known container is blanked: " + blank);
            string keep = "{\"ContainerId\":\"" + images.Id + "\",\"Key\":\"k1\"}";
            Check.Equal(images.Id, ((JsonObject)JsonNode.Parse(rewriter.RewriteJson(keep, two, true))!)["ContainerId"]!.GetValue<string>(), "Warden's own ID is kept");
            return Task.CompletedTask;
        }

        private static Task RewriteTextAsync()
        {
            RestJsonRewriter rewriter = new RestJsonRewriter("wx-");
            Dictionary<string, RestContainerRef> map = Map(Container("images", "wx-0123456789abcdefghij"));
            Check.Equal("Container 'images' was not found.", rewriter.RewriteText("Container 'wx-0123456789abcdefghij' was not found.", map), "mapped name in an error");
            Check.Equal("images/hello.txt", rewriter.RewriteText("wx-0123456789abcdefghij/hello.txt", map), "mapped name in a copy source");
            string hidden = rewriter.RewriteText("Other container wx-zzzzzzzzzzzzzzzzzzzz exists.", map);
            Check.Equal("Other container " + RestJsonRewriter.Hidden + " exists.", hidden, "unmapped name hidden");
            Check.Equal("x-wx-thing", rewriter.RewriteText("x-wx-thing", map), "no match inside a longer token");
            string escaped = rewriter.RewriteJson("{\"Error\":\"NotEmpty\",\"Message\":\"Container \\u0027wx-0123456789abcdefghij\\u0027 and \\u0027wx-zzzzzzzzzzzzzzzzzzzz\\u0027\"}", map, false);
            Check.True(escaped.Contains("Container 'images' and '" + RestJsonRewriter.Hidden + "'", StringComparison.Ordinal), "JSON escapes cannot hide a name in an error message: " + escaped);
            Check.True(rewriter.LooksLikeBackend("wx-abc"), "backend-shaped");
            Check.False(rewriter.LooksLikeBackend("images"), "frontend-shaped");
            return Task.CompletedTask;
        }

        private static Task PayloadAsync()
        {
            OperationScope get = RestPayload.ClassifyCommand((JsonObject)JsonNode.Parse("{\"Command\":\"GET\"}")!);
            Check.Equal(OperationTypeEnum.Read, get.OperationType, "GET reads");
            OperationScope set = RestPayload.ClassifyCommand((JsonObject)JsonNode.Parse("{\"Command\":\"set\",\"Arguments\":[\"v\"]}")!);
            Check.True(set.IsMapped && set.OperationType != OperationTypeEnum.Read, "SET writes");
            OperationScope sub = RestPayload.ClassifyCommand((JsonObject)JsonNode.Parse("{\"Command\":\"XGROUP\",\"Arguments\":[\"CREATE\",\"g\",\"$\"]}")!);
            Check.True(sub.IsMapped, "subcommand as the first argument");
            OperationScope unknown = RestPayload.ClassifyCommand((JsonObject)JsonNode.Parse("{\"Command\":\"FROBNICATE\"}")!);
            Check.False(unknown.IsMapped, "unknown commands are unmapped");
            OperationScope missing = RestPayload.ClassifyCommand(new JsonObject());
            Check.False(missing.IsMapped, "no command is unmapped");

            List<OperationScope> tx = RestPayload.ClassifyTransaction((JsonObject)JsonNode.Parse("{\"Watch\":[{\"Key\":\"a\",\"Version\":1}],\"Commands\":[{\"Command\":\"GET\",\"Key\":\"a\"},{\"Command\":\"DEL\",\"Key\":\"a\"}]}")!);
            bool deletes = false;
            foreach (OperationScope scope in tx)
            {
                Check.True(scope.IsMapped, "every transaction scope mapped");
                if (scope.OperationType == OperationTypeEnum.Delete) deletes = true;
            }

            Check.True(deletes, "DEL in a transaction needs delete");
            List<OperationScope> bad = RestPayload.ClassifyTransaction((JsonObject)JsonNode.Parse("{\"Commands\":[{\"Command\":\"GET\"},{\"Command\":\"FROBNICATE\"}]}")!);
            Check.Equal(1, bad.Count, "one unmapped scope");
            Check.False(bad[0].IsMapped, "an unknown command fails the transaction");

            Check.True(RestPayload.ParseObject(ReadOnlyMemory<byte>.Empty) != null, "an empty body is an empty object");
            Check.Equal(null, RestPayload.ParseObject(Encoding.UTF8.GetBytes("[1,2]")), "a JSON array is not an object");
            bool valid;
            Check.Equal(null, RestPayload.GetStrings((JsonObject)JsonNode.Parse("{\"Containers\":null}")!, "containers", out valid), "null list");
            Check.True(valid, "null is valid");
            RestPayload.GetStrings((JsonObject)JsonNode.Parse("{\"Containers\":[1]}")!, "Containers", out valid);
            Check.False(valid, "numbers are not names");
            return Task.CompletedTask;
        }

        private static Task RoutesAsync()
        {
            Dictionary<string, List<string>> routes = RestBodyRoutes.Build();
            int buffered = 0;
            foreach (RouteTemplate route in OperationScopeMap.RestRoutes)
            {
                if (!RestBodyRoutes.IsBuffered(route.Scope.RequestType)) continue;
                buffered++;
                List<string>? list;
                Check.True(routes.TryGetValue(route.Method, out list) && list!.Contains(route.Template), route.Method + " " + route.Template + " buffers its body");
            }

            Check.True(buffered >= 10, "every payload route is buffered");
            Dictionary<string, string>? parameters;
            RouteTemplate? matched = null;
            foreach (RouteTemplate route in OperationScopeMap.RestRoutes)
            {
                if (route.TryMatch("PUT", "/V1.0/Containers/images/multipart-uploads/mpu_1/parts/2", out parameters))
                {
                    matched = route;
                    break;
                }
            }

            Check.NotNull(matched, "upload part matched");
            Check.Equal("/v1.0/containers/wx-abc/multipart-uploads/mpu_1/parts/2", RestDecisionHandler.CanonicalPath(matched!, "/V1.0/Containers/images/multipart-uploads/mpu_1/parts/2", "wx-abc"), "literal segments from the template, the backend name, raw parameters");
            Check.Equal("/", RestDecisionHandler.CanonicalPath(new RouteTemplate("GET", "/", OperationScopeMap.Unmapped), "/", null), "root");
            return Task.CompletedTask;
        }

        private static Task ListQueryAsync()
        {
            List<FrontendContainer> containers = new List<FrontendContainer>
            {
                Container("beta", "wx-b"),
                Container("alpha", "wx-a"),
                Container("Gamma", "wx-g")
            };
            containers[0].CreatedUtc = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
            containers[1].CreatedUtc = new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc);
            containers[2].CreatedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            ContainerListQuery query = new ContainerListQuery();
            NameValueCollection qs = new NameValueCollection();
            qs["ordering"] = "keyascending";
            qs["maxResults"] = "5000";
            Check.Equal(null, query.FromQuery(qs, 1000), "valid query");
            Check.Equal(1000, query.MaxResults, "page size capped");
            List<FrontendContainer> sorted = new List<FrontendContainer>(containers);
            query.Sort(sorted);
            Check.Equal("Gamma,alpha,beta", sorted[0].Name + "," + sorted[1].Name + "," + sorted[2].Name, "ordinal key order");

            ContainerListQuery created = new ContainerListQuery();
            Check.Equal(null, created.FromBody(new JsonObject(), 1000), "empty body");
            sorted = new List<FrontendContainer>(containers);
            created.Sort(sorted);
            Check.Equal("alpha", sorted[0].Name, "created descending by default");

            ContainerListQuery prefix = new ContainerListQuery();
            Check.Equal(null, prefix.FromBody((JsonObject)JsonNode.Parse("{\"Prefix\":\"g\",\"CaseInsensitive\":true}")!, 1000), "prefix body");
            Check.True(prefix.Matches(containers[2]) && !prefix.Matches(containers[0]), "case-insensitive prefix");
            ContainerListQuery names = new ContainerListQuery();
            Check.Equal(null, names.FromBody((JsonObject)JsonNode.Parse("{\"Names\":[\"beta\"],\"CreatedAfterUtc\":\"2026-01-02T00:00:00Z\"}")!, 1000), "names body");
            Check.True(names.Matches(containers[0]) && !names.Matches(containers[1]), "names filter");
            Check.True(new ContainerListQuery().FromBody((JsonObject)JsonNode.Parse("{\"Ordering\":\"Sideways\"}")!, 1000) != null, "bad ordering refused");
            Check.True(new ContainerListQuery().FromBody((JsonObject)JsonNode.Parse("{\"Names\":[1]}")!, 1000) != null, "bad names refused");
            return Task.CompletedTask;
        }

        private static Task OpenApiAsync()
        {
            string document = "{\"openapi\":\"3.0.1\",\"info\":{\"title\":\"PepperX\"},\"paths\":{"
                + "\"/v1.0/containers/{container}/object\":{\"get\":{\"summary\":\"Read\"}},"
                + "\"/v1.0/admin/stats\":{\"get\":{\"summary\":\"Stats\"}},"
                + "\"/v1.0/api/health\":{\"get\":{\"summary\":\"Health\"}},"
                + "\"/v1.0/secret\":{\"get\":{\"summary\":\"Unknown\"}}}}";
            JsonObject root = (JsonObject)JsonNode.Parse(RestOpenApi.Rewrite(document))!;
            JsonObject paths = (JsonObject)root["paths"]!;
            Check.True(root["components"]!["securitySchemes"]!["bearerAuth"] != null, "bearer scheme");
            Check.True(paths["/v1.0/token"] != null && paths["/v1.0/whoami"] != null, "token routes added");
            Check.Equal(true, paths["/v1.0/admin/stats"]!["get"]!["x-warden-system-admin-only"]!.GetValue<bool>(), "admin route marked");
            Check.Equal(true, paths["/v1.0/secret"]!["get"]!["x-warden-unavailable"]!.GetValue<bool>(), "unmapped route marked");
            Check.True(paths["/v1.0/containers/{container}/object"]!["get"]!["x-warden-permission"] != null, "permission named");
            Check.Equal("not json", RestOpenApi.Rewrite("not json"), "non-JSON unchanged");
            return Task.CompletedTask;
        }

        private static Task SettingsAsync()
        {
            RestProtocolSettings settings = new RestProtocolSettings();
            Check.Equal(1024L * 1024, settings.DecisionBodyLimitBytes, "default decision body limit");
            Check.Equal(1000, settings.MaxListResults, "default page cap");
            settings.DecisionBodyLimitBytes = 128L * 1024 * 1024;
            Check.Equal(128L * 1024 * 1024, settings.DecisionBodyLimitBytes, "128 MiB, which Switchboard 7.2 inspects (SB-5)");
            Check.Throws<ArgumentOutOfRangeException>(() => settings.DecisionBodyLimitBytes = 128L * 1024 * 1024 + 1, "over PepperX's 128 MiB");
            settings.ResponseBufferLimitBytes = 128L * 1024 * 1024;
            Check.Throws<ArgumentOutOfRangeException>(() => settings.ResponseBufferLimitBytes = 128L * 1024 * 1024 + 1, "response buffer over 128 MiB");
            settings.DecisionBodyLimitBytes = 1024L * 1024;
            Check.Throws<ArgumentOutOfRangeException>(() => settings.MaxListResults = 0, "page cap at least 1");
            Check.Throws<ArgumentOutOfRangeException>(() => settings.ResponseBufferLimitBytes = 1024, "response buffer at least 64 KiB");

            WardenSettings warden = new WardenSettings();
            warden.DataPlane.RestProtocol.DecisionBodyLimitBytes = 65536;
            SwitchboardConfiguration sb = SwitchboardSettingsBuilder.Configuration(warden);
            bool found = false;
            foreach (ApiEndpoint endpoint in sb.Endpoints)
            {
                if (endpoint.Identifier != DataPlaneIds.RestEndpoint) continue;
                found = true;
                Check.Equal(65536L, endpoint.Hooks.DecisionBodyLimitBytes, "decision body limit");
                Check.True(endpoint.Hooks.DecisionBodyRoutes.ContainsKey("POST"), "body routes");
            }

            Check.True(found, "REST endpoint");
            return Task.CompletedTask;
        }
    }
}

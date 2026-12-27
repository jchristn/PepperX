namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Reflection;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Resp;
    using PepperX.Server.Api.Websockets;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using PepperX.Warden.Server.DataPlane.Smb;
    using Touchstone.Core;

    /// <summary>
    /// W21.1 (D6, D8): the operation scope map covers everything PepperX exposes. Starts PepperX in process (Memory
    /// mode, so no database is needed), reads its <c>/openapi.json</c>, <c>WsOperationEnum</c>, MCP <c>tools/list</c>,
    /// the P3 command catalog, and the node's <c>COMMAND LIST</c>, and fails when an operation has no row in
    /// <see cref="OperationScopeMap"/>, is classified by the wrong row, or when a row names something PepperX no longer
    /// serves. The failure lists every finding with its surface.
    /// </summary>
    public static class WardenCoverageSuite
    {
        #region Private-Members

        private const string _SuiteId = "WardenCoverage";
        private const string _McpVersion = "2025-11-25";

        /// <summary>
        /// Map rows Warden answers itself on the REST data port (D7), so they are reachable without appearing in
        /// PepperX's <c>/openapi.json</c>.
        /// </summary>
        private static readonly HashSet<string> _WardenOwnRest = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "POST /v1.0/token",
            "POST /v1.0/token/refresh",
            "GET /v1.0/token",
            "GET /v1.0/token/details",
            "DELETE /v1.0/token",
            "GET /v1.0/whoami"
        };

        /// <summary>
        /// Request types the data plane classifies from a payload (W5.6): <c>ClassifyCommand</c>,
        /// <c>ClassifyTransaction</c>, and <c>ClassifyAnalyticsView</c>. A payload-dependent row with any other request
        /// type has no classifier and can never be permitted.
        /// </summary>
        private static readonly HashSet<string> _PayloadClassified = new HashSet<string>(StringComparer.Ordinal)
        {
            "Command",
            "Transaction",
            "Analytics"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden coverage",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Detects", "The gate reports an operation on each surface that the map does not cover", _ => DetectsAsync()),
                    new TestCaseDescriptor(_SuiteId, "Covered", "Every REST route, WebSocket operation, MCP tool, and RESP command PepperX exposes, and every method of Warden's NFS file system, has a reachable row in the operation scope map", CoveredAsync)
                });
        }

        /// <summary>
        /// Compare a surface with the operation scope map.
        /// </summary>
        /// <param name="surface">What PepperX exposes.</param>
        /// <returns>Every finding, grouped by surface. Never null; empty when the map covers the surface exactly.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="surface"/> is null.</exception>
        public static List<CoverageGap> Evaluate(PepperXSurface surface)
        {
            if (surface == null) throw new ArgumentNullException(nameof(surface));
            List<CoverageGap> gaps = new List<CoverageGap>();
            EvaluateRest(surface, gaps);
            EvaluateWebSocket(surface, gaps);
            EvaluateMcp(surface, gaps);
            EvaluateResp(surface, gaps);
            EvaluateNfs(surface, gaps);
            EvaluateSmb(surface, gaps);
            EvaluatePayloadRows(gaps);
            return gaps;
        }

        /// <summary>
        /// Format findings for a failure message, one per line.
        /// </summary>
        /// <param name="gaps">Findings.</param>
        /// <returns>The message. Never null.</returns>
        public static string Describe(IReadOnlyList<CoverageGap> gaps)
        {
            if (gaps == null || gaps.Count == 0) return "no gaps";
            StringBuilder sb = new StringBuilder();
            sb.Append(gaps.Count).Append(" operation scope map gap(s); fix src/PepperX.Warden.Core/Security/OperationScopeMap.cs:");
            foreach (CoverageGap gap in gaps)
            {
                sb.Append(Environment.NewLine).Append("  ").Append(gap.ToString());
            }

            return sb.ToString();
        }

        #endregion

        #region Private-Methods

        private static Task DetectsAsync()
        {
            PepperXSurface surface = new PepperXSurface();
            surface.RestOperations.Add("GET /v1.0/coverage-probe/{id}");
            surface.RestOperations.Add("PATCH /v1.0/containers/{container}");
            surface.WebSocketOperations.Add("CoverageProbe");
            surface.McpTools.Add("pepperx_coverage_probe");
            surface.RespCommands.Add("coverageprobe");
            surface.NfsMethods.Add("CoverageProbeAsync");
            surface.SmbMethods.Add("SmbProbeAsync");
            List<CoverageGap> gaps = Evaluate(surface);

            Check.True(Has(gaps, "REST", "GET /v1.0/coverage-probe/{id}"), "unmapped REST route reported");
            Check.True(Has(gaps, "REST", "PATCH /v1.0/containers/{container}"), "unmapped REST method reported");
            Check.True(Has(gaps, "WebSocket", "CoverageProbe"), "unmapped WebSocket operation reported");
            Check.True(Has(gaps, "MCP", "pepperx_coverage_probe"), "unmapped MCP tool reported");
            Check.True(Has(gaps, "RESP", "coverageprobe"), "unmapped RESP command reported");
            Check.True(Has(gaps, "NFS", "CoverageProbeAsync"), "an NFS file system method with no operation row is reported");
            Check.True(Has(gaps, "NFS", "ReadFileAsync"), "an NFS operation row for a method the file system does not implement is reported");
            Check.True(Has(gaps, "SMB", "SmbProbeAsync"), "an SMB interface method with no operation row is reported");
            Check.True(Has(gaps, "SMB", "WriteAsync"), "an SMB operation row for a method Warden does not implement is reported");
            Check.True(Has(gaps, "WebSocket", "ObjectRead"), "a map row PepperX does not expose is reported");
            Check.True(Has(gaps, "MCP", "pepperx_object_read"), "an MCP tool row PepperX does not list is reported");
            Check.True(Has(gaps, "REST", "GET /v1.0/containers/{container}/object"), "a REST row PepperX does not serve is reported");
            Check.False(Has(gaps, "REST", "POST /v1.0/token"), "Warden's own token route is not reported");
            string text = Describe(gaps);
            Check.True(text.Contains("[REST] GET /v1.0/coverage-probe/{id}", StringComparison.Ordinal), "the message names the surface and the operation");
            return Task.CompletedTask;
        }

        private static async Task CoveredAsync(CancellationToken token)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, true, null, token).ConfigureAwait(false))
            {
                PepperXSurface surface = new PepperXSurface();
                await ReadOpenApiAsync(server, surface, token).ConfigureAwait(false);
                foreach (WsOperationEnum op in Enum.GetValues<WsOperationEnum>()) surface.WebSocketOperations.Add(op.ToString());
                await ReadMcpToolsAsync(server.McpTcpPort, surface, token).ConfigureAwait(false);
                await ReadRespCommandsAsync(server.RespPort, surface, token).ConfigureAwait(false);
                ReadNfsMethods(surface);
                ReadSmbMethods(surface);

                // A surface that reads as empty would pass vacuously.
                Check.True(surface.RestOperations.Count > 40, "OpenAPI lists the REST routes (" + surface.RestOperations.Count + ")");
                Check.True(surface.WebSocketOperations.Count > 20, "WsOperationEnum has operations (" + surface.WebSocketOperations.Count + ")");
                Check.True(surface.McpTools.Count > 20, "tools/list lists tools (" + surface.McpTools.Count + ")");
                Check.True(surface.RespCommands.Count > 200, "the catalog and COMMAND LIST list commands (" + surface.RespCommands.Count + ")");
                Check.True(surface.NfsMethods.Count > 20, "Warden's NFS file system implements the OpenNFS interfaces (" + surface.NfsMethods.Count + ")");
                Check.True(surface.SmbMethods.Count > 20, "Warden implements the OpenCIFS interfaces (" + surface.SmbMethods.Count + ")");
                List<CoverageGap> gaps = Evaluate(surface);
                Check.True(gaps.Count == 0, Describe(gaps));
            }
        }

        private static async Task ReadOpenApiAsync(RestTestServer server, PepperXSurface surface, CancellationToken token)
        {
            string json;
            using (HttpResponseMessage response = await server.Client.GetAsync("/openapi.json", token).ConfigureAwait(false))
            {
                Check.True(response.IsSuccessStatusCode, "GET /openapi.json answers (" + (int)response.StatusCode + ")");
                json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            }

            JsonObject? paths = JsonNode.Parse(json)?["paths"]?.AsObject();
            Check.NotNull(paths, "/openapi.json has paths");
            foreach (KeyValuePair<string, JsonNode?> path in paths!)
            {
                if (path.Value is not JsonObject operations) continue;
                foreach (KeyValuePair<string, JsonNode?> operation in operations)
                {
                    string method = operation.Key.ToUpperInvariant();
                    if (method != "GET" && method != "PUT" && method != "POST" && method != "DELETE" && method != "HEAD" && method != "PATCH" && method != "OPTIONS") continue;
                    surface.RestOperations.Add(method + " " + path.Key);
                }
            }
        }

        private static async Task ReadMcpToolsAsync(int port, PepperXSurface surface, CancellationToken token)
        {
            using (TcpClient tcp = new TcpClient())
            {
                await tcp.ConnectAsync(IPAddress.Loopback, port, token).ConfigureAwait(false);
                NetworkStream stream = tcp.GetStream();
                await McpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + _McpVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}", token).ConfigureAwait(false);
                string reply = await McpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\",\"params\":{}}", token).ConfigureAwait(false);
                JsonArray? tools = JsonNode.Parse(reply)?["result"]?["tools"]?.AsArray();
                Check.NotNull(tools, "tools/list returns tools: " + reply);
                foreach (JsonNode? tool in tools!)
                {
                    string? name = tool?["name"]?.GetValue<string>();
                    if (!String.IsNullOrEmpty(name)) surface.McpTools.Add(name);
                }
            }
        }

        private static async Task<string> McpRpcAsync(NetworkStream stream, string json, CancellationToken token)
        {
            // The MCP TCP transport frames each message with a Content-Length header.
            byte[] body = Encoding.UTF8.GetBytes(json);
            byte[] header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length + "\r\n\r\n");
            await stream.WriteAsync(header, token).ConfigureAwait(false);
            await stream.WriteAsync(body, token).ConfigureAwait(false);

            int length = 0;
            while (true)
            {
                string line = await ReadLineAsync(stream, token).ConfigureAwait(false);
                if (line.Length == 0) break;
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = Int32.Parse(line.Substring(15).Trim());
            }

            byte[] response = new byte[length];
            int read = 0;
            while (read < length)
            {
                int n = await stream.ReadAsync(response.AsMemory(read, length - read), token).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException("MCP TCP connection closed mid-message.");
                read += n;
            }

            return Encoding.UTF8.GetString(response);
        }

        private static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken token)
        {
            StringBuilder line = new StringBuilder();
            byte[] one = new byte[1];
            while (true)
            {
                int n = await stream.ReadAsync(one.AsMemory(0, 1), token).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException("MCP TCP connection closed mid-header.");
                if (one[0] == (byte)'\n') return line.ToString().TrimEnd('\r');
                line.Append((char)one[0]);
            }
        }

        private static async Task ReadRespCommandsAsync(int port, PepperXSurface surface, CancellationToken token)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (RespCommandSpec spec in DataTypeCommandCatalog.AllWithSubcommands)
            {
                string name = spec.Name.ToLowerInvariant();
                if (seen.Add(name)) surface.RespCommands.Add(name);
            }

            // The node's own table: a command the node accepts but the catalog lacks would classify as unmapped.
            using (RespPushClient client = await RespPushClient.ConnectAsync(port, token).ConfigureAwait(false))
            {
                string reply = await client.CommandAsync("COMMAND", "LIST").ConfigureAwait(false);
                string[] lines = reply.Split("\r\n", StringSplitOptions.None);
                int live = 0;
                for (int i = 0; i < lines.Length - 1; i++)
                {
                    if (!lines[i].StartsWith("$", StringComparison.Ordinal) || lines[i] == "$-1") continue;
                    string name = lines[i + 1].ToLowerInvariant();
                    live++;
                    i++;
                    if (seen.Add(name)) surface.RespCommands.Add(name);
                }

                Check.True(live > 100, "COMMAND LIST answers (" + live + " commands)");
            }
        }

        private static void EvaluateRest(PepperXSurface surface, List<CoverageGap> gaps)
        {
            HashSet<string> exposed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string operation in surface.RestOperations)
            {
                int space = operation.IndexOf(' ');
                string method = operation.Substring(0, space);
                string template = operation.Substring(space + 1);
                exposed.Add(method + " " + Shape(template));

                Dictionary<string, string>? parameters;
                OperationScope scope = OperationScopeMap.ClassifyRest(method, Concrete(template), out parameters);
                if (!scope.IsMapped)
                {
                    gaps.Add(new CoverageGap("REST", operation, "no row in OperationScopeMap.BuildRest; the route is denied (D6)"));
                    continue;
                }

                RouteTemplate? row = FirstMatch(OperationScopeMap.RestRoutes, method, Concrete(template));
                if (row != null && !String.Equals(Shape(row.Template), Shape(template), StringComparison.OrdinalIgnoreCase))
                {
                    gaps.Add(new CoverageGap("REST", operation, "classified by the row for " + row + " (" + scope.RequestType + "), not a row of its own"));
                    continue;
                }

                if (template.Contains("{container}", StringComparison.Ordinal)
                    && scope.Gate == OperationGateEnum.Authorized
                    && OperationScopeMap.ResourceScopable.Contains(scope.ResourceType)
                    && !String.Equals(scope.ResourceParameter, "container", StringComparison.Ordinal))
                {
                    gaps.Add(new CoverageGap("REST", operation, "row " + scope.RequestType + " does not take its container from the {container} path segment (resource parameter " + (scope.ResourceParameter ?? "null") + ")"));
                }
            }

            foreach (RouteTemplate row in OperationScopeMap.RestRoutes)
            {
                string key = row.Method + " " + row.Template;
                if (_WardenOwnRest.Contains(key)) continue;
                if (!exposed.Contains(row.Method + " " + Shape(row.Template)))
                {
                    gaps.Add(new CoverageGap("REST", key, "map row " + row.Scope.RequestType + " matches no route in PepperX's /openapi.json; it is unreachable (stale or misspelled)"));
                }
            }
        }

        private static void EvaluateWebSocket(PepperXSurface surface, List<CoverageGap> gaps)
        {
            HashSet<string> exposed = new HashSet<string>(surface.WebSocketOperations, StringComparer.Ordinal);
            foreach (string op in surface.WebSocketOperations)
            {
                if (!OperationScopeMap.ClassifyWebSocket(op).IsMapped) gaps.Add(new CoverageGap("WebSocket", op, "no row in OperationScopeMap.BuildWebSocket; the operation is denied (D6)"));
            }

            foreach (string op in OperationScopeMap.WebSocketOperations.Keys)
            {
                if (!exposed.Contains(op)) gaps.Add(new CoverageGap("WebSocket", op, "map row names no WsOperationEnum member; it is unreachable (stale or misspelled)"));
            }
        }

        private static void EvaluateMcp(PepperXSurface surface, List<CoverageGap> gaps)
        {
            HashSet<string> exposed = new HashSet<string>(surface.McpTools, StringComparer.Ordinal);
            foreach (string tool in surface.McpTools)
            {
                if (!OperationScopeMap.ClassifyMcp("tools/call", tool).IsMapped) gaps.Add(new CoverageGap("MCP", tool, "no row in OperationScopeMap.BuildMcpTools; the tool is denied (D6)"));
            }

            foreach (string tool in OperationScopeMap.McpTools.Keys)
            {
                if (!exposed.Contains(tool)) gaps.Add(new CoverageGap("MCP", tool, "map row names no tool in PepperX's tools/list; it is unreachable (stale or misspelled)"));
            }
        }

        private static void EvaluateResp(PepperXSurface surface, List<CoverageGap> gaps)
        {
            HashSet<string> exposed = new HashSet<string>(surface.RespCommands, StringComparer.Ordinal);
            foreach (string name in surface.RespCommands)
            {
                int bar = name.IndexOf('|');
                if (bar < 0)
                {
                    // A command with subcommands is classified per subcommand; the bare parent is not an operation,
                    // unless the map gives it a row of its own (COMMAND).
                    RespCommandSpec? spec;
                    bool known = DataTypeCommandCatalog.TryGet(name, out spec);
                    if (known && spec != null && spec.Subcommands.Count > 0) continue;
                    if (!known)
                    {
                        if (!OperationScopeMap.ClassifyResp(name, null).IsMapped) gaps.Add(new CoverageGap("RESP", name, "the node accepts it but the P3 catalog (DataTypeCommandCatalog) does not list it, so it classifies as unmapped and is denied (D6)"));
                        continue;
                    }
                }

                OperationScope scope = bar < 0 ? OperationScopeMap.ClassifyResp(name, null) : OperationScopeMap.ClassifyResp(name.Substring(0, bar), name.Substring(bar + 1));
                if (!scope.IsMapped && !OperationScopeMap.DeniedRespCommands.Contains(name))
                {
                    gaps.Add(new CoverageGap("RESP", name, "its catalog flags are neither ReadOnly nor Write and it has no row in OperationScopeMap.BuildRespServer; the command is denied (D6)"));
                }
            }

            foreach (string name in OperationScopeMap.DeniedRespCommands)
            {
                if (!exposed.Contains(name)) gaps.Add(new CoverageGap("RESP", name, "OperationScopeMap.DeniedRespCommands names a command PepperX does not accept (stale or misspelled)"));
            }

            // With scripting enabled, every script command has a scope, except those that stay denied.
            foreach (string name in OperationScopeMap.DeniedRespCommands)
            {
                bool always = name == "script|debug" || name.StartsWith("pepperx.", StringComparison.Ordinal);
                if (always == OperationScopeMap.ScriptCommands.ContainsKey(name)) gaps.Add(new CoverageGap("RESP", name, always ? "must stay denied with scripting enabled" : "has no row in OperationScopeMap.BuildScripts"));
            }

            foreach (string name in OperationScopeMap.ScriptCommands.Keys)
            {
                if (!OperationScopeMap.DeniedRespCommands.Contains(name)) gaps.Add(new CoverageGap("RESP", name, "OperationScopeMap.BuildScripts has a row that DeniedRespCommands does not name"));
            }

            foreach (string key in OperationScopeMap.RespServerCommands.Keys)
            {
                if (!exposed.Contains(key)) gaps.Add(new CoverageGap("RESP", key, "map row names a command or subcommand PepperX does not accept (not in the P3 catalog or COMMAND LIST); it is unreachable (stale or misspelled)"));
            }
        }

        private static void ReadSmbMethods(PepperXSurface surface)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Type type in new[] { typeof(WardenSmbFileSystem), typeof(WardenSmbConnectionStore), typeof(WardenSmbConnection) })
            {
                foreach (Type contract in type.GetInterfaces())
                {
                    if (contract.Namespace == null || !contract.Namespace.StartsWith("OpenCIFS", StringComparison.Ordinal)) continue;
                    foreach (MethodInfo method in contract.GetMethods())
                    {
                        if (seen.Add(method.Name)) surface.SmbMethods.Add(method.Name);
                    }
                }
            }
        }

        private static void EvaluateSmb(PepperXSurface surface, List<CoverageGap> gaps)
        {
            HashSet<string> implemented = new HashSet<string>(surface.SmbMethods, StringComparer.Ordinal);
            HashSet<string> used = new HashSet<string>(StringComparer.Ordinal);
            foreach (string method in surface.SmbMethods)
            {
                IReadOnlyList<string>? operations;
                if (!WardenSmbOperations.ByMethod.TryGetValue(method, out operations))
                {
                    gaps.Add(new CoverageGap("SMB", method, "WardenSmbOperations.ByMethod does not say which operations it authorizes"));
                    continue;
                }

                foreach (string operation in operations)
                {
                    used.Add(operation);
                    if (!OperationScopeMap.ClassifySmb(operation).IsMapped) gaps.Add(new CoverageGap("SMB", method + " " + operation, "no row in OperationScopeMap.BuildSmb; the operation is denied (D6)"));
                }
            }

            foreach (string method in WardenSmbOperations.ByMethod.Keys)
            {
                if (!implemented.Contains(method)) gaps.Add(new CoverageGap("SMB", method, "WardenSmbOperations.ByMethod names a method Warden does not implement (stale or misspelled)"));
            }

            foreach (string operation in OperationScopeMap.SmbOperations.Keys)
            {
                if (implemented.Count > 0 && !used.Contains(operation)) gaps.Add(new CoverageGap("SMB", operation, "OperationScopeMap.BuildSmb has a row no method authorizes; it is unreachable"));
            }
        }

        private static void ReadNfsMethods(PepperXSurface surface)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Type contract in typeof(WardenNfsFileSystem).GetInterfaces())
            {
                if (contract.Namespace == null || !contract.Namespace.StartsWith("OpenNFS", StringComparison.Ordinal)) continue;
                foreach (MethodInfo method in contract.GetMethods())
                {
                    if (seen.Add(method.Name)) surface.NfsMethods.Add(method.Name);
                }
            }
        }

        private static void EvaluateNfs(PepperXSurface surface, List<CoverageGap> gaps)
        {
            HashSet<string> implemented = new HashSet<string>(surface.NfsMethods, StringComparer.Ordinal);
            HashSet<string> used = new HashSet<string>(StringComparer.Ordinal);
            foreach (string method in surface.NfsMethods)
            {
                IReadOnlyList<string>? operations;
                if (!WardenNfsOperations.ByMethod.TryGetValue(method, out operations))
                {
                    gaps.Add(new CoverageGap("NFS", method, "WardenNfsOperations.ByMethod does not say which operations it authorizes"));
                    continue;
                }

                foreach (string operation in operations)
                {
                    used.Add(operation);
                    if (!OperationScopeMap.ClassifyNfs(operation).IsMapped) gaps.Add(new CoverageGap("NFS", method + " " + operation, "no row in OperationScopeMap.BuildNfs; the operation is denied (D6)"));
                }
            }

            foreach (string method in WardenNfsOperations.ByMethod.Keys)
            {
                if (!implemented.Contains(method)) gaps.Add(new CoverageGap("NFS", method, "WardenNfsOperations.ByMethod names a method the file system does not implement (stale or misspelled)"));
            }

            foreach (string operation in OperationScopeMap.NfsOperations.Keys)
            {
                if (implemented.Count > 0 && !used.Contains(operation)) gaps.Add(new CoverageGap("NFS", operation, "OperationScopeMap.BuildNfs has a row no file system method authorizes; it is unreachable"));
            }
        }

        private static void EvaluatePayloadRows(List<CoverageGap> gaps)
        {
            foreach (RouteTemplate row in OperationScopeMap.RestRoutes)
            {
                CheckPayload("REST", row.Method + " " + row.Template, row.Scope, gaps);
            }

            foreach (KeyValuePair<string, OperationScope> row in OperationScopeMap.WebSocketOperations)
            {
                CheckPayload("WebSocket", row.Key, row.Value, gaps);
            }

            foreach (KeyValuePair<string, OperationScope> row in OperationScopeMap.McpTools)
            {
                CheckPayload("MCP", row.Key, row.Value, gaps);
            }
        }

        private static void CheckPayload(string surface, string item, OperationScope scope, List<CoverageGap> gaps)
        {
            if (scope.IsPayloadDependent && !_PayloadClassified.Contains(scope.RequestType))
            {
                gaps.Add(new CoverageGap(surface, item, "row " + scope.RequestType + " is payload-dependent but no payload classifier handles that request type, so it can never be permitted"));
            }
        }

        private static RouteTemplate? FirstMatch(IReadOnlyList<RouteTemplate> routes, string method, string path)
        {
            foreach (RouteTemplate route in routes)
            {
                Dictionary<string, string>? ignored;
                if (route.TryMatch(method, path, out ignored)) return route;
            }

            return null;
        }

        private static string Concrete(string template)
        {
            // Fill each {parameter} with a value no literal segment uses.
            StringBuilder sb = new StringBuilder();
            int index = 0;
            int i = 0;
            while (i < template.Length)
            {
                if (template[i] == '{')
                {
                    int end = template.IndexOf('}', i);
                    if (end > i)
                    {
                        sb.Append("p").Append(index++).Append("x");
                        i = end + 1;
                        continue;
                    }
                }

                sb.Append(template[i]);
                i++;
            }

            return sb.ToString();
        }

        private static string Shape(string template)
        {
            // Parameter names differ between PepperX and the map; only their positions matter.
            string[] segments = template.Trim('/').Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i].StartsWith("{", StringComparison.Ordinal) && segments[i].EndsWith("}", StringComparison.Ordinal)) segments[i] = "{}";
            }

            return "/" + String.Join("/", segments).ToLowerInvariant();
        }

        private static bool Has(List<CoverageGap> gaps, string surface, string item)
        {
            foreach (CoverageGap gap in gaps)
            {
                if (gap.Surface == surface && String.Equals(gap.Item, item, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        #endregion
    }
}

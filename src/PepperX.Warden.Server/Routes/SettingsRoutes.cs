namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.Serialization;
    using PepperX.Warden.Server.Settings;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Settings and restart (W15.2), system administrators only. <c>GET /v1.0/settings</c> returns the running settings
    /// with every secret replaced by <c>[redacted]</c> and the fields set from the environment. <c>PUT</c> takes a
    /// partial settings object: fields left out keep their values and a <c>[redacted]</c> value is ignored, so the GET
    /// answer can be edited and sent back. The result is validated as a whole (400 with per-field errors, nothing
    /// changed), saved to the settings file (the file's own values for environment-overridden fields are kept), applied
    /// live where the running server reads the field on use (CORS origins, retention, shutdown timing, and the data
    /// plane's routing through <c>SwitchboardHost.ApplyAsync</c>), and reported as restart-required otherwise.
    /// <c>POST /v1.0/restart</c> answers 202, drains, and exits with code 3 for the supervisor to restart. Thread-safe;
    /// updates are serialized.
    /// </summary>
    public sealed class SettingsRoutes
    {
        /// <summary>
        /// Process exit code after a requested restart.
        /// </summary>
        public const int RestartExitCode = 3;

        private const string _Tag = "Settings";
        private static readonly WardenSerializer _Serializer = new WardenSerializer();
        private static readonly string[] _LivePrefixes = new string[] { "Management.CorsOrigins", "RequestHistory.RetentionDays", "Audit.RetentionDays", "Shutdown.", "Scripting.", "Files.", "DataPlane.Nfs.ServerHostnames", "DataPlane.Smb.ServerHostnames" };
        private readonly ManagementApi _Api;
        private readonly System.Threading.SemaphoreSlim _Gate = new System.Threading.SemaphoreSlim(1, 1);

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared route services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public SettingsRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
        }

        /// <summary>
        /// Name of the settings schema in the OpenAPI document.
        /// </summary>
        public const string SettingsSchema = nameof(WardenSettings);

        private static readonly Dictionary<string, string> _S3Descriptions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "regions", "Regions accepted in the SigV4 credential scope. Default [\"us-west-1\"]." },
            { "service", "Service accepted in the credential scope. Default s3." },
            { "clockSkewSeconds", "Allowed difference between the signed time and Warden's clock, 1 to 3600 seconds. Default 900." },
            { "maxPresignedExpirySeconds", "Longest X-Amz-Expires a presigned URL may carry, 1 to 604800 seconds. Default 604800." },
            { "listBufferLimitBytes", "Largest list response buffered to rewrite bucket names, 64 KiB to 64 MiB. Default 8 MiB." },
            { "errorBufferLimitBytes", "Largest other response buffered so error bodies can be rewritten, 1 KiB to 1 MiB. Default 64 KiB." },
            { "deleteObjectsBodyLimitBytes", "Largest DeleteObjects or browser POST upload body read before deciding, 64 KiB to 64 MiB. Default 4 MiB." },
            { "baseDomains", "Shared base domains for virtual-hosted-style requests ({bucket}.{domain}), such as s3.example.com. Entries are normalized (lowercase, no leading *., no trailing dot); an entry that is not a domain name is 400 InvalidSettings. A tenant's own s3BaseDomain works the same way for that tenant. Default empty. PEPPERX_WARDEN_S3_BASE_DOMAINS overrides it." },
            { "postObjectEnabled", "Whether browser-based POST uploads (PostObject, presigned POST) are accepted. False refuses them with 403 AccessDenied, audited. Default true. PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED overrides it." },
            { "verifyChunkSignatures", "Whether the chunk and trailer signatures of a signed streaming upload (STREAMING-AWS4-HMAC-SHA256-PAYLOAD, -TRAILER) are verified as the body is forwarded, each chunk held until it verifies. A bad signature is 403 SignatureDoesNotMatch and nothing is stored. False checks only the seed signature. Default true. PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES overrides it." },
        };

        /// <summary>
        /// Add the settings schemas to the OpenAPI document (S22.1): <c>WardenSettings</c> and every section it holds,
        /// built by reflection like the model schemas, with <c>overriddenFields</c> (GET only) and a description on each
        /// S3 data plane setting (<c>S3Options</c>, which is <c>dataPlane.s3Protocol</c>).
        /// </summary>
        /// <param name="schemas">The document's schemas.</param>
        /// <exception cref="ArgumentNullException"><paramref name="schemas"/> is null.</exception>
        public static void AddSchemas(Dictionary<string, OpenApiSchemaMetadata> schemas)
        {
            ArgumentNullException.ThrowIfNull(schemas);
            ManagementOpenApi.AddSchema(schemas, typeof(WardenSettings), SettingsSchema);
            OpenApiSchemaMetadata settings = schemas[SettingsSchema];
            settings.Description = "The settings document (warden.json). GET answers it with secrets as [redacted]; PUT takes any subset of it.";
            OpenApiSchemaMetadata overridden = OpenApiSchemaMetadata.CreateArray(OpenApiSchemaMetadata.String(null));
            overridden.Description = "GET only: the fields set from environment variables. Ignored on PUT.";
            if (settings.Properties != null) settings.Properties["overriddenFields"] = overridden;

            OpenApiSchemaMetadata? s3;
            if (!schemas.TryGetValue(nameof(S3Options), out s3) || s3.Properties == null) return;
            s3.Description = "dataPlane.s3Protocol, the S3 data plane. Every field applies live (appliedLive); see docs/S3_API.md, Through Warden.";
            foreach (KeyValuePair<string, string> entry in _S3Descriptions)
            {
                OpenApiSchemaMetadata? property;
                if (s3.Properties.TryGetValue(entry.Key, out property)) property.Description = entry.Value;
            }
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            OpenApiSchemaMetadata error = OpenApiSchemaMetadata.CreateRef(ManagementOpenApi.ErrorSchema);
            _Api.Get(server, "/v1.0/settings", r => _Api.HandleAsync(r, c => Task.FromResult<object>(Redacted(_Api.Settings))), o => ManagementOpenApi.Errors(o
                .WithTag(_Tag)
                .WithDescription("System administrators only. The running settings with secrets redacted, plus overriddenFields (set from the environment).")
                .WithResponse(200, OpenApiResponseMetadata.Json("Settings", OpenApiSchemaMetadata.CreateRef(SettingsSchema)))));
            _Api.Put(server, "/v1.0/settings", r => _Api.HandleAsync(r, c => UpdateAsync(c, r)), o => ManagementOpenApi.Errors(o
                .WithTag(_Tag)
                .WithDescription("System administrators only. Partial update: fields left out, and [redacted] values, keep their current values. 400 with per-field errors changes nothing.")
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(OpenApiSchemaMetadata.CreateRef(SettingsSchema), "Partial settings: any subset of the WardenSettings properties", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Applied", OpenApiSchemaMetadata.CreateRef(nameof(SettingsUpdateResult))))));
            _Api.Post(server, "/v1.0/restart", r => _Api.HandleAsync(r, c => RestartAsync(c, r)), o => ManagementOpenApi.Errors(o
                .WithTag(_Tag)
                .WithDescription("System administrators only. Drain and exit with code 3 so the supervisor restarts the process. Answers 202 first.")
                .WithResponse(202, OpenApiResponseMetadata.Create("Restarting"))
                .WithResponse(503, OpenApiResponseMetadata.Json("Restart not available", error))));
        }

        /// <summary>
        /// The redacted settings as a JSON object, with <c>overriddenFields</c>.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>The JSON object. Never null.</returns>
        public static JsonNode Redacted(WardenSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            JsonNode root = JsonNode.Parse(SettingsRedactor.ToSafeJson(settings, false)) ?? new JsonObject();
            JsonArray overridden = new JsonArray();
            foreach (string field in settings.OverriddenFields) overridden.Add(field);
            if (root is JsonObject obj) obj["overriddenFields"] = overridden;
            return root;
        }

        private async Task<object> UpdateAsync(RequestContext context, ApiRequest request)
        {
            string? text = request.Http.Request.DataAsString;
            JsonObject? patch = String.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
            if (patch == null) throw new ManagementException(400, "BadRequest", "The body must be a JSON object with the settings to change.");
            patch.Remove("overriddenFields");

            await _Gate.WaitAsync(request.CancellationToken).ConfigureAwait(false);
            try
            {
                WardenSettings current = _Api.Settings;
                JsonObject before = Snapshot(current);
                JsonObject merged = Snapshot(current);
                Merge(merged, patch);

                List<SettingsFieldError> errors = new List<SettingsFieldError>();
                WardenSettings? next = TryBuild(merged, patch, errors);
                if (next != null)
                {
                    try
                    {
                        WardenSettings check = TryBuild(Snapshot(next), new JsonObject(), errors) ?? next;
                        check.Security.AllowInsecureDefaultKeys = false;
                        WardenSettingsManager.ValidateKeys(check);
                    }
                    catch (WardenConfigurationException ex)
                    {
                        errors.Add(new SettingsFieldError("Auth", Clean(ex.Message)));
                    }

                    SettingsFieldError? files = WardenSettingsManager.FileListenerProblem(next);
                    if (files != null) errors.Add(files);
                }

                if (errors.Count > 0 || next == null) throw new ManagementException(400, "InvalidSettings", "The settings were not changed: " + errors.Count + " field(s) are invalid.", errors);

                List<string> changed = new List<string>();
                Diff(before, Snapshot(next), String.Empty, changed);
                SettingsUpdateResult result = new SettingsUpdateResult();
                foreach (string field in changed)
                {
                    if (current.OverriddenFields.Contains(field)) result.Warnings.Add(field + " is set from the environment; the saved value is used only when the variable is removed.");
                }

                // The data plane first: it can refuse the configuration, and then nothing has changed.
                List<string> dataPlaneLive = new List<string>();
                SwitchboardHost? dataPlane = _Api.DataPlane;
                bool dataPlaneChanged = changed.Exists(f => f.StartsWith("DataPlane.", StringComparison.Ordinal));
                if (dataPlane != null && dataPlaneChanged)
                {
                    try
                    {
                        DataPlaneApplyResult applied = await dataPlane.ApplyAsync(next, request.CancellationToken).ConfigureAwait(false);
                        result.Warnings.AddRange(applied.Warnings);
                        foreach (string field in changed)
                        {
                            if (!field.StartsWith("DataPlane.", StringComparison.Ordinal)) continue;
                            // The NFS and SMB listeners are Warden's own, not Switchboard's, and read their settings when they start.
                            if (field.StartsWith("DataPlane.Nfs.", StringComparison.Ordinal) || field.StartsWith("DataPlane.Smb.", StringComparison.Ordinal)) continue;
                            bool listener = applied.RestartRequired.Exists(l => field == l || field.StartsWith(l + ".", StringComparison.Ordinal));
                            if (!listener) dataPlaneLive.Add(field);
                        }
                    }
                    catch (WardenConfigurationException ex)
                    {
                        errors.Add(new SettingsFieldError("DataPlane", Clean(ex.Message)));
                        throw new ManagementException(400, "InvalidSettings", "The settings were not changed: the data plane refused them.", errors);
                    }
                }

                foreach (string field in changed)
                {
                    bool live = dataPlaneLive.Contains(field);
                    foreach (string prefix in _LivePrefixes)
                    {
                        if (field == prefix || (prefix.EndsWith(".", StringComparison.Ordinal) && field.StartsWith(prefix, StringComparison.Ordinal))) live = true;
                    }

                    if (live) result.AppliedLive.Add(field);
                    else result.RestartRequired.Add(field);
                }

                // Live fields go into the running settings object, which the server reads on use.
                current.Management.CorsOrigins = new List<string>(next.Management.CorsOrigins);
                current.RequestHistory.RetentionDays = next.RequestHistory.RetentionDays;
                current.Audit.RetentionDays = next.Audit.RetentionDays;
                current.Shutdown = next.Shutdown;
                current.Scripting = next.Scripting;
                current.Files = next.Files;
                current.DataPlane.Nfs.ServerHostnames = new List<string>(next.DataPlane.Nfs.ServerHostnames);
                current.DataPlane.Smb.ServerHostnames = new List<string>(next.DataPlane.Smb.ServerHostnames);

                // S21.4: DataPlane.S3Protocol is read by the S3 decision handler on every request, so once the data plane
                // took the change (dataPlaneLive) the running settings get it too; it is not a listener setting.
                if (dataPlaneLive.Exists(f => f.StartsWith("DataPlane.S3Protocol.", StringComparison.Ordinal))) current.DataPlane.S3Protocol = next.DataPlane.S3Protocol;

                string? path = _Api.SettingsFilePath;
                if (!String.IsNullOrEmpty(path))
                {
                    // Compared with the file as well as the running settings: undoing a change that waits for a
                    // restart leaves the running settings as they were, but the file holds the change until it is saved.
                    JsonObject file = File.Exists(path) ? (JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? Snapshot(next)) : Snapshot(next);
                    string original = file.ToJsonString();
                    Merge(file, patch);
                    if (changed.Count > 0 || !String.Equals(original, file.ToJsonString(), StringComparison.Ordinal))
                    {
                        WardenSettings? saved = TryBuild(file, patch, errors);
                        if (saved != null)
                        {
                            WardenSettingsManager.Save(saved, path);
                            result.Persisted = true;
                        }
                        else
                        {
                            result.Warnings.Add("The settings file could not be updated; the change applies to this process only.");
                            errors.Clear();
                        }
                    }
                }

                result.Settings = Redacted(current);
                if (changed.Count > 0)
                {
                    await _Api.AuditAsync(AuditEventTypeEnum.SettingsChanged, context, null, ResourceTypeEnum.Settings, null, "settings changed: " + String.Join(", ", changed), 200, request.CancellationToken).ConfigureAwait(false);
                }

                return result;
            }
            finally
            {
                _Gate.Release();
            }
        }

        private async Task<object> RestartAsync(RequestContext context, ApiRequest request)
        {
            Action? restart = _Api.RequestRestart;
            if (restart == null) throw new ManagementException(503, "Unavailable", "Restart is not available in this host.");
            await _Api.AuditAsync(AuditEventTypeEnum.RestartRequested, context, null, ResourceTypeEnum.Settings, null, "restart requested", 202, request.CancellationToken).ConfigureAwait(false);
            _ = Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                restart();
            });
            request.Http.Response.StatusCode = 202;
            return null!;
        }

        private static JsonObject Snapshot(WardenSettings settings)
        {
            return JsonNode.Parse(_Serializer.SerializeJson(settings, false)) as JsonObject ?? new JsonObject();
        }

        private static WardenSettings? TryBuild(JsonObject merged, JsonObject patch, List<SettingsFieldError> errors)
        {
            try
            {
                return _Serializer.DeserializeJson<WardenSettings>(merged.ToJsonString()) ?? new WardenSettings();
            }
            catch (Exception ex) when (ex is ArgumentException || ex is JsonException || ex is InvalidOperationException || ex is FormatException)
            {
                // Find the sections that fail on their own, for per-field errors.
                int before = errors.Count;
                foreach (KeyValuePair<string, JsonNode?> section in patch)
                {
                    JsonObject probe = new JsonObject();
                    probe[section.Key] = section.Value?.DeepClone();
                    try
                    {
                        _Serializer.DeserializeJson<WardenSettings>(probe.ToJsonString());
                    }
                    catch (Exception inner) when (inner is ArgumentException || inner is JsonException || inner is InvalidOperationException || inner is FormatException)
                    {
                        errors.Add(new SettingsFieldError(Field(section.Key, section.Value, inner), Clean(inner.Message)));
                    }
                }

                if (errors.Count == before) errors.Add(new SettingsFieldError(String.Empty, Clean(ex.Message)));
                return null;
            }
        }

        private static string Field(string section, JsonNode? value, Exception ex)
        {
            string name = Pascal(section);
            if (ex is ArgumentException argument && !String.IsNullOrEmpty(argument.ParamName) && argument.ParamName != "value")
            {
                // A nested section (dataPlane.s3Protocol.baseDomains) names the property where the patch holds it.
                string? nested = Locate(value, argument.ParamName, name);
                return nested ?? name + "." + argument.ParamName;
            }

            if (ex is JsonException json && !String.IsNullOrEmpty(json.Path) && json.Path.Length > 2) return Path(json.Path);
            return name;
        }

        private static string? Locate(JsonNode? node, string property, string prefix)
        {
            JsonObject? obj = node as JsonObject;
            if (obj == null) return null;
            foreach (KeyValuePair<string, JsonNode?> entry in obj)
            {
                if (String.Equals(entry.Key, property, StringComparison.OrdinalIgnoreCase)) return prefix + "." + Pascal(entry.Key);
            }

            foreach (KeyValuePair<string, JsonNode?> entry in obj)
            {
                string? found = Locate(entry.Value, property, prefix + "." + Pascal(entry.Key));
                if (found != null) return found;
            }

            return null;
        }

        private static string Path(string jsonPath)
        {
            string trimmed = jsonPath.StartsWith("$.", StringComparison.Ordinal) ? jsonPath.Substring(2) : jsonPath;
            string[] parts = trimmed.Split('.');
            for (int i = 0; i < parts.Length; i++) parts[i] = Pascal(parts[i]);
            return String.Join(".", parts);
        }

        private static string Clean(string message)
        {
            return ErrorText.Clean(message);
        }

        private static void Merge(JsonObject target, JsonObject patch)
        {
            foreach (KeyValuePair<string, JsonNode?> entry in patch)
            {
                string key = Existing(target, entry.Key);
                JsonNode? value = entry.Value;
                if (value is JsonValue v && v.TryGetValue(out string? s) && s == SettingsRedactor.Redacted) continue;
                if (value is JsonArray array && ContainsRedacted(array)) continue;
                if (value is JsonObject child && target[key] is JsonObject existing)
                {
                    Merge(existing, child);
                    continue;
                }

                target[key] = value?.DeepClone();
            }
        }

        private static bool ContainsRedacted(JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                if (item is JsonValue v && v.TryGetValue(out string? s) && s == SettingsRedactor.Redacted) return true;
            }

            return false;
        }

        private static string Existing(JsonObject target, string key)
        {
            foreach (KeyValuePair<string, JsonNode?> entry in target)
            {
                if (String.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase)) return entry.Key;
            }

            return key;
        }

        private static void Diff(JsonNode? before, JsonNode? after, string prefix, List<string> changed)
        {
            if (before is JsonObject a && after is JsonObject b)
            {
                HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, JsonNode?> entry in a) keys.Add(entry.Key);
                foreach (KeyValuePair<string, JsonNode?> entry in b) keys.Add(entry.Key);
                foreach (string key in keys)
                {
                    Diff(a[key], b[key], prefix.Length == 0 ? Pascal(key) : prefix + "." + Pascal(key), changed);
                }

                return;
            }

            if (!JsonNode.DeepEquals(before, after)) changed.Add(prefix);
        }

        private static string Pascal(string name)
        {
            if (String.IsNullOrEmpty(name)) return name;
            return Char.ToUpperInvariant(name[0]) + name.Substring(1);
        }
    }
}

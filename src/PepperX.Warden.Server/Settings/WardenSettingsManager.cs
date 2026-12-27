namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text.Json;
    using PepperX.Core.Helpers;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.Serialization;

    /// <summary>
    /// Loads <c>warden.json</c>, applies environment overrides, and checks the keys (W1.4 to W1.6). Order: file
    /// (created with defaults and freshly generated keys when missing), then environment. This type is thread-safe.
    /// </summary>
    public static class WardenSettingsManager
    {
        /// <summary>
        /// Environment variable naming the settings file.
        /// </summary>
        public const string SettingsFileVariable = "PEPPERX_WARDEN_SETTINGS_FILE";

        /// <summary>
        /// Settings file used when <see cref="SettingsFileVariable"/> is not set.
        /// </summary>
        public const string DefaultSettingsFile = "warden.json";

        private static readonly WardenSerializer _Serializer = new WardenSerializer();

        /// <summary>
        /// Load settings from a file, creating it when absent, then apply environment overrides.
        /// </summary>
        /// <param name="path">File path. Null uses <see cref="SettingsFileVariable"/>, then <see cref="DefaultSettingsFile"/>.</param>
        /// <returns>The settings. Never null.</returns>
        /// <exception cref="WardenConfigurationException">The file or an environment value is invalid.</exception>
        public static WardenSettings Load(string? path = null)
        {
            string resolved = ResolvePath(path);
            WardenSettings settings;
            if (File.Exists(resolved))
            {
                try
                {
                    settings = _Serializer.DeserializeJson<WardenSettings>(File.ReadAllText(resolved)) ?? new WardenSettings();
                }
                catch (JsonException ex)
                {
                    throw new WardenConfigurationException("Settings file '" + resolved + "' is not valid: " + ex.Message, ex);
                }
                catch (ArgumentException ex)
                {
                    throw new WardenConfigurationException("Settings file '" + resolved + "' has an invalid value: " + ex.Message, ex);
                }
            }
            else
            {
                // A new file gets its own random keys, so "dotnet run" with defaults starts safely. An existing file
                // with missing keys is refused at validation instead (W1.6).
                settings = new WardenSettings();
                settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
                settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
                Save(settings, resolved);
            }

            ApplyEnvironmentOverrides(settings, Environment.GetEnvironmentVariable);
            return settings;
        }

        /// <summary>
        /// Write settings to a file.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="path">File path.</param>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        public static void Save(WardenSettings settings, string path)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentNullException(nameof(path));
            // Written durably: the file holds the generated token and secret encryption keys, and a crash mid-save
            // must leave the old file or the new one, never a truncated file and keys that cannot be recovered.
            DurableFile.WriteAllText(path, _Serializer.SerializeJson(settings, true));
        }

        /// <summary>
        /// Apply the <c>PEPPERX_WARDEN_*</c> environment overrides in place (W1.5), recording each overridden field
        /// in <see cref="WardenSettings.OverriddenFields"/>.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="read">Reads one variable; returns null when unset.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="WardenConfigurationException">A variable has an invalid value.</exception>
        public static void ApplyEnvironmentOverrides(WardenSettings settings, Func<string, string?> read)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(read);

            Apply(settings, read, "PEPPERX_WARDEN_DB_TYPE", "Database.Type", v =>
            {
                DatabaseTypeEnum type;
                if (!Enum.TryParse(v, true, out type) || !Enum.IsDefined(typeof(DatabaseTypeEnum), type))
                {
                    throw new ArgumentException("must be Sqlite, Mysql, Postgresql, or SqlServer");
                }

                settings.Database.Type = type;
            });
            Apply(settings, read, "PEPPERX_WARDEN_DB_SERVER", "Database.Hostname", v => settings.Database.Hostname = v);
            Apply(settings, read, "PEPPERX_WARDEN_DB_PORT", "Database.Port", v => settings.Database.Port = ParseInt(v));
            Apply(settings, read, "PEPPERX_WARDEN_DB_DATABASE", "Database.DatabaseName", v =>
            {
                if (settings.Database.Type == DatabaseTypeEnum.Sqlite) settings.Database.Filename = v;
                else settings.Database.DatabaseName = v;
            });
            Apply(settings, read, "PEPPERX_WARDEN_DB_USERNAME", "Database.Username", v => settings.Database.Username = v);
            Apply(settings, read, "PEPPERX_WARDEN_DB_PASSWORD", "Database.Password", v => settings.Database.Password = v);
            Apply(settings, read, "PEPPERX_WARDEN_AUTH_TOKEN_KEY", "Auth.TokenEncryptionKey", v => settings.Auth.TokenEncryptionKey = v);
            Apply(settings, read, "PEPPERX_WARDEN_AUTH_SECRET_KEY", "Auth.SecretEncryptionKey", v => settings.Auth.SecretEncryptionKey = v);
            Apply(settings, read, "PEPPERX_WARDEN_ADMIN_API_KEY", "Auth.AdminApiKeys", v => settings.Auth.AdminApiKeys = new List<string> { v });
            Apply(settings, read, "PEPPERX_WARDEN_NODE_HOSTNAME", "Backend.NodeHostname", v => settings.Backend.NodeHostname = v);
            Apply(settings, read, "PEPPERX_WARDEN_S3_BASE_DOMAINS", "DataPlane.S3Protocol.BaseDomains", v => settings.DataPlane.S3Protocol.BaseDomains = new List<string>(v.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            Apply(settings, read, "PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED", "DataPlane.S3Protocol.PostObjectEnabled", v => settings.DataPlane.S3Protocol.PostObjectEnabled = ParseBool(v));
            Apply(settings, read, "PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES", "DataPlane.S3Protocol.VerifyChunkSignatures", v => settings.DataPlane.S3Protocol.VerifyChunkSignatures = ParseBool(v));
            Apply(settings, read, "PEPPERX_WARDEN_OTLP_ENDPOINT", "Telemetry.OtlpEndpoint", v => settings.Telemetry.OtlpEndpoint = v);
            Apply(settings, read, "PEPPERX_WARDEN_BOOTSTRAP_EMAIL", "Bootstrap.AdministratorEmail", v => settings.Bootstrap.AdministratorEmail = v);
            Apply(settings, read, "PEPPERX_WARDEN_BOOTSTRAP_PASSWORD", "Bootstrap.AdministratorPassword", v => settings.Bootstrap.AdministratorPassword = v);
            Apply(settings, read, "PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA", "Bootstrap.ExampleData", v => settings.Bootstrap.ExampleData = ParseBool(v));
            Apply(settings, read, "PEPPERX_WARDEN_SCRIPTING_ENABLED", "Scripting.Enabled", v => settings.Scripting.Enabled = ParseBool(v));
            Apply(settings, read, "PEPPERX_WARDEN_SCRIPTING_MAX_CONCURRENT_PER_TENANT", "Scripting.MaxConcurrentPerTenant", v => settings.Scripting.MaxConcurrentPerTenant = ParseInt(v));
            Apply(settings, read, "PEPPERX_WARDEN_SCRIPTING_MAX_DURATION_MS", "Scripting.MaxDurationMs", v => settings.Scripting.MaxDurationMs = ParseInt(v));
            Apply(settings, read, "PEPPERX_WARDEN_SCRIPTING_AUDIT_FUNCTION_SOURCE", "Scripting.AuditFunctionSource", v => settings.Scripting.AuditFunctionSource = ParseBool(v));
            Apply(settings, read, "PEPPERX_WARDEN_SCRIPTING_ALLOW_LOG", "Scripting.AllowLog", v => settings.Scripting.AllowLog = ParseBool(v));
            Apply(settings, read, "PEPPERX_WARDEN_NFS_ENABLED", "DataPlane.Nfs.Enabled", v => settings.DataPlane.Nfs.Enabled = ParseBool(v));
            Apply(settings, read, "PEPPERX_WARDEN_NFS_PORT", "DataPlane.Nfs.Port", v => settings.DataPlane.Nfs.Port = ParseInt(v));
            Apply(settings, read, "PEPPERX_WARDEN_NFS_MOUNT_PORT", "DataPlane.Nfs.MountPort", v => settings.DataPlane.Nfs.MountPort = ParseInt(v));
            Apply(settings, read, "PEPPERX_WARDEN_NFS_LOCK_MANAGER_PORT", "DataPlane.Nfs.LockManagerPort", v => settings.DataPlane.Nfs.LockManagerPort = ParseInt(v));
            Apply(settings, read, "PEPPERX_WARDEN_NFS_RPCBIND_PORT", "DataPlane.Nfs.RpcBindPort", v => settings.DataPlane.Nfs.RpcBindPort = ParseInt(v));
            Apply(settings, read, "PEPPERX_WARDEN_NFS_NSM_PORT", "DataPlane.Nfs.NsmPort", v => settings.DataPlane.Nfs.NsmPort = ParseInt(v));
            Apply(settings, read, "PEPPERX_WARDEN_NFS_NSM_UDP", "DataPlane.Nfs.EnableNsmUdp", v => settings.DataPlane.Nfs.EnableNsmUdp = ParseBool(v));
            Apply(settings, read, "PEPPERX_WARDEN_NFS_SERVER_HOSTNAMES", "DataPlane.Nfs.ServerHostnames", v => settings.DataPlane.Nfs.ServerHostnames = new List<string>(v.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            Apply(settings, read, "PEPPERX_WARDEN_NFS_TLS_CERTIFICATE", "DataPlane.Nfs.PemCertificateFile", v => settings.DataPlane.Nfs.PemCertificateFile = v);
            Apply(settings, read, "PEPPERX_WARDEN_NFS_TLS_KEY", "DataPlane.Nfs.PemPrivateKeyFile", v => settings.DataPlane.Nfs.PemPrivateKeyFile = v);
            Apply(settings, read, "PEPPERX_WARDEN_NFS_REQUIRE_TLS", "DataPlane.Nfs.RequireTls", v => settings.DataPlane.Nfs.RequireTls = ParseBool(v));
            Apply(settings, read, "PEPPERX_WARDEN_NFS_CLIENT_CA", "DataPlane.Nfs.ClientCaPemFile", v => settings.DataPlane.Nfs.ClientCaPemFile = v);
            Apply(settings, read, "PEPPERX_WARDEN_SMB_ENABLED", "DataPlane.Smb.Enabled", v => settings.DataPlane.Smb.Enabled = ParseBool(v));
            Apply(settings, read, "PEPPERX_WARDEN_SMB_PORT", "DataPlane.Smb.Port", v => settings.DataPlane.Smb.Port = ParseInt(v));
            Apply(settings, read, "PEPPERX_WARDEN_SMB_MIN_DIALECT", "DataPlane.Smb.MinDialect", v => settings.DataPlane.Smb.MinDialect = v);
            Apply(settings, read, "PEPPERX_WARDEN_SMB_MAX_DIALECT", "DataPlane.Smb.MaxDialect", v => settings.DataPlane.Smb.MaxDialect = v);
            Apply(settings, read, "PEPPERX_WARDEN_SMB_PROXY_PROTOCOL", "DataPlane.Smb.ProxyProtocol.Enabled", v => settings.DataPlane.Smb.ProxyProtocol.Enabled = ParseBool(v));
            Apply(settings, read, "PEPPERX_WARDEN_SMB_TRUSTED_PROXIES", "DataPlane.Smb.ProxyProtocol.TrustedProxies", v => settings.DataPlane.Smb.ProxyProtocol.TrustedProxies = new List<string>(v.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            Apply(settings, read, "PEPPERX_WARDEN_SMB_SERVER_HOSTNAMES", "DataPlane.Smb.ServerHostnames", v => settings.DataPlane.Smb.ServerHostnames = new List<string>(v.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            Apply(settings, read, "PEPPERX_WARDEN_FILES_ALLOWED_SMB_METHODS", "Files.AllowedSmbMethods", v => settings.Files.AllowedSmbMethods = ParseSmbMethods(v));
            Apply(settings, read, "PEPPERX_WARDEN_FILES_ALLOWED_NFS_METHODS", "Files.AllowedNfsMethods", v => settings.Files.AllowedNfsMethods = ParseNfsMethods(v));
            string? bootstrapPassword = read("PEPPERX_WARDEN_BOOTSTRAP_PASSWORD");
            if (bootstrapPassword != null && bootstrapPassword.Length == 0)
            {
                // Set but empty: generate a random password instead of using the default.
                settings.Bootstrap.AdministratorPassword = String.Empty;
                if (!settings.OverriddenFields.Contains("Bootstrap.AdministratorPassword")) settings.OverriddenFields.Add("Bootstrap.AdministratorPassword");
            }
        }

        /// <summary>
        /// Check the token and secret keys (W1.6). A missing, malformed, or all-zero key stops startup unless
        /// <see cref="SecuritySettings.AllowInsecureDefaultKeys"/> is true; then each such key is replaced in memory by
        /// a random one and a warning is returned.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>Warnings to log on every start. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="WardenConfigurationException">A key is unusable and insecure keys are not allowed.</exception>
        public static List<string> ValidateKeys(WardenSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            List<string> warnings = new List<string>();

            string? tokenProblem = KeyProblem(settings.Auth.TokenEncryptionKey);
            string? secretProblem = KeyProblem(settings.Auth.SecretEncryptionKey);

            if (settings.Security.AllowInsecureDefaultKeys)
            {
                warnings.Add("Security.AllowInsecureDefaultKeys is true: do not use this configuration in production.");
                if (tokenProblem != null)
                {
                    settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
                    warnings.Add("Auth.TokenEncryptionKey " + tokenProblem + "; using a random key for this process only, so tokens do not survive a restart or work across replicas.");
                }

                if (secretProblem != null)
                {
                    settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
                    warnings.Add("Auth.SecretEncryptionKey " + secretProblem + "; using a random key for this process only, so stored credential secrets cannot be read after a restart.");
                }

                return warnings;
            }

            if (tokenProblem != null) throw new WardenConfigurationException("Auth.TokenEncryptionKey " + tokenProblem + ". Set it to base64 of 32 random bytes (PEPPERX_WARDEN_AUTH_TOKEN_KEY), or set Security.AllowInsecureDefaultKeys for development.");
            if (secretProblem != null) throw new WardenConfigurationException("Auth.SecretEncryptionKey " + secretProblem + ". Set it to base64 of 32 random bytes (PEPPERX_WARDEN_AUTH_SECRET_KEY), or set Security.AllowInsecureDefaultKeys for development.");

            for (int i = 0; i < settings.Auth.PreviousTokenEncryptionKeys.Count; i++)
            {
                if (KeyProblem(settings.Auth.PreviousTokenEncryptionKeys[i]) != null)
                {
                    throw new WardenConfigurationException("Auth.PreviousTokenEncryptionKeys[" + i + "] is not base64 of 32 non-zero bytes.");
                }
            }

            return warnings;
        }

        /// <summary>
        /// Check the NFS and SMB listeners: no port of another enabled listener, usable PROXY protocol settings, and a
        /// certificate where TLS is required. Warden does not start with such settings, so saving them is refused too.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>What is wrong, by the field that has to change; null when nothing is.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public static SettingsFieldError? FileListenerProblem(WardenSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            DataPlaneSettings plane = settings.DataPlane;
            List<KeyValuePair<string, int>> others = new List<KeyValuePair<string, int>>();
            others.Add(new KeyValuePair<string, int>("Management.Port", settings.Management.Port));
            if (plane.Rest.Enabled) others.Add(new KeyValuePair<string, int>("DataPlane.Rest.Port", plane.Rest.Port));
            if (plane.S3.Enabled) others.Add(new KeyValuePair<string, int>("DataPlane.S3.Port", plane.S3.Port));
            if (plane.Websockets.Enabled) others.Add(new KeyValuePair<string, int>("DataPlane.Websockets.Port", plane.Websockets.Port));
            if (plane.McpHttp.Enabled) others.Add(new KeyValuePair<string, int>("DataPlane.McpHttp.Port", plane.McpHttp.Port));
            if (plane.McpTcp.Enabled) others.Add(new KeyValuePair<string, int>("DataPlane.McpTcp.Port", plane.McpTcp.Port));
            if (plane.Resp.Enabled) others.Add(new KeyValuePair<string, int>("DataPlane.Resp.Port", plane.Resp.Port));
            List<KeyValuePair<string, int>> files = plane.Nfs.ListenerPorts();
            if (plane.Smb.Enabled) files.Add(new KeyValuePair<string, int>("DataPlane.Smb.Port", plane.Smb.Port));
            foreach (KeyValuePair<string, int> file in files)
            {
                foreach (KeyValuePair<string, int> other in others)
                {
                    if (file.Value == other.Value) return new SettingsFieldError(file.Key, file.Key + " " + file.Value + " is already used by " + other.Key + ". Choose another port for one of them.");
                }

                others.Add(file);
            }

            string? error;
            if (plane.Nfs.Enabled && plane.Nfs.RequireTls && !plane.Nfs.TlsConfigured) return new SettingsFieldError("DataPlane.Nfs.RequireTls", "DataPlane.Nfs.RequireTls needs DataPlane.Nfs.PemCertificateFile.");
            if (plane.Nfs.Enabled && !plane.Nfs.ProxyProtocol.Validate("DataPlane.Nfs.ProxyProtocol", out error)) return new SettingsFieldError("DataPlane.Nfs.ProxyProtocol.TrustedProxies", error!);
            if (plane.Smb.Enabled && !plane.Smb.ProxyProtocol.Validate("DataPlane.Smb.ProxyProtocol", out error)) return new SettingsFieldError("DataPlane.Smb.ProxyProtocol.TrustedProxies", error!);
            return null;
        }

        /// <summary>
        /// Settings that start but deserve an operator's attention (W6.2 <c>ConfigurationWarning</c>): insecure defaults
        /// that are switched on, secrets accepted on listeners without TLS, administrator API keys on a management port
        /// without TLS, and certificate settings that are ignored because the listener's <c>Ssl</c> is false. Key
        /// problems that <see cref="ValidateKeys"/> reports are not repeated. Does not change the settings.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>One sentence per warning, each under 256 characters. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public static List<string> Warnings(WardenSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            List<string> warnings = new List<string>();
            List<string> plaintext = new List<string>();
            if (!settings.Management.Ssl) plaintext.Add("Management");
            foreach (KeyValuePair<string, ListenerSettings> listener in Listeners(settings))
            {
                if (listener.Value.Enabled && !listener.Value.Ssl) plaintext.Add(listener.Key);
            }

            if (settings.Security.AllowSecretsWithoutTls && plaintext.Count > 0)
            {
                warnings.Add("Security.AllowSecretsWithoutTls is true: passwords and secret keys are accepted without TLS on " + String.Join(", ", plaintext) + ".");
            }

            if (settings.Auth.AdminApiKeys.Count > 0 && !settings.Management.Ssl)
            {
                warnings.Add("Auth.AdminApiKeys is set and Management.Ssl is false: administrator API keys travel without TLS unless an edge terminates it.");
            }

            if (!settings.Security.RequireTenantHeaderForAdmins)
            {
                warnings.Add("Security.RequireTenantHeaderForAdmins is false: administrators reach tenant routes on the REST data plane without naming a tenant.");
            }

            if (!settings.Management.Ssl && HasCertificate(settings.Management.PfxCertificateFile, settings.Management.PemCertificateFile, settings.Management.PemPrivateKeyFile))
            {
                warnings.Add("Management has certificate settings but Ssl is false; they are ignored.");
            }

            foreach (KeyValuePair<string, ListenerSettings> listener in Listeners(settings))
            {
                ListenerSettings l = listener.Value;
                if (l.Enabled && !l.Ssl && HasCertificate(l.PfxCertificateFile, l.PemCertificateFile, l.PemPrivateKeyFile))
                {
                    warnings.Add(listener.Key + " has certificate settings but Ssl is false; they are ignored.");
                }
            }

            return warnings;
        }

        /// <summary>
        /// The settings file a load with this path would use: the path, else <see cref="SettingsFileVariable"/>, else
        /// <see cref="DefaultSettingsFile"/>.
        /// </summary>
        /// <param name="path">File path, or null.</param>
        /// <returns>The path. Never null.</returns>
        public static string ResolveSettingsPath(string? path = null)
        {
            return ResolvePath(path);
        }

        private static List<KeyValuePair<string, ListenerSettings>> Listeners(WardenSettings settings)
        {
            return new List<KeyValuePair<string, ListenerSettings>>
            {
                new KeyValuePair<string, ListenerSettings>("DataPlane.Rest", settings.DataPlane.Rest),
                new KeyValuePair<string, ListenerSettings>("DataPlane.S3", settings.DataPlane.S3),
                new KeyValuePair<string, ListenerSettings>("DataPlane.Websockets", settings.DataPlane.Websockets),
                new KeyValuePair<string, ListenerSettings>("DataPlane.McpHttp", settings.DataPlane.McpHttp),
                new KeyValuePair<string, ListenerSettings>("DataPlane.McpTcp", settings.DataPlane.McpTcp),
                new KeyValuePair<string, ListenerSettings>("DataPlane.Resp", settings.DataPlane.Resp)
            };
        }

        private static bool HasCertificate(string? pfx, string? pemCertificate, string? pemKey)
        {
            return !String.IsNullOrEmpty(pfx) || !String.IsNullOrEmpty(pemCertificate) || !String.IsNullOrEmpty(pemKey);
        }

        private static string ResolvePath(string? path)
        {
            if (!String.IsNullOrWhiteSpace(path)) return path;
            string? fromEnvironment = Environment.GetEnvironmentVariable(SettingsFileVariable);
            if (!String.IsNullOrWhiteSpace(fromEnvironment)) return fromEnvironment;
            return DefaultSettingsFile;
        }

        private static void Apply(WardenSettings settings, Func<string, string?> read, string variable, string field, Action<string> set)
        {
            string? value = read(variable);
            if (String.IsNullOrEmpty(value)) return;
            try
            {
                set(value);
            }
            catch (ArgumentException ex)
            {
                throw new WardenConfigurationException(variable + " is invalid: " + ex.Message, ex);
            }

            if (!settings.OverriddenFields.Contains(field)) settings.OverriddenFields.Add(field);
        }

        private static int ParseInt(string value)
        {
            int parsed;
            if (!Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) throw new ArgumentException("must be a whole number");
            return parsed;
        }

        private static List<NfsAuthMethodEnum> ParseNfsMethods(string value)
        {
            List<NfsAuthMethodEnum> methods = new List<NfsAuthMethodEnum>();
            foreach (string part in value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                NfsAuthMethodEnum method;
                if (String.Equals(part, "none", StringComparison.OrdinalIgnoreCase)) continue;
                if (!Enum.TryParse(part, true, out method) || !Enum.IsDefined(method)) throw new ArgumentException("must list Tls, Kerberos, or none");
                if (!methods.Contains(method)) methods.Add(method);
            }

            return methods;
        }

        private static List<SmbAuthMethodEnum> ParseSmbMethods(string value)
        {
            List<SmbAuthMethodEnum> methods = new List<SmbAuthMethodEnum>();
            foreach (string part in value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                SmbAuthMethodEnum method;
                if (String.Equals(part, "none", StringComparison.OrdinalIgnoreCase)) continue;
                if (!Enum.TryParse(part, true, out method) || !Enum.IsDefined(method)) throw new ArgumentException("must list AccessKey, Password, Kerberos, or none");
                if (!methods.Contains(method)) methods.Add(method);
            }

            return methods;
        }

        private static bool ParseBool(string value)
        {
            string trimmed = value.Trim();
            if (String.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) || trimmed == "1") return true;
            if (String.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) || trimmed == "0") return false;
            throw new ArgumentException("must be true or false");
        }

        private static string? KeyProblem(string? value)
        {
            if (String.IsNullOrWhiteSpace(value)) return "is not set";
            byte[]? key;
            if (!KeyMaterial.TryDecode(value, out key) || key == null) return "is not base64 of 32 bytes";
            if (KeyMaterial.IsAllZero(key)) return "is all zero";
            return null;
        }
    }
}

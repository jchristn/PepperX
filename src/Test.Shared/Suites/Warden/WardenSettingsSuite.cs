namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.Settings;
    using Touchstone.Core;

    /// <summary>
    /// W1.4 to W1.6: Warden settings defaults, validation, file handling, environment overrides, key checks, and
    /// redaction.
    /// </summary>
    public static class WardenSettingsSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "WardenSettings",
                displayName: "Warden settings",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenSettings", "Defaults", "Defaults bind 127.0.0.1 and use PepperX's ports", _ =>
                    {
                        WardenSettings settings = new WardenSettings();
                        Check.Equal("127.0.0.1", settings.Management.Hostname, "management host");
                        Check.Equal(9000, settings.Management.Port, "management port");
                        Check.Equal(8000, settings.DataPlane.Rest.Port, "rest port");
                        Check.Equal(8001, settings.DataPlane.S3.Port, "s3 port");
                        Check.Equal(8002, settings.DataPlane.Websockets.Port, "websockets port");
                        Check.Equal(8003, settings.DataPlane.McpHttp.Port, "mcp http port");
                        Check.Equal(8004, settings.DataPlane.McpTcp.Port, "mcp tcp port");
                        Check.Equal(6379, settings.DataPlane.Resp.Port, "resp port");
                        Check.Equal("127.0.0.1", settings.DataPlane.Rest.Hostname, "rest host");
                        Check.Equal("node", settings.Backend.NodeHostname, "node hostname");
                        Check.Equal(DatabaseTypeEnum.Sqlite, settings.Database.Type, "database type");
                        Check.Equal("wx-", settings.Namespace.BackendPrefix, "backend prefix");
                        Check.Equal("wx-system-state", settings.SharedState.Container, "shared state container");
                        Check.False(settings.Security.AllowInsecureDefaultKeys, "insecure keys off");
                        Check.False(settings.RequestHistory.CaptureDataPlaneBodies, "no data-plane bodies");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("WardenSettings", "Warnings", "Settings warnings name insecure defaults, secrets without TLS, and ignored certificate settings", _ =>
                    {
                        WardenSettings quiet = new WardenSettings();
                        Check.Equal(0, WardenSettingsManager.Warnings(quiet).Count, "defaults warn about nothing: " + String.Join(" | ", WardenSettingsManager.Warnings(quiet)));

                        WardenSettings loud = new WardenSettings();
                        loud.Security.AllowSecretsWithoutTls = true;
                        loud.Security.RequireTenantHeaderForAdmins = false;
                        loud.Auth.AdminApiKeys = new List<string> { "key" };
                        loud.DataPlane.S3.Enabled = false;
                        loud.DataPlane.Resp.Ssl = true;
                        loud.DataPlane.Rest.PemCertificateFile = "/etc/warden/rest.crt";
                        loud.Management.PfxCertificateFile = "/etc/warden/management.pfx";
                        List<string> warnings = WardenSettingsManager.Warnings(loud);
                        string all = String.Join(" | ", warnings);
                        Check.Equal(5, warnings.Count, "five warnings: " + all);
                        Check.True(warnings[0].StartsWith("Security.AllowSecretsWithoutTls is true", StringComparison.Ordinal), "secrets without TLS: " + all);
                        Check.True(warnings[0].Contains("Management, DataPlane.Rest, DataPlane.Websockets", StringComparison.Ordinal), "names the plaintext listeners: " + warnings[0]);
                        Check.False(warnings[0].Contains("DataPlane.S3", StringComparison.Ordinal) || warnings[0].Contains("DataPlane.Resp", StringComparison.Ordinal), "skips disabled and TLS listeners: " + warnings[0]);
                        Check.True(all.Contains("Auth.AdminApiKeys", StringComparison.Ordinal), "API keys without TLS: " + all);
                        Check.True(all.Contains("Security.RequireTenantHeaderForAdmins is false", StringComparison.Ordinal), "tenant header off: " + all);
                        Check.True(all.Contains("Management has certificate settings but Ssl is false", StringComparison.Ordinal), "ignored management certificate: " + all);
                        Check.True(all.Contains("DataPlane.Rest has certificate settings but Ssl is false", StringComparison.Ordinal), "ignored listener certificate: " + all);
                        foreach (string warning in warnings) Check.True(warning.Length < 256, "fits an audit description: " + warning);

                        loud.Security.AllowSecretsWithoutTls = false;
                        Check.Equal(4, WardenSettingsManager.Warnings(loud).Count, "secrets warning gone with the setting");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("WardenSettings", "RangeValidation", "Out-of-range values are refused", _ =>
                    {
                        WardenSettings settings = new WardenSettings();
                        Check.Throws<ArgumentOutOfRangeException>(() => settings.Management.Port = 0, "port 0");
                        Check.Throws<ArgumentOutOfRangeException>(() => settings.DataPlane.Resp.Port = 70000, "port 70000");
                        Check.Throws<ArgumentOutOfRangeException>(() => settings.Namespace.RespDatabasesPerTenant = 257, "databases 257");
                        Check.Equal(250, BackendSettings.MinHealthCheckIntervalMs, "Switchboard 7.2.0's minimum");
                        Check.Throws<ArgumentOutOfRangeException>(() => settings.Backend.HealthCheckIntervalMs = 249, "health check interval below Switchboard's minimum");
                        settings.Backend.HealthCheckIntervalMs = 250;
                        Switchboard.Core.SwitchboardConfiguration fast = PepperX.Warden.Server.DataPlane.SwitchboardSettingsBuilder.Configuration(settings);
                        Check.Equal(250, fast.Origins[0].HealthCheckIntervalMs, "a 250 ms interval reaches the origin");
                        Check.True(fast.Origins[0].HealthCheckRules.TimeoutMs <= 250, "and the probe timeout is capped at the interval");
                        Switchboard.Core.OriginServer origin = new Switchboard.Core.OriginServer();
                        origin.HealthCheckIntervalMs = BackendSettings.MinHealthCheckIntervalMs;
                        Check.Equal(BackendSettings.MinHealthCheckIntervalMs, origin.HealthCheckIntervalMs, "Switchboard accepts Warden's minimum");
                        Check.Throws<ArgumentOutOfRangeException>(() => origin.HealthCheckIntervalMs = BackendSettings.MinHealthCheckIntervalMs - 1, "and refuses anything lower");
                        Check.Throws<ArgumentException>(() => settings.Namespace.BackendPrefix = "WX_", "uppercase prefix");
                        Check.Throws<ArgumentOutOfRangeException>(() => settings.RequestHistory.DataPlaneSampleRate = 1.5, "sample rate");
                        Check.Throws<ArgumentNullException>(() => settings.Backend.NodeHostname = " ", "blank hostname");
                        Check.Throws<ArgumentException>(() => settings.Telemetry.OtlpProtocol = "udp", "otlp protocol");
                        settings.Management = null!;
                        Check.NotNull(settings.Management, "null section replaced");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("WardenSettings", "Scripting", "Scripting is off by default, range-checked, and settable from the environment", _ =>
                    {
                        WardenSettings settings = new WardenSettings();
                        Check.False(settings.Scripting.Enabled, "off");
                        Check.False(settings.Scripting.AuditFunctionSource, "no source in the audit");
                        Check.False(settings.Scripting.AllowLog, "no script logging");
                        Check.Equal(4, settings.Scripting.MaxConcurrentPerTenant, "concurrent");
                        Check.Equal(5000, settings.Scripting.MaxDurationMs, "duration");
                        Check.Throws<ArgumentOutOfRangeException>(() => settings.Scripting.MaxConcurrentPerTenant = -1, "concurrent -1");
                        Check.Throws<ArgumentOutOfRangeException>(() => settings.Scripting.MaxConcurrentPerTenant = 1025, "concurrent 1025");
                        Check.Throws<ArgumentOutOfRangeException>(() => settings.Scripting.MaxDurationMs = -1, "duration -1");
                        Check.Throws<ArgumentOutOfRangeException>(() => settings.Scripting.MaxDurationMs = 600001, "duration 600001");
                        Dictionary<string, string> environment = new Dictionary<string, string>
                        {
                            { "PEPPERX_WARDEN_SCRIPTING_ENABLED", "true" },
                            { "PEPPERX_WARDEN_SCRIPTING_MAX_CONCURRENT_PER_TENANT", "7" },
                            { "PEPPERX_WARDEN_SCRIPTING_MAX_DURATION_MS", "0" },
                            { "PEPPERX_WARDEN_SCRIPTING_AUDIT_FUNCTION_SOURCE", "true" },
                            { "PEPPERX_WARDEN_SCRIPTING_ALLOW_LOG", "true" }
                        };
                        WardenSettingsManager.ApplyEnvironmentOverrides(settings, name => environment.TryGetValue(name, out string? value) ? value : null);
                        Check.True(settings.Scripting.Enabled && settings.Scripting.AuditFunctionSource && settings.Scripting.AllowLog, "switches from the environment");
                        Check.Equal(7, settings.Scripting.MaxConcurrentPerTenant, "concurrent from the environment");
                        Check.Equal(0, settings.Scripting.MaxDurationMs, "duration from the environment");
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ApplyEnvironmentOverrides(new WardenSettings(), name => name == "PEPPERX_WARDEN_SCRIPTING_ENABLED" ? "maybe" : null), "a switch that is not a boolean");
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ApplyEnvironmentOverrides(new WardenSettings(), name => name == "PEPPERX_WARDEN_SCRIPTING_MAX_DURATION_MS" ? "600001" : null), "a duration out of range");
                        return Task.CompletedTask;
                    }),
                    new TestCaseDescriptor("WardenSettings", "DatabasePoolSize", "Database.MaxPoolSize defaults to 100, is range-checked, and caps every server provider's pool", _ =>
                    {
                        WardenSettings settings = new WardenSettings();
                        Check.Equal(100, settings.Database.MaxPoolSize, "default, the providers' own");
                        Check.Throws<ArgumentOutOfRangeException>(() => settings.Database.MaxPoolSize = 0, "pool size 0");
                        Check.Throws<ArgumentOutOfRangeException>(() => settings.Database.MaxPoolSize = 1001, "pool size 1001");
                        settings.Database.MaxPoolSize = 40;
                        Check.Equal(40, PepperX.Warden.Core.Database.Postgresql.PostgresqlDatabaseDriver.Build(settings.Database, "warden").MaxPoolSize, "PostgreSQL pool");
                        Check.Equal(40u, PepperX.Warden.Core.Database.Mysql.MysqlDatabaseDriver.Build(settings.Database, "warden").MaximumPoolSize, "MySQL pool");
                        Check.Equal(40, PepperX.Warden.Core.Database.SqlServer.SqlServerDatabaseDriver.Build(settings.Database, "warden").MaxPoolSize, "SQL Server pool");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("WardenSettings", "SyslogServers", "Syslog servers parse as host:port and bad entries are refused", _ =>
                    {
                        WardenSettings settings = new WardenSettings();
                        settings.Logging.SyslogServers = new List<string> { "127.0.0.1:514", "logs.internal:1514" };
                        Check.Equal(2, settings.Logging.SyslogServers.Count, "two servers");
                        string host;
                        int port;
                        Check.True(WardenLoggingSettings.TryParseSyslogServer("logs.internal:1514", out host, out port), "parsed without resolving");
                        Check.Equal("logs.internal", host, "host");
                        Check.Equal(1514, port, "port");
                        Check.Throws<ArgumentException>(() => settings.Logging.SyslogServers = new List<string> { "127.0.0.1" }, "no port");
                        Check.Throws<ArgumentException>(() => settings.Logging.SyslogServers = new List<string> { "127.0.0.1:0" }, "port 0");
                        Check.Throws<ArgumentException>(() => settings.Logging.SyslogServers = new List<string> { ":514" }, "no host");
                        Check.Equal(2, settings.Logging.SyslogServers.Count, "refused lists leave the old value");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("WardenSettings", "NewFileGetsKeys", "A missing file is created with random keys", _ =>
                    {
                        string path = TempPath();
                        try
                        {
                            WardenSettings settings = WardenSettingsManager.Load(path);
                            Check.True(File.Exists(path), "file created");
                            byte[]? key;
                            Check.True(KeyMaterial.TryDecode(settings.Auth.TokenEncryptionKey, out key), "token key decodes");
                            Check.True(KeyMaterial.TryDecode(settings.Auth.SecretEncryptionKey, out key), "secret key decodes");
                            Check.True(settings.Auth.TokenEncryptionKey != settings.Auth.SecretEncryptionKey, "keys differ");
                            Check.Equal(0, WardenSettingsManager.ValidateKeys(settings).Count, "no warnings");

                            WardenSettings again = WardenSettingsManager.Load(path);
                            Check.Equal(settings.Auth.TokenEncryptionKey, again.Auth.TokenEncryptionKey, "key persisted");
                            string text = File.ReadAllText(path);
                            Check.True(text.Contains("\"management\""), "camelCase section names");
                            Check.True(text.Contains("\"sqlite\""), "string enums");
                        }
                        finally
                        {
                            if (File.Exists(path)) File.Delete(path);
                        }

                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("WardenSettings", "InvalidFile", "An unreadable file stops startup with a configuration error", _ =>
                    {
                        string path = TempPath();
                        try
                        {
                            File.WriteAllText(path, "{ \"management\": { \"port\": 0 } }");
                            Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.Load(path), "port 0 in file");
                            File.WriteAllText(path, "{ not json");
                            Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.Load(path), "malformed file");
                        }
                        finally
                        {
                            if (File.Exists(path)) File.Delete(path);
                        }

                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("WardenSettings", "SmbSettings", "The SMB listener is off by default on port 445 with SMB 2.0.2 to 3.1.1; PEPPERX_WARDEN_SMB_* and PEPPERX_WARDEN_FILES_ALLOWED_SMB_METHODS override it; bad values are refused", _ =>
                    {
                        WardenSettings settings = new WardenSettings();
                        Check.False(settings.DataPlane.Smb.Enabled, "off by default");
                        Check.Equal(445, settings.DataPlane.Smb.Port, "port");
                        Check.Equal("2.0.2", settings.DataPlane.Smb.MinDialect, "lowest dialect");
                        Check.Equal("3.1.1", settings.DataPlane.Smb.MaxDialect, "highest dialect");
                        Check.Equal("AccessKey,Password,Kerberos", String.Join(",", settings.Files.AllowedSmbMethods), "methods");
                        Dictionary<string, string> environment = new Dictionary<string, string>
                        {
                            { "PEPPERX_WARDEN_SMB_ENABLED", "true" },
                            { "PEPPERX_WARDEN_SMB_PORT", "1445" },
                            { "PEPPERX_WARDEN_SMB_MIN_DIALECT", "3.0" },
                            { "PEPPERX_WARDEN_SMB_MAX_DIALECT", "3.0.2" },
                            { "PEPPERX_WARDEN_SMB_SERVER_HOSTNAMES", "files.example.com, files2.example.com" },
                            { "PEPPERX_WARDEN_SMB_PROXY_PROTOCOL", "true" },
                            { "PEPPERX_WARDEN_SMB_TRUSTED_PROXIES", "10.0.0.0/8, 192.0.2.7" },
                            { "PEPPERX_WARDEN_FILES_ALLOWED_SMB_METHODS", "password" }
                        };
                        WardenSettingsManager.ApplyEnvironmentOverrides(settings, name => environment.TryGetValue(name, out string? value) ? value : null);
                        Check.True(settings.DataPlane.Smb.Enabled, "enabled");
                        Check.Equal(1445, settings.DataPlane.Smb.Port, "port");
                        Check.Equal("3.0", settings.DataPlane.Smb.MinDialect, "lowest dialect");
                        Check.Equal("3.0.2", settings.DataPlane.Smb.MaxDialect, "highest dialect");
                        Check.Equal(2, settings.DataPlane.Smb.ServerHostnames.Count, "names");
                        Check.True(settings.DataPlane.Smb.ProxyProtocol.Enabled, "PROXY protocol");
                        Check.Equal("10.0.0.0/8,192.0.2.7", String.Join(",", settings.DataPlane.Smb.ProxyProtocol.TrustedProxies), "load balancers");
                        Check.Equal("Password", String.Join(",", settings.Files.AllowedSmbMethods), "methods");
                        Check.Throws<ArgumentException>(() => settings.DataPlane.Smb.MinDialect = "1.0", "SMB 1");
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ApplyEnvironmentOverrides(new WardenSettings(), name => name == "PEPPERX_WARDEN_SMB_MIN_DIALECT" ? "1.0" : null), "SMB 1 through the environment");
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ApplyEnvironmentOverrides(new WardenSettings(), name => name == "PEPPERX_WARDEN_FILES_ALLOWED_SMB_METHODS" ? "guest" : null), "an unknown method");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("WardenSettings", "EnvironmentOverrides", "PEPPERX_WARDEN_* variables override and are reported", _ =>
                    {
                        Dictionary<string, string> env = new Dictionary<string, string>
                        {
                            { "PEPPERX_WARDEN_DB_TYPE", "postgresql" },
                            { "PEPPERX_WARDEN_DB_SERVER", "db" },
                            { "PEPPERX_WARDEN_DB_PORT", "5433" },
                            { "PEPPERX_WARDEN_DB_DATABASE", "wardendb" },
                            { "PEPPERX_WARDEN_DB_USERNAME", "warden" },
                            { "PEPPERX_WARDEN_DB_PASSWORD", "pw" },
                            { "PEPPERX_WARDEN_NODE_HOSTNAME", "nodes" },
                            { "PEPPERX_WARDEN_ADMIN_API_KEY", "admin-key" },
                            { "PEPPERX_WARDEN_OTLP_ENDPOINT", "http://127.0.0.1:4317" },
                            { "PEPPERX_WARDEN_S3_BASE_DOMAINS", "S3.Example.com, *.files.example.org" }
                        };
                        WardenSettings settings = new WardenSettings();
                        WardenSettingsManager.ApplyEnvironmentOverrides(settings, name => env.ContainsKey(name) ? env[name] : null);
                        Check.Equal(DatabaseTypeEnum.Postgresql, settings.Database.Type, "db type");
                        Check.Equal("db", settings.Database.Hostname, "db host");
                        Check.Equal(5433, settings.Database.Port, "db port");
                        Check.Equal("wardendb", settings.Database.DatabaseName, "db name");
                        Check.Equal("nodes", settings.Backend.NodeHostname, "node host");
                        Check.Equal("admin-key", settings.Auth.AdminApiKeys[0], "admin key");
                        Check.Equal("s3.example.com,files.example.org", String.Join(",", settings.DataPlane.S3Protocol.BaseDomains), "S3 base domains (S17), normalized");
                        Check.True(settings.OverriddenFields.Contains("DataPlane.S3Protocol.BaseDomains"), "S3 base domains reported");
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ApplyEnvironmentOverrides(new WardenSettings(), name => name == "PEPPERX_WARDEN_S3_BASE_DOMAINS" ? "http://s3.example.com" : null), "a base domain with a scheme");
                        Check.True(settings.DataPlane.S3Protocol.PostObjectEnabled, "POST uploads are on by default (S21.4)");
                        WardenSettings noPost = new WardenSettings();
                        WardenSettingsManager.ApplyEnvironmentOverrides(noPost, name => name == "PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED" ? "false" : null);
                        Check.False(noPost.DataPlane.S3Protocol.PostObjectEnabled, "PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED turns POST uploads off (S21.4)");
                        Check.True(noPost.OverriddenFields.Contains("DataPlane.S3Protocol.PostObjectEnabled"), "and is reported");
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ApplyEnvironmentOverrides(new WardenSettings(), name => name == "PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED" ? "maybe" : null), "a POST switch that is not a boolean");
                        Check.True(settings.DataPlane.S3Protocol.VerifyChunkSignatures, "chunk signatures are verified by default (S19.3)");
                        WardenSettings noChunks = new WardenSettings();
                        WardenSettingsManager.ApplyEnvironmentOverrides(noChunks, name => name == "PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES" ? "false" : null);
                        Check.False(noChunks.DataPlane.S3Protocol.VerifyChunkSignatures, "PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES turns chunk verification off (S19.3)");
                        Check.True(noChunks.OverriddenFields.Contains("DataPlane.S3Protocol.VerifyChunkSignatures"), "and is reported");
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ApplyEnvironmentOverrides(new WardenSettings(), name => name == "PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES" ? "maybe" : null), "a chunk switch that is not a boolean");
                        Check.True(settings.OverriddenFields.Contains("Database.Type"), "type reported");
                        Check.True(settings.OverriddenFields.Contains("Backend.NodeHostname"), "node reported");
                        Check.False(settings.OverriddenFields.Contains("Auth.TokenEncryptionKey"), "unset not reported");
                        Check.Equal("password", settings.Bootstrap.AdministratorPassword, "the bootstrap password defaults to password");
                        Check.Equal("admin@pepperx", settings.Bootstrap.AdministratorEmail, "the bootstrap email defaults to admin@pepperx");

                        WardenSettings generate = new WardenSettings();
                        WardenSettingsManager.ApplyEnvironmentOverrides(generate, name => name == "PEPPERX_WARDEN_BOOTSTRAP_PASSWORD" ? String.Empty : null);
                        Check.Equal(String.Empty, generate.Bootstrap.AdministratorPassword, "an empty bootstrap password variable asks for a generated password");
                        Check.True(generate.OverriddenFields.Contains("Bootstrap.AdministratorPassword"), "the empty bootstrap password is reported");

                        WardenSettings bad = new WardenSettings();
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ApplyEnvironmentOverrides(bad, name => name == "PEPPERX_WARDEN_DB_TYPE" ? "oracle" : null), "unknown provider");
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ApplyEnvironmentOverrides(bad, name => name == "PEPPERX_WARDEN_DB_PORT" ? "abc" : null), "bad port");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("WardenSettings", "KeyChecks", "Missing, malformed, and all-zero keys stop startup unless allowed", _ =>
                    {
                        string zero = Convert.ToBase64String(new byte[32]);

                        WardenSettings missing = new WardenSettings();
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ValidateKeys(missing), "missing keys");

                        WardenSettings allZero = new WardenSettings();
                        allZero.Auth.TokenEncryptionKey = zero;
                        allZero.Auth.SecretEncryptionKey = KeyMaterial.Generate();
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ValidateKeys(allZero), "all-zero token key");

                        WardenSettings shortKey = new WardenSettings();
                        shortKey.Auth.TokenEncryptionKey = Convert.ToBase64String(new byte[16] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 });
                        shortKey.Auth.SecretEncryptionKey = KeyMaterial.Generate();
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ValidateKeys(shortKey), "16-byte key");

                        WardenSettings previous = new WardenSettings();
                        previous.Auth.TokenEncryptionKey = KeyMaterial.Generate();
                        previous.Auth.SecretEncryptionKey = KeyMaterial.Generate();
                        previous.Auth.PreviousTokenEncryptionKeys = new List<string> { zero };
                        Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.ValidateKeys(previous), "all-zero previous key");

                        WardenSettings allowed = new WardenSettings();
                        allowed.Security.AllowInsecureDefaultKeys = true;
                        allowed.Auth.SecretEncryptionKey = zero;
                        List<string> warnings = WardenSettingsManager.ValidateKeys(allowed);
                        Check.Equal(3, warnings.Count, "one general and two key warnings");
                        byte[]? key;
                        Check.True(KeyMaterial.TryDecode(allowed.Auth.TokenEncryptionKey, out key) && key != null && !KeyMaterial.IsAllZero(key), "token key replaced");
                        Check.True(KeyMaterial.TryDecode(allowed.Auth.SecretEncryptionKey, out key) && key != null && !KeyMaterial.IsAllZero(key), "secret key replaced");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("WardenSettings", "Redaction", "Logged settings contain no keys or passwords", _ =>
                    {
                        WardenSettings settings = new WardenSettings();
                        settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
                        settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
                        settings.Auth.PreviousTokenEncryptionKeys = new List<string> { KeyMaterial.Generate() };
                        settings.Auth.AdminApiKeys = new List<string> { "super-secret-admin-key" };
                        settings.Database.Password = "db-password-123";
                        string json = SettingsRedactor.ToSafeJson(settings, false);
                        Check.False(json.Contains(settings.Auth.TokenEncryptionKey), "token key");
                        Check.False(json.Contains(settings.Auth.SecretEncryptionKey), "secret key");
                        Check.False(json.Contains(settings.Auth.PreviousTokenEncryptionKeys[0]), "previous key");
                        Check.False(json.Contains("super-secret-admin-key"), "admin key");
                        Check.False(json.Contains("db-password-123"), "db password");
                        Check.True(json.Contains(SettingsRedactor.Redacted), "redaction marker");
                        return Task.CompletedTask;
                    })
                });
        }

        private static string TempPath()
        {
            return Path.Combine(Path.GetTempPath(), "warden-settings-" + Guid.NewGuid().ToString("N") + ".json");
        }
    }
}

namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using System.Threading.Tasks;
    using PepperX.Core.Helpers;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// Verifies settings clamping, file round-trip, and environment overrides.
    /// </summary>
    public static class SettingsSuite
    {
        /// <summary>
        /// Build the settings suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "Settings",
                displayName: "Settings",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("Settings", "Clamps", "Numeric settings clamp to their documented ranges", _ =>
                    {
                        RestSettings rest = new RestSettings();
                        rest.Port = 999999;
                        Check.Equal(65535, rest.Port, "port clamp high");
                        rest.Port = -1;
                        Check.Equal(1, rest.Port, "port clamp low");

                        StorageSettings storage = new StorageSettings();
                        storage.MaxObjectBytes = -100;
                        Check.Equal(1L, storage.MaxObjectBytes, "object bytes clamp low");

                        RespSettings resp = new RespSettings();
                        resp.DatabaseCount = 9999;
                        Check.Equal(256, resp.DatabaseCount, "database count clamp high");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Settings", "FileRoundtrip", "Settings survive save and load", _ =>
                    {
                        string path = Path.Combine(Path.GetTempPath(), "pepperx-settings-" + Guid.NewGuid().ToString("N") + ".json");
                        try
                        {
                            PepperXSettings original = new PepperXSettings();
                            original.Database.Hostname = "db.example.com";
                            original.Rest.Port = 9100;
                            SettingsManager.Save(original, path);

                            PepperXSettings loaded = SettingsManager.Load(path);
                            Check.Equal("db.example.com", loaded.Database.Hostname, "hostname persisted");
                            Check.Equal(9100, loaded.Rest.Port, "rest port persisted");
                        }
                        finally
                        {
                            if (File.Exists(path)) File.Delete(path);
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Settings", "LeaseFreeReadClamp", "Cluster.LeaseFreeReadMaxBytes defaults to 256 KiB and clamps to 0 through 64 MiB", _ =>
                    {
                        ClusterSettings cluster = new ClusterSettings();
                        Check.Equal(262144, cluster.LeaseFreeReadMaxBytes, "default");
                        cluster.LeaseFreeReadMaxBytes = -5;
                        Check.Equal(0, cluster.LeaseFreeReadMaxBytes, "clamp low (0 means every read leases)");
                        cluster.LeaseFreeReadMaxBytes = Int32.MaxValue;
                        Check.Equal(67108864, cluster.LeaseFreeReadMaxBytes, "clamp high");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Settings", "DurableSave", "A save replaces the file whole, creates missing directories, and leaves no temporary file", _ =>
                    {
                        string directory = Path.Combine(Path.GetTempPath(), "pepperx-durable-" + Guid.NewGuid().ToString("N"), "nested");
                        string path = Path.Combine(directory, "pepperx.json");
                        try
                        {
                            PepperXSettings first = new PepperXSettings();
                            first.Rest.Port = 9101;
                            SettingsManager.Save(first, path);
                            PepperXSettings second = new PepperXSettings();
                            second.Rest.Port = 9102;
                            SettingsManager.Save(second, path);

                            Check.Equal(9102, SettingsManager.Load(path).Rest.Port, "the second save replaced the first");
                            Check.Equal(1, Directory.GetFiles(directory).Length, "no temporary file left beside the settings: " + String.Join(", ", Directory.GetFiles(directory)));

                            string secret = Path.Combine(directory, "secret.txt");
                            DurableFile.WriteAllText(secret, "password: x", UnixFileMode.UserRead | UnixFileMode.UserWrite);
                            Check.Equal("password: x", File.ReadAllText(secret), "content written");
                            if (!OperatingSystem.IsWindows())
                                Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(secret), "created owner-only");
                        }
                        finally
                        {
                            string root = Path.GetDirectoryName(directory)!;
                            if (Directory.Exists(root)) Directory.Delete(root, true);
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Settings", "EnvironmentOverride", "Environment variables override settings", _ =>
                    {
                        string key = "PEPPERX_REST_PORT";
                        string? prior = Environment.GetEnvironmentVariable(key);
                        try
                        {
                            Environment.SetEnvironmentVariable(key, "7777");
                            PepperXSettings settings = new PepperXSettings();
                            SettingsManager.ApplyEnvironmentOverrides(settings);
                            Check.Equal(7777, settings.Rest.Port, "rest port overridden from env");
                        }
                        finally
                        {
                            Environment.SetEnvironmentVariable(key, prior);
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Settings", "ScriptingEnvironment", "Every PEPPERX_RESP_SCRIPTING_ variable overrides its Resp.Scripting setting, and scripts are off on the command interface and MCP by default", _ =>
                    {
                        Dictionary<string, string> values = new Dictionary<string, string>
                        {
                            { "ENABLED", "false" },
                            { "BUSY_REPLY_THRESHOLD_MS", "1001" },
                            { "MAX_DURATION_MS", "1002" },
                            { "MAX_CONCURRENT", "3" },
                            { "MAX_COMMANDS", "1004" },
                            { "MAX_MEMORY_BYTES", "2000005" },
                            { "MAX_TOTAL_MEMORY_BYTES", "3000006" },
                            { "MAX_SCRIPT_BYTES", "2007" },
                            { "MAX_REPLY_DEPTH", "8" },
                            { "MAX_CACHED_SCRIPTS", "9" },
                            { "MAX_CACHE_BYTES", "2000010" },
                            { "FUNCTION_DIRECTORY", "/functions" },
                            { "ALLOW_ON_COMMAND_INTERFACE", "true" },
                            { "ALLOW_ON_MCP", "true" }
                        };
                        Dictionary<string, string?> prior = new Dictionary<string, string?>();
                        foreach (string name in values.Keys) prior[name] = Environment.GetEnvironmentVariable("PEPPERX_RESP_SCRIPTING_" + name);
                        try
                        {
                            ScriptingSettings defaults = new PepperXSettings().Resp.Scripting;
                            Check.False(defaults.AllowOnCommandInterface, "off on the command interface by default");
                            Check.False(defaults.AllowOnMcp, "off on MCP by default");

                            foreach (KeyValuePair<string, string> value in values) Environment.SetEnvironmentVariable("PEPPERX_RESP_SCRIPTING_" + value.Key, value.Value);
                            PepperXSettings settings = new PepperXSettings();
                            SettingsManager.ApplyEnvironmentOverrides(settings);
                            ScriptingSettings scripting = settings.Resp.Scripting;
                            Check.False(scripting.Enabled, "Enabled");
                            Check.Equal(1001, scripting.BusyReplyThresholdMs, "BusyReplyThresholdMs");
                            Check.Equal(1002, scripting.MaxDurationMs, "MaxDurationMs");
                            Check.Equal(3, scripting.MaxConcurrent, "MaxConcurrent");
                            Check.Equal(1004, scripting.MaxCommandsPerScript, "MaxCommandsPerScript");
                            Check.Equal(2000005L, scripting.MaxMemoryBytes, "MaxMemoryBytes");
                            Check.Equal(3000006L, scripting.MaxTotalMemoryBytes, "MaxTotalMemoryBytes");
                            Check.Equal(2007, scripting.MaxScriptBytes, "MaxScriptBytes");
                            Check.Equal(8, scripting.MaxReplyDepth, "MaxReplyDepth");
                            Check.Equal(9, scripting.MaxCachedScripts, "MaxCachedScripts");
                            Check.Equal(2000010L, scripting.MaxCacheBytes, "MaxCacheBytes");
                            Check.Equal("/functions", scripting.FunctionDirectory, "FunctionDirectory");
                            Check.True(scripting.AllowOnCommandInterface, "AllowOnCommandInterface");
                            Check.True(scripting.AllowOnMcp, "AllowOnMcp");
                        }
                        finally
                        {
                            foreach (KeyValuePair<string, string?> value in prior) Environment.SetEnvironmentVariable("PEPPERX_RESP_SCRIPTING_" + value.Key, value.Value);
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Settings", "S3CorsOrigins", "S20.3: S3.CorsOrigins defaults to empty, survives save and load, is overridden by PEPPERX_S3_CORS_ORIGINS (comma-separated), and an entry that is not an origin fails startup validation naming the field", _ =>
                    {
                        Check.Equal(0, new PepperXSettings().S3.CorsOrigins.Count, "default empty: no CORS");
                        string path = Path.Combine(Path.GetTempPath(), "pepperx-cors-" + Guid.NewGuid().ToString("N") + ".json");
                        string key = "PEPPERX_S3_CORS_ORIGINS";
                        string? prior = Environment.GetEnvironmentVariable(key);
                        try
                        {
                            PepperXSettings original = new PepperXSettings();
                            original.S3.CorsOrigins = new List<string> { "https://app.example.com", "http://localhost:5173" };
                            SettingsManager.Save(original, path);
                            PepperXSettings loaded = SettingsManager.Load(path);
                            Check.Equal("https://app.example.com,http://localhost:5173", String.Join(",", loaded.S3.CorsOrigins), "persisted");

                            Environment.SetEnvironmentVariable(key, "https://a.example.com, https://b.example.com");
                            PepperXSettings overridden = new PepperXSettings();
                            SettingsManager.ApplyEnvironmentOverrides(overridden);
                            Check.Equal("https://a.example.com,https://b.example.com", String.Join(",", overridden.S3.CorsOrigins), "overridden from env");

                            PepperXSettings bad = new PepperXSettings();
                            bad.S3.CorsOrigins = new List<string> { "app.example.com" };
                            string? error;
                            Check.False(bad.Validate(out error), "a bare host is refused at startup");
                            Check.True(error != null && error.Contains("S3.CorsOrigins", StringComparison.Ordinal), "naming the field: " + error);
                        }
                        finally
                        {
                            Environment.SetEnvironmentVariable(key, prior);
                            if (File.Exists(path)) File.Delete(path);
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Settings", "MissingFileCreatesDefault", "Loading a missing file writes defaults", _ =>
                    {
                        string path = Path.Combine(Path.GetTempPath(), "pepperx-default-" + Guid.NewGuid().ToString("N") + ".json");
                        try
                        {
                            Check.False(File.Exists(path), "precondition: file absent");
                            PepperXSettings settings = SettingsManager.Load(path);
                            Check.True(File.Exists(path), "default file created");
                            Check.Equal(8000, settings.Rest.Port, "default rest port");
                        }
                        finally
                        {
                            if (File.Exists(path)) File.Delete(path);
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Settings", "LoadBalancerMethods", "The shipped Switchboard configurations pass every method of the REST API on", _ =>
                    {
                        foreach (KeyValuePair<string, string> pair in new Dictionary<string, string>
                        {
                            { Path.Combine("docker", "switchboard", "sb.json"), "pepperx-rest" },
                            { Path.Combine("docker", "warden", "edge", "sb.json"), "warden-rest" }
                        })
                        {
                            string file = DockerSmoke.FindRepositoryFile(pair.Key) ?? throw new InvalidOperationException(pair.Key + " was not found above the test runner");
                            using (JsonDocument json = JsonDocument.Parse(File.ReadAllText(file)))
                            {
                                JsonElement endpoint = json.RootElement.GetProperty("Endpoints").EnumerateArray().First(e => e.GetProperty("Identifier").GetString() == pair.Value);
                                JsonElement urls = endpoint.GetProperty("Unauthenticated").GetProperty("ParameterizedUrls");
                                foreach (string method in new string[] { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" })
                                    Check.True(urls.TryGetProperty(method, out JsonElement _), pair.Key + " passes " + method + " on to " + pair.Value);
                            }
                        }
                        return Task.CompletedTask;
                    })
                });
        }
    }
}

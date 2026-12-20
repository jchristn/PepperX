namespace PepperX.StorageNode.Server.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Security;
    using PepperX.StorageNode.Core.Settings;

    /// <summary>
    /// Loads <c>pepperx-storage.json</c>, applies the <c>PEPPERX_STORAGE_NODE_*</c> variables, and checks the result. A variable that cannot
    /// be used stops the process: a storage node that ignores a setting looks healthy and does something else. Thread-safe.
    /// </summary>
    public static class StorageNodeSettingsManager
    {
        /// <summary>
        /// Variable with the path of the settings file.
        /// </summary>
        public const string SettingsFileVariable = _Prefix + "SETTINGS_FILE";

        /// <summary>
        /// Settings file when the variable is not set.
        /// </summary>
        public const string DefaultSettingsFile = "pepperx-storage.json";

        private const string _Prefix = "PEPPERX_STORAGE_NODE_";

        /// <summary>
        /// Load the settings. A missing file is written with defaults.
        /// </summary>
        /// <param name="path">Path, or null for the one from the environment.</param>
        /// <param name="read">Reads an environment variable. Null when it is not set.</param>
        /// <returns>Settings.</returns>
        /// <exception cref="InvalidDataException">The file or a variable is not valid.</exception>
        public static StorageNodeSettings Load(string? path, Func<string, string?> read)
        {
            return Load(path, read, new List<string>());
        }

        /// <summary>
        /// Load the settings, and say what is in the file but has no effect.
        /// </summary>
        /// <param name="path">Path, or null for the one from the environment.</param>
        /// <param name="read">Reads an environment variable. Null when it is not set.</param>
        /// <param name="problems">Gets one sentence for each name that is not a setting, and each number that is out of range.</param>
        /// <returns>Settings.</returns>
        /// <exception cref="InvalidDataException">The file or a variable is not valid.</exception>
        public static StorageNodeSettings Load(string? path, Func<string, string?> read, List<string> problems)
        {
            ArgumentNullException.ThrowIfNull(problems);
            ArgumentNullException.ThrowIfNull(read);
            string file = path ?? read(SettingsFileVariable) ?? DefaultSettingsFile;
            StorageNodeSettings settings;
            if (File.Exists(file))
            {
                try
                {
                    settings = StorageNodeJson.Deserialize<StorageNodeSettings>(File.ReadAllBytes(file));
                    problems.AddRange(SettingsFileCheck.Find(File.ReadAllText(file), settings));
                }
                catch (InvalidDataException e)
                {
                    throw new InvalidDataException("Settings file '" + file + "' is not valid: " + e.Message, e);
                }
            }
            else
            {
                settings = new StorageNodeSettings();
                string? directory = Path.GetDirectoryName(Path.GetFullPath(file));
                if (directory != null) Directory.CreateDirectory(directory);
                File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(settings, StorageNodeJson.Indented));
            }
            ApplyEnvironment(settings, read);
            Validate(settings);
            return settings;
        }

        /// <summary>
        /// Apply the environment.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="read">Reads an environment variable. Null when it is not set.</param>
        /// <exception cref="InvalidDataException">A variable is not valid.</exception>
        public static void ApplyEnvironment(StorageNodeSettings settings, Func<string, string?> read)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(read);
            Text(read, "ID", v => settings.StorageNodeId = v);
            Text(read, "HOSTNAME", v => settings.Rest.Hostname = v);
            Number(read, "PORT", 1, 65535, v => settings.Rest.Port = (int)v);
            Flag(read, "SSL", v => settings.Rest.Ssl = v);
            Text(read, "PFX_CERTIFICATE_FILE", v => settings.Rest.PfxCertificateFile = v);
            Text(read, "PFX_CERTIFICATE_PASSWORD", v => settings.Rest.PfxCertificatePassword = v);
            Number(read, "MAX_CONCURRENT_REQUESTS", 1, 65536, v => settings.Rest.MaxConcurrentRequests = (int)v);
            Text(read, "CLUSTER_KEY", v => settings.Auth.ClusterKey = v);
            Text(read, "PREVIOUS_CLUSTER_KEY", v => settings.Auth.PreviousClusterKey = v);
            Number(read, "CLOCK_SKEW_SECONDS", 30, 3600, v => settings.Auth.ClockSkewSeconds = (int)v);
            Text(read, "ZONE", v => settings.FailureDomain.Zone = v);
            Text(read, "RACK", v => settings.FailureDomain.Rack = v);
            Text(read, "HOST", v => settings.FailureDomain.Host = v);
            Text(read, "BACKEND", v =>
            {
                if (!Enum.TryParse(v, true, out StorageBackendEnum backend) || !Enum.IsDefined(backend)) throw Invalid("BACKEND", v, "use Disk or Memory");
                settings.Backend = backend;
            });
            Text(read, "VOLUMES", v =>
            {
                List<string> paths = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                if (paths.Count < 1 || paths.Count > 64) throw Invalid("VOLUMES", v, "use 1 to 64 paths separated by commas");
                // A volume that the file describes too keeps its other settings.
                settings.Volumes = paths.Select(p => settings.Volumes.Find(x => x.Path == p) ?? new StorageVolumeSettings { Path = p }).ToList();
            });
            Text(read, "INITIALIZE_VOLUMES", v =>
            {
                foreach (string path in v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    StorageVolumeSettings? volume = settings.Volumes.Find(x => x.Path == path);
                    if (volume == null) throw Invalid("INITIALIZE_VOLUMES", path, "use paths that are in Volumes");
                    volume.Initialize = true;
                }
            });
            Number(read, "RESERVED_BYTES", 0, 1099511627776, v => settings.Volumes.ForEach(x => x.ReservedBytes = v));
            Number(read, "MEMORY_MAX_BYTES", 0, 1099511627776, v => settings.Memory.MaxMemoryBytes = v);
            Number(read, "SCRUB_INTERVAL_HOURS", 1, 8760, v => settings.Scrub.IntervalHours = (int)v);
            Number(read, "SCRUB_BYTES_PER_SECOND", 1048576, 10737418240, v => settings.Scrub.BytesPerSecond = v);
            Flag(read, "SMALL_WRITE_JOURNAL", v => settings.SmallWriteJournal = v);
            Flag(read, "TELEMETRY_ENABLED", v => settings.Telemetry.Enabled = v);
            Text(read, "TELEMETRY_OTLP_ENDPOINT", v => settings.Telemetry.OtlpEndpoint = v);
            Text(read, "TELEMETRY_OTLP_PROTOCOL", v => settings.Telemetry.OtlpProtocol = v);
        }

        /// <summary>
        /// Check the settings.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <exception cref="InvalidDataException">A setting cannot be used.</exception>
        public static void Validate(StorageNodeSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (!StorageRequestSigner.IsValidKey(settings.Auth.ClusterKey))
                throw new InvalidDataException("Auth.ClusterKey must be 32 to 512 printable ASCII characters without spaces. Set it to the controllers' Storage.Distributed.ClusterKey (" + _Prefix + "CLUSTER_KEY).");
            if (!String.IsNullOrEmpty(settings.Auth.PreviousClusterKey) && !StorageRequestSigner.IsValidKey(settings.Auth.PreviousClusterKey))
                throw new InvalidDataException("Auth.PreviousClusterKey must be 32 to 512 printable ASCII characters without spaces, or null when no key is being rotated.");
            if (settings.Rest.Ssl && String.IsNullOrWhiteSpace(settings.Rest.PfxCertificateFile)) throw new InvalidDataException("Rest.Ssl is true, but Rest.PfxCertificateFile is not set.");
            if (settings.Rest.Ssl && !File.Exists(settings.Rest.PfxCertificateFile)) throw new InvalidDataException("Rest.Ssl is true, but Rest.PfxCertificateFile '" + settings.Rest.PfxCertificateFile + "' was not found.");
            if (settings.Memory.MaxMemoryBytes != 0 && (settings.Memory.MaxMemoryBytes < 16777216 || settings.Memory.MaxMemoryBytes > 1099511627776))
                throw new InvalidDataException("Memory.MaxMemoryBytes must be 0, or 16777216 to 1099511627776.");
            if (settings.StorageNodeId != null && !settings.StorageNodeId.All(c => Char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-')) throw new InvalidDataException("StorageNodeId may have letters, digits, underscores, and hyphens.");
        }

        private static void Text(Func<string, string?> read, string name, Action<string> apply)
        {
            string? value = read(_Prefix + name);
            if (!String.IsNullOrWhiteSpace(value)) apply(value.Trim());
        }

        private static void Number(Func<string, string?> read, string name, long minimum, long maximum, Action<long> apply)
        {
            Text(read, name, v =>
            {
                if (!Int64.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out long number) || number < minimum || number > maximum) throw Invalid(name, v, "use a whole number from " + minimum + " to " + maximum);
                apply(number);
            });
        }

        private static void Flag(Func<string, string?> read, string name, Action<bool> apply)
        {
            Text(read, name, v =>
            {
                if (!Boolean.TryParse(v, out bool flag)) throw Invalid(name, v, "use true or false");
                apply(flag);
            });
        }

        private static InvalidDataException Invalid(string name, string value, string expected)
        {
            return new InvalidDataException(_Prefix + name + " '" + value + "' is not valid: " + expected + ".");
        }
    }
}

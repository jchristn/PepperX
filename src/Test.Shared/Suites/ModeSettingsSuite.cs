namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Memory;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Serialization;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using Touchstone.Core;

    /// <summary>
    /// T-SET: v0.2.0 settings, mode selection and validation, environment overrides, eviction policy
    /// names, and keyspace notification flags.
    /// </summary>
    public static class ModeSettingsSuite
    {
        private const string Suite = "ModeSettings";

        /// <summary>
        /// Build the mode settings suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("T-SET-01", "Every new setting has its documented default", () =>
                {
                    PepperXSettings s = new PepperXSettings();
                    Check.Equal(0L, s.Storage.Memory.MaxMemoryBytes, "MaxMemoryBytes");
                    Check.Equal("noeviction", s.Storage.Memory.EvictionPolicy, "EvictionPolicy");
                    Check.Equal(5, s.Storage.Memory.EvictionSampleSize, "EvictionSampleSize");
                    Check.Equal(536870912L, s.Storage.Memory.MaxObjectBytes, "Memory.MaxObjectBytes");
                    Check.Equal(100, s.Storage.Memory.ActiveExpiryIntervalMs, "ActiveExpiryIntervalMs");
                    Check.Equal(20, s.Storage.Memory.ActiveExpirySampleSize, "ActiveExpirySampleSize");
                    Check.Equal(4096, s.Storage.Memory.LockStripes, "LockStripes");
                    Check.Equal(5, s.Storage.StructuredSnapshotDelaySeconds, "StructuredSnapshotDelaySeconds");
                    Check.Equal(67108864L, s.Storage.MaxStructuredWriteBytes, "MaxStructuredWriteBytes");
                    Check.Equal(100000, s.Storage.MaxRenderMembers, "MaxRenderMembers");
                    Check.Equal(67108864L, s.Storage.MaxJsonDocumentBytes, "MaxJsonDocumentBytes");
                    Check.Equal(1000, s.Storage.VectorExactScanThreshold, "VectorExactScanThreshold");
                    Check.Equal(String.Empty, s.Resp.NotifyKeyspaceEvents, "NotifyKeyspaceEvents");
                    Check.Equal(10000, s.Resp.MaxTransactionCommands, "MaxTransactionCommands");
                    Check.Equal(10000, s.Resp.MaxSubscriptionsPerConnection, "MaxSubscriptionsPerConnection");
                    Check.Equal(33554432L, s.Resp.PubSubOutputBufferBytes, "PubSubOutputBufferBytes");
                    Check.Equal(100, s.Resp.StreamNodeMaxEntries, "StreamNodeMaxEntries");
                    Check.Equal(10000, s.RequestHistory.MemoryMaxEntries, "MemoryMaxEntries");
                    Check.Equal(ServerModeEnum.Durable, s.GetMode(), "default mode is Durable");
                }),

                Case("T-SET-02", "Storage.Memory.MaxMemoryBytes: 0 or negative is 0, otherwise 16 MiB to 1 TiB", () =>
                {
                    MemoryStorageSettings m = new MemoryStorageSettings();
                    m.MaxMemoryBytes = -5;
                    Check.Equal(0L, m.MaxMemoryBytes, "negative becomes 0 (derived)");
                    m.MaxMemoryBytes = 1;
                    Check.Equal(16L * 1024 * 1024, m.MaxMemoryBytes, "clamped to 16 MiB");
                    m.MaxMemoryBytes = Int64.MaxValue;
                    Check.Equal(1099511627776L, m.MaxMemoryBytes, "clamped to 1 TiB");
                }),

                Case("T-SET-03", "Storage.Memory.EvictionSampleSize clamps to 1..64", () =>
                {
                    MemoryStorageSettings m = new MemoryStorageSettings();
                    m.EvictionSampleSize = 0;
                    Check.Equal(1, m.EvictionSampleSize, "low");
                    m.EvictionSampleSize = 1000;
                    Check.Equal(64, m.EvictionSampleSize, "high");
                }),

                Case("T-SET-04", "Storage.Memory.MaxObjectBytes clamps to 1 KiB..1 TiB", () =>
                {
                    MemoryStorageSettings m = new MemoryStorageSettings();
                    m.MaxObjectBytes = 1;
                    Check.Equal(1024L, m.MaxObjectBytes, "low");
                    m.MaxObjectBytes = Int64.MaxValue;
                    Check.Equal(1099511627776L, m.MaxObjectBytes, "high");
                }),

                Case("T-SET-05", "Storage.Memory.ActiveExpiryIntervalMs clamps to 10..10000", () =>
                {
                    MemoryStorageSettings m = new MemoryStorageSettings();
                    m.ActiveExpiryIntervalMs = 1;
                    Check.Equal(10, m.ActiveExpiryIntervalMs, "low");
                    m.ActiveExpiryIntervalMs = 99999;
                    Check.Equal(10000, m.ActiveExpiryIntervalMs, "high");
                }),

                Case("T-SET-06", "Storage.Memory.ActiveExpirySampleSize clamps to 1..1000", () =>
                {
                    MemoryStorageSettings m = new MemoryStorageSettings();
                    m.ActiveExpirySampleSize = 0;
                    Check.Equal(1, m.ActiveExpirySampleSize, "low");
                    m.ActiveExpirySampleSize = 5000;
                    Check.Equal(1000, m.ActiveExpirySampleSize, "high");
                }),

                Case("T-SET-07", "Storage.Memory.LockStripes clamps to 64..65536 and rounds up to a power of two", () =>
                {
                    MemoryStorageSettings m = new MemoryStorageSettings();
                    m.LockStripes = 1;
                    Check.Equal(64, m.LockStripes, "low");
                    m.LockStripes = 1000000;
                    Check.Equal(65536, m.LockStripes, "high");
                    m.LockStripes = 3000;
                    Check.Equal(4096, m.LockStripes, "rounded up to a power of two");
                    m.LockStripes = 1024;
                    Check.Equal(1024, m.LockStripes, "power of two kept");
                }),

                Case("T-SET-08", "Storage.StructuredSnapshotDelaySeconds clamps to 0..3600", () =>
                {
                    StorageSettings s = new StorageSettings();
                    s.StructuredSnapshotDelaySeconds = -1;
                    Check.Equal(0, s.StructuredSnapshotDelaySeconds, "low");
                    s.StructuredSnapshotDelaySeconds = 100000;
                    Check.Equal(3600, s.StructuredSnapshotDelaySeconds, "high");
                }),

                Case("T-SET-09", "Storage.MaxStructuredWriteBytes and MaxJsonDocumentBytes clamp to 1 KiB..1 GiB", () =>
                {
                    StorageSettings s = new StorageSettings();
                    s.MaxStructuredWriteBytes = 1;
                    Check.Equal(1024L, s.MaxStructuredWriteBytes, "envelope low");
                    s.MaxStructuredWriteBytes = Int64.MaxValue;
                    Check.Equal(1073741824L, s.MaxStructuredWriteBytes, "envelope high");
                    s.MaxJsonDocumentBytes = 1;
                    Check.Equal(1024L, s.MaxJsonDocumentBytes, "json low");
                    s.MaxJsonDocumentBytes = Int64.MaxValue;
                    Check.Equal(1073741824L, s.MaxJsonDocumentBytes, "json high");
                }),

                Case("T-SET-10", "Storage.MaxRenderMembers clamps to 1..10000000", () =>
                {
                    StorageSettings s = new StorageSettings();
                    s.MaxRenderMembers = 0;
                    Check.Equal(1, s.MaxRenderMembers, "low");
                    s.MaxRenderMembers = Int32.MaxValue;
                    Check.Equal(10000000, s.MaxRenderMembers, "high");
                }),

                Case("T-SET-11", "Storage.VectorExactScanThreshold clamps to 0..1000000", () =>
                {
                    StorageSettings s = new StorageSettings();
                    s.VectorExactScanThreshold = -1;
                    Check.Equal(0, s.VectorExactScanThreshold, "low");
                    s.VectorExactScanThreshold = Int32.MaxValue;
                    Check.Equal(1000000, s.VectorExactScanThreshold, "high");
                }),

                Case("T-SET-12", "Resp.MaxTransactionCommands and MaxSubscriptionsPerConnection clamp to 1..1000000", () =>
                {
                    RespSettings r = new RespSettings();
                    r.MaxTransactionCommands = 0;
                    Check.Equal(1, r.MaxTransactionCommands, "transaction low");
                    r.MaxTransactionCommands = Int32.MaxValue;
                    Check.Equal(1000000, r.MaxTransactionCommands, "transaction high");
                    r.MaxSubscriptionsPerConnection = 0;
                    Check.Equal(1, r.MaxSubscriptionsPerConnection, "subscriptions low");
                    r.MaxSubscriptionsPerConnection = Int32.MaxValue;
                    Check.Equal(1000000, r.MaxSubscriptionsPerConnection, "subscriptions high");
                }),

                Case("T-SET-13", "Resp.PubSubOutputBufferBytes clamps to 1 MiB..1 GiB", () =>
                {
                    RespSettings r = new RespSettings();
                    r.PubSubOutputBufferBytes = 1;
                    Check.Equal(1048576L, r.PubSubOutputBufferBytes, "low");
                    r.PubSubOutputBufferBytes = Int64.MaxValue;
                    Check.Equal(1073741824L, r.PubSubOutputBufferBytes, "high");
                }),

                Case("T-SET-14", "Resp.StreamNodeMaxEntries and RequestHistory.MemoryMaxEntries clamp", () =>
                {
                    RespSettings r = new RespSettings();
                    r.StreamNodeMaxEntries = -1;
                    Check.Equal(0, r.StreamNodeMaxEntries, "stream low (0 means no entry limit)");
                    r.StreamNodeMaxEntries = Int32.MaxValue;
                    Check.Equal(1000000, r.StreamNodeMaxEntries, "stream high");
                    RequestHistorySettings h = new RequestHistorySettings();
                    h.MemoryMaxEntries = -1;
                    Check.Equal(0, h.MemoryMaxEntries, "history low (0 disables)");
                    h.MemoryMaxEntries = Int32.MaxValue;
                    Check.Equal(1000000, h.MemoryMaxEntries, "history high");
                }),

                Case("T-SET-15", "Eviction policies parse by Redis name, case-insensitively", () =>
                {
                    string[] names = new string[] { "noeviction", "allkeys-lru", "allkeys-lfu", "allkeys-random", "volatile-lru", "volatile-lfu", "volatile-random", "volatile-ttl" };
                    foreach (string name in names)
                    {
                        EvictionPolicyEnum parsed;
                        Check.True(EvictionPolicyNames.TryParse(name.ToUpperInvariant(), out parsed), name + " parses");
                        Check.Equal(name, EvictionPolicyNames.ToRedisName(parsed), name + " round-trips");
                    }
                }),

                Case("T-SET-16", "Eviction policies also parse by PascalCase name and normalize to the Redis name", () =>
                {
                    MemoryStorageSettings m = new MemoryStorageSettings();
                    m.EvictionPolicy = "AllKeysLfu";
                    Check.Equal("allkeys-lfu", m.EvictionPolicy, "normalized");
                    Check.Equal(EvictionPolicyEnum.AllKeysLfu, m.GetEvictionPolicy(), "parsed");
                    m.EvictionPolicy = " VolatileTtl ";
                    Check.Equal("volatile-ttl", m.EvictionPolicy, "trimmed and normalized");
                }),

                Case("T-SET-17", "An unknown eviction policy is rejected by validation", () =>
                {
                    PepperXSettings s = new PepperXSettings();
                    s.Storage.Memory.EvictionPolicy = "least-loved";
                    string? error;
                    Check.False(s.Validate(out error), "invalid");
                    Check.True(error != null && error.Contains("Storage.Memory.EvictionPolicy", StringComparison.Ordinal), "message names the field: " + error);
                    Check.Equal(EvictionPolicyEnum.NoEviction, s.Storage.Memory.GetEvictionPolicy(), "falls back to noeviction");
                }),

                Case("T-SET-18", "The eviction policy serializes as its Redis name", () =>
                {
                    PepperXSettings s = new PepperXSettings();
                    s.Storage.Memory.EvictionPolicy = "VolatileLru";
                    string json = new PepperXSerializer().SerializeJson(s) ?? String.Empty;
                    Check.True(json.Contains("\"volatile-lru\"", StringComparison.Ordinal), "Redis name in JSON");
                }),

                Case("T-SET-19", "Distributed storage with a PostgreSQL database is Durable mode, and Disk is refused naming the conversion", () =>
                {
                    PepperXSettings s = Pair(StorageDriverTypeEnum.Distributed, DatabaseTypeEnum.Postgresql);
                    string? error;
                    Check.True(s.ValidateMode(out error), "valid");
                    Check.Equal(ServerModeEnum.Durable, s.GetMode(), "Durable");
                    Check.False(Pair(StorageDriverTypeEnum.Disk, DatabaseTypeEnum.Postgresql).ValidateMode(out error), "Disk");
                    Check.True(error!.Contains("convert-storage", StringComparison.Ordinal), "names the conversion: " + error);
                }),

                Case("T-SET-20", "Memory storage with a Memory database is Memory mode", () =>
                {
                    PepperXSettings s = Pair(StorageDriverTypeEnum.Memory, DatabaseTypeEnum.Memory);
                    string? error;
                    Check.True(s.ValidateMode(out error), "valid");
                    Check.Equal(ServerModeEnum.Memory, s.GetMode(), "Memory");
                }),

                Case("T-SET-21", "Memory storage with a PostgreSQL database is refused with one line naming the fix", () =>
                {
                    PepperXSettings s = Pair(StorageDriverTypeEnum.Memory, DatabaseTypeEnum.Postgresql);
                    string? error;
                    Check.False(s.ValidateMode(out error), "invalid");
                    Check.True(error != null && !error.Contains('\n') && error.Contains("PEPPERX_MODE", StringComparison.Ordinal), "one line naming the fix: " + error);
                }),

                Case("T-SET-22", "Distributed storage with a Memory database is refused", () =>
                {
                    PepperXSettings s = Pair(StorageDriverTypeEnum.Distributed, DatabaseTypeEnum.Memory);
                    string? error;
                    Check.False(s.Validate(out error), "invalid");
                    Check.True(error != null && error.Contains("Database.Type is Memory", StringComparison.Ordinal), "names both fields: " + error);
                }),

                Case("T-SET-23", "PEPPERX_MODE=Memory sets both the driver and the database type", () =>
                {
                    WithEnv("PEPPERX_MODE", "memory", () =>
                    {
                        PepperXSettings s = new PepperXSettings();
                        SettingsManager.ApplyEnvironmentOverrides(s);
                        Check.Equal(StorageDriverTypeEnum.Memory, s.Storage.Driver, "driver");
                        Check.Equal(DatabaseTypeEnum.Memory, s.Database.Type, "database");
                        Check.Equal(ServerModeEnum.Memory, s.GetMode(), "mode");
                    });
                }),

                Case("T-SET-24", "PEPPERX_MODE=Durable switches a Memory settings file back to Durable", () =>
                {
                    WithEnv("PEPPERX_MODE", "Durable", () =>
                    {
                        PepperXSettings s = Pair(StorageDriverTypeEnum.Memory, DatabaseTypeEnum.Memory);
                        SettingsManager.ApplyEnvironmentOverrides(s);
                        Check.Equal(StorageDriverTypeEnum.Distributed, s.Storage.Driver, "driver");
                        Check.Equal(DatabaseTypeEnum.Postgresql, s.Database.Type, "database");
                    });
                }),

                Case("T-SET-25", "An invalid PEPPERX_MODE is refused", () =>
                {
                    WithEnv("PEPPERX_MODE", "Hybrid", () =>
                    {
                        Check.Throws<ArgumentException>(() => SettingsManager.ApplyEnvironmentOverrides(new PepperXSettings()), "refused");
                    });
                }),

                Case("T-SET-26", "PEPPERX_MEMORY_MAX_BYTES overrides the limit and refuses non-numbers", () =>
                {
                    WithEnv("PEPPERX_MEMORY_MAX_BYTES", "1073741824", () =>
                    {
                        PepperXSettings s = new PepperXSettings();
                        SettingsManager.ApplyEnvironmentOverrides(s);
                        Check.Equal(1073741824L, s.Storage.Memory.MaxMemoryBytes, "overridden");
                    });
                    WithEnv("PEPPERX_MEMORY_MAX_BYTES", "2g", () =>
                    {
                        Check.Throws<ArgumentException>(() => SettingsManager.ApplyEnvironmentOverrides(new PepperXSettings()), "refused");
                    });
                }),

                Case("T-SET-27", "PEPPERX_MEMORY_EVICTION_POLICY overrides the policy and refuses unknown names", () =>
                {
                    WithEnv("PEPPERX_MEMORY_EVICTION_POLICY", "ALLKEYS-LRU", () =>
                    {
                        PepperXSettings s = new PepperXSettings();
                        SettingsManager.ApplyEnvironmentOverrides(s);
                        Check.Equal("allkeys-lru", s.Storage.Memory.EvictionPolicy, "overridden");
                    });
                    WithEnv("PEPPERX_MEMORY_EVICTION_POLICY", "lru", () =>
                    {
                        Check.Throws<ArgumentException>(() => SettingsManager.ApplyEnvironmentOverrides(new PepperXSettings()), "refused");
                    });
                }),

                Case("T-SET-28", "Keyspace flags normalize to Redis 8.12.1's canonical order", () =>
                {
                    Check.Equal("g$lshzxetd", KeyspaceEventFlags.Normalize("dtexzhsl$g"), "classes in order");
                    Check.Equal("banocKEmSTIV", KeyspaceEventFlags.Normalize("VITSmEKconba"), "tail in order");
                    Check.Equal("g", KeyspaceEventFlags.Normalize("gg"), "duplicates collapse");
                    Check.Equal(String.Empty, KeyspaceEventFlags.Normalize(""), "empty is off");
                    RespSettings r = new RespSettings();
                    r.NotifyKeyspaceEvents = "Elg";
                    Check.Equal("glE", r.NotifyKeyspaceEvents, "setting stores the canonical form");
                }),

                Case("T-SET-29", "Keyspace flag A means g$lshzxetdba and excludes n, o, c, m, S, T, I, V", () =>
                {
                    Check.Equal("AKE", KeyspaceEventFlags.Normalize("KEA"), "A kept");
                    Check.Equal("A", KeyspaceEventFlags.Normalize("g$lshzxetdab"), "A recognized from its members");
                    Check.Equal("g$lshzxetdb", KeyspaceEventFlags.Normalize("g$lshzxetdb"), "without a it is not A");
                    Check.Equal("AnocKEmSTIV", KeyspaceEventFlags.Normalize("KEAmnocSTIV"), "A plus the rest");
                }),

                Case("T-SET-30", "Unknown keyspace flags are refused with Redis's message", () =>
                {
                    KeyspaceEventClassEnum flags;
                    Check.False(KeyspaceEventFlags.TryParse("Kf", out flags), "f refused");
                    Check.Throws<ArgumentException>(() => KeyspaceEventFlags.Normalize("Kq"), "Normalize throws");
                    PepperXSettings s = new PepperXSettings();
                    s.Resp.NotifyKeyspaceEvents = "Kz!";
                    string? error;
                    Check.False(s.Validate(out error), "settings refused");
                    Check.True(error != null && error.Contains("Ag$lshzxeKEtmdnocaSTIV", StringComparison.Ordinal), "Redis's text: " + error);
                }),

                Case("T-SET-31", "Flags without K or E, or with only K and E, publish nothing", () =>
                {
                    KeyspaceEventClassEnum flags;
                    KeyspaceEventFlags.TryParse("g$", out flags);
                    Check.False(KeyspaceEventFlags.IsActive(flags), "no channel");
                    KeyspaceEventFlags.TryParse("KE", out flags);
                    Check.False(KeyspaceEventFlags.IsActive(flags), "no class");
                    KeyspaceEventFlags.TryParse("Kx", out flags);
                    Check.True(KeyspaceEventFlags.IsActive(flags), "Kx is active");
                }),

                Case("T-SET-32", "A Memory settings file with no database connection fields loads as Memory mode", () =>
                {
                    string path = TempFile("{ \"Database\": { \"Type\": \"Memory\" }, \"Storage\": { \"Driver\": \"Memory\", \"Memory\": { \"MaxMemoryBytes\": 268435456, \"EvictionPolicy\": \"allkeys-lru\" } } }");
                    try
                    {
                        PepperXSettings s = SettingsManager.Load(path);
                        string? error;
                        Check.True(s.Validate(out error), "valid: " + error);
                        Check.Equal(ServerModeEnum.Memory, s.GetMode(), "Memory mode");
                        Check.Equal(268435456L, s.Storage.Memory.MaxMemoryBytes, "limit");
                        Check.Equal(EvictionPolicyEnum.AllKeysLru, s.Storage.Memory.GetEvictionPolicy(), "policy");
                    }
                    finally
                    {
                        File.Delete(path);
                    }
                }),

                Case("UnreadableFile", "A settings file that does not parse is refused with its name and the place", () =>
                {
                    string path = TempFile("{ \"Storage\": { \"Driver\": \"Tape\" } }");
                    try
                    {
                        SettingsManager.Load(path);
                        throw new Exception("it was accepted");
                    }
                    catch (ArgumentException e)
                    {
                        Check.True(e.Message.Contains(path, StringComparison.Ordinal) && e.Message.Contains("Storage.Driver", StringComparison.Ordinal), e.Message);
                    }
                    finally
                    {
                        File.Delete(path);
                    }
                }),

                Case("T-SET-33", "A v0.1.4 settings file loads as Durable mode with every new setting at its default, and starts once its driver is Distributed", () =>
                {
                    string path = TempFile("{ \"Database\": { \"Type\": \"Postgresql\", \"Hostname\": \"db\" }, \"Storage\": { \"Driver\": \"Disk\", \"Disk\": { \"RootDirectory\": \"./data/extents\" }, \"MaxObjectBytes\": 5368709120 }, \"Resp\": { \"Port\": 6379, \"CasRetryCount\": 8 } }");
                    try
                    {
                        PepperXSettings s = SettingsManager.Load(path);
                        string? error;
                        Check.False(s.Validate(out error), "Disk is refused");
                        s.Storage.Driver = StorageDriverTypeEnum.Distributed;
                        Check.True(s.Validate(out error), "valid: " + error);
                        Check.Equal(ServerModeEnum.Durable, s.GetMode(), "Durable");
                        Check.Equal(5, s.Storage.StructuredSnapshotDelaySeconds, "snapshot default");
                        Check.Equal("noeviction", s.Storage.Memory.EvictionPolicy, "memory block defaulted");
                        Check.Equal(String.Empty, s.Resp.NotifyKeyspaceEvents, "notifications off");
                    }
                    finally
                    {
                        File.Delete(path);
                    }
                }),

                Case("T-SET-34", "Every new field survives a JSON round-trip", () =>
                {
                    string path = Path.Combine(Path.GetTempPath(), "pepperx-mode-" + Guid.NewGuid().ToString("N") + ".json");
                    try
                    {
                        PepperXSettings s = new PepperXSettings();
                        s.SetMode(ServerModeEnum.Memory);
                        s.Storage.Memory.MaxMemoryBytes = 536870912L;
                        s.Storage.Memory.EvictionPolicy = "volatile-ttl";
                        s.Storage.Memory.EvictionSampleSize = 10;
                        s.Storage.Memory.MaxObjectBytes = 1048576L;
                        s.Storage.Memory.ActiveExpiryIntervalMs = 250;
                        s.Storage.Memory.ActiveExpirySampleSize = 40;
                        s.Storage.Memory.LockStripes = 256;
                        s.Storage.StructuredSnapshotDelaySeconds = 0;
                        s.Storage.MaxStructuredWriteBytes = 2048L;
                        s.Storage.MaxRenderMembers = 50;
                        s.Storage.MaxJsonDocumentBytes = 4096L;
                        s.Storage.VectorExactScanThreshold = 7;
                        s.Resp.NotifyKeyspaceEvents = "KEA";
                        s.Resp.MaxTransactionCommands = 11;
                        s.Resp.MaxSubscriptionsPerConnection = 12;
                        s.Resp.PubSubOutputBufferBytes = 2097152L;
                        s.Resp.StreamNodeMaxEntries = 13;
                        s.RequestHistory.MemoryMaxEntries = 14;
                        SettingsManager.Save(s, path);

                        PepperXSettings l = SettingsManager.Load(path);
                        Check.Equal(ServerModeEnum.Memory, l.GetMode(), "mode");
                        Check.Equal(536870912L, l.Storage.Memory.MaxMemoryBytes, "MaxMemoryBytes");
                        Check.Equal("volatile-ttl", l.Storage.Memory.EvictionPolicy, "EvictionPolicy");
                        Check.Equal(10, l.Storage.Memory.EvictionSampleSize, "EvictionSampleSize");
                        Check.Equal(1048576L, l.Storage.Memory.MaxObjectBytes, "Memory.MaxObjectBytes");
                        Check.Equal(250, l.Storage.Memory.ActiveExpiryIntervalMs, "ActiveExpiryIntervalMs");
                        Check.Equal(40, l.Storage.Memory.ActiveExpirySampleSize, "ActiveExpirySampleSize");
                        Check.Equal(256, l.Storage.Memory.LockStripes, "LockStripes");
                        Check.Equal(0, l.Storage.StructuredSnapshotDelaySeconds, "StructuredSnapshotDelaySeconds");
                        Check.Equal(2048L, l.Storage.MaxStructuredWriteBytes, "MaxStructuredWriteBytes");
                        Check.Equal(50, l.Storage.MaxRenderMembers, "MaxRenderMembers");
                        Check.Equal(4096L, l.Storage.MaxJsonDocumentBytes, "MaxJsonDocumentBytes");
                        Check.Equal(7, l.Storage.VectorExactScanThreshold, "VectorExactScanThreshold");
                        Check.Equal("AKE", l.Resp.NotifyKeyspaceEvents, "NotifyKeyspaceEvents");
                        Check.Equal(11, l.Resp.MaxTransactionCommands, "MaxTransactionCommands");
                        Check.Equal(12, l.Resp.MaxSubscriptionsPerConnection, "MaxSubscriptionsPerConnection");
                        Check.Equal(2097152L, l.Resp.PubSubOutputBufferBytes, "PubSubOutputBufferBytes");
                        Check.Equal(13, l.Resp.StreamNodeMaxEntries, "StreamNodeMaxEntries");
                        Check.Equal(14, l.RequestHistory.MemoryMaxEntries, "MemoryMaxEntries");
                    }
                    finally
                    {
                        if (File.Exists(path)) File.Delete(path);
                    }
                }),

                Case("T-SET-35", "MemoryStorageSettings.Clone is a deep, independent copy", () =>
                {
                    MemoryStorageSettings a = new MemoryStorageSettings();
                    a.MaxMemoryBytes = 33554432L;
                    a.EvictionPolicy = "allkeys-random";
                    a.LockStripes = 128;
                    MemoryStorageSettings b = a.Clone();
                    Check.False(ReferenceEquals(a, b), "different instance");
                    Check.Equal(33554432L, b.MaxMemoryBytes, "limit copied");
                    Check.Equal("allkeys-random", b.EvictionPolicy, "policy copied");
                    Check.Equal(128, b.LockStripes, "stripes copied");
                    b.EvictionPolicy = "noeviction";
                    Check.Equal("allkeys-random", a.EvictionPolicy, "original unchanged");
                }),

                Case("T-SET-36", "Null blocks coalesce to defaults", () =>
                {
                    StorageSettings s = new StorageSettings();
                    s.Memory = null!;
                    Check.NotNull(s.Memory, "Memory block never null");
                    RespSettings r = new RespSettings();
                    r.NotifyKeyspaceEvents = null!;
                    Check.Equal(String.Empty, r.NotifyKeyspaceEvents, "null flags are off");
                    MemoryStorageSettings m = new MemoryStorageSettings();
                    m.EvictionPolicy = null!;
                    Check.Equal("noeviction", m.EvictionPolicy, "null policy is noeviction");
                }),

                Case("T-SET-37", "A limit of 0 derives 75% of available memory", () =>
                {
                    Check.Equal(6442450944L, MemoryStorageSettings.DeriveLimit(8589934592L), "75% of 8 GiB");
                    Check.Equal(16L * 1024 * 1024, MemoryStorageSettings.DeriveLimit(1024), "never below 16 MiB");
                    MemoryStorageSettings m = new MemoryStorageSettings();
                    long resolved = m.ResolveMaxMemoryBytes();
                    Check.True(resolved >= 16L * 1024 * 1024, "resolved from this machine: " + resolved);
                    m.MaxMemoryBytes = 33554432L;
                    Check.Equal(33554432L, m.ResolveMaxMemoryBytes(), "explicit limit wins");
                }),

                Case("T-SET-38", "StructuredSnapshotDelaySeconds 0 selects synchronous snapshots", () =>
                {
                    StorageSettings s = new StorageSettings();
                    Check.False(s.IsSynchronousSnapshot(), "default is debounced");
                    s.StructuredSnapshotDelaySeconds = 0;
                    Check.True(s.IsSynchronousSnapshot(), "0 is synchronous");
                }),

                Case("T-SET-39", "Resp.CasRetryCount still parses (it is obsolete and ignored)", () =>
                {
                    string path = TempFile("{ \"Resp\": { \"CasRetryCount\": 42 } }");
                    try
                    {
                        PepperXSettings s = SettingsManager.Load(path);
                        Check.Equal(42, s.Resp.CasRetryCount, "parsed");
                        string? error;
                        Check.True(s.Validate(out error), "valid: " + error);
                    }
                    finally
                    {
                        File.Delete(path);
                    }
                }),

                Case("T-SET-40", "Validation messages name the field", () =>
                {
                    PepperXSettings s = new PepperXSettings();
                    s.Storage.MaxObjectBytes = 4096;
                    s.Storage.Memory.MaxObjectBytes = 8192;
                    string? error;
                    Check.False(s.Validate(out error), "Memory.MaxObjectBytes above Storage.MaxObjectBytes");
                    Check.True(error != null && error.Contains("Storage.Memory.MaxObjectBytes", StringComparison.Ordinal) && error.Contains("Storage.MaxObjectBytes", StringComparison.Ordinal), "names both: " + error);

                    PepperXSettings t = new PepperXSettings();
                    t.Storage.Memory.MaxMemoryBytes = 16L * 1024 * 1024;
                    Check.True(t.Validate(out error), "a per-object limit above the memory limit is allowed, as in Redis: " + error);
                }),

                Case("T-SET-41", "The factories build the Memory storage and metadata drivers, sharing one store when given", () =>
                {
                    PepperXSettings s = Pair(StorageDriverTypeEnum.Memory, DatabaseTypeEnum.Memory);
                    using (MemoryStore store = new MemoryStore(s.Storage.Memory))
                    {
                        IExtentStorageDriver storage = ExtentStorageDriverFactory.Create(s.Storage, store);
                        Check.Equal(StorageDriverTypeEnum.Memory, storage.Type, "storage");
                        using (IMetadataDatabaseDriver metadata = MetadataDatabaseDriverFactory.Create(s.Database, null, store))
                        {
                            Check.Equal(DatabaseTypeEnum.Memory, metadata.DatabaseType, "metadata");
                            Check.True(((MemoryMetadataDatabaseDriver)metadata).Store == store, "shared store");
                        }
                    }

                    using (IMetadataDatabaseDriver owned = MetadataDatabaseDriverFactory.Create(s.Database))
                    {
                        Check.Equal(DatabaseTypeEnum.Memory, owned.DatabaseType, "metadata without a store");
                    }
                }),

                Case("FileProblems", "Misspelled names and values out of range in the settings file are named with the value that is used, and the process starts", () =>
                {
                    string path = TempFile("{ \"Databse\": { \"Password\": \"hunter2\" }, \"_Note\": 1, \"Rest\": { \"port\": 99999, \"Hostname\": \"127.0.0.1\" }, \"Storage\": { \"Distributed\": { \"RepairConcurrency\": 1000, \"Wibble\": true } }, \"Mcp\": { \"HttpPort\": 8103 } }");
                    string written = TempFile("{}");
                    try
                    {
                        List<string> problems = new List<string>();
                        PepperXSettings s = SettingsManager.Load(path, problems);
                        Check.Equal("Databse in the settings file is not a setting and is ignored. Did you mean Database?"
                            + "|Rest.port is 99999 in the settings file, which is not allowed. " + s.Rest.Port + " is used."
                            + "|Storage.Distributed.RepairConcurrency is 1000 in the settings file, which is not allowed. " + s.Storage.Distributed.RepairConcurrency + " is used."
                            + "|Storage.Distributed.Wibble in the settings file is not a setting and is ignored.", String.Join("|", problems), "problems");

                        File.Delete(written);
                        SettingsManager.Load(written);
                        problems.Clear();
                        SettingsManager.Load(written, problems);
                        Check.Equal(String.Empty, String.Join("|", problems), "the file with the defaults");
                    }
                    finally
                    {
                        File.Delete(path);
                        File.Delete(written);
                    }
                }),

                Case("McpHostname", "MCP listens on 127.0.0.1 by default, and PEPPERX_MCP_HOSTNAME changes it", () =>
                {
                    string path = TempFile("{ }");
                    try
                    {
                        Check.Equal("127.0.0.1", SettingsManager.Load(path).Mcp.Hostname, "default");
                        Environment.SetEnvironmentVariable("PEPPERX_MCP_HOSTNAME", "*");
                        Check.Equal("*", SettingsManager.Load(path).Mcp.Hostname, "variable");
                    }
                    finally
                    {
                        Environment.SetEnvironmentVariable("PEPPERX_MCP_HOSTNAME", null);
                        File.Delete(path);
                    }
                }),

                Case("S3AccessEnvironment", "PEPPERX_S3_ALLOW_ANONYMOUS, _BEHIND_WARDEN, _STATIC_ACCESS_KEY, and _STATIC_SECRET_KEY; a misspelled boolean is refused", () =>
                {
                    PepperXSettings s = new PepperXSettings();
                    Check.False(s.S3.BehindWarden, "S3.BehindWarden defaults to false");
                    Check.False(s.S3.UsesDefaultSecret, "an anonymous node does not use the secret");
                    WithEnv("PEPPERX_S3_ALLOW_ANONYMOUS", "false", () => SettingsManager.ApplyEnvironmentOverrides(s));
                    Check.False(s.S3.AllowAnonymous, "S3.AllowAnonymous");
                    Check.True(s.S3.UsesDefaultSecret, "signed requests with the default secret");
                    WithEnv("PEPPERX_S3_STATIC_ACCESS_KEY", "ak", () => WithEnv("PEPPERX_S3_STATIC_SECRET_KEY", "sk", () => WithEnv("PEPPERX_S3_BEHIND_WARDEN", "true", () => SettingsManager.ApplyEnvironmentOverrides(s))));
                    Check.Equal("ak/sk", s.S3.StaticAccessKey + "/" + s.S3.StaticSecretKey, "static keys");
                    Check.True(s.S3.BehindWarden, "S3.BehindWarden");
                    Check.False(s.S3.UsesDefaultSecret, "a secret of its own");
                    bool refused = false;
                    try
                    {
                        WithEnv("PEPPERX_S3_ALLOW_ANONYMOUS", "fasle", () => SettingsManager.ApplyEnvironmentOverrides(new PepperXSettings()));
                    }
                    catch (Exception ex)
                    {
                        refused = ex.Message.Contains("PEPPERX_S3_ALLOW_ANONYMOUS", StringComparison.Ordinal);
                    }

                    Check.True(refused, "a misspelled value is refused by name, not read as anonymous");
                }),

                Case("SslRefused", "Rest.Ssl and S3.Ssl true are refused with an error that names the setting and where to terminate TLS", () =>
                {
                    RestSettings rest = new RestSettings { Ssl = true };
                    Check.False(rest.Validate(out string? error), "Rest.Ssl");
                    Check.True(error!.Contains("Rest.Ssl", StringComparison.Ordinal) && error.Contains("load balancer", StringComparison.Ordinal), error);
                    S3Settings s3 = new S3Settings { Ssl = true };
                    Check.False(s3.Validate(out error), "S3.Ssl");
                    Check.True(error!.Contains("S3.Ssl", StringComparison.Ordinal), error);
                    s3.Enabled = false;
                    Check.True(s3.Validate(out error), "a disabled listener is not checked: " + error);
                })
            };

            return new TestSuiteDescriptor(Suite, "Mode and v0.2.0 settings", cases);
        }

        private static TestCaseDescriptor Case(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        private static PepperXSettings Pair(StorageDriverTypeEnum driver, DatabaseTypeEnum database)
        {
            PepperXSettings s = new PepperXSettings();
            s.Storage.Driver = driver;
            s.Database.Type = database;
            return s;
        }

        private static void WithEnv(string name, string value, Action body)
        {
            string? prior = Environment.GetEnvironmentVariable(name);
            try
            {
                Environment.SetEnvironmentVariable(name, value);
                body();
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, prior);
            }
        }

        private static string TempFile(string json)
        {
            string path = Path.Combine(Path.GetTempPath(), "pepperx-mode-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(path, json);
            return path;
        }
    }
}

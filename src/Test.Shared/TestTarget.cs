namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Memory;
    using PepperX.Core.Memory;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Memory;
    using Touchstone.Core;

    /// <summary>
    /// Helpers for running a suite per target (D26): suite naming and Memory store and driver construction.
    /// </summary>
    public static class TestTarget
    {
        private static readonly AsyncLocal<TestTargetEnum> _Current = new AsyncLocal<TestTargetEnum>();

        /// <summary>
        /// Both targets, Durable first.
        /// </summary>
        public static TestTargetEnum[] All
        {
            get
            {
                return new TestTargetEnum[] { TestTargetEnum.Durable, TestTargetEnum.Memory };
            }
        }

        /// <summary>
        /// The target the running test case is on. Durable unless the case runs inside a suite retargeted with
        /// <see cref="Retarget"/>; shared helpers (<see cref="SharedServer"/>, <see cref="RestTestServer"/>,
        /// <see cref="DbTest.StackCase"/>) read it to pick their backing store.
        /// </summary>
        public static TestTargetEnum Current
        {
            get
            {
                return _Current.Value;
            }
        }

        /// <summary>
        /// Run a body with <see cref="Current"/> set to a target (for cases that cover both targets in one case).
        /// The setting does not leak to the caller.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="body">Body.</param>
        /// <returns>Task.</returns>
        public static async Task RunAsAsync(TestTargetEnum target, Func<Task> body)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            _Current.Value = target;
            await body().ConfigureAwait(false);
        }

        /// <summary>
        /// Run every case of a Durable suite on another target: the suite id gains the target suffix, display
        /// names the target prefix, and each body runs with <see cref="Current"/> set. A case whose reason is in
        /// <paramref name="skips"/> is skipped on that target with the reason given.
        /// </summary>
        /// <param name="suite">Suite built for Durable.</param>
        /// <param name="target">Target.</param>
        /// <param name="skips">Case id to skip reason on this target, or null.</param>
        /// <returns>The retargeted suite, or <paramref name="suite"/> itself for Durable.</returns>
        public static TestSuiteDescriptor Retarget(TestSuiteDescriptor suite, TestTargetEnum target, IReadOnlyDictionary<string, string>? skips = null)
        {
            if (suite == null) throw new ArgumentNullException(nameof(suite));
            if (target == TestTargetEnum.Durable) return suite;

            string suiteId = SuiteId(suite.SuiteId, target);
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (TestCaseDescriptor original in suite.Cases)
            {
                string? skip = original.SkipReason;
                if (String.Equals(skip, "PostgreSQL test database unavailable", StringComparison.Ordinal)) skip = null;
                string? targetSkip;
                if (skips != null && skips.TryGetValue(original.CaseId, out targetSkip)) skip = targetSkip;

                TestCaseDescriptor inner = original.IsSkipped ? original.WithoutSkip() : original;
                TestCaseDescriptor copy = new TestCaseDescriptor(suiteId, original.CaseId, DisplayName(original.DisplayName, target), async ct =>
                {
                    _Current.Value = target;
                    await TestExecutor.ExecuteCaseAsync(inner, null, ct).ConfigureAwait(false);
                }, original.Tags, skip);
                cases.Add(copy);
            }

            Func<System.Threading.CancellationToken, ValueTask>? before = null;
            if (suite.BeforeSuiteAsync != null)
            {
                Func<System.Threading.CancellationToken, ValueTask> hook = suite.BeforeSuiteAsync;
                before = async ct =>
                {
                    _Current.Value = target;
                    await hook(ct).ConfigureAwait(false);
                };
            }

            Func<System.Threading.CancellationToken, ValueTask>? after = null;
            if (suite.AfterSuiteAsync != null)
            {
                Func<System.Threading.CancellationToken, ValueTask> hook = suite.AfterSuiteAsync;
                after = async ct =>
                {
                    _Current.Value = target;
                    await hook(ct).ConfigureAwait(false);
                };
            }

            return new TestSuiteDescriptor(suiteId, DisplayName(suite.DisplayName, target), cases, before, after);
        }

        /// <summary>
        /// The suite identifier for a target: the base identifier for Durable (so existing identifiers are
        /// stable) and the base identifier with a <c>Memory</c> suffix for Memory.
        /// </summary>
        /// <param name="baseId">Base suite identifier.</param>
        /// <param name="target">Target.</param>
        /// <returns>Suite identifier.</returns>
        public static string SuiteId(string baseId, TestTargetEnum target)
        {
            return target == TestTargetEnum.Durable ? baseId : baseId + "Memory";
        }

        /// <summary>
        /// A display name tagged with the target.
        /// </summary>
        /// <param name="name">Display name.</param>
        /// <param name="target">Target.</param>
        /// <returns>Display name.</returns>
        public static string DisplayName(string name, TestTargetEnum target)
        {
            return target == TestTargetEnum.Durable ? name : "[Memory] " + name;
        }

        /// <summary>
        /// Build a Memory store with an explicit limit and policy.
        /// </summary>
        /// <param name="maxMemoryBytes">Memory limit (clamped to at least 16 MiB by the settings).</param>
        /// <param name="policy">Eviction policy name.</param>
        /// <param name="clock">Clock, or null for the system clock.</param>
        /// <param name="maxObjectBytes">Largest string, or 0 for the default.</param>
        /// <returns>The store.</returns>
        public static MemoryStore NewStore(long maxMemoryBytes = 256L * 1024 * 1024, string policy = "noeviction", IMemoryClock? clock = null, long maxObjectBytes = 0)
        {
            MemoryStorageSettings settings = new MemoryStorageSettings
            {
                MaxMemoryBytes = maxMemoryBytes,
                EvictionPolicy = policy
            };
            if (maxObjectBytes > 0) settings.MaxObjectBytes = maxObjectBytes;
            return new MemoryStore(settings, clock);
        }

        /// <summary>
        /// Build a Memory metadata driver that owns a store.
        /// </summary>
        /// <param name="store">Store (disposed with the driver).</param>
        /// <returns>The driver.</returns>
        public static MemoryMetadataDatabaseDriver NewMemoryMetadata(MemoryStore store)
        {
            return new MemoryMetadataDatabaseDriver(store, true);
        }

        /// <summary>
        /// Build and initialize a Memory storage driver over a store.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The driver.</returns>
        public static async Task<MemoryExtentStorageDriver> NewMemoryStorageAsync(MemoryStore store, CancellationToken token = default)
        {
            MemoryExtentStorageDriver driver = new MemoryExtentStorageDriver(store);
            await driver.InitializeAsync(token).ConfigureAwait(false);
            return driver;
        }

        /// <summary>
        /// Build an initialized storage driver for a target: a disk driver over <paramref name="root"/>, or a
        /// Memory driver over a new store.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="root">Disk root (ignored for Memory).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The driver.</returns>
        public static async Task<IExtentStorageDriver> NewStorageAsync(TestTargetEnum target, string root, CancellationToken token = default)
        {
            if (target == TestTargetEnum.Memory) return await NewMemoryStorageAsync(NewStore(), token).ConfigureAwait(false);
            return await StorageTestHelper.NewDriverAsync(root, token).ConfigureAwait(false);
        }
    }
}

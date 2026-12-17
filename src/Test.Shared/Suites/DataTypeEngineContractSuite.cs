namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Bits;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Geo;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.DataTypes.HyperLogLogs;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.DataTypes.Lists;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.DataTypes.Vectors;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-ENG: the shared contract every <see cref="IDataTypeEngine"/> (Memory, M6; Durable, M8) must meet. One case
    /// per engine operation (T-ENG-001 onward, in interface order), each a script of RESP-style commands run
    /// through <c>DataTypeCommandParser</c> and the engine in RESP3, with the exact wire reply (or Redis error text)
    /// captured from the reference Redis 8.12.1. Cases that cannot be compared with a shared Redis (FLUSHDB,
    /// DBSIZE, RANDOMKEY, MOVE, MEMORY USAGE, and the typed value and transaction operations) are engine-only and
    /// say why. Two cases run without an engine: T-ENG-000a checks that every operation has a case, and
    /// T-ENG-000b replays every Redis-validated script against the reference Redis.
    /// </summary>
    public static class DataTypeEngineContractSuite
    {
        #region Public-Members

        /// <summary>Skip reason for the engine cases while no engine exists.</summary>
        public const string NeedsEngine = "Needs an engine (M6 and M8)";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <param name="engineFactory">Creates a fresh, empty engine for each case, or null to skip the engine cases.</param>
        /// <param name="contextFactory">Creates each case's context, or null for database 0 of a 16-database map in RESP3.
        /// The reply protocol is forced to RESP3.</param>
        /// <param name="target">Engine name for the suite id and title (Memory, Durable).</param>
        /// <param name="before">Suite setup (the Durable target's database), or null.</param>
        /// <param name="after">Suite teardown, or null.</param>
        /// <param name="skipReason">When set, every engine case is skipped with this reason (target unavailable).</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(Func<IDataTypeEngine>? engineFactory = null, Func<DataTypeContext>? contextFactory = null, string target = "Memory",
            Func<CancellationToken, ValueTask>? before = null, Func<CancellationToken, ValueTask>? after = null, string? skipReason = null)
        {
            string suite = target == "Memory" ? "DataTypeEngineContract" : "DataTypeEngineContract" + target;
            List<EngineCase> engineCases = AllCases();
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(new TestCaseDescriptor(suite, "T-ENG-000a", "every IDataTypeEngine operation has a case", _ =>
            {
                CheckCoverage(engineCases);
                return Task.CompletedTask;
            }));

            if (!RedisReference.IsAvailable())
            {
                cases.Add(new TestCaseDescriptor(suite, "T-ENG-000b", "expectations match the reference Redis", _ => Task.CompletedTask, skipReason: RedisReference.SkipReason));
            }
            else
            {
                cases.Add(new TestCaseDescriptor(suite, "T-ENG-000b", "expectations match the reference Redis", _ => CheckReferenceAsync(engineCases)));
            }

            foreach (EngineCase engineCase in engineCases)
            {
                EngineCase c = engineCase;
                if (engineFactory == null || skipReason != null)
                {
                    cases.Add(new TestCaseDescriptor(suite, c.Id, c.Name, _ => Task.CompletedTask, skipReason: skipReason ?? NeedsEngine));
                    continue;
                }
                cases.Add(new TestCaseDescriptor(suite, c.Id, c.Name, async _ =>
                {
                    using (IDataTypeEngine engine = engineFactory())
                    {
                        DataTypeContext context = contextFactory != null ? contextFactory() : EngineScript.DefaultContext();
                        await EngineScript.RunEngineAsync(c, engine, context, CancellationToken.None).ConfigureAwait(false);
                    }
                }));
            }

            if (skipReason != null) return new TestSuiteDescriptor(suite, "Data type engine contract (T-ENG, " + target + ")", cases);
            return new TestSuiteDescriptor(suite, "Data type engine contract (T-ENG, " + target + ")", cases, before, after);
        }

        #endregion

        #region Private-Methods

        private static List<EngineCase> AllCases()
        {
            List<EngineCase> cases = new List<EngineCase>();
            StringEngineCases.Add(cases);
            BitEngineCases.Add(cases);
            HyperLogLogEngineCases.Add(cases);
            KeyEngineCases.Add(cases);
            HashEngineCases.Add(cases);
            ListEngineCases.Add(cases);
            SetEngineCases.Add(cases);
            SortedSetEngineCases.Add(cases);
            GeoEngineCases.Add(cases);
            StreamEngineCases.Add(cases);
            ValueEngineCases.Add(cases);
            TransactionEngineCases.Add(cases);
            JsonEngineCases.Add(cases);
            TimeSeriesEngineCases.Add(cases);
            BloomEngineCases.Add(cases);
            CuckooEngineCases.Add(cases);
            CountMinEngineCases.Add(cases);
            TopKEngineCases.Add(cases);
            TDigestEngineCases.Add(cases);
            VectorSetEngineCases.Add(cases);
            DumpEngineCases.Add(cases);
            SearchEngineCases.Add(cases);
            return cases;
        }

        private static List<Type> FamilyInterfaces()
        {
            return new List<Type>
            {
                typeof(IStringEngine),
                typeof(IBitEngine),
                typeof(IHyperLogLogEngine),
                typeof(IKeyEngine),
                typeof(IHashEngine),
                typeof(IListEngine),
                typeof(ISetEngine),
                typeof(ISortedSetEngine),
                typeof(IGeoEngine),
                typeof(IStreamEngine),
                typeof(IValueEngine),
                typeof(IDataTypeTransactionEngine),
                typeof(IJsonEngine),
                typeof(ITimeSeriesEngine),
                typeof(IBloomEngine),
                typeof(ICuckooEngine),
                typeof(ICountMinEngine),
                typeof(ITopKEngine),
                typeof(ITDigestEngine),
                typeof(IVectorSetEngine),
                typeof(PepperX.Core.DataTypes.Rdb.IDumpEngine),
                typeof(PepperX.Core.DataTypes.Search.ISearchEngine)
            };
        }

        /// <summary>
        /// Families whose cases are numbered in a group of their own (<c>T-ENG-&lt;GROUP&gt;-nn</c>) so families
        /// added in parallel do not collide on the shared numeric sequence. Several families may share a group;
        /// their operations are numbered in <see cref="FamilyInterfaces"/> order.
        /// </summary>
        private static Dictionary<Type, string> FamilyGroups()
        {
            return new Dictionary<Type, string>
            {
                { typeof(ITimeSeriesEngine), "TS" },
                { typeof(IBloomEngine), "PRB" },
                { typeof(ICuckooEngine), "PRB" },
                { typeof(ICountMinEngine), "PRB" },
                { typeof(ITopKEngine), "PRB" },
                { typeof(ITDigestEngine), "PRB" },
                { typeof(IVectorSetEngine), "VEC" },
                { typeof(PepperX.Core.DataTypes.Rdb.IDumpEngine), "RDB" },
                { typeof(PepperX.Core.DataTypes.Search.ISearchEngine), "FTS" }
            };
        }

        private static List<string> DeclaredOperations(Type family)
        {
            List<MethodInfo> declared = new List<MethodInfo>();
            foreach (MethodInfo m in family.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (!m.IsSpecialName) declared.Add(m);
            }
            declared.Sort((a, b) => a.MetadataToken.CompareTo(b.MetadataToken));
            List<string> names = new List<string>();
            foreach (MethodInfo m in declared) names.Add(m.Name);
            return names;
        }

        private static void CheckCoverage(List<EngineCase> all)
        {
            List<Type> families = FamilyInterfaces();
            foreach (Type t in typeof(IDataTypeEngine).GetInterfaces())
            {
                if (t == typeof(IDisposable)) continue;
                // Scripts run commands of the other families; MemoryScriptEngineSuite and DurableScriptSuite test them.
                if (t == typeof(PepperX.Core.Scripting.IScriptEngine)) continue;
                Check.True(families.Contains(t), "IDataTypeEngine composes " + t.Name + ", which the suite does not cover");
            }
            foreach (Type t in families) Check.True(typeof(IDataTypeEngine).IsAssignableFrom(t) || t.IsAssignableFrom(typeof(IDataTypeEngine)), t.Name + " is part of IDataTypeEngine");

            // One rule: families outside FamilyGroups() share the numeric series T-ENG-001, T-ENG-002, ... (with
            // lettered inserts such as T-ENG-044a); each group numbers its own cases T-ENG-<GROUP>-01,
            // T-ENG-<GROUP>-02, ... Either way there is one case per operation, in interface order, and operation
            // names are unique within a series.
            Dictionary<Type, string> groupOf = FamilyGroups();
            List<string> seriesOrder = new List<string>();
            Dictionary<string, List<string>> operations = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            seriesOrder.Add(String.Empty);
            operations[String.Empty] = new List<string>();
            foreach (Type t in families)
            {
                string series = groupOf.ContainsKey(t) ? groupOf[t] : String.Empty;
                if (!operations.ContainsKey(series))
                {
                    seriesOrder.Add(series);
                    operations[series] = new List<string>();
                }
                foreach (string name in DeclaredOperations(t))
                {
                    Check.True(!operations[series].Contains(name), "operation names are unique: " + name);
                    operations[series].Add(name);
                }
            }

            Dictionary<string, List<EngineCase>> cases = new Dictionary<string, List<EngineCase>>(StringComparer.Ordinal);
            foreach (string series in seriesOrder) cases[series] = new List<EngineCase>();
            foreach (EngineCase c in all)
            {
                string[] parts = c.Id.Split('-');
                string series = parts.Length == 4 ? parts[2] : String.Empty;
                Check.True(parts.Length == 3 || parts.Length == 4, c.Id + " is T-ENG-nnn or T-ENG-<GROUP>-nn");
                Check.True(cases.ContainsKey(series), c.Id + " belongs to a known case group");
                if (cases.ContainsKey(series)) cases[series].Add(c);
            }

            foreach (string series in seriesOrder)
            {
                List<string> methods = operations[series];
                List<EngineCase> mine = cases[series];
                string label = series.Length == 0 ? "numeric series" : "group " + series;
                Check.Equal(methods.Count, mine.Count, label + ": one case per operation (" + methods.Count + " operations)");
                int number = 0;
                char suffix = 'a';
                for (int i = 0; i < mine.Count && i < methods.Count; i++)
                {
                    // In the numeric series, an operation added after the numbering was published takes the previous
                    // number plus a letter (T-ENG-044a, T-ENG-086a, ...), so later ids do not move.
                    string id;
                    if (series.Length > 0)
                    {
                        id = "T-ENG-" + series + "-" + (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                    }
                    else if (mine[i].Id.Length == "T-ENG-000a".Length && number > 0)
                    {
                        id = "T-ENG-" + number.ToString("000", System.Globalization.CultureInfo.InvariantCulture) + suffix;
                        suffix++;
                    }
                    else
                    {
                        number++;
                        suffix = 'a';
                        id = "T-ENG-" + number.ToString("000", System.Globalization.CultureInfo.InvariantCulture);
                    }
                    Check.Equal(id, mine[i].Id, label + ": case ids are sequential");
                    Check.Equal(methods[i], mine[i].Method, id + " covers the operation in interface order");
                    Check.True(mine[i].Steps.Count > 0 || mine[i].TypedBody != null, id + " has steps or a typed body");
                    Check.True(mine[i].IsRedisValidated() || !String.IsNullOrEmpty(mine[i].EngineOnlyReason), id + " is Redis-validated or says why not");
                    foreach (string key in mine[i].GetKeys()) Check.True(key.StartsWith(mine[i].Prefix, StringComparison.Ordinal), id + " key prefix");
                }
            }
        }

        private static async Task CheckReferenceAsync(List<EngineCase> cases)
        {
            List<string> failures = new List<string>();
            int validated = 0;
            using (RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, CancellationToken.None).ConfigureAwait(false))
            {
                string hello = await redis.CommandAsync("HELLO", "3").ConfigureAwait(false);
                Check.True(hello.StartsWith("%", StringComparison.Ordinal), "HELLO 3");
                Check.Equal("+OK\r\n", await redis.CommandAsync("SELECT", "15").ConfigureAwait(false), "SELECT 15");
                foreach (EngineCase c in cases)
                {
                    if (!c.IsRedisValidated()) continue;
                    validated++;
                    string? problem = await EngineScript.RunRedisAsync(redis, c).ConfigureAwait(false);
                    if (problem != null) failures.Add(problem);
                }
            }
            Check.True(validated > 0, "some cases are Redis-validated");
            Check.True(failures.Count == 0, failures.Count + " of " + validated + " cases differ from the reference Redis:\n" + String.Join("\n", failures));
        }

        #endregion
    }
}

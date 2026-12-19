namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Serialization;

    /// <summary>
    /// Turns the rounds of the script benchmark into one JSON document and one Markdown summary, and judges the
    /// performance targets of archive/EVAL_SUPPORT_PLAN.md. A target counts as met or missed only when the whole 95% interval
    /// is on that side of the limit; otherwise it is not decided.
    /// </summary>
    public static class ScriptReport
    {
        #region Private-Members

        private const string _Throughput = "throughput";
        private const double _RegressionLimit = 0.98;
        private const double _NeighborLimit = 1.05;
        private const int _MinimumRounds = 5;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write the report.
        /// </summary>
        /// <param name="options">Options: input directory, results and Markdown paths; or a group, the path for its
        /// imprecise workloads, and the precision.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>0 when a report was written, 2 without rounds.</returns>
        public static async Task<int> RunAsync(PerfOptions options, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (options.Input == null || !Directory.Exists(options.Input))
            {
                Console.WriteLine("--mode scripts-report needs --input with an existing directory.");
                return 2;
            }

            ScriptReportDocument report = new ScriptReportDocument { CreatedUtc = DateTime.UtcNow.ToString("o") };
            PepperXSerializer serializer = new PepperXSerializer();
            foreach (string file in Directory.GetFiles(options.Input, "round-*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                report.Rounds.Add(serializer.DeserializeJson<ScriptBenchRound>(await File.ReadAllTextAsync(file, token).ConfigureAwait(false)));
            }
            await ReadFactsAsync(Path.Combine(options.Input, "facts.txt"), report, token).ConfigureAwait(false);
            Compare(report);

            if (options.Imprecise != null)
            {
                // Only the width of the interval decides, never the ratio: stopping when the result looks good would bias it.
                List<string> names = report.Comparisons
                    .Where(c => c.Group == options.Group && c.Figure == _Throughput && c.Subject.EndsWith(" on after", StringComparison.Ordinal))
                    .Where(c => !c.HalfWidthPercent.HasValue || c.HalfWidthPercent.Value > options.PrecisionPercent)
                    .Select(c => c.Subject.Substring(0, c.Subject.IndexOf(' ')))
                    .Distinct().ToList();
                await File.WriteAllTextAsync(options.Imprecise, String.Join(",", names), token).ConfigureAwait(false);
                return 0;
            }
            if (report.Rounds.Count == 0)
            {
                Console.WriteLine("No round in " + options.Input + ".");
                return 2;
            }

            FindProblems(report);
            Judge(report);
            if (options.ResultsPath != null) await ScriptBench.WriteAsync(options.ResultsPath, report, token).ConfigureAwait(false);
            string markdown = Markdown(report);
            if (options.Markdown != null) await File.WriteAllTextAsync(options.Markdown, markdown, token).ConfigureAwait(false);
            Console.WriteLine(markdown);
            return 0;
        }

        #endregion

        #region Private-Methods-Analysis

        private static async Task ReadFactsAsync(string path, ScriptReportDocument report, CancellationToken token)
        {
            if (!File.Exists(path)) return;
            foreach (string line in await File.ReadAllLinesAsync(path, token).ConfigureAwait(false))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq);
                if (key == "problem") report.Problems.Add(line.Substring(eq + 1));
                else report.Facts[key] = line.Substring(eq + 1);
            }
        }

        private static void Compare(ScriptReportDocument report)
        {
            foreach (string mode in new[] { "memory", "durable" })
            {
                string regression = mode + "-regression";
                foreach (string workload in Workloads(report, regression))
                {
                    Add(report, regression, workload, "before-again", workload, _Throughput, "before");
                    Add(report, regression, workload, "after", workload, _Throughput, "before", "before-again");
                    Add(report, regression, workload, "after-off", workload, _Throughput, "before", "before-again");
                    Add(report, regression, workload, "after", workload, _Throughput, "after-off");
                    Add(report, regression, workload, "after", workload, "cpu per op", "before", "before-again");
                }
            }

            string memory = "memory-scripts";
            foreach (string workload in Workloads(report, memory))
            {
                Add(report, memory, workload, "shared", workload, _Throughput, "redis");
                Add(report, memory, workload, "exclusive", workload, _Throughput, "redis");
                Add(report, memory, workload, "shared", workload, _Throughput, "exclusive");
            }

            List<string> all = new List<string> { memory, "durable-scripts" };
            foreach (string group in all)
            {
                foreach (string arm in group == memory ? new[] { "shared", "exclusive", "redis" } : new[] { "after" })
                {
                    Add(report, group, "script-cad-eval", arm, "script-cad-evalsha", _Throughput, arm);
                    Add(report, group, "script-cad-fcall", arm, "script-cad-evalsha", _Throughput, arm);
                    Add(report, group, "script-cmds-5", arm, "multi-cmds-5", _Throughput, arm);
                    Add(report, group, "script-cmds-20", arm, "multi-cmds-20", _Throughput, arm);
                    foreach (string neighbor in new[] { "script-neighbor-shared", "script-neighbor-exclusive", "script-neighbor-other-db" })
                    {
                        Add(report, group, neighbor, arm, "script-neighbor-idle", "p50", arm);
                        Add(report, group, neighbor, arm, "script-neighbor-idle", "p99", arm);
                    }
                }
            }
        }

        private static List<string> Workloads(ScriptReportDocument report, string group)
        {
            return report.Rounds.Where(r => r.Group == group).SelectMany(r => r.Runs).Select(r => r.Workload).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        private static void Add(ScriptReportDocument report, string group, string workload, string arm, string referenceWorkload, string figure, params string[] referenceArms)
        {
            List<double> subject = new List<double>();
            List<double> reference = new List<double>();
            foreach (ScriptBenchRound round in report.Rounds.Where(r => r.Group == group))
            {
                double? value = Value(round, workload, arm, figure);
                List<double?> others = referenceArms.Select(a => Value(round, referenceWorkload, a, figure)).ToList();
                if (!value.HasValue || others.Any(o => !o.HasValue)) continue;
                subject.Add(value.Value);
                reference.Add(Math.Exp(others.Average(o => Math.Log(o!.Value))));
            }
            if (subject.Count == 0) return;
            PairedComparison comparison = PairedComparison.Of(subject, reference);
            comparison.Group = group;
            comparison.Figure = figure;
            comparison.Subject = workload + " on " + arm;
            comparison.Reference = (referenceWorkload == workload ? String.Empty : referenceWorkload + " on ") + String.Join(" and ", referenceArms);
            report.Comparisons.Add(comparison);
        }

        private static double? Value(ScriptBenchRound round, string workload, string arm, string figure)
        {
            TargetRunResult? run = round.Runs.FirstOrDefault(r => r.Workload == workload && r.Target == arm);
            if (run == null || IsFailed(run)) return null;
            double? value;
            switch (figure)
            {
                case "p50": value = run.P50Ms; break;
                case "p99": value = run.P99Ms; break;
                case "cpu per op": value = run.CpuSecondsPerMillionOps; break;
                default: value = run.OpsPerSecond; break;
            }
            return value.HasValue && value.Value > 0 ? value : null;
        }

        private static bool IsFailed(TargetRunResult run)
        {
            return run.Errors > 0 || run.Operations == 0 || run.VerifyFailure != null;
        }

        private static PairedComparison? Find(ScriptReportDocument report, string group, string subject, string reference, string figure = _Throughput)
        {
            return report.Comparisons.FirstOrDefault(c => c.Group == group && c.Subject == subject && c.Reference == reference && c.Figure == figure);
        }

        private static void Judge(ScriptReportDocument report)
        {
            foreach (string mode in new[] { "memory", "durable" })
            {
                string group = mode + "-regression";
                foreach (string workload in Workloads(report, group))
                {
                    Minimum(report, "Existing benchmarks, scripting on but unused: within 2% of before", group, workload + " on after", "before and before-again", _RegressionLimit);
                }
                if (!Workloads(report, group).Any()) report.Targets.Add(new ScriptTargetResult { Target = "Existing benchmarks, scripting on but unused: within 2% of before", Evidence = group });
            }
            foreach (string workload in new[] { "script-cad-evalsha", "script-cad-mismatch" })
            {
                Minimum(report, "Compare-and-delete by SHA, Memory, many keys, shared path: at least 60% of Redis", "memory-scripts", workload + " on shared", "redis", 0.60);
                Minimum(report, "Same script, exclusive path: at least 25% of Redis", "memory-scripts", workload + " on exclusive", "redis", 0.25);
            }
            Minimum(report, "BullMQ add and process, Memory: at least 40% of Redis's jobs per second (P)", "memory-scripts", "script-bullmq on shared", "redis", 0.40);
            foreach (int commands in new[] { 5, 20 })
            {
                Minimum(report, "Script of N commands, Durable: no slower than MULTI with the same N commands, plus 10% (P)", "durable-scripts",
                    "script-cmds-" + commands + " on after", "multi-cmds-" + commands + " on after", 1 / 1.1);
            }
            JudgeLookups(report);
            foreach (string figure in new[] { "p50", "p99" })
            {
                Neighbor(report, "memory-scripts", "shared", figure);
                Neighbor(report, "durable-scripts", "after", figure);
            }
            report.Targets.Add(new ScriptTargetResult
            {
                Target = "Through Warden, after the first script on a connection: one extra swallowed reply at most",
                Evidence = "A count of replies, not a speed: Warden's test suites check it, this benchmark does not"
            });
        }

        private static void Minimum(ScriptReportDocument report, string target, string group, string subject, string reference, double limit)
        {
            PairedComparison? c = Find(report, group, subject, reference);
            ScriptTargetResult result = new ScriptTargetResult { Target = target, Evidence = group + ": " + subject + " against " + reference };
            if (c != null)
            {
                result.Rounds = c.Rounds;
                result.Measured = Percent(c.Ratio) + Interval(c) + ", limit " + Percent(limit);
                result.Verdict = Verdict(report, c, c.Low >= limit, c.High < limit);
            }
            report.Targets.Add(result);
        }

        private static void Neighbor(ScriptReportDocument report, string group, string arm, string figure)
        {
            PairedComparison? c = Find(report, group, "script-neighbor-other-db on " + arm, "script-neighbor-idle on " + arm, figure);
            ScriptTargetResult result = new ScriptTargetResult
            {
                Target = "Unrelated containers during a long script: no measurable change",
                Evidence = group + ": " + figure + " of script-neighbor-other-db against script-neighbor-idle on " + arm
            };
            if (c != null)
            {
                // "Measurable" needs a definition: slower by more than 5%, which the interval must show or exclude.
                result.Rounds = c.Rounds;
                result.Measured = Percent(c.Ratio) + Interval(c) + ", limit " + Percent(_NeighborLimit);
                result.Verdict = Verdict(report, c, c.High <= _NeighborLimit, c.Low > _NeighborLimit);
            }
            report.Targets.Add(result);
        }

        private static string Verdict(ScriptReportDocument report, PairedComparison comparison, bool isMet, bool isMissed)
        {
            // A verdict of an invalid pass would be quoted without the warning at the top of the report.
            if (!report.IsValid) return "not valid";
            if (comparison.Rounds < _MinimumRounds) return "not decided";
            return isMet ? "met" : isMissed ? "missed" : "not decided";
        }

        private static void JudgeLookups(ScriptReportDocument report)
        {
            List<ScriptRoundTripRow> rows = report.Rounds.SelectMany(r => r.RoundTrips).Where(r => r.Operation.StartsWith("EVALSHA", StringComparison.Ordinal)).ToList();
            ScriptTargetResult result = new ScriptTargetResult { Target = "EVALSHA on a cached script: no lookup in PostgreSQL", Evidence = "durable-roundtrips: statements that name the table scripts" };
            if (rows.Any())
            {
                long lookups = rows.Sum(r => r.ScriptTableStatements);
                result.Rounds = report.Rounds.Count(r => r.RoundTrips.Any());
                result.Measured = lookups.ToString(CultureInfo.InvariantCulture) + " in " + rows.Sum(r => r.Calls).ToString(CultureInfo.InvariantCulture) + " calls";
                result.Verdict = rows.Any(r => r.Errors > 0) ? "not decided" : lookups == 0 ? "met" : "missed";
            }
            report.Targets.Add(result);
        }

        private static void FindProblems(ScriptReportDocument report)
        {
            int failed = report.Rounds.SelectMany(r => r.Runs).Count(IsFailed) + report.Rounds.SelectMany(r => r.RoundTrips).Count(r => r.Errors > 0);
            if (failed > 0) report.Problems.Add(failed.ToString(CultureInfo.InvariantCulture) + " measurements had errors or failed their check; they are listed below and left out of the comparisons");
            if (!report.Facts.TryGetValue("finished", out string? finished) || finished != "true") report.Problems.Add("the pass did not run to its end");
            report.IsValid = report.Problems.Count == 0;
        }

        #endregion

        #region Private-Methods-Markdown

        private static string Markdown(ScriptReportDocument report)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("# Script benchmark (E13)\n\n");
            if (!report.IsValid)
            {
                sb.Append("> **These numbers are not valid and must not be published.**\n");
                sb.Append(">\n");
                foreach (string problem in report.Problems) sb.Append("> - ").Append(problem).Append('\n');
                sb.Append('\n');
            }
            sb.Append("The method is in `bench/README.md`, section Scripts. Ratios are geometric means over the rounds, with 95% intervals;\n");
            sb.Append("a round is one launch of the servers. A target is met or missed only when the whole interval is on one side of it.\n");

            sb.Append("\n## Targets\n\n| Target | Evidence | Measured | Rounds | Verdict |\n|---|---|---|---:|---|\n");
            foreach (ScriptTargetResult t in report.Targets) Row(sb, t.Target, t.Evidence, t.Measured, t.Rounds.ToString(CultureInfo.InvariantCulture), t.Verdict == "missed" ? "**missed**" : t.Verdict);

            foreach (string group in new[] { "memory-scripts", "durable-scripts" }) Throughput(sb, report, group);
            foreach (string group in new[] { "memory-regression", "durable-regression" }) Comparisons(sb, report, group, "Cost of scripting for ordinary commands: " + group + " (`before-again` against `before` is the same image twice: its distance from 100% is the noise)");
            Comparisons(sb, report, "memory-scripts", "Script comparisons, Memory mode");
            Comparisons(sb, report, "durable-scripts", "Script comparisons, Durable mode");
            RoundTrips(sb, report);

            List<ScriptBenchRound> withFailures = report.Rounds.Where(r => r.Runs.Any(IsFailed)).ToList();
            if (withFailures.Any())
            {
                sb.Append("\n## Failed measurements\n\n| Group | Round | Workload | Arm | Operations | Errors | Reason |\n|---|---:|---|---|---:|---:|---|\n");
                foreach (ScriptBenchRound round in withFailures)
                {
                    foreach (TargetRunResult r in round.Runs.Where(IsFailed))
                    {
                        Row(sb, round.Group, round.Round.ToString(CultureInfo.InvariantCulture), r.Workload, r.Target, r.Operations.ToString(CultureInfo.InvariantCulture),
                            r.Errors.ToString(CultureInfo.InvariantCulture), r.VerifyFailure ?? r.LastError ?? "no operations");
                    }
                }
            }

            sb.Append("\n## Machine, images, and options\n\n| Fact | Value |\n|---|---|\n");
            foreach (KeyValuePair<string, string> fact in report.Facts) Row(sb, fact.Key, fact.Value);
            return sb.ToString();
        }

        private static void Throughput(StringBuilder sb, ScriptReportDocument report, string group)
        {
            List<TargetRunResult> runs = report.Rounds.Where(r => r.Group == group).SelectMany(r => r.Runs).Where(r => !IsFailed(r)).ToList();
            if (!runs.Any()) return;
            sb.Append("\n## Medians: ").Append(group).Append("\n\n| Workload | Arm | Per second | p50 ms | p99 ms | p99.9 ms | Server cores | Rounds |\n|---|---|---:|---:|---:|---:|---:|---:|\n");
            foreach (IGrouping<string, TargetRunResult> workload in runs.GroupBy(r => r.Workload).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                foreach (IGrouping<string, TargetRunResult> arm in workload.GroupBy(r => r.Target).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    Row(sb, workload.Key, arm.Key, Number(Middle(arm.Select(r => r.OpsPerSecond)), "N0"), Number(Middle(arm.Select(r => r.P50Ms)), "F3"), Number(Middle(arm.Select(r => r.P99Ms)), "F3"),
                        Number(Middle(arm.Select(r => r.P999Ms)), "F3"), Number(Middle(arm.Select(r => r.ServerCores ?? 0)), "F2"), arm.Count().ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        private static void Comparisons(StringBuilder sb, ScriptReportDocument report, string group, string title)
        {
            List<PairedComparison> rows = report.Comparisons.Where(c => c.Group == group).ToList();
            if (!rows.Any()) return;
            sb.Append("\n## ").Append(title).Append("\n\n| Subject | Against | Figure | Ratio | 95% interval | Half width | Rounds | Rounds for 1% |\n|---|---|---|---:|---|---:|---:|---:|\n");
            foreach (PairedComparison c in rows)
            {
                Row(sb, c.Subject, c.Reference, c.Figure, Percent(c.Ratio), c.Low.HasValue && c.High.HasValue ? Percent(c.Low.Value) + " to " + Percent(c.High.Value) : "-",
                    c.HalfWidthPercent.HasValue ? Number(c.HalfWidthPercent.Value, "F1") + "%" : "-", c.Rounds.ToString(CultureInfo.InvariantCulture), c.RoundsForOnePercent?.ToString(CultureInfo.InvariantCulture) ?? "-");
            }
        }

        private static void RoundTrips(StringBuilder sb, ScriptReportDocument report)
        {
            List<ScriptRoundTripRow> rows = report.Rounds.SelectMany(r => r.RoundTrips).ToList();
            if (!rows.Any()) return;
            sb.Append("\n## Round trips to PostgreSQL per call, Durable mode\n\n| Call | Round trips | Statements | Lookups of scripts | Reads of function tables | p50 ms | Calls | Errors |\n|---|---:|---:|---:|---:|---:|---:|---:|\n");
            foreach (ScriptRoundTripRow r in rows)
            {
                Row(sb, r.Operation, Number(r.RoundTripsPerCall, "F2"), Number(r.StatementsPerCall, "F2"), r.ScriptTableStatements.ToString(CultureInfo.InvariantCulture),
                    r.FunctionTableStatements.ToString(CultureInfo.InvariantCulture), Number(r.P50Ms, "F2"), r.Calls.ToString(CultureInfo.InvariantCulture), r.Errors.ToString(CultureInfo.InvariantCulture));
            }
        }

        private static void Row(StringBuilder sb, params string[] cells)
        {
            sb.Append('|');
            foreach (string cell in cells) sb.Append(' ').Append(cell.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal)).Append(" |");
            sb.Append('\n');
        }

        private static double Middle(IEnumerable<double> values)
        {
            List<double> sorted = values.OrderBy(v => v).ToList();
            return sorted[(sorted.Count - 1) / 2];
        }

        private static string Interval(PairedComparison c)
        {
            return c.Low.HasValue && c.High.HasValue ? " (" + Percent(c.Low.Value) + " to " + Percent(c.High.Value) + ")" : String.Empty;
        }

        private static string Percent(double ratio)
        {
            return (100 * ratio).ToString("F1", CultureInfo.InvariantCulture) + "%";
        }

        private static string Number(double value, string format)
        {
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        #endregion
    }
}

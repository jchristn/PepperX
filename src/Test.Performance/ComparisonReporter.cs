namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Prints the per-run lines and the final PepperX versus Redis table.
    /// </summary>
    public static class ComparisonReporter
    {
        #region Public-Methods

        /// <summary>
        /// Print one run as it finishes.
        /// </summary>
        /// <param name="r">Result.</param>
        public static void RunLine(TargetRunResult r)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("  ").Append(r.Workload.PadRight(26)).Append(r.Target.PadRight(13)).Append(" run ").Append(r.Run);
            sb.Append(Num(r.OpsPerSecond, "F0").PadLeft(11)).Append("/s");
            sb.Append("  p50 ").Append(Ms(r.P50Ms)).Append("  p99 ").Append(Ms(r.P99Ms)).Append("  p99.9 ").Append(Ms(r.P999Ms));
            if (r.CpuSecondsPerMillionOps.HasValue) sb.Append("  cpu ").Append(Num(r.ServerCores ?? 0, "F2")).Append(" cores, ").Append(Num(r.CpuSecondsPerMillionOps.Value, "F1")).Append(" s/Mop");
            if (r.ProcessCpuMicrosecondsPerOp.HasValue) sb.Append("  proc cpu ").Append(Num(r.ProcessCpuMicrosecondsPerOp.Value, "F1")).Append(" us/op");
            if (r.ServerMemoryBytes.HasValue) sb.Append("  mem ").Append(Mib(r.ServerMemoryBytes)).Append(" MiB");
            if (r.AllocatedBytesPerOp.HasValue) sb.Append("  alloc/op ").Append(Num(r.AllocatedBytesPerOp.Value, "F0"));
            if (r.Errors > 0) sb.Append("  errors ").Append(r.Errors).Append(" (").Append(r.LastError).Append(')');
            if (r.VerifyFailure != null) sb.Append("  VERIFY: ").Append(r.VerifyFailure);
            foreach (KeyValuePair<string, double> m in r.Metrics) sb.Append("  ").Append(m.Key).Append(' ').Append(Num(m.Value, "0.##"));
            if (r.SetupSeconds >= 1) sb.Append("  setup ").Append(Num(r.SetupSeconds, "F1")).Append(" s");
            Console.WriteLine(sb.ToString());
        }

        /// <summary>
        /// Print the comparison table.
        /// </summary>
        /// <param name="rows">Rows.</param>
        public static void Table(IReadOnlyList<ComparisonRow> rows)
        {
            Console.WriteLine();
            string header =
                "Workload".PadRight(22) + "PepperX/s".PadLeft(11) + "Redis/s".PadLeft(11) + "Ratio".PadLeft(7) +
                "  PepperX p50/p99/p99.9 ms".PadRight(28) + "  Redis p50/p99/p99.9 ms".PadRight(26) +
                "Alloc/op".PadLeft(9) + "  GC0/1/2".PadRight(12) + "Mem MiB PX/R".PadLeft(14) + "  Target".PadRight(22) + "  Verdict";
            Console.WriteLine(header);
            Console.WriteLine(new string('-', header.Length + 10));
            foreach (ComparisonRow row in rows)
            {
                TargetRunResult? p = row.PepperX;
                TargetRunResult? r = row.Redis;
                StringBuilder sb = new StringBuilder();
                sb.Append(row.Workload.PadRight(22));
                sb.Append((p != null ? Num(p.OpsPerSecond, "F0") : "-").PadLeft(11));
                sb.Append((r != null ? Num(r.OpsPerSecond, "F0") : "-").PadLeft(11));
                sb.Append((row.Ratio.HasValue ? Num(row.Ratio.Value, "F2") : "-").PadLeft(7));
                sb.Append(("  " + Lat(p)).PadRight(28));
                sb.Append(("  " + Lat(r)).PadRight(26));
                sb.Append((row.ServerAllocatedBytesPerOp.HasValue ? Num(row.ServerAllocatedBytesPerOp.Value, "F0") : "-").PadLeft(9));
                sb.Append(("  " + (p != null && p.Gen0.HasValue ? p.Gen0 + "/" + p.Gen1 + "/" + p.Gen2 : "-")).PadRight(12));
                sb.Append((Mib(p?.UsedMemoryBytes) + "/" + Mib(r?.UsedMemoryBytes)).PadLeft(14));
                sb.Append(("  " + row.TargetText).PadRight(22));
                sb.Append("  ").Append(row.Verdict);
                Console.WriteLine(sb.ToString());
            }
            Console.WriteLine();
        }

        #endregion

        #region Private-Methods

        private static string Lat(TargetRunResult? r)
        {
            if (r == null) return "-";
            return Ms(r.P50Ms) + "/" + Ms(r.P99Ms) + "/" + Ms(r.P999Ms);
        }

        private static string Ms(double v)
        {
            if (v >= 100) return v.ToString("F0", CultureInfo.InvariantCulture);
            if (v >= 10) return v.ToString("F1", CultureInfo.InvariantCulture);
            return v.ToString("F2", CultureInfo.InvariantCulture);
        }

        private static string Num(double v, string format)
        {
            return v.ToString(format, CultureInfo.InvariantCulture);
        }

        private static string Mib(long? bytes)
        {
            return bytes.HasValue ? (bytes.Value / 1048576.0).ToString("F0", CultureInfo.InvariantCulture) : "-";
        }

        #endregion
    }
}

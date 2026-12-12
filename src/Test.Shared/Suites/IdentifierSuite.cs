namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Helpers;
    using Touchstone.Core;

    /// <summary>
    /// Verifies identifier generation: prefixes, uniqueness, and K-sortable ordering.
    /// </summary>
    public static class IdentifierSuite
    {
        /// <summary>
        /// Build the identifier suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "Identifier",
                displayName: "Identifier generation",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("Identifier", "Prefixes", "Generated IDs carry the correct prefixes", _ =>
                    {
                        Check.True(IdGenerator.GenerateContainerId().StartsWith(Constants.ContainerIdPrefix, StringComparison.Ordinal), "container prefix");
                        Check.True(IdGenerator.GenerateExtentId().StartsWith(Constants.ExtentIdPrefix, StringComparison.Ordinal), "extent prefix");
                        Check.True(IdGenerator.GenerateNodeId().StartsWith(Constants.NodeIdPrefix, StringComparison.Ordinal), "node prefix");
                        Check.True(IdGenerator.GenerateLeaseId().StartsWith(Constants.LeaseIdPrefix, StringComparison.Ordinal), "lease prefix");
                        Check.True(IdGenerator.GenerateRequestHistoryId().StartsWith(Constants.RequestHistoryIdPrefix, StringComparison.Ordinal), "request history prefix");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Identifier", "Length", "Generated IDs have the configured length", _ =>
                    {
                        Check.Equal(Constants.IdLength, IdGenerator.GenerateContainerId().Length, "id length");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Identifier", "Uniqueness", "Generated IDs are unique across many calls", _ =>
                    {
                        HashSet<string> seen = new HashSet<string>();
                        for (int i = 0; i < 10000; i++)
                        {
                            string id = IdGenerator.GenerateExtentId();
                            Check.True(seen.Add(id), "duplicate id generated: " + id);
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Identifier", "KSortable", "IDs generated later sort after IDs generated earlier", async ct =>
                    {
                        string first = IdGenerator.GenerateExtentId();
                        await Task.Delay(5, ct).ConfigureAwait(false);
                        string second = IdGenerator.GenerateExtentId();
                        Check.True(String.CompareOrdinal(first, second) < 0, "k-sortable ordering: '" + first + "' should sort before '" + second + "'");
                    }),

                    new TestCaseDescriptor("Identifier", "SuccessorCaseSafe", "A run of extent id successors is strictly increasing and never holds two ids that differ only in letter case (an extent id names a file, and a case-insensitive filesystem makes such ids one file)", _ =>
                    {
                        // The first start is the S13.5 failure: its base-62 successors reached ...upOO7uMimOf, the winner
                        // ...upOO7uMimOF's file on macOS. The others carry through lowercase, uppercase, and mixed tails.
                        string[] starts = { "ext_mxl1tzpq_upOO7uMimOF", "ext_mxl1tzpq_zzzzzzzzzzx", "ext_mxl1tzpq_ZZZZZZZZZZX", "ext_mxl1tzpq_aZ9zA0bY8yq" };
                        foreach (string start in starts)
                        {
                            HashSet<string> folded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { start };
                            string last = start;
                            for (int i = 0; i < 100000; i++)
                            {
                                string? next = IdGenerator.Successor(last);
                                if (next == null) break;
                                Check.True(String.CompareOrdinal(last, next) < 0, "strictly increasing from " + start + " at " + i + ": '" + last + "' then '" + next + "'");
                                Check.Equal(last.Length, next.Length, "same length");
                                Check.True(folded.Add(next), "from " + start + ", step " + i + " gave '" + next + "', which differs from an earlier id only in letter case");
                                last = next;
                            }
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("Identifier", "ExtentIdsCaseInsensitiveUnique", "Extent ids generated in bursts (many per millisecond, so most are successors) are strictly increasing and unique ignoring letter case", _ =>
                    {
                        HashSet<string> folded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        string previous = String.Empty;
                        for (int i = 0; i < 200000; i++)
                        {
                            string id = IdGenerator.GenerateExtentId();
                            Check.True(String.CompareOrdinal(previous, id) < 0, "strictly increasing at " + i + ": '" + previous + "' then '" + id + "'");
                            Check.True(folded.Add(id), "id " + i + " '" + id + "' differs from an earlier id only in letter case");
                            previous = id;
                        }
                        return Task.CompletedTask;
                    })
                });
        }
    }
}

namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Helpers;
    using Touchstone.Core;

    /// <summary>
    /// Verifies object version ID generation (S3_VERSIONING_PLAN.md D6, V0.5): format, the reserved <c>null</c>
    /// version, K-sortable ordering, strict increase within a process, and uniqueness under concurrency.
    /// </summary>
    public static class VersionIdSuite
    {
        /// <summary>
        /// Build the version ID suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "VersionId",
                displayName: "Version ID generation",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("VersionId", "Format", "A version ID is 32 lowercase letters and digits", _ =>
                    {
                        for (int i = 0; i < 1000; i++)
                        {
                            string id = VersionIdGenerator.Generate();
                            Check.Equal(Constants.VersionIdLength, id.Length, "length");
                            Check.Equal(32, id.Length, "length is 32");
                            foreach (char c in id)
                            {
                                Check.True((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z'), "URL-safe lowercase character: " + id);
                            }
                            Check.True(VersionIdGenerator.IsValid(id), "IsValid accepts a generated id");
                            Check.False(String.Equals(id, Constants.NullVersionId, StringComparison.Ordinal), "never the null version");
                            Check.False(VersionIdGenerator.IsNullVersion(id), "IsNullVersion false for a generated id");
                        }
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("VersionId", "NullReserved", "The literal null is the null version and not a generated ID", _ =>
                    {
                        Check.True(VersionIdGenerator.IsNullVersion("null"), "null is the null version");
                        Check.False(VersionIdGenerator.IsNullVersion("NULL"), "case-sensitive");
                        Check.False(VersionIdGenerator.IsNullVersion(null), "C# null is not the null version");
                        Check.False(VersionIdGenerator.IsValid("null"), "null is not a generated id");
                        Check.False(VersionIdGenerator.IsValid(null), "C# null is not valid");
                        Check.False(VersionIdGenerator.IsValid("0123456789ABCDEFGHIJKLMNOPQRSTUV"), "uppercase rejected");
                        Check.False(VersionIdGenerator.IsValid("0123456789abcdefghijklmnopqrstu"), "31 characters rejected");
                        Check.False(VersionIdGenerator.IsValid("0123456789abcdefghijklmnopqrstu-"), "punctuation rejected");
                        Check.Equal("null", PepperX.Core.S3.S3Operations.NullVersionId, "S3 uses the Core constant");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("VersionId", "TimePrefix", "The time prefix encodes the generation time", _ =>
                    {
                        long before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        string id = VersionIdGenerator.Generate();
                        long after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        long encoded = VersionIdGenerator.GetUnixMilliseconds(id);
                        Check.True(encoded >= before && encoded <= after, "encoded time " + encoded + " within [" + before + ", " + after + "]");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("VersionId", "KSortable", "IDs generated later sort after IDs generated earlier", async ct =>
                    {
                        string first = VersionIdGenerator.Generate();
                        await Task.Delay(5, ct).ConfigureAwait(false);
                        string second = VersionIdGenerator.Generate();
                        Check.True(String.CompareOrdinal(first, second) < 0, "'" + first + "' sorts before '" + second + "'");
                        Check.True(VersionIdGenerator.GetUnixMilliseconds(first) < VersionIdGenerator.GetUnixMilliseconds(second), "the time prefix orders them");
                    }),

                    new TestCaseDescriptor("VersionId", "StrictlyIncreasing", "Within a process every ID sorts after the previous one, even in one millisecond or when the clock steps back", _ =>
                    {
                        string previous = VersionIdGenerator.Generate();
                        for (int i = 0; i < 20000; i++)
                        {
                            string next = VersionIdGenerator.Generate();
                            Check.True(String.CompareOrdinal(previous, next) < 0, "strictly increasing at " + i + ": '" + previous + "' then '" + next + "'");
                            previous = next;
                        }

                        string stepBack = VersionIdGenerator.Generate(0);
                        Check.True(String.CompareOrdinal(previous, stepBack) < 0, "a clock step back still sorts later");
                        Check.True(VersionIdGenerator.IsValid(stepBack), "successor is well-formed");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor("VersionId", "ConcurrentUnique", "Concurrent generation yields unique IDs", _ =>
                    {
                        ConcurrentDictionary<string, byte> seen = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                        int duplicates = 0;
                        Parallel.For(0, 8, _ =>
                        {
                            for (int i = 0; i < 5000; i++)
                            {
                                if (!seen.TryAdd(VersionIdGenerator.Generate(), 0)) System.Threading.Interlocked.Increment(ref duplicates);
                            }
                        });
                        Check.Equal(0, duplicates, "no duplicates");
                        Check.Equal(40000, seen.Count, "every id distinct");
                        return Task.CompletedTask;
                    })
                });
        }
    }
}

namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// Verifies extent enumeration: label/tag AND filters, prefix, ordering, pagination, and continuation.
    /// </summary>
    public static class DatabaseEnumerationSuite
    {
        /// <summary>
        /// Build the enumeration database suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return Build(TestTargetEnum.Durable);
        }

        /// <summary>
        /// Build the suite for a target (D26): the Durable suite keeps its identifier, the Memory suite adds a
        /// <c>Memory</c> suffix, and both have the same case list.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            return new TestSuiteDescriptor(
                suiteId: TestTarget.SuiteId("DatabaseEnumeration", target),
                displayName: TestTarget.DisplayName("Database: enumeration", target),
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.Case(target, "DatabaseEnumeration", "LabelsAnd", "Label filter uses AND semantics", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "both", 1, new List<string> { "red", "blue" }), ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "redonly", 1, new List<string> { "red" }), ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "blueonly", 1, new List<string> { "blue" }), ct);

                        EnumerationQuery query = new EnumerationQuery { Labels = new List<string> { "red", "blue" } };
                        EnumerationResult<Extent> result = await driver.Extents.EnumerateAsync(c.Id, query, ct);
                        Check.Equal(1L, result.TotalRecords, "only the extent with both labels");
                        Check.Equal("both", result.Objects[0].Key, "correct extent");
                    }),

                    DbTest.Case(target, "DatabaseEnumeration", "TagsAnd", "Tag filter uses AND semantics", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "match", 1, null, new Dictionary<string, string> { { "team", "a" }, { "tier", "gold" } }), ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "partial", 1, null, new Dictionary<string, string> { { "team", "a" } }), ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "wrong", 1, null, new Dictionary<string, string> { { "team", "a" }, { "tier", "silver" } }), ct);

                        EnumerationQuery query = new EnumerationQuery { Tags = new Dictionary<string, string> { { "team", "a" }, { "tier", "gold" } } };
                        EnumerationResult<Extent> result = await driver.Extents.EnumerateAsync(c.Id, query, ct);
                        Check.Equal(1L, result.TotalRecords, "only the exact tag match");
                        Check.Equal("match", result.Objects[0].Key, "correct extent");
                    }),

                    DbTest.Case(target, "DatabaseEnumeration", "CaseInsensitive", "Case-insensitive label matching", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k", 1, new List<string> { "Animal" }), ct);
                        EnumerationQuery query = new EnumerationQuery { Labels = new List<string> { "animal" }, CaseInsensitive = true };
                        EnumerationResult<Extent> result = await driver.Extents.EnumerateAsync(c.Id, query, ct);
                        Check.Equal(1L, result.TotalRecords, "case-insensitive match");
                    }),

                    DbTest.Case(target, "DatabaseEnumeration", "Prefix", "Key prefix filter", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "2026/07/a", 1), ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "2026/07/b", 1), ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "2025/01/c", 1), ct);

                        EnumerationQuery query = new EnumerationQuery { Prefix = "2026/07/" };
                        EnumerationResult<Extent> result = await driver.Extents.EnumerateAsync(c.Id, query, ct);
                        Check.Equal(2L, result.TotalRecords, "two with prefix");
                    }),

                    DbTest.Case(target, "DatabaseEnumeration", "ValueTypes", "Value-type filter matches any listed type; an empty list does not filter", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent s = DbTest.MakeExtent(c.Id, "s", 1);
                        Extent h = DbTest.MakeExtent(c.Id, "h", 1);
                        h.ValueType = ValueTypeEnum.Hash;
                        Extent z = DbTest.MakeExtent(c.Id, "z", 1);
                        z.ValueType = ValueTypeEnum.SortedSet;
                        Extent l = DbTest.MakeExtent(c.Id, "l", 1);
                        l.ValueType = ValueTypeEnum.List;
                        await driver.Extents.CreateAsync(s, ct);
                        await driver.Extents.CreateAsync(h, ct);
                        await driver.Extents.CreateAsync(z, ct);
                        await driver.Extents.CreateAsync(l, ct);

                        EnumerationQuery query = new EnumerationQuery { ValueTypes = new List<ValueTypeEnum> { ValueTypeEnum.Hash, ValueTypeEnum.SortedSet } };
                        EnumerationResult<Extent> result = await driver.Extents.EnumerateAsync(c.Id, query, ct);
                        Check.Equal(2L, result.TotalRecords, "hash and sorted set");
                        foreach (Extent e in result.Objects) Check.True(e.ValueType == ValueTypeEnum.Hash || e.ValueType == ValueTypeEnum.SortedSet, "only listed types");
                        result = await driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { ValueTypes = new List<ValueTypeEnum>() }, ct);
                        Check.Equal(4L, result.TotalRecords, "empty list does not filter");
                    }),

                    DbTest.Case(target, "DatabaseEnumeration", "ContinuationToken", "Paging by continuation token covers all records once", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        for (int i = 0; i < 10; i++) await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k" + i, 1), ct);

                        HashSet<string> seen = new HashSet<string>();
                        string? token = null;
                        int pages = 0;
                        while (pages < 20)
                        {
                            EnumerationQuery query = new EnumerationQuery { MaxResults = 3, Ordering = EnumerationOrderEnum.CreatedDescending, ContinuationToken = token };
                            EnumerationResult<Extent> page = await driver.Extents.EnumerateAsync(c.Id, query, ct);
                            foreach (Extent e in page.Objects) Check.True(seen.Add(e.Id), "no duplicate across pages");
                            pages++;
                            if (page.EndOfResults) break;
                            token = page.ContinuationToken;
                            Check.NotNull(token, "token present mid-enumeration");
                        }
                        Check.Equal(10, seen.Count, "all records seen exactly once");
                    }),

                    DbTest.Case(target, "DatabaseEnumeration", "RemainingAndTotal", "TotalRecords and RecordsRemaining are consistent", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        for (int i = 0; i < 7; i++) await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k" + i, 1), ct);
                        EnumerationQuery query = new EnumerationQuery { MaxResults = 3, Skip = 0 };
                        EnumerationResult<Extent> page = await driver.Extents.EnumerateAsync(c.Id, query, ct);
                        Check.Equal(7L, page.TotalRecords, "total");
                        Check.Equal(4L, page.RecordsRemaining, "remaining after first page");
                        Check.False(page.EndOfResults, "not end");
                    }),

                    DbTest.Case(target, "DatabaseEnumeration", "KeysetRemaining", "RecordsRemaining counts down across continuation-token pages", async (driver, ct) =>
                    {
                        // RecordsRemaining was computed as the total minus the current page, ignoring
                        // pages already consumed through the token: five records paged by two reported
                        // 3, 3, 4 instead of 3, 1, 0. A live MCP client caught it; nothing here did.
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        for (int i = 0; i < 5; i++) await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k" + i, 1), ct);

                        List<long> remaining = new List<long>();
                        string? token = null;
                        for (int pages = 0; pages < 10; pages++)
                        {
                            EnumerationQuery query = new EnumerationQuery { MaxResults = 2, ContinuationToken = token };
                            EnumerationResult<Extent> page = await driver.Extents.EnumerateAsync(c.Id, query, ct);
                            Check.Equal(5L, page.TotalRecords, "total is stable across pages");
                            remaining.Add(page.RecordsRemaining);
                            if (page.EndOfResults) break;
                            token = page.ContinuationToken;
                        }

                        Check.Equal("3,1,0", string.Join(",", remaining), "remaining counts down to zero");
                    }),

                    DbTest.Case(target, "DatabaseEnumeration", "KeysetExactFill", "A full final page ends the enumeration without an empty extra page", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        for (int i = 0; i < 4; i++) await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k" + i, 1), ct);

                        EnumerationResult<Extent> first = await driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { MaxResults = 2 }, ct);
                        Check.False(first.EndOfResults, "first page is not the end");
                        Check.NotNull(first.ContinuationToken, "first page carries a token");

                        EnumerationResult<Extent> last = await driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { MaxResults = 2, ContinuationToken = first.ContinuationToken }, ct);
                        Check.Equal(2, last.Objects.Count, "second page is full");
                        Check.True(last.EndOfResults, "a full final page is still the end");
                        Check.True(last.ContinuationToken == null, "no token is issued past the last record");
                        Check.Equal(0L, last.RecordsRemaining, "nothing remains");
                    }),

                    DbTest.Case(target, "DatabaseEnumeration", "ContainerKeysetRemaining", "Container paging counts RecordsRemaining down across tokens", async (driver, ct) =>
                    {
                        string prefix = DbTest.NewContainerName();
                        for (int i = 0; i < 3; i++) await driver.Containers.CreateAsync(new Container { Name = prefix + "-" + i }, ct);

                        EnumerationResult<Container> first = await driver.Containers.EnumerateAsync(new EnumerationQuery { Prefix = prefix, MaxResults = 2 }, ct);
                        Check.Equal(1L, first.RecordsRemaining, "one container after the first page");

                        EnumerationResult<Container> last = await driver.Containers.EnumerateAsync(new EnumerationQuery { Prefix = prefix, MaxResults = 2, ContinuationToken = first.ContinuationToken }, ct);
                        Check.Equal(1, last.Objects.Count, "one container on the last page");
                        Check.Equal(0L, last.RecordsRemaining, "none remain after the last page");
                        Check.True(last.EndOfResults, "enumeration ends");
                    })
                });
        }
    }
}

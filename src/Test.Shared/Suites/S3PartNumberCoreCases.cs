namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.S3;
    using Touchstone.Core;

    /// <summary>
    /// <see cref="S3PartNumber"/> in <c>PepperX.Core.S3</c> (S14 in <c>S3_IMPROVEMENTS_PLAN.md</c>): finding and parsing
    /// <c>partNumber</c>, and resolving a part number to its bytes for a multipart layout, a single-part object, and a
    /// damaged layout. No server. Part of <see cref="S3CoreSuite"/>.
    /// </summary>
    internal static class S3PartNumberCoreCases
    {
        #region Private-Members

        private const string SuiteId = "S3Core";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "PartNumberQuery", "S14: partNumber is found under partNumber, partnumber, and PartNumber, absent is distinct from 1, and only 1 to 10000 parse", _ => QueryAsync()),
                new TestCaseDescriptor(SuiteId, "PartNumberResolve", "S14: a part number resolves to its offset, length, total, and parts count for a 3-part layout; a single-part object has only part 1 (the whole object, no parts count); a layout that does not sum to the size is ignored", _ => ResolveAsync())
            };
        }

        #endregion

        #region Private-Methods

        private static Task QueryAsync()
        {
            string? raw;
            Check.False(S3PartNumber.TryGetRequested(S3Operations.ParseQuery(""), out raw), "no query: absent");
            Check.Equal(null, raw, "no query: no value");
            Check.False(S3PartNumber.TryGetRequested(S3Operations.ParseQuery("versionId=abc&uploadId=1"), out raw), "other parameters: absent");
            Check.True(S3PartNumber.TryGetRequested(S3Operations.ParseQuery("partNumber=1"), out raw), "partNumber=1: present");
            Check.Equal("1", raw, "partNumber=1: value");
            Check.True(S3PartNumber.TryGetRequested(S3Operations.ParseQuery("versionId=v&partnumber=3"), out raw), "partnumber: present");
            Check.Equal("3", raw, "partnumber: value");
            Check.True(S3PartNumber.TryGetRequested(S3Operations.ParseQuery("PartNumber=7"), out raw), "PartNumber: present");
            Check.Equal("7", raw, "PartNumber: value");
            Check.True(S3PartNumber.TryGetRequested(S3Operations.ParseQuery("partNumber"), out raw), "partNumber without a value: present");
            Check.Equal("", raw, "partNumber without a value: empty");

            int part;
            Check.True(S3PartNumber.TryParse("1", out part) && part == 1, "1 parses");
            Check.True(S3PartNumber.TryParse("10000", out part) && part == 10000, "10000 parses");
            foreach (string bad in new[] { "0", "10001", "-1", "+1", " 1", "1.0", "abc", "", "99999999999" })
            {
                Check.False(S3PartNumber.TryParse(bad, out part), "'" + bad + "' does not parse");
                Check.Equal(0, part, "'" + bad + "' gives zero");
            }
            Check.False(S3PartNumber.TryParse(null, out part), "null does not parse");

            // partNumber is not a subresource: GetObject and HeadObject stay GetObject and HeadObject (S14.4), and with an
            // uploadId a GET is still ListParts.
            Check.Equal("GetObject", S3Operations.Match("GET", S3RequestLevelEnum.Object, S3Operations.ParseQuery("partNumber=2"), false).Operation, "GET ?partNumber is GetObject");
            Check.Equal("HeadObject", S3Operations.Match("HEAD", S3RequestLevelEnum.Object, S3Operations.ParseQuery("partNumber=2"), false).Operation, "HEAD ?partNumber is HeadObject");
            Check.Equal("GetObject", S3Operations.Match("GET", S3RequestLevelEnum.Object, S3Operations.ParseQuery("partNumber=2&versionId=v"), false).Operation, "GET ?partNumber&versionId is GetObject");
            Check.Equal("ListParts", S3Operations.Match("GET", S3RequestLevelEnum.Object, S3Operations.ParseQuery("partNumber=2&uploadId=u"), false).Operation, "GET ?partNumber&uploadId is ListParts");
            return Task.CompletedTask;
        }

        private static Task ResolveAsync()
        {
            List<long> layout = new List<long> { 5, 7, 3 };
            Expect(S3PartNumber.Resolve(layout, 15, 1), 1, 0, 5, 15, 3, "bytes 0-4/15", "part 1 of 3");
            Expect(S3PartNumber.Resolve(layout, 15, 2), 2, 5, 7, 15, 3, "bytes 5-11/15", "part 2 of 3");
            Expect(S3PartNumber.Resolve(layout, 15, 3), 3, 12, 3, 15, 3, "bytes 12-14/15", "part 3 of 3");
            Check.True(S3PartNumber.Resolve(layout, 15, 4) == null, "part 4 of 3 is not satisfiable");
            Check.True(S3PartNumber.Resolve(layout, 15, 10000) == null, "part 10000 of 3 is not satisfiable");
            Check.True(S3PartNumber.Resolve(layout, 15, 0) == null, "part 0 is not a part");
            Check.Equal(3, S3PartNumber.PartsCount(layout, 15), "parts count of the layout");

            // One-part multipart upload: still a multipart object, with a parts count of 1.
            Expect(S3PartNumber.Resolve(new List<long> { 9 }, 9, 1), 1, 0, 9, 9, 1, "bytes 0-8/9", "part 1 of a one-part upload");

            // Single-part objects.
            Expect(S3PartNumber.Resolve(null, 10, 1), 1, 0, 10, 10, 0, "bytes 0-9/10", "part 1 of a single-part object");
            Expect(S3PartNumber.Resolve(new List<long>(), 10, 1), 1, 0, 10, 10, 0, "bytes 0-9/10", "part 1 with an empty layout");
            Check.True(S3PartNumber.Resolve(null, 10, 2) == null, "part 2 of a single-part object is not satisfiable");
            Check.Equal(0, S3PartNumber.PartsCount(null, 10), "a single-part object has no parts count");
            S3PartRange? empty = S3PartNumber.Resolve(null, 0, 1);
            Check.True(empty != null && empty.Length == 0 && empty.ContentRange == null, "part 1 of an empty object has no Content-Range");

            // A layout that does not sum to the object's size is ignored rather than trusted.
            Expect(S3PartNumber.Resolve(new List<long> { 5, 5 }, 12, 1), 1, 0, 12, 12, 0, "bytes 0-11/12", "part 1 with a layout that does not sum");
            Check.True(S3PartNumber.Resolve(new List<long> { 5, 5 }, 12, 2) == null, "part 2 with a layout that does not sum");
            Check.Equal(0, S3PartNumber.PartsCount(new List<long> { 5, 5 }, 12), "no parts count for a layout that does not sum");
            Check.Equal(0, S3PartNumber.PartsCount(new List<long> { -1, 13 }, 12), "no parts count for a negative part");

            try
            {
                S3PartNumber.Resolve(null, -1, 1);
                throw new InvalidOperationException("a negative size should throw");
            }
            catch (ArgumentOutOfRangeException)
            {
            }
            return Task.CompletedTask;
        }

        private static void Expect(S3PartRange? range, int partNumber, long start, long length, long total, int partsCount, string contentRange, string label)
        {
            Check.True(range != null, label + ": resolves");
            Check.Equal(partNumber, range!.PartNumber, label + ": part number");
            Check.Equal(start, range.Start, label + ": start");
            Check.Equal(length, range.Length, label + ": length");
            Check.Equal(total, range.TotalSize, label + ": total");
            Check.Equal(partsCount, range.PartsCount, label + ": parts count");
            Check.Equal(contentRange, range.ContentRange, label + ": Content-Range");
        }

        #endregion
    }
}

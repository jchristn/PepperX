namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Core.S3;
    using Touchstone.Core;

    /// <summary>
    /// <see cref="S3Preconditions"/> in <c>PepperX.Core.S3</c> (S12 in <c>S3_IMPROVEMENTS_PLAN.md</c>, reused by S13):
    /// every header alone, the precedence table in <c>docs/S3_API.md</c>, entity tag matching, second precision, and a
    /// key with no object. No server. Part of <see cref="S3CoreSuite"/>.
    /// </summary>
    internal static class S3PreconditionsCoreCases
    {
        #region Private-Members

        private const string SuiteId = "S3Core";
        private const string Etag = "5d41402abc4b2a76b9719d911017c592";
        private const string Other = "\"0123456789abcdef0123456789abcdef\"";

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
                new TestCaseDescriptor(SuiteId, "PreconditionsEachHeader", "S12: S3Preconditions with each header alone, holding and failing, and with none", _ => EachHeaderAsync()),
                new TestCaseDescriptor(SuiteId, "PreconditionsPrecedence", "S12: the precedence table of docs/S3_API.md (RFC 9110 order with Amazon S3's pairs)", _ => PrecedenceAsync()),
                new TestCaseDescriptor(SuiteId, "PreconditionsMatching", "S12: entity tags match quoted or not, weak or strong, in a list, or as *, ignoring case; times compare at whole seconds; an absent key fails If-Match only", _ => MatchingAsync()),
                new TestCaseDescriptor(SuiteId, "PreconditionsFromHeaders", "S12.5: FromHeaders (REST) parses entity tag lists (a comma inside quotes stays in the tag) and the three HTTP date forms, and ignores an invalid date", _ => FromHeadersAsync()),
                new TestCaseDescriptor(SuiteId, "ConditionalWriteCore", "S13: raw If-Match and If-None-Match headers parse into entity tag lists (commas inside quotes kept), and ObjectWriteCondition holds only for an absent key (Absent) or the same extent and change counter (Current)", _ => ConditionalWriteCoreAsync())
            };
        }

        #endregion

        #region Private-Methods

        private static Task EachHeaderAsync()
        {
            DateTime modified = new DateTime(2026, 12, 12, 10, 0, 0, 500, DateTimeKind.Utc);
            DateTime before = modified.AddMinutes(-1);
            DateTime after = modified.AddMinutes(1);

            Expect(new S3Preconditions(), modified, S3PreconditionOutcomeEnum.Pass, null, "no conditions");
            Expect(Tags(match: Quote(Etag)), modified, S3PreconditionOutcomeEnum.Pass, null, "If-Match with the ETag");
            Expect(Tags(match: Other), modified, S3PreconditionOutcomeEnum.PreconditionFailed, "If-Match", "If-Match with another ETag");
            Expect(Tags(noneMatch: Quote(Etag)), modified, S3PreconditionOutcomeEnum.NotModified, "If-None-Match", "If-None-Match with the ETag");
            Expect(Tags(noneMatch: Other), modified, S3PreconditionOutcomeEnum.Pass, null, "If-None-Match with another ETag");
            Expect(new S3Preconditions(null, null, before, null), modified, S3PreconditionOutcomeEnum.Pass, null, "If-Modified-Since before");
            Expect(new S3Preconditions(null, null, after, null), modified, S3PreconditionOutcomeEnum.NotModified, "If-Modified-Since", "If-Modified-Since after");
            Expect(new S3Preconditions(null, null, null, after), modified, S3PreconditionOutcomeEnum.Pass, null, "If-Unmodified-Since after");
            Expect(new S3Preconditions(null, null, null, before), modified, S3PreconditionOutcomeEnum.PreconditionFailed, "If-Unmodified-Since", "If-Unmodified-Since before");
            Check.False(new S3Preconditions().Any, "no conditions: Any is false");
            Check.False(new S3Preconditions(new List<string>(), null, null, null).Any, "an empty tag list is no condition");
            Check.True(Tags(noneMatch: "*").NeedsEtag, "an If-None-Match needs the ETag");
            Check.False(new S3Preconditions(null, null, before, after).NeedsEtag, "date conditions do not need the ETag");
            return Task.CompletedTask;
        }

        private static Task PrecedenceAsync()
        {
            DateTime modified = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
            DateTime before = modified.AddDays(-1);
            DateTime after = modified.AddDays(1);
            List<string> match = new List<string> { Quote(Etag) };
            List<string> other = new List<string> { Other };

            // Amazon S3: a true If-Match with a false If-Unmodified-Since is 200; a false If-None-Match (the tag
            // matches) with a true If-Modified-Since is 304.
            Expect(new S3Preconditions(match, null, null, before), modified, S3PreconditionOutcomeEnum.Pass, null, "true If-Match, false If-Unmodified-Since");
            Expect(new S3Preconditions(other, null, null, after), modified, S3PreconditionOutcomeEnum.PreconditionFailed, "If-Match", "false If-Match, true If-Unmodified-Since");
            Expect(new S3Preconditions(null, match, before, null), modified, S3PreconditionOutcomeEnum.NotModified, "If-None-Match", "false If-None-Match, true If-Modified-Since");
            Expect(new S3Preconditions(null, other, after, null), modified, S3PreconditionOutcomeEnum.Pass, null, "true If-None-Match, false If-Modified-Since");

            // The 412 conditions come before the 304 ones.
            Expect(new S3Preconditions(other, match, null, null), modified, S3PreconditionOutcomeEnum.PreconditionFailed, "If-Match", "false If-Match, false If-None-Match");
            Expect(new S3Preconditions(null, null, after, before), modified, S3PreconditionOutcomeEnum.PreconditionFailed, "If-Unmodified-Since", "false If-Unmodified-Since, false If-Modified-Since");
            Expect(new S3Preconditions(match, match, null, null), modified, S3PreconditionOutcomeEnum.NotModified, "If-None-Match", "true If-Match, false If-None-Match");
            Expect(new S3Preconditions(match, other, after, before), modified, S3PreconditionOutcomeEnum.Pass, null, "all four, the tags true");
            return Task.CompletedTask;
        }

        private static Task FromHeadersAsync()
        {
            System.Collections.Specialized.NameValueCollection none = new System.Collections.Specialized.NameValueCollection();
            Check.False(S3Preconditions.FromHeaders(none).Any, "no headers: no conditions");
            Check.False(S3Preconditions.FromHeaders(null).Any, "null headers: no conditions");

            System.Collections.Specialized.NameValueCollection headers = new System.Collections.Specialized.NameValueCollection
            {
                { "If-Match", Quote(Etag) + " , W/\"a,b\"" },
                { "If-None-Match", "*" },
                { "If-Modified-Since", "Sat, 12 Dec 2026 10:00:00 GMT" },
                { "If-Unmodified-Since", "not a date" }
            };
            S3Preconditions parsed = S3Preconditions.FromHeaders(headers);
            Check.Equal(2, parsed.IfMatch!.Count, "If-Match: two tags");
            Check.Equal(Quote(Etag), parsed.IfMatch[0], "first tag as sent, trimmed");
            Check.Equal("W/\"a,b\"", parsed.IfMatch[1], "a comma inside quotes stays in the tag");
            Check.Equal("*", parsed.IfNoneMatch![0], "If-None-Match: *");
            Check.Equal(new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc), parsed.IfModifiedSince, "IMF-fixdate");
            Check.True(parsed.IfModifiedSince!.Value.Kind == DateTimeKind.Utc, "UTC");
            Check.True(parsed.IfUnmodifiedSince == null, "an invalid date is ignored");

            DateTime expected = new DateTime(1994, 11, 6, 8, 49, 37, DateTimeKind.Utc);
            Check.Equal(expected, S3Preconditions.ParseHttpDate("Sun, 06 Nov 1994 08:49:37 GMT"), "IMF-fixdate");
            Check.Equal(expected, S3Preconditions.ParseHttpDate("Sunday, 06-Nov-94 08:49:37 GMT"), "RFC 850");
            Check.Equal(expected, S3Preconditions.ParseHttpDate("Sun Nov  6 08:49:37 1994"), "asctime");
            Check.True(S3Preconditions.ParseHttpDate("yesterday") == null, "not a date");
            Check.True(S3Preconditions.ParseHttpDate("") == null, "empty");
            Check.True(S3Preconditions.ParseEntityTags(" , ") == null, "no tags");
            Check.True(S3Preconditions.ParseEntityTags(null) == null, "absent");
            return Task.CompletedTask;
        }

        private static Task MatchingAsync()
        {
            Check.True(S3Preconditions.Matches(new[] { Quote(Etag) }, Etag), "quoted tag, unquoted ETag");
            Check.True(S3Preconditions.Matches(new[] { Etag }, Quote(Etag)), "unquoted tag, quoted ETag");
            Check.True(S3Preconditions.Matches(new[] { "W/" + Quote(Etag) }, Etag), "weak tag");
            Check.True(S3Preconditions.Matches(new[] { Quote(Etag.ToUpperInvariant()) }, Etag), "case");
            Check.True(S3Preconditions.Matches(new[] { Other, " " + Quote(Etag) + " " }, Etag), "a list");
            Check.True(S3Preconditions.Matches(new[] { "*" }, Etag), "*");
            Check.False(S3Preconditions.Matches(new[] { Other }, Etag), "another tag");
            Check.False(S3Preconditions.Matches(new[] { "\"\"" }, String.Empty), "an empty tag matches nothing");
            Check.True(S3Preconditions.Matches(new[] { Quote(Etag + "-3") }, Etag + "-3"), "a multipart ETag");

            // HTTP dates have one-second resolution: a write at 10:00:00.900 is not modified since 10:00:00.
            DateTime write = new DateTime(2026, 12, 12, 10, 0, 0, 900, DateTimeKind.Utc);
            DateTime header = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
            Expect(new S3Preconditions(null, null, header, null), write, S3PreconditionOutcomeEnum.NotModified, "If-Modified-Since", "If-Modified-Since in the same second");
            Expect(new S3Preconditions(null, null, null, header), write, S3PreconditionOutcomeEnum.Pass, null, "If-Unmodified-Since in the same second");
            Check.Equal(header, S3Preconditions.TruncateToSecond(write), "TruncateToSecond");

            // A key with no object (S13): If-Match fails, even *; If-None-Match holds, * included; dates do not apply.
            Check.Equal(S3PreconditionOutcomeEnum.PreconditionFailed, Tags(match: "*").EvaluateAbsent().Outcome, "absent: If-Match: *");
            Check.Equal(S3PreconditionOutcomeEnum.Pass, Tags(noneMatch: "*").EvaluateAbsent().Outcome, "absent: If-None-Match: *");
            Check.Equal(S3PreconditionOutcomeEnum.Pass, new S3Preconditions(null, null, header, header).EvaluateAbsent().Outcome, "absent: dates");
            return Task.CompletedTask;
        }

        private static Task ConditionalWriteCoreAsync()
        {
            Check.True(S3Preconditions.ParseEntityTags(null) == null, "a null header has no tags");
            Check.True(S3Preconditions.ParseEntityTags("  ") == null, "a blank header has no tags");
            Check.Equal("*", String.Join("|", S3Preconditions.ParseEntityTags("*")!), "*");
            Check.Equal("\"a\"|W/\"b\"|c", String.Join("|", S3Preconditions.ParseEntityTags("\"a\", W/\"b\" ,c")!), "a list");
            Check.Equal("\"a,b\"|\"c\"", String.Join("|", S3Preconditions.ParseEntityTags("\"a,b\", \"c\"")!), "a comma inside a quoted tag");
            S3Preconditions parsed = S3Preconditions.FromEntityTagHeaders(Quote(Etag), "*");
            Check.True(parsed.NeedsEtag, "both headers");
            Check.Equal(S3PreconditionOutcomeEnum.NotModified, parsed.Evaluate(Etag, DateTime.UtcNow).Outcome, "If-Match holds, If-None-Match: * matches an object");
            Check.True(!S3Preconditions.FromEntityTagHeaders(null, "").NeedsEtag, "no headers");

            PepperX.Core.Models.ObjectWriteCondition absent = PepperX.Core.Models.ObjectWriteCondition.Absent();
            Check.True(absent.IsSatisfiedBy(null, 0), "Absent: no current object");
            Check.True(!absent.IsSatisfiedBy("e1", 1), "Absent: a current object");
            PepperX.Core.Models.ObjectWriteCondition current = PepperX.Core.Models.ObjectWriteCondition.Current("e1", 4);
            Check.True(current.IsSatisfiedBy("e1", 4), "Current: the same extent and counter");
            Check.True(!current.IsSatisfiedBy("e1", 5), "Current: the counter moved (a member or tag change)");
            Check.True(!current.IsSatisfiedBy("e2", 4), "Current: another extent (an overwrite)");
            Check.True(!current.IsSatisfiedBy(null, 0), "Current: deleted");
            return Task.CompletedTask;
        }

        private static void Expect(S3Preconditions conditions, DateTime modified, S3PreconditionOutcomeEnum outcome, string? condition, string label)
        {
            S3PreconditionResult result = conditions.Evaluate(Quote(Etag), modified);
            Check.Equal(outcome, result.Outcome, label + ": outcome");
            Check.Equal(condition, result.Condition, label + ": condition");
            Check.Equal(outcome == S3PreconditionOutcomeEnum.Pass, result.Passes, label + ": Passes");
        }

        private static S3Preconditions Tags(string? match = null, string? noneMatch = null)
        {
            return new S3Preconditions(match != null ? new List<string> { match } : null, noneMatch != null ? new List<string> { noneMatch } : null, null, null);
        }

        private static string Quote(string etag)
        {
            return "\"" + etag + "\"";
        }

        #endregion
    }
}

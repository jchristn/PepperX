namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Search.Index;
    using Touchstone.Core;

    /// <summary>
    /// T-STK: the full-text tokenizer (port of <c>tokenize.c</c> and <c>toksep.h</c>) and TAG splitting. Index-level
    /// effects of these rules (document lengths, stem expansion) are verified against Redis captures in
    /// <see cref="SearchScoringSuite"/>.
    /// </summary>
    public static class SearchTokenizerSuite
    {
        private const string Suite = "SearchTokenizer";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            cases.Add(Fixed("T-STK-01", "Separators split, terms are lower-cased", () =>
            {
                Check.Equal("hello|world|foo|bar", Terms(new Tokenizer().Tokenize("Hello, WORLD foo.bar", true, false)), "terms");
                Check.True(Tokenizer.IsSeparator(','), "comma separates");
                Check.True(!Tokenizer.IsSeparator('_'), "underscore does not separate");
            }));
            cases.Add(Fixed("T-STK-02", "Default stopwords are dropped", () =>
            {
                Check.Equal("world|peace|love", Terms(new Tokenizer().Tokenize("world peace and love", true, false)), "terms");
            }));
            cases.Add(Fixed("T-STK-03", "Positions increase per kept token", () =>
            {
                List<SearchToken> toks = new Tokenizer().Tokenize("hello hello there running", true, false);
                Check.Equal(3, toks.Count, "count (\"there\" is a stopword)");
                for (int i = 1; i < toks.Count; i++) Check.True(toks[i].Position > toks[i - 1].Position, "position " + i);
            }));
            cases.Add(Fixed("T-STK-04", "English stems carry the + marker; NOSTEM leaves none", () =>
            {
                List<SearchToken> toks = new Tokenizer().Tokenize("running", false, false);
                Check.Equal("+run", toks[0].Stem, "stem (indexed with the + marker)");
                toks = new Tokenizer().Tokenize("running", true, false);
                Check.True(toks[0].Stem == null, "nostem");
            }));
            cases.Add(Fixed("T-STK-05", "Backslash escapes keep separators inside a term", () =>
            {
                List<SearchToken> toks = new Tokenizer().Tokenize("foo\\-bar baz", true, false);
                Check.Equal("foo-bar|baz", Terms(toks), "terms");
            }));
            cases.Add(Fixed("T-STK-10", "TAG split trims and lower-cases unless CASESENSITIVE", () =>
            {
                Check.Equal("sport|shoes", String.Join("|", TagTokenizer.Split("sport, Shoes ", ',', false, false)), "lower");
                Check.Equal("sport|Shoes", String.Join("|", TagTokenizer.Split("sport,Shoes", ',', true, false)), "case-sensitive");
                Check.Equal("a|b", String.Join("|", TagTokenizer.Split("a,,b", ',', false, false)), "empty skipped");
            }));
            return new TestSuiteDescriptor(Suite, "Search tokenizer and TAG splitting (T-STK)", cases);
        }

        private static string Terms(List<SearchToken> toks)
        {
            List<string> parts = new List<string>();
            foreach (SearchToken t in toks) parts.Add(t.Term);
            return String.Join("|", parts);
        }

        private static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }
    }
}

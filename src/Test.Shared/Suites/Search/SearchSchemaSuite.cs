namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// M11E: <c>FT.CREATE</c> and <c>FT.ALTER</c> schema parsing (<see cref="SearchSchemaParser"/>): every index
    /// option, every field type and attribute, and RediSearch 8.12.1's exact error texts (code prefix included),
    /// plus a differential case that sends the same invalid commands to the reference Redis when it answers.
    /// </summary>
    public static class SearchSchemaSuite
    {
        #region Private-Members

        private const string _Suite = "SearchSchema";
        private const string _DiffIndex = "m11ea_schema_diff";
        private const string _DiffPrefix = "m11ea:schema:";

        /// <summary>
        /// Error vectors: arguments after <c>FT.CREATE &lt;index&gt;</c>, and Redis's reply text. The texts come
        /// from RediSearch 8.12.1's sources (spec.c, rules.c, args.c, query_error) with their code prefixes.
        /// </summary>
        private static readonly string[][] _CreateErrors = new string[][]
        {
            new string[] { "ERR wrong number of arguments for 'FT.CREATE' command", "SCHEMA", "t" },
            new string[] { "SEARCH_PARSE_ARGS Fields arguments are missing", "ON", "HASH", "SCHEMA" },
            new string[] { "SEARCH_ARG_UNRECOGNIZED Unknown argument `FOO`", "FOO", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_ARG_UNRECOGNIZED Unknown argument `t`", "NOOFFSETS", "t", "TEXT" },
            new string[] { "SEARCH_PARSE_ARGS No schema found", "NOOFFSETS", "NOHL", "NOFREQS" },
            new string[] { "SEARCH_ADD_ARGS Invalid rule type: FOO", "ON", "FOO", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for ON: Expected an argument, but none provided", "NOHL", "NOFREQS", "ON" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for PREFIX: Could not convert argument to expected type", "PREFIX", "x", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for PREFIX: Value is outside acceptable bounds", "PREFIX", "-1", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for PREFIX: Expected an argument, but none provided", "PREFIX", "5", "a", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for STOPWORDS: Could not convert argument to expected type", "STOPWORDS", "x", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_ADD_ARGS Invalid language", "LANGUAGE", "klingon", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_ADD_ARGS Invalid score", "SCORE", "2", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_ADD_ARGS Invalid score", "SCORE", "abc", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_ADD_ARGS Invalid score", "SCORE", "-0.1", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for TEMPORARY: Could not convert argument to expected type", "TEMPORARY", "abc", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for TEMPORARY: Could not convert argument to expected type", "TEMPORARY", "1.5", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_ADD_ARGS Invalid argument for `INDEXALL`, use ENABLE/DISABLE", "INDEXALL", "maybe", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_QUERY_BAD MAXTEXTFIELDS cannot be used with NOFIELDS", "MAXTEXTFIELDS", "NOFIELDS", "SCHEMA", "t", "TEXT" },
            new string[] { "SEARCH_PARSE_ARGS Invalid field type for field `t`", "SCHEMA", "t", "FOO" },
            new string[] { "SEARCH_PARSE_ARGS Field `FOO` does not have a type", "SCHEMA", "t", "TEXT", "FOO" },
            new string[] { "SEARCH_PARSE_ARGS Field `NOSTEM` does not have a type", "SCHEMA", "t", "TEXT", "SORTABLE", "NOSTEM" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for weight: Could not convert argument to expected type", "SCHEMA", "t", "TEXT", "WEIGHT", "abc" },
            new string[] { "SEARCH_PARSE_ARGS PHONETIC requires an argument", "SCHEMA", "t", "TEXT", "PHONETIC" },
            new string[] { "SEARCH_QUERY_BAD Matcher Format: <2 chars algorithm>:<2 chars language>. Support algorithms: double metaphone (dm). Supported languages: English (en), French (fr), Portuguese (pt) and Spanish (es)", "SCHEMA", "t", "TEXT", "PHONETIC", "dm:xx" },
            new string[] { "SEARCH_QUERY_BAD Matcher Format: <2 chars algorithm>:<2 chars language>. Support algorithms: double metaphone (dm). Supported languages: English (en), French (fr), Portuguese (pt) and Spanish (es)", "SCHEMA", "t", "TEXT", "PHONETIC", "DM:EN" },
            new string[] { "SEARCH_PARSE_ARGS SEPARATOR requires an argument", "SCHEMA", "t", "TAG", "SEPARATOR" },
            new string[] { "SEARCH_PARSE_ARGS Tag separator must be a single character. Got `%s`ab", "SCHEMA", "t", "TAG", "SEPARATOR", "ab" },
            new string[] { "SEARCH_QUERY_BAD Duplicate field in schema - t", "SCHEMA", "t", "TEXT", "t", "TAG" },
            new string[] { "SEARCH_QUERY_BAD Duplicate field in schema - n", "SCHEMA", "a", "AS", "n", "TEXT", "b", "AS", "n", "TAG" },
            new string[] { "SEARCH_PARSE_ARGS AS requires an argument", "SCHEMA", "t", "AS" },
            new string[] { "SEARCH_QUERY_BAD Field name cannot be empty", "SCHEMA", "", "TEXT" },
            new string[] { "SEARCH_PARSE_ARGS 'Field cannot be defined with both `NOINDEX` and `INDEXMISSING` `t` '", "SCHEMA", "t", "TEXT", "INDEXMISSING", "NOINDEX" },
            new string[] { "SEARCH_PARSE_ARGS 'Field cannot be defined with both `NOINDEX` and `INDEXMISSING` `n` '", "SCHEMA", "n", "NUMERIC", "INDEXMISSING", "SORTABLE", "NOINDEX" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for vector similarity algorithm: Expected an argument, but none provided", "SCHEMA", "v", "VECTOR" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for vector similarity algorithm: Unknown argument", "SCHEMA", "v", "VECTOR", "FOO", "6" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for vector similarity number of parameters: Could not convert argument to expected type", "SCHEMA", "v", "VECTOR", "FLAT", "x", "TYPE" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for vector similarity number of parameters: Value is outside acceptable bounds", "SCHEMA", "v", "VECTOR", "FLAT", "-2", "TYPE" },
            new string[] { "SEARCH_PARSE_ARGS Bad number of arguments for vector similarity index: got 5 but expected even number as algorithm parameters (should be submitted as named arguments)", "SCHEMA", "v", "VECTOR", "FLAT", "5", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC" },
            new string[] { "SEARCH_PARSE_ARGS Expected 6 parameters but got 4", "SCHEMA", "v", "VECTOR", "FLAT", "6", "TYPE", "FLOAT32", "DIM", "2" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for algorithm FLAT: FOO", "SCHEMA", "v", "VECTOR", "FLAT", "6", "TYPE", "FLOAT32", "DIM", "2", "FOO", "L2" },
            new string[] { "SEARCH_PARSE_ARGS Missing mandatory parameter: cannot create FLAT index without specifying DISTANCE_METRIC argument", "SCHEMA", "v", "VECTOR", "FLAT", "4", "TYPE", "FLOAT32", "DIM", "2" },
            new string[] { "SEARCH_PARSE_ARGS Missing mandatory parameter: cannot create FLAT index without specifying TYPE argument", "SCHEMA", "v", "VECTOR", "FLAT", "4", "DIM", "2", "DISTANCE_METRIC", "L2" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for vector similarity FLAT index `TYPE`: Unknown argument", "SCHEMA", "v", "VECTOR", "FLAT", "6", "TYPE", "FLOAT99", "DIM", "2", "DISTANCE_METRIC", "L2" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for vector similarity FLAT index `DIM`: Value is outside acceptable bounds", "SCHEMA", "v", "VECTOR", "FLAT", "6", "TYPE", "FLOAT32", "DIM", "0", "DISTANCE_METRIC", "L2" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for vector similarity FLAT index `DISTANCE_METRIC`: Unknown argument", "SCHEMA", "v", "VECTOR", "FLAT", "6", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "XX" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for vector similarity: not enough arguments", "SCHEMA", "v", "VECTOR", "HNSW", "10", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2" },
            new string[] { "SEARCH_PARSE_ARGS Missing mandatory parameter: cannot create HNSW index without specifying DISTANCE_METRIC argument", "SCHEMA", "v", "VECTOR", "HNSW", "4", "TYPE", "FLOAT32", "DIM", "2" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for vector similarity HNSW index `M`: Value is outside acceptable bounds", "SCHEMA", "v", "VECTOR", "HNSW", "8", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2", "M", "0" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for vector similarity HNSW index `M`: Expected an argument, but none provided", "SCHEMA", "v", "VECTOR", "HNSW", "7", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2", "M" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for algorithm HNSW: BLOCK_SIZE", "SCHEMA", "v", "VECTOR", "HNSW", "8", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2", "BLOCK_SIZE", "5" },
            new string[] { "SEARCH_QUERY_BAD COMPRESSION is only supported for FLOAT32 and FLOAT16 vector types", "SCHEMA", "v", "VECTOR", "HNSW", "8", "TYPE", "INT8", "DIM", "2", "DISTANCE_METRIC", "L2", "COMPRESSION", "SQ8" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for vector similarity HNSW index `COMPRESSION`: Unknown argument", "SCHEMA", "v", "VECTOR", "HNSW", "8", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2", "COMPRESSION", "LVQ8" },
            new string[] { "SEARCH_QUERY_BAD TRAINING_THRESHOLD is irrelevant when compression was not requested", "SCHEMA", "v", "VECTOR", "HNSW", "8", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2", "TRAINING_THRESHOLD", "5" },
            new string[] { "SEARCH_QUERY_BAD TRAINING_THRESHOLD cannot exceed 102400", "SCHEMA", "v", "VECTOR", "HNSW", "10", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2", "COMPRESSION", "SQ8", "TRAINING_THRESHOLD", "999999" },
            new string[] { "SEARCH_QUERY_BAD RERANK is only supported for disk-based vector indexes", "SCHEMA", "v", "VECTOR", "HNSW", "8", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2", "RERANK", "TRUE" },
            new string[] { "SEARCH_PARSE_ARGS Not supported data type is given. Expected: FLOAT16, FLOAT32", "SCHEMA", "v", "VECTOR", "SVS-VAMANA", "6", "TYPE", "INT8", "DIM", "2", "DISTANCE_METRIC", "L2" },
            new string[] { "SEARCH_PARSE_ARGS Bad number of arguments for vector similarity index: got 5 but expected even number as algorithm parameters (should be submitted as named arguments)", "SCHEMA", "v", "VECTOR", "SVS-VAMANA", "5", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC" },
            new string[] { "SEARCH_PARSE_ARGS REDUCE is irrelevant when compression is not of type LeanVec", "SCHEMA", "v", "VECTOR", "SVS-VAMANA", "8", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2", "REDUCE", "1" },
            new string[] { "SEARCH_PARSE_ARGS Invalid TRAINING_THRESHOLD: cannot be lower than DEFAULT_BLOCK_SIZE (1024)", "SCHEMA", "v", "VECTOR", "SVS-VAMANA", "8", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2", "TRAINING_THRESHOLD", "5" },
            new string[] { "SEARCH_PARSE_ARGS TRAINING_THRESHOLD is irrelevant when compression was not requested", "SCHEMA", "v", "VECTOR", "SVS-VAMANA", "8", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2", "TRAINING_THRESHOLD", "2048" },
            new string[] { "SEARCH_PARSE_ARGS Bad arguments for algorithm SVS-VAMANA: M", "SCHEMA", "v", "VECTOR", "SVS-VAMANA", "8", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2", "M", "4" }
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            for (int i = 0; i < _CreateErrors.Length; i++)
            {
                string[] vector = _CreateErrors[i];
                string id = "SCH-E" + (i + 1).ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
                string[] args = CreateArgs("m11ea_x", vector, 1);
                cases.Add(Fixed(id, "FT.CREATE error: " + vector[0], () => ExpectCreateError(args, vector[0])));
            }

            cases.Add(Fixed("SCH-001", "defaults: HASH, empty prefix, English, score 1, no flags", () =>
            {
                SearchIndexDefinition d = Create("FT.CREATE", "ix", "SCHEMA", "t", "TEXT");
                Check.Equal("ix", d.Name, "name");
                Check.Equal(SearchIndexTargetEnum.Hash, d.Target, "target");
                Check.Equal(1, d.Prefixes.Count, "prefix count");
                Check.Equal(String.Empty, d.Prefixes[0], "empty prefix");
                Check.Equal(SearchLanguageEnum.English, d.Language, "language");
                Check.Equal(1.0, d.Score, "score");
                Check.True(d.StopWords == null, "default stop words");
                Check.True(d.TemporarySeconds == null, "not temporary");
                Check.False(d.NoOffsets || d.NoHighlight || d.NoFields || d.NoFrequencies || d.MaxTextFields || d.WideSchema, "no flags");
                Check.Equal(1, d.Fields.Count, "fields");
            }));

            cases.Add(Fixed("SCH-002", "option parsing stops at an unknown word; rule errors come first", () =>
            {
                ExpectCreateError(new string[] { "FT.CREATE", "ix", "LANGUAGE", "klingon", "FOO", "SCHEMA", "t", "TEXT" },
                    "SEARCH_ADD_ARGS Invalid language");
                ExpectCreateError(new string[] { "FT.CREATE", "ix", "language", "GERMAN", "FOO", "SCHEMA", "t", "TEXT" },
                    "SEARCH_ARG_UNRECOGNIZED Unknown argument `FOO`");
                ExpectCreateError(new string[] { "FT.CREATE", "ix", "NOHL", "SCHEMAX", "t", "TEXT" },
                    "SEARCH_ARG_UNRECOGNIZED Unknown argument `SCHEMAX`");
            }));

            cases.Add(Fixed("SCH-003", "options are stored", () =>
            {
                SearchIndexDefinition d = Create("FT.CREATE", "ix", "on", "json", "PREFIX", "2", "a:", "b:", "PREFIX", "1", "c:",
                    "FILTER", "@x>1", "LANGUAGE", "German", "LANGUAGE_FIELD", "lang", "SCORE", "0.5", "SCORE_FIELD", "sc",
                    "PAYLOAD_FIELD", "pl", "MAXTEXTFIELDS", "TEMPORARY", "30", "NOHL", "NOFREQS", "ASYNC", "SKIPINITIALSCAN",
                    "NOSCOREIDX", "INDEXALL", "Enable", "STOPWORDS", "3", "Foo", "BAR", "baz", "SCHEMA", "$.t", "AS", "t", "TEXT");
                Check.Equal(SearchIndexTargetEnum.Json, d.Target, "target");
                Check.Equal(1, d.Prefixes.Count, "last PREFIX wins");
                Check.Equal("c:", d.Prefixes[0], "prefix");
                Check.Equal("@x>1", d.Filter, "filter");
                Check.Equal(SearchLanguageEnum.German, d.Language, "language");
                Check.Equal("lang", d.LanguageField, "language field");
                Check.Equal(0.5, d.Score, "score");
                Check.Equal("sc", d.ScoreField, "score field");
                Check.Equal("pl", d.PayloadField, "payload field");
                Check.True(d.MaxTextFields && d.WideSchema, "MAXTEXTFIELDS");
                Check.Equal(30L, d.TemporarySeconds ?? -1, "temporary");
                Check.True(d.NoHighlight && !d.NoOffsets, "NOHL only");
                Check.True(d.NoFrequencies, "NOFREQS");
                Check.True(d.Asynchronous && d.SkipInitialScan && d.IndexAll, "ASYNC SKIPINITIALSCAN INDEXALL");
                Check.Equal("foo,bar,baz", String.Join(",", d.StopWords ?? new List<string>()), "stop words lower-cased");
                Check.True(d.HasFieldAlias, "alias flag");
                Check.Equal("$.t", d.Fields[0].Path, "path");
                Check.Equal("t", d.Fields[0].Name, "name");
            }));

            cases.Add(Fixed("SCH-004", "NOOFFSETS clears highlight too; NOFIELDS; STOPWORDS 0; SCORE prefix parse", () =>
            {
                SearchIndexDefinition d = Create("FT.CREATE", "ix", "NOOFFSETS", "NOFIELDS", "STOPWORDS", "0", "SCORE", "0.25xyz",
                    "SCHEMA", "t", "TEXT");
                Check.True(d.NoOffsets && d.NoHighlight && d.NoFields, "flags");
                Check.True(d.StopWords != null && d.StopWords.Count == 0, "empty stop words");
                Check.Equal(0.25, d.Score, "fast_float prefix score");
                SearchIndexDefinition n = Create("FT.CREATE", "ix", "TEMPORARY", "-1", "SCHEMA", "t", "TEXT");
                Check.True(n.TemporarySeconds == null, "TEMPORARY -1 is the not-temporary sentinel");
                SearchIndexDefinition f = Create("FT.CREATE", "ix", "TEMPORARY", "2.0", "SCHEMA", "t", "TEXT");
                Check.Equal(2L, f.TemporarySeconds ?? -1, "integral double accepted");
            }));

            cases.Add(Fixed("SCH-005", "TEXT attributes", () =>
            {
                SearchIndexDefinition d = Create("FT.CREATE", "ix", "SCHEMA", "t", "text", "nostem", "WEIGHT", "2.5", "PHONETIC", "dm:fr",
                    "WITHSUFFIXTRIE", "INDEXEMPTY", "INDEXMISSING", "SORTABLE", "UNF", "u", "TEXT", "NOINDEX", "SORTABLE");
                SearchFieldDefinition t = d.Fields[0];
                Check.Equal(SearchFieldTypeEnum.Text, t.Type, "type");
                Check.True(t.NoStem && t.WithSuffixTrie && t.IndexEmpty && t.IndexMissing && t.Sortable && t.Unf, "flags");
                Check.Equal(2.5, t.Weight, "weight");
                Check.Equal("dm:fr", t.Phonetic, "phonetic");
                Check.Equal(0, t.TextFieldId, "text id");
                Check.Equal(0, t.SortIndex, "sort index");
                SearchFieldDefinition u = d.Fields[1];
                Check.True(u.NoIndex && u.Sortable && !u.Unf, "NOINDEX SORTABLE");
                Check.Equal(-1, u.TextFieldId, "NOINDEX text field has no text id");
                Check.Equal(1, u.SortIndex, "second sortable");
                Check.True(d.HasPhonetic(), "index has phonetic");
            }));

            cases.Add(Fixed("SCH-006", "TAG, NUMERIC, GEO and GEOSHAPE attributes; implicit UNF", () =>
            {
                SearchIndexDefinition d = Create("FT.CREATE", "ix", "SCHEMA", "g", "TAG", "SEPARATOR", ";", "CASESENSITIVE", "SORTABLE",
                    "h", "TAG", "SORTABLE", "n", "NUMERIC", "INDEXMISSING", "SORTABLE", "p", "GEO", "INDEXMISSING",
                    "s", "GEOSHAPE", "FLAT", "INDEXMISSING", "s2", "GEOSHAPE");
                Check.Equal(';', d.Fields[0].Separator, "separator");
                Check.True(d.Fields[0].CaseSensitive && d.Fields[0].Unf, "case-sensitive tag is UNF");
                Check.Equal(',', d.Fields[1].Separator, "HASH default separator");
                Check.False(d.Fields[1].Unf, "plain sortable tag normalizes");
                Check.True(d.Fields[2].Type == SearchFieldTypeEnum.Numeric && d.Fields[2].Unf && d.Fields[2].IndexMissing, "numeric");
                Check.True(d.Fields[3].Type == SearchFieldTypeEnum.Geo && d.Fields[3].IndexMissing, "geo");
                Check.True(d.Fields[4].Type == SearchFieldTypeEnum.Geometry && d.Fields[4].GeometryFlat && d.Fields[4].IndexMissing, "geoshape flat");
                Check.False(d.Fields[5].GeometryFlat, "geoshape defaults to spherical");
            }));

            cases.Add(Fixed("SCH-007", "JSON: no default tag separator, SORTABLE is UNF", () =>
            {
                SearchIndexDefinition d = Create("FT.CREATE", "ix", "ON", "JSON", "SCHEMA", "$.g", "AS", "g", "TAG", "$.t", "AS", "t",
                    "TEXT", "SORTABLE");
                Check.Equal('\0', d.Fields[0].Separator, "JSON separator");
                Check.True(d.Fields[1].Unf, "JSON sortable UNF");
            }));

            cases.Add(Fixed("SCH-008", "VECTOR FLAT, HNSW and SVS-VAMANA", () =>
            {
                SearchIndexDefinition d = Create("FT.CREATE", "ix", "SCHEMA",
                    "a", "VECTOR", "flat", "6", "type", "float32", "DIM", "4", "DISTANCE_METRIC", "cosine", "INDEXMISSING",
                    "b", "VECTOR", "HNSW", "14", "TYPE", "FLOAT16", "DIM", "8", "DISTANCE_METRIC", "L2", "M", "16",
                    "EF_CONSTRUCTION", "200", "EPSILON", "0.01", "COMPRESSION", "sq8",
                    "c", "VECTOR", "SVS-VAMANA", "12", "TYPE", "FLOAT32", "DIM", "16", "DISTANCE_METRIC", "IP",
                    "COMPRESSION", "leanvec4x8", "REDUCE", "8", "TRAINING_THRESHOLD", "2048");
                SearchFieldDefinition a = d.Fields[0];
                Check.Equal("FLAT", a.VectorAlgorithm, "algorithm");
                Check.Equal("FLOAT32", a.VectorType, "type");
                Check.Equal(4, a.VectorDimension, "dim");
                Check.Equal("COSINE", a.VectorDistanceMetric, "metric");
                Check.True(a.IndexMissing, "INDEXMISSING after vector parameters");
                Check.Equal(3, a.VectorAttributes.Count, "attributes");
                SearchFieldDefinition b = d.Fields[1];
                Check.Equal("HNSW", b.VectorAlgorithm, "hnsw");
                Check.Equal(7, b.VectorAttributes.Count, "hnsw attributes");
                Check.Equal("SQ8", b.VectorAttributes[6].Value, "compression canonical");
                SearchFieldDefinition c = d.Fields[2];
                Check.Equal("SVS-VAMANA", c.VectorAlgorithm, "svs");
                Check.Equal("LeanVec4x8", c.VectorAttributes[3].Value, "svs compression canonical");
            }));

            cases.Add(Fixed("SCH-009", "VECTOR skips SORTABLE: the word becomes the next field", () =>
            {
                ExpectCreateError(new string[] { "FT.CREATE", "ix", "SCHEMA", "v", "VECTOR", "FLAT", "6", "TYPE", "FLOAT32", "DIM", "2",
                    "DISTANCE_METRIC", "L2", "SORTABLE" }, "SEARCH_PARSE_ARGS Field `SORTABLE` does not have a type");
            }));

            cases.Add(Fixed("SCH-010", "JSON path validation for vectors and aliased text", () =>
            {
                ExpectCreateError(new string[] { "FT.CREATE", "ix", "ON", "JSON", "SCHEMA", "$.[", "AS", "v", "VECTOR", "FLAT", "6",
                    "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2" }, "SEARCH_PATH_BAD Invalid JSONPath '$.[' in attribute 'v' in index 'ix'");
                ExpectCreateError(new string[] { "FT.CREATE", "ix", "ON", "JSON", "SCHEMA", "$..", "AS", "t", "TEXT" },
                    "SEARCH_PATH_BAD Invalid JSONPath '$..' in attribute 't' in index 'ix'");
                SearchIndexDefinition ok = Create("FT.CREATE", "ix", "ON", "JSON", "SCHEMA", "$.a[0].b", "AS", "x", "TEXT",
                    "$..c", "AS", "y", "TEXT", "$.d[*]", "AS", "z", "VECTOR", "FLAT", "6", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2",
                    "$['e f']", "AS", "w", "TEXT", "legacy.path", "AS", "l", "TEXT");
                Check.Equal(5, ok.Fields.Count, "valid paths");
            }));

            cases.Add(Fixed("SCH-011", "TEXT field ids, wide schema at the 33rd, limit of 128", () =>
            {
                SearchIndexDefinition d = Create(TextFields(33, false));
                Check.True(d.WideSchema && !d.MaxTextFields, "auto wide schema");
                Check.Equal(32, d.Fields[32].TextFieldId, "33rd id");
                SearchIndexDefinition nf = Create(TextFields(40, true));
                Check.False(nf.WideSchema, "NOFIELDS never needs a wide schema");
                ExpectCreateError(TextFields(129, false), "SEARCH_LIMIT_OVER Schema is limited to 128 TEXT fields");
                SearchIndexDefinition ok = Create(TextFields(128, false));
                Check.Equal(127, ok.Fields[127].TextFieldId, "128th id");
            }));

            cases.Add(Fixed("SCH-012", "1024 fields at most", () =>
            {
                List<string> args = new List<string> { "FT.CREATE", "ix", "SCHEMA" };
                for (int i = 0; i < 1025; i++)
                {
                    args.Add("n" + i);
                    args.Add("NUMERIC");
                }
                ExpectCreateError(args.ToArray(), "SEARCH_LIMIT_OVER Schema is limited to 1024 fields");
                args.RemoveRange(args.Count - 2, 2);
                Check.Equal(1024, Create(args.ToArray()).Fields.Count, "1024 fields");
            }));

            cases.Add(Fixed("SCH-013", "FT.ALTER: errors", () =>
            {
                SearchIndexDefinition d = Create("FT.CREATE", "ix", "SCHEMA", "t", "TEXT");
                ExpectAlterError(d, new string[] { "FT.ALTER", "ix", "SCHEMA", "ADD" }, "ERR wrong number of arguments for 'FT.ALTER' command");
                ExpectAlterError(d, new string[] { "FT.ALTER", "ix", "FOO", "ADD", "x", "TEXT" }, "ALTER must be followed by SCHEMA");
                ExpectAlterError(d, new string[] { "FT.ALTER", "ix", "SCHEMA", "DROP", "x", "TEXT" }, "Unknown action passed to ALTER SCHEMA");
                ExpectAlterError(d, new string[] { "FT.ALTER", "ix", "SKIPINITIALSCAN", "SCHEMA", "ADD" }, "No fields provided");
                ExpectAlterError(d, new string[] { "FT.ALTER", "ix", "SCHEMA", "ADD", "t", "TAG" }, "SEARCH_QUERY_BAD Duplicate field in schema - t");
                ExpectAlterError(d, new string[] { "FT.ALTER", "ix", "SCHEMA", "ADD", "x", "TEXT", "y", "BOGUS" },
                    "SEARCH_PARSE_ARGS Invalid field type for field `y`");
                Check.Equal(1, d.Fields.Count, "a failed ALTER leaves the definition unchanged");
                Check.Equal("SEARCH_INDEX_NOT_FOUND Index not found: nope", SearchSchemaParser.IndexNotFoundError("nope"), "not found text");
            }));

            cases.Add(Fixed("SCH-014", "FT.ALTER: adds fields, continues ids, needs a wide schema past 32 TEXT fields", () =>
            {
                SearchIndexDefinition d = Create("FT.CREATE", "ix", "SCHEMA", "t", "TEXT", "SORTABLE", "u", "TEXT", "NOINDEX");
                SearchIndexDefinition a = SearchSchemaParser.ParseAlter(d, CommandArguments.FromStrings("FT.ALTER", "ix", "SKIPINITIALSCAN",
                    "SCHEMA", "ADD", "v", "TEXT", "SORTABLE", "n", "NUMERIC"));
                Check.Equal(4, a.Fields.Count, "fields");
                Check.Equal(1, a.Fields[2].TextFieldId, "next text id");
                Check.Equal(1, a.Fields[2].SortIndex, "next sort index");
                Check.Equal(2, d.Fields.Count, "original untouched");
                Check.True(SearchSchemaParser.AlterSkipsInitialScan(CommandArguments.FromStrings("FT.ALTER", "ix", "SKIPINITIALSCAN", "SCHEMA", "ADD", "x", "TEXT")), "skip scan");

                SearchIndexDefinition full = Create(TextFields(32, false));
                Check.False(full.WideSchema, "32 TEXT fields fit");
                ExpectAlterError(full, new string[] { "FT.ALTER", "ix", "SCHEMA", "ADD", "x", "TEXT" },
                    "SEARCH_LIMIT_OVER Cannot add more fields. Declare index with wide fields to allow adding unlimited fields");
                SearchIndexDefinition a2 = SearchSchemaParser.ParseAlter(full, CommandArguments.FromStrings("FT.ALTER", "ix", "SCHEMA", "ADD", "x", "TAG"));
                Check.Equal(33, a2.Fields.Count, "non-TEXT fields still fit");
                List<string> wide = new List<string>(TextFields(32, false));
                wide.Insert(2, "MAXTEXTFIELDS");
                SearchIndexDefinition w = Create(wide.ToArray());
                SearchIndexDefinition a3 = SearchSchemaParser.ParseAlter(w, CommandArguments.FromStrings("FT.ALTER", "ix", "SCHEMA", "ADD", "x", "TEXT"));
                Check.Equal(32, a3.Fields[32].TextFieldId, "MAXTEXTFIELDS allows the 33rd");
            }));

            cases.Add(Diff("SCH-D01", "error texts match the reference Redis", async () =>
            {
                using (RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, CancellationToken.None).ConfigureAwait(false))
                {
                    for (int i = 0; i < _CreateErrors.Length; i++)
                    {
                        string[] vector = _CreateErrors[i];
                        string[] args = CreateArgs(_DiffIndex, vector, 1);
                        string expected;
                        try
                        {
                            SearchSchemaParser.ParseCreate(CommandArguments.FromStrings(args));
                            expected = "+OK";
                        }
                        catch (CommandException e)
                        {
                            expected = "-" + e.Message;
                        }
                        string reply = (await redis.CommandAsync(args).ConfigureAwait(false)).TrimEnd('\r', '\n');
                        await redis.CommandAsync("FT.DROPINDEX", _DiffIndex).ConfigureAwait(false);
                        Check.Equal(expected, reply, String.Join(" ", args));
                    }
                }
            }));

            return new TestSuiteDescriptor(_Suite, "RediSearch schema parsing: FT.CREATE and FT.ALTER (M11E)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(_Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        private static TestCaseDescriptor Diff(string id, string name, Func<Task> body)
        {
            string? skip = ProbeSkipReason();
            if (skip != null) return new TestCaseDescriptor(_Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: skip);
            return new TestCaseDescriptor(_Suite, id, id + ": " + name, _ => body());
        }

        /// <summary>
        /// The reference Redis must answer PING within two seconds (a TCP connect is not enough: a wedged server
        /// accepts connections and never replies).
        /// </summary>
        private static string? ProbeSkipReason()
        {
            if (!RedisReference.IsAvailable()) return RedisReference.SkipReason;
            try
            {
                Task<string> ping = Task.Run(async () =>
                {
                    using (RawResp r = await RawResp.ConnectAsync(RedisReference.Endpoint, CancellationToken.None).ConfigureAwait(false))
                    {
                        return await r.CommandAsync("PING").ConfigureAwait(false);
                    }
                });
                if (!ping.Wait(TimeSpan.FromSeconds(2)) || !ping.Result.StartsWith("+PONG", StringComparison.Ordinal))
                    return "Reference Redis at " + RedisReference.Endpoint + " does not answer PING";
                return null;
            }
            catch (Exception e) when (e is AggregateException || e is SocketException || e is System.IO.IOException)
            {
                return "Reference Redis at " + RedisReference.Endpoint + " does not answer PING";
            }
        }

        /// <summary>
        /// <c>FT.CREATE name</c> plus a vector's arguments from <paramref name="from"/>. Option-parsing vectors get a
        /// <c>PREFIX</c> under the suite's key space only when they do not test <c>PREFIX</c> themselves, so a
        /// command that unexpectedly succeeds on the reference Redis indexes nothing.
        /// </summary>
        private static string[] CreateArgs(string name, string[] vector, int from)
        {
            List<string> args = new List<string> { "FT.CREATE", name };
            bool hasPrefix = false;
            for (int i = from; i < vector.Length; i++)
            {
                if (String.Equals(vector[i], "PREFIX", StringComparison.OrdinalIgnoreCase)) hasPrefix = true;
            }
            bool arityCase = vector.Length - from + 2 < 5;
            if (!hasPrefix && !arityCase && !vector[0].Contains("No schema found", StringComparison.Ordinal)
                && !vector[0].Contains("Bad arguments for ON", StringComparison.Ordinal))
            {
                args.Add("PREFIX");
                args.Add("1");
                args.Add(_DiffPrefix);
            }
            for (int i = from; i < vector.Length; i++) args.Add(vector[i]);
            return args.ToArray();
        }

        private static SearchIndexDefinition Create(params string[] args)
        {
            return SearchSchemaParser.ParseCreate(CommandArguments.FromStrings(args));
        }

        private static string[] TextFields(int count, bool noFields)
        {
            List<string> args = new List<string> { "FT.CREATE", "ix" };
            if (noFields) args.Add("NOFIELDS");
            args.Add("SCHEMA");
            for (int i = 0; i < count; i++)
            {
                args.Add("t" + i);
                args.Add("TEXT");
            }
            return args.ToArray();
        }

        private static void ExpectCreateError(string[] args, string expected)
        {
            string? got = null;
            try
            {
                SearchSchemaParser.ParseCreate(CommandArguments.FromStrings(args));
            }
            catch (CommandException e)
            {
                got = e.Message;
            }
            Check.Equal(expected, got, String.Join(" ", args));
        }

        private static void ExpectAlterError(SearchIndexDefinition existing, string[] args, string expected)
        {
            string? got = null;
            try
            {
                SearchSchemaParser.ParseAlter(existing, CommandArguments.FromStrings(args));
            }
            catch (CommandException e)
            {
                got = e.Message;
            }
            Check.Equal(expected, got, String.Join(" ", args));
        }

        #endregion
    }
}

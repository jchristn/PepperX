namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses <c>FT.CREATE</c> and <c>FT.ALTER</c> arguments into a <see cref="SearchIndexDefinition"/> with
    /// RediSearch 8.12.1's exact errors (<c>IndexSpec_ParseFromArgCursor</c>, <c>SchemaRule_Create</c>,
    /// <c>IndexSpec_AddFieldsInternal</c>, <c>parseFieldSpec</c> and the vector parsers in <c>spec.c</c>, over the
    /// <c>rmutil/args.c</c> cursor). Every RediSearch error carries its code prefix (<c>SEARCH_PARSE_ARGS</c>,
    /// <c>SEARCH_QUERY_BAD</c>, ...), as the reply text does.
    /// <para>Not checked here: whether the index exists (<see cref="IndexExistsError"/>,
    /// <see cref="IndexNotFoundError"/>), the <c>FILTER</c> expression's syntax, and the vector memory limits.</para>
    /// </summary>
    public static class SearchSchemaParser
    {
        #region Public-Members

        /// <summary>
        /// <c>FT.CREATE</c> on a name already in use.
        /// </summary>
        public static string IndexExistsError { get; } = "SEARCH_INDEX_EXISTS Index already exists";

        /// <summary>
        /// The most fields a schema holds (<c>SPEC_MAX_FIELDS</c>).
        /// </summary>
        public static int MaxFields { get; } = 1024;

        /// <summary>
        /// The most indexed TEXT fields (<c>SPEC_MAX_FIELD_ID</c>, the bits in a 128-bit field mask).
        /// </summary>
        public static int MaxTextFields { get; } = 128;

        /// <summary>
        /// TEXT fields past this many need a wide schema (<c>SPEC_WIDEFIELD_THRESHOLD</c>).
        /// </summary>
        public static int WideFieldThreshold { get; } = 32;

        /// <summary>
        /// The most <c>PREFIX</c> entries (<c>MAX_SCHEMA_PREFIXES</c>).
        /// </summary>
        public static int MaxPrefixes { get; } = 1000000;

        #endregion

        #region Private-Members

        private const string _ParseArgs = "SEARCH_PARSE_ARGS ";
        private const string _AddArgs = "SEARCH_ADD_ARGS ";
        private const string _Inval = "SEARCH_QUERY_BAD ";
        private const string _Limit = "SEARCH_LIMIT_OVER ";
        private const string _Unrecognized = "SEARCH_ARG_UNRECOGNIZED ";
        private const string _PathBad = "SEARCH_PATH_BAD ";

        private const int _Ok = 0;
        private const int _ErrParse = 1;
        private const int _ErrNoArg = 2;
        private const int _ErrLimit = 3;
        private const int _ErrNoEnt = 4;

        private const int _FlagGe0 = 1;
        private const int _FlagGe1 = 2;

        private const int _DefaultBlockSize = 1024;
        private const int _HnswMaxTrainingThreshold = 100 * 1024;

        private static readonly string[] _CreateOptions = new string[]
        {
            "NOOFFSETS", "NOHL", "NOFIELDS", "NOFREQS", "MAXTEXTFIELDS", "ASYNC", "SKIPINITIALSCAN", "NOSCOREIDX",
            "ON", "PREFIX", "FILTER", "SCORE", "SCORE_FIELD", "LANGUAGE", "LANGUAGE_FIELD", "PAYLOAD_FIELD",
            "INDEXALL", "TEMPORARY", "STOPWORDS"
        };

        private static readonly string[] _VectorTypes = new string[]
        {
            "FLOAT32", "FLOAT64", "FLOAT16", "BFLOAT16", "UINT8", "INT8"
        };

        private static readonly string[] _SvsCompressions = new string[]
        {
            "LVQ8", "LVQ4", "LVQ4x4", "LVQ4x8", "LeanVec4x8", "LeanVec8x8"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse <c>FT.CREATE index [ON HASH|JSON] [PREFIX n p...] [FILTER f] [LANGUAGE l] ... SCHEMA field ...</c>.
        /// </summary>
        /// <param name="args">The whole command, argument 0 being <c>FT.CREATE</c>.</param>
        /// <returns>Definition.</returns>
        /// <exception cref="PepperX.Core.Exceptions.CommandException">With Redis's text.</exception>
        public static SearchIndexDefinition ParseCreate(CommandArguments args)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            if (args.Count < 5) throw new CommandException(SearchErrors.WrongArity("FT.CREATE"));

            SearchIndexDefinition def = new SearchIndexDefinition();
            def.Name = args.Text(1);
            ArgCursor ac = new ArgCursor(args, 2, args.Count);

            bool termOffsets = true;
            bool byteOffsets = true;
            bool fieldFlags = true;
            bool freqs = true;
            bool wide = false;
            string? on = null;
            string? filter = null;
            string? score = null;
            string? language = null;
            string? indexAll = null;
            ArgCursor? prefixes = null;
            ArgCursor? stopWords = null;
            long timeout = -1;

            // AC_ParseArgSpec over non_flex_argopts: any order, repeats allowed (the last wins), stops at the
            // first unknown word.
            while (!ac.AtEnd)
            {
                string? option = null;
                for (int i = 0; i < _CreateOptions.Length; i++)
                {
                    if (args.Is(ac.Pos, _CreateOptions[i]))
                    {
                        option = _CreateOptions[i];
                        break;
                    }
                }
                if (option == null) break;
                ac.Pos++;

                int rc = _Ok;
                string text;
                switch (option)
                {
                    case "NOOFFSETS":
                        termOffsets = false;
                        byteOffsets = false;
                        break;
                    case "NOHL":
                        byteOffsets = false;
                        break;
                    case "NOFIELDS":
                        fieldFlags = false;
                        break;
                    case "NOFREQS":
                        freqs = false;
                        break;
                    case "MAXTEXTFIELDS":
                        wide = true;
                        break;
                    case "ASYNC":
                        def.Asynchronous = true;
                        break;
                    case "SKIPINITIALSCAN":
                        def.SkipInitialScan = true;
                        break;
                    case "NOSCOREIDX":
                        break;
                    case "PREFIX":
                        rc = ac.GetVarArgs(out prefixes);
                        break;
                    case "STOPWORDS":
                        rc = ac.GetVarArgs(out stopWords);
                        break;
                    case "TEMPORARY":
                        rc = ac.GetLongLong(out timeout, 0);
                        break;
                    default:
                        rc = ac.GetString(out text);
                        if (rc != _Ok) break;
                        switch (option)
                        {
                            case "ON": on = text; break;
                            case "FILTER": filter = text; break;
                            case "SCORE": score = text; break;
                            case "SCORE_FIELD": def.ScoreField = text; break;
                            case "LANGUAGE": language = text; break;
                            case "LANGUAGE_FIELD": def.LanguageField = text; break;
                            case "PAYLOAD_FIELD": def.PayloadField = text; break;
                            case "INDEXALL": indexAll = text; break;
                        }
                        break;
                }
                if (rc != _Ok) throw BadArgs(option, rc);
            }

            if (wide && !fieldFlags)
                throw new CommandException(_Inval + "MAXTEXTFIELDS cannot be used with NOFIELDS");

            if (timeout != -1) def.TemporarySeconds = timeout;

            // SchemaRule_Create.
            if (on == null || String.Equals(on, "HASH", StringComparison.OrdinalIgnoreCase))
                def.Target = SearchIndexTargetEnum.Hash;
            else if (String.Equals(on, "JSON", StringComparison.OrdinalIgnoreCase))
                def.Target = SearchIndexTargetEnum.Json;
            else
                throw new CommandException(_AddArgs + "Invalid rule type: " + on);

            if (score != null)
            {
                // fast_float_strtod: the longest numeric prefix, no full-consume check (NaN passes).
                byte[] raw = System.Text.Encoding.UTF8.GetBytes(score);
                int consumed;
                bool erange;
                double value = RedisDouble.Strtod(raw, out consumed, out erange);
                if (consumed == 0 || value < 0 || value > 1) throw new CommandException(_AddArgs + "Invalid score");
                def.Score = value;
            }

            if (language != null)
            {
                SearchLanguageEnum lang;
                if (!SnowballStemmer.TryParseLanguage(language, out lang)) throw new CommandException(_AddArgs + "Invalid language");
                def.Language = lang;
            }

            def.Prefixes = new List<string>();
            if (prefixes != null && prefixes.Remaining > 0)
            {
                if (prefixes.Remaining > MaxPrefixes)
                {
                    throw new CommandException(_Limit + "Number of prefixes (" + prefixes.Remaining.ToString(CultureInfo.InvariantCulture)
                        + ") exceeds maximum allowed (" + MaxPrefixes.ToString(CultureInfo.InvariantCulture) + ")");
                }
                while (!prefixes.AtEnd) def.Prefixes.Add(prefixes.NextKey());
            }
            else
            {
                def.Prefixes.Add(String.Empty);
            }

            // FILTER: ExprAST_Parse is not available here; the expression is kept unchecked.
            def.Filter = filter;

            if (indexAll != null)
            {
                if (String.Equals(indexAll, "enable", StringComparison.OrdinalIgnoreCase)) def.IndexAll = true;
                else if (String.Equals(indexAll, "disable", StringComparison.OrdinalIgnoreCase)) def.IndexAll = false;
                else throw new CommandException(_AddArgs + "Invalid argument for `INDEXALL`, use ENABLE/DISABLE");
            }

            if (stopWords != null)
            {
                List<string> words = new List<string>();
                while (!stopWords.AtEnd && words.Count < StopWords.MaxWords) words.Add(SearchText.ToLower(stopWords.Next()));
                def.StopWords = words;
            }

            def.NoOffsets = !termOffsets;
            def.NoHighlight = !byteOffsets;
            def.NoFields = !fieldFlags;
            def.NoFrequencies = !freqs;
            def.MaxTextFields = wide;
            def.WideSchema = wide;

            if (!ac.AdvanceIfMatch("SCHEMA"))
            {
                if (!ac.AtEnd) throw new CommandException(_Unrecognized + "Unknown argument `" + args.Text(ac.Pos) + "`");
                throw new CommandException(_ParseArgs + "No schema found");
            }

            AddFields(def, ac, true);
            return def;
        }

        /// <summary>
        /// Apply <c>FT.ALTER index [SKIPINITIALSCAN] SCHEMA ADD field ...</c> to a copy of an existing definition.
        /// The caller resolves the index first (<see cref="IndexNotFoundError"/>); on any error the existing
        /// definition is unchanged.
        /// </summary>
        /// <param name="existing">The index's current definition (not modified).</param>
        /// <param name="args">The whole command, argument 0 being <c>FT.ALTER</c>.</param>
        /// <returns>The new definition.</returns>
        /// <exception cref="PepperX.Core.Exceptions.CommandException">With Redis's text.</exception>
        public static SearchIndexDefinition ParseAlter(SearchIndexDefinition existing, CommandArguments args)
        {
            if (existing == null) throw new ArgumentNullException(nameof(existing));
            if (args == null) throw new ArgumentNullException(nameof(args));
            if (args.Count < 5) throw new CommandException(SearchErrors.WrongArity("FT.ALTER"));

            ArgCursor ac = new ArgCursor(args, 2, args.Count);
            ac.AdvanceIfMatch("SKIPINITIALSCAN");
            if (!ac.AdvanceIfMatch("SCHEMA")) throw new CommandException("ALTER must be followed by SCHEMA");
            if (!ac.AdvanceIfMatch("ADD")) throw new CommandException("Unknown action passed to ALTER SCHEMA");
            if (ac.AtEnd) throw new CommandException("No fields provided");

            SearchIndexDefinition def = existing.Clone();
            AddFields(def, ac, false);
            return def;
        }

        /// <summary>
        /// Whether an <c>FT.ALTER</c> asks to skip the scan of existing documents (<c>SKIPINITIALSCAN</c> right
        /// after the index name).
        /// </summary>
        /// <param name="args">The whole command.</param>
        /// <returns>True to skip.</returns>
        public static bool AlterSkipsInitialScan(CommandArguments args)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            return args.Count > 2 && args.Is(2, "SKIPINITIALSCAN");
        }

        /// <summary>
        /// The error for a missing index in <c>FT.ALTER</c>: <c>SEARCH_INDEX_NOT_FOUND Index not found: name</c>.
        /// </summary>
        /// <param name="name">Index name.</param>
        /// <returns>Message.</returns>
        public static string IndexNotFoundError(string name)
        {
            return "SEARCH_INDEX_NOT_FOUND Index not found: " + name;
        }

        #endregion

        #region Private-Methods

        private static CommandException BadArgs(string name, int rc)
        {
            return new CommandException(_ParseArgs + "Bad arguments for " + name + ": " + Strerror(rc));
        }

        private static string Strerror(int rc)
        {
            switch (rc)
            {
                case _Ok: return "SUCCESS";
                case _ErrLimit: return "Value is outside acceptable bounds";
                case _ErrNoArg: return "Expected an argument, but none provided";
                case _ErrParse: return "Could not convert argument to expected type";
                case _ErrNoEnt: return "Unknown argument";
                default: return "(AC: You should not be seeing this message. This is a bug)";
            }
        }

        private static string Int(long v)
        {
            return v.ToString(CultureInfo.InvariantCulture);
        }

        private static void AddFields(SearchIndexDefinition def, ArgCursor ac, bool isNew)
        {
            if (ac.AtEnd) throw new CommandException(_ParseArgs + "Fields arguments are missing");

            bool json = def.Target == SearchIndexTargetEnum.Json;
            int nextTextId = 0;
            int sortCount = 0;
            for (int i = 0; i < def.Fields.Count; i++)
            {
                if (def.Fields[i].TextFieldId >= 0) nextTextId++;
                if (def.Fields[i].Sortable) sortCount++;
            }

            while (!ac.AtEnd)
            {
                if (def.Fields.Count == MaxFields)
                    throw new CommandException(_Limit + "Schema is limited to " + Int(MaxFields) + " fields");

                string path = ac.Next();
                string name = path;
                bool alias = false;
                if (ac.AdvanceIfMatch("AS"))
                {
                    if (ac.AtEnd) throw new CommandException(_ParseArgs + "AS requires an argument");
                    name = ac.Next();
                    alias = true;
                    def.HasFieldAlias = true;
                }

                if (name.Length == 0) throw new CommandException(_Inval + "Field name cannot be empty");
                if (name.IndexOf('\0') >= 0) throw new CommandException(_Inval + "Field name cannot contain null bytes");
                if (alias && path.IndexOf('\0') >= 0) throw new CommandException(_Inval + "Field path cannot contain null bytes");

                if (def.GetField(name) != null) throw new CommandException(_Inval + "Duplicate field in schema - " + name);

                SearchFieldDefinition field = new SearchFieldDefinition();
                field.Name = name;
                field.Path = alias ? path : name;
                field.HasAlias = alias;
                field.Index = def.Fields.Count;
                field.Separator = json ? '\0' : ',';

                ParseFieldSpec(def, field, ac);

                if (field.Type == SearchFieldTypeEnum.Text && !field.NoIndex)
                {
                    int textId = nextTextId;
                    if (textId >= MaxTextFields)
                        throw new CommandException(_Limit + "Schema is limited to " + Int(MaxTextFields) + " TEXT fields");
                    if (textId >= WideFieldThreshold && !def.NoFields)
                    {
                        if (isNew)
                        {
                            def.WideSchema = true;
                        }
                        else if (!def.WideSchema)
                        {
                            throw new CommandException(_Limit
                                + "Cannot add more fields. Declare index with wide fields to allow adding unlimited fields");
                        }
                    }
                    nextTextId++;
                    field.TextFieldId = textId;
                    if (json && def.HasFieldAlias && !def.NoOffsets) ValidateJsonPath(def, field);
                }

                if (field.Sortable)
                {
                    if (json) field.Unf = true;
                    field.SortIndex = sortCount++;
                }
                else
                {
                    field.SortIndex = -1;
                }

                def.Fields.Add(field);
            }
        }

        private static void ParseFieldSpec(SearchIndexDefinition def, SearchFieldDefinition field, ArgCursor ac)
        {
            if (ac.AtEnd) throw new CommandException(_ParseArgs + "Field `" + field.Name + "` does not have a type");

            if (ac.AdvanceIfMatch("TEXT"))
            {
                field.Type = SearchFieldTypeEnum.Text;
                ParseTextField(field, ac);
            }
            else if (ac.AdvanceIfMatch("TAG"))
            {
                field.Type = SearchFieldTypeEnum.Tag;
                ParseTagField(field, ac);
            }
            else if (ac.AdvanceIfMatch("GEOSHAPE"))
            {
                field.Type = SearchFieldTypeEnum.Geometry;
                if (ac.AdvanceIfMatch("FLAT")) field.GeometryFlat = true;
                else if (ac.AdvanceIfMatch("SPHERICAL")) field.GeometryFlat = false;
                if (ac.AdvanceIfMatch("INDEXMISSING")) field.IndexMissing = true;
            }
            else if (ac.AdvanceIfMatch("VECTOR"))
            {
                field.Type = SearchFieldTypeEnum.Vector;
                ParseVectorField(def, field, ac);
                return;
            }
            else if (ac.AdvanceIfMatch("NUMERIC"))
            {
                field.Type = SearchFieldTypeEnum.Numeric;
                if (ac.AdvanceIfMatch("INDEXMISSING")) field.IndexMissing = true;
            }
            else if (ac.AdvanceIfMatch("GEO"))
            {
                field.Type = SearchFieldTypeEnum.Geo;
                if (ac.AdvanceIfMatch("INDEXMISSING")) field.IndexMissing = true;
            }
            else
            {
                throw new CommandException(_ParseArgs + "Invalid field type for field `" + field.Name + "`");
            }

            while (!ac.AtEnd)
            {
                if (ac.AdvanceIfMatch("SORTABLE"))
                {
                    field.Sortable = true;
                    if (ac.AdvanceIfMatch("UNF")
                        || field.Type == SearchFieldTypeEnum.Numeric
                        || (field.Type == SearchFieldTypeEnum.Tag && field.CaseSensitive))
                    {
                        field.Unf = true;
                    }
                    continue;
                }
                if (ac.AdvanceIfMatch("NOINDEX"))
                {
                    field.NoIndex = true;
                    continue;
                }
                break;
            }

            if (field.NoIndex && field.IndexMissing)
            {
                throw new CommandException(_ParseArgs + "'Field cannot be defined with both `NOINDEX` and `INDEXMISSING` `"
                    + field.Name + "` '");
            }
        }

        private static void ParseTextField(SearchFieldDefinition field, ArgCursor ac)
        {
            while (!ac.AtEnd)
            {
                if (ac.AdvanceIfMatch("NOSTEM"))
                {
                    field.NoStem = true;
                }
                else if (ac.AdvanceIfMatch("WEIGHT"))
                {
                    // Redis reads past the arguments here when WEIGHT is last (and crashes); PepperX reports the
                    // missing value instead.
                    double d;
                    int rc = ac.GetDouble(out d, 0);
                    if (rc != _Ok) throw new CommandException(_ParseArgs + "Bad arguments for weight: " + Strerror(rc));
                    field.Weight = d;
                }
                else if (ac.AdvanceIfMatch("PHONETIC"))
                {
                    if (ac.AtEnd) throw new CommandException(_ParseArgs + "PHONETIC requires an argument");
                    string matcher = ac.Next();
                    if (!IsPhoneticMatcher(matcher))
                    {
                        throw new CommandException(_Inval + "Matcher Format: <2 chars algorithm>:<2 chars language>. "
                            + "Support algorithms: double metaphone (dm). Supported languages: English (en), French (fr), "
                            + "Portuguese (pt) and Spanish (es)");
                    }
                    field.Phonetic = matcher;
                }
                else if (ac.AdvanceIfMatch("WITHSUFFIXTRIE"))
                {
                    field.WithSuffixTrie = true;
                }
                else if (ac.AdvanceIfMatch("INDEXEMPTY"))
                {
                    field.IndexEmpty = true;
                }
                else if (ac.AdvanceIfMatch("INDEXMISSING"))
                {
                    field.IndexMissing = true;
                }
                else
                {
                    break;
                }
            }
        }

        private static bool IsPhoneticMatcher(string matcher)
        {
            int nul = matcher.IndexOf('\0');
            if (nul >= 0) matcher = matcher.Substring(0, nul);
            if (matcher.Length != 5) return false;
            if (matcher[0] != 'd' || matcher[1] != 'm' || matcher[2] != ':') return false;
            string lang = matcher.Substring(3, 2);
            return lang == "en" || lang == "pt" || lang == "fr" || lang == "es";
        }

        private static void ParseTagField(SearchFieldDefinition field, ArgCursor ac)
        {
            while (!ac.AtEnd)
            {
                if (ac.AdvanceIfMatch("SEPARATOR"))
                {
                    if (ac.AtEnd) throw new CommandException(_ParseArgs + "SEPARATOR requires an argument");
                    ReadOnlySpan<byte> sep = ac.Args.Span(ac.Pos);
                    string sepText = ac.Next();
                    int len = sep.IndexOf((byte)0);
                    if (len < 0) len = sep.Length;
                    if (len != 1)
                    {
                        // QueryError_SetWithUserDataFmt is given the "%s" in its fixed part and the separator as
                        // its format, so Redis prints the literal "%s" followed by the separator.
                        int cut = sepText.IndexOf('\0');
                        if (cut >= 0) sepText = sepText.Substring(0, cut);
                        throw new CommandException(_ParseArgs + "Tag separator must be a single character. Got `%s`"
                            + sepText.Replace("%%", "%"));
                    }
                    field.Separator = (char)sep[0];
                }
                else if (ac.AdvanceIfMatch("CASESENSITIVE"))
                {
                    field.CaseSensitive = true;
                }
                else if (ac.AdvanceIfMatch("WITHSUFFIXTRIE"))
                {
                    field.WithSuffixTrie = true;
                }
                else if (ac.AdvanceIfMatch("INDEXEMPTY"))
                {
                    field.IndexEmpty = true;
                }
                else if (ac.AdvanceIfMatch("INDEXMISSING"))
                {
                    field.IndexMissing = true;
                }
                else
                {
                    break;
                }
            }
        }

        private static void ValidateJsonPath(SearchIndexDefinition def, SearchFieldDefinition field)
        {
            if (IsValidJsonPath(field.Path)) return;
            throw new CommandException(_PathBad + "Invalid JSONPath '" + field.Path + "' in attribute '" + field.Name
                + "' in index '" + def.Name + "'");
        }

        /// <summary>
        /// An approximation of RedisJSON's path compiler: <c>$</c> followed by <c>.name</c>, <c>..name</c>,
        /// <c>.*</c> and bracketed selectors, or a legacy dotted path.
        /// </summary>
        private static bool IsValidJsonPath(string path)
        {
            if (path.Length == 0) return false;
            int i;
            if (path[0] == '$')
            {
                i = 1;
            }
            else
            {
                // Legacy path: "." alone, or ".a.b" / "a.b" with brackets.
                if (path == ".") return true;
                i = 0;
                if (path[0] != '.' && path[0] != '[')
                {
                    while (i < path.Length && path[i] != '.' && path[i] != '[')
                    {
                        if (path[i] == ']' || Char.IsWhiteSpace(path[i])) return false;
                        i++;
                    }
                }
            }
            while (i < path.Length)
            {
                char c = path[i];
                if (c == '.')
                {
                    i++;
                    if (i < path.Length && path[i] == '.') i++;
                    if (i >= path.Length) return false;
                    if (path[i] == '*')
                    {
                        i++;
                        continue;
                    }
                    if (path[i] == '[') continue;
                    int start = i;
                    while (i < path.Length && path[i] != '.' && path[i] != '[')
                    {
                        if (path[i] == ']' || Char.IsWhiteSpace(path[i])) return false;
                        i++;
                    }
                    if (i == start) return false;
                }
                else if (c == '[')
                {
                    int depth = 0;
                    char quote = '\0';
                    int start = i;
                    for (; i < path.Length; i++)
                    {
                        char d = path[i];
                        if (quote != '\0')
                        {
                            if (d == '\\') i++;
                            else if (d == quote) quote = '\0';
                            continue;
                        }
                        if (d == '\'' || d == '"') quote = d;
                        else if (d == '[') depth++;
                        else if (d == ']')
                        {
                            depth--;
                            if (depth == 0) break;
                        }
                    }
                    if (i >= path.Length) return false;
                    if (i - start < 2) return false;
                    i++;
                }
                else
                {
                    return false;
                }
            }
            return true;
        }

        private static void ParseVectorField(SearchIndexDefinition def, SearchFieldDefinition field, ArgCursor ac)
        {
            if (def.Target == SearchIndexTargetEnum.Json) ValidateJsonPath(def, field);

            string algo;
            int rc = ac.GetString(out algo);
            if (rc != _Ok) throw new CommandException(_ParseArgs + "Bad arguments for vector similarity algorithm: " + Strerror(rc));

            if (String.Equals(algo, "FLAT", StringComparison.OrdinalIgnoreCase))
            {
                field.VectorAlgorithm = "FLAT";
                ParseFlat(field, ac);
            }
            else if (String.Equals(algo, "HNSW", StringComparison.OrdinalIgnoreCase))
            {
                field.VectorAlgorithm = "HNSW";
                ParseHnsw(field, ac);
            }
            else if (String.Equals(algo, "SVS-VAMANA", StringComparison.OrdinalIgnoreCase))
            {
                field.VectorAlgorithm = "SVS-VAMANA";
                ParseSvs(field, ac);
            }
            else
            {
                throw new CommandException(_ParseArgs + "Bad arguments for vector similarity algorithm: " + Strerror(_ErrNoEnt));
            }

            if (ac.AdvanceIfMatch("INDEXMISSING")) field.IndexMissing = true;
        }

        private static string ParamMessage(string algo, string param)
        {
            return "vector similarity " + algo + " index `" + param + "`";
        }

        private static CommandException Mandatory(string algo, string param)
        {
            return new CommandException(_ParseArgs + "Missing mandatory parameter: cannot create " + algo
                + " index without specifying " + param + " argument");
        }

        private static int ElementSize(string type)
        {
            switch (type)
            {
                case "FLOAT64": return 8;
                case "FLOAT32": return 4;
                case "FLOAT16":
                case "BFLOAT16": return 2;
                default: return 1;
            }
        }

        private static void CheckBlobSize(SearchFieldDefinition field, long dim)
        {
            // VectorIndex_GetBlobSize. Dimensions beyond int range would also fail Redis's memory checks, whose
            // message depends on the server's memory limit; PepperX reports them with the DIM message.
            ulong elementSize = (ulong)ElementSize(field.VectorType ?? "FLOAT32");
            if ((ulong)dim > UInt64.MaxValue / 2 / elementSize || dim > Int32.MaxValue)
                throw new CommandException(_Inval + "Invalid vector DIM: vector size is too large");
            field.VectorDimension = (int)dim;
        }

        private static int GetVectorType(ArgCursor ac, out string type)
        {
            type = String.Empty;
            string s;
            int rc = ac.GetString(out s);
            if (rc != _Ok) return rc;
            for (int i = 0; i < _VectorTypes.Length; i++)
            {
                if (String.Equals(s, _VectorTypes[i], StringComparison.OrdinalIgnoreCase))
                {
                    type = _VectorTypes[i];
                    return _Ok;
                }
            }
            return _ErrNoEnt;
        }

        private static int GetMetric(ArgCursor ac, out string metric)
        {
            metric = String.Empty;
            string s;
            int rc = ac.GetString(out s);
            if (rc != _Ok) return rc;
            if (String.Equals(s, "IP", StringComparison.OrdinalIgnoreCase)) metric = "IP";
            else if (String.Equals(s, "L2", StringComparison.OrdinalIgnoreCase)) metric = "L2";
            else if (String.Equals(s, "COSINE", StringComparison.OrdinalIgnoreCase)) metric = "COSINE";
            else return _ErrNoEnt;
            return _Ok;
        }

        private static int GetChoice(ArgCursor ac, string[] choices, out string value)
        {
            value = String.Empty;
            string s;
            int rc = ac.GetString(out s);
            if (rc != _Ok) return rc;
            for (int i = 0; i < choices.Length; i++)
            {
                if (String.Equals(s, choices[i], StringComparison.OrdinalIgnoreCase))
                {
                    value = choices[i];
                    return _Ok;
                }
            }
            return _ErrNoEnt;
        }

        private static void Record(SearchFieldDefinition field, string key, string value)
        {
            field.VectorAttributes.Add(new KeyValuePair<string, string>(key, value));
        }

        private static void ParseFlat(SearchFieldDefinition field, ArgCursor ac)
        {
            const string algo = "FLAT";
            long expNumParam;
            int rc = ac.GetSize(out expNumParam, 0);
            if (rc != _Ok) throw new CommandException(_ParseArgs + "Bad arguments for vector similarity number of parameters: " + Strerror(rc));
            if (expNumParam % 2 != 0)
            {
                throw new CommandException(_ParseArgs + "Bad number of arguments for vector similarity index: got "
                    + Int(unchecked((int)expNumParam))
                    + " but expected even number as algorithm parameters (should be submitted as named arguments)");
            }
            expNumParam /= 2;

            bool mandType = false;
            bool mandSize = false;
            bool mandMetric = false;
            long dim = 0;
            long numParam = 0;
            while (expNumParam > numParam && !ac.AtEnd)
            {
                string? value = ac.Pos + 1 < ac.End ? ac.Args.Text(ac.Pos + 1) : null;
                string key;
                if (ac.AdvanceIfMatch("TYPE"))
                {
                    key = "TYPE";
                    string type;
                    rc = GetVectorType(ac, out type);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    field.VectorType = type;
                    value = type;
                    mandType = true;
                }
                else if (ac.AdvanceIfMatch("DIM"))
                {
                    key = "DIM";
                    rc = ac.GetSize(out dim, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    mandSize = true;
                }
                else if (ac.AdvanceIfMatch("DISTANCE_METRIC"))
                {
                    key = "DISTANCE_METRIC";
                    string metric;
                    rc = GetMetric(ac, out metric);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    field.VectorDistanceMetric = metric;
                    value = metric;
                    mandMetric = true;
                }
                else if (ac.AdvanceIfMatch("INITIAL_CAP"))
                {
                    key = "INITIAL_CAP";
                    long ignored;
                    rc = ac.GetSize(out ignored, 0);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else if (ac.AdvanceIfMatch("BLOCK_SIZE"))
                {
                    key = "BLOCK_SIZE";
                    long ignored;
                    rc = ac.GetSize(out ignored, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else
                {
                    throw new CommandException(_ParseArgs + "Bad arguments for algorithm " + algo + ": " + ac.Args.Text(ac.Pos));
                }
                Record(field, key, value ?? String.Empty);
                numParam++;
            }
            if (expNumParam > numParam)
            {
                throw new CommandException(_ParseArgs + "Expected " + Int(unchecked((int)(expNumParam * 2))) + " parameters but got "
                    + Int(unchecked((int)(numParam * 2))));
            }
            if (!mandType) throw Mandatory(algo, "TYPE");
            if (!mandSize) throw Mandatory(algo, "DIM");
            if (!mandMetric) throw Mandatory(algo, "DISTANCE_METRIC");
            CheckBlobSize(field, dim);
        }

        private static void ParseHnsw(SearchFieldDefinition field, ArgCursor ac)
        {
            const string algo = "HNSW";
            long expNumParam;
            int rc = ac.GetSize(out expNumParam, 0);
            if (rc != _Ok) throw new CommandException(_ParseArgs + "Bad arguments for vector similarity number of parameters: " + Strerror(rc));
            ArgCursor? sub = ac.Slice(expNumParam);
            if (sub == null) throw new CommandException(_ParseArgs + "Bad arguments for vector similarity: not enough arguments");

            bool mandType = false;
            bool mandSize = false;
            bool mandMetric = false;
            bool compression = false;
            bool trainingThresholdSet = false;
            long dim = 0;
            while (!sub.AtEnd)
            {
                string? value = sub.Pos + 1 < sub.End ? sub.Args.Text(sub.Pos + 1) : null;
                string key;
                long number;
                if (sub.AdvanceIfMatch("TYPE"))
                {
                    key = "TYPE";
                    string type;
                    rc = GetVectorType(sub, out type);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    field.VectorType = type;
                    value = type;
                    mandType = true;
                }
                else if (sub.AdvanceIfMatch("DIM"))
                {
                    key = "DIM";
                    rc = sub.GetSize(out dim, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    mandSize = true;
                }
                else if (sub.AdvanceIfMatch("DISTANCE_METRIC"))
                {
                    key = "DISTANCE_METRIC";
                    string metric;
                    rc = GetMetric(sub, out metric);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    field.VectorDistanceMetric = metric;
                    value = metric;
                    mandMetric = true;
                }
                else if (sub.AdvanceIfMatch("INITIAL_CAP"))
                {
                    key = "INITIAL_CAP";
                    rc = sub.GetSize(out number, 0);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else if (sub.AdvanceIfMatch("M"))
                {
                    key = "M";
                    rc = sub.GetSize(out number, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else if (sub.AdvanceIfMatch("EF_CONSTRUCTION"))
                {
                    key = "EF_CONSTRUCTION";
                    rc = sub.GetSize(out number, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else if (sub.AdvanceIfMatch("EF_RUNTIME"))
                {
                    key = "EF_RUNTIME";
                    rc = sub.GetSize(out number, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else if (sub.AdvanceIfMatch("EPSILON"))
                {
                    key = "EPSILON";
                    double eps;
                    rc = sub.GetDouble(out eps, _FlagGe0);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else if (sub.AdvanceIfMatch("COMPRESSION"))
                {
                    key = "COMPRESSION";
                    string quant;
                    rc = GetChoice(sub, new string[] { "SQ8" }, out quant);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    value = quant;
                    compression = true;
                }
                else if (sub.AdvanceIfMatch("TRAINING_THRESHOLD"))
                {
                    key = "TRAINING_THRESHOLD";
                    rc = sub.GetSize(out number, 0);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    if (number > _HnswMaxTrainingThreshold)
                        throw new CommandException(_Inval + "TRAINING_THRESHOLD cannot exceed " + Int(_HnswMaxTrainingThreshold));
                    trainingThresholdSet = true;
                }
                else if (sub.AdvanceIfMatch("RERANK"))
                {
                    throw new CommandException(_Inval + "RERANK is only supported for disk-based vector indexes");
                }
                else
                {
                    throw new CommandException(_ParseArgs + "Bad arguments for algorithm " + algo + ": " + sub.Args.Text(sub.Pos));
                }
                Record(field, key, value ?? String.Empty);
            }
            if (!mandType) throw Mandatory(algo, "TYPE");
            if (!mandSize) throw Mandatory(algo, "DIM");
            if (!mandMetric) throw Mandatory(algo, "DISTANCE_METRIC");
            if (compression && field.VectorType != "FLOAT32" && field.VectorType != "FLOAT16")
                throw new CommandException(_Inval + "COMPRESSION is only supported for FLOAT32 and FLOAT16 vector types");
            if (!compression && trainingThresholdSet)
                throw new CommandException(_Inval + "TRAINING_THRESHOLD is irrelevant when compression was not requested");
            CheckBlobSize(field, dim);
        }

        private static void ParseSvs(SearchFieldDefinition field, ArgCursor ac)
        {
            const string algo = "SVS-VAMANA";
            long expNumParam;
            int rc = ac.GetSize(out expNumParam, 0);
            if (rc != _Ok) throw new CommandException(_ParseArgs + "Bad arguments for vector similarity number of parameters: " + Strerror(rc));
            if (expNumParam % 2 != 0)
            {
                throw new CommandException(_ParseArgs + "Bad number of arguments for vector similarity index: got "
                    + Int(unchecked((int)expNumParam))
                    + " but expected even number as algorithm parameters (should be submitted as named arguments)");
            }
            expNumParam /= 2;

            bool mandType = false;
            bool mandSize = false;
            bool mandMetric = false;
            string? quant = null;
            long reduce = 0;
            long trainingThreshold = 0;
            long dim = 0;
            long numParam = 0;
            while (expNumParam > numParam && !ac.AtEnd)
            {
                string? value = ac.Pos + 1 < ac.End ? ac.Args.Text(ac.Pos + 1) : null;
                string key;
                long number;
                if (ac.AdvanceIfMatch("TYPE"))
                {
                    key = "TYPE";
                    string type;
                    rc = GetVectorType(ac, out type);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    if (type != "FLOAT16" && type != "FLOAT32")
                        throw new CommandException(_ParseArgs + "Not supported data type is given. Expected: FLOAT16, FLOAT32");
                    field.VectorType = type;
                    value = type;
                    mandType = true;
                }
                else if (ac.AdvanceIfMatch("DIM"))
                {
                    key = "DIM";
                    rc = ac.GetSize(out dim, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    mandSize = true;
                }
                else if (ac.AdvanceIfMatch("DISTANCE_METRIC"))
                {
                    key = "DISTANCE_METRIC";
                    string metric;
                    rc = GetMetric(ac, out metric);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    field.VectorDistanceMetric = metric;
                    value = metric;
                    mandMetric = true;
                }
                else if (ac.AdvanceIfMatch("GRAPH_MAX_DEGREE"))
                {
                    key = "GRAPH_MAX_DEGREE";
                    rc = ac.GetSize(out number, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else if (ac.AdvanceIfMatch("CONSTRUCTION_WINDOW_SIZE"))
                {
                    key = "CONSTRUCTION_WINDOW_SIZE";
                    rc = ac.GetSize(out number, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else if (ac.AdvanceIfMatch("COMPRESSION"))
                {
                    key = "COMPRESSION";
                    string q;
                    rc = GetChoice(ac, _SvsCompressions, out q);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    quant = q;
                    value = q;
                }
                else if (ac.AdvanceIfMatch("SEARCH_WINDOW_SIZE"))
                {
                    key = "SEARCH_WINDOW_SIZE";
                    rc = ac.GetSize(out number, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else if (ac.AdvanceIfMatch("EPSILON"))
                {
                    key = "EPSILON";
                    double eps;
                    rc = ac.GetDouble(out eps, _FlagGe0);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else if (ac.AdvanceIfMatch("REDUCE"))
                {
                    key = "REDUCE";
                    rc = ac.GetSize(out reduce, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                }
                else if (ac.AdvanceIfMatch("TRAINING_THRESHOLD"))
                {
                    key = "TRAINING_THRESHOLD";
                    rc = ac.GetSize(out trainingThreshold, _FlagGe1);
                    if (rc != _Ok) throw BadArgs(ParamMessage(algo, key), rc);
                    if (trainingThreshold < _DefaultBlockSize)
                    {
                        throw new CommandException(_ParseArgs + "Invalid TRAINING_THRESHOLD: cannot be lower than DEFAULT_BLOCK_SIZE ("
                            + Int(_DefaultBlockSize) + ")");
                    }
                }
                else
                {
                    throw new CommandException(_ParseArgs + "Bad arguments for algorithm " + algo + ": " + ac.Args.Text(ac.Pos));
                }
                Record(field, key, value ?? String.Empty);
                numParam++;
            }
            if (expNumParam > numParam)
            {
                throw new CommandException(_ParseArgs + "Expected " + Int(unchecked((int)(expNumParam * 2))) + " parameters but got "
                    + Int(unchecked((int)(numParam * 2))));
            }
            if (!mandType) throw Mandatory(algo, "TYPE");
            if (!mandSize) throw Mandatory(algo, "DIM");
            if (!mandMetric) throw Mandatory(algo, "DISTANCE_METRIC");
            if (quant == null && trainingThreshold > 0)
                throw new CommandException(_ParseArgs + "TRAINING_THRESHOLD is irrelevant when compression was not requested");
            bool leanVec = quant == "LeanVec4x8" || quant == "LeanVec8x8";
            if (!leanVec && reduce > 0)
                throw new CommandException(_ParseArgs + "REDUCE is irrelevant when compression is not of type LeanVec");
            CheckBlobSize(field, dim);
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// <c>ArgsCursor</c> over a range of the command's arguments.
        /// </summary>
        private sealed class ArgCursor
        {
            internal CommandArguments Args { get; }

            internal int Pos { get; set; }

            internal int End { get; }

            internal bool AtEnd => Pos >= End;

            internal int Remaining => End - Pos;

            internal ArgCursor(CommandArguments args, int start, int end)
            {
                Args = args;
                Pos = start;
                End = end;
            }

            internal string Next()
            {
                return Args.Text(Pos++);
            }

            internal string NextKey()
            {
                return Args.Key(Pos++);
            }

            internal bool AdvanceIfMatch(string token)
            {
                if (AtEnd) return false;
                if (!Args.Is(Pos, token)) return false;
                Pos++;
                return true;
            }

            internal int GetString(out string value)
            {
                value = String.Empty;
                if (AtEnd) return _ErrNoArg;
                value = Next();
                return _Ok;
            }

            internal int GetLongLong(out long value, int flags)
            {
                value = 0;
                if (AtEnd) return _ErrNoArg;
                long ll;
                if (!CommandArguments.TryParseLong(Args.Span(Pos), out ll))
                {
                    // tryReadAsDouble: an integral double within range.
                    double d;
                    if (!RedisDouble.TryParseStrict(Args.Span(Pos), out d)) return _ErrParse;
                    if (Double.IsNaN(d)) return _ErrParse;
                    if (!(d >= -9223372036854775808.0 && d < 9223372036854775808.0)) return _ErrParse;
                    if ((double)(long)d != d) return _ErrParse;
                    ll = (long)d;
                }
                if ((flags & _FlagGe0) != 0 && ll < 0) return _ErrLimit;
                if ((flags & _FlagGe1) != 0 && ll < 1) return _ErrLimit;
                Pos++;
                value = ll;
                return _Ok;
            }

            internal int GetSize(out long value, int flags)
            {
                return GetLongLong(out value, flags | _FlagGe0);
            }

            internal int GetUnsigned(out long value)
            {
                value = 0;
                long ll;
                int start = Pos;
                int rc = GetLongLong(out ll, _FlagGe0);
                if (rc != _Ok) return rc;
                if (ll > UInt32.MaxValue)
                {
                    Pos = start;
                    return _ErrLimit;
                }
                value = ll;
                return _Ok;
            }

            internal int GetDouble(out double value, int flags)
            {
                value = 0;
                if (AtEnd) return _ErrNoArg;
                double d;
                if (!RedisDouble.TryParseStrict(Args.Span(Pos), out d)) return _ErrParse;
                if ((flags & _FlagGe0) != 0 && d < 0.0) return _ErrLimit;
                if ((flags & _FlagGe1) != 0 && d < 1.0) return _ErrLimit;
                Pos++;
                value = d;
                return _Ok;
            }

            internal ArgCursor? Slice(long n)
            {
                if (n > Remaining) return null;
                ArgCursor slice = new ArgCursor(Args, Pos, Pos + (int)n);
                Pos += (int)n;
                return slice;
            }

            internal int GetVarArgs(out ArgCursor? slice)
            {
                slice = null;
                long n;
                int rc = GetUnsigned(out n);
                if (rc != _Ok) return rc;
                slice = Slice(n);
                if (slice == null) return _ErrNoArg;
                return _Ok;
            }
        }

        #endregion
    }
}

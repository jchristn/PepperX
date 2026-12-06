namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// A compiled RedisJSON path. A path is JSONPath when it starts with <c>$</c> followed by the end, <c>.</c>,
    /// <c>[</c> or <c>~</c>, or with <c>(</c>, or with a sign and then one of those, or with a function name and
    /// <c>(</c>; anything else is a legacy path, rewritten as RedisJSON does (<c>.</c> becomes <c>$</c>,
    /// <c>.a</c> becomes <c>$.a</c>, <c>a</c> becomes <c>$.a</c>) and answered with the first match only.
    /// A JSONPath that is not a lone path (arithmetic, functions, postfix methods, <c>~</c>) is a read-only
    /// projection.
    /// </summary>
    public sealed class JsonPath
    {
        #region Public-Members

        /// <summary>
        /// RedisJSON's bracket nesting limit for paths.
        /// </summary>
        public const int MaxNestingDepth = 128;

        /// <summary>
        /// The path as given.
        /// </summary>
        public string Original { get; }

        /// <summary>
        /// The path compiled (the rewritten form for a legacy path).
        /// </summary>
        public string Compiled { get; }

        /// <summary>
        /// True for a legacy path.
        /// </summary>
        public bool IsLegacy { get; }

        /// <summary>
        /// True for a projection (read-only computed expression).
        /// </summary>
        public bool IsProjection => _Projection != null;

        /// <summary>
        /// Number of path steps (0 for the root).
        /// </summary>
        public int Size => _Root.Count;

        /// <summary>
        /// True when the path can select at most one node (only keys, indexes and single-name unions).
        /// </summary>
        public bool IsStatic
        {
            get
            {
                foreach (JsonPathPair p in _Root)
                {
                    if (p.Rule == JsonPathRuleEnum.literal || p.Rule == JsonPathRuleEnum.number) continue;
                    if (p.Rule == JsonPathRuleEnum.numbers_list || p.Rule == JsonPathRuleEnum.string_list)
                    {
                        if (p.Inner.Count > 1) return false;
                        continue;
                    }
                    return false;
                }
                return true;
            }
        }

        /// <summary>
        /// True when the path is the root (<c>$</c> or legacy <c>.</c>).
        /// </summary>
        public bool IsRoot => _Projection == null && _Root.Count == 0;

        #endregion

        #region Private-Members

        private readonly List<JsonPathPair> _Root;
        private readonly JsonPathPair? _Projection;

        #endregion

        #region Constructors-and-Factories

        private JsonPath(string original, string compiled, bool legacy, List<JsonPathPair> root, JsonPathPair? projection)
        {
            Original = original;
            Compiled = compiled;
            IsLegacy = legacy;
            _Root = root;
            _Projection = projection;
        }

        /// <summary>
        /// Compile a path.
        /// </summary>
        /// <param name="path">Path text.</param>
        /// <returns>Compiled path.</returns>
        /// <exception cref="JsonPathException">The path does not compile, with RedisJSON's message.</exception>
        public static JsonPath Compile(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            bool legacy = !IsJsonPathSyntax(path);
            string compiled = path;
            if (legacy)
            {
                if (path == ".") compiled = "$";
                else if (path.StartsWith(".", StringComparison.Ordinal)) compiled = "$" + path;
                else compiled = "$." + path;
            }
            if (MaxBracketDepth(compiled) > MaxNestingDepth)
                throw new JsonPathException("Error occurred at position 0, JSONPath nesting too deep (max depth " + MaxNestingDepth.ToString(CultureInfo.InvariantCulture) + ")");
            byte[] input = Encoding.UTF8.GetBytes(compiled);
            List<JsonPathPair> pairs;
            int errorPosition;
            string errorMessage;
            if (!JsonPathGrammar.TryParse(input, out pairs, out errorPosition, out errorMessage))
            {
                string pos = errorPosition.ToString(CultureInfo.InvariantCulture);
                throw new JsonPathException("Error occurred at position " + pos + ", Error at position " + pos + ": " + errorMessage);
            }
            JsonPathPair expr = pairs[0];
            List<JsonPathPair>? root = Classify(expr);
            if (root != null) return new JsonPath(path, compiled, legacy, root, null);
            return new JsonPath(path, compiled, legacy, new List<JsonPathPair>(), expr);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a path is JSONPath syntax (as opposed to a legacy path).
        /// </summary>
        /// <param name="path">Path text.</param>
        /// <returns>True for JSONPath.</returns>
        public static bool IsJsonPathSyntax(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (path.Length == 0) return false;
            char c = path[0];
            if (c == '$') return RootedOrParen(path, 0);
            if (c == '(') return true;
            if (c == '-' || c == '+') return RootedOrParen(path, SkipSpaces(path, 1));
            if (IsAsciiLetter(c) || c == '_')
            {
                int n = 0;
                while (n < path.Length && (IsAsciiLetter(path[n]) || (path[n] >= '0' && path[n] <= '9') || path[n] == '_')) n++;
                int i = SkipSpaces(path, n);
                return i < path.Length && path[i] == '(';
            }
            return false;
        }

        /// <summary>
        /// Select the nodes the path addresses (in RedisJSON's order).
        /// </summary>
        /// <param name="root">Document root.</param>
        /// <returns>Matches.</returns>
        /// <exception cref="InvalidOperationException">The path is a projection.</exception>
        public IReadOnlyList<JsonPathMatch> Select(JsonValue root)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            if (_Projection != null) throw new InvalidOperationException("A projection selects no nodes.");
            List<JsonPathMatch> results = new List<JsonPathMatch>();
            new JsonPathEvaluator(root).Calc(_Root, 0, root, new List<string>(), results, 0);
            return results;
        }

        /// <summary>
        /// Evaluate a projection (or, for a plain path, the selected nodes).
        /// </summary>
        /// <param name="root">Document root.</param>
        /// <returns>Computed values.</returns>
        public IReadOnlyList<JsonValue> Evaluate(JsonValue root)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            if (_Projection == null)
            {
                List<JsonValue> values = new List<JsonValue>();
                foreach (JsonPathMatch m in Select(root)) values.Add(m.Value);
                return values;
            }
            return new JsonPathEvaluator(root).Project(_Projection);
        }

        /// <summary>
        /// The path without its last step when that step names exactly one object key (<c>foo</c> in
        /// <c>$.a.foo</c>, <c>$.a["foo"]</c> or <c>$..foo</c>), with the key; null otherwise.
        /// </summary>
        /// <param name="key">The popped key.</param>
        /// <returns>The parent path, or null.</returns>
        public JsonPath? WithoutLastObjectKey(out string? key)
        {
            key = null;
            if (_Root.Count == 0) return null;
            JsonPathPair last = _Root[_Root.Count - 1];
            if (last.Rule == JsonPathRuleEnum.literal) key = last.AsStr();
            else if (last.Rule == JsonPathRuleEnum.string_list && last.Inner.Count == 1) key = JsonPathEvaluator.Unescape(last.Inner[0]);
            else return null;
            List<JsonPathPair> parent = new List<JsonPathPair>(_Root);
            parent.RemoveAt(parent.Count - 1);
            return new JsonPath(Original, Compiled, IsLegacy, parent, null);
        }

        /// <summary>
        /// True when the last step is an index (a number or index list), as RedisJSON's <c>pop_last</c> reports.
        /// </summary>
        /// <returns>True for a trailing index.</returns>
        public bool LastIsIndex()
        {
            if (_Root.Count == 0) return false;
            JsonPathPair last = _Root[_Root.Count - 1];
            return last.Rule == JsonPathRuleEnum.number || (last.Rule == JsonPathRuleEnum.numbers_list && last.Inner.Count > 0);
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Original;
        }

        #endregion

        #region Private-Methods

        private static bool IsAsciiLetter(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        }

        private static int SkipSpaces(string s, int i)
        {
            while (i < s.Length && s[i] == ' ') i++;
            return i;
        }

        private static bool RootedOrParen(string s, int i)
        {
            if (i >= s.Length) return false;
            if (s[i] == '$') return i + 1 >= s.Length || s[i + 1] == '.' || s[i + 1] == '[' || s[i + 1] == '~';
            return s[i] == '(';
        }

        private static int MaxBracketDepth(string path)
        {
            int depth = 0;
            int max = 0;
            byte quote = 0;
            bool escaped = false;
            foreach (byte b in Encoding.UTF8.GetBytes(path))
            {
                if (quote != 0)
                {
                    if (escaped) escaped = false;
                    else if (b == '\\') escaped = true;
                    else if (b == quote) quote = 0;
                }
                else if (b == '\'' || b == '"')
                {
                    quote = b;
                }
                else if (b == '(' || b == '[')
                {
                    depth++;
                    max = Math.Max(max, depth);
                }
                else if (b == ')' || b == ']')
                {
                    if (depth > 0) depth--;
                }
            }
            return max;
        }

        private static List<JsonPathPair>? Classify(JsonPathPair expr)
        {
            List<JsonPathPair> terms = expr.Inner;
            if (terms.Count != 1) return null;
            List<JsonPathPair> factors = terms[0].Inner;
            if (factors.Count != 1) return null;
            List<JsonPathPair> inner = factors[0].Inner;
            if (inner.Count != 1) return null;
            JsonPathPair prim = inner[0];
            if (prim.Rule == JsonPathRuleEnum.from_root)
            {
                if (prim.Inner.Count == 0) return new List<JsonPathPair>();
                return prim.Inner[0].Inner;
            }
            if (prim.Rule == JsonPathRuleEnum.arith_expr) return Classify(prim);
            return null;
        }

        #endregion
    }
}

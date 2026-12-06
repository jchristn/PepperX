namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// A JSON document as an <see cref="ISearchDocument"/>: a path is a JSONPath (or legacy path) evaluated against
    /// the document. Strings and numbers become values, booleans become <c>true</c>/<c>false</c>, <c>null</c> is a
    /// null value, and an array contributes its scalar elements (so <c>$.tags</c> and <c>$.tags[*]</c> both index each
    /// tag, and a vector field reads an array of numbers). Values are read when asked and cached; call
    /// <see cref="Detach"/> once indexing is done so the document tree is not kept.
    /// </summary>
    internal sealed class JsonSearchDocument : ISearchDocument
    {
        #region Internal-Members

        /// <inheritdoc/>
        public string Key { get; }

        #endregion

        #region Private-Members

        private static readonly ConcurrentDictionary<string, JsonPath?> _Paths = new ConcurrentDictionary<string, JsonPath?>(StringComparer.Ordinal);
        private static int _MaxCachedPaths = 4096;
        private JsonValue? _Root;
        private readonly Dictionary<string, IReadOnlyList<SearchFieldValue>?> _Cache = new Dictionary<string, IReadOnlyList<SearchFieldValue>?>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="root">Document root (read only while indexing).</param>
        internal JsonSearchDocument(string key, JsonValue root)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            _Root = root ?? throw new ArgumentNullException(nameof(root));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Drop the reference to the document tree; cached values stay readable.
        /// </summary>
        internal void Detach()
        {
            _Root = null;
        }

        /// <summary>
        /// Compile a path once (null when it does not compile).
        /// </summary>
        /// <param name="path">Path.</param>
        /// <returns>Compiled path or null.</returns>
        internal static JsonPath? Compile(string path)
        {
            JsonPath? compiled;
            if (_Paths.TryGetValue(path, out compiled)) return compiled;
            try
            {
                compiled = JsonPath.Compile(path);
            }
            catch (JsonPathException)
            {
                compiled = null;
            }
            if (_Paths.Count < _MaxCachedPaths) _Paths[path] = compiled;
            return compiled;
        }

        /// <summary>
        /// The JSON values a path selects (empty when none or the path does not compile).
        /// </summary>
        /// <param name="root">Document.</param>
        /// <param name="path">Path.</param>
        /// <returns>Values.</returns>
        internal static IReadOnlyList<JsonValue> Select(JsonValue root, string path)
        {
            JsonPath? compiled = Compile(path);
            if (compiled == null) return Array.Empty<JsonValue>();
            return compiled.Evaluate(root);
        }

        /// <inheritdoc/>
        public bool TryGetValues(string path, out IReadOnlyList<SearchFieldValue> values)
        {
            IReadOnlyList<SearchFieldValue>? cached;
            if (_Cache.TryGetValue(path, out cached))
            {
                values = cached ?? Array.Empty<SearchFieldValue>();
                return cached != null;
            }
            if (_Root == null)
            {
                values = Array.Empty<SearchFieldValue>();
                return false;
            }
            IReadOnlyList<JsonValue> matches = Select(_Root, path);
            if (matches.Count == 0)
            {
                _Cache[path] = null;
                values = Array.Empty<SearchFieldValue>();
                return false;
            }
            List<SearchFieldValue> list = new List<SearchFieldValue>();
            foreach (JsonValue m in matches) AddValue(list, m, true);
            _Cache[path] = list;
            values = list;
            return true;
        }

        #endregion

        #region Private-Methods

        private static void AddValue(List<SearchFieldValue> list, JsonValue value, bool expandArray)
        {
            switch (value.Kind)
            {
                case JsonValueKindEnum.Null:
                    list.Add(SearchFieldValue.Null());
                    break;
                case JsonValueKindEnum.Boolean:
                    list.Add(SearchFieldValue.FromString(value.Boolean ? "true" : "false"));
                    break;
                case JsonValueKindEnum.String:
                    list.Add(SearchFieldValue.FromString(value.String));
                    break;
                case JsonValueKindEnum.Integer:
                case JsonValueKindEnum.Unsigned:
                case JsonValueKindEnum.Double:
                    list.Add(SearchFieldValue.FromNumber(value.ToDouble()));
                    break;
                case JsonValueKindEnum.Array:
                    if (!expandArray) break;
                    JsonArray array = value.Array;
                    for (int i = 0; i < array.Count; i++) AddValue(list, array[i], false);
                    break;
                default:
                    break;
            }
        }

        #endregion
    }
}

namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;

    /// <summary>
    /// One schema attribute of a search index, as <c>FT.INFO</c> reports it: the identifier (hash field or JSON path),
    /// the attribute name, the type, keyed options such as <c>WEIGHT</c> or <c>SEPARATOR</c>, and value-less flags such
    /// as <c>SORTABLE</c> or <c>NOSTEM</c>.
    /// </summary>
    public class SearchIndexAttribute
    {
        #region Public-Members

        /// <summary>The hash field or JSON path the attribute reads.</summary>
        public string Identifier { get; set; } = String.Empty;

        /// <summary>The attribute name used in queries (the <c>AS</c> name, or the identifier).</summary>
        public string Attribute { get; set; } = String.Empty;

        /// <summary>The field type: <c>TEXT</c>, <c>TAG</c>, <c>NUMERIC</c>, <c>GEO</c>, <c>GEOSHAPE</c>, or <c>VECTOR</c>.</summary>
        public string Type { get; set; } = String.Empty;

        /// <summary>Value-less flags, upper case, in reply order: <c>SORTABLE</c>, <c>UNF</c>, <c>NOSTEM</c>, <c>NOINDEX</c>,
        /// <c>CASESENSITIVE</c>, <c>WITHSUFFIXTRIE</c>, <c>INDEXEMPTY</c>, <c>INDEXMISSING</c>.</summary>
        public List<string> Flags
        {
            get
            {
                return _Flags;
            }
            set
            {
                _Flags = value ?? new List<string>();
            }
        }

        /// <summary>Keyed options as text, by the name the reply uses, for example <c>WEIGHT</c>, <c>SEPARATOR</c>,
        /// <c>PHONETIC</c>, <c>algorithm</c>, <c>data_type</c>, <c>dim</c>, or <c>distance_metric</c>.</summary>
        public Dictionary<string, string> Options
        {
            get
            {
                return _Options;
            }
            set
            {
                _Options = value ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>True when the attribute is <c>SORTABLE</c>.</summary>
        public bool Sortable
        {
            get
            {
                return HasFlag("SORTABLE");
            }
        }

        #endregion

        #region Private-Members

        private static readonly HashSet<string> _KnownFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SORTABLE", "UNF", "NOSTEM", "NOINDEX", "CASESENSITIVE", "WITHSUFFIXTRIE", "INDEXEMPTY", "INDEXMISSING"
        };

        private List<string> _Flags = new List<string>();
        private Dictionary<string, string> _Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty attribute.
        /// </summary>
        public SearchIndexAttribute()
        {
        }

        /// <summary>
        /// Parse one attribute. Accepts the flat array PepperX sends and Redis sends over RESP2 (alternating names and
        /// values, with value-less flags in between), or a map, as Redis sends over RESP3 (flags under <c>flags</c>).
        /// </summary>
        /// <param name="reply">The attribute reply.</param>
        /// <returns>The attribute.</returns>
        public static SearchIndexAttribute Parse(CommandReply reply)
        {
            if (reply == null) throw new ArgumentNullException(nameof(reply));
            SearchIndexAttribute attribute = new SearchIndexAttribute();

            if (reply.ValueKind == JsonValueKind.Object)
            {
                foreach (KeyValuePair<string, CommandReply> entry in reply.AsMap())
                {
                    if (String.Equals(entry.Key, "flags", StringComparison.OrdinalIgnoreCase) && entry.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (CommandReply flag in entry.Value.AsArray()) attribute.AddFlag(flag.AsString());
                        continue;
                    }
                    if (entry.Value.IsNull)
                    {
                        attribute.AddFlag(entry.Key);
                        continue;
                    }
                    attribute.Set(entry.Key, Text(entry.Value));
                }
                return attribute;
            }

            if (reply.ValueKind != JsonValueKind.Array) return attribute;
            List<CommandReply> items = reply.AsArray();
            int i = 0;
            while (i < items.Count)
            {
                string name = Text(items[i]);
                if (_KnownFlags.Contains(name) || i + 1 >= items.Count)
                {
                    attribute.AddFlag(name);
                    i++;
                    continue;
                }
                attribute.Set(name, Text(items[i + 1]));
                i += 2;
            }
            return attribute;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the attribute carries a flag, ignoring case.
        /// </summary>
        /// <param name="flag">Flag, for example <c>NOSTEM</c>.</param>
        /// <returns>True when present.</returns>
        public bool HasFlag(string flag)
        {
            foreach (string f in _Flags)
            {
                if (String.Equals(f, flag, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// A keyed option as text, ignoring case, or null when absent.
        /// </summary>
        /// <param name="name">Option name, for example <c>WEIGHT</c>.</param>
        /// <returns>The value, or null.</returns>
        public string? Option(string name)
        {
            return _Options.TryGetValue(name, out string? value) ? value : null;
        }

        #endregion

        #region Private-Methods

        private void AddFlag(string? flag)
        {
            if (!String.IsNullOrEmpty(flag)) _Flags.Add(flag.ToUpperInvariant());
        }

        private void Set(string name, string value)
        {
            if (String.Equals(name, "identifier", StringComparison.OrdinalIgnoreCase)) Identifier = value;
            else if (String.Equals(name, "attribute", StringComparison.OrdinalIgnoreCase)) Attribute = value;
            else if (String.Equals(name, "type", StringComparison.OrdinalIgnoreCase)) Type = value;
            else _Options[name] = value;
        }

        private static string Text(CommandReply reply)
        {
            if (reply.ValueKind == JsonValueKind.Array || reply.ValueKind == JsonValueKind.Object) return reply.ToString();
            return reply.AsString() ?? String.Empty;
        }

        #endregion
    }
}

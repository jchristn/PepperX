namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;

    /// <summary>
    /// A search index's definition and statistics, parsed from <c>FT.INFO</c>: the reply of the command interface or
    /// the body of <c>GET /v1.0/containers/{container}/indexes/{name}</c>. Every field of the reply stays available
    /// in <see cref="Fields"/>, under Redis's names.
    /// </summary>
    public class SearchIndexInfo
    {
        #region Public-Members

        /// <summary>Index name (<c>index_name</c>).</summary>
        public string IndexName { get; set; } = String.Empty;

        /// <summary>Index options such as <c>NOOFFSETS</c> or <c>SKIPINITIALSCAN</c> (<c>index_options</c>).</summary>
        public List<string> IndexOptions
        {
            get
            {
                return _IndexOptions;
            }
            set
            {
                _IndexOptions = value ?? new List<string>();
            }
        }

        /// <summary>The key type the index covers, <c>HASH</c> or <c>JSON</c> (<c>index_definition.key_type</c>).</summary>
        public string KeyType { get; set; } = String.Empty;

        /// <summary>Key prefixes the index covers (<c>index_definition.prefixes</c>); one empty string means every key.</summary>
        public List<string> Prefixes
        {
            get
            {
                return _Prefixes;
            }
            set
            {
                _Prefixes = value ?? new List<string>();
            }
        }

        /// <summary>
        /// The key prefixes as exact bytes, in the order of <see cref="Prefixes"/>. Taken from
        /// <c>PrefixesBase64</c> where the server sends it (for prefixes that are not valid UTF-8), from the
        /// base64 reply of the command interface, and otherwise from the UTF-8 bytes of <see cref="Prefixes"/>.
        /// </summary>
        public List<byte[]> PrefixBytes
        {
            get
            {
                return _PrefixBytes;
            }
            set
            {
                _PrefixBytes = value ?? new List<byte[]>();
            }
        }

        /// <summary>The <c>FILTER</c> expression, or null.</summary>
        public string? Filter { get; set; } = null;

        /// <summary>The default language when not English (<c>default_language</c>), or null.</summary>
        public string? DefaultLanguage { get; set; } = null;

        /// <summary>The default document score (<c>default_score</c>).</summary>
        public double DefaultScore { get; set; } = 1;

        /// <summary>Attributes of the schema, in order.</summary>
        public List<SearchIndexAttribute> Attributes
        {
            get
            {
                return _Attributes;
            }
            set
            {
                _Attributes = value ?? new List<SearchIndexAttribute>();
            }
        }

        /// <summary>Documents indexed (<c>num_docs</c>).</summary>
        public long NumDocs { get; set; } = 0;

        /// <summary>Highest document id assigned (<c>max_doc_id</c>).</summary>
        public long MaxDocId { get; set; } = 0;

        /// <summary>Distinct terms (<c>num_terms</c>).</summary>
        public long NumTerms { get; set; } = 0;

        /// <summary>Index records (<c>num_records</c>).</summary>
        public long NumRecords { get; set; } = 0;

        /// <summary>True while existing keys are still being indexed in the background (<c>indexing</c>).</summary>
        public bool Indexing { get; set; } = false;

        /// <summary>Background indexing progress from 0 to 1 (<c>percent_indexed</c>).</summary>
        public double PercentIndexed { get; set; } = 1;

        /// <summary>Keys that failed to index (<c>hash_indexing_failures</c>).</summary>
        public long HashIndexingFailures { get; set; } = 0;

        /// <summary>Total indexing time in milliseconds (<c>total_indexing_time</c>).</summary>
        public double TotalIndexingTimeMs { get; set; } = 0;

        /// <summary>Estimated index memory in megabytes (<c>total_index_memory_sz_mb</c>); an estimate on PepperX.</summary>
        public double TotalIndexMemoryMb { get; set; } = 0;

        /// <summary>Queries run against the index (<c>number_of_uses</c>).</summary>
        public long NumberOfUses { get; set; } = 0;

        /// <summary>Every field of the reply by its Redis name, including those without a property here.</summary>
        public Dictionary<string, CommandReply> Fields
        {
            get
            {
                return _Fields;
            }
            set
            {
                _Fields = value ?? new Dictionary<string, CommandReply>(StringComparer.Ordinal);
            }
        }

        #endregion

        #region Private-Members

        private List<string> _IndexOptions = new List<string>();
        private List<string> _Prefixes = new List<string>();
        private List<byte[]> _PrefixBytes = new List<byte[]>();
        private List<SearchIndexAttribute> _Attributes = new List<SearchIndexAttribute>();
        private Dictionary<string, CommandReply> _Fields = new Dictionary<string, CommandReply>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty report.
        /// </summary>
        public SearchIndexInfo()
        {
        }

        /// <summary>
        /// Parse an <c>FT.INFO</c> reply. Accepts a map (a JSON object, as PepperX sends and Redis sends over RESP3) or
        /// a flat array of alternating names and values (Redis's RESP2 shape); attributes may be flat arrays or maps.
        /// Numbers may arrive as JSON numbers or as text.
        /// </summary>
        /// <param name="reply">The reply.</param>
        /// <returns>The parsed report.</returns>
        /// <exception cref="InvalidOperationException">The reply is not a map.</exception>
        public static SearchIndexInfo Parse(CommandReply reply)
        {
            if (reply == null) throw new ArgumentNullException(nameof(reply));
            SearchIndexInfo info = new SearchIndexInfo();
            info.Fields = reply.AsMap();

            info.IndexName = Text(info.Fields, "index_name") ?? String.Empty;
            info.IndexOptions = Strings(Get(info.Fields, "index_options"));

            CommandReply? definition = Get(info.Fields, "index_definition");
            if (definition != null && !definition.IsNull)
            {
                Dictionary<string, CommandReply> def = definition.AsMap();
                info.KeyType = Text(def, "key_type") ?? String.Empty;
                info.Prefixes = Strings(Get(def, "prefixes"));
                info.PrefixBytes = PrefixByteList(Get(def, "prefixes"), Get(def, "PrefixesBase64") ?? Get(info.Fields, "PrefixesBase64"));
                info.Filter = Text(def, "filter");
                info.DefaultLanguage = Text(def, "default_language");
                info.DefaultScore = Double(def, "default_score") ?? 1;
            }

            CommandReply? attributes = Get(info.Fields, "attributes");
            if (attributes != null && attributes.ValueKind == JsonValueKind.Array)
            {
                foreach (CommandReply attribute in attributes.AsArray()) info.Attributes.Add(SearchIndexAttribute.Parse(attribute));
            }

            info.NumDocs = Integer(info.Fields, "num_docs") ?? 0;
            info.MaxDocId = Integer(info.Fields, "max_doc_id") ?? 0;
            info.NumTerms = Integer(info.Fields, "num_terms") ?? 0;
            info.NumRecords = Integer(info.Fields, "num_records") ?? 0;
            info.Indexing = (Double(info.Fields, "indexing") ?? 0) != 0;
            info.PercentIndexed = Double(info.Fields, "percent_indexed") ?? 1;
            info.HashIndexingFailures = Integer(info.Fields, "hash_indexing_failures") ?? 0;
            info.TotalIndexingTimeMs = Double(info.Fields, "total_indexing_time") ?? 0;
            info.TotalIndexMemoryMb = Double(info.Fields, "total_index_memory_sz_mb") ?? 0;
            info.NumberOfUses = Integer(info.Fields, "number_of_uses") ?? 0;
            return info;
        }

        /// <summary>
        /// Parse the JSON body of <c>GET /v1.0/containers/{container}/indexes/{name}</c>, or any JSON form of the reply.
        /// </summary>
        /// <param name="json">The JSON.</param>
        /// <returns>The parsed report.</returns>
        public static SearchIndexInfo Parse(JsonElement json)
        {
            return Parse(new CommandReply(json));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// An attribute by its attribute name or identifier, ignoring case, or null.
        /// </summary>
        /// <param name="name">Attribute name or identifier.</param>
        /// <returns>The attribute, or null.</returns>
        public SearchIndexAttribute? Attribute(string name)
        {
            foreach (SearchIndexAttribute attribute in _Attributes)
            {
                if (String.Equals(attribute.Attribute, name, StringComparison.OrdinalIgnoreCase)
                    || String.Equals(attribute.Identifier, name, StringComparison.OrdinalIgnoreCase))
                {
                    return attribute;
                }
            }
            return null;
        }

        #endregion

        #region Private-Methods

        private static CommandReply? Get(Dictionary<string, CommandReply> map, string name)
        {
            return map.TryGetValue(name, out CommandReply? value) ? value : null;
        }

        private static string? Text(Dictionary<string, CommandReply> map, string name)
        {
            CommandReply? value = Get(map, name);
            if (value == null || value.IsNull || value.ValueKind == JsonValueKind.Array || value.ValueKind == JsonValueKind.Object) return null;
            return value.AsString();
        }

        private static List<string> Strings(CommandReply? reply)
        {
            List<string> result = new List<string>();
            if (reply == null || reply.IsNull) return result;
            if (reply.ValueKind != JsonValueKind.Array)
            {
                result.Add(reply.AsString() ?? String.Empty);
                return result;
            }
            foreach (CommandReply item in reply.AsArray()) result.Add(item.AsString() ?? String.Empty);
            return result;
        }

        private static List<byte[]> PrefixByteList(CommandReply? prefixes, CommandReply? prefixesBase64)
        {
            List<byte[]> result = new List<byte[]>();
            List<CommandReply> items = new List<CommandReply>();
            if (prefixes != null && !prefixes.IsNull)
            {
                if (prefixes.ValueKind == JsonValueKind.Array) items.AddRange(prefixes.AsArray());
                else items.Add(prefixes);
            }

            List<CommandReply> encoded = new List<CommandReply>();
            if (prefixesBase64 != null && !prefixesBase64.IsNull && prefixesBase64.ValueKind == JsonValueKind.Array) encoded.AddRange(prefixesBase64.AsArray());

            int count = Math.Max(items.Count, encoded.Count);
            for (int i = 0; i < count; i++)
            {
                CommandReply? base64 = i < encoded.Count ? encoded[i] : null;
                if (base64 != null && !base64.IsNull && base64.Raw.ValueKind == JsonValueKind.String)
                {
                    result.Add(PepperXKey.FromBase64(base64.Raw.GetString() ?? String.Empty));
                    continue;
                }
                CommandReply? item = i < items.Count ? items[i] : null;
                result.Add(item == null || item.IsNull ? Array.Empty<byte>() : item.AsBytes() ?? Array.Empty<byte>());
            }
            return result;
        }

        private static long? Integer(Dictionary<string, CommandReply> map, string name)
        {
            double? value = Double(map, name);
            return value.HasValue && !System.Double.IsNaN(value.Value) && !System.Double.IsInfinity(value.Value) ? (long)value.Value : null;
        }

        private static double? Double(Dictionary<string, CommandReply> map, string name)
        {
            CommandReply? value = Get(map, name);
            if (value == null || value.IsNull) return null;
            if (value.ValueKind == JsonValueKind.True) return 1;
            if (value.ValueKind == JsonValueKind.False) return 0;
            try
            {
                return value.AsDouble();
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        #endregion
    }
}

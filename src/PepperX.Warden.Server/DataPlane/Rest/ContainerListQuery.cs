namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// PepperX's container enumeration query (<c>GET /v1.0/containers</c> parameters or the
    /// <c>POST /v1.0/containers/enumerate</c> body), applied by Warden to a tenant's frontend containers (W8.5). Not
    /// thread-safe; one per request.
    /// </summary>
    public sealed class ContainerListQuery
    {
        /// <summary>
        /// Page size, 1 to the configured maximum. Default 100.
        /// </summary>
        public int MaxResults { get; set; } = 100;

        /// <summary>
        /// Offset. Default 0.
        /// </summary>
        public int Skip { get; set; } = 0;

        /// <summary>
        /// Ordering: <c>CreatedAscending</c>, <c>CreatedDescending</c> (default), <c>KeyAscending</c>, or
        /// <c>KeyDescending</c>.
        /// </summary>
        public string Ordering { get; set; } = "CreatedDescending";

        /// <summary>
        /// Name prefix, or null.
        /// </summary>
        public string? Prefix { get; set; } = null;

        /// <summary>
        /// Name suffix, or null.
        /// </summary>
        public string? Suffix { get; set; } = null;

        /// <summary>
        /// Whether name and tag filters ignore case.
        /// </summary>
        public bool CaseInsensitive { get; set; } = false;

        /// <summary>
        /// Exact frontend names, or null for every container.
        /// </summary>
        public HashSet<string>? Names { get; set; } = null;

        /// <summary>
        /// Tags every container must carry, or null.
        /// </summary>
        public Dictionary<string, string>? Tags { get; set; } = null;

        /// <summary>
        /// Created on or after, or null.
        /// </summary>
        public DateTime? CreatedAfterUtc { get; set; } = null;

        /// <summary>
        /// Created before, or null.
        /// </summary>
        public DateTime? CreatedBeforeUtc { get; set; } = null;

        /// <summary>
        /// Continuation token from a previous page, or null.
        /// </summary>
        public string? ContinuationToken { get; set; } = null;

        private static readonly string[] _Orderings = new string[] { "CreatedAscending", "CreatedDescending", "KeyAscending", "KeyDescending" };

        /// <summary>
        /// Read the query string form.
        /// </summary>
        /// <param name="query">Query parameters.</param>
        /// <param name="maxResults">The largest page allowed.</param>
        /// <returns>A problem to report as 400, or null.</returns>
        public string? FromQuery(NameValueCollection query, int maxResults)
        {
            ArgumentNullException.ThrowIfNull(query);
            string? problem = SetMax(query.Get("maxResults"), maxResults);
            if (problem != null) return problem;
            string? skip = query.Get("skip");
            if (skip != null)
            {
                int value;
                if (!Int32.TryParse(skip, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < 0) return "skip must be a non-negative integer.";
                Skip = value;
            }

            problem = SetOrdering(query.Get("ordering"));
            if (problem != null) return problem;
            Prefix = query.Get("prefix");
            Suffix = query.Get("suffix");
            CaseInsensitive = String.Equals(query.Get("caseInsensitive"), "true", StringComparison.OrdinalIgnoreCase);
            ContinuationToken = query.Get("continuationToken");
            string? names = query.Get("names");
            if (!String.IsNullOrEmpty(names))
            {
                return SetNames(new List<string>(names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            }

            return null;
        }

        /// <summary>
        /// Read the JSON body form.
        /// </summary>
        /// <param name="body">Body.</param>
        /// <param name="maxResults">The largest page allowed.</param>
        /// <returns>A problem to report as 400, or null.</returns>
        public string? FromBody(JsonObject body, int maxResults)
        {
            ArgumentNullException.ThrowIfNull(body);
            JsonNode? max = RestPayload.Get(body, "MaxResults");
            if (max != null)
            {
                int? value = RestPayload.GetInt(body, "MaxResults");
                if (value == null) return "MaxResults must be an integer.";
                MaxResults = Math.Clamp(value.Value, 1, maxResults);
            }
            else
            {
                MaxResults = Math.Min(MaxResults, maxResults);
            }

            if (RestPayload.Get(body, "Skip") != null)
            {
                int? skip = RestPayload.GetInt(body, "Skip");
                if (skip == null || skip.Value < 0) return "Skip must be a non-negative integer.";
                Skip = skip.Value;
            }

            string? problem = SetOrdering(RestPayload.GetString(body, "Ordering"));
            if (problem != null) return problem;
            Prefix = RestPayload.GetString(body, "Prefix");
            Suffix = RestPayload.GetString(body, "Suffix");
            JsonValue? ci = RestPayload.Get(body, "CaseInsensitive") as JsonValue;
            CaseInsensitive = ci != null && ci.GetValueKind() == JsonValueKind.True;
            ContinuationToken = RestPayload.GetString(body, "ContinuationToken");
            bool valid;
            List<string>? names = RestPayload.GetStrings(body, "Names", out valid);
            if (!valid) return "Names must be an array of strings.";
            if (names != null && names.Count > 0)
            {
                problem = SetNames(names);
                if (problem != null) return problem;
            }

            JsonObject? tags = RestPayload.Get(body, "Tags") as JsonObject;
            if (tags != null && tags.Count > 0)
            {
                Tags = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, JsonNode?> tag in tags)
                {
                    JsonValue? value = tag.Value as JsonValue;
                    if (value == null || value.GetValueKind() != JsonValueKind.String) return "Tags must map strings to strings.";
                    Tags[tag.Key] = value.GetValue<string>();
                }
            }

            DateTime? after;
            DateTime? before;
            if (!TryDate(body, "CreatedAfterUtc", out after)) return "CreatedAfterUtc must be a timestamp.";
            if (!TryDate(body, "CreatedBeforeUtc", out before)) return "CreatedBeforeUtc must be a timestamp.";
            CreatedAfterUtc = after;
            CreatedBeforeUtc = before;
            return null;
        }

        /// <summary>
        /// Whether a container passes the name and date filters.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <returns>True when it matches.</returns>
        public bool Matches(FrontendContainer container)
        {
            ArgumentNullException.ThrowIfNull(container);
            StringComparison comparison = CaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (Names != null && !Names.Contains(container.Name)) return false;
            if (!String.IsNullOrEmpty(Prefix) && !container.Name.StartsWith(Prefix, comparison)) return false;
            if (!String.IsNullOrEmpty(Suffix) && !container.Name.EndsWith(Suffix, comparison)) return false;
            if (CreatedAfterUtc != null && container.CreatedUtc < CreatedAfterUtc.Value) return false;
            if (CreatedBeforeUtc != null && container.CreatedUtc >= CreatedBeforeUtc.Value) return false;
            return true;
        }

        /// <summary>
        /// Sort in the requested order (key orderings sort frontend names).
        /// </summary>
        /// <param name="containers">Containers, sorted in place.</param>
        public void Sort(List<FrontendContainer> containers)
        {
            ArgumentNullException.ThrowIfNull(containers);
            switch (Ordering)
            {
                case "KeyAscending":
                    containers.Sort((a, b) => String.CompareOrdinal(a.Name, b.Name));
                    break;
                case "KeyDescending":
                    containers.Sort((a, b) => String.CompareOrdinal(b.Name, a.Name));
                    break;
                case "CreatedAscending":
                    containers.Sort((a, b) => a.CreatedUtc != b.CreatedUtc ? a.CreatedUtc.CompareTo(b.CreatedUtc) : String.CompareOrdinal(a.Id, b.Id));
                    break;
                default:
                    containers.Sort((a, b) => a.CreatedUtc != b.CreatedUtc ? b.CreatedUtc.CompareTo(a.CreatedUtc) : String.CompareOrdinal(b.Id, a.Id));
                    break;
            }
        }

        private string? SetMax(string? raw, int maxResults)
        {
            if (raw == null)
            {
                MaxResults = Math.Min(MaxResults, maxResults);
                return null;
            }

            int value;
            if (!Int32.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return "maxResults must be an integer.";
            MaxResults = Math.Clamp(value, 1, maxResults);
            return null;
        }

        private string? SetOrdering(string? raw)
        {
            if (String.IsNullOrEmpty(raw)) return null;
            foreach (string ordering in _Orderings)
            {
                if (String.Equals(ordering, raw, StringComparison.OrdinalIgnoreCase))
                {
                    Ordering = ordering;
                    return null;
                }
            }

            return "Ordering must be one of " + String.Join(", ", _Orderings) + ".";
        }

        private string? SetNames(List<string> names)
        {
            if (names.Count > 1000) return "Names accepts at most 1000 container names.";
            Names = new HashSet<string>(names, StringComparer.Ordinal);
            return null;
        }

        private static bool TryDate(JsonObject body, string name, out DateTime? value)
        {
            value = null;
            JsonNode? node = RestPayload.Get(body, name);
            if (node == null) return true;
            string? text = RestPayload.GetString(body, name);
            DateTime parsed;
            if (text == null || !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed)) return false;
            value = parsed;
            return true;
        }
    }
}

namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Reads <c>CLIENT INFO</c> and <c>CLIENT LIST</c> lines, and compares Warden's line of a connection with the node's.
    /// </summary>
    public static class RespClientFields
    {
        /// <summary>
        /// The fields of one line.
        /// </summary>
        /// <param name="text">Line, or the reply that contains it.</param>
        /// <returns>Fields by name.</returns>
        public static Dictionary<string, string> Parse(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            Dictionary<string, string> fields = new Dictionary<string, string>(StringComparer.Ordinal);
            int start = text.IndexOf("id=", StringComparison.Ordinal);
            if (start < 0) throw new InvalidOperationException("Not a client line: " + text);
            foreach (string word in text.Substring(start).Split('\n')[0].Split(' '))
            {
                int equals = word.IndexOf('=', StringComparison.Ordinal);
                if (equals > 0) fields[word.Substring(0, equals)] = word.Substring(equals + 1).TrimEnd('\r');
            }

            return fields;
        }

        /// <summary>
        /// The line of one connection in a <c>CLIENT LIST</c> reply.
        /// </summary>
        /// <param name="list">Reply.</param>
        /// <param name="id">Connection id.</param>
        /// <returns>Fields by name.</returns>
        public static Dictionary<string, string> Find(string list, string id)
        {
            ArgumentNullException.ThrowIfNull(list);
            foreach (string line in list.Split('\n'))
            {
                if (line.Contains("id=" + id + " ", StringComparison.Ordinal) && Parse(line)["id"] == id) return Parse(line);
            }

            throw new InvalidOperationException("The node has no connection " + id + ".");
        }

        /// <summary>
        /// What differs between Warden's view and the node's state.
        /// </summary>
        /// <param name="own">Warden's line.</param>
        /// <param name="real">The node's line.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <returns>The difference, or null.</returns>
        public static string? Difference(Dictionary<string, string> own, Dictionary<string, string> real, string tenantId)
        {
            ArgumentNullException.ThrowIfNull(own);
            ArgumentNullException.ThrowIfNull(real);
            string? selected;
            string view = own.TryGetValue("container", out selected) ? selected : "resp" + own["db"];
            string? container;
            if (!real.TryGetValue("container", out container)) return "Warden is on " + view + ", the node connection on its own database " + real["db"];

            // A connection that has no container yet shows database 0 in Warden.
            bool none = container.StartsWith("wdn-none-", StringComparison.Ordinal) && view == "resp0";
            if (!none && container != FakeRespContainerResolver.Backend(tenantId, view)) return "Warden is on " + view + ", the node on " + container;
            if ((own["multi"] == "-1") != (real["multi"] == "-1")) return "multi: Warden " + own["multi"] + ", node " + real["multi"];
            foreach (string field in new string[] { "sub", "psub", "ssub", "resp" })
            {
                if (own[field] != real[field]) return field + ": Warden " + own[field] + ", node " + real[field];
            }

            return null;
        }
    }
}

namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Text.RegularExpressions;
    using PepperX.Core.S3;

    /// <summary>
    /// Outbound owner rewrite for the S3 surface (S3_IMPROVEMENTS_PLAN.md Q6, S16): a node reports the owner
    /// <c>pepperx</c> (<see cref="S3AccessControl.NodeOwnerId"/>); through Warden the owner is the tenant, so the
    /// <c>ID</c> becomes the tenant GUID and the <c>DisplayName</c> the tenant name inside every <c>Owner</c>,
    /// <c>Initiator</c>, and <c>Grantee</c> element (ACLs, <c>ListObjects</c>, <c>ListObjectVersions</c>,
    /// <c>ListParts</c>, <c>ListMultipartUploads</c>). Only those elements change, so a lifecycle rule or a key named
    /// <c>pepperx</c> is left alone. Thread-safe.
    /// </summary>
    public static class S3OwnerRewriter
    {
        private static readonly Regex _Blocks = new Regex("<(Owner|Initiator|Grantee)(\\s[^>]*)?>(.*?)</\\1>", RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.Singleline, TimeSpan.FromSeconds(2));
        private static readonly Regex _Fields = new Regex("<(ID|DisplayName)>([^<]*)</\\1>", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(2));

        /// <summary>
        /// Rewrite the node's owner to the tenant in an XML body.
        /// </summary>
        /// <param name="xml">Body, or null.</param>
        /// <param name="ownerId">Tenant GUID.</param>
        /// <param name="displayName">Tenant name.</param>
        /// <returns>The rewritten body, or the input when nothing matched; empty for null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="ownerId"/> or <paramref name="displayName"/> is null.</exception>
        public static string Rewrite(string? xml, string ownerId, string displayName)
        {
            ArgumentNullException.ThrowIfNull(ownerId);
            ArgumentNullException.ThrowIfNull(displayName);
            if (String.IsNullOrEmpty(xml)) return xml ?? String.Empty;
            if (xml.IndexOf(S3AccessControl.NodeOwnerId, StringComparison.Ordinal) < 0) return xml;
            string id = S3Xml.Escape(ownerId);
            string name = S3Xml.Escape(displayName);
            return _Blocks.Replace(xml, block =>
            {
                string inner = block.Groups[3].Value;
                string replaced = _Fields.Replace(inner, field =>
                {
                    if (!String.Equals(field.Groups[2].Value, S3AccessControl.NodeOwnerId, StringComparison.Ordinal)) return field.Value;
                    string element = field.Groups[1].Value;
                    return "<" + element + ">" + (element == "ID" ? id : name) + "</" + element + ">";
                });

                if (String.Equals(inner, replaced, StringComparison.Ordinal)) return block.Value;
                string tag = block.Groups[1].Value;
                return "<" + tag + block.Groups[2].Value + ">" + replaced + "</" + tag + ">";
            });
        }
    }
}

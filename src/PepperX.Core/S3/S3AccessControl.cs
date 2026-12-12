namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Security;
    using System.Text;
    using System.Xml;
    using System.Xml.Linq;

    /// <summary>
    /// ACLs and Object Ownership as a PepperX bucket presents them (S3_IMPROVEMENTS_PLAN.md S16, D1): every bucket is an
    /// Amazon S3 bucket with Object Ownership <c>BucketOwnerEnforced</c>, that is with ACLs disabled. ACL reads return
    /// the owner with <c>FULL_CONTROL</c>; an ACL write that asks for exactly that (the canned ACLs <c>private</c> and
    /// <c>bucket-owner-full-control</c>, or a policy granting only the owner <c>FULL_CONTROL</c>) succeeds and changes
    /// nothing; any other is refused with <c>400 AccessControlListNotSupported</c>, as Amazon S3 refuses it on such a
    /// bucket. The node and Warden share this code (D4). Thread-safe.
    /// </summary>
    public static class S3AccessControl
    {
        #region Public-Members

        /// <summary>
        /// The owner ID and display name a node reports (<c>pepperx</c>) wherever S3 carries an owner: ACLs, listings,
        /// multipart results. Warden replaces it with the tenant GUID and the tenant name (Q6).
        /// </summary>
        public const string NodeOwnerId = "pepperx";

        /// <summary>
        /// The one Object Ownership setting a PepperX bucket has.
        /// </summary>
        public const string BucketOwnerEnforced = "BucketOwnerEnforced";

        /// <summary>
        /// The canned ACL request header.
        /// </summary>
        public const string CannedAclHeader = "x-amz-acl";

        /// <summary>
        /// The Object Ownership request header of <c>CreateBucket</c>.
        /// </summary>
        public const string ObjectOwnershipHeader = "x-amz-object-ownership";

        /// <summary>
        /// The prefix of the explicit grant request headers (<c>x-amz-grant-read</c>, <c>-write</c>, <c>-read-acp</c>,
        /// <c>-write-acp</c>, <c>-full-control</c>).
        /// </summary>
        public const string GrantHeaderPrefix = "x-amz-grant-";

        #endregion

        #region Private-Members

        private const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";
        private const string FullControl = "FULL_CONTROL";
        private const string CanonicalUser = "CanonicalUser";

        private static readonly HashSet<string> _OwnerOnlyCannedAcls = new HashSet<string>(StringComparer.Ordinal)
        {
            "private", "bucket-owner-full-control"
        };

        private static readonly HashSet<string> _OtherCannedAcls = new HashSet<string>(StringComparer.Ordinal)
        {
            "public-read", "public-read-write", "authenticated-read", "aws-exec-read", "bucket-owner-read", "log-delivery-write"
        };

        private static readonly HashSet<string> _OtherOwnerships = new HashSet<string>(StringComparer.Ordinal)
        {
            "BucketOwnerPreferred", "ObjectWriter"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Decide the ACL request headers of a write (<c>PutObject</c>, <c>CopyObject</c>, <c>CreateMultipartUpload</c>,
        /// <c>CreateBucket</c>, <c>PutBucketAcl</c>, <c>PutObjectAcl</c>). <c>x-amz-acl</c> absent, <c>private</c>, or
        /// <c>bucket-owner-full-control</c> is <see cref="S3AclVerdictEnum.Accepted"/>; another canned ACL Amazon S3
        /// defines, or any <c>x-amz-grant-*</c> header, is <see cref="S3AclVerdictEnum.NotSupported"/>; a canned ACL
        /// Amazon S3 does not define is <see cref="S3AclVerdictEnum.Malformed"/> (Amazon S3: <c>400 InvalidArgument</c>).
        /// </summary>
        /// <param name="cannedAcl">The <c>x-amz-acl</c> value, or null when absent.</param>
        /// <param name="headerNames">The names of every request header. Null is none.</param>
        /// <param name="offending">The header that decided a refusal, or null when accepted.</param>
        /// <returns>The verdict.</returns>
        public static S3AclVerdictEnum CheckHeaders(string? cannedAcl, IEnumerable<string>? headerNames, out string? offending)
        {
            offending = null;
            if (headerNames != null)
            {
                foreach (string name in headerNames)
                {
                    if (name != null && name.StartsWith(GrantHeaderPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        offending = name.ToLowerInvariant();
                        return S3AclVerdictEnum.NotSupported;
                    }
                }
            }

            if (cannedAcl == null) return S3AclVerdictEnum.Accepted;
            string value = cannedAcl.Trim();
            if (_OwnerOnlyCannedAcls.Contains(value)) return S3AclVerdictEnum.Accepted;
            offending = CannedAclHeader;
            return _OtherCannedAcls.Contains(value) ? S3AclVerdictEnum.NotSupported : S3AclVerdictEnum.Malformed;
        }

        /// <summary>
        /// Whether a request carries any ACL header (<c>x-amz-acl</c> or an <c>x-amz-grant-*</c>).
        /// </summary>
        /// <param name="headerNames">The names of every request header. Null is none.</param>
        /// <returns>True when one is present.</returns>
        public static bool HasAclHeaders(IEnumerable<string>? headerNames)
        {
            if (headerNames == null) return false;
            foreach (string name in headerNames)
            {
                if (name == null) continue;
                if (String.Equals(name, CannedAclHeader, StringComparison.OrdinalIgnoreCase)) return true;
                if (name.StartsWith(GrantHeaderPrefix, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>
        /// Decide an <c>AccessControlPolicy</c> body (<c>PutBucketAcl</c>, <c>PutObjectAcl</c>). It is
        /// <see cref="S3AclVerdictEnum.Accepted"/> when it names an owner and grants <c>FULL_CONTROL</c> to that owner
        /// (a <c>CanonicalUser</c> with the owner's ID) and nothing else; <see cref="S3AclVerdictEnum.NotSupported"/>
        /// when it parses but grants anything else (another grantee, a group, an email address, a lesser permission, or
        /// no grant at all); <see cref="S3AclVerdictEnum.Malformed"/> when it is not an <c>AccessControlPolicy</c> with
        /// an <c>Owner/ID</c> and an <c>AccessControlList</c> of well-formed grants. The owner ID itself is not compared
        /// with the node's: behind Warden it is the tenant GUID (Q6), which a node does not know.
        /// </summary>
        /// <param name="body">Body bytes. Null or empty is <see cref="S3AclVerdictEnum.Malformed"/>.</param>
        /// <returns>The verdict.</returns>
        public static S3AclVerdictEnum CheckPolicy(byte[]? body)
        {
            XElement? root = Parse(body);
            if (root == null || root.Name.LocalName != "AccessControlPolicy") return S3AclVerdictEnum.Malformed;

            XElement? owner = Child(root, "Owner");
            string? ownerId = owner == null ? null : Child(owner, "ID")?.Value.Trim();
            if (String.IsNullOrEmpty(ownerId)) return S3AclVerdictEnum.Malformed;

            XElement? list = Child(root, "AccessControlList");
            if (list == null) return S3AclVerdictEnum.Malformed;

            int grants = 0;
            bool onlyOwner = true;
            foreach (XElement grant in list.Elements())
            {
                if (grant.Name.LocalName != "Grant") return S3AclVerdictEnum.Malformed;
                XElement? grantee = Child(grant, "Grantee");
                XElement? permission = Child(grant, "Permission");
                if (grantee == null || permission == null) return S3AclVerdictEnum.Malformed;
                grants++;

                string? type = grantee.Attribute(XName.Get("type", XsiNamespace))?.Value;
                string? id = Child(grantee, "ID")?.Value.Trim();
                bool canonical = type == null ? Child(grantee, "URI") == null && Child(grantee, "EmailAddress") == null : String.Equals(TypeName(type), CanonicalUser, StringComparison.Ordinal);
                if (!canonical || !String.Equals(id, ownerId, StringComparison.Ordinal) || !String.Equals(permission.Value.Trim(), FullControl, StringComparison.Ordinal))
                {
                    onlyOwner = false;
                }
            }

            return grants > 0 && onlyOwner ? S3AclVerdictEnum.Accepted : S3AclVerdictEnum.NotSupported;
        }

        /// <summary>
        /// Decide an <c>OwnershipControls</c> body (<c>PutBucketOwnershipControls</c>). One rule with
        /// <c>BucketOwnerEnforced</c> is <see cref="S3AclVerdictEnum.Accepted"/>; one with <c>BucketOwnerPreferred</c>
        /// or <c>ObjectWriter</c> is <see cref="S3AclVerdictEnum.NotSupported"/>; anything else (no rule, more than one,
        /// another value, not XML) is <see cref="S3AclVerdictEnum.Malformed"/>.
        /// </summary>
        /// <param name="body">Body bytes. Null or empty is <see cref="S3AclVerdictEnum.Malformed"/>.</param>
        /// <returns>The verdict.</returns>
        public static S3AclVerdictEnum CheckOwnershipControls(byte[]? body)
        {
            XElement? root = Parse(body);
            if (root == null || root.Name.LocalName != "OwnershipControls") return S3AclVerdictEnum.Malformed;
            string? value = null;
            int rules = 0;
            foreach (XElement rule in root.Elements())
            {
                if (rule.Name.LocalName != "Rule") return S3AclVerdictEnum.Malformed;
                rules++;
                value = Child(rule, "ObjectOwnership")?.Value.Trim();
            }

            if (rules != 1 || value == null) return S3AclVerdictEnum.Malformed;
            return CheckObjectOwnership(value);
        }

        /// <summary>
        /// Decide an Object Ownership value (the <c>x-amz-object-ownership</c> header of <c>CreateBucket</c>, or the
        /// rule of <c>PutBucketOwnershipControls</c>).
        /// </summary>
        /// <param name="value">Value, or null when absent (accepted).</param>
        /// <returns><see cref="S3AclVerdictEnum.Accepted"/> for <c>BucketOwnerEnforced</c> or none,
        /// <see cref="S3AclVerdictEnum.NotSupported"/> for the other values Amazon S3 defines, and
        /// <see cref="S3AclVerdictEnum.Malformed"/> otherwise.</returns>
        public static S3AclVerdictEnum CheckObjectOwnership(string? value)
        {
            if (value == null) return S3AclVerdictEnum.Accepted;
            string trimmed = value.Trim();
            if (String.Equals(trimmed, BucketOwnerEnforced, StringComparison.Ordinal)) return S3AclVerdictEnum.Accepted;
            return _OtherOwnerships.Contains(trimmed) ? S3AclVerdictEnum.NotSupported : S3AclVerdictEnum.Malformed;
        }

        /// <summary>
        /// Build the <c>AccessControlPolicy</c> of <c>GetBucketAcl</c> and <c>GetObjectAcl</c>: the owner, and one
        /// <c>FULL_CONTROL</c> grant to the owner.
        /// </summary>
        /// <param name="ownerId">Owner ID.</param>
        /// <param name="displayName">Owner display name.</param>
        /// <returns>The XML document.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static string PolicyXml(string ownerId, string displayName)
        {
            ArgumentNullException.ThrowIfNull(ownerId);
            ArgumentNullException.ThrowIfNull(displayName);
            string id = Escape(ownerId);
            string name = Escape(displayName);
            StringBuilder sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.Append("<AccessControlPolicy xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">");
            sb.Append("<Owner><ID>").Append(id).Append("</ID><DisplayName>").Append(name).Append("</DisplayName></Owner>");
            sb.Append("<AccessControlList><Grant>");
            sb.Append("<Grantee xmlns:xsi=\"").Append(XsiNamespace).Append("\" xsi:type=\"").Append(CanonicalUser).Append("\">");
            sb.Append("<ID>").Append(id).Append("</ID><DisplayName>").Append(name).Append("</DisplayName></Grantee>");
            sb.Append("<Permission>").Append(FullControl).Append("</Permission>");
            sb.Append("</Grant></AccessControlList></AccessControlPolicy>");
            return sb.ToString();
        }

        /// <summary>
        /// Build the <c>OwnershipControls</c> of <c>GetBucketOwnershipControls</c>: one rule, <c>BucketOwnerEnforced</c>.
        /// </summary>
        /// <returns>The XML document.</returns>
        public static string OwnershipControlsXml()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
                + "<OwnershipControls xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Rule><ObjectOwnership>"
                + BucketOwnerEnforced
                + "</ObjectOwnership></Rule></OwnershipControls>";
        }

        #endregion

        #region Private-Methods

        private static XElement? Parse(byte[]? body)
        {
            if (body == null || body.Length == 0) return null;
            try
            {
                XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using (MemoryStream stream = new MemoryStream(body, false))
                using (XmlReader reader = XmlReader.Create(stream, settings))
                {
                    return XDocument.Load(reader).Root;
                }
            }
            catch (XmlException)
            {
                return null;
            }
        }

        private static XElement? Child(XElement parent, string localName)
        {
            foreach (XElement element in parent.Elements())
            {
                if (element.Name.LocalName == localName) return element;
            }

            return null;
        }

        private static string TypeName(string qualified)
        {
            // xsi:type is a QName ("CanonicalUser", or with a prefix).
            int colon = qualified.IndexOf(':');
            return (colon < 0 ? qualified : qualified.Substring(colon + 1)).Trim();
        }

        private static string Escape(string value)
        {
            return SecurityElement.Escape(value) ?? String.Empty;
        }

        #endregion
    }
}

namespace PepperX.Core.S3
{
    /// <summary>
    /// What <see cref="S3AccessControl"/> decides about an ACL or ownership request (S3_IMPROVEMENTS_PLAN.md S16, D1).
    /// </summary>
    public enum S3AclVerdictEnum
    {
        /// <summary>The request asks for what a PepperX bucket already is (the owner has full control, ACLs are disabled): it succeeds and changes nothing.</summary>
        Accepted = 0,

        /// <summary>The request asks for an ACL or an ownership setting PepperX cannot honor: <c>400 AccessControlListNotSupported</c> for an ACL, <c>400 InvalidRequest</c> for Object Ownership.</summary>
        NotSupported = 1,

        /// <summary>The request does not parse (a body that is not the S3 schema, a canned ACL Amazon S3 does not define): <c>400 MalformedACLError</c>, <c>MalformedXML</c>, or <c>InvalidArgument</c>.</summary>
        Malformed = 2
    }
}

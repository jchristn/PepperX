namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Stage spans opened on the <c>PepperX.Warden</c> activity source (W6.7). The span name is <c>stage:</c> plus the value
    /// name, for example <c>stage:Authorize</c>.
    /// </summary>
    public enum StageSpanEnum
    {
        /// <summary>
        /// Request classification.
        /// </summary>
        Classify,

        /// <summary>
        /// Authentication.
        /// </summary>
        Authenticate,

        /// <summary>
        /// Authorization.
        /// </summary>
        Authorize,

        /// <summary>
        /// Rewriting the request toward the node.
        /// </summary>
        RewriteIn,

        /// <summary>
        /// Rewriting the response toward the client.
        /// </summary>
        RewriteOut
    }
}

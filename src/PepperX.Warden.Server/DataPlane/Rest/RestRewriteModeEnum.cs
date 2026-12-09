namespace PepperX.Warden.Server.DataPlane.Rest
{
    /// <summary>
    /// What the REST response transform does with a forwarded response body.
    /// </summary>
    public enum RestRewriteModeEnum
    {
        /// <summary>
        /// Nothing: the response is relayed as the node sent it (system administrator routes, anonymous routes).
        /// </summary>
        None,

        /// <summary>
        /// Headers only: the body is tenant data streamed untouched (object reads, HEAD).
        /// </summary>
        Headers,

        /// <summary>
        /// Error bodies only: successful bodies are tenant data (command and transaction replies).
        /// </summary>
        ErrorsOnly,

        /// <summary>
        /// JSON: backend names become frontend names, container IDs and RESP indexes become the tenant's, and rows
        /// naming containers the caller cannot see are dropped.
        /// </summary>
        Json,

        /// <summary>
        /// The OpenAPI document: Warden's security schemes, token routes, and administrator-only markers are added.
        /// </summary>
        OpenApi
    }
}

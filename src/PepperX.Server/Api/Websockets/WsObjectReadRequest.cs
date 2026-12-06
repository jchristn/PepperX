namespace PepperX.Server.Api.Websockets
{
    /// <summary>
    /// Optional body of an <see cref="WsOperationEnum.ObjectRead"/> request: member paging for a structured value
    /// (the same as REST's <c>offset</c> and <c>count</c> query parameters). Ignored for strings.
    /// </summary>
    public class WsObjectReadRequest
    {
        #region Public-Members

        /// <summary>
        /// Members to skip (zero or greater), or null for zero.
        /// </summary>
        public long? Offset { get; set; } = null;

        /// <summary>
        /// Members to return (zero or greater), or null for as many as <c>Storage.MaxRenderMembers</c> allows.
        /// </summary>
        public long? Count { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WsObjectReadRequest()
        {
        }

        #endregion
    }
}

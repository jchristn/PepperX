namespace PepperX.Server.Api.Websockets
{
    using PepperX.Core.Enums;

    /// <summary>
    /// Optional body of a <see cref="WsOperationEnum.MemoryTopKeys"/> request (the query parameters of
    /// <c>GET /v1.0/admin/memory/top-keys</c>).
    /// </summary>
    public class WsMemoryTopKeysRequest
    {
        #region Public-Members

        /// <summary>
        /// Keys to return, 1 to 1,000, or null for the default (20).
        /// </summary>
        public int? Count { get; set; } = null;

        /// <summary>
        /// Only keys of this container, or null for all (the envelope's Container is used when this is null).
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Only keys of this value type, or null for all.
        /// </summary>
        public ValueTypeEnum? ValueType { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WsMemoryTopKeysRequest()
        {
        }

        #endregion
    }
}

namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// No storage node has the identifier. Maps to HTTP 404.
    /// </summary>
    public class StorageNodeNotFoundException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="id">Identifier that was not found.</param>
        public StorageNodeNotFoundException(string id)
            : base(ApiErrorEnum.NotFound, 404, "Storage node '" + id + "' was not found. GET /v1.0/admin/storage/nodes lists them.")
        {
        }
    }
}

namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// No storage job has the identifier. Maps to HTTP 404.
    /// </summary>
    public class StorageJobNotFoundException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="id">Identifier that was not found.</param>
        public StorageJobNotFoundException(string id)
            : base(ApiErrorEnum.NotFound, 404, "Storage job '" + id + "' was not found. GET /v1.0/admin/storage/jobs lists them.")
        {
        }
    }
}

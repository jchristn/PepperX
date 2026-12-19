namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// No volume has the identifier. Maps to HTTP 404.
    /// </summary>
    public class StorageVolumeNotFoundException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="id">Identifier that was not found.</param>
        public StorageVolumeNotFoundException(string id)
            : base(ApiErrorEnum.NotFound, 404, "Volume '" + id + "' was not found. GET /v1.0/admin/storage/volumes lists them.")
        {
        }
    }
}

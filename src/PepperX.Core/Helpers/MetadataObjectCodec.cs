namespace PepperX.Core.Helpers
{
    using System;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Storage;

    /// <summary>
    /// Reads an object version's freeform metadata object wherever it is kept (archive/FILE_PROTOCOLS_PLAN.md FP4.9): in the header of the
    /// version's file, or, for inline content and piece lists, which have no file of their own, in the version row as JSON.
    /// This type is thread-safe.
    /// </summary>
    internal static class MetadataObjectCodec
    {
        #region Private-Members

        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The JSON of a metadata object, UTF-8.
        /// </summary>
        /// <param name="metadataObject">Metadata object, or null.</param>
        /// <returns>JSON, or null for none.</returns>
        internal static byte[]? Encode(object? metadataObject)
        {
            if (metadataObject == null) return null;
            string? json = _Serializer.SerializeJson(metadataObject);
            return String.IsNullOrEmpty(json) || json == "null" ? null : System.Text.Encoding.UTF8.GetBytes(json);
        }

        /// <summary>
        /// The metadata object of a row's JSON.
        /// </summary>
        /// <param name="json">JSON, or null.</param>
        /// <returns>The object, or null for none.</returns>
        internal static object? Decode(byte[]? json)
        {
            if (json == null || json.Length == 0) return null;
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                return document.RootElement.ValueKind == JsonValueKind.Null ? null : document.RootElement.Clone();
            }
        }

        /// <summary>
        /// Read a version's metadata object from its row or its file.
        /// </summary>
        /// <param name="storage">The driver that has the version's file.</param>
        /// <param name="extent">Version row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The object, or null for none.</returns>
        internal static async Task<object?> ReadAsync(IExtentStorageDriver storage, Extent extent, CancellationToken token)
        {
            if (storage == null) throw new ArgumentNullException(nameof(storage));
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            if (!extent.HasMetadataObject) return null;
            if (extent.MetadataObjectJson != null) return Decode(extent.MetadataObjectJson);
            if (String.IsNullOrEmpty(extent.StorageLocation)) return null;
            return (await storage.ReadHeaderAsync(extent.StorageLocation, token).ConfigureAwait(false)).Object;
        }

        #endregion
    }
}

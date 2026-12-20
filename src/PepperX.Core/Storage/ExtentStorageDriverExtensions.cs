namespace PepperX.Core.Storage
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Finds the driver that holds an extent.
    /// </summary>
    public static class ExtentStorageDriverExtensions
    {
        /// <summary>
        /// The driver that holds an extent, by the driver type its row records. A driver that is no registry is the only one there is,
        /// and serves every extent.
        /// </summary>
        /// <param name="storage">Registry or driver.</param>
        /// <param name="extent">Extent row.</param>
        /// <returns>Driver.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="NotSupportedException">The registry has no driver of the extent's type.</exception>
        public static IExtentStorageDriver For(this IExtentStorageDriver storage, Extent extent)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentNullException.ThrowIfNull(extent);
            return For(storage, extent.StorageDriver);
        }

        /// <summary>
        /// The driver of a type.
        /// </summary>
        /// <param name="storage">Registry or driver.</param>
        /// <param name="type">Driver type.</param>
        /// <returns>Driver.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="storage"/> is null.</exception>
        /// <exception cref="NotSupportedException">The registry has no driver of that type.</exception>
        public static IExtentStorageDriver For(this IExtentStorageDriver storage, StorageDriverTypeEnum type)
        {
            ArgumentNullException.ThrowIfNull(storage);
            return storage is ExtentStorageDriverRegistry registry ? registry.Resolve(type) : storage;
        }
    }
}

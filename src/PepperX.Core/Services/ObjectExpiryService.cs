namespace PepperX.Core.Services
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Sets, changes, and clears object expiry after a write. The change is applied in place to the database
    /// row (the immutable extent is not rewritten, so an expiry change is cheap regardless of object size) and
    /// mirrored to a storage sidecar inside the same transaction, so a database rebuilt from storage honours
    /// it. Thread-safe.
    /// </summary>
    public sealed class ObjectExpiryService
    {
        #region Private-Members

        private readonly IMetadataDatabaseDriver _Db;
        private readonly IExtentStorageDriver _Storage;
        private readonly ObjectEventBus? _Events;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the expiry service.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="events">Optional event bus; when set, applied changes publish <c>ExpiryChanged</c>.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ObjectExpiryService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, ObjectEventBus? events = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Events = events;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Set, change, or clear the expiry of a live object.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="expiresUtc">New absolute UTC expiry, or null to clear it (the object never expires). A
        /// value at or before now expires the object immediately: it becomes invisible at once and the sweeper
        /// reclaims it.</param>
        /// <param name="condition">Condition under which the change applies (Redis NX/XX/GT/LT).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Whether the object was found and whether the change was applied.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ArgumentException">The key is empty.</exception>
        public async Task<ExpiryUpdateResult> SetExpiryAsync(string containerName, string key, DateTime? expiresUtc, ExpiryConditionEnum condition, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.set_expiry", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (String.IsNullOrEmpty(key)) throw new ArgumentException("Object key must not be empty.", nameof(key));
                Container? container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false);
                if (container == null) throw new ContainerNotFoundException(containerName);

                DateTime? normalized = expiresUtc.HasValue ? ObjectExpiry.ToUtc(expiresUtc.Value) : (DateTime?)null;

                ExpiryUpdateResult result = await _Db.Extents.UpdateExpiryAsync(container.Id, key, normalized, condition, async (extent, value, ct) =>
                {
                    // A structured value with no snapshot yet has no file to put a sidecar beside; its first
                    // snapshot carries the expiry in the header.
                    if (String.IsNullOrEmpty(extent.StorageLocation)) return;
                    ExtentExpiryRecord record = new ExtentExpiryRecord { ExtentId = extent.Id, ExpiresUtc = value, UpdatedUtc = DateTime.UtcNow };
                    await _Storage.For(extent).WriteExpiryRecordAsync(extent.StorageLocation, record, ct).ConfigureAwait(false);
                }, token).ConfigureAwait(false);

                if (!result.Found) PepperXTelemetry.RecordExpiryChange("not_found");
                else if (!result.Applied) PepperXTelemetry.RecordExpiryChange("not_applied");
                else
                {
                    PepperXTelemetry.RecordExpiryChange("applied");
                    _Events?.Publish(ObjectEventTypeEnum.ExpiryChanged, container.Id, container.Name, key, result.Extent?.Id, result.Extent?.SizeBytes, result.ExpiresUtc);
                }

                return result;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("set_expiry", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Apply an <see cref="UpdateExpiryRequest"/> (the REST, WebSocket, and MCP form).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="request">Request. Neither field set clears the expiry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The resulting expiry.</returns>
        /// <exception cref="ArgumentException">Both <see cref="UpdateExpiryRequest.ExpiresUtc"/> and <see cref="UpdateExpiryRequest.TtlSeconds"/> are set.</exception>
        /// <exception cref="ObjectNotFoundException">No live object exists under the key.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ObjectExpiryResponse> UpdateAsync(string containerName, string key, UpdateExpiryRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.ExpiresUtc.HasValue && request.TtlSeconds.HasValue)
                throw new ArgumentException("Specify at most one of ExpiresUtc and TtlSeconds; omit both to clear the expiry.");

            DateTime? expiresUtc = null;
            if (request.ExpiresUtc.HasValue) expiresUtc = ObjectExpiry.ToUtc(request.ExpiresUtc.Value);
            else if (request.TtlSeconds.HasValue) expiresUtc = ObjectExpiry.AddSeconds(DateTime.UtcNow, request.TtlSeconds.Value);

            ExpiryConditionEnum condition = expiresUtc.HasValue ? request.Condition : ExpiryConditionEnum.Always;
            ExpiryUpdateResult result = await SetExpiryAsync(containerName, key, expiresUtc, condition, token).ConfigureAwait(false);
            if (!result.Found) throw new ObjectNotFoundException(containerName, key);

            return new ObjectExpiryResponse
            {
                ContainerName = containerName,
                Key = key,
                ExtentId = result.Extent?.Id ?? String.Empty,
                Applied = result.Applied,
                PreviousExpiresUtc = result.PreviousExpiresUtc,
                ExpiresUtc = result.ExpiresUtc
            };
        }

        #endregion
    }
}

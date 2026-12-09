namespace PepperX.Sdk.Warden
{
    using System;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A Warden collection with create, read, update, and delete in addition to paging. Creates are <c>PUT</c> on the
    /// collection, updates <c>PUT</c> on the record (properties left null keep their values), deletes <c>DELETE</c>.
    /// Thread-safe.
    /// </summary>
    /// <typeparam name="TRecord">Record type.</typeparam>
    /// <typeparam name="TRequest">Create and update request type.</typeparam>
    public class WardenCollection<TRecord, TRequest> : WardenPagedCollection<TRecord, WardenEnumerationQuery>
        where TRecord : class
        where TRequest : class
    {
        #region Constructors-and-Factories

        internal WardenCollection(WardenTransport transport, string path)
            : base(transport, path)
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a record.
        /// </summary>
        /// <param name="id">Record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when it does not exist or the caller may not see it (404).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request with a status other than 404.</exception>
        public Task<TRecord?> ReadAsync(string id, CancellationToken token = default)
        {
            return Transport.ReadAsync<TRecord>(ItemPath(id), token);
        }

        /// <summary>
        /// Create a record.
        /// </summary>
        /// <param name="request">The new record's fields.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created record.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<TRecord> CreateAsync(TRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Transport.SendAsync<TRecord>(HttpMethod.Put, Path, request, token);
        }

        /// <summary>
        /// Update a record. Properties left null in <paramref name="request"/> keep their values.
        /// </summary>
        /// <param name="id">Record ID.</param>
        /// <param name="request">The fields to change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated record.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<TRecord> UpdateAsync(string id, TRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Transport.SendAsync<TRecord>(HttpMethod.Put, ItemPath(id), request, token);
        }

        /// <summary>
        /// Delete a record.
        /// </summary>
        /// <param name="id">Record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request, including 404 for a missing record.</exception>
        public Task DeleteAsync(string id, CancellationToken token = default)
        {
            return Transport.SendNoContentAsync(HttpMethod.Delete, ItemPath(id), null, token);
        }

        #endregion
    }
}

namespace PepperX.Core.DataTypes.Engine
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Resolves a RESP database index to its container, for the commands that address another database
    /// (<c>COPY ... DB n</c>, <c>MOVE</c>). The RESP layer supplies one; callers without database mapping (the
    /// command endpoints) supply none, and those commands then fail with <c>ERR DB index is out of range</c>.
    /// </summary>
    public interface IDataTypeContainerResolver
    {
        /// <summary>
        /// Resolve a database index.
        /// </summary>
        /// <param name="databaseIndex">RESP database index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null when the index is out of range or unmapped.</returns>
        Task<DataTypeContainer?> ResolveDatabaseAsync(int databaseIndex, CancellationToken token = default);
    }
}

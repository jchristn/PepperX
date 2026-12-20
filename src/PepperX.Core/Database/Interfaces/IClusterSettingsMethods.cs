namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// Settings that apply to every controller.
    /// </summary>
    public interface IClusterSettingsMethods
    {
        /// <summary>
        /// Read them.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Settings. Revision 0 when nothing was ever set.</returns>
        Task<ClusterSettingsRecord> ReadAsync(CancellationToken token = default);

        /// <summary>
        /// Set values, keep the others, and tell every controller.
        /// </summary>
        /// <param name="values">Values by name.</param>
        /// <param name="nodeId">Controller that took the change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Settings after the change.</returns>
        Task<ClusterSettingsRecord> MergeAsync(IReadOnlyDictionary<string, JsonElement> values, string nodeId, CancellationToken token = default);

        /// <summary>
        /// Take a value out, and tell every controller.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="nodeId">Controller that took the change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Settings after the change, or null when the value was not set.</returns>
        Task<ClusterSettingsRecord?> RemoveAsync(string name, string nodeId, CancellationToken token = default);

        /// <summary>
        /// Record what a controller did with them.
        /// </summary>
        /// <param name="nodeId">Controller.</param>
        /// <param name="status">Status.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task. A controller that has sent no heartbeat yet is ignored.</returns>
        Task ReportAsync(string nodeId, ControllerSettingsStatus status, CancellationToken token = default);

        /// <summary>
        /// Read what the controllers reported.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Statuses by controller.</returns>
        Task<Dictionary<string, ControllerSettingsStatus>> ListReportsAsync(CancellationToken token = default);

        /// <summary>
        /// Call back on every change until canceled.
        /// </summary>
        /// <param name="onChanged">Called when they may have changed.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task that ends when canceled, or fails when the connection is lost.</returns>
        Task ListenAsync(Action onChanged, CancellationToken token = default);
    }
}

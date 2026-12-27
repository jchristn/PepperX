namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Filters and paging for the open files and locks in a tenant's containers, which are listed oldest first. Properties left null
    /// are not sent. <see cref="WardenEnumerationQuery.Ordering"/> and the creation bounds have no effect here, and Warden refuses
    /// <see cref="WardenEnumerationQuery.Search"/> (400).
    /// </summary>
    public class WardenFileHoldQuery : WardenEnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only opens, or only locks; null for both.
        /// </summary>
        public FileHoldKindEnum? Kind { get; set; } = null;

        /// <summary>
        /// Only this protocol, or null for both.
        /// </summary>
        public FileStateProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Only what this client holds (<see cref="FileHold.ClientId"/>), or null.
        /// </summary>
        public string? ClientId { get; set; } = null;

        /// <summary>
        /// Only what this node recorded (<see cref="FileHold.NodeId"/>), or null.
        /// </summary>
        public string? NodeId { get; set; } = null;

        /// <summary>
        /// Only files in these containers, by their names in the tenant; null for all of the tenant's. The <c>GET</c> list accepts at
        /// most one; enumerate accepts more.
        /// </summary>
        public List<string>? Containers { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenFileHoldQuery()
        {
        }

        #endregion
    }
}

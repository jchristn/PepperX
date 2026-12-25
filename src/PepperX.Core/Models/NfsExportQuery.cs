namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Filters and page of an NFS export list (<c>POST /v1.0/admin/nfs/exports/enumerate</c>). Exports list by name;
    /// <see cref="EnumerationQuery.Prefix"/> filters by name prefix.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class NfsExportQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only exports of this container, by name.
        /// </summary>
        public string? ContainerName { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public NfsExportQuery()
        {
        }

        #endregion
    }
}

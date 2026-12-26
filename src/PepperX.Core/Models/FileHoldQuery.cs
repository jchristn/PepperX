namespace PepperX.Core.Models
{
    using System.Collections.Specialized;
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;

    /// <summary>
    /// Which open files and locks to list, oldest first. <c>Containers</c> filters by container name;
    /// <c>MaxResults</c>, <c>Skip</c>, and <c>ContinuationToken</c> page. The other filters and orders of a list have no effect here.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileHoldQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only opens, or only locks.
        /// </summary>
        public FileHoldKindEnum? Kind { get; set; } = null;

        /// <summary>
        /// Only this protocol.
        /// </summary>
        public FileStateProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Only what this client holds.
        /// </summary>
        public string? ClientId { get; set; } = null;

        /// <summary>
        /// Only what this node recorded.
        /// </summary>
        public string? NodeId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileHoldQuery()
        {
        }

        /// <summary>
        /// Read a query string: <c>kind</c>, <c>protocol</c>, <c>clientId</c>, <c>nodeId</c>, <c>container</c>, and those of every list.
        /// </summary>
        /// <param name="query">Query string.</param>
        /// <returns>Query.</returns>
        /// <exception cref="ArgumentException">A value is not valid.</exception>
        public static FileHoldQuery FromQuery(NameValueCollection? query)
        {
            FileHoldQuery result = FromQueryString<FileHoldQuery>(query);
            if (query == null) return result;
            string? kind = query["kind"];
            if (!String.IsNullOrEmpty(kind))
            {
                if (!Enum.TryParse(kind, true, out FileHoldKindEnum parsed) || !Enum.IsDefined(parsed)) throw new ArgumentException("kind must be Open or Lock.");
                result.Kind = parsed;
            }
            string? protocol = query["protocol"];
            if (!String.IsNullOrEmpty(protocol))
            {
                if (!Enum.TryParse(protocol, true, out FileStateProtocolEnum parsed) || !Enum.IsDefined(parsed)) throw new ArgumentException("protocol must be Nfs or Smb.");
                result.Protocol = parsed;
            }
            string? client = query["clientId"];
            if (!String.IsNullOrEmpty(client)) result.ClientId = client;
            string? node = query["nodeId"];
            if (!String.IsNullOrEmpty(node)) result.NodeId = node;
            string? container = query["container"];
            if (!String.IsNullOrEmpty(container)) result.Containers = new System.Collections.Generic.List<string> { container };
            return result;
        }

        #endregion
    }
}

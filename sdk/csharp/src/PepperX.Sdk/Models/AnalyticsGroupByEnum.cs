namespace PepperX.Sdk.Models
{
    /// <summary>
    /// How analytics results are grouped. Not every route accepts every value: <c>StatusCode</c>, <c>Client</c>, and <c>ErrorKind</c> apply to the breakdown, <c>ValueType</c> to gauges.
    /// </summary>
    public enum AnalyticsGroupByEnum
    {
        /// <summary>No grouping: one series or row for the whole selection.</summary>
        None,

        /// <summary>One group per protocol.</summary>
        Protocol,

        /// <summary>One group per operation (REST route template, S3 operation, RESP command, WebSocket operation, MCP tool).</summary>
        Operation,

        /// <summary>One group per container.</summary>
        Container,

        /// <summary>One group per node (Durable mode).</summary>
        Node,

        /// <summary>One group per status class.</summary>
        StatusClass,

        /// <summary>RESP commands grouped by their data-type ACL category (<c>@string</c>, <c>@hash</c>, ...).</summary>
        CommandFamily,

        /// <summary>Breakdown only: counts per HTTP status code.</summary>
        StatusCode,

        /// <summary>Breakdown only: counts per client name.</summary>
        Client,

        /// <summary>Gauges only: one series per value type.</summary>
        ValueType,

        /// <summary>Breakdown only: counts per error kind (RESP error prefixes such as <c>WRONGTYPE</c>, and S3 error codes).</summary>
        ErrorKind
    }
}

namespace PepperX.Core.Enums
{
    /// <summary>
    /// Grouping of an analytics query (<c>groupBy</c> query parameter).
    /// </summary>
    public enum AnalyticsGroupByEnum
    {
        /// <summary>
        /// No grouping: one series or row for the whole selection.
        /// </summary>
        None = 0,

        /// <summary>
        /// One group per protocol.
        /// </summary>
        Protocol = 1,

        /// <summary>
        /// One group per operation.
        /// </summary>
        Operation = 2,

        /// <summary>
        /// One group per container.
        /// </summary>
        Container = 3,

        /// <summary>
        /// One group per node (Durable mode).
        /// </summary>
        Node = 4,

        /// <summary>
        /// One group per status class.
        /// </summary>
        StatusClass = 5,

        /// <summary>
        /// One group per RESP command family (the data-type ACL category), derived at query time.
        /// </summary>
        CommandFamily = 6,

        /// <summary>
        /// One row per status code or RESP error kind (breakdown view only).
        /// </summary>
        StatusCode = 7,

        /// <summary>
        /// One row per client name (breakdown view only).
        /// </summary>
        Client = 8,

        /// <summary>
        /// One group per value type (gauges view only).
        /// </summary>
        ValueType = 9,

        /// <summary>
        /// The kind of error: RESP error prefixes such as <c>WRONGTYPE</c> and S3 error codes (breakdown only).
        /// </summary>
        ErrorKind = 10,

        /// <summary>
        /// Commands that Lua scripts called (counts only). A script counts as one request under its own name.
        /// </summary>
        ScriptCommand = 11
    }
}

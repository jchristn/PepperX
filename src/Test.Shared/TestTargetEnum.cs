namespace Test.Shared
{
    /// <summary>
    /// The deployment mode a suite runs against (D26).
    /// </summary>
    public enum TestTargetEnum
    {
        /// <summary>
        /// PostgreSQL metadata and disk extents. Cases skip when PostgreSQL is unavailable.
        /// </summary>
        Durable,

        /// <summary>
        /// The in-process Memory store. Cases always run.
        /// </summary>
        Memory
    }
}

namespace PepperX.Warden.Core.Services
{
    /// <summary>
    /// What an entry of the audit queue stands for.
    /// </summary>
    internal enum AuditQueueEntryKindEnum
    {
        /// <summary>One event, with its equal repeats.</summary>
        Detail,

        /// <summary>One event of a type that callers wait for (script changes and permanent version deletes).</summary>
        Listed,

        /// <summary>The number of events of one type and tenant, and of one caller while there are not too many callers.</summary>
        Summary
    }
}

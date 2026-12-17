namespace PepperX.Warden.Core.Services
{
    /// <summary>
    /// What an <see cref="AuditQueueEntry"/> stands for.
    /// </summary>
    internal enum AuditQueueEntryKindEnum
    {
        /// <summary>One event, and equal ones.</summary>
        Detail,

        /// <summary>One event that is never merged with different ones, and equal ones.</summary>
        Listed,

        /// <summary>Different events of one kind. The record is a sample.</summary>
        Merged
    }
}

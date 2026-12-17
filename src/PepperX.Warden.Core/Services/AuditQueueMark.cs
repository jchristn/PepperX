namespace PepperX.Warden.Core.Services
{
    /// <summary>
    /// When an entry of <see cref="AuditQueue"/> was stored. It is out of date when the entry was stored again since.
    /// </summary>
    internal readonly struct AuditQueueMark
    {
        internal AuditQueueEntry Entry { get; }

        internal long At { get; }

        internal AuditQueueMark(AuditQueueEntry entry, long at)
        {
            Entry = entry;
            At = at;
        }
    }
}

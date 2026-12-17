namespace PepperX.Warden.Core.Services
{
    using System.Threading.Tasks;

    /// <summary>
    /// Waits until the entries that <see cref="AuditQueue"/> held at one moment are stored. The queue guards it.
    /// </summary>
    internal sealed class AuditQueueFlush
    {
        internal int Remaining { get; set; } = 0;

        internal TaskCompletionSource Done { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

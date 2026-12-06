namespace PepperX.Core.Analytics
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Receives the minutes the <see cref="AnalyticsMinuteFlusher"/> builds from the recorder. The analytics
    /// store implements it: it adds the node id, builds cube rows (<see cref="AnalyticsMinuteRollup.BuildCubeRows"/>),
    /// and folds the minute into the open 1, 15, 60, and 360-minute buckets.
    /// </summary>
    public interface IAnalyticsMinuteConsumer
    {
        /// <summary>
        /// Accept one minute. Completed minutes (<see cref="AnalyticsMinuteRollup.IsComplete"/>) arrive exactly
        /// once each, in ascending order, and the consumer owns them from then on. When
        /// <see cref="AnalyticsMinuteFlusher.PublishOpenMinute"/> is set, the open minute also arrives after every
        /// flush with <c>IsComplete</c> false; its values replace the previous snapshot of that minute, and the
        /// consumer must copy what it keeps before returning because the flusher keeps adding to it. A thrown
        /// exception leaves a completed minute queued, and the next flush offers it again.
        /// </summary>
        /// <param name="minute">The minute.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task WriteMinuteAsync(AnalyticsMinuteRollup minute, CancellationToken token);
    }
}

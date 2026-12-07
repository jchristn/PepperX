namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// When a command came off the socket (analytics start time, M25.2), queued beside the command itself so the
    /// pump can match it by reference.
    /// </summary>
    internal readonly struct RespArrival
    {
        #region Internal-Members

        /// <summary>
        /// The command's argument list (matched by reference).
        /// </summary>
        internal readonly List<byte[]> Args;

        /// <summary>
        /// <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> when the command was parsed.
        /// </summary>
        internal readonly long Ticks;

        /// <summary>
        /// Bytes of the command on the wire.
        /// </summary>
        internal readonly long Bytes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="ticks">Timestamp.</param>
        /// <param name="bytes">Bytes.</param>
        internal RespArrival(List<byte[]> args, long ticks, long bytes)
        {
            Args = args;
            Ticks = ticks;
            Bytes = bytes;
        }

        #endregion
    }
}

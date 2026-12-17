namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// Node-wide RESP counters behind <c>INFO stats</c>, <c>INFO commandstats</c>, and <c>INFO errorstats</c>:
    /// calls, time, rejected and failed calls per command (subcommands by their full name), error replies by
    /// prefix, connections, and bytes. <c>CONFIG RESETSTAT</c> clears them. Thread-safe.
    /// </summary>
    public sealed class RespCommandStatistics
    {
        #region Public-Members

        /// <summary>
        /// Connections accepted since start or the last reset.
        /// </summary>
        public long ConnectionsReceived => Interlocked.Read(ref _ConnectionsReceived);

        /// <summary>
        /// Commands processed since start or the last reset.
        /// </summary>
        public long CommandsProcessed => Interlocked.Read(ref _CommandsProcessed);

        /// <summary>
        /// Error replies sent since start or the last reset.
        /// </summary>
        public long ErrorReplies => Interlocked.Read(ref _ErrorReplies);

        /// <summary>
        /// Bytes read from clients.
        /// </summary>
        public long BytesIn => Interlocked.Read(ref _BytesIn);

        /// <summary>
        /// Bytes written to clients.
        /// </summary>
        public long BytesOut => Interlocked.Read(ref _BytesOut);

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, CommandCounter> _Commands = new ConcurrentDictionary<string, CommandCounter>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, ErrorCounter> _Errors = new ConcurrentDictionary<string, ErrorCounter>(StringComparer.Ordinal);
        private const int _MaxErrorCodes = 128;
        private long _ConnectionsReceived = 0;
        private long _CommandsProcessed = 0;
        private long _ErrorReplies = 0;
        private long _BytesIn = 0;
        private long _BytesOut = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count an accepted connection.
        /// </summary>
        public void RecordConnection()
        {
            Interlocked.Increment(ref _ConnectionsReceived);
        }

        /// <summary>
        /// Count bytes in and out.
        /// </summary>
        /// <param name="bytesIn">Bytes read.</param>
        /// <param name="bytesOut">Bytes written.</param>
        public void RecordBytes(long bytesIn, long bytesOut)
        {
            if (bytesIn != 0) Interlocked.Add(ref _BytesIn, bytesIn);
            if (bytesOut != 0) Interlocked.Add(ref _BytesOut, bytesOut);
        }

        /// <summary>
        /// Count one executed command.
        /// </summary>
        /// <param name="name">Lower-case full name (<c>client|info</c>).</param>
        /// <param name="microseconds">Execution time.</param>
        /// <param name="failed">Whether it replied with an error while executing.</param>
        public void RecordCall(string name, long microseconds, bool failed)
        {
            Interlocked.Increment(ref _CommandsProcessed);
            CommandCounter counter = _Commands.GetOrAdd(name, _ => new CommandCounter());
            Interlocked.Increment(ref counter.Calls);
            Interlocked.Add(ref counter.Microseconds, microseconds);
            if (failed) Interlocked.Increment(ref counter.Failed);
        }

        /// <summary>
        /// Count a command rejected before it ran (arity, unknown subcommand, out of memory).
        /// </summary>
        /// <param name="name">Lower-case full name.</param>
        public void RecordRejected(string name)
        {
            Interlocked.Increment(ref _CommandsProcessed);
            CommandCounter counter = _Commands.GetOrAdd(name, _ => new CommandCounter());
            Interlocked.Increment(ref counter.Rejected);
        }

        /// <summary>
        /// Count an error reply by its prefix (the first word, as Redis's <c>errorstat_</c> lines use it).
        /// Words that are no code, and custom codes past the first 128, are counted together.
        /// </summary>
        /// <param name="message">Error text.</param>
        public void RecordError(string message)
        {
            RecordErrors(RespErrorCode.Of(message), 1);
        }

        /// <summary>
        /// Count commands that scripts have called, all at once.
        /// </summary>
        /// <param name="tally">The calls.</param>
        public void Record(ScriptCommandTally tally)
        {
            ArgumentNullException.ThrowIfNull(tally);
            Interlocked.Add(ref _CommandsProcessed, tally.Calls + tally.Rejected);
            CommandCounter counter = _Commands.GetOrAdd(tally.Spec.Name, _ => new CommandCounter());
            Interlocked.Add(ref counter.Calls, tally.Calls);
            Interlocked.Add(ref counter.Microseconds, tally.Microseconds);
            Interlocked.Add(ref counter.Rejected, tally.Rejected);
            Interlocked.Add(ref counter.Failed, tally.Failed);
            foreach (KeyValuePair<string, long> error in tally.Errors) RecordErrors(error.Key, error.Value);
        }

        /// <summary>
        /// Per-command counters, sorted by name.
        /// </summary>
        /// <returns>Lines in Redis's <c>cmdstat_</c> form, without the prefix: name and values.</returns>
        public List<KeyValuePair<string, long[]>> SnapshotCommands()
        {
            List<KeyValuePair<string, long[]>> list = new List<KeyValuePair<string, long[]>>();
            foreach (KeyValuePair<string, CommandCounter> e in _Commands)
            {
                long[] values = new long[]
                {
                    Interlocked.Read(ref e.Value.Calls),
                    Interlocked.Read(ref e.Value.Microseconds),
                    Interlocked.Read(ref e.Value.Rejected),
                    Interlocked.Read(ref e.Value.Failed)
                };
                list.Add(new KeyValuePair<string, long[]>(e.Key, values));
            }
            list.Sort((KeyValuePair<string, long[]> a, KeyValuePair<string, long[]> b) => String.CompareOrdinal(a.Key, b.Key));
            return list;
        }

        /// <summary>
        /// Error counts by prefix, sorted by prefix.
        /// </summary>
        /// <returns>Prefix and count.</returns>
        public List<KeyValuePair<string, long>> SnapshotErrors()
        {
            List<KeyValuePair<string, long>> list = new List<KeyValuePair<string, long>>();
            foreach (KeyValuePair<string, ErrorCounter> e in _Errors) list.Add(new KeyValuePair<string, long>(e.Key, Interlocked.Read(ref e.Value.Count)));
            list.Sort((KeyValuePair<string, long> a, KeyValuePair<string, long> b) => String.CompareOrdinal(a.Key, b.Key));
            return list;
        }

        /// <summary>
        /// Clear every counter (<c>CONFIG RESETSTAT</c>).
        /// </summary>
        public void Reset()
        {
            _Commands.Clear();
            _Errors.Clear();
            Interlocked.Exchange(ref _ConnectionsReceived, 0);
            Interlocked.Exchange(ref _CommandsProcessed, 0);
            Interlocked.Exchange(ref _ErrorReplies, 0);
            Interlocked.Exchange(ref _BytesIn, 0);
            Interlocked.Exchange(ref _BytesOut, 0);
        }

        #endregion

        #region Private-Methods

        private void RecordErrors(string prefix, long count)
        {
            Interlocked.Add(ref _ErrorReplies, count);
            // Calls at the same moment may go over the limit by a few.
            if (!RespErrorCode.IsKnown(prefix) && !_Errors.ContainsKey(prefix) && _Errors.Count >= _MaxErrorCodes) prefix = RespErrorCode.Other;
            ErrorCounter counter = _Errors.GetOrAdd(prefix, _ => new ErrorCounter());
            Interlocked.Add(ref counter.Count, count);
        }

        #endregion

        #region Private-Classes

        private sealed class CommandCounter
        {
            public long Calls;
            public long Microseconds;
            public long Rejected;
            public long Failed;
        }

        private sealed class ErrorCounter
        {
            public long Count;
        }

        #endregion
    }
}

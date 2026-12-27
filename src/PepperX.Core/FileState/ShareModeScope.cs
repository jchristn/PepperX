namespace PepperX.Core.FileState
{
    using System;
    using System.Threading;

    /// <summary>
    /// The share mode checks of a request over an object protocol (archive/FILE_PROTOCOLS_PLAN.md FP6.8). While one is begun, the object
    /// reads, writes, and deletes made in this call context refuse a file that an NFS or SMB client has open without sharing the
    /// access. Everything else is not checked: the file servers check when they open, the filesystem API checks itself, and
    /// background work must not stop at a client's open. Holds until it is disposed, also for work the request left behind.
    /// </summary>
    public sealed class ShareModeScope : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The client whose own opens do not refuse the running request: empty when it names none, and null when share modes are
        /// not checked.
        /// </summary>
        public static string? Client
        {
            get
            {
                ShareModeScope? current = _Current.Value;
                return current == null || Volatile.Read(ref current._Ended) ? null : current._Client;
            }
        }

        #endregion

        #region Private-Members

        private static readonly AsyncLocal<ShareModeScope?> _Current = new AsyncLocal<ShareModeScope?>();
        private readonly ShareModeScope? _Outer;
        private readonly string? _Client;
        private bool _Ended = false;

        #endregion

        #region Constructors-and-Factories

        private ShareModeScope(ShareModeScope? outer, string? client)
        {
            _Outer = outer;
            _Client = client;
        }

        /// <summary>
        /// Check share modes in this call context from now on.
        /// </summary>
        /// <param name="header">The request's <see cref="Constants.FileClientHeader"/>: the client whose own opens do not count,
        /// <see cref="Constants.FileClientEnforced"/> from a caller that checks share modes itself, or null.</param>
        /// <returns>The scope; dispose it at the request's end.</returns>
        public static ShareModeScope Begin(string? header = null)
        {
            ShareModeScope scope = new ShareModeScope(_Current.Value, ClientOf(header));
            _Current.Value = scope;
            return scope;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The client a <see cref="Constants.FileClientHeader"/> names.
        /// </summary>
        /// <param name="header">The header, or null.</param>
        /// <returns>The client, empty for none, or null when the caller checks share modes itself.</returns>
        public static string? ClientOf(string? header)
        {
            if (String.IsNullOrEmpty(header)) return String.Empty;
            return String.Equals(header, Constants.FileClientEnforced, StringComparison.Ordinal) ? null : header;
        }

        /// <summary>
        /// End the checks.
        /// </summary>
        public void Dispose()
        {
            if (Volatile.Read(ref _Ended)) return;
            Volatile.Write(ref _Ended, true);
            if (ReferenceEquals(_Current.Value, this)) _Current.Value = _Outer;
        }

        #endregion
    }
}

namespace PepperX.Core.Events
{
    using System;
    using System.Threading;

    /// <summary>
    /// What the running operation does itself about the events it publishes, for the observers of
    /// <see cref="ObjectEventBus.AddObserver"/>, which run in the same call context. It is not part of the event, so it never
    /// leaves the controller. It holds from <see cref="Begin"/> until it is disposed, also for work the operation started and
    /// left behind: a background loop that happens to start inside an operation does not speak for it afterwards.
    /// </summary>
    internal sealed class ChangeOrigin : IDisposable
    {
        #region Internal-Members

        /// <summary>
        /// The SMB share whose clients the SMB server tells about the change itself, or null.
        /// </summary>
        internal static string? SmbShareId
        {
            get
            {
                for (ChangeOrigin? origin = _Current.Value; origin != null; origin = origin._Outer)
                {
                    if (!Volatile.Read(ref origin._Ended) && origin._SmbShareId != null) return origin._SmbShareId;
                }
                return null;
            }
        }

        /// <summary>
        /// Whether an NFSv4 client asked for the operation: the NFS server of this controller has recalled the delegations of its other
        /// clients that are in the way.
        /// </summary>
        internal static bool IsNfsV4
        {
            get
            {
                for (ChangeOrigin? origin = _Current.Value; origin != null; origin = origin._Outer)
                {
                    if (!Volatile.Read(ref origin._Ended) && origin._IsNfsV4) return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Whether the operation moves the times of the folders it changes itself.
        /// </summary>
        internal static bool MovesFolderTimes
        {
            get
            {
                for (ChangeOrigin? origin = _Current.Value; origin != null; origin = origin._Outer)
                {
                    if (!Volatile.Read(ref origin._Ended) && origin._MovesFolderTimes) return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Whether the operation only gives a key to a folder that exists already as the parent of names, so the key it writes is no
        /// new name.
        /// </summary>
        internal static bool KeepsFolder
        {
            get
            {
                for (ChangeOrigin? origin = _Current.Value; origin != null; origin = origin._Outer)
                {
                    if (!Volatile.Read(ref origin._Ended) && origin._KeepsFolder) return true;
                }
                return false;
            }
        }

        #endregion

        #region Private-Members

        private static readonly AsyncLocal<ChangeOrigin?> _Current = new AsyncLocal<ChangeOrigin?>();
        private readonly ChangeOrigin? _Outer;
        private readonly string? _SmbShareId;
        private readonly bool _MovesFolderTimes;
        private readonly bool _KeepsFolder;
        private readonly bool _IsNfsV4;
        private bool _Ended = false;

        #endregion

        #region Constructors-and-Factories

        private ChangeOrigin(ChangeOrigin? outer, string? smbShareId, bool movesFolderTimes, bool keepsFolder, bool isNfsV4)
        {
            _Outer = outer;
            _SmbShareId = smbShareId;
            _MovesFolderTimes = movesFolderTimes;
            _KeepsFolder = keepsFolder;
            _IsNfsV4 = isNfsV4;
        }

        /// <summary>
        /// Begin an operation in this call context.
        /// </summary>
        /// <param name="smbShareId">The SMB share whose clients hear of its changes from the SMB server, or null.</param>
        /// <param name="movesFolderTimes">Whether it moves the times of the folders it changes itself.</param>
        /// <param name="keepsFolder">Whether it only gives a key to a folder that exists already.</param>
        /// <returns>The scope; dispose it at the operation's end.</returns>
        internal static ChangeOrigin Begin(string? smbShareId, bool movesFolderTimes, bool keepsFolder = false)
        {
            ChangeOrigin origin = new ChangeOrigin(_Current.Value, smbShareId, movesFolderTimes, keepsFolder, false);
            _Current.Value = origin;
            return origin;
        }

        /// <summary>
        /// Begin an operation of an NFSv4 client.
        /// </summary>
        /// <returns>The mark, to dispose when the operation ends.</returns>
        internal static ChangeOrigin BeginNfsV4()
        {
            ChangeOrigin origin = new ChangeOrigin(_Current.Value, null, false, false, true);
            _Current.Value = origin;
            return origin;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// End the operation.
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

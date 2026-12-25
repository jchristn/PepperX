namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What a signed-in SMB account is on this controller: its POSIX identity and, for signing in, its NT one-way function
    /// value. Guest sessions get <see cref="SmbAccountIdentity.Guest"/>.
    /// </summary>
    public sealed class SmbAccountIdentity
    {
        #region Public-Members

        /// <summary>
        /// Account name as stored.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// POSIX user ID.
        /// </summary>
        public long Uid { get; }

        /// <summary>
        /// POSIX primary group ID.
        /// </summary>
        public long Gid { get; }

        /// <summary>
        /// Further POSIX group IDs.
        /// </summary>
        public IReadOnlyList<long> Groups { get; }

        /// <summary>
        /// The NT one-way function value (16 bytes), or null when the account has no password.
        /// </summary>
        public byte[]? NtHash { get; }

        /// <summary>
        /// Whether this is the guest identity.
        /// </summary>
        public bool IsGuest { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Account name.</param>
        /// <param name="uid">User ID.</param>
        /// <param name="gid">Group ID.</param>
        /// <param name="groups">Further group IDs.</param>
        /// <param name="ntHash">NT one-way function value, or null.</param>
        /// <param name="isGuest">Whether this is the guest identity.</param>
        public SmbAccountIdentity(string name, long uid, long gid, IReadOnlyList<long> groups, byte[]? ntHash, bool isGuest)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Uid = uid;
            Gid = gid;
            Groups = groups ?? throw new ArgumentNullException(nameof(groups));
            NtHash = ntHash;
            IsGuest = isGuest;
        }

        /// <summary>
        /// The guest identity for the current settings.
        /// </summary>
        /// <param name="uid">Guest user ID.</param>
        /// <param name="gid">Guest group ID.</param>
        /// <returns>Identity.</returns>
        public static SmbAccountIdentity Guest(long uid, long gid)
        {
            return new SmbAccountIdentity("Guest", uid, gid, Array.Empty<long>(), null, true);
        }

        #endregion
    }
}

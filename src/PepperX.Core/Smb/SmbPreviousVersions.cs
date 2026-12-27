namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using OpenCIFS.Server;
    using PepperX.Core.Models;

    /// <summary>
    /// Previous versions as SMB names them (archive/FILE_PROTOCOLS_PLAN.md FP25): the <c>@GMT-</c> token of a snapshot's time, a path that
    /// holds one, and the state key of a version. A node and Warden share it.
    /// </summary>
    public static class SmbPreviousVersions
    {
        #region Public-Members

        /// <summary>
        /// Access an open of a previous version may not ask for: writing, appending, deleting, or changing attributes or security, by
        /// themselves or through GENERIC_WRITE and GENERIC_ALL.
        /// </summary>
        public const uint ChangeAccess = 0x00000002 | 0x00000004 | 0x00000010 | 0x00000040 | 0x00000100 | 0x00010000 | 0x00040000 | 0x00080000 | 0x10000000 | 0x40000000;

        #endregion

        #region Private-Members

        private const string _Format = "'@GMT-'yyyy'.'MM'.'dd'-'HH'.'mm'.'ss";
        private const int _TokenLength = 24;
        private const string _SnapshotVolume = "@snapshot-";

        #endregion

        #region Public-Methods

        /// <summary>
        /// The token of a time: <c>@GMT-2026.03.07-14.30.05</c>. It holds whole seconds.
        /// </summary>
        /// <param name="timeUtc">Time.</param>
        /// <returns>Token.</returns>
        public static string TokenOf(DateTime timeUtc)
        {
            return timeUtc.ToString(_Format, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Find the token in a share path.
        /// </summary>
        /// <param name="sharePath">Path in the share, with either separator.</param>
        /// <param name="upToToken">The path up to and with the token, with <c>/</c>.</param>
        /// <param name="rest">The path without the token, with <c>/</c>; empty for the share's folder.</param>
        /// <param name="timeUtc">Time of the token.</param>
        /// <returns>True when a part of the path is a token.</returns>
        public static bool TryFind(string sharePath, out string upToToken, out string rest, out DateTime timeUtc)
        {
            ArgumentNullException.ThrowIfNull(sharePath);
            upToToken = String.Empty;
            rest = String.Empty;
            timeUtc = default;
            if (sharePath.IndexOf("@GMT-", StringComparison.OrdinalIgnoreCase) < 0) return false;
            List<string> parts = new List<string>(sharePath.Replace('\\', '/').Trim('/').Split('/'));
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i].Length != _TokenLength
                    || !DateTime.TryParseExact(parts[i].ToUpperInvariant(), _Format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timeUtc)) continue;
                upToToken = String.Join('/', parts.GetRange(0, i + 1));
                parts.RemoveAt(i);
                rest = String.Join('/', parts);
                return true;
            }
            return false;
        }

        /// <summary>
        /// The snapshot of a token's second: the newest when several were taken in it.
        /// </summary>
        /// <param name="folders">Snapshots, newest first.</param>
        /// <param name="timeUtc">Time of the token.</param>
        /// <returns>The snapshot, or null.</returns>
        public static SnapshotFolder? Find(IReadOnlyList<SnapshotFolder> folders, DateTime timeUtc)
        {
            ArgumentNullException.ThrowIfNull(folders);
            string token = TokenOf(timeUtc);
            foreach (SnapshotFolder folder in folders)
            {
                if (folder.Snapshot.AsOfUtc.HasValue && String.Equals(TokenOf(folder.Snapshot.AsOfUtc.Value), token, StringComparison.Ordinal)) return folder;
            }
            return null;
        }

        /// <summary>
        /// The key under which the state store keeps a file. OpenCIFS adds the time of a previous version opened through a create context
        /// to the volume. The file ID of a version is already its own, so the container's ID is enough, and an open by path meets the
        /// same share modes and locks.
        /// </summary>
        /// <param name="file">Key as OpenCIFS makes it.</param>
        /// <returns>Key with the container's ID as the volume.</returns>
        public static OpenCifsSharedFileKey StateKeyOf(OpenCifsSharedFileKey file)
        {
            ArgumentNullException.ThrowIfNull(file);
            int at = file.VolumeId.IndexOf(_SnapshotVolume, StringComparison.Ordinal);
            return at <= 0 ? file : new OpenCifsSharedFileKey(file.VolumeId.Substring(0, at), file.FileId);
        }

        #endregion
    }
}

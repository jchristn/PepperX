namespace PepperX.Core.Smb
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.Models;

    /// <summary>
    /// Previous versions as SMB names them (FILE_PROTOCOLS_PLAN.md FP25): the <c>@GMT-</c> token of a snapshot's time, a path that
    /// holds one, and the answer to <c>FSCTL_SRV_ENUMERATE_SNAPSHOTS</c> ([MS-SMB2] 2.2.32.2). A node and Warden share it.
    /// </summary>
    public static class SmbPreviousVersions
    {
        #region Public-Members

        /// <summary>
        /// Access an open of a previous version may not ask for: writing, appending, deleting, or changing attributes or security, by
        /// themselves or through GENERIC_WRITE and GENERIC_ALL.
        /// </summary>
        public const uint ChangeAccess = 0x00000002 | 0x00000004 | 0x00000010 | 0x00000040 | 0x00000100 | 0x00010000 | 0x00040000 | 0x00080000 | 0x10000000 | 0x40000000;

        /// <summary>
        /// Most versions one answer lists, newest first: their tokens fit the largest response there is.
        /// </summary>
        public const int MaxListed = 1000;

        #endregion

        #region Private-Members

        private const string _Format = "'@GMT-'yyyy'.'MM'.'dd'-'HH'.'mm'.'ss";
        private const int _TokenLength = 24;
        private const int _HeaderBytes = 12;
        private const int _EmptyBytes = 16;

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
        /// Whether a request asks for the previous versions of the file or folder it is made on.
        /// </summary>
        /// <param name="context">Request.</param>
        /// <returns>True when it does.</returns>
        public static bool IsEnumeration(OpenCifsServerIoctlContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return context.Request.CtlCode == (uint)FsctlCode.SrvEnumerateSnapshots;
        }

        /// <summary>
        /// Answer <c>FSCTL_SRV_ENUMERATE_SNAPSHOTS</c>. When the versions do not fit in what the client has room for, the answer
        /// says how many there are and how much room they need, and the client asks again.
        /// </summary>
        /// <param name="folders">Snapshots, newest first.</param>
        /// <param name="maxOutput">Bytes the client has room for.</param>
        /// <returns>Answer.</returns>
        public static OpenCifsServerIoctlCallbackResult Answer(IReadOnlyList<SnapshotFolder> folders, uint maxOutput)
        {
            ArgumentNullException.ThrowIfNull(folders);
            List<string> tokens = new List<string>();
            foreach (SnapshotFolder folder in folders)
            {
                if (tokens.Count == MaxListed) break;
                if (!folder.Snapshot.AsOfUtc.HasValue) continue;
                string token = TokenOf(folder.Snapshot.AsOfUtc.Value);
                if (tokens.Count == 0 || !String.Equals(tokens[tokens.Count - 1], token, StringComparison.Ordinal)) tokens.Add(token);
            }
            if (maxOutput < _EmptyBytes) return new OpenCifsServerIoctlCallbackResult { Status = NtStatus.InvalidParameter };
            // Each token ends with a null, and the list with one more; an empty list is two nulls.
            int size = tokens.Count == 0 ? _EmptyBytes - _HeaderBytes : ((_TokenLength + 1) * tokens.Count + 1) * sizeof(char);
            bool fits = _HeaderBytes + size <= maxOutput;
            byte[] output = new byte[fits ? _HeaderBytes + size : _EmptyBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(output, (uint)tokens.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), fits ? (uint)tokens.Count : 0U);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8), (uint)size);
            if (fits)
            {
                int at = _HeaderBytes;
                foreach (string token in tokens) at += Encoding.Unicode.GetBytes(token, output.AsSpan(at)) + sizeof(char);
            }
            return new OpenCifsServerIoctlCallbackResult { Status = NtStatus.Success, Response = new Smb2IoctlResponse { OutputBuffer = output } };
        }

        #endregion
    }
}

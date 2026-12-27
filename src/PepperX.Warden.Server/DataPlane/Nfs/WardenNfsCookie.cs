namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;

    /// <summary>
    /// Where a folder listing resumes after an NFS directory cookie: <see cref="Count"/> names after the node's continuation
    /// token <see cref="BaseToken"/> (null for the start of the folder).
    /// </summary>
    public sealed class WardenNfsCookie
    {
        /// <summary>
        /// The folder's source identifier.
        /// </summary>
        public string DirectoryId { get; }

        /// <summary>
        /// The node's continuation token the position counts from, or null for the start.
        /// </summary>
        public string? BaseToken { get; }

        /// <summary>
        /// Names after <see cref="BaseToken"/>.
        /// </summary>
        public int Count { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="directoryId">Folder.</param>
        /// <param name="baseToken">Continuation token, or null.</param>
        /// <param name="count">Names after it.</param>
        public WardenNfsCookie(string directoryId, string? baseToken, int count)
        {
            DirectoryId = directoryId ?? String.Empty;
            BaseToken = baseToken;
            Count = Math.Max(0, count);
        }
    }
}

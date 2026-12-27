namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Generic;
    using OpenCIFS.Server;
    using PepperX.Core.Models;
    using ProtocolFileAttributes = OpenCIFS.Protocol.FileAttributes;

    /// <summary>
    /// Windows attributes and times of an SMB file mapped to the object's attributes (archive/FILE_PROTOCOLS_PLAN.md FP8.3, F11).
    /// PepperX keeps the seven Windows attribute bits SMB clients set (ReadOnly, Hidden, System, Archive, Temporary, Offline,
    /// NotContentIndexed) with the bit values of [MS-FSCC] 2.6, so the mapping is the identity on those bits. Times: creation
    /// is the object's birth time, last access its access time, last write its modification time, and change its change
    /// time. Clients can set last access and last write; creation and change times are kept by the server (PepperX has no
    /// settable birth or change time), and a request to set them is accepted and ignored, as a file system without the field
    /// does.
    /// </summary>
    public static class SmbAttributeMapper
    {
        #region Public-Members

        /// <summary>
        /// The Windows attribute bits PepperX keeps.
        /// </summary>
        public const ProtocolFileAttributes KeptAttributes =
            ProtocolFileAttributes.ReadOnly | ProtocolFileAttributes.Hidden | ProtocolFileAttributes.System | ProtocolFileAttributes.Archive |
            ProtocolFileAttributes.Temporary | ProtocolFileAttributes.Offline | ProtocolFileAttributes.NotContentIndexed;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The SMB attributes of a stored attribute set.
        /// </summary>
        /// <param name="attributes">Attributes, or null.</param>
        /// <param name="isDirectory">Whether the object is a folder.</param>
        /// <returns>The attribute bits, with Directory for a folder and Normal for a file that has no other bit.</returns>
        public static ProtocolFileAttributes AttributesOf(Models.FileAttributes? attributes, bool isDirectory)
        {
            int bits = 0;
            if (attributes?.DosAttributes != null)
            {
                try
                {
                    bits = Models.FileAttributes.ParseDos(attributes.DosAttributes);
                }
                catch (ArgumentException)
                {
                    bits = 0;
                }
            }
            ProtocolFileAttributes result = (ProtocolFileAttributes)bits & KeptAttributes;
            if (isDirectory) return result | ProtocolFileAttributes.Directory;
            return result == ProtocolFileAttributes.None ? ProtocolFileAttributes.Normal : result;
        }

        /// <summary>
        /// The Windows attribute names to store for SMB attribute bits; bits PepperX does not keep are dropped.
        /// </summary>
        /// <param name="attributes">Bits.</param>
        /// <returns>Names.</returns>
        public static List<string> NamesOf(ProtocolFileAttributes attributes)
        {
            return Models.FileAttributes.DosNames((int)(attributes & KeptAttributes));
        }

        /// <summary>
        /// The filesystem API change for an SMB FileBasicInformation set.
        /// </summary>
        /// <param name="change">Change.</param>
        /// <returns>Update; properties the change leaves out stay null.</returns>
        public static FileAttributesUpdate ToUpdate(OpenCifsFileBasicInformationChange change)
        {
            ArgumentNullException.ThrowIfNull(change);
            FileAttributesUpdate update = new FileAttributesUpdate();
            if (change.LastAccessTimeUtc.HasValue) update.AccessedUtc = Utc(change.LastAccessTimeUtc.Value);
            if (change.LastWriteTimeUtc.HasValue) update.ModifiedUtc = Utc(change.LastWriteTimeUtc.Value);
            if (change.FileAttributes.HasValue) update.DosAttributes = NamesOf(change.FileAttributes.Value);
            return update;
        }

        /// <summary>
        /// The four Windows times of an object.
        /// </summary>
        /// <param name="attributes">Attributes, or null.</param>
        /// <param name="fallbackUtc">Time for a field the object does not have (the container's creation).</param>
        /// <param name="information">Information to fill.</param>
        public static void ApplyTimes(Models.FileAttributes? attributes, DateTime fallbackUtc, OpenCifsFileInformation information)
        {
            ArgumentNullException.ThrowIfNull(information);
            DateTime modified = Utc(attributes?.ModifiedUtc ?? fallbackUtc);
            information.LastWriteTimeUtc = modified;
            information.CreationTimeUtc = Utc(attributes?.BirthUtc ?? modified);
            information.LastAccessTimeUtc = Utc(attributes?.AccessedUtc ?? modified);
            information.ChangeTimeUtc = Utc(attributes?.ChangedUtc ?? modified);
        }

        #endregion

        #region Private-Methods

        private static DateTime Utc(DateTime value)
        {
            return value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value.ToUniversalTime(), DateTimeKind.Utc);
        }

        #endregion
    }
}

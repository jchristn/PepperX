namespace PepperX.Core.Helpers
{
    using System;
    using System.Globalization;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// FIFOs, devices, and sockets (archive/FILE_PROTOCOLS_PLAN.md FP6.7): zero-byte objects whose content type says what they are, as a
    /// symbolic link's does (<c>inode/symlink</c>). The kind and a device's numbers travel with the content type, so every copy
    /// of the object (another hard link, a snapshot, a backup, a rebuild from storage) is the same kind of file. An object that
    /// gets content, or another content type, is an ordinary file.
    /// </summary>
    public static class SpecialFiles
    {
        #region Public-Members

        /// <summary>
        /// Content type of a FIFO (named pipe).
        /// </summary>
        public const string FifoContentType = "inode/fifo";

        /// <summary>
        /// Content type of a character device, followed by its numbers: <c>inode/chardevice; major=1; minor=3</c>.
        /// </summary>
        public const string CharacterDeviceContentType = "inode/chardevice";

        /// <summary>
        /// Content type of a block device, followed by its numbers.
        /// </summary>
        public const string BlockDeviceContentType = "inode/blockdevice";

        /// <summary>
        /// Content type of a socket.
        /// </summary>
        public const string SocketContentType = "inode/socket";

        /// <summary>
        /// Largest major or minor device number.
        /// </summary>
        public const long MaxDeviceNumber = UInt32.MaxValue;

        #endregion

        #region Private-Members

        private const string _Major = "major";
        private const string _Minor = "minor";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a kind is a FIFO, a device, or a socket.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <returns>True for a special file.</returns>
        public static bool IsSpecial(FsEntryKindEnum kind)
        {
            return kind == FsEntryKindEnum.Fifo || kind == FsEntryKindEnum.CharacterDevice || kind == FsEntryKindEnum.BlockDevice || kind == FsEntryKindEnum.Socket;
        }

        /// <summary>
        /// Whether a kind is a character or block device, which has numbers.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <returns>True for a device.</returns>
        public static bool IsDevice(FsEntryKindEnum kind)
        {
            return kind == FsEntryKindEnum.CharacterDevice || kind == FsEntryKindEnum.BlockDevice;
        }

        /// <summary>
        /// The content type of a new special file.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="major">Major number of a device.</param>
        /// <param name="minor">Minor number of a device.</param>
        /// <returns>Content type.</returns>
        /// <exception cref="ArgumentException">The kind is not a special file.</exception>
        public static string ContentTypeOf(FsEntryKindEnum kind, long major, long minor)
        {
            string numbers = "; " + _Major + "=" + major.ToString(CultureInfo.InvariantCulture) + "; " + _Minor + "=" + minor.ToString(CultureInfo.InvariantCulture);
            switch (kind)
            {
                case FsEntryKindEnum.Fifo: return FifoContentType;
                case FsEntryKindEnum.Socket: return SocketContentType;
                case FsEntryKindEnum.CharacterDevice: return CharacterDeviceContentType + numbers;
                case FsEntryKindEnum.BlockDevice: return BlockDeviceContentType + numbers;
                default: throw new ArgumentException(kind + " is not a FIFO, device, or socket.", nameof(kind));
            }
        }

        /// <summary>
        /// The kind of special file an object is.
        /// </summary>
        /// <param name="contentType">Content type.</param>
        /// <param name="sizeBytes">Size in bytes.</param>
        /// <returns>The kind, or null for an ordinary file.</returns>
        public static FsEntryKindEnum? KindOf(string? contentType, long sizeBytes)
        {
            if (sizeBytes != 0 || contentType == null || !contentType.StartsWith("inode/", StringComparison.Ordinal)) return null;
            int end = contentType.IndexOf(';');
            switch (end < 0 ? contentType : contentType.Substring(0, end))
            {
                case FifoContentType: return FsEntryKindEnum.Fifo;
                case SocketContentType: return FsEntryKindEnum.Socket;
                case CharacterDeviceContentType: return FsEntryKindEnum.CharacterDevice;
                case BlockDeviceContentType: return FsEntryKindEnum.BlockDevice;
                default: return null;
            }
        }

        /// <summary>
        /// A device's major number.
        /// </summary>
        /// <param name="extent">The device's current version.</param>
        /// <returns>The number, or null when the object is not a device.</returns>
        public static long? MajorOf(Extent extent)
        {
            return NumberOf(extent, _Major);
        }

        /// <summary>
        /// A device's minor number.
        /// </summary>
        /// <param name="extent">The device's current version.</param>
        /// <returns>The number, or null when the object is not a device.</returns>
        public static long? MinorOf(Extent extent)
        {
            return NumberOf(extent, _Minor);
        }

        #endregion

        #region Private-Methods

        private static long? NumberOf(Extent extent, string name)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            FsEntryKindEnum? kind = KindOf(extent.ContentType, extent.SizeBytes);
            if (!kind.HasValue || !IsDevice(kind.Value)) return null;
            foreach (string part in extent.ContentType!.Split(';'))
            {
                string field = part.Trim();
                if (field.StartsWith(name + "=", StringComparison.Ordinal)
                    && Int64.TryParse(field.AsSpan(name.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number <= MaxDeviceNumber) return number;
            }
            return 0;
        }

        #endregion
    }
}

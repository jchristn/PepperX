namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// An object's file attributes as the REST, S3, WebSocket, and MCP surfaces show and accept them
    /// (archive/FILE_PROTOCOLS_PLAN.md FP1.6, design/files/DX.md "The FileAttributes block"). In a response every property is set;
    /// in a request only <see cref="Mode"/>, <see cref="Uid"/>, <see cref="Gid"/>, <see cref="AccessedUtc"/>,
    /// <see cref="ModifiedUtc"/>, and <see cref="DosAttributes"/> may be, and a property left out keeps its value.
    /// Attributes belong to the object, not to one version.
    /// </summary>
    public class FileAttributes
    {
        #region Public-Members

        /// <summary>
        /// Object ID. Read-only.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? ObjectId { get; set; } = null;

        /// <summary>
        /// What the object is: <c>File</c> for every object today. Read-only.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Kind { get; set; } = null;

        /// <summary>
        /// Permission bits as four octal digits, for example <c>0644</c>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Mode { get; set; } = null;

        /// <summary>
        /// Owner, 0 to 4294967294.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? Uid { get; set; } = null;

        /// <summary>
        /// Group, 0 to 4294967294.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? Gid { get; set; } = null;

        /// <summary>
        /// Hard link count. Read-only.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? LinkCount { get; set; } = null;

        /// <summary>
        /// Last access time (UTC).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? AccessedUtc { get; set; } = null;

        /// <summary>
        /// Last content change time (UTC).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? ModifiedUtc { get; set; } = null;

        /// <summary>
        /// Last attribute or content change time (UTC). Read-only.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? ChangedUtc { get; set; } = null;

        /// <summary>
        /// Creation time of the object (UTC), kept across overwrites. Read-only.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? BirthUtc { get; set; } = null;

        /// <summary>
        /// The object's change counter, which every change raises. Read-only.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? ChangeCounter { get; set; } = null;

        /// <summary>
        /// Windows attributes by name: <c>ReadOnly</c>, <c>Hidden</c>, <c>System</c>, <c>Archive</c>, <c>Temporary</c>,
        /// <c>Offline</c>, <c>NotContentIndexed</c>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? DosAttributes { get; set; } = null;

        #endregion

        #region Private-Members

        private const string _KindFile = "File";
        private const int _OctalBase = 8;
        private const int _ModeDigits = 4;

        private static readonly KeyValuePair<string, int>[] _DosNames = new KeyValuePair<string, int>[]
        {
            new KeyValuePair<string, int>("ReadOnly", 0x1),
            new KeyValuePair<string, int>("Hidden", 0x2),
            new KeyValuePair<string, int>("System", 0x4),
            new KeyValuePair<string, int>("Archive", 0x20),
            new KeyValuePair<string, int>("Temporary", 0x100),
            new KeyValuePair<string, int>("Offline", 0x1000),
            new KeyValuePair<string, int>("NotContentIndexed", 0x2000)
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// The block for an object version.
        /// </summary>
        /// <param name="extent">The version row.</param>
        /// <returns>Attributes, or null for a structured value or a delete marker.</returns>
        public static FileAttributes? From(Extent extent)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            if (extent.ValueType != Enums.ValueTypeEnum.String || extent.IsDeleteMarker || extent.ObjectId <= 0) return null;
            PosixAttributes posix = extent.Posix ?? PosixAttributes.Defaults;
            return new FileAttributes
            {
                ObjectId = extent.ObjectId,
                Kind = Helpers.SpecialFiles.KindOf(extent.ContentType, extent.SizeBytes)?.ToString() ?? _KindFile,
                Mode = FormatMode(posix.Mode),
                Uid = posix.Uid,
                Gid = posix.Gid,
                LinkCount = posix.LinkCount,
                AccessedUtc = posix.AccessedUtc ?? extent.LastUpdateUtc,
                ModifiedUtc = posix.ModifiedUtc ?? extent.CreatedUtc,
                ChangedUtc = posix.ChangedUtc ?? extent.CreatedUtc,
                BirthUtc = posix.BirthUtc ?? extent.CreatedUtc,
                ChangeCounter = extent.Version,
                DosAttributes = DosNames(posix.DosAttributes)
            };
        }

        /// <summary>
        /// The settable attributes of a stored set (mode, owner, group, access and modification times, Windows
        /// attributes), so a write can give a new version exactly those attributes (a clone or restore of a record).
        /// </summary>
        /// <param name="posix">Attributes, or null for the defaults.</param>
        /// <returns>The settable attributes.</returns>
        public static FileAttributes Settable(PosixAttributes? posix)
        {
            PosixAttributes source = posix ?? PosixAttributes.Defaults;
            return new FileAttributes
            {
                Mode = FormatMode(source.Mode),
                Uid = source.Uid,
                Gid = source.Gid,
                AccessedUtc = source.AccessedUtc,
                ModifiedUtc = source.ModifiedUtc,
                DosAttributes = DosNames(source.DosAttributes)
            };
        }

        /// <summary>
        /// Apply the writable properties of a request to attributes.
        /// </summary>
        /// <param name="current">The object's attributes now.</param>
        /// <returns>The new attributes.</returns>
        /// <exception cref="ArgumentException">A read-only property is set, or a value is not valid; the message names it.</exception>
        public PosixAttributes ApplyTo(PosixAttributes current)
        {
            if (current == null) throw new ArgumentNullException(nameof(current));
            if (ObjectId.HasValue) throw ReadOnly(nameof(ObjectId));
            if (Kind != null) throw ReadOnly(nameof(Kind));
            if (LinkCount.HasValue) throw ReadOnly(nameof(LinkCount));
            if (ChangedUtc.HasValue) throw ReadOnly(nameof(ChangedUtc));
            if (BirthUtc.HasValue) throw ReadOnly(nameof(BirthUtc));
            if (ChangeCounter.HasValue) throw ReadOnly(nameof(ChangeCounter));

            PosixAttributes updated = current.Clone();
            if (Mode != null) updated.Mode = ParseMode(Mode);
            if (Uid.HasValue) updated.Uid = Uid.Value;
            if (Gid.HasValue) updated.Gid = Gid.Value;
            if (AccessedUtc.HasValue) updated.AccessedUtc = DateTime.SpecifyKind(AccessedUtc.Value.ToUniversalTime(), DateTimeKind.Utc);
            if (ModifiedUtc.HasValue) updated.ModifiedUtc = DateTime.SpecifyKind(ModifiedUtc.Value.ToUniversalTime(), DateTimeKind.Utc);
            if (DosAttributes != null) updated.DosAttributes = ParseDos(DosAttributes);
            return updated;
        }

        /// <summary>
        /// Whether any property is set.
        /// </summary>
        /// <returns>True when the request changes something (or names a read-only property).</returns>
        public bool Any()
        {
            return ObjectId.HasValue || Kind != null || Mode != null || Uid.HasValue || Gid.HasValue || LinkCount.HasValue || AccessedUtc.HasValue
                || ModifiedUtc.HasValue || ChangedUtc.HasValue || BirthUtc.HasValue || ChangeCounter.HasValue || DosAttributes != null;
        }

        /// <summary>
        /// Permission bits as four octal digits.
        /// </summary>
        /// <param name="mode">Mode.</param>
        /// <returns>Text such as 0644.</returns>
        public static string FormatMode(int mode)
        {
            return Convert.ToString(mode, _OctalBase).PadLeft(_ModeDigits, '0');
        }

        /// <summary>
        /// Parse permission bits written in octal (<c>0644</c> or <c>644</c>).
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>Mode.</returns>
        /// <exception cref="ArgumentException">Not octal permission bits.</exception>
        public static int ParseMode(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new ArgumentException("Mode must be octal permission bits, for example 0644.", nameof(Mode));
            int mode;
            try
            {
                mode = Convert.ToInt32(text.Trim(), _OctalBase);
            }
            catch (Exception ex) when (ex is FormatException || ex is OverflowException || ex is ArgumentException)
            {
                throw new ArgumentException("Mode must be octal permission bits, for example 0644.", nameof(Mode));
            }
            if (mode < 0 || (mode & ~Settings.FilesSettings.ModeMask) != 0) throw new ArgumentException("Mode must be 0000 to 7777 (octal).", nameof(Mode));
            return mode;
        }

        /// <summary>
        /// Windows attribute names for bits.
        /// </summary>
        /// <param name="bits">Bits.</param>
        /// <returns>Names.</returns>
        public static List<string> DosNames(int bits)
        {
            List<string> names = new List<string>();
            foreach (KeyValuePair<string, int> pair in _DosNames)
            {
                if ((bits & pair.Value) != 0) names.Add(pair.Key);
            }
            return names;
        }

        /// <summary>
        /// Bits for Windows attribute names.
        /// </summary>
        /// <param name="names">Names.</param>
        /// <returns>Bits.</returns>
        /// <exception cref="ArgumentException">A name is not known.</exception>
        public static int ParseDos(IEnumerable<string> names)
        {
            if (names == null) throw new ArgumentNullException(nameof(names));
            int bits = 0;
            foreach (string name in names)
            {
                bool found = false;
                foreach (KeyValuePair<string, int> pair in _DosNames)
                {
                    if (String.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        bits |= pair.Value;
                        found = true;
                    }
                }
                if (!found) throw new ArgumentException("DosAttributes: '" + name + "' is not a Windows attribute this server keeps.", nameof(DosAttributes));
            }
            return bits;
        }

        #endregion

        #region Private-Methods

        private static ArgumentException ReadOnly(string name)
        {
            return new ArgumentException("FileAttributes." + name + " is read-only.", name);
        }

        #endregion
    }
}

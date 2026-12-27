namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Settings;

    /// <summary>
    /// The POSIX attributes of an object (archive/FILE_PROTOCOLS_PLAN.md, "Attributes"): permission bits, owner, group, link count,
    /// times, and DOS attributes for SMB. An extent whose <see cref="Extent.Posix"/> is null has <see cref="Defaults"/>,
    /// which is what every object written before 0.7.0 has. The change counter is <see cref="Extent.Version"/> and the
    /// modification time defaults to the version's creation time. Not thread safe; replaced, never changed in place, once
    /// the extent is stored.
    /// </summary>
    public class PosixAttributes
    {
        #region Public-Members

        /// <summary>
        /// The DOS archive attribute (<c>FILE_ATTRIBUTE_ARCHIVE</c>, 0x20), what a new file carries.
        /// </summary>
        public const int DosArchive = 32;

        /// <summary>
        /// The DOS read-only attribute (<c>FILE_ATTRIBUTE_READONLY</c>, 0x01).
        /// </summary>
        public const int DosReadOnly = 1;

        /// <summary>
        /// Permission bits (with set-user-ID, set-group-ID, and sticky), 0 to 07777. Default 0644 (420).
        /// </summary>
        public int Mode
        {
            get
            {
                return _Mode;
            }
            set
            {
                if (value < 0 || value > FilesSettings.ModeMask) throw new ArgumentOutOfRangeException(nameof(Mode), "A mode is 0 to 07777 (4095).");
                _Mode = value;
            }
        }

        /// <summary>
        /// Owner, 0 to 4294967294. Default 0.
        /// </summary>
        public long Uid
        {
            get
            {
                return _Uid;
            }
            set
            {
                if (value < 0 || value > FilesSettings.MaxPosixId) throw new ArgumentOutOfRangeException(nameof(Uid), "A user ID is 0 to " + FilesSettings.MaxPosixId + ".");
                _Uid = value;
            }
        }

        /// <summary>
        /// Group, 0 to 4294967294. Default 0.
        /// </summary>
        public long Gid
        {
            get
            {
                return _Gid;
            }
            set
            {
                if (value < 0 || value > FilesSettings.MaxPosixId) throw new ArgumentOutOfRangeException(nameof(Gid), "A group ID is 0 to " + FilesSettings.MaxPosixId + ".");
                _Gid = value;
            }
        }

        /// <summary>
        /// Entries that name the object, at least 1. Default 1. Maintained by the entry tree (FP3).
        /// </summary>
        public int LinkCount
        {
            get
            {
                return _LinkCount;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(LinkCount), "An object has at least one link.");
                _LinkCount = value;
            }
        }

        /// <summary>
        /// Last access, or null for the modification time.
        /// </summary>
        public DateTime? AccessedUtc
        {
            get
            {
                return _AccessedUtc;
            }
            set
            {
                _AccessedUtc = value.HasValue ? ObjectExpiry.ToUtc(value.Value) : null;
            }
        }

        /// <summary>
        /// Last content change, or null for the version's creation time.
        /// </summary>
        public DateTime? ModifiedUtc
        {
            get
            {
                return _ModifiedUtc;
            }
            set
            {
                _ModifiedUtc = value.HasValue ? ObjectExpiry.ToUtc(value.Value) : null;
            }
        }

        /// <summary>
        /// Last attribute or content change, or null for the modification time.
        /// </summary>
        public DateTime? ChangedUtc
        {
            get
            {
                return _ChangedUtc;
            }
            set
            {
                _ChangedUtc = value.HasValue ? ObjectExpiry.ToUtc(value.Value) : null;
            }
        }

        /// <summary>
        /// When the object (not this version) was created, or null for the version's creation time (objects written before
        /// 0.7.0).
        /// </summary>
        public DateTime? BirthUtc
        {
            get
            {
                return _BirthUtc;
            }
            set
            {
                _BirthUtc = value.HasValue ? ObjectExpiry.ToUtc(value.Value) : null;
            }
        }

        /// <summary>
        /// DOS attributes for SMB (<c>FILE_ATTRIBUTE_*</c> bits). Default <see cref="DosArchive"/>.
        /// </summary>
        public int DosAttributes { get; set; } = DosArchive;

        /// <summary>
        /// The attributes every object has when nothing set them: 0644, owner and group 0, one link, archive.
        /// </summary>
        public static PosixAttributes Defaults
        {
            get
            {
                return new PosixAttributes();
            }
        }

        #endregion

        #region Private-Members

        // JSON is read with local times. They are kept as UTC, or writing them again would move them by the offset of the zone.
        private DateTime? _AccessedUtc = null;
        private DateTime? _ModifiedUtc = null;
        private DateTime? _ChangedUtc = null;
        private DateTime? _BirthUtc = null;
        private int _Mode = 420;
        private long _Uid = 0;
        private long _Gid = 0;
        private int _LinkCount = 1;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public PosixAttributes()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether these are exactly <see cref="Defaults"/> (no time set), so the extent can carry null instead.
        /// </summary>
        /// <returns>True when nothing differs from the defaults.</returns>
        public bool IsDefault()
        {
            return _Mode == 420 && _Uid == 0 && _Gid == 0 && _LinkCount == 1 && DosAttributes == DosArchive
                && !AccessedUtc.HasValue && !ModifiedUtc.HasValue && !ChangedUtc.HasValue && !BirthUtc.HasValue;
        }

        /// <summary>
        /// Copy the attributes.
        /// </summary>
        /// <returns>A copy.</returns>
        public PosixAttributes Clone()
        {
            return new PosixAttributes
            {
                Mode = _Mode,
                Uid = _Uid,
                Gid = _Gid,
                LinkCount = _LinkCount,
                AccessedUtc = AccessedUtc,
                ModifiedUtc = ModifiedUtc,
                ChangedUtc = ChangedUtc,
                BirthUtc = BirthUtc,
                DosAttributes = DosAttributes
            };
        }

        /// <summary>
        /// Copy attributes, or return null.
        /// </summary>
        /// <param name="attributes">Attributes, or null.</param>
        /// <returns>A copy, or null.</returns>
        public static PosixAttributes? CloneOrNull(PosixAttributes? attributes)
        {
            return attributes?.Clone();
        }

        /// <summary>
        /// Null when the attributes are the defaults, otherwise the attributes.
        /// </summary>
        /// <param name="attributes">Attributes, or null.</param>
        /// <returns>The attributes, or null.</returns>
        public static PosixAttributes? NullIfDefault(PosixAttributes? attributes)
        {
            if (attributes == null || attributes.IsDefault()) return null;
            return attributes;
        }

        #endregion
    }
}

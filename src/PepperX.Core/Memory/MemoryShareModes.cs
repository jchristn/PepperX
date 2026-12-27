namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Geo;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Resp;

    /// <summary>
    /// Share modes for the object protocols in Memory mode (archive/FILE_PROTOCOLS_PLAN.md FP6.8). A data type command is checked before it runs, by what
    /// its key specifications say it does with each key, so a command that would turn out to change nothing is refused too; Durable
    /// mode checks what the command did. This type is thread-safe.
    /// </summary>
    internal sealed class MemoryShareModes
    {
        #region Private-Members

        private static readonly HashSet<string> _Deletes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DEL", "UNLINK", "GETDEL" };
        private static readonly HashSet<string> _Moves = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "RENAME", "RENAMENX", "MOVE" };
        // They read or change what is known about the value, not its content.
        private static readonly HashSet<string> _About = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "EXPIRE", "PEXPIRE", "EXPIREAT", "PEXPIREAT", "PERSIST", "TTL", "PTTL", "EXPIRETIME", "PEXPIRETIME", "TYPE", "EXISTS", "TOUCH", "OBJECT", "MEMORY"
        };
        private readonly MemoryStore _Store;
        private readonly FileStateService _State;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="state">File protocol state.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        internal MemoryShareModes(MemoryStore store, FileStateService state)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _State = state ?? throw new ArgumentNullException(nameof(state));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether any file is open over NFS or SMB, so that checking is worth looking up the object.
        /// </summary>
        internal bool Any
        {
            get
            {
                return _State.HasMemoryOpens;
            }
        }

        /// <summary>
        /// Refuse an access to an object that another client's open does not share.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="objectId">Object, or 0 for none.</param>
        /// <param name="key">Its key, for the message.</param>
        /// <param name="access">The access.</param>
        /// <param name="client">The client whose own opens do not count, or empty.</param>
        /// <exception cref="ShareModeConflictException">An open does not share it.</exception>
        internal void Require(string containerId, long objectId, string key, FileShareAccessEnum access, string client)
        {
            if (objectId <= 0 || !Any) return;
            FileShareHolder? holder = _State.FindMemoryShareHolder(containerId, objectId, access, client);
            if (holder != null) throw new ShareModeConflictException(key, holder, access);
        }

        /// <summary>
        /// Refuse an access to the current object of a key.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="access">The access.</param>
        /// <param name="client">The client whose own opens do not count, or null not to check.</param>
        /// <exception cref="ShareModeConflictException">An open does not share it.</exception>
        internal void Require(string containerId, string key, FileShareAccessEnum access, string? client)
        {
            if (client == null || !Any) return;
            MemoryContainer? container = _Store.GetContainer(containerId);
            MemoryEntry? entry = container == null ? null : _Store.GetEntryIncludingExpired(container, key);
            // An expired value is gone; the command that finds it removes it.
            if (entry == null || (entry.Metadata.ExpiresUtc is DateTime expires && expires <= _Store.Clock.UtcNow)) return;
            Require(containerId, entry.Metadata.ObjectId, key, access, client);
        }

        /// <summary>
        /// Refuse a command that needs an access another client's open does not share.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="spec">The command.</param>
        /// <param name="request">Its request.</param>
        /// <exception cref="ShareModeConflictException">An open does not share it.</exception>
        internal void Require(DataTypeContext context, DataTypeCommandSpec spec, DataTypeRequest request)
        {
            if (context.ShareClient == null || !Any) return;
            if (IsAbout(spec)) return;
            IReadOnlyList<string> keys = request.GetKeys();
            if (keys.Count == 0) return;
            IReadOnlyList<RespKeySpec>? specs = DataTypeCommandCatalog.Table.Find(spec.Name)?.KeySpecs;
            for (int i = 0; i < keys.Count; i++)
            {
                FileShareAccessEnum? access = AccessOf(spec, request, specs, i);
                if (access.HasValue) Require(context.Container.Id, keys[i], access.Value, context.ShareClient);
            }
        }

        /// <summary>
        /// Whether a command only reads or changes what is known about a value (its expiry, its type), not its content.
        /// </summary>
        /// <param name="spec">Command.</param>
        /// <returns>True if so.</returns>
        internal static bool IsAbout(DataTypeCommandSpec spec)
        {
            int sub = spec.Name.IndexOf('|', StringComparison.Ordinal);
            return _About.Contains(sub < 0 ? spec.Name : spec.Name.Substring(0, sub));
        }

        /// <summary>
        /// What a command does with one of its keys.
        /// </summary>
        /// <param name="spec">Command.</param>
        /// <param name="request">Request.</param>
        /// <param name="specs">Key specifications of the command, or null.</param>
        /// <param name="index">Which of the request's keys.</param>
        /// <returns>Access, or null for nothing that a share mode covers, such as asking whether it exists.</returns>
        internal static FileShareAccessEnum? AccessOf(DataTypeCommandSpec spec, DataTypeRequest request, IReadOnlyList<RespKeySpec>? specs, int index)
        {
            if (_Deletes.Contains(spec.Name) || _Moves.Contains(spec.Name)) return FileShareAccessEnum.Delete;
            // GETEX reads the value and changes its expiry.
            if (String.Equals(spec.Name, "GETEX", StringComparison.OrdinalIgnoreCase)) return FileShareAccessEnum.Read;
            // GEORADIUS names its destination last and the request names it first.
            if (request is GeoSearchStoreRequest) return index == 0 ? FileShareAccessEnum.Write : FileShareAccessEnum.Read;
            if (specs == null || specs.Count == 0)
            {
                // A module's command: the merges name their destination first.
                if (!spec.IsWrite) return FileShareAccessEnum.Read;
                return index > 0 && spec.Name.EndsWith("MERGE", StringComparison.OrdinalIgnoreCase) ? FileShareAccessEnum.Read : FileShareAccessEnum.Write;
            }
            RespKeySpec use = specs[Math.Min(index, specs.Count - 1)];
            if (!spec.IsWrite || use.HasFlag("RO")) return use.HasFlag("access") ? FileShareAccessEnum.Read : null;
            return FileShareAccessEnum.Write;
        }

        #endregion
    }
}

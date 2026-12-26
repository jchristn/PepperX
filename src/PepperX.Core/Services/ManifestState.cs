namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Storage.Manifest;

    /// <summary>
    /// What the manifest records say once they are folded together in the order they were written: the newest record of each
    /// version row, the newest release of each object, what was destroyed, the key each version row has, and the names of each
    /// hard-linked object. Not thread safe.
    /// </summary>
    internal sealed class ManifestState
    {
        #region Internal-Members

        /// <summary>The newest <c>Object</c> record of each version row.</summary>
        internal Dictionary<string, ManifestRecord> Versions { get; } = new Dictionary<string, ManifestRecord>(StringComparer.Ordinal);

        /// <summary>The newest <c>Release</c> record of each object.</summary>
        internal Dictionary<long, ManifestRecord> Releases { get; } = new Dictionary<long, ManifestRecord>();

        /// <summary>Version rows that were destroyed.</summary>
        internal HashSet<string> Purged { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The last record that names a key, by version row (or by object, for a record without one).</summary>
        internal Dictionary<string, ManifestRecord> Keys { get; } = new Dictionary<string, ManifestRecord>(StringComparer.Ordinal);

        /// <summary>The last <c>Links</c> record of each object that has more than one name.</summary>
        internal Dictionary<long, ManifestRecord> Links { get; } = new Dictionary<long, ManifestRecord>();

        /// <summary>The highest segment number read, or 0.</summary>
        internal long HighestSegment { get; set; } = 0;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Fold in the next record.
        /// </summary>
        /// <param name="record">Record.</param>
        internal void Absorb(ManifestRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            switch (record.Kind)
            {
                case ManifestRecordKindEnum.Rename:
                    if (!String.IsNullOrEmpty(record.KeyBase64)) Keys[KeyOf(record)] = record;
                    return;
                case ManifestRecordKindEnum.Links:
                    // One name left: the object's key says it.
                    if (record.NamesBase64 != null && record.NamesBase64.Count > 1) Links[record.ObjectId] = record;
                    else Links.Remove(record.ObjectId);
                    return;
                case ManifestRecordKindEnum.Purge:
                    if (!String.IsNullOrEmpty(record.VersionRowId)) Purged.Add(record.VersionRowId);
                    return;
                case ManifestRecordKindEnum.Release:
                    if (!Releases.TryGetValue(record.ObjectId, out ManifestRecord? prior) || prior.ChangeCounter <= record.ChangeCounter) Releases[record.ObjectId] = record;
                    if (record.Deleted) Links.Remove(record.ObjectId);
                    return;
                default:
                    if (String.IsNullOrEmpty(record.VersionRowId) || String.IsNullOrEmpty(record.KeyBase64)) return;
                    if (Versions.TryGetValue(record.VersionRowId, out ManifestRecord? known) && known.ChangeCounter > record.ChangeCounter) return;
                    Versions[record.VersionRowId] = record;
                    Keys[KeyOf(record)] = record;
                    return;
            }
        }

        #endregion

        #region Private-Methods

        private static string KeyOf(ManifestRecord record)
        {
            return !String.IsNullOrEmpty(record.VersionRowId) ? record.VersionRowId : "object " + record.ObjectId;
        }

        #endregion
    }
}

namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// Names in Memory mode (archive/FILE_PROTOCOLS_PLAN.md FP3.12, F6): renames in place, which move a name and everything under it in one
    /// pass with its version history, and hard links, which give one object several names. Every method here runs with the
    /// container's gate held on the write side, so no reader or writer of the container is inside meanwhile.
    /// </summary>
    public sealed partial class MemoryStore
    {
        #region Internal-Methods

        /// <summary>
        /// Whether a key is one of several names of an object (a hard link). Caller holds the key's stripe or the container's gate.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <returns>True when linked.</returns>
        internal bool IsLinkedName(MemoryContainer container, string key)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (!container.HasLinks) return false;
            lock (container.SyncRoot)
            {
                return container.LinkedNamesLocked(key) != null;
            }
        }

        /// <summary>
        /// The live entries a rename of a name moves: the file's entry, or a folder's own key and every key under it. Caller holds
        /// the container's gate on the write side.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="path">Path of the name, without a trailing '/'.</param>
        /// <param name="folder">Whether the name is a folder.</param>
        /// <returns>Entries, in key order.</returns>
        internal List<MemoryEntry> EntriesOfName(MemoryContainer container, string path, bool folder)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            List<MemoryEntry> entries = new List<MemoryEntry>();
            lock (container.SyncRoot)
            {
                if (!folder)
                {
                    if (container.TryGetEntry(path, out MemoryEntry entry) && !entry.Removed) entries.Add(entry);
                    return entries;
                }
                foreach (string key in container.KeysUnder(path + "/", null, Int32.MaxValue))
                {
                    if (container.TryGetEntry(key, out MemoryEntry entry) && !entry.Removed) entries.Add(entry);
                }
            }
            return entries;
        }

        /// <summary>
        /// Move a name to a new path in place (FP3.12, F25 for Memory): a file's entry, or a folder's own key and every key under it,
        /// in one pass over the key index; each moved entry keeps its value, object ID, version, and expiry. In a versioned
        /// container the noncurrent versions and delete markers under the name move with it, so the history lists under the new
        /// name and nothing is left under the old one, as in Durable mode (FP3.8). Linked names stay linked. Caller holds the
        /// container's gate on the write side and has checked that the target is free and its folder exists.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="sourcePath">Path of the name, without a trailing '/'.</param>
        /// <param name="targetPath">New path, without a trailing '/'.</param>
        /// <param name="folder">Whether the name is a folder.</param>
        /// <returns>Number of live entries moved.</returns>
        internal int MoveName(MemoryContainer container, string sourcePath, string targetPath, bool folder)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (sourcePath == null) throw new ArgumentNullException(nameof(sourcePath));
            if (targetPath == null) throw new ArgumentNullException(nameof(targetPath));
            List<MemoryEntry> moved = EntriesOfName(container, sourcePath, folder);
            bool searched = container.HasSearchIndexes && SearchIndexer != null;
            if (searched)
            {
                foreach (MemoryEntry entry in moved) SearchIndexer!.Invoke(container, entry, true);
            }

            long baseDelta = 0;
            lock (container.SyncRoot)
            {
                if (folder) container.MoveFoldersLocked(sourcePath, targetPath);
                foreach (MemoryEntry entry in moved)
                {
                    string newKey = targetPath + entry.Key.Substring(sourcePath.Length);
                    long delta = container.RekeyEntryLocked(entry, newKey);
                    if (delta != 0) _Accountant.AddEntryBytes(entry.ValueType, delta);
                    baseDelta += delta;
                }

                container.LeaveFoldersLocked(folder ? sourcePath + "/" : sourcePath, Events.ChangeOrigin.MovesFolderTimes);

                List<string> versionKeys = folder ? container.VersionKeysUnderLocked(sourcePath + "/") : new List<string> { sourcePath };
                foreach (string key in versionKeys)
                {
                    List<MemoryVersion>? chain = container.TakeVersionsLocked(key);
                    if (chain == null) continue;
                    string newKey = targetPath + key.Substring(sourcePath.Length);
                    foreach (MemoryVersion version in chain)
                    {
                        if (version.Entry != null)
                        {
                            long delta = version.Entry.Rekey(newKey);
                            if (delta != 0) _Accountant.AddEntryBytes(version.Entry.ValueType, delta);
                            baseDelta += delta;
                        }
                        else
                        {
                            version.Metadata.Key = newKey;
                        }
                    }
                    container.PutVersionsLocked(newKey, chain);
                }

                if (container.HasLinks)
                {
                    List<string> linked = folder ? container.LinkedKeysUnderLocked(sourcePath + "/") : new List<string> { sourcePath };
                    foreach (string key in linked) container.RenameLinkLocked(key, targetPath + key.Substring(sourcePath.Length));
                }
            }

            // A longer or shorter path takes more or fewer bytes, and removing the entry releases what it takes then.
            _Accountant.Charge(baseDelta);
            container.AddAccountedBytes(baseDelta);
            foreach (MemoryEntry entry in moved)
            {
                if (entry.Metadata.ObjectId > 0) _ObjectLocations[entry.Metadata.ObjectId] = new MemoryObjectLocation(container.Id, entry.Key);
                MemoryTimeSeriesValue? series = entry.Value as MemoryTimeSeriesValue;
                if (series != null && series.Meta != null && container.HasTimeSeriesIndex)
                {
                    container.TimeSeriesIndex.Remove(sourcePath + entry.Key.Substring(targetPath.Length));
                    container.TimeSeriesIndex.Set(entry.Key, series.Meta.Labels);
                }
                if (searched) SearchIndexer!.Invoke(container, entry, false);
            }
            return moved.Count;
        }

        /// <summary>
        /// Give a file's object one more name (FP3.12, a hard link): a new entry under the key with the same object ID, content,
        /// attributes, and content type. The content is shared, not copied: the new entry holds the same immutable payload or piece
        /// list. Every name's link count becomes the number of names. Caller holds the container's gate on the write side and has
        /// checked that the key is free and its folder exists.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="source">Live entry of a file (a string).</param>
        /// <param name="key">New name.</param>
        /// <param name="replace">Takes the value the key has, for a caller that replaces it; runs once the memory is admitted. Or null.</param>
        /// <param name="freed">Bytes <paramref name="replace"/> frees, which the new name may use.</param>
        /// <returns>The new entry.</returns>
        internal MemoryEntry AddName(MemoryContainer container, MemoryEntry source, string key, Action? replace = null, long freed = 0)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (source.ValueType != ValueTypeEnum.String) throw new ArgumentException("Only a file can have another name.", nameof(source));
            MemoryEntry entry = SharedCopy(container, source, key, freed);
            replace?.Invoke();
            CommitEntry(container, entry);
            List<string>? names;
            lock (container.SyncRoot)
            {
                container.AddLinkLocked(source.Metadata.ObjectId, source.Key, key);
                names = container.LinkedNamesLocked(key);
            }
            if (names != null) SetLinkCount(container, names, DateTime.UtcNow);
            return entry;
        }

        /// <summary>
        /// Remove one name of an object that has others (FP3.12). In a versioned container the name keeps the value as a noncurrent
        /// version under a delete marker, as a delete does; the object lives on under its other names. Caller holds the container's
        /// gate on the write side.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <returns>True when the name was removed; false when it is not one of several names.</returns>
        internal bool RemoveName(MemoryContainer container, string key)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            List<string>? names;
            MemoryEntry? entry;
            lock (container.SyncRoot)
            {
                names = container.LinkedNamesLocked(key);
                if (names == null || !container.TryGetEntry(key, out MemoryEntry found)) return false;
                entry = found;
                container.RemoveLinkLocked(key);
            }
            DeleteEntry(container, entry, MemoryRemovalReasonEnum.Deleted);
            names.Remove(key);
            // The links are gone when one name is left, so its place is noted here.
            _ObjectLocations[entry.Metadata.ObjectId] = new MemoryObjectLocation(container.Id, names[0]);
            SetLinkCount(container, names, DateTime.UtcNow);
            return true;
        }

        /// <summary>
        /// After a write through one name of a linked object, give its other names the same content and attributes (FP3.12): each
        /// other name gets a new entry that shares the written entry's payload or piece list, as a write to it would (in a versioned
        /// container its previous value becomes a noncurrent version). Caller holds the container's gate on the write side.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="written">The entry just committed under one name.</param>
        internal void MirrorLinks(MemoryContainer container, MemoryEntry written)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (written == null) throw new ArgumentNullException(nameof(written));
            List<string>? names;
            lock (container.SyncRoot)
            {
                names = container.LinkedNamesLocked(written.Key);
            }
            if (names == null) return;
            foreach (string name in names)
            {
                if (String.Equals(name, written.Key, StringComparison.Ordinal)) continue;
                MemoryEntry? old = GetEntryIncludingExpired(container, name);
                MemoryEntry copy = SharedCopy(container, written, name);
                if (old != null) SupersedeEntry(container, old, true);
                CommitEntry(container, copy);
            }
            SetLinkCount(container, names, null);
        }

        /// <summary>
        /// The names of the linked object a key names, the key included, or null when it has no other name.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <returns>A copy of the names, or null.</returns>
        internal List<string>? LinkedNames(MemoryContainer container, string key)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (!container.HasLinks) return null;
            lock (container.SyncRoot)
            {
                return container.LinkedNamesLocked(key);
            }
        }

        /// <summary>
        /// Keys with the other names of every linked object among them, for a command that locks all it may change. Caller holds the
        /// container's gate, so no name is added or removed meanwhile.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="keys">Keys.</param>
        /// <returns>The same list when no key is linked, else a longer one.</returns>
        internal IReadOnlyList<string> WithLinkedNames(MemoryContainer container, IReadOnlyList<string> keys)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            if (!container.HasLinks) return keys;
            HashSet<string>? all = null;
            foreach (string key in keys)
            {
                List<string>? names = LinkedNames(container, key);
                if (names == null) continue;
                all ??= new HashSet<string>(keys, StringComparer.Ordinal);
                all.UnionWith(names);
            }
            return all != null ? new List<string>(all) : keys;
        }

        /// <summary>
        /// After a key stopped being a name of a linked object (a value of its own replaced it), count the names that are left.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="before">The names before, from <see cref="LinkedNames"/>.</param>
        /// <param name="key">The key that left.</param>
        internal void RecountLinks(MemoryContainer container, List<string> before, string key)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (before == null) throw new ArgumentNullException(nameof(before));
            List<string> others = before.FindAll(name => !String.Equals(name, key, StringComparison.Ordinal));
            if (others.Count == 0) return;
            lock (container.SyncRoot) container.RemoveLinkLocked(key);
            MemoryEntry? left = GetEntryIncludingExpired(container, others[0]);
            if (left != null) _ObjectLocations[left.Metadata.ObjectId] = new MemoryObjectLocation(container.Id, left.Key);
            SetLinkCount(container, others, DateTime.UtcNow);
        }

        /// <summary>
        /// Eviction took one name of an object: the names that are left count themselves again.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="lost">The removed entry.</param>
        private void LoseLinkedName(MemoryContainer container, MemoryEntry lost)
        {
            List<string> left = new List<string>();
            lock (container.SyncRoot)
            {
                string? other = container.OtherNameLocked(lost.Metadata.ObjectId, lost.Key);
                if (other == null) return;
                container.RemoveLinkLocked(lost.Key);
                left.AddRange(container.LinkedNamesLocked(other) ?? new List<string> { other });
            }
            SetLinkCount(container, left, DateTime.UtcNow);
        }

        /// <summary>
        /// Give the other names of a linked object the expiry of the one a command changed.
        /// </summary>
        /// <param name="entry">The changed entry.</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        internal void MirrorExpiry(MemoryEntry entry, DateTime? expiresUtc)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            MemoryContainer? container = GetContainer(entry.Metadata.ContainerId);
            List<string>? names = container != null ? LinkedNames(container, entry.Key) : null;
            if (names == null) return;
            foreach (string name in names)
            {
                if (String.Equals(name, entry.Key, StringComparison.Ordinal)) continue;
                MemoryEntry? other = GetEntryIncludingExpired(container!, name);
                if (other != null) SetEntryExpiry(other, expiresUtc);
            }
        }

        /// <summary>
        /// Change the attributes of every name of a linked object at once (FP3.12): they are one object's attributes. Caller holds
        /// the container's gate on the write side.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="changed">The entry whose attributes were just changed.</param>
        internal void MirrorAttributes(MemoryContainer container, MemoryEntry changed)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (changed == null) throw new ArgumentNullException(nameof(changed));
            List<string>? names;
            lock (container.SyncRoot)
            {
                names = container.LinkedNamesLocked(changed.Key);
            }
            if (names == null) return;
            foreach (string name in names)
            {
                if (String.Equals(name, changed.Key, StringComparison.Ordinal)) continue;
                MemoryEntry? other = GetEntryIncludingExpired(container, name);
                if (other == null) continue;
                other.Metadata.Posix = PosixAttributes.CloneOrNull(changed.Metadata.Posix);
                other.Metadata.LastUpdateUtc = changed.Metadata.LastUpdateUtc;
                other.SetVersion(NextVersion());
            }
        }

        #endregion

        #region Private-Methods

        // A new entry under another key that holds the same object: metadata copied with a new extent ID and location, the value
        // sharing the source's immutable payload (or, for a piece list or inline content, its metadata carrying the content). Bytes the caller is about
        // to free are charged first, without a limit check, and settled with the entry.
        private MemoryEntry SharedCopy(MemoryContainer container, MemoryEntry source, string key, long freed = 0)
        {
            Extent metadata = CopyExtent(source.Metadata);
            metadata.Id = IdGenerator.GenerateExtentId();
            metadata.Key = key;
            metadata.ContainerId = container.Id;
            metadata.StorageDriver = StorageDriverTypeEnum.Memory;
            metadata.StorageLocation = container.Id + "/" + metadata.Id;
            metadata.State = ExtentStateEnum.Active;
            metadata.VersionId = Constants.NullVersionId;
            metadata.NoncurrentSinceUtc = null;
            metadata.IsDeleteMarker = false;
            MemoryStringValue? text = source.Value as MemoryStringValue;
            MemoryValue value = text != null ? text.Shared() : new MemoryStringValue(source.Metadata.SizeBytes);
            _Accountant.Charge(freed);
            MemoryEntry entry = PrepareEntry(metadata, value, source.MetadataObjectBytes, freed);
            entry.MetadataObject = source.MetadataObject;
            return entry;
        }

        // Every name of the object counts the names (nlink), and its change time moves when the count changes.
        private void SetLinkCount(MemoryContainer container, List<string> names, DateTime? changedUtc)
        {
            foreach (string name in names)
            {
                MemoryEntry? entry = GetEntryIncludingExpired(container, name);
                if (entry == null) continue;
                PosixAttributes posix = (entry.Metadata.Posix ?? PosixAttributes.Defaults).Clone();
                if (posix.LinkCount == names.Count && !changedUtc.HasValue) continue;
                posix.LinkCount = names.Count;
                if (changedUtc.HasValue) posix.ChangedUtc = changedUtc;
                entry.Metadata.Posix = PosixAttributes.NullIfDefault(posix);
            }
        }

        #endregion
    }
}

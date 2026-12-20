namespace PepperX.StorageNode.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using PepperX.StorageNode.Core.Settings;
    using PepperX.StorageNode.Core.Volumes;
    using SyslogLogging;

    /// <summary>
    /// Opens the disk volumes of a storage node and finds out which storage node they make up. A disk that is not mounted looks like an
    /// empty directory, so an empty path is not taken for a new volume while the other labels name one that is gone.
    /// </summary>
    internal sealed class StorageNodeVolumes
    {
        internal string StorageNodeId { get; }

        internal List<IShardVolume> Volumes { get; }

        private StorageNodeVolumes(string storageNodeId, List<IShardVolume> volumes)
        {
            StorageNodeId = storageNodeId;
            Volumes = volumes;
        }

        internal static StorageNodeVolumes Open(StorageNodeSettings settings, LoggingModule? logging)
        {
            if (settings.Volumes.Count < 1 || settings.Volumes.Count > 64) throw new InvalidOperationException("Volumes needs 1 to 64 entries.");
            List<StorageVolumeSettings> paths = settings.Volumes;
            Dictionary<string, VolumeLabel?> labels = new Dictionary<string, VolumeLabel?>(StringComparer.Ordinal);
            foreach (StorageVolumeSettings volume in paths)
            {
                string path = Path.GetFullPath(volume.Path);
                if (labels.ContainsKey(path)) throw new InvalidOperationException("Volume '" + volume.Path + "' is listed twice.");
                try
                {
                    labels[path] = DiskShardVolume.ReadLabel(path);
                }
                catch (Exception e) when (IsUnusable(e))
                {
                    // One bad disk does not take the others with it. Controllers see that the volume is gone.
                    if (paths.Count == 1) throw Unusable(volume.Path, e);
                    logging?.Error("[StorageNode] volume '" + volume.Path + "' cannot be read and is left out: " + e.Message);
                }
            }
            List<KeyValuePair<string, VolumeLabel?>> labelled = labels.Where(l => l.Value != null).ToList();
            string id = settings.StorageNodeId ?? (labelled.Count > 0 ? labelled[0].Value!.StorageNodeId : StorageNodeService.GenerateId(StorageNodeConstants.StorageNodeIdPrefix));
            foreach (KeyValuePair<string, VolumeLabel?> label in labelled)
            {
                if (label.Value!.StorageNodeId == id) continue;
                if (settings.StorageNodeId != null)
                    throw new InvalidOperationException("Volume '" + label.Key + "' belongs to storage node '" + label.Value.StorageNodeId + "', but StorageNodeId is '" + id + "'. Remove StorageNodeId to use the volume's, or mount the right volume.");
                throw new InvalidOperationException("Volumes '" + labelled[0].Key + "' and '" + label.Key + "' belong to different storage nodes ('" + id + "', '" + label.Value.StorageNodeId + "'). Give each storage node its own volumes.");
            }
            string? missing = labelled.SelectMany(l => l.Value!.Volumes).Except(labelled.Select(l => l.Value!.VolumeId)).FirstOrDefault();
            foreach (StorageVolumeSettings volume in paths)
            {
                string path = Path.GetFullPath(volume.Path);
                if (!labels.TryGetValue(path, out VolumeLabel? label) || label != null) continue;
                if (Directory.Exists(Path.Combine(path, "shards")) && Directory.EnumerateFileSystemEntries(Path.Combine(path, "shards")).Any())
                    throw new InvalidOperationException("Volume '" + volume.Path + "' holds shards but has no " + DiskShardVolume.LabelFile + ". Restore the file, or point Volumes at another path.");
                if (missing != null && !volume.Initialize)
                    throw new InvalidOperationException("Volume '" + volume.Path + "' has no label, but this storage node also had volume " + missing + ", which is missing. Mount its disk, or set Initialize to true for this path to start with an empty volume. If that volume was retired, take this path out of Volumes (PEPPERX_STORAGE_NODE_VOLUMES) instead.");
                labels[path] = new VolumeLabel { StorageNodeId = id, VolumeId = StorageNodeService.GenerateId(StorageNodeConstants.VolumeIdPrefix) };
            }
            if (missing != null) logging?.Warn("[StorageNode] volume " + missing + " is no longer among the volumes of this storage node");

            List<string> all = labels.Values.Select(l => l!.VolumeId).ToList();
            List<IShardVolume> opened = new List<IShardVolume>();
            try
            {
                foreach (StorageVolumeSettings volume in paths)
                {
                    string path = Path.GetFullPath(volume.Path);
                    if (!labels.TryGetValue(path, out VolumeLabel? label)) continue;
                    label!.Volumes = all;
                    try
                    {
                        opened.Add(DiskShardVolume.Open(path, volume.ReservedBytes, label, settings.Journal));
                    }
                    catch (Exception e) when (IsUnusable(e))
                    {
                        throw Unusable(volume.Path, e);
                    }
                }
                return new StorageNodeVolumes(id, opened);
            }
            catch (Exception)
            {
                foreach (IShardVolume volume in opened) volume.Dispose();
                throw;
            }
        }

        private static bool IsUnusable(Exception e)
        {
            return e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is JsonException;
        }

        private static InvalidOperationException Unusable(string path, Exception e)
        {
            return new InvalidOperationException("Volume '" + path + "' cannot be used: " + e.Message + " Check the path in Volumes (PEPPERX_STORAGE_NODE_VOLUMES), its permissions, and its " + DiskShardVolume.LabelFile + ".", e);
        }
    }
}

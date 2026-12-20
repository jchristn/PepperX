namespace PepperX.Server
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Caching;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Conversion;
    using PepperX.Core.Storage.Distributed;
    using SyslogLogging;

    /// <summary>
    /// The maintenance command <c>convert-storage</c>: moves the files of the old Disk driver to storage nodes, and deletes them once it is told to.
    /// Exit codes: 0 done, 1 refused and nothing changed, 2 ended with damaged files.
    /// </summary>
    public sealed class StorageConversionCommand
    {
        /// <summary>
        /// Name of the command.
        /// </summary>
        public const string Name = "convert-storage";

        private const string _Command = "  dotnet PepperX.Server.dll " + Name;
        private readonly PepperXSettings _Settings;
        private readonly LoggingModule _Logging;
        private readonly TextWriter _Output;
        private readonly TextReader? _Input;
        private readonly bool _IsFileDisk;
        private bool _VerifyOnly = false;
        private bool _DeleteOldFiles = false;
        private bool _SkipDamaged = false;
        private bool _Yes = false;
        private long _LastProgress = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Settings. The driver is set to Distributed.</param>
        /// <param name="logging">Logging.</param>
        /// <param name="output">Where messages go.</param>
        /// <param name="input">Where answers come from. Null: there is no terminal.</param>
        public StorageConversionCommand(PepperXSettings settings, LoggingModule logging, TextWriter output, TextReader? input)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Output = output ?? throw new ArgumentNullException(nameof(output));
            _Input = input;
            _IsFileDisk = settings.Storage.Driver == StorageDriverTypeEnum.Disk;
            settings.Storage.Driver = StorageDriverTypeEnum.Distributed;
        }

        /// <summary>
        /// Run the command.
        /// </summary>
        /// <param name="args">Arguments after the name of the command.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Exit code.</returns>
        public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(args);
            foreach (string arg in args)
            {
                switch (arg)
                {
                    case "--verify-only": _VerifyOnly = true; break;
                    case "--delete-old-files": _DeleteOldFiles = true; break;
                    case "--skip-damaged": _SkipDamaged = true; break;
                    case "--yes": _Yes = true; break;
                    default: return Refuse("Unknown option '" + arg + "'. Use --verify-only, --skip-damaged, --delete-old-files, or --yes.");
                }
            }
            if (_VerifyOnly && (_DeleteOldFiles || _SkipDamaged)) return Refuse("--verify-only changes nothing, so it cannot be combined with --skip-damaged or --delete-old-files.");
            if (_DeleteOldFiles && _SkipDamaged) return Refuse("Run --skip-damaged first, and --delete-old-files when PepperX works.");

            IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(_Settings.Database, _Logging, token).ConfigureAwait(false);
            await using (db.ConfigureAwait(false))
            {
                if (db.StorageConversion == null) return Refuse("Only Durable mode keeps files, so there is nothing to convert.");
                LegacyDiskReader old = new LegacyDiskReader(_Settings.Storage.Disk.RootDirectory);
                LegacyTotals totals = await db.StorageConversion.CountAsync(token).ConfigureAwait(false);
                if (_DeleteOldFiles) return await DeleteAsync(db, old, totals, token).ConfigureAwait(false);

                NodeRecord? running = await FindRunningAsync(db, token).ConfigureAwait(false);
                if (running != null && !_VerifyOnly)
                {
                    double seconds = Math.Max(0, (DateTime.UtcNow - running.LastHeartbeatUtc).TotalSeconds);
                    return Refuse("A controller is running (" + running.Id + ", last seen " + seconds.ToString("F0", CultureInfo.InvariantCulture) + " seconds ago). Stop every controller, then run this again.");
                }
                if (totals.Extents == 0)
                {
                    _Output.WriteLine("There is nothing to convert: no extent is in the old format.");
                    return 0;
                }
                if (!Directory.Exists(old.Root)) return Refuse("The directory of the old files, " + old.Root + ", does not exist. Set Storage.Disk.RootDirectory to where they are.");
                return await ConvertAsync(db, old, totals, token).ConfigureAwait(false);
            }
        }

        private static string Size(long bytes)
        {
            string[] units = new string[] { "bytes", "KiB", "MiB", "GiB", "TiB", "PiB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return value.ToString(unit == 0 ? "F0" : "F1", CultureInfo.InvariantCulture) + " " + units[unit];
        }

        private static string Number(long value)
        {
            return value.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static string Csv(string text)
        {
            // A spreadsheet would run a cell that starts like a formula.
            if (text.Length > 0 && "=+-@\t\r".Contains(text[0], StringComparison.Ordinal)) text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        private int Refuse(string reason)
        {
            _Output.WriteLine(reason + " Nothing was changed.");
            return 1;
        }

        private async Task<NodeRecord?> FindRunningAsync(IMetadataDatabaseDriver db, CancellationToken token)
        {
            IReadOnlyList<NodeRecord> nodes = await db.Nodes.ListAsync(token).ConfigureAwait(false);
            return nodes.FirstOrDefault(node => (DateTime.UtcNow - node.LastHeartbeatUtc).TotalSeconds < _Settings.Cluster.NodeDeadAfterSeconds);
        }

        private async Task<int> ConvertAsync(IMetadataDatabaseDriver db, LegacyDiskReader old, LegacyTotals totals, CancellationToken token)
        {
            DistributedExtentStorageDriver storage;
            try
            {
                storage = await ExtentStorageDriverFactory.CreateDistributedAsync(_Settings.Storage, db, "convert-" + Environment.MachineName, _Logging, token, true).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                return Refuse(ex.Message);
            }
            await using (storage.ConfigureAwait(false))
            {
                ContainerCacheManager cache = new ContainerCacheManager(_Logging);
                ObjectDeleteService deletes = new ObjectDeleteService(db, storage, _Settings, new LocalLockRegistry(), cache, _Logging);
                StorageConverter converter = new StorageConverter(db, old, storage, deletes);
                long started = Environment.TickCount64;
                _LastProgress = started;
                converter.Progressed = report => ShowProgress(report, totals, started);
                if (_VerifyOnly)
                {
                    _Output.WriteLine("Reading " + Number(totals.Extents) + " extents (" + Size(totals.Bytes) + ") in " + old.Root + ". Nothing is changed.");
                    return Finish(await converter.VerifyAsync(token).ConfigureAwait(false), old, totals);
                }

                string? refusal = Describe(storage.Cluster, old, totals);
                if (refusal != null) return Refuse(refusal);
                if (!Confirm("Continue? Type yes: ", "yes")) return Refuse("The conversion was not started.");
                return Finish(await converter.ConvertAsync(_SkipDamaged, token).ConfigureAwait(false), old, totals);
            }
        }

        private string? Describe(StorageCluster cluster, LegacyDiskReader old, LegacyTotals totals)
        {
            StorageTopology topology = cluster.Topology;
            ProtectionPolicy policy = topology.DefaultPolicy;
            bool isCoded = policy.Scheme == ProtectionSchemeEnum.ErasureCoding;
            int shards = isCoded ? policy.DataShards!.Value + policy.ParityShards!.Value : policy.Copies ?? 1;
            double overhead = isCoded ? (double)shards / policy.DataShards!.Value : shards;
            int domains = topology.CountDomains(policy.FailureDomainLevel);
            int answered = topology.StorageNodes.Values.Count(node => node.IsWritable);
            string level = policy.FailureDomainLevel.ToString().ToLowerInvariant();
            if (domains < shards) return "Policy " + policy.Name + " needs " + shards + " " + level + (shards == 1 ? String.Empty : "s") + ", and " + answered + " storage node" + (answered == 1 ? String.Empty : "s") + " answered.";

            long needed = (long)(totals.Bytes * overhead * 1.02);
            long free = topology.Writable.Sum(volume => volume.Record.FreeBytes);
            TopologyNode? own = topology.StorageNodes.Values.FirstOrDefault(node => node.Row.Record.IsInProcess && node.IsWritable);
            string to = own != null ? "the storage node in this controller, volume " + String.Join(", ", own.Volumes.Select(volume => volume.Record.Path)) : answered + " storage nodes";
            if (free < needed) return "Not enough free space: " + Size(needed) + " needed, " + Size(free) + " free on " + to + ".";

            _Output.WriteLine("PepperX storage conversion");
            _Output.WriteLine("  From        " + old.Root + " (old Disk format)");
            _Output.WriteLine("  To          " + to);
            _Output.WriteLine("  Policy      " + policy.Name + " (" + (isCoded ? policy.DataShards + " data and " + policy.ParityShards + " parity shards" : shards + (shards == 1 ? " copy" : " copies")) + ")");
            _Output.WriteLine("  To convert  " + Number(totals.Extents) + " extents, " + Size(totals.Bytes));
            _Output.WriteLine("  Free space  " + Size(free) + "; " + Size(needed) + " needed. The old files stay until you delete them.");
            _Output.WriteLine();
            if (totals.Converted > 0) _Output.WriteLine("Continuing: " + Number(totals.Converted) + " of " + Number(totals.Converted + totals.Extents) + " extents were already converted.");
            _Output.WriteLine("No controller may run until this ends. You can stop it at any time and start it again.");
            return null;
        }

        private bool Confirm(string question, string answer)
        {
            if (_Yes) return true;
            if (_Input == null)
            {
                _Output.WriteLine("There is no terminal to ask on. Add --yes to go ahead.");
                return false;
            }
            _Output.Write(question);
            _Output.Flush();
            return String.Equals(_Input.ReadLine()?.Trim(), answer, StringComparison.OrdinalIgnoreCase);
        }

        private void ShowProgress(ConversionReport report, LegacyTotals totals, long started)
        {
            long now = Environment.TickCount64;
            bool isTerminal = _Input != null;
            if (now - _LastProgress < (isTerminal ? 1000 : 60000)) return;
            _LastProgress = now;
            double seconds = Math.Max(0.001, (now - started) / 1000.0);
            double share = totals.Bytes > 0 ? (double)report.Bytes / totals.Bytes : (double)report.Extents / Math.Max(1, totals.Extents);
            string left = share <= 0 ? String.Empty : "   about " + Math.Ceiling(seconds * (1 - Math.Min(1, share)) / share / 60).ToString("F0", CultureInfo.InvariantCulture) + " min left";
            string line = (share * 100).ToString("F0", CultureInfo.InvariantCulture).PadLeft(4) + "%   " + Number(report.Extents) + " of " + Number(totals.Extents) + " extents   " + Size(report.Bytes) + "   "
                + Size((long)(report.Bytes / seconds)) + "/s" + left + "   " + report.Damaged.Count + " damaged";
            if (isTerminal) _Output.Write("\r" + line.PadRight(110));
            else _Output.WriteLine(line);
        }

        private int Finish(ConversionReport report, LegacyDiskReader old, LegacyTotals totals)
        {
            if (_Input != null) _Output.WriteLine();
            foreach (string problem in report.Problems) _Output.WriteLine(problem);
            if (report.Unreferenced.Count > 0)
                _Output.WriteLine(Number(report.Unreferenced.Count) + " old files are not in the database and are not converted: see " + WriteList(old, "convert-unreferenced.csv", "location", report.Unreferenced.Select(Csv)));
            string list = report.Damaged.Count == 0 ? String.Empty : WriteList(old, "convert-damaged.csv", "container,key,version,extent,location,reason", report.Damaged.Select(damaged =>
                String.Join(",", new string[] { damaged.Extent.ContainerId, RedisKeyCodec.Display(damaged.Extent.Key), damaged.Extent.VersionId, damaged.Extent.Id, damaged.Extent.StorageLocation, damaged.Reason }.Select(Csv))));
            if (_VerifyOnly)
            {
                _Output.WriteLine(Number(report.Extents) + " extents can be converted." + (report.Damaged.Count == 0 ? " 0 damaged." : " " + Number(report.Damaged.Count) + " cannot: see " + list + "."));
                return report.Damaged.Count == 0 ? 0 : 2;
            }
            if (report.Damaged.Count > 0 && !_SkipDamaged)
            {
                _Output.WriteLine(Number(report.Extents) + " extents converted. " + Number(report.Damaged.Count) + " could not be: see " + list + ".");
                _Output.WriteLine("PepperX will not start until they are dealt with. Either restore those files from a backup and run this again,");
                _Output.WriteLine("or give them up:");
                _Output.WriteLine(_Command + " --skip-damaged");
                _Output.WriteLine("With --skip-damaged, those " + Number(report.Damaged.Count) + " objects are removed from the database and cannot be recovered by PepperX.");
                return 2;
            }
            _Output.WriteLine("Done. " + Number(report.Extents) + " extents converted and checked. " + Number(report.Damaged.Count) + " damaged" + (report.Damaged.Count == 0 ? "." : " and removed: see " + list + "."));
            if (_IsFileDisk) _Output.WriteLine("Set Storage.Driver to Distributed in the settings file, or remove it. Then start PepperX.");
            else _Output.WriteLine("Start PepperX now.");
            _Output.WriteLine("The old files are still in " + old.Root + " (" + Size(totals.Bytes) + ").");
            _Output.WriteLine("When you are sure you will not go back to the previous version, delete them with:");
            _Output.WriteLine(_Command + " --delete-old-files");
            return 0;
        }

        private static string WriteList(LegacyDiskReader old, string name, string header, IEnumerable<string> lines)
        {
            string path = Path.Combine(Path.GetDirectoryName(old.Root) ?? old.Root, name);
            StringBuilder text = new StringBuilder(header).Append('\n');
            foreach (string line in lines) text.Append(line).Append('\n');
            File.WriteAllText(path, text.ToString());
            return path;
        }

        private async Task<int> DeleteAsync(IMetadataDatabaseDriver db, LegacyDiskReader old, LegacyTotals totals, CancellationToken token)
        {
            if (totals.Extents > 0) return Refuse(Number(totals.Extents) + " extents are still in the old format. Run the conversion to its end first.");
            List<LegacyPart> parts = await db.StorageConversion!.ListPartsAsync(token).ConfigureAwait(false);
            if (parts.Count > 0 && parts.Exists(part => old.Exists(part.Location))) return Refuse(Number(parts.Count) + " parts of unfinished uploads are still in the old place. Run the conversion again first.");
            long bytes = 0;
            List<string> unknown = new List<string>();
            foreach (string[] batch in old.ListExtents().Chunk(1000))
            {
                HashSet<string> known = await db.StorageConversion.FindKnownAsync(batch.Select(LegacyDiskReader.ExtentIdOf).ToList(), token).ConfigureAwait(false);
                foreach (string location in batch)
                {
                    bytes += new FileInfo(Path.Combine(old.Root, location.Replace('/', Path.DirectorySeparatorChar))).Length;
                    if (!known.Contains(LegacyDiskReader.ExtentIdOf(location))) unknown.Add(location);
                }
            }
            if (bytes == 0)
            {
                _Output.WriteLine("There are no old files in " + old.Root + ".");
                old.DeleteAll(token);
                return 0;
            }
            _Output.WriteLine("This deletes " + Size(bytes) + " of old files in " + old.Root + ".");
            _Output.WriteLine("All " + Number(totals.Converted) + " extents in the database are on storage nodes.");
            if (unknown.Count > 0)
                _Output.WriteLine("Objects deleted since then, or that the database never knew, have " + Number(unknown.Count) + " of these files. They are not on storage nodes: see " + WriteList(old, "convert-unreferenced.csv", "location", unknown.Select(Csv)));
            _Output.WriteLine("After this, the previous version of PepperX can no longer read this data.");
            if (!Confirm("Type delete to continue: ", "delete")) return Refuse("The old files were kept.");
            old.DeleteAll(token);
            _Output.WriteLine("Deleted.");
            return 0;
        }
    }
}

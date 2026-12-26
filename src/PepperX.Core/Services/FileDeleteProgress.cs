namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Text.Json.Nodes;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;

    /// <summary>
    /// Where a <see cref="JobKinds.FileDelete"/> job is: what it was asked to delete and what it left, from the job's payload, and
    /// its place in them, from the cursor. Any controller can go on from the two.
    /// </summary>
    internal sealed class FileDeleteProgress
    {
        #region Internal-Members

        /// <summary>
        /// Most failures kept; more are counted only.
        /// </summary>
        internal const int MaxFailures = 100;

        /// <summary>
        /// What to delete: path, object ID, and whether it is a folder.
        /// </summary>
        internal List<FsEntry> Entries { get; } = new List<FsEntry>();

        /// <summary>
        /// Share mode header of the request, or null.
        /// </summary>
        internal string? ShareClient { get; }

        /// <summary>
        /// Position in <see cref="Entries"/>.
        /// </summary>
        internal int Index { get; set; } = 0;

        /// <summary>
        /// Folders being gone through, innermost last. After a takeover only the innermost is known; its parents are added on the
        /// way up.
        /// </summary>
        internal List<FileDeleteFrame> Folders { get; } = new List<FileDeleteFrame>();

        /// <summary>
        /// Names deleted in this step.
        /// </summary>
        internal long Deleted { get; set; } = 0;

        /// <summary>
        /// Names dealt with in this step.
        /// </summary>
        internal long Handled { get; set; } = 0;

        #endregion

        #region Private-Members

        private readonly JsonObject _Payload;
        private bool _PayloadChanged = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Read a job's place.
        /// </summary>
        /// <param name="job">Job.</param>
        /// <param name="cursor">Cursor, or null at the start.</param>
        internal FileDeleteProgress(Job job, byte[]? cursor)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));
            _Payload = job.Payload?.DeepClone() as JsonObject ?? new JsonObject();
            ShareClient = (string?)_Payload["ShareClient"];
            foreach (JsonNode? node in _Payload["Entries"] as JsonArray ?? new JsonArray())
            {
                Entries.Add(new FsEntry
                {
                    Path = PathOf(node!),
                    ObjectId = (long?)node!["ObjectId"] ?? 0,
                    Kind = (bool?)node["Folder"] == true ? FsEntryKindEnum.Directory : FsEntryKindEnum.File
                });
            }
            if (cursor == null) return;
            JsonNode place = JsonNode.Parse(cursor)!;
            Index = (int)place["Index"]!;
            string? folder = (string?)place["Folder"];
            if (folder == null) return;
            string? after = (string?)place["After"];
            Folders.Add(new FileDeleteFrame(RedisKeyCodec.FromBase64(folder), after == null ? null : RedisKeyCodec.FromBase64(after), (bool?)place["Again"] == true));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The payload of a new job.
        /// </summary>
        /// <param name="entries">What to delete.</param>
        /// <param name="shareClient">Share mode header of the request, or null.</param>
        /// <param name="failures">Entries of the request that cannot be deleted.</param>
        /// <returns>Payload.</returns>
        internal static JsonObject PayloadFor(IEnumerable<FsEntry> entries, string? shareClient, IReadOnlyList<FileDeleteFailure> failures)
        {
            JsonArray list = new JsonArray();
            foreach (FsEntry entry in entries)
            {
                JsonObject item = NamedAs(entry.Path);
                item["ObjectId"] = entry.ObjectId;
                item["Folder"] = entry.Kind == FsEntryKindEnum.Directory;
                list.Add(item);
            }
            JsonObject payload = new JsonObject { ["Entries"] = list };
            if (!String.IsNullOrEmpty(shareClient)) payload["ShareClient"] = shareClient;
            foreach (FileDeleteFailure failure in failures) Add(payload, failure.PathBase64 != null ? RedisKeyCodec.FromBase64(failure.PathBase64) : failure.Path, failure.Error, failure.Message);
            return payload;
        }

        /// <summary>
        /// What a job left, from its payload.
        /// </summary>
        /// <param name="payload">Payload.</param>
        /// <param name="failed">How many.</param>
        /// <returns>The first of them.</returns>
        internal static List<FileDeleteFailure> FailuresOf(JsonObject? payload, out long failed)
        {
            failed = (long?)payload?["Failed"] ?? 0;
            List<FileDeleteFailure> failures = new List<FileDeleteFailure>();
            foreach (JsonNode? node in payload?["Failures"] as JsonArray ?? new JsonArray())
            {
                failures.Add(Failure(PathOf(node!), Enum.Parse<ApiErrorEnum>((string)node!["Error"]!), (string?)node["Message"] ?? String.Empty));
            }
            return failures;
        }

        /// <summary>
        /// A failure.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="error">Error.</param>
        /// <param name="message">Message.</param>
        /// <returns>Failure.</returns>
        internal static FileDeleteFailure Failure(string path, ApiErrorEnum error, string message)
        {
            bool text = RedisKeyCodec.IsText(path);
            return new FileDeleteFailure { Path = text ? path : RedisKeyCodec.Display(path), PathBase64 = text ? null : RedisKeyCodec.ToBase64(path), Error = error, Message = message };
        }

        /// <summary>
        /// Record a name that stays.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="error">Why.</param>
        internal void Fail(string path, PepperXException error)
        {
            Add(_Payload, path, error.ErrorType, error.Message);
            _PayloadChanged = true;
        }

        /// <summary>
        /// Whether something in a folder was left. The walk leaves a folder only after everything in it, so the last failure is
        /// in the folder if any was.
        /// </summary>
        /// <param name="folder">Folder path.</param>
        /// <returns>True if so.</returns>
        internal bool LeftSomethingIn(string folder)
        {
            string? last = (string?)_Payload["LastFailed"];
            return last != null && RedisKeyCodec.FromBase64(last).StartsWith(folder + "/", StringComparison.Ordinal);
        }

        /// <summary>
        /// End a step: its cursor, and the payload when something was left.
        /// </summary>
        /// <returns>Step result.</returns>
        internal JobStepResult Save()
        {
            JobStepResult result;
            if (Index >= Entries.Count)
            {
                result = JobStepResult.Done(Deleted);
            }
            else
            {
                JsonObject place = new JsonObject { ["Index"] = Index };
                if (Folders.Count > 0)
                {
                    FileDeleteFrame folder = Folders[Folders.Count - 1];
                    place["Folder"] = RedisKeyCodec.ToBase64(folder.Path);
                    if (folder.After != null) place["After"] = RedisKeyCodec.ToBase64(folder.After);
                    if (folder.Again) place["Again"] = true;
                }
                result = JobStepResult.More(Encoding.UTF8.GetBytes(place.ToJsonString()), Deleted);
            }
            if (_PayloadChanged) result.Payload = _Payload.DeepClone() as JsonObject;
            Deleted = 0;
            Handled = 0;
            _PayloadChanged = false;
            return result;
        }

        #endregion

        #region Private-Methods

        private static void Add(JsonObject payload, string path, ApiErrorEnum error, string message)
        {
            payload["Failed"] = ((long?)payload["Failed"] ?? 0) + 1;
            payload["LastFailed"] = RedisKeyCodec.ToBase64(path);
            JsonArray? failures = payload["Failures"] as JsonArray;
            if (failures == null)
            {
                failures = new JsonArray();
                payload["Failures"] = failures;
            }
            if (failures.Count >= MaxFailures) return;
            JsonObject item = NamedAs(path);
            item["Error"] = error.ToString();
            item["Message"] = message;
            failures.Add(item);
        }

        private static JsonObject NamedAs(string path)
        {
            return RedisKeyCodec.IsText(path) ? new JsonObject { ["Path"] = path } : new JsonObject { ["PathBase64"] = RedisKeyCodec.ToBase64(path) };
        }

        private static string PathOf(JsonNode node)
        {
            string? path = (string?)node["Path"];
            return path ?? RedisKeyCodec.FromBase64((string)node["PathBase64"]!);
        }

        #endregion
    }
}

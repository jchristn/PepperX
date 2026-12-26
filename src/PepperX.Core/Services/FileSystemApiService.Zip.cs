namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// Files and folders as one zip archive (FP28), written while they are read: no temporary file, and no more memory than a page of
    /// names, one buffer, and the archive's directory.
    /// </summary>
    public sealed partial class FileSystemApiService
    {
        #region Public-Members

        /// <summary>
        /// Name of the text file in an archive that lists what was left out and why.
        /// </summary>
        public const string ZipNoteName = "NOT INCLUDED.txt";

        /// <summary>
        /// Reads the files of an archive; null where no archive can be asked for.
        /// </summary>
        public ObjectReadService? Reads { get; set; } = null;

        #endregion

        #region Private-Members

        private const int _ZipNoteLines = 1000;
        private const int _ZipFile = 0x81A4;      // -rw-r--r--
        private const int _ZipFolder = 0x41ED;    // drwxr-xr-x
        private const int _ZipLink = 0xA1FF;      // lrwxrwxrwx
        private const int _ZipExecutable = 0x49;  // --x--x--x

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find what an archive is to hold, before its first byte is sent.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="request">Files and folders.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="shareClient">Share mode header of the request (F12).</param>
        /// <returns>The archive, for <see cref="WriteZipAsync"/>.</returns>
        /// <exception cref="ArgumentException">An entry is malformed.</exception>
        /// <exception cref="FileSystemException">An entry is not there, or is not of the kind the caller expects.</exception>
        public async Task<FileZipArchive> PrepareZipAsync(string containerName, FileZipRequest request, CancellationToken token = default, string? shareClient = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (Reads == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "This controller writes no archives.");
            if (!String.IsNullOrEmpty(ShareModeScope.ClientOf(shareClient))) RequireClientId(shareClient!);
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            List<FileDeleteFailure> missing = new List<FileDeleteFailure>();
            List<FsEntry> entries = await EntriesOfRequestAsync(container, request.Entries, true, missing, token).ConfigureAwait(false);
            if (missing.Count > 0)
            {
                bool gone = missing[0].Error == ApiErrorEnum.NotFound || missing[0].Error == ApiErrorEnum.StaleObject;
                throw new FileSystemException(missing[0].Error, gone ? 404 : 409, missing[0].Message, Context("Path", missing[0].Path));
            }
            string name = entries.Count == 1 && entries[0].Path.Length > 0 ? ZipName(entries[0].Name, true) : container.Name;
            return new FileZipArchive(container, entries, name + ".zip", shareClient);
        }

        /// <summary>
        /// Write an archive. Files are read as they were last saved, each at the moment its turn comes; what is deleted before that is
        /// left out. Links stay links when they point inside the archive. What cannot be in an archive, or read, is listed in a text
        /// file at its end (<see cref="ZipNoteName"/>).
        /// </summary>
        /// <param name="archive">Archive from <see cref="PrepareZipAsync"/>.</param>
        /// <param name="output">Where it goes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task. When it fails, what was written is not an archive, and no reader takes it for one.</returns>
        public async Task WriteZipAsync(FileZipArchive archive, Stream output, CancellationToken token = default)
        {
            if (archive == null) throw new ArgumentNullException(nameof(archive));
            if (output == null) throw new ArgumentNullException(nameof(output));
            ZipStreamWriter zip = new ZipStreamWriter(output);
            FileZipNotes notes = new FileZipNotes(_ZipNoteLines);
            HashSet<string> top = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (ShareModeScope share = ShareModeScope.Begin(archive.ShareClient))
            {
                foreach (FsEntry entry in archive.Entries)
                {
                    if (entry.Path.Length == 0) await WriteFolderAsync(zip, archive.Container, String.Empty, String.Empty, top, notes, token).ConfigureAwait(false);
                    else await WriteEntryAsync(zip, archive.Container, entry, FreeName(top, ZipName(entry.Name, true)), notes, token).ConfigureAwait(false);
                }
            }
            if (notes.Count > 0) await zip.WriteAsync(FreeName(top, ZipNoteName), _ZipFile, DateTime.UtcNow, notes.ToBytes(), token).ConfigureAwait(false);
            await zip.FinishAsync(token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        // Depth first, a page of names at a time. "top" collects the names used at the top of the archive.
        private async Task WriteFolderAsync(ZipStreamWriter zip, Container container, string path, string archivePath, HashSet<string>? top, FileZipNotes notes, CancellationToken token)
        {
            Stack<(string Path, string ArchivePath, string? After)> open = new Stack<(string Path, string ArchivePath, string? After)>();
            open.Push((path, archivePath, null));
            while (open.Count > 0)
            {
                (string Path, string ArchivePath, string? After) folder = open.Pop();
                List<FsEntry> names = await Names.ReadNamesAsync(container.Id, folder.Path, folder.After, null, 0, _DirectoryPage, token).ConfigureAwait(false);
                bool more = names.Count == _DirectoryPage;
                for (int i = 0; i < names.Count; i++)
                {
                    FsEntry entry = names[i];
                    string name = await ZipNameInAsync(container, folder.Path, entry, folder.ArchivePath.Length == 0, token).ConfigureAwait(false);
                    if (top != null && folder.ArchivePath.Length == 0) name = FreeName(top, name);
                    string full = folder.ArchivePath + name;
                    if (entry.Kind != FsEntryKindEnum.Directory)
                    {
                        await WriteEntryAsync(zip, container, entry, full, notes, token).ConfigureAwait(false);
                        continue;
                    }
                    await WriteFolderEntryAsync(zip, container, entry, full, token).ConfigureAwait(false);
                    if (i + 1 < names.Count || more) open.Push((folder.Path, folder.ArchivePath, entry.Name));
                    open.Push((entry.Path, full + "/", null));
                    more = false;
                    break;
                }
                if (more) open.Push((folder.Path, folder.ArchivePath, names[names.Count - 1].Name));
            }
        }

        private async Task WriteEntryAsync(ZipStreamWriter zip, Container container, FsEntry entry, string name, FileZipNotes notes, CancellationToken token)
        {
            switch (entry.Kind)
            {
                case FsEntryKindEnum.Directory:
                    await WriteFolderEntryAsync(zip, container, entry, name, token).ConfigureAwait(false);
                    await WriteFolderAsync(zip, container, entry.Path, name + "/", null, notes, token).ConfigureAwait(false);
                    return;
                case FsEntryKindEnum.Symlink:
                    await WriteLinkAsync(zip, container, entry, name, notes, token).ConfigureAwait(false);
                    return;
                case FsEntryKindEnum.Structured:
                    notes.Add(entry.Path, "a structured value, which has no file content");
                    return;
                case FsEntryKindEnum.File:
                    await WriteFileAsync(zip, container, entry, name, notes, token).ConfigureAwait(false);
                    return;
                default:
                    notes.Add(entry.Path, "a FIFO, device, or socket, which has no content");
                    return;
            }
        }

        private async Task WriteFolderEntryAsync(ZipStreamWriter zip, Container container, FsEntry entry, string name, CancellationToken token)
        {
            FileObject folder = await ObjectOfAsync(container, entry, token).ConfigureAwait(false);
            await zip.WriteAsync(name + "/", _ZipFolder, folder.FileAttributes?.ModifiedUtc ?? DateTime.UtcNow, ReadOnlyMemory<byte>.Empty, token).ConfigureAwait(false);
        }

        private async Task WriteFileAsync(ZipStreamWriter zip, Container container, FsEntry entry, string name, FileZipNotes notes, CancellationToken token)
        {
            ObjectReadHandle? file;
            try
            {
                file = await Reads!.ReadAsync(container.Name, entry.Path, null, null, token).ConfigureAwait(false);
            }
            catch (PepperXException ex) when (IsAboutTheName(ex))
            {
                notes.Add(entry.Path, ex.Message);
                return;
            }
            // Deleted since its folder was listed.
            if (file == null) return;
            await using (file.ConfigureAwait(false))
            {
                Models.FileAttributes? attributes = Models.FileAttributes.From(file.Extent);
                DateTime modified = attributes?.ModifiedUtc ?? file.Extent.CreatedUtc;
                int mode = _ZipFile;
                if (_ModePattern.IsMatch(attributes?.Mode ?? String.Empty)) mode |= Convert.ToInt32(attributes!.Mode, 8) & _ZipExecutable;
                if (file.Extent.SizeBytes == 0) await zip.WriteAsync(name, mode, modified, ReadOnlyMemory<byte>.Empty, token).ConfigureAwait(false);
                else await zip.WriteAsync(name, mode, modified, file.Payload, file.Extent.SizeBytes, token).ConfigureAwait(false);
            }
        }

        private async Task WriteLinkAsync(ZipStreamWriter zip, Container container, FsEntry entry, string name, FileZipNotes notes, CancellationToken token)
        {
            string target;
            FileObject link;
            try
            {
                target = await SymlinkTargetAsync(entry, token).ConfigureAwait(false);
                link = await ObjectOfAsync(container, entry, token).ConfigureAwait(false);
            }
            catch (ObjectNotFoundException)
            {
                return;
            }
            if (!StaysInside(name, target))
            {
                notes.Add(entry.Path, "a link to '" + Display(target) + "', which is outside this archive");
                return;
            }
            await zip.WriteAsync(name, _ZipLink, link.FileAttributes?.ModifiedUtc ?? DateTime.UtcNow, Encoding.UTF8.GetBytes(target), token).ConfigureAwait(false);
        }

        // Whether a link still points into the folder an archive is unpacked in: a relative path whose '..' parts come first and are no
        // more than the folders the link is in. A '..' after a name could go through another link and leave.
        internal static bool StaysInside(string name, string target)
        {
            if (target.Length == 0 || target[0] == '/' || !RedisKeyCodec.IsText(target)) return false;
            foreach (char c in target)
            {
                if (c == '\\' || c == ':' || Char.IsControl(c)) return false;
            }
            int depth = name.Split('/').Length - 1;
            bool named = false;
            foreach (string part in target.Split('/'))
            {
                if (part.Length == 0 || part == ".") continue;
                if (part != "..")
                {
                    named = true;
                    continue;
                }
                if (named || depth-- == 0) return false;
            }
            return true;
        }

        // The name of an entry in its folder of the archive. A name that has to be written otherwise can become that of another file
        // there; its object ID then tells the two apart.
        private async Task<string> ZipNameInAsync(Container container, string folder, FsEntry entry, bool first, CancellationToken token)
        {
            string name = ZipName(entry.Name, first);
            if (String.Equals(name, entry.Name, StringComparison.Ordinal)) return name;
            if (await LookupAsync(container, Join(folder, name), token).ConfigureAwait(false) == null) return name;
            return name + "~" + entry.ObjectId.ToString(CultureInfo.InvariantCulture);
        }

        // A name that every system can unpack: bytes that are not UTF-8, control characters, and '\' as %XX, and at the top of the
        // archive also the ':' of what Windows takes for a drive. Names cannot be '.' or '..' or hold '/' (F20).
        internal static string ZipName(string name, bool first)
        {
            StringBuilder safe = new StringBuilder(name.Length);
            ReadOnlySpan<byte> bytes = RedisKeyCodec.Encode(name);
            int at = 0;
            while (at < bytes.Length)
            {
                bool valid = Rune.DecodeFromUtf8(bytes.Slice(at), out Rune rune, out int used) == System.Buffers.OperationStatus.Done;
                if (valid && !Rune.IsControl(rune) && rune.Value != '\\' && !(first && at == 1 && rune.Value == ':'))
                {
                    safe.Append(rune.ToString());
                }
                else
                {
                    foreach (byte b in bytes.Slice(at, used)) safe.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
                }
                at += used;
            }
            return safe.ToString();
        }

        // A name nothing else at the top of the archive has, in any case: entries of several folders may have the same.
        private static string FreeName(HashSet<string> used, string name)
        {
            if (used.Add(name)) return name;
            int dot = name.LastIndexOf('.');
            if (dot <= 0) dot = name.Length;
            for (int i = 2; ; i++)
            {
                string other = name.Substring(0, dot) + " (" + i.ToString(CultureInfo.InvariantCulture) + ")" + name.Substring(dot);
                if (used.Add(other)) return other;
            }
        }

        #endregion
    }
}

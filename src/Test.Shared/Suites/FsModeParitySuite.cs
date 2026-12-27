namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenNFS.Client;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// The same file operations against a Durable and a Memory controller, answer by answer (archive/FILE_PROTOCOLS_PLAN.md FP19.4): a chosen
    /// script for the rules that are easy to get wrong, and random mixes over every protocol. After each step the answers must be equal,
    /// and every few steps the whole tree and the list of keys.
    /// </summary>
    public static class FsModeParitySuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsModeParity";

        #endregion

        #region Private-Members

        private const int _Steps = 250;
        private const int _TreeEvery = 10;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("Script", "The rules for folders, links, open files, and refusals answer the same in both modes", null, ScriptAsync),
                Case("ScriptInsensitive", "The same in a container whose names do not differ by case", "\"NameCase\":\"Insensitive\"", ScriptAsync)
            };
            foreach (int seed in new int[] { 1, 2, 3, 14, 19, 24, 50 })
                cases.Add(Case("Mix" + seed, "A random mix over every protocol answers the same in both modes (seed " + seed + ")", null, (a, b, ct) => MixAsync(a, b, seed, ct)));
            cases.Add(Case("MixInsensitive", "A random mix in a container whose names do not differ by case", "\"NameCase\":\"Insensitive\"", (a, b, ct) => MixAsync(a, b, 4, ct)));
            cases.Add(Case("MixVersioned", "A random mix in a versioned container", "\"Versioning\":\"Enabled\"", (a, b, ct) => MixAsync(a, b, 5, ct)));
            return new TestSuiteDescriptor(SuiteId, "File operations answer the same in Durable and Memory mode (FP19.4)", cases);
        }

        #endregion

        #region Private-Methods

        private static async Task ScriptAsync(ModeRig durable, ModeRig memory, CancellationToken ct)
        {
            List<(string What, Func<ModeRig, Task<string>> Step)> steps = new List<(string What, Func<ModeRig, Task<string>> Step)>();
            void Do(string what, Func<ModeRig, Task<string>> step) => steps.Add((what, step));

            // Folders that exist only through their files.
            Do("REST write a/b/c", r => r.PutAsync("a/b/c", Bytes("c"), ct));
            Do("resolve a/b", r => r.FsAsync(HttpMethod.Get, "/resolve?path=a/b", null, ct));
            Do("NFS list a", r => ModeRig.NfsAsync(r.Nfs.ListAsync("a", ct)));
            Do("NFS remove a/b/c", r => ModeRig.NfsAsync(r.Nfs.RemoveAsync("a/b/c", ct)));
            Do("NFS attributes a/b", r => ModeRig.NfsAsync(r.Nfs.GetAttributesAsync("a/b", ct)));
            Do("NFS rmdir a", r => ModeRig.NfsAsync(r.Nfs.RemoveDirectoryAsync("a", ct)));
            Do("NFS rmdir a/b", r => ModeRig.NfsAsync(r.Nfs.RemoveDirectoryAsync("a/b", ct)));
            Do("NFS rmdir a again", r => ModeRig.NfsAsync(r.Nfs.RemoveDirectoryAsync("a", ct)));
            Do("REST write s/t", r => r.PutAsync("s/t", Bytes("t"), ct));
            Do("SMB delete s/t", r => ModeRig.SmbAsync(async () => { await r.Smb.Share.Files.DeleteAsync("s\\t", ct).ConfigureAwait(false); return "deleted"; }));
            Do("resolve s", r => r.FsAsync(HttpMethod.Get, "/resolve?path=s", null, ct));
            Do("REST write o/p/q", r => r.PutAsync("o/p/q", Bytes("q"), ct));
            Do("REST delete o/p/q", r => r.DeleteAsync("o/p/q", ct));
            Do("resolve o", r => r.FsAsync(HttpMethod.Get, "/resolve?path=o", null, ct));
            Do("DEL of the last key of a folder", async r => await r.PutAsync("w/x", Bytes("x"), ct).ConfigureAwait(false) + await r.CommandAsync("w/x", "DEL", ct).ConfigureAwait(false));
            Do("resolve w", r => r.FsAsync(HttpMethod.Get, "/resolve?path=w", null, ct));
            Do("chmod of an implicit folder", async r =>
            {
                await r.PutAsync("m/n", Bytes("n"), ct).ConfigureAwait(false);
                FsApiReply found = await r.Files.GetAsync("/resolve?path=m", ct).ConfigureAwait(false);
                return await r.FsAsync(HttpMethod.Patch, "/objects/" + found.Json.GetProperty("Object").GetProperty("ObjectId").GetInt64(), "{\"FileAttributes\":{\"Mode\":\"0700\"}}", ct).ConfigureAwait(false);
            });
            Do("REST delete m/n", r => r.DeleteAsync("m/n", ct));
            Do("resolve m", r => r.FsAsync(HttpMethod.Get, "/resolve?path=m", null, ct));
            Do("REST delete m/", r => r.DeleteAsync("m/", ct));
            Do("resolve m again", r => r.FsAsync(HttpMethod.Get, "/resolve?path=m", null, ct));

            // Names that clash.
            Do("REST write file", r => r.PutAsync("file", Bytes("f"), ct));
            Do("REST write file/under", r => r.PutAsync("file/under", Bytes("f"), ct));
            Do("NFS create file/under", r => ModeRig.NfsAsync(r.Nfs.CreateFileAsync("file/under", ct)));
            Do("REST write dir/x", r => r.PutAsync("dir/x", Bytes("x"), ct));
            Do("REST write dir", r => r.PutAsync("dir", Bytes("x"), ct));
            Do("RENAME file dir", r => r.CommandAsync("file", "RENAME", ct, "dir"));
            Do("NFS rename file over dir", r => ModeRig.NfsAsync(r.Nfs.RenameAsync("file", "dir", ct)));
            Do("NFS rename dir into itself", r => ModeRig.NfsAsync(r.Nfs.RenameAsync("dir", "dir/in", ct)));
            Do("REST write FILE", r => r.PutAsync("FILE", Bytes("F"), ct));
            Do("RENAME file File", r => r.CommandAsync("file", "RENAME", ct, "File"));

            // Links.
            Do("REST write l1", r => r.PutAsync("l1", Bytes("one"), ct));
            Do("NFS link l1 l2", r => ModeRig.NfsAsync(r.Nfs.LinkAsync("l1", "l2", ct)));
            Do("NFS link l1 to a taken name", r => ModeRig.NfsAsync(r.Nfs.LinkAsync("l1", "l2", ct)));
            Do("REST overwrite l2", r => r.PutAsync("l2", Bytes("two!"), ct));
            Do("NFS read l1", r => ModeRig.NfsAsync(r.Nfs.ReadAllAsync("l1", ct)));
            Do("NFS rename l1 over l2", r => ModeRig.NfsAsync(r.Nfs.RenameAsync("l1", "l2", ct)));
            Do("APPEND l1", r => r.CommandAsync("l1", "APPEND", ct, "+"));
            Do("chmod l1", async r =>
            {
                FsApiReply found = await r.Files.GetAsync("/resolve?path=l1", ct).ConfigureAwait(false);
                return await r.FsAsync(HttpMethod.Patch, "/objects/" + found.Json.GetProperty("Object").GetProperty("ObjectId").GetInt64(), "{\"FileAttributes\":{\"Mode\":\"0600\"}}", ct).ConfigureAwait(false);
            });
            Do("RENAME l1 dir, a folder", r => r.CommandAsync("l1", "RENAME", ct, "dir"));
            Do("REST write in/a", r => r.PutAsync("in/a", Bytes("inner"), ct));
            Do("REST write in/b", r => r.PutAsync("in/b", Bytes("other"), ct));
            Do("RENAME in/a in, a folder that holds another name", r => r.CommandAsync("in/a", "RENAME", ct, "in"));
            Do("DEL in/b", r => r.CommandAsync("in/b", "DEL", ct));
            Do("RENAME in/a in, the folder's only name", r => r.CommandAsync("in/a", "RENAME", ct, "in"));
            Do("RENAME file file/under, a name below itself", async r => await r.PutAsync("file", Bytes("f"), ct).ConfigureAwait(false) + await r.CommandAsync("file", "RENAME", ct, "file/under").ConfigureAwait(false));
            Do("DEL file/under", r => r.CommandAsync("file/under", "DEL", ct));
            Do("DEL file", r => r.CommandAsync("file", "DEL", ct));
            Do("DEL in/a", r => r.CommandAsync("in/a", "DEL", ct));
            Do("RENAME l1 l3", r => r.CommandAsync("l1", "RENAME", ct, "l3"));
            Do("RENAME l3 l2, two names of one file", r => r.CommandAsync("l3", "RENAME", ct, "l2"));
            Do("NFS attributes l2", r => ModeRig.NfsAsync(r.Nfs.GetAttributesAsync("l2", ct)));
            Do("NFS link l2 l4", r => ModeRig.NfsAsync(r.Nfs.LinkAsync("l2", "l4", ct)));
            Do("SMB rename l4 l2, two names of one file", r => ModeRig.SmbAsync(async () => { await r.Smb.Share.Files.RenameAsync("l4", "l2", true, ct).ConfigureAwait(false); return "renamed"; }));
            Do("RENAME a linked name into a new folder", async r =>
                await ModeRig.NfsAsync(r.Nfs.LinkAsync("l2", "l5", ct)).ConfigureAwait(false) + await r.CommandAsync("l5", "RENAME", ct, "links/l5").ConfigureAwait(false)
                + await r.CommandAsync("links/l5", "RENAME", ct, "l5").ConfigureAwait(false) + await r.CommandAsync("l5", "DEL", ct).ConfigureAwait(false));
            Do("the path of a file with two names", async r =>
            {
                string answers = String.Empty;
                await r.PutAsync("old", Bytes("linked"), ct).ConfigureAwait(false);
                await ModeRig.NfsAsync(r.Nfs.LinkAsync("old", "new1", ct)).ConfigureAwait(false);
                await ModeRig.NfsAsync(r.Nfs.LinkAsync("old", "new2", ct)).ConfigureAwait(false);
                long file = (await r.Files.GetAsync("/resolve?path=new1", ct).ConfigureAwait(false)).Json.GetProperty("Object").GetProperty("ObjectId").GetInt64();
                answers += await r.FsAsync(HttpMethod.Get, "/objects/" + file, null, ct).ConfigureAwait(false);
                await r.PutAsync("new2", Bytes("written by its last name"), ct).ConfigureAwait(false);
                return answers + await r.FsAsync(HttpMethod.Get, "/objects/" + file, null, ct).ConfigureAwait(false);
            });
            Do("SMB rename of the second name", r => ModeRig.SmbAsync(async () => { await r.Smb.Share.Files.RenameAsync("new1", "new3", cancellationToken: ct).ConfigureAwait(false); return "renamed"; }));
            Do("SMB delete of the third name", async r =>
            {
                string deleted = await ModeRig.SmbAsync(async () => { await r.Smb.Share.Files.DeleteAsync("new2", ct).ConfigureAwait(false); return "deleted"; }).ConfigureAwait(false);
                foreach ((string name, int status) in new (string, int)[] { ("old", 200), ("new1", 404), ("new2", 404), ("new3", 200) })
                    Check.Equal(status, (await r.Files.GetAsync("/resolve?path=" + name, ct).ConfigureAwait(false)).Status, r.Mode + ": " + name + " after a rename and a delete of other names of its file");
                return deleted;
            });
            Do("NFS symlink", r => ModeRig.NfsAsync(r.Nfs.SymlinkAsync("sym", "l2", ct)));
            Do("REST write through the symlink's key", r => r.PutAsync("sym", Bytes("plain"), ct));
            Do("NFS attributes sym", r => ModeRig.NfsAsync(r.Nfs.GetAttributesAsync("sym", ct)));

            // A file an SMB client has open when an object client deletes it: refused while the open does not share deletes (FP6.8).
            Do("REST write open", r => r.PutAsync("open", Bytes("still here"), ct));
            foreach (uint share in new uint[] { SmbTestClient.ShareNone, SmbTestClient.ShareAll })
            {
                Do("delete open while SMB reads it, sharing " + share, r => ModeRig.SmbAsync(async () =>
                {
                    OpenCifsClientOpenHandle held = await r.Smb.OpenAsync("open", SmbTestClient.ReadOnly, share, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                    string answer = await r.DeleteAsync("open", ct).ConfigureAwait(false);
                    // The refusal names the client, which differs between the two rigs.
                    if (answer.Contains("ShareModeConflict", StringComparison.Ordinal)) answer = "ShareModeConflict";
                    string read = Encoding.ASCII.GetString((await r.Smb.Connection.ReadAsync(held, 10, 0, 0, ct).ConfigureAwait(false)));
                    await r.Smb.Connection.CloseAsync(held, false, ct).ConfigureAwait(false);
                    return answer + " then " + read;
                }));
            }
            Do("read open after both", r => r.FsAsync(HttpMethod.Get, "/resolve?path=open", null, ct));
            Do("NFSv4 read of a file deleted while open", r => HeldOverNfsAsync(r, ct));

            // Ranges written over each other, with holes, by a file client and by commands: every answer is also checked against a copy.
            Do("ranges of a file", r => RangesAsync(r, ct));

            // Values that are not files, and expiry.
            Do("HSET h", r => r.CommandAsync("h", "HSET", ct, "a", "1"));
            Do("resolve h", r => r.FsAsync(HttpMethod.Get, "/resolve?path=h", null, ct));
            Do("NFS read h", r => ModeRig.NfsAsync(r.Nfs.ReadAllAsync("h", ct)));
            Do("NFS write h", r => ModeRig.NfsAsync(r.Nfs.WriteAsync("h", 0, Bytes("x"), OpenNfsWriteStability.FileSync, ct)));
            Do("status of e/f once it has expired, by path, in its folder, and by object", async r =>
            {
                await r.CommandAsync("e/f", "SET", ct, "v", "PX", "1500").ConfigureAwait(false);
                FsApiReply found = await r.Files.GetAsync("/resolve?path=e/f", ct).ConfigureAwait(false);
                long file = found.Expect(200, "resolve e/f").Json.GetProperty("Object").GetProperty("ObjectId").GetInt64();
                await Task.Delay(1800, ct).ConfigureAwait(false);
                string answers = (await r.Files.GetAsync("/resolve?path=e/f", ct).ConfigureAwait(false)).Status + " " + (await r.Files.GetAsync("/objects/" + file, ct).ConfigureAwait(false)).Status;
                // The folder that held nothing else goes when the sweep removes the row, which Memory mode does at the read.
                DateTime until = DateTime.UtcNow.AddSeconds(30);
                while ((await r.Files.GetAsync("/resolve?path=e", ct).ConfigureAwait(false)).Status != 404 && DateTime.UtcNow < until) await Task.Delay(200, ct).ConfigureAwait(false);
                return answers + " " + (await r.Files.GetAsync("/resolve?path=e", ct).ConfigureAwait(false)).Status;
            });
            Do("HSET over", r => r.CommandAsync("over", "HSET", ct, "a", "1"));
            Do("PUT over a hash", r => r.PutAsync("over", Bytes("text"), ct));
            Do("NFS read over", r => ModeRig.NfsAsync(r.Nfs.ReadAllAsync("over", ct)));
            Do("NFS link over", r => ModeRig.NfsAsync(r.Nfs.LinkAsync("over", "over2", ct)));
            Do("NFS symlink s1", r => ModeRig.NfsAsync(r.Nfs.SymlinkAsync("s1", "l2", ct)));
            Do("RENAME a symlink", r => r.CommandAsync("s1", "RENAME", ct, "s2"));
            Do("RENAME over a symlink", async r => await r.PutAsync("plain", Bytes("plain"), ct).ConfigureAwait(false) + await r.CommandAsync("plain", "RENAME", ct, "s2").ConfigureAwait(false));
            Do("RENAME a hash over a symlink", async r => await ModeRig.NfsAsync(r.Nfs.SymlinkAsync("s3", "l2", ct)).ConfigureAwait(false) + await r.CommandAsync("h", "RENAME", ct, "s3").ConfigureAwait(false));
            Do("RENAME into a new folder", async r => await r.PutAsync("mv", Bytes("mv"), ct).ConfigureAwait(false) + await r.CommandAsync("mv", "RENAME", ct, "n1/n2/mv").ConfigureAwait(false));
            Do("RENAME out of it", r => r.CommandAsync("n1/n2/mv", "RENAME", ct, "mv2"));
            Do("NFS create e2/f in a missing folder", r => ModeRig.NfsAsync(r.Nfs.CreateFileAsync("e2/f", ct)));
            Do("a name too long", r => ModeRig.NfsAsync(r.Nfs.CreateFileAsync(new string('n', 256), ct)));
            Do("a name of dots", r => r.PutAsync("x/../y", Bytes("x"), ct));

            // Every difference is reported, not only the first.
            List<string> differences = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach ((string what, Func<ModeRig, Task<string>> step) in steps)
            {
                try
                {
                    await SameAsync(what, durable, memory, step).ConfigureAwait(false);
                    await SameTreeAsync(what, new List<string>(), durable, memory, ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException ex)
                {
                    // A difference in the tree stays until the name changes: each line is told once.
                    string[] lines = ex.Message.Split('\n');
                    List<string> fresh = new List<string>();
                    for (int i = 1; i < lines.Length; i++) if (seen.Add(lines[i])) fresh.Add(lines[i]);
                    if (fresh.Count > 0 || lines.Length == 1) differences.Add(lines[0] + "\n" + String.Join("\n", fresh));
                }
            }
            if (differences.Count > 0) throw new InvalidOperationException(String.Join("\n    ", differences));
        }

        private static async Task<string> RangesAsync(ModeRig r, CancellationToken ct)
        {
            Random random = new Random(7);
            byte[] expected = Array.Empty<byte>();
            for (int i = 0; i < 60; i++)
            {
                bool append = random.Next(4) == 0;
                int size = append ? 1 + random.Next(20) : 1 + random.Next(random.Next(2) == 0 ? 100 : 200000);
                int offset = append ? expected.Length : random.Next(random.Next(2) == 0 ? 5000 : 300000);
                string text = new string((char)('a' + (i % 26)), size);
                byte[] data = Bytes(text);
                string did;
                if (append && i > 0) did = "append " + size + " " + await r.CommandAsync("ranges", "APPEND", ct, text).ConfigureAwait(false);
                else if (i == 0) did = await ModeRig.NfsAsync(r.Nfs.CreateFileAsync("ranges", ct)).ConfigureAwait(false) + await ModeRig.NfsAsync(r.Nfs.WriteAsync("ranges", offset, data, OpenNfsWriteStability.FileSync, ct)).ConfigureAwait(false);
                else did = "write " + offset + "+" + size + " " + await ModeRig.NfsAsync(r.Nfs.WriteAsync("ranges", offset, data, OpenNfsWriteStability.FileSync, ct)).ConfigureAwait(false);
                if (offset + size > expected.Length) Array.Resize(ref expected, offset + size);
                data.CopyTo(expected, offset);
                byte[] found = (await r.Nfs.ReadAllAsync("ranges", ct).ConfigureAwait(false)).Data ?? Array.Empty<byte>();
                int same = expected.AsSpan().CommonPrefixLength(found);
                if (same != expected.Length || found.Length != expected.Length) throw new InvalidOperationException(r.Mode + " differs from the copy at byte " + same + " of " + expected.Length + " (" + found.Length + " read) after step " + i + ": " + did);
            }
            return "the same as the copy";
        }

        private static async Task<string> HeldOverNfsAsync(ModeRig r, CancellationToken ct)
        {
            string put = await r.PutAsync("held", Bytes("held content"), ct).ConfigureAwait(false);
            NfsV40TestClient client = await NfsV40TestClient.StartAsync(r.Nfs.Client, "parity-" + Guid.NewGuid().ToString("N"), r.Files.Container, ct).ConfigureAwait(false);
            byte[] file = (await r.Nfs.HandleAsync("held", ct).ConfigureAwait(false)).Handle!;
            (OpenNfsV40Status status, OpenNfsV40StateId? state) = await client.OpenAsync("held", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false);
            string deleted = await r.DeleteAsync("held", ct).ConfigureAwait(false);
            string read;
            try
            {
                OpenNfsV3ReadResult data = await r.Nfs.Client.Files.ReadV3Async(file, 0, 100, ct).ConfigureAwait(false);
                read = data.Status + " " + Encoding.ASCII.GetString(data.Data.ToArray());
            }
            catch (OpenNfsV3StatusException ex)
            {
                read = ex.Status.ToString();
            }
            OpenNfsV40Status closed = await client.CloseAsync(file, state!, ct).ConfigureAwait(false);
            return put + " open " + status + ", delete " + deleted + ", read " + read + ", close " + closed;
        }

        private static async Task MixAsync(ModeRig durable, ModeRig memory, int seed, CancellationToken ct)
        {
            Random random = new Random(seed);
            List<string> done = new List<string>();
            for (int i = 0; i < _Steps; i++)
            {
                (string what, Func<ModeRig, Task<string>> step) = Next(random, ct);
                done.Add(what);
                await SameAsync("step " + i + " of " + String.Join("; ", done.GetRange(Math.Max(0, done.Count - 12), Math.Min(12, done.Count))), durable, memory, step).ConfigureAwait(false);
                if (i % _TreeEvery == _TreeEvery - 1) await SameTreeAsync("step " + i, done, durable, memory, ct).ConfigureAwait(false);
            }
        }

        // One random operation. It depends on the random source alone, so both controllers get the same.
        private static (string What, Func<ModeRig, Task<string>> Step) Next(Random random, CancellationToken ct)
        {
            string a = Path(random);
            string b = Path(random);
            string folder = Folder(random);
            int size = random.Next(4) == 0 ? random.Next(200000) : random.Next(100);
            int offset = random.Next(3) == 0 ? random.Next(300000) : random.Next(100);
            byte[] data = new byte[size];
            random.NextBytes(data);
            bool flag = random.Next(2) == 0;
            switch (random.Next(24))
            {
                case 0:
                case 1:
                    return ("PUT " + a, r => r.PutAsync(a, data, ct));
                case 2:
                    return ("DELETE " + a, r => r.DeleteAsync(a, ct));
                case 3:
                    return ("NFS create " + a, r => ModeRig.NfsAsync(r.Nfs.CreateFileAsync(a, ct)));
                case 4:
                    return ("NFS mkdir " + folder, r => ModeRig.NfsAsync(r.Nfs.MakeDirectoryAsync(folder, ct)));
                case 5:
                case 6:
                    return ("NFS write " + a + " " + offset + "+" + size, r => ModeRig.NfsAsync(r.Nfs.WriteAsync(a, offset, data, OpenNfsWriteStability.FileSync, ct)));
                case 7:
                    return ("NFS remove " + a, r => ModeRig.NfsAsync(r.Nfs.RemoveAsync(a, ct)));
                case 8:
                    return ("NFS rmdir " + folder, r => ModeRig.NfsAsync(r.Nfs.RemoveDirectoryAsync(folder, ct)));
                case 9:
                    return ("NFS rename " + a + " " + b, r => ModeRig.NfsAsync(r.Nfs.RenameAsync(a, b, ct)));
                case 10:
                    string other = Folder(random);
                    return ("NFS rename " + folder + " " + other, r => ModeRig.NfsAsync(r.Nfs.RenameAsync(folder, other, ct)));
                case 11:
                    return ("NFS link " + a + " " + b, r => ModeRig.NfsAsync(r.Nfs.LinkAsync(a, b, ct)));
                case 12:
                    return ("NFS symlink " + a, r => ModeRig.NfsAsync(r.Nfs.SymlinkAsync(a, b, ct)));
                case 13:
                    return ("NFS list " + folder, r => ModeRig.NfsAsync(r.Nfs.ListAsync(folder, ct)));
                case 14:
                    return ("NFS read " + a, r => ModeRig.NfsAsync(r.Nfs.ReadAllAsync(a, ct)));
                case 15:
                    return ("SMB write " + a, r => ModeRig.SmbAsync(async () => { await r.Smb.Share.Files.WriteAllBytesAsync(SmbTestClient.Native(a), data, ct).ConfigureAwait(false); return "written"; }));
                case 16:
                    return ("SMB delete " + a, r => ModeRig.SmbAsync(async () => { await r.Smb.Share.Files.DeleteAsync(SmbTestClient.Native(a), ct).ConfigureAwait(false); return "deleted"; }));
                case 17:
                    return ("SMB rename " + a + " " + b, r => ModeRig.SmbAsync(async () => { await r.Smb.Share.Files.RenameAsync(SmbTestClient.Native(a), SmbTestClient.Native(b), cancellationToken: ct).ConfigureAwait(false); return "renamed"; }));
                case 18:
                    return ("SMB length " + a + " " + offset, r => ModeRig.SmbAsync(async () => { await r.Smb.Share.Files.SetLengthAsync(SmbTestClient.Native(a), (ulong)offset, ct).ConfigureAwait(false); return "set"; }));
                case 19:
                    return ("RENAME " + a + " " + b, r => r.CommandAsync(a, "RENAME", ct, b));
                case 20:
                    string command = flag ? "APPEND" : "SET";
                    return (command + " " + a, r => r.CommandAsync(a, command, ct, "text" + size));
                case 21:
                    return (flag ? "HSET " + a : "DEL " + a, r => flag ? r.CommandAsync(a, "HSET", ct, "f", "v") : r.CommandAsync(a, "DEL", ct));
                case 22:
                    return ("fs rename " + a + " " + b + " replace " + flag, r => r.FsAsync(HttpMethod.Post, "/rename", JsonSerializer.Serialize(new { SourcePath = a, TargetPath = b, Replace = flag }), ct));
                default:
                    return ("resolve " + a, r => r.FsAsync(HttpMethod.Get, "/resolve?path=" + Uri.EscapeDataString(a), null, ct));
            }
        }

        private static string Path(Random random)
        {
            string name = new string[] { "f1", "f2", "f3", "F1", "x" }[random.Next(5)];
            return random.Next(3) == 0 ? name : Folder(random) + "/" + name;
        }

        private static string Folder(Random random)
        {
            return new string[] { "d1", "d2", "d1/e", "d2/e", "D1", "x" }[random.Next(6)];
        }

        private static async Task SameAsync(string what, ModeRig durable, ModeRig memory, Func<ModeRig, Task<string>> step)
        {
            string first = await step(durable).ConfigureAwait(false);
            string second = await step(memory).ConfigureAwait(false);
            if (!String.Equals(first, second, StringComparison.Ordinal)) throw new InvalidOperationException(what + "\n      Durable: " + first + "\n      Memory:  " + second);
        }

        private static async Task SameTreeAsync(string what, List<string> done, ModeRig durable, ModeRig memory, CancellationToken ct)
        {
            List<string> first = await durable.TreeAsync(ct).ConfigureAwait(false);
            List<string> second = await memory.TreeAsync(ct).ConfigureAwait(false);
            List<string> differences = new List<string>();
            foreach (string line in first) if (!second.Contains(line)) differences.Add("Durable: " + line);
            foreach (string line in second) if (!first.Contains(line)) differences.Add("Memory:  " + line);
            if (differences.Count > 0)
                throw new InvalidOperationException("the tree after " + what + (done.Count > 0 ? " (" + String.Join("; ", done.GetRange(Math.Max(0, done.Count - 2 * _TreeEvery), Math.Min(2 * _TreeEvery, done.Count))) + ")" : String.Empty) + "\n      " + String.Join("\n      ", differences));
        }

        private static byte[] Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        private static TestCaseDescriptor Case(string caseId, string displayName, string? container, Func<ModeRig, ModeRig, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, caseId, caseId + " " + displayName, async ct =>
            {
                await using (ModeRig durable = await ModeRig.StartAsync(TestTargetEnum.Durable, container, ct).ConfigureAwait(false))
                await using (ModeRig memory = await ModeRig.StartAsync(TestTargetEnum.Memory, container, ct).ConfigureAwait(false))
                {
                    await body(durable, memory, ct).ConfigureAwait(false);
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        #endregion
    }
}

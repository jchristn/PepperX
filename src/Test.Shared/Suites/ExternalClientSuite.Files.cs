namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using System.Threading.Tasks;
    using Test.Shared.ExternalClients;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// archive/FILE_PROTOCOLS_PLAN.md FP4.8: the S3 client matrix against a container written the way a file client writes. Each case
    /// seeds a container through every registered <see cref="IFileTreeWriter"/> (today the services stand-in; FP7 and FP8
    /// register NFS and SMB, and these cases run against them unchanged), then lists and downloads it with a real client.
    /// </summary>
    public static partial class ExternalClientSuite
    {
        #region Private-Members

        private static readonly Regex _ChangeCounterEtag = new Regex("^\"?[0-9a-f]{32}-0\"?$", RegexOptions.CultureInvariant);

        #endregion

        #region Private-Methods

        private static void AddFileTreeCases(Action<string, string, ExternalToolEnum[], Func<Ctx, Task>> add)
        {
            add("T-EXT-140", "aws (FP4.8): a file-written container lists every key (list-objects-v2, a delimiter, s3 ls --recursive), downloads byte for byte with s3 cp --recursive, and reports a piece list's change-counter ETag", Tools(ExternalToolEnum.Aws), c => ForEachSeededAsync(c, async (s, down) =>
            {
                List<string> keys = new List<string>();
                foreach (JsonElement k in Json((await AwsOkAsync(c, "s3api", "list-objects-v2", "--bucket", s.Name, "--query", "Contents[].Key", "--output", "json")).Output, "list-objects-v2").EnumerateArray()) keys.Add(k.GetString() ?? String.Empty);
                SameKeys(s.Expected.SortedKeys(), keys, "aws list-objects-v2");

                List<string> prefixes;
                List<string> expectedKeys = s.Expected.DelimitedKeys("docs/", "/", out prefixes);
                JsonElement delimited = Json((await AwsOkAsync(c, "s3api", "list-objects-v2", "--bucket", s.Name, "--prefix", "docs/", "--delimiter", "/")).Output, "list-objects-v2 with a delimiter");
                SameKeys(expectedKeys, delimited.GetProperty("Contents").EnumerateArray().Select(o => Str(o, "Key")).ToList(), "aws delimiter listing of docs/");

                string recursive = (await AwsOkAsync(c, "s3", "ls", "--recursive", "s3://" + s.Name + "/")).Output;
                foreach (string key in FileKeys(s)) Check.True(recursive.Contains(" " + key + "\n", StringComparison.Ordinal), "s3 ls --recursive lists " + key);

                Ok(await AwsAsync(c, "s3", "cp", "--recursive", "--no-progress", "s3://" + s.Name + "/", down + "/"), "aws s3 cp --recursive");
                CheckDownloaded(c, s, down, "aws s3 cp --recursive");

                JsonElement head = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", s.Name, "--key", s.Expected.FragmentedKey)).Output, "head-object");
                Check.True(_ChangeCounterEtag.IsMatch(Str(head, "ETag")), "a piece list's ETag: " + Str(head, "ETag"));
                Check.Equal(s.Expected.Objects[s.Expected.FragmentedKey].LongLength, head.GetProperty("ContentLength").GetInt64(), "head-object length");
            }));

            add("T-EXT-141", "mc (FP4.8): a file-written container lists every file (ls --recursive) and downloads byte for byte (cp --recursive)", Tools(ExternalToolEnum.Mc), c => ForEachSeededAsync(c, async (s, down) =>
            {
                List<string> listed = JsonLines((await McOkAsync(c, "--json", "ls", "--recursive", "px/" + s.Name)).Output).Select(e => Str(e, "key")).ToList();
                foreach (string key in FileKeys(s)) Check.True(listed.Contains(key), "mc ls --recursive lists " + key + ": " + String.Join(" | ", listed));
                Ok(await McAsync(c, "cp", "--recursive", "px/" + s.Name + "/", down + "/"), "mc cp --recursive");
                CheckDownloaded(c, s, down, "mc cp --recursive");
            }));

            add("T-EXT-142", "rclone (FP4.8): a file-written container lists every file (lsf -R) and copies down byte for byte, confirmed by check --download", Tools(ExternalToolEnum.Rclone), c => ForEachSeededAsync(c, async (s, down) =>
            {
                List<string> listed = (await RcloneOkAsync(c, "lsf", "-R", "--files-only", "px:" + s.Name)).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
                SameKeys(FileKeys(s), FileTreeExpectation.Sorted(listed), "rclone lsf -R --files-only");
                Ok(await RcloneAsync(c, "copy", "px:" + s.Name, down), "rclone copy");
                CheckDownloaded(c, s, down, "rclone copy");
                Ok(await RcloneAsync(c, "check", "--download", "--one-way", down, "px:" + s.Name), "rclone check --download");
            }));

            add("T-EXT-143", "s3cmd (FP4.8): a file-written container lists every file (ls -r) and downloads byte for byte (get --recursive)", Tools(ExternalToolEnum.S3cmd), c => ForEachSeededAsync(c, async (s, down) =>
            {
                string listing = (await S3cmdOkAsync(c, "ls", "-r", "s3://" + s.Name)).Output;
                foreach (string key in FileKeys(s)) Check.True(listing.Contains("s3://" + s.Name + "/" + key, StringComparison.Ordinal), "s3cmd ls -r lists " + key);
                Directory.CreateDirectory(Path.Combine(c.Work, down));
                Ok(await S3cmdAsync(c, "get", "--recursive", "--force", "s3://" + s.Name + "/", down + "/"), "s3cmd get --recursive");
                CheckDownloaded(c, s, down, "s3cmd get --recursive");
            }));

            add("T-EXT-144", "boto3 (FP4.8): a file-written container lists every key through the list_objects_v2 paginator (two keys a page) and every object reads byte for byte, ranged reads across a piece boundary too", Tools(ExternalToolEnum.Python), c => ForEachSeededAsync(c, async (s, down) =>
            {
                ExternalTool python = await InteropPackages.Boto3Async(c.Token);
                string script = string.Join("\n", new string[]
                {
                    "import boto3, hashlib, json, os, sys",
                    "from botocore.config import Config",
                    "s3 = boto3.client('s3', endpoint_url=os.environ['PX_ENDPOINT'], aws_access_key_id=os.environ['PEPPERX_S3_ACCESS_KEY'], aws_secret_access_key=os.environ['PEPPERX_S3_SECRET_KEY'], region_name='us-west-1', config=Config(s3={'addressing_style': 'path'}))",
                    "bucket = os.environ['PX_BUCKET']",
                    "keys = []",
                    "for page in s3.get_paginator('list_objects_v2').paginate(Bucket=bucket, PaginationConfig={'PageSize': 2}):",
                    "    keys += [o['Key'] for o in page.get('Contents', [])]",
                    "digests = {k: hashlib.sha256(s3.get_object(Bucket=bucket, Key=k)['Body'].read()).hexdigest() for k in keys}",
                    "piece = int(os.environ['PX_PIECE'])",
                    "ranged = s3.get_object(Bucket=bucket, Key=os.environ['PX_BIG'], Range='bytes=%d-%d' % (piece - 10, piece + 9))['Body'].read()",
                    "print(json.dumps({'keys': keys, 'digests': digests, 'ranged': hashlib.sha256(ranged).hexdigest()}))"
                });
                string path = c.WriteFile("fp48.py", Encoding.UTF8.GetBytes(script));
                ExternalRunRequest request = new ExternalRunRequest("-I", path);
                request.Environment["PEPPERX_S3_ACCESS_KEY"] = ExternalClientServer.AccessKey;
                request.Environment["PEPPERX_S3_SECRET_KEY"] = ExternalClientServer.SecretKey;
                request.Environment["PX_ENDPOINT"] = "http://127.0.0.1:" + c.S3Port;
                request.Environment["PX_BUCKET"] = s.Name;
                request.Environment["PX_PIECE"] = s.Expected.PieceBytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
                request.Environment["PX_BIG"] = s.Expected.FragmentedKey;
                request.Timeout = TimeSpan.FromMinutes(3);
                ExternalRunResult result = await python.RunAsync(request, c.Token);
                Ok(result, "boto3 listing and reads");
                JsonElement root = Json(LastLine(result.Output), "boto3 output");
                SameKeys(s.Expected.SortedKeys(), root.GetProperty("keys").EnumerateArray().Select(k => k.GetString() ?? String.Empty).ToList(), "boto3 paginated listing");
                foreach (KeyValuePair<string, byte[]> pair in s.Expected.Objects)
                {
                    Same(Sha256Hex(pair.Value), root.GetProperty("digests").GetProperty(pair.Key).GetString() ?? String.Empty, "boto3 bytes of " + pair.Key);
                }
                byte[] big = s.Expected.Objects[s.Expected.FragmentedKey];
                Same(Sha256Hex(big.Skip(s.Expected.PieceBytes - 10).Take(20).ToArray()), root.GetProperty("ranged").GetString() ?? String.Empty, "boto3 range across a piece boundary");
            }));
        }

        private static async Task ForEachSeededAsync(Ctx c, Func<SeededContainer, string, Task> body)
        {
            int round = 0;
            foreach (IFileTreeWriter writer in FileTreeWriters.All(c.Server))
            {
                await using (writer)
                {
                    SeededContainer seeded = await SeededContainer.CreateAsync(c.Server, writer, c.Token).ConfigureAwait(false);
                    try
                    {
                        await body(seeded, "down" + round++).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        throw new InvalidOperationException("With the " + writer.Name + " writer: " + ex.Message, ex);
                    }
                    finally
                    {
                        await seeded.DeleteAsync(c.Token).ConfigureAwait(false);
                    }
                }
            }
        }

        private static List<string> FileKeys(SeededContainer s)
        {
            return s.Expected.SortedKeys().Where(k => !k.EndsWith("/", StringComparison.Ordinal)).ToList();
        }

        private static void CheckDownloaded(Ctx c, SeededContainer s, string down, string what)
        {
            foreach (string key in FileKeys(s))
            {
                SameBytes(s.Expected.Objects[key], c.ReadFile(Path.Combine(down, key)), what + ": " + key);
            }
        }

        private static void SameKeys(List<string> expected, List<string> actual, string what)
        {
            Same(String.Join("\n", expected), String.Join("\n", actual), what);
        }

        private static string Sha256Hex(byte[] data)
        {
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();
        }

        #endregion
    }
}

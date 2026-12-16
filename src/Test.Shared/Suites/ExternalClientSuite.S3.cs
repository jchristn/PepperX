namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Test.Shared.ExternalClients;

    /// <summary>
    /// T-EXT: the AWS CLI and the MinIO client against the S3 listener.
    /// </summary>
    public static partial class ExternalClientSuite
    {
        private const string EnvelopeType = "application/vnd.pepperx.value+json";

        #region AWS-CLI

        private static void AddAwsCases(Action<string, string, ExternalToolEnum[], Func<Ctx, Task>> add)
        {
            ExternalToolEnum[] aws = Tools(ExternalToolEnum.Aws);

            add("T-EXT-01", "aws: s3 mb, list-buckets, s3 rb, and head-bucket after delete", aws, async c =>
            {
                string bucket = c.Unique("awsb");
                Same("make_bucket: " + bucket + "\n", (await AwsOkAsync(c, "s3", "mb", "s3://" + bucket)).Output, "s3 mb");
                Same(bucket + "\n", (await AwsOkAsync(c, "s3api", "list-buckets", "--query", "Buckets[?Name=='" + bucket + "'].Name", "--output", "text")).Output, "list-buckets shows the bucket");
                Ok(await AwsAsync(c, "s3api", "head-bucket", "--bucket", bucket), "head-bucket");
                Same("remove_bucket: " + bucket + "\n", (await AwsOkAsync(c, "s3", "rb", "s3://" + bucket)).Output, "s3 rb");
                ExternalRunResult gone = await AwsAsync(c, "s3api", "head-bucket", "--bucket", bucket);
                Check.Equal(254, gone.ExitCode, "head-bucket of a deleted bucket fails: " + gone.Describe());
                Check.True(gone.Error.Contains("An error occurred (404) when calling the HeadBucket operation: Not Found", StringComparison.Ordinal), "404 Not Found: " + gone.Error);
            });

            add("T-EXT-02", "aws: s3 cp up and down, to stdout, and s3 ls, byte for byte", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                byte[] data = Pattern(100 * 1024 + 7, 2);
                c.WriteFile("data.bin", data);
                Same("upload: ./data.bin to s3://" + bucket + "/dir/data.bin\n", (await AwsOkAsync(c, "s3", "cp", "data.bin", "s3://" + bucket + "/dir/data.bin", "--no-progress")).Output, "s3 cp up");
                Same("download: s3://" + bucket + "/dir/data.bin to ./out.bin\n", (await AwsOkAsync(c, "s3", "cp", "s3://" + bucket + "/dir/data.bin", "out.bin", "--no-progress")).Output, "s3 cp down");
                SameBytes(data, c.ReadFile("out.bin"), "downloaded bytes");
                SameBytes(data, (await AwsOkAsync(c, "s3", "cp", "s3://" + bucket + "/dir/data.bin", "-")).OutputBytes, "s3 cp to stdout");
                string ls = (await AwsOkAsync(c, "s3", "ls", "s3://" + bucket + "/dir/")).Output;
                Check.True(ls.EndsWith("     102407 data.bin\n", StringComparison.Ordinal) && ls.Split('\n').Length == 2, "s3 ls lists one object of 102407 bytes: " + ls);
                Same("delete: s3://" + bucket + "/dir/data.bin\n", (await AwsOkAsync(c, "s3", "rm", "s3://" + bucket + "/dir/data.bin")).Output, "s3 rm");
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-03", "aws: a 20 MiB s3 cp is a three-part multipart upload with the S3 multipart ETag", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                byte[] data = Pattern(20 * 1024 * 1024, 3);
                c.WriteFile("big.bin", data);
                Ok(await AwsAsync(c, "s3", "cp", "big.bin", "s3://" + bucket + "/big.bin", "--no-progress"), "s3 cp (multipart)");
                JsonElement head = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "big.bin")).Output, "head-object");
                Same("\"" + MultipartEtag(data, 8 * 1024 * 1024) + "\"", Str(head, "ETag"), "multipart ETag (8 MiB parts)");
                Same("20971520", Str(head, "ContentLength"), "ContentLength");
                Ok(await AwsAsync(c, "s3", "cp", "s3://" + bucket + "/big.bin", "big.out", "--no-progress"), "s3 cp down");
                SameBytes(data, c.ReadFile("big.out"), "multipart round trip");
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-04", "aws: put-object, head-object, and list-objects-v2 report the MD5 ETag; an envelope put reports its own", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                byte[] body = Encoding.UTF8.GetBytes("etag check, PepperX\n");
                c.WriteFile("body.txt", body);
                string etag = "\"" + Md5Hex(body) + "\"";
                JsonElement put = Json((await AwsOkAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "e.txt", "--body", "body.txt", "--content-type", "text/plain")).Output, "put-object");
                Same(etag, Str(put, "ETag"), "put-object ETag");
                JsonElement head = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "e.txt")).Output, "head-object");
                Same(etag, Str(head, "ETag"), "head-object ETag");
                Same(body.Length.ToString(), Str(head, "ContentLength"), "ContentLength");
                Same("text/plain", Str(head, "ContentType"), "ContentType");
                Same("{\"pepperx-value-type\":\"String\"}", Compact(head.GetProperty("Metadata").GetRawText()), "value type metadata");
                Same(etag + "\n", (await AwsOkAsync(c, "s3api", "list-objects-v2", "--bucket", bucket, "--query", "Contents[?Key=='e.txt'].ETag", "--output", "text")).Output.Replace("\t", "\n"), "list-objects-v2 ETag");

                byte[] envelope = Encoding.UTF8.GetBytes("{\"Type\":\"Hash\",\"Encoding\":\"Utf8\",\"Count\":1,\"Value\":{\"a\":\"1\"}}");
                c.WriteFile("hash.json", envelope);
                JsonElement putEnvelope = Json((await AwsOkAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "h", "--body", "hash.json", "--content-type", EnvelopeType)).Output, "put-object envelope");
                Same("\"" + Md5Hex(envelope) + "\"", Str(putEnvelope, "ETag"), "envelope put ETag is the MD5 of the bytes sent");
                JsonElement headEnvelope = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "h")).Output, "head-object envelope");
                Same("\"" + Md5Hex(envelope) + "\"", Str(headEnvelope, "ETag"), "the rendered envelope has the same ETag");
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-05", "aws: copy-object with the COPY and REPLACE directives, tagging REPLACE, and the self-copy rule", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                string other = await AwsBucketAsync(c);
                byte[] body = Encoding.UTF8.GetBytes("a,b,c\n1,2,3\n");
                c.WriteFile("src.csv", body);
                string etag = "\"" + Md5Hex(body) + "\"";
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "src.csv", "--body", "src.csv", "--content-type", "text/csv", "--tagging", "team=data"), "put-object src");

                JsonElement copy = Json((await AwsOkAsync(c, "s3api", "copy-object", "--bucket", other, "--key", "copy.csv", "--copy-source", bucket + "/src.csv")).Output, "copy-object COPY");
                Same(etag, Str(copy.GetProperty("CopyObjectResult"), "ETag"), "CopyObjectResult ETag");
                JsonElement headCopy = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", other, "--key", "copy.csv")).Output, "head copy");
                Same("text/csv", Str(headCopy, "ContentType"), "COPY keeps the content type");
                Same(etag, Str(headCopy, "ETag"), "copy ETag");
                Same("{\"TagSet\":[{\"Key\":\"team\",\"Value\":\"data\"}]}", Compact((await AwsOkAsync(c, "s3api", "get-object-tagging", "--bucket", other, "--key", "copy.csv")).Output), "COPY keeps the tags");

                Ok(await AwsAsync(c, "s3api", "copy-object", "--bucket", bucket, "--key", "replaced.csv", "--copy-source", bucket + "/src.csv", "--metadata-directive", "REPLACE", "--content-type", "application/x-pepperx-test", "--tagging-directive", "REPLACE", "--tagging", "env=prod"), "copy-object REPLACE");
                JsonElement headReplaced = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "replaced.csv")).Output, "head replaced");
                Same("application/x-pepperx-test", Str(headReplaced, "ContentType"), "REPLACE takes the request's content type");
                Same(etag, Str(headReplaced, "ETag"), "same bytes, same ETag");
                Same("{\"TagSet\":[{\"Key\":\"env\",\"Value\":\"prod\"}]}", Compact((await AwsOkAsync(c, "s3api", "get-object-tagging", "--bucket", bucket, "--key", "replaced.csv")).Output), "tagging REPLACE");
                Ok(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "replaced.csv", "replaced.out"), "get-object replaced");
                SameBytes(body, c.ReadFile("replaced.out"), "copied bytes");

                ExternalRunResult self = await AwsAsync(c, "s3api", "copy-object", "--bucket", bucket, "--key", "src.csv", "--copy-source", bucket + "/src.csv");
                Check.Equal(254, self.ExitCode, "copy onto itself without REPLACE fails: " + self.Describe());
                Check.True(self.Error.Contains("(InvalidRequest) when calling the CopyObject operation", StringComparison.Ordinal), "InvalidRequest: " + self.Error);
                Ok(await AwsAsync(c, "s3api", "copy-object", "--bucket", bucket, "--key", "src.csv", "--copy-source", bucket + "/src.csv", "--metadata-directive", "REPLACE", "--content-type", "text/plain"), "copy onto itself with REPLACE");
                Same("text/plain", Str(Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "src.csv")).Output, "head src"), "ContentType"), "self-copy with REPLACE applies the new content type");
                await AwsDropAsync(c, bucket);
                await AwsDropAsync(c, other);
            });

            add("T-EXT-06", "aws: object and bucket tagging put, get, and delete", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                c.WriteFile("t.txt", Encoding.UTF8.GetBytes("tagged"));
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "t.txt", "--body", "t.txt"), "put-object");
                Ok(await AwsAsync(c, "s3api", "put-object-tagging", "--bucket", bucket, "--key", "t.txt", "--tagging", "TagSet=[{Key=env,Value=prod},{Key=team,Value=platform}]"), "put-object-tagging");
                Same("{\"TagSet\":[{\"Key\":\"env\",\"Value\":\"prod\"},{\"Key\":\"team\",\"Value\":\"platform\"}]}", Compact((await AwsOkAsync(c, "s3api", "get-object-tagging", "--bucket", bucket, "--key", "t.txt")).Output), "get-object-tagging");
                Ok(await AwsAsync(c, "s3api", "delete-object-tagging", "--bucket", bucket, "--key", "t.txt"), "delete-object-tagging");
                Same("{\"TagSet\":[]}", Compact((await AwsOkAsync(c, "s3api", "get-object-tagging", "--bucket", bucket, "--key", "t.txt")).Output), "no tags after delete");

                Ok(await AwsAsync(c, "s3api", "put-bucket-tagging", "--bucket", bucket, "--tagging", "TagSet=[{Key=cost,Value=42}]"), "put-bucket-tagging");
                Same("{\"TagSet\":[{\"Key\":\"cost\",\"Value\":\"42\"}]}", Compact((await AwsOkAsync(c, "s3api", "get-bucket-tagging", "--bucket", bucket)).Output), "get-bucket-tagging");
                Ok(await AwsAsync(c, "s3api", "delete-bucket-tagging", "--bucket", bucket), "delete-bucket-tagging");
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-07", "aws: ranged get-object (bytes=2-5 and a suffix range) with Content-Range", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                c.WriteFile("r.txt", Encoding.ASCII.GetBytes("0123456789abcdef"));
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "r.txt", "--body", "r.txt"), "put-object");
                JsonElement range = Json((await AwsOkAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "r.txt", "--range", "bytes=2-5", "part.out")).Output, "ranged get");
                Same("bytes 2-5/16", Str(range, "ContentRange"), "Content-Range");
                Same("4", Str(range, "ContentLength"), "Content-Length");
                Same("2345", Encoding.ASCII.GetString(c.ReadFile("part.out")), "range bytes");
                JsonElement suffix = Json((await AwsOkAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "r.txt", "--range", "bytes=-3", "suffix.out")).Output, "suffix get");
                Same("bytes 13-15/16", Str(suffix, "ContentRange"), "suffix Content-Range");
                Same("def", Encoding.ASCII.GetString(c.ReadFile("suffix.out")), "suffix bytes");
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-08", "aws: delete-objects deletes a batch and reports each key; delete-object and s3 rm of a missing key succeed, twice in a row (S03)", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                c.WriteFile("x.txt", Encoding.ASCII.GetBytes("x"));
                foreach (string key in new string[] { "a", "b", "c" }) Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", key, "--body", "x.txt"), "put " + key);
                JsonElement deleted = Json((await AwsOkAsync(c, "s3api", "delete-objects", "--bucket", bucket, "--delete", "{\"Objects\":[{\"Key\":\"a\"},{\"Key\":\"b\"},{\"Key\":\"missing\"}],\"Quiet\":false}")).Output, "delete-objects");
                List<string> keys = deleted.GetProperty("Deleted").EnumerateArray().Select(e => e.GetProperty("Key").GetString()!).OrderBy(k => k, StringComparer.Ordinal).ToList();
                Same("a,b,missing", String.Join(",", keys), "Deleted keys (S3 reports a missing key as deleted)");
                Check.False(deleted.TryGetProperty("Errors", out JsonElement _), "no Errors");
                Same("c\n", (await AwsOkAsync(c, "s3api", "list-objects-v2", "--bucket", bucket, "--query", "Contents[].Key", "--output", "text")).Output, "only c is left");

                // S03: DeleteObject is idempotent, as in Amazon S3: an existing key, then the same key and a never-written one.
                for (int i = 1; i <= 2; i++)
                {
                    Same(String.Empty, (await AwsOkAsync(c, "s3api", "delete-object", "--bucket", bucket, "--key", "c")).Output, "S03: delete-object of c, attempt " + i);
                    Same(String.Empty, (await AwsOkAsync(c, "s3api", "delete-object", "--bucket", bucket, "--key", "never")).Output, "S03: delete-object of a missing key, attempt " + i);
                    Same("delete: s3://" + bucket + "/never\n", (await AwsOkAsync(c, "s3", "rm", "s3://" + bucket + "/never")).Output, "S03: s3 rm of a missing key, attempt " + i);
                }
                ExternalRunResult noBucket = await AwsAsync(c, "s3api", "delete-object", "--bucket", c.Unique("nobucket"), "--key", "never");
                Check.True(noBucket.ExitCode != 0 && noBucket.Error.Contains("NoSuchBucket", StringComparison.Ordinal), "S03: a missing bucket is still NoSuchBucket: " + noBucket.Describe());
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-09", "aws: a hash and a sorted set read as their JSON envelopes with the value type metadata", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                string hash = "{\"Type\":\"Hash\",\"Encoding\":\"Utf8\",\"Count\":2,\"Value\":{\"name\":\"Ada\",\"visits\":\"42\"}}";
                c.WriteFile("hash.json", Encoding.UTF8.GetBytes("{\"Type\":\"Hash\",\"Value\":{\"visits\":\"42\",\"name\":\"Ada\"}}"));
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "user:42", "--body", "hash.json", "--content-type", EnvelopeType), "put-object hash envelope");
                Same(hash, (await AwsOkAsync(c, "s3", "cp", "s3://" + bucket + "/user:42", "-")).Output, "the hash's envelope");
                JsonElement head = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "user:42")).Output, "head-object");
                Same(EnvelopeType, Str(head, "ContentType"), "envelope content type");
                Same("{\"pepperx-value-type\":\"Hash\"}", Compact(head.GetProperty("Metadata").GetRawText()), "value type metadata");
                Same("\"" + Md5Hex(Encoding.UTF8.GetBytes(hash)) + "\"", Str(head, "ETag"), "ETag of the rendered envelope");
                Same(hash.Length.ToString(), Str(head, "ContentLength"), "ContentLength of the envelope");

                c.WriteFile("z.json", Encoding.UTF8.GetBytes("{\"Type\":\"SortedSet\",\"Value\":[{\"Member\":\"grace\",\"Score\":99.5},{\"Member\":\"ada\",\"Score\":120}]}"));
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "board", "--body", "z.json", "--content-type", EnvelopeType), "put-object sorted set envelope");
                Same("{\"Type\":\"SortedSet\",\"Encoding\":\"Utf8\",\"Count\":2,\"Value\":[{\"Member\":\"grace\",\"Score\":99.5},{\"Member\":\"ada\",\"Score\":120}]}", (await AwsOkAsync(c, "s3", "cp", "s3://" + bucket + "/board", "-")).Output, "the sorted set's envelope, by score");
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-68", "aws: --content-md5 on put-object, upload-part, put-object-tagging, put-bucket-tagging, and put-bucket-versioning: right is accepted, wrong is BadDigest, malformed is InvalidDigest, and a refused request changes nothing (S09)", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                byte[] data = Pattern(70000, 62);
                byte[] other = Pattern(1000, 63);
                c.WriteFile("d.bin", data);
                c.WriteFile("o.bin", other);
                string right = Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(data));
                string wrong = Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(other));

                Same("\"" + Md5Hex(data) + "\"", Str(Json((await AwsOkAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "d.bin", "--body", "d.bin", "--content-md5", right)).Output, "put-object"), "ETag"), "put-object with the right digest");
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "d.bin", "--body", "o.bin", "--content-md5", right), "BadDigest", "put-object with a wrong digest");
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "never.bin", "--body", "o.bin", "--content-md5", "not-a-digest"), "InvalidDigest", "put-object with a malformed digest");
                Same(data.Length.ToString(), Str(Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "d.bin")).Output, "head-object"), "ContentLength"), "the refused overwrite changed nothing");
                Check.Equal(254, (await AwsAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "never.bin")).ExitCode, "the refused put-object created nothing");

                string uploadId = Str(Json((await AwsOkAsync(c, "s3api", "create-multipart-upload", "--bucket", bucket, "--key", "mp.bin")).Output, "create-multipart-upload"), "UploadId");
                Ok(await AwsAsync(c, "s3api", "upload-part", "--bucket", bucket, "--key", "mp.bin", "--upload-id", uploadId, "--part-number", "1", "--body", "d.bin", "--content-md5", right), "upload-part with the right digest");
                AwsRefused(await AwsAsync(c, "s3api", "upload-part", "--bucket", bucket, "--key", "mp.bin", "--upload-id", uploadId, "--part-number", "1", "--body", "o.bin", "--content-md5", right), "BadDigest", "upload-part with a wrong digest");
                Same("\"" + Md5Hex(data) + "\"\n", (await AwsOkAsync(c, "s3api", "list-parts", "--bucket", bucket, "--key", "mp.bin", "--upload-id", uploadId, "--query", "Parts[].ETag", "--output", "text")).Output, "the staged part is the one that matched");
                Ok(await AwsAsync(c, "s3api", "abort-multipart-upload", "--bucket", bucket, "--key", "mp.bin", "--upload-id", uploadId), "abort-multipart-upload");

                AwsRefused(await AwsAsync(c, "s3api", "put-object-tagging", "--bucket", bucket, "--key", "d.bin", "--tagging", "TagSet=[{Key=env,Value=prod}]", "--content-md5", wrong), "BadDigest", "put-object-tagging with a wrong digest");
                Same("{\"TagSet\":[]}", Compact((await AwsOkAsync(c, "s3api", "get-object-tagging", "--bucket", bucket, "--key", "d.bin")).Output), "the refused put-object-tagging set no tag");
                AwsRefused(await AwsAsync(c, "s3api", "put-bucket-tagging", "--bucket", bucket, "--tagging", "TagSet=[{Key=cost,Value=42}]", "--content-md5", wrong), "BadDigest", "put-bucket-tagging with a wrong digest");
                AwsRefused(await AwsAsync(c, "s3api", "put-bucket-versioning", "--bucket", bucket, "--versioning-configuration", "Status=Enabled", "--content-md5", wrong), "BadDigest", "put-bucket-versioning with a wrong digest");
                AwsRefused(await AwsAsync(c, "s3api", "put-bucket-versioning", "--bucket", bucket, "--versioning-configuration", "Status=Enabled", "--content-md5", "AAAA"), "InvalidDigest", "put-bucket-versioning with a malformed digest");
                Same("None\n", (await AwsOkAsync(c, "s3api", "get-bucket-versioning", "--bucket", bucket, "--query", "Status", "--output", "text")).Output, "the refused put-bucket-versioning left versioning off");

                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-80", "aws: flexible checksums (S10): put-object with each --checksum-algorithm and with a given value, head-object and get-object --checksum-mode ENABLED, a wrong or malformed value refused with nothing stored, s3 cp at the CLI's defaults, and copy-object with and without --checksum-algorithm", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                byte[] data = Pattern(70000, 80);
                c.WriteFile("c.bin", data);
                c.WriteFile("other.bin", Pattern(1000, 81));
                foreach (string name in new string[] { "CRC32", "CRC32C", "CRC64NVME", "SHA1", "SHA256" })
                {
                    PepperX.Core.S3.S3ChecksumAlgorithmEnum algorithm;
                    Check.True(PepperX.Core.S3.S3ChecksumAlgorithm.TryParse(name, out algorithm), name);
                    string expected = PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(algorithm, data);
                    string property = "Checksum" + name;
                    string key = "c-" + name.ToLowerInvariant();
                    // The CLI spells two of them with a hyphen: --checksum-crc32-c and --checksum-crc64-nvme.
                    string option = "--checksum-" + name.ToLowerInvariant().Replace("crc32c", "crc32-c").Replace("crc64nvme", "crc64-nvme");

                    // The CLI computes the checksum and sends it.
                    JsonElement put = Json((await AwsOkAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", key, "--body", "c.bin", "--checksum-algorithm", name)).Output, "put-object " + name);
                    Same(expected, Str(put, property), "put-object returns " + property);
                    Same("FULL_OBJECT", Str(put, "ChecksumType"), "put-object returns the type for " + name);
                    JsonElement head = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", key, "--checksum-mode", "ENABLED")).Output, "head-object " + name);
                    Same(expected, Str(head, property), "head-object --checksum-mode returns " + property);
                    JsonElement get = Json((await AwsOkAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", key, "--checksum-mode", "ENABLED", key + ".out")).Output, "get-object " + name);
                    Same(expected, Str(get, property), "get-object --checksum-mode returns " + property);
                    SameBytes(data, c.ReadFile(key + ".out"), "get-object bytes for " + name);
                    Check.False(Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", key)).Output, "head-object").TryGetProperty(property, out JsonElement _), "no checksum without --checksum-mode for " + name);

                    // A value given on the command line: the right one is stored, a wrong one refused.
                    Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", key + "-given", "--body", "c.bin", option, expected), "put-object with the right " + option);
                    AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", key + "-given", "--body", "other.bin", option, expected), "BadDigest", "put-object with a wrong " + option);
                    Same(data.Length.ToString(), Str(Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", key + "-given")).Output, "head-object"), "ContentLength"), "the refused overwrite changed nothing for " + name);
                }

                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "never.bin", "--body", "c.bin", "--checksum-crc32", "AAAA"), "InvalidRequest", "put-object with a malformed --checksum-crc32");
                Check.Equal(254, (await AwsAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "never.bin")).ExitCode, "the refused put-object created nothing");

                // s3 cp at the CLI's defaults (a CRC64NVME trailer) up and down, validated by the CLI on the way down.
                string crc64 = PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Crc64Nvme, data);
                Ok(await AwsRunAsync(c, true, new string[] { "s3", "cp", "c.bin", "s3://" + bucket + "/cp.bin", "--no-progress" }), "s3 cp up at defaults");
                Same(crc64, Str(Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "cp.bin", "--checksum-mode", "ENABLED")).Output, "head-object cp.bin"), "ChecksumCRC64NVME"), "s3 cp stored the CRC64NVME trailer");
                Ok(await AwsRunAsync(c, true, new string[] { "s3", "cp", "s3://" + bucket + "/cp.bin", "cp.out", "--no-progress" }), "s3 cp down at defaults");
                SameBytes(data, c.ReadFile("cp.out"), "s3 cp round trip");

                // copy-object keeps the source's checksum, or computes the one --checksum-algorithm names.
                string sha1 = PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Sha1, data);
                string sha256 = PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Sha256, data);
                JsonElement kept = Json((await AwsOkAsync(c, "s3api", "copy-object", "--bucket", bucket, "--key", "copy-kept", "--copy-source", bucket + "/c-sha1")).Output, "copy-object");
                Same(sha1, Str(kept.GetProperty("CopyObjectResult"), "ChecksumSHA1"), "copy-object keeps the source's SHA1");
                JsonElement recomputed = Json((await AwsOkAsync(c, "s3api", "copy-object", "--bucket", bucket, "--key", "copy-sha256", "--copy-source", bucket + "/c-sha1", "--checksum-algorithm", "SHA256")).Output, "copy-object --checksum-algorithm");
                Same(sha256, Str(recomputed.GetProperty("CopyObjectResult"), "ChecksumSHA256"), "copy-object --checksum-algorithm SHA256");
                Same(sha256, Str(Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "copy-sha256", "--checksum-mode", "ENABLED")).Output, "head-object copy"), "ChecksumSHA256"), "the copy's stored SHA256");

                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-69", "aws: at its default checksum settings, s3 cp (STREAMING-UNSIGNED-PAYLOAD-TRAILER, single and multipart) and put-object store byte-identical objects, with S3.AllowAnonymous true and false", aws, async c =>
            {
                await AwsDefaultModesAsync(c, c.S3Port).ConfigureAwait(false);
                await using (RestTestServer strict = await RestTestServer.StartAsync(c.Target, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = ExternalClientServer.AccessKey;
                    s.S3.StaticSecretKey = ExternalClientServer.SecretKey;
                }, c.Token).ConfigureAwait(false))
                {
                    await AwsDefaultModesAsync(c, new Uri(strict.S3ServiceUrl!).Port).ConfigureAwait(false);
                }
            });

            add("T-EXT-70", "AWSSDK.S3: at its default checksum settings, PutObject and UploadPart (STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER) store byte-identical objects", Tools(), async c =>
            {
                using (Amazon.S3.AmazonS3Client s3 = S3UploadModeCases.DefaultClient(c.Server.S3ServiceUrl!, ExternalClientServer.AccessKey, ExternalClientServer.SecretKey))
                {
                    await S3UploadModeCases.SdkRoundTripAsync(s3, c.Unique("sdk"), c.Token).ConfigureAwait(false);
                }
            });

            add("T-EXT-98", "AWSSDK.S3: against a node with S3.AllowAnonymous false (S19), at its defaults (STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER) and with checksums off (STREAMING-AWS4-HMAC-SHA256-PAYLOAD), PutObject and UploadPart pass chunk and trailer signature verification and store byte-identical objects", Tools(), async c =>
            {
                await using (RestTestServer strict = await RestTestServer.StartAsync(c.Target, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = ExternalClientServer.AccessKey;
                    s.S3.StaticSecretKey = ExternalClientServer.SecretKey;
                    s.S3.MultipartMinPartBytes = 0;
                }, c.Token).ConfigureAwait(false))
                {
                    await S3ChunkSignatureCases.SdkSignedModesAsync(strict.S3ServiceUrl!, ExternalClientServer.AccessKey, ExternalClientServer.SecretKey, c.Token).ConfigureAwait(false);
                }
            });

            add("T-EXT-99", "boto3 and the AWS SDK for JavaScript v3: tests/boto3/s3_trailers.py and tests/aws-sdk-js/s3_trailers.mjs at their defaults against a node with S3.AllowAnonymous false and chunk signature verification on (S19), single-part and multipart", Tools(ExternalToolEnum.Python, ExternalToolEnum.Node, ExternalToolEnum.Npm), async c =>
            {
                await using (RestTestServer strict = await RestTestServer.StartAsync(c.Target, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = ExternalClientServer.AccessKey;
                    s.S3.StaticSecretKey = ExternalClientServer.SecretKey;
                }, c.Token).ConfigureAwait(false))
                {
                    string endpoint = strict.S3ServiceUrl!;
                    ExternalTool python = await InteropPackages.Boto3Async(c.Token);
                    string script = ClientPins.RepositoryPath("tests", "boto3", "s3_trailers.py") ?? throw new InvalidOperationException("tests/boto3/s3_trailers.py not found");
                    ExternalRunRequest boto = new ExternalRunRequest("-I", script, "--endpoint", endpoint);
                    boto.Environment["PEPPERX_S3_ACCESS_KEY"] = ExternalClientServer.AccessKey;
                    boto.Environment["PEPPERX_S3_SECRET_KEY"] = ExternalClientServer.SecretKey;
                    boto.Timeout = TimeSpan.FromMinutes(5);
                    Ok(await python.RunAsync(boto, c.Token), "s3_trailers.py against an authenticated node");

                    string dir = await InteropPackages.AwsSdkJsAsync(c.Token);
                    ExternalRunRequest js = new ExternalRunRequest(Path.Combine(dir, "s3_trailers.mjs"), "--endpoint", endpoint);
                    js.WorkDirectory = dir;
                    js.Environment["PEPPERX_S3_ACCESS_KEY"] = ExternalClientServer.AccessKey;
                    js.Environment["PEPPERX_S3_SECRET_KEY"] = ExternalClientServer.SecretKey;
                    js.Timeout = TimeSpan.FromMinutes(5);
                    Ok(await Tool(ExternalToolEnum.Node).RunAsync(js, c.Token), "s3_trailers.mjs against an authenticated node");
                }
            });

            add("T-EXT-120", "boto3: tests/boto3/s3_post_upload.py, generate_presigned_post at boto3's default signature version and with s3v4, posted as a browser posts a form, against the anonymous node and a node with S3.AllowAnonymous false (S20)", Tools(ExternalToolEnum.Python), async c =>
            {
                ExternalTool python = await InteropPackages.Boto3Async(c.Token);
                string script = ClientPins.RepositoryPath("tests", "boto3", "s3_post_upload.py") ?? throw new InvalidOperationException("tests/boto3/s3_post_upload.py not found");
                await using (RestTestServer strict = await RestTestServer.StartAsync(c.Target, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = ExternalClientServer.AccessKey;
                    s.S3.StaticSecretKey = ExternalClientServer.SecretKey;
                }, c.Token).ConfigureAwait(false))
                {
                    foreach (string endpoint in new string[] { "http://127.0.0.1:" + c.S3Port, strict.S3ServiceUrl!.TrimEnd('/') })
                    {
                        ExternalRunRequest request = new ExternalRunRequest("-I", script, "--endpoint", endpoint);
                        request.Environment["PEPPERX_S3_ACCESS_KEY"] = ExternalClientServer.AccessKey;
                        request.Environment["PEPPERX_S3_SECRET_KEY"] = ExternalClientServer.SecretKey;
                        request.Timeout = TimeSpan.FromMinutes(5);
                        ExternalRunResult result = await python.RunAsync(request, c.Token);
                        Ok(result, "s3_post_upload.py against " + endpoint);
                        Check.True(LastLine(result.Output).EndsWith(" passed, 0 failed", StringComparison.Ordinal), "s3_post_upload.py summary: " + result.Output);
                    }
                }
            });

            add("T-EXT-121", "AWS SDK for JavaScript v3: tests/aws-sdk-js/s3_post_upload.mjs, @aws-sdk/s3-presigned-post createPresignedPost posted with fetch and FormData, against the anonymous node and a node with S3.AllowAnonymous false (S20)", Tools(ExternalToolEnum.Node, ExternalToolEnum.Npm), async c =>
            {
                string dir = await InteropPackages.AwsSdkJsAsync(c.Token);
                await using (RestTestServer strict = await RestTestServer.StartAsync(c.Target, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = ExternalClientServer.AccessKey;
                    s.S3.StaticSecretKey = ExternalClientServer.SecretKey;
                }, c.Token).ConfigureAwait(false))
                {
                    foreach (string endpoint in new string[] { "http://127.0.0.1:" + c.S3Port, strict.S3ServiceUrl!.TrimEnd('/') })
                    {
                        ExternalRunRequest request = new ExternalRunRequest(Path.Combine(dir, "s3_post_upload.mjs"), "--endpoint", endpoint);
                        request.WorkDirectory = dir;
                        request.Environment["PEPPERX_S3_ACCESS_KEY"] = ExternalClientServer.AccessKey;
                        request.Environment["PEPPERX_S3_SECRET_KEY"] = ExternalClientServer.SecretKey;
                        request.Timeout = TimeSpan.FromMinutes(5);
                        ExternalRunResult result = await Tool(ExternalToolEnum.Node).RunAsync(request, c.Token);
                        Ok(result, "s3_post_upload.mjs against " + endpoint);
                        Check.True(LastLine(result.Output).EndsWith(" passed, 0 failed", StringComparison.Ordinal), "s3_post_upload.mjs summary: " + result.Output);
                    }
                }
            });

            add("T-EXT-122", "AWS SDK for JavaScript v3: tests/aws-sdk-js/s3_presigned_headers.mjs, @aws-sdk/s3-request-presigner PutObject and CopyObject URLs with x-amz-* headers in the query, against a node with S3.AllowAnonymous false", Tools(ExternalToolEnum.Node, ExternalToolEnum.Npm), async c =>
            {
                string dir = await InteropPackages.AwsSdkJsAsync(c.Token);
                await using (RestTestServer strict = await RestTestServer.StartAsync(c.Target, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = ExternalClientServer.AccessKey;
                    s.S3.StaticSecretKey = ExternalClientServer.SecretKey;
                }, c.Token).ConfigureAwait(false))
                {
                    ExternalRunRequest request = new ExternalRunRequest(Path.Combine(dir, "s3_presigned_headers.mjs"), strict.S3ServiceUrl!.TrimEnd('/'), ExternalClientServer.AccessKey, ExternalClientServer.SecretKey);
                    request.WorkDirectory = dir;
                    request.Timeout = TimeSpan.FromMinutes(5);
                    ExternalRunResult result = await Tool(ExternalToolEnum.Node).RunAsync(request, c.Token);
                    Ok(result, "s3_presigned_headers.mjs");
                    Check.Equal("ok", LastLine(result.Output), "s3_presigned_headers.mjs: " + result.Output);
                }
            });

            add("T-EXT-71","aws: s3 cp --metadata --content-encoding --cache-control, get-object --response-content-disposition, copy-object REPLACE metadata, and MetadataTooLarge", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                byte[] body = Encoding.UTF8.GetBytes("pretend this is gzip\n");
                c.WriteFile("m.txt", body);
                Ok(await AwsAsync(c, "s3", "cp", "m.txt", "s3://" + bucket + "/m.txt", "--no-progress", "--metadata", "mtime=1700000000,owner=ada", "--content-encoding", "gzip", "--cache-control", "max-age=60", "--content-disposition", "inline", "--content-language", "en"), "s3 cp with metadata and content headers");
                JsonElement head = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "m.txt")).Output, "head-object");
                Same("{\"pepperx-value-type\":\"String\",\"mtime\":\"1700000000\",\"owner\":\"ada\"}", Compact(head.GetProperty("Metadata").GetRawText()), "user metadata");
                Same("gzip", Str(head, "ContentEncoding"), "ContentEncoding");
                Same("max-age=60", Str(head, "CacheControl"), "CacheControl");
                Same("inline", Str(head, "ContentDisposition"), "ContentDisposition");
                Same("en", Str(head, "ContentLanguage"), "ContentLanguage");

                JsonElement overridden = Json((await AwsOkAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "m.txt", "--response-content-disposition", "attachment; filename=\"m.txt\"", "--response-cache-control", "no-cache", "m.out")).Output, "get-object with overrides");
                Same("attachment; filename=\"m.txt\"", Str(overridden, "ContentDisposition"), "response-content-disposition");
                Same("no-cache", Str(overridden, "CacheControl"), "response-cache-control");
                SameBytes(body, c.ReadFile("m.out"), "bytes as stored");

                Ok(await AwsAsync(c, "s3api", "copy-object", "--bucket", bucket, "--key", "r.txt", "--copy-source", bucket + "/m.txt", "--metadata-directive", "REPLACE", "--metadata", "color=blue"), "copy-object REPLACE");
                JsonElement replaced = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "r.txt")).Output, "head replaced");
                Same("{\"pepperx-value-type\":\"String\",\"color\":\"blue\"}", Compact(replaced.GetProperty("Metadata").GetRawText()), "REPLACE takes the request's metadata");
                Check.False(replaced.TryGetProperty("ContentEncoding", out JsonElement _), "REPLACE drops the source's Content-Encoding");
                Ok(await AwsAsync(c, "s3api", "copy-object", "--bucket", bucket, "--key", "k.txt", "--copy-source", bucket + "/m.txt"), "copy-object COPY");
                Same("gzip", Str(Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "k.txt")).Output, "head kept"), "ContentEncoding"), "COPY keeps Content-Encoding");

                ExternalRunResult tooBig = await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "big.txt", "--body", "m.txt", "--metadata", "big=" + new string('x', 2100));
                Check.Equal(254, tooBig.ExitCode, "over 2 KB of metadata fails: " + tooBig.Describe());
                Check.True(tooBig.Error.Contains("(MetadataTooLarge)", StringComparison.Ordinal), "MetadataTooLarge: " + tooBig.Error);
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-72", "aws: --sse, --sse-c, --storage-class, object lock, website redirect, and --expected-bucket-owner are refused before anything is stored; STANDARD and the node's owner ID are accepted (S15)", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                c.WriteFile("h.txt", Encoding.ASCII.GetBytes("header policy"));
                string key = "0123456789abcdef0123456789abcdef";

                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "h", "--body", "h.txt", "--server-side-encryption", "aws:kms"), "NotImplemented", "put-object --server-side-encryption aws:kms");
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "h", "--body", "h.txt", "--server-side-encryption", "AES256"), "NotImplemented", "put-object --server-side-encryption AES256 (S3.AttestEncryptionAtRest is false)");
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "h", "--body", "h.txt", "--sse-customer-algorithm", "AES256", "--sse-customer-key", key), "NotImplemented", "put-object with SSE-C");
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "h", "--body", "h.txt", "--storage-class", "STANDARD_IA"), "InvalidStorageClass", "put-object --storage-class STANDARD_IA");
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "h", "--body", "h.txt", "--object-lock-legal-hold-status", "ON"), "NotImplemented", "put-object --object-lock-legal-hold-status ON");
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "h", "--body", "h.txt", "--website-redirect-location", "/elsewhere"), "NotImplemented", "put-object --website-redirect-location");
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "h", "--body", "h.txt", "--expected-bucket-owner", "111122223333"), "AccessDenied", "put-object --expected-bucket-owner (wrong)");
                AwsRefused(await AwsAsync(c, "s3", "cp", "h.txt", "s3://" + bucket + "/cp", "--sse", "aws:kms"), "NotImplemented", "s3 cp --sse aws:kms");
                AwsRefused(await AwsAsync(c, "s3", "cp", "h.txt", "s3://" + bucket + "/cp", "--sse-c", "AES256", "--sse-c-key", key), "NotImplemented", "s3 cp --sse-c");
                AwsRefused(await AwsAsync(c, "s3", "cp", "h.txt", "s3://" + bucket + "/cp", "--storage-class", "GLACIER"), "InvalidStorageClass", "s3 cp --storage-class GLACIER");
                Same("None\n", (await AwsOkAsync(c, "s3api", "list-objects-v2", "--bucket", bucket, "--query", "Contents[].Key", "--output", "text")).Output, "nothing was stored");

                Ok(await AwsAsync(c, "s3", "cp", "h.txt", "s3://" + bucket + "/cp", "--storage-class", "STANDARD"), "s3 cp --storage-class STANDARD");
                Ok(await AwsAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "cp", "--expected-bucket-owner", "pepperx"), "head-object --expected-bucket-owner pepperx (the node's owner ID)");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "cp", "--expected-bucket-owner", "111122223333", "out.txt"), "AccessDenied", "get-object --expected-bucket-owner (wrong)");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "cp", "--sse-customer-algorithm", "AES256", "--sse-customer-key", key, "out.txt"), "NotImplemented", "get-object with SSE-C");
                AwsRefused(await AwsAsync(c, "s3api", "copy-object", "--bucket", bucket, "--key", "copy", "--copy-source", bucket + "/cp", "--storage-class", "GLACIER"), "InvalidStorageClass", "copy-object --storage-class GLACIER");
                AwsRefused(await AwsAsync(c, "s3api", "create-multipart-upload", "--bucket", bucket, "--key", "mp", "--server-side-encryption", "aws:kms"), "NotImplemented", "create-multipart-upload --server-side-encryption aws:kms");

                string locked = "lock" + Guid.NewGuid().ToString("N").Substring(0, 12);
                AwsRefused(await AwsAsync(c, "s3api", "create-bucket", "--bucket", locked, "--object-lock-enabled-for-bucket"), "NotImplemented", "create-bucket --object-lock-enabled-for-bucket");
                Check.True((await AwsAsync(c, "s3api", "head-bucket", "--bucket", locked)).ExitCode != 0, "the refused create-bucket created nothing");

                Ok(await AwsAsync(c, "s3api", "delete-object", "--bucket", bucket, "--key", "cp"), "delete-object");
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-73", "aws: get-bucket-acl, get-object-acl, put-bucket-acl, put-object-acl, the ownership controls, and --acl on put-object, copy-object, create-multipart-upload, and create-bucket: the owner's FULL_CONTROL and BucketOwnerEnforced are read and accepted, anything else is refused and stores nothing (S16)", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                c.WriteFile("x.txt", Encoding.ASCII.GetBytes("x"));
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "k", "--body", "x.txt", "--acl", "bucket-owner-full-control"), "put-object --acl bucket-owner-full-control");

                JsonElement acl = Json((await AwsOkAsync(c, "s3api", "get-bucket-acl", "--bucket", bucket)).Output, "get-bucket-acl");
                string owner = Str(acl.GetProperty("Owner"), "ID");
                Check.Equal(1, acl.GetProperty("Grants").GetArrayLength(), "get-bucket-acl: one grant");
                JsonElement grant = acl.GetProperty("Grants")[0];
                Same("FULL_CONTROL", Str(grant, "Permission"), "get-bucket-acl: FULL_CONTROL");
                Same("CanonicalUser", Str(grant.GetProperty("Grantee"), "Type"), "get-bucket-acl: a CanonicalUser");
                Same(owner, Str(grant.GetProperty("Grantee"), "ID"), "get-bucket-acl: the grant is the owner's");
                JsonElement objectAcl = Json((await AwsOkAsync(c, "s3api", "get-object-acl", "--bucket", bucket, "--key", "k")).Output, "get-object-acl");
                Same(owner, Str(objectAcl.GetProperty("Owner"), "ID"), "get-object-acl: the same owner");
                Same("BucketOwnerEnforced\n", (await AwsOkAsync(c, "s3api", "get-bucket-ownership-controls", "--bucket", bucket, "--query", "OwnershipControls.Rules[0].ObjectOwnership", "--output", "text")).Output, "get-bucket-ownership-controls");

                Ok(await AwsAsync(c, "s3api", "put-bucket-acl", "--bucket", bucket, "--acl", "private"), "put-bucket-acl --acl private");
                Ok(await AwsAsync(c, "s3api", "put-object-acl", "--bucket", bucket, "--key", "k", "--acl", "private"), "put-object-acl --acl private");
                c.WriteFile("policy.json", Encoding.UTF8.GetBytes("{\"Owner\":{\"ID\":\"" + owner + "\"},\"Grants\":[{\"Grantee\":{\"Type\":\"CanonicalUser\",\"ID\":\"" + owner + "\"},\"Permission\":\"FULL_CONTROL\"}]}"));
                Ok(await AwsAsync(c, "s3api", "put-bucket-acl", "--bucket", bucket, "--access-control-policy", "file://policy.json"), "put-bucket-acl with the owner-only policy");
                Ok(await AwsAsync(c, "s3api", "put-bucket-ownership-controls", "--bucket", bucket, "--ownership-controls", "Rules=[{ObjectOwnership=BucketOwnerEnforced}]"), "put-bucket-ownership-controls BucketOwnerEnforced");

                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "public", "--body", "x.txt", "--acl", "public-read"), "AccessControlListNotSupported", "put-object --acl public-read");
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "public", "--body", "x.txt", "--grant-read", "uri=http://acs.amazonaws.com/groups/global/AllUsers"), "AccessControlListNotSupported", "put-object --grant-read");
                AwsRefused(await AwsAsync(c, "s3api", "copy-object", "--bucket", bucket, "--key", "public", "--copy-source", bucket + "/k", "--acl", "public-read"), "AccessControlListNotSupported", "copy-object --acl public-read");
                AwsRefused(await AwsAsync(c, "s3api", "create-multipart-upload", "--bucket", bucket, "--key", "public", "--acl", "authenticated-read"), "AccessControlListNotSupported", "create-multipart-upload --acl authenticated-read");
                Check.Equal(254, (await AwsAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "public")).ExitCode, "no refused write stored the key");
                AwsRefused(await AwsAsync(c, "s3api", "put-bucket-acl", "--bucket", bucket, "--acl", "public-read-write"), "AccessControlListNotSupported", "put-bucket-acl --acl public-read-write");
                AwsRefused(await AwsAsync(c, "s3api", "put-object-acl", "--bucket", bucket, "--key", "k", "--grant-full-control", "id=someone"), "AccessControlListNotSupported", "put-object-acl --grant-full-control");
                AwsRefused(await AwsAsync(c, "s3api", "put-bucket-ownership-controls", "--bucket", bucket, "--ownership-controls", "Rules=[{ObjectOwnership=ObjectWriter}]"), "InvalidRequest", "put-bucket-ownership-controls ObjectWriter");
                string open = c.Unique("aclpub");
                AwsRefused(await AwsAsync(c, "s3api", "create-bucket", "--bucket", open, "--acl", "public-read"), "AccessControlListNotSupported", "create-bucket --acl public-read");
                Check.Equal(254, (await AwsAsync(c, "s3api", "head-bucket", "--bucket", open)).ExitCode, "the refused create-bucket created nothing");
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-74", "aws: s3 presign URLs work on a node with S3.AllowAnonymous false; tampered and expired ones get 403 (S18)", aws, async c =>
            {
                await using (RestTestServer strict = await RestTestServer.StartAsync(c.Target, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = ExternalClientServer.AccessKey;
                    s.S3.StaticSecretKey = ExternalClientServer.SecretKey;
                }, c.Token))
                using (HttpClient http = new HttpClient())
                {
                    int port = new Uri(strict.S3ServiceUrl ?? throw new InvalidOperationException("S3 is not enabled")).Port;
                    string bucket = c.Unique("awsp");
                    Ok(await AwsAtAsync(c, port, "when_required", "s3", "mb", "s3://" + bucket), "s3 mb on the strict node");
                    c.WriteFile("p.txt", Encoding.UTF8.GetBytes("presigned through the aws cli\n"));
                    Ok(await AwsAtAsync(c, port, "when_required", "s3", "cp", "p.txt", "s3://" + bucket + "/p.txt", "--no-progress"), "s3 cp up on the strict node");

                    string url = (await AwsAtAsync(c, port, "when_required", "s3", "presign", "s3://" + bucket + "/p.txt", "--expires-in", "300")).Output.Trim();
                    Check.True(url.Contains("X-Amz-Signature=", StringComparison.Ordinal), "s3 presign makes a SigV4 URL: " + url);
                    Same("200 presigned through the aws cli\n", await FetchAsync(http, url, port, c.Token), "presigned GET");

                    int at = url.IndexOf("X-Amz-Signature=", StringComparison.Ordinal) + "X-Amz-Signature=".Length;
                    string tampered = url.Substring(0, at) + (url[at] == '0' ? '1' : '0') + url.Substring(at + 1);
                    Check.True((await FetchAsync(http, tampered, port, c.Token)).StartsWith("403 ", StringComparison.Ordinal), "a tampered presigned URL gets 403");

                    string shortLived = (await AwsAtAsync(c, port, "when_required", "s3", "presign", "s3://" + bucket + "/p.txt", "--expires-in", "1")).Output.Trim();
                    await Task.Delay(TimeSpan.FromSeconds(2.5), c.Token);
                    string expired = await FetchAsync(http, shortLived, port, c.Token);
                    Check.True(expired.StartsWith("403 ", StringComparison.Ordinal) && expired.Contains("Request has expired", StringComparison.Ordinal), "an expired presigned URL gets 403 Request has expired: " + expired);

                    Ok(await AwsAtAsync(c, port, "when_required", "s3", "rb", "s3://" + bucket, "--force"), "s3 rb on the strict node");
                }
            });

            add("T-EXT-75", "aws: get-object and head-object with --if-none-match, --if-match, --if-modified-since, and --if-unmodified-since get 304 and 412 (also on a range and a version), and a second s3 sync in either direction transfers nothing (S12)", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                c.WriteFile("c.txt", Encoding.ASCII.GetBytes("conditional reads over the aws cli\n"));
                string etag = Str(Json((await AwsOkAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "c.txt", "--body", "c.txt")).Output, "put-object"), "ETag");
                JsonElement head = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "c.txt")).Output, "head-object");
                string lastModified = Str(head, "LastModified");
                string other = "\"0123456789abcdef0123456789abcdef\"";

                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "c.txt", "--if-none-match", etag, "c.out"), "304", "get-object --if-none-match the ETag");
                AwsRefused(await AwsAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "c.txt", "--if-none-match", etag), "304", "head-object --if-none-match the ETag");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "c.txt", "--if-modified-since", lastModified, "c.out"), "304", "get-object --if-modified-since Last-Modified");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "c.txt", "--if-match", other, "c.out"), "PreconditionFailed", "get-object --if-match another ETag");
                AwsRefused(await AwsAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "c.txt", "--if-match", other), "412", "head-object --if-match another ETag");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "c.txt", "--if-unmodified-since", "2000-01-01T00:00:00Z", "c.out"), "PreconditionFailed", "get-object --if-unmodified-since 2000");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "c.txt", "--range", "bytes=0-3", "--if-none-match", etag, "c.out"), "304", "a ranged get-object --if-none-match the ETag");
                Ok(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "c.txt", "--if-match", etag, "--if-unmodified-since", "2000-01-01T00:00:00Z", "c.out"), "get-object: a true --if-match overrides a false --if-unmodified-since");
                Same("conditional reads over the aws cli\n", Encoding.ASCII.GetString(c.ReadFile("c.out")), "the body of the read whose conditions hold");
                Ok(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "c.txt", "--if-none-match", other, "--if-modified-since", "2098-01-01T00:00:00Z", "c.out"), "get-object: a true --if-none-match overrides a false --if-modified-since");

                // A version: its own ETag decides.
                Ok(await AwsAsync(c, "s3api", "put-bucket-versioning", "--bucket", bucket, "--versioning-configuration", "Status=Enabled"), "put-bucket-versioning Enabled");
                JsonElement v1 = Json((await AwsOkAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "v.txt", "--body", "c.txt")).Output, "put-object v1");
                c.WriteFile("v2.txt", Encoding.ASCII.GetBytes("version two\n"));
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "v.txt", "--body", "v2.txt"), "put-object v2");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "v.txt", "--version-id", Str(v1, "VersionId"), "--if-none-match", Str(v1, "ETag"), "v.out"), "304", "get-object --version-id v1 --if-none-match v1's ETag");
                Ok(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "v.txt", "--version-id", Str(v1, "VersionId"), "--if-match", Str(v1, "ETag"), "v.out"), "get-object --version-id v1 --if-match v1's ETag");

                // s3 sync: a second run in either direction finds nothing to transfer.
                c.WriteFile(Path.Combine("up", "a.txt"), Encoding.ASCII.GetBytes("a\n"));
                c.WriteFile(Path.Combine("up", "sub", "b.txt"), Encoding.ASCII.GetBytes("bb\n"));
                string up = Path.Combine(c.Work, "up");
                string down = Path.Combine(c.Work, "down");
                Check.True((await AwsOkAsync(c, "s3", "sync", up, "s3://" + bucket + "/tree/", "--no-progress")).Output.Contains("upload:", StringComparison.Ordinal), "the first sync up uploads");
                Same(String.Empty, (await AwsOkAsync(c, "s3", "sync", up, "s3://" + bucket + "/tree/", "--no-progress")).Output, "a second sync up transfers nothing");
                Check.True((await AwsOkAsync(c, "s3", "sync", "s3://" + bucket + "/tree/", down, "--no-progress")).Output.Contains("download:", StringComparison.Ordinal), "the first sync down downloads");
                Same(String.Empty, (await AwsOkAsync(c, "s3", "sync", "s3://" + bucket + "/tree/", down, "--no-progress")).Output, "a second sync down transfers nothing");
                Same("bb\n", Encoding.ASCII.GetString(c.ReadFile(Path.Combine("down", "sub", "b.txt"))), "sync down round trip");

                await DropVersionedAsync(c, bucket);
            });

            add("T-EXT-92", "aws: put-object, copy-object, complete-multipart-upload, and delete-object with --if-none-match * and --if-match get 412 PreconditionFailed or 404 NoSuchKey and change nothing, or write when the condition holds, on a node with S3.AllowAnonymous false (S13)", aws, async c =>
            {
                await using (RestTestServer strict = await RestTestServer.StartAsync(c.Target, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = ExternalClientServer.AccessKey;
                    s.S3.StaticSecretKey = ExternalClientServer.SecretKey;
                }, c.Token))
                {
                    int port = new Uri(strict.S3ServiceUrl ?? throw new InvalidOperationException("S3 is not enabled")).Port;
                    string bucket = c.Unique("awscw");
                    string other = "\"0123456789abcdef0123456789abcdef\"";
                    Ok(await AwsAtAsync(c, port, "when_required", "s3", "mb", "s3://" + bucket), "s3 mb");
                    c.WriteFile("a.txt", Encoding.ASCII.GetBytes("first\n"));
                    c.WriteFile("b.txt", Encoding.ASCII.GetBytes("second\n"));

                    // put-object
                    string e1 = Str(Json((await AwsAtAsync(c, port, "when_required", "s3api", "put-object", "--bucket", bucket, "--key", "k", "--body", "a.txt", "--if-none-match", "*")).Output, "put-object --if-none-match * on a missing key"), "ETag");
                    AwsRefused(await AwsAtAsync(c, port, "when_required", "s3api", "put-object", "--bucket", bucket, "--key", "k", "--body", "b.txt", "--if-none-match", "*"), "PreconditionFailed", "put-object --if-none-match * on an existing key");
                    AwsRefused(await AwsAtAsync(c, port, "when_required", "s3api", "put-object", "--bucket", bucket, "--key", "k", "--body", "b.txt", "--if-match", other), "PreconditionFailed", "put-object --if-match a stale ETag");
                    AwsRefused(await AwsAtAsync(c, port, "when_required", "s3api", "put-object", "--bucket", bucket, "--key", "missing", "--body", "b.txt", "--if-match", e1), "NoSuchKey", "put-object --if-match on a missing key");
                    Ok(await AwsAtAsync(c, port, "when_required", "s3api", "get-object", "--bucket", bucket, "--key", "k", "k.out"), "get-object");
                    Same("first\n", Encoding.ASCII.GetString(c.ReadFile("k.out")), "the refused writes changed nothing");
                    string e2 = Str(Json((await AwsAtAsync(c, port, "when_required", "s3api", "put-object", "--bucket", bucket, "--key", "k", "--body", "b.txt", "--if-match", e1)).Output, "put-object --if-match the ETag"), "ETag");

                    // copy-object: the destination's conditions
                    AwsRefused(await AwsAtAsync(c, port, "when_required", "s3api", "copy-object", "--bucket", bucket, "--key", "k", "--copy-source", bucket + "/k", "--metadata-directive", "REPLACE", "--if-none-match", "*"), "PreconditionFailed", "copy-object --if-none-match * onto an existing key");
                    AwsRefused(await AwsAtAsync(c, port, "when_required", "s3api", "copy-object", "--bucket", bucket, "--key", "k", "--copy-source", bucket + "/k", "--metadata-directive", "REPLACE", "--if-match", e1), "PreconditionFailed", "copy-object --if-match a stale destination ETag");
                    Ok(await AwsAtAsync(c, port, "when_required", "s3api", "copy-object", "--bucket", bucket, "--key", "copy", "--copy-source", bucket + "/k", "--if-none-match", "*"), "copy-object --if-none-match * onto a missing key");

                    // complete-multipart-upload: evaluated at completion; a 412 leaves the upload open
                    string upload = Str(Json((await AwsAtAsync(c, port, "when_required", "s3api", "create-multipart-upload", "--bucket", bucket, "--key", "k")).Output, "create-multipart-upload"), "UploadId");
                    string part = Str(Json((await AwsAtAsync(c, port, "when_required", "s3api", "upload-part", "--bucket", bucket, "--key", "k", "--upload-id", upload, "--part-number", "1", "--body", "a.txt")).Output, "upload-part"), "ETag");
                    string parts = "{\"Parts\":[{\"PartNumber\":1,\"ETag\":" + JsonSerializer.Serialize(part) + "}]}";
                    AwsRefused(await AwsAtAsync(c, port, "when_required", "s3api", "complete-multipart-upload", "--bucket", bucket, "--key", "k", "--upload-id", upload, "--multipart-upload", parts, "--if-none-match", "*"), "PreconditionFailed", "complete-multipart-upload --if-none-match * onto an existing key");
                    Ok(await AwsAtAsync(c, port, "when_required", "s3api", "complete-multipart-upload", "--bucket", bucket, "--key", "k", "--upload-id", upload, "--multipart-upload", parts, "--if-match", e2), "complete-multipart-upload --if-match the ETag, after the 412");

                    // delete-object --if-match
                    string e3 = Str(Json((await AwsAtAsync(c, port, "when_required", "s3api", "head-object", "--bucket", bucket, "--key", "k")).Output, "head-object"), "ETag");
                    AwsRefused(await AwsAtAsync(c, port, "when_required", "s3api", "delete-object", "--bucket", bucket, "--key", "k", "--if-match", e2), "PreconditionFailed", "delete-object --if-match a stale ETag");
                    Ok(await AwsAtAsync(c, port, "when_required", "s3api", "delete-object", "--bucket", bucket, "--key", "k", "--if-match", e3), "delete-object --if-match the ETag");
                    AwsRefused(await AwsAtAsync(c, port, "when_required", "s3api", "head-object", "--bucket", bucket, "--key", "k"), "404", "deleted");

                    Ok(await AwsAtAsync(c, port, "when_required", "s3", "rb", "s3://" + bucket, "--force"), "s3 rb");
                }
            });

            add("T-EXT-93", "AWSSDK.S3 with signed requests (S3.AllowAnonymous false): 32 concurrent PutObject IfNoneMatch * to one key, exactly one wins and the rest get 412 PreconditionFailed or 409 ConditionalRequestConflict; 16 IfMatch compare-and-swap workers lose no increment (S13)", Tools(), async c =>
            {
                await using (RestTestServer strict = await RestTestServer.StartAsync(c.Target, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = ExternalClientServer.AccessKey;
                    s.S3.StaticSecretKey = ExternalClientServer.SecretKey;
                }, c.Token))
                using (Amazon.S3.AmazonS3Client s3 = S3UploadModeCases.DefaultClient(strict.S3ServiceUrl!, ExternalClientServer.AccessKey, ExternalClientServer.SecretKey))
                {
                    string bucket = c.Unique("sdkcw");
                    await s3.PutBucketAsync(bucket, c.Token);
                    List<Task<string>> writers = new List<Task<string>>();
                    for (int i = 0; i < 32; i++)
                    {
                        string body = "writer-" + i;
                        writers.Add(Task.Run(async () =>
                        {
                            try
                            {
                                await s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = bucket, Key = "race", ContentBody = body, IfNoneMatch = "*" }, c.Token);
                                return "won";
                            }
                            catch (Amazon.S3.AmazonS3Exception ex)
                            {
                                return (int)ex.StatusCode + " " + ex.ErrorCode;
                            }
                        }));
                    }
                    string[] outcomes = await Task.WhenAll(writers);
                    int won = 0;
                    foreach (string outcome in outcomes)
                    {
                        if (outcome == "won") { won++; continue; }
                        Check.True(outcome == "412 PreconditionFailed" || outcome == "409 ConditionalRequestConflict", "a losing writer: " + outcome);
                    }
                    Check.Equal(1, won, "exactly one writer won");

                    await s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = bucket, Key = "counter", ContentBody = "0", IfNoneMatch = "*" }, c.Token);
                    List<Task> workers = new List<Task>();
                    for (int w = 0; w < 16; w++)
                    {
                        workers.Add(Task.Run(async () =>
                        {
                            int done = 0;
                            while (done < 4)
                            {
                                string etag;
                                int value;
                                using (Amazon.S3.Model.GetObjectResponse get = await s3.GetObjectAsync(bucket, "counter", c.Token))
                                using (StreamReader reader = new StreamReader(get.ResponseStream))
                                {
                                    value = Int32.Parse(await reader.ReadToEndAsync(c.Token));
                                    etag = get.ETag;
                                }
                                try
                                {
                                    await s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = bucket, Key = "counter", ContentBody = (value + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), IfMatch = etag }, c.Token);
                                    done++;
                                }
                                catch (Amazon.S3.AmazonS3Exception ex) when ((int)ex.StatusCode == 412 || (int)ex.StatusCode == 409)
                                {
                                    // Lost the swap; read again.
                                }
                            }
                        }));
                    }
                    await Task.WhenAll(workers);
                    using (Amazon.S3.Model.GetObjectResponse get = await s3.GetObjectAsync(bucket, "counter", c.Token))
                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                    {
                        Same("64", await reader.ReadToEndAsync(c.Token), "16 workers times 4 increments, none lost");
                    }

                    await s3.DeleteObjectAsync(bucket, "race", c.Token);
                    await s3.DeleteObjectAsync(bucket, "counter", c.Token);
                    await s3.DeleteBucketAsync(bucket, c.Token);
                }
            });

            add("T-EXT-85", "aws: with s3.addressing_style virtual against a node with S3.BaseDomains (S17): s3 mb, cp up and down (multipart too), ls, s3api put-object, get-object, list-objects-v2, presign, and rb, signed and verified; path-style still works", aws, async c =>
            {
                await using (RestTestServer strict = await VirtualHostNodeAsync(c, false).ConfigureAwait(false))
                using (HttpClient http = new HttpClient())
                {
                    int port = new Uri(strict.S3ServiceUrl!).Port;
                    string bucket = c.Unique("awsv");
                    byte[] small = Pattern(10 * 1024 + 3, 85);
                    byte[] large = Pattern(9 * 1024 * 1024 + 7, 86);
                    c.WriteFile("v.bin", small);
                    c.WriteFile("big.bin", large);
                    Same("make_bucket: " + bucket + "\n", (await AwsVirtualAsync(c, port, "s3", "mb", "s3://" + bucket)).Output, "s3 mb (virtual-hosted)");
                    Ok(await AwsVirtualAsync(c, port, "s3", "cp", "v.bin", "s3://" + bucket + "/dir/v.bin", "--no-progress"), "s3 cp up (virtual-hosted)");
                    Ok(await AwsVirtualAsync(c, port, "s3", "cp", "big.bin", "s3://" + bucket + "/big.bin", "--no-progress"), "s3 cp up multipart (virtual-hosted)");
                    Ok(await AwsVirtualAsync(c, port, "s3", "cp", "s3://" + bucket + "/big.bin", "big.out", "--no-progress"), "s3 cp down (virtual-hosted)");
                    SameBytes(large, c.ReadFile("big.out"), "multipart round trip (virtual-hosted)");
                    string ls = (await AwsVirtualAsync(c, port, "s3", "ls", "s3://" + bucket + "/dir/")).Output;
                    Check.True(ls.EndsWith("      10243 v.bin\n", StringComparison.Ordinal), "s3 ls (virtual-hosted): " + ls);

                    Ok(await AwsVirtualAsync(c, port, "s3api", "put-object", "--bucket", bucket, "--key", "a b+c.txt", "--body", "v.bin"), "put-object of a key with a space and a plus (virtual-hosted)");
                    Ok(await AwsVirtualAsync(c, port, "s3api", "get-object", "--bucket", bucket, "--key", "a b+c.txt", "abc.out"), "get-object (virtual-hosted)");
                    SameBytes(small, c.ReadFile("abc.out"), "get-object bytes (virtual-hosted)");
                    Same("a b+c.txt\tbig.bin\tdir/v.bin\n", (await AwsVirtualAsync(c, port, "s3api", "list-objects-v2", "--bucket", bucket, "--query", "Contents[].Key", "--output", "text")).Output, "list-objects-v2 (virtual-hosted)");

                    string url = (await AwsVirtualAsync(c, port, "s3", "presign", "s3://" + bucket + "/dir/v.bin", "--expires-in", "300")).Output.Trim();
                    Check.Equal(bucket + ".s3.localhost", new Uri(url).Host, "s3 presign makes a virtual-hosted URL: " + url);
                    Check.True((await FetchAsync(http, url, port, c.Token)).StartsWith("200 ", StringComparison.Ordinal), "the virtual-hosted presigned GET is served");

                    // Path-style on the same node, by IP address.
                    Ok(await AwsAtAsync(c, port, "when_required", "s3api", "head-object", "--bucket", bucket, "--key", "dir/v.bin"), "path-style head-object on 127.0.0.1");
                    ExternalRunResult removed = await AwsVirtualAsync(c, port, "s3", "rb", "s3://" + bucket, "--force");
                    Ok(removed, "s3 rb --force (virtual-hosted)");
                    Check.True(removed.Output.Contains("remove_bucket: " + bucket + "\n", StringComparison.Ordinal), "s3 rb --force removed the bucket: " + removed.Output);
                }
            });

            add("T-EXT-86", "AWSSDK.S3: at its defaults (virtual-hosted addressing, checksums, trailers) against a node with S3.BaseDomains and S3.AllowAnonymous false, through the loopback resolver (S17)", Tools(), async c =>
            {
                await using (RestTestServer strict = await VirtualHostNodeAsync(c, false).ConfigureAwait(false))
                {
                    int port = new Uri(strict.S3ServiceUrl!).Port;
                    LoopbackHttpClientFactory loopback = new LoopbackHttpClientFactory();
                    Amazon.S3.AmazonS3Config config = new Amazon.S3.AmazonS3Config
                    {
                        ServiceURL = "http://s3.localhost:" + port,
                        ForcePathStyle = false,
                        UseHttp = true,
                        AuthenticationRegion = "us-west-1",
                        MaxErrorRetry = 0,
                        HttpClientFactory = loopback
                    };
                    string bucket = c.Unique("sdkv");
                    using (Amazon.S3.AmazonS3Client s3 = new Amazon.S3.AmazonS3Client(new Amazon.Runtime.BasicAWSCredentials(ExternalClientServer.AccessKey, ExternalClientServer.SecretKey), config))
                    {
                        await S3UploadModeCases.SdkRoundTripAsync(s3, bucket, c.Token).ConfigureAwait(false);
                    }

                    Check.True(loopback.Hosts.Any(h => h.StartsWith(bucket + ".s3.localhost:", StringComparison.Ordinal)), "the SDK addressed the bucket by host: " + String.Join(", ", loopback.Hosts.Distinct()));
                }
            });

            add("T-EXT-87", "boto3: tests/boto3/s3_conformance.py with addressing_style virtual against a node with S3.BaseDomains, through a loopback resolver (S17)", Tools(ExternalToolEnum.Python), async c =>
            {
                await using (RestTestServer node = await VirtualHostNodeAsync(c, false).ConfigureAwait(false))
                {
                    int port = new Uri(node.S3ServiceUrl!).Port;
                    ExternalTool python = await InteropPackages.Boto3Async(c.Token);
                    string script = ClientPins.RepositoryPath("tests", "boto3", "s3_conformance.py") ?? throw new InvalidOperationException("tests/boto3/s3_conformance.py not found");
                    ExternalRunRequest request = new ExternalRunRequest("-I", script, "--endpoint", "http://s3.localhost:" + port, "--addressing", "virtual", "--resolve-loopback", "--work", c.Work);
                    request.Environment["PEPPERX_S3_ACCESS_KEY"] = ExternalClientServer.AccessKey;
                    request.Environment["PEPPERX_S3_SECRET_KEY"] = ExternalClientServer.SecretKey;
                    request.Timeout = TimeSpan.FromMinutes(5);
                    ExternalRunResult result = await python.RunAsync(request, c.Token);
                    Ok(result, "s3_conformance.py --addressing virtual");
                    Check.True(LastLine(result.Output).EndsWith(" passed, 0 failed", StringComparison.Ordinal), "s3_conformance.py summary: " + result.Output);
                }
            });

            add("T-EXT-88", "AWS SDK for JavaScript v3: tests/aws-sdk-js/s3_conformance.mjs with forcePathStyle false against a node with S3.BaseDomains, through a loopback resolver (S17)", Tools(ExternalToolEnum.Node, ExternalToolEnum.Npm), async c =>
            {
                await using (RestTestServer node = await VirtualHostNodeAsync(c, false).ConfigureAwait(false))
                {
                    int port = new Uri(node.S3ServiceUrl!).Port;
                    string dir = await InteropPackages.AwsSdkJsAsync(c.Token);
                    ExternalRunRequest request = new ExternalRunRequest(Path.Combine(dir, "s3_conformance.mjs"), "--endpoint", "http://s3.localhost:" + port, "--addressing", "virtual", "--resolve-loopback");
                    request.WorkDirectory = dir;
                    request.Environment["PEPPERX_S3_ACCESS_KEY"] = ExternalClientServer.AccessKey;
                    request.Environment["PEPPERX_S3_SECRET_KEY"] = ExternalClientServer.SecretKey;
                    request.Timeout = TimeSpan.FromMinutes(5);
                    ExternalRunResult result = await Tool(ExternalToolEnum.Node).RunAsync(request, c.Token);
                    Ok(result, "s3_conformance.mjs --addressing virtual");
                    Check.True(LastLine(result.Output).EndsWith(" passed, 0 failed", StringComparison.Ordinal), "s3_conformance.mjs summary: " + result.Output);
                }
            });

            add("T-EXT-90", "AWSSDK.S3: at its defaults, a 2.25 GiB object (over the 2 GiB a buffered GetObject could hold) is stored from a stream and read back whole with one GetObject, and a range across the 2 GiB mark returns its bytes (S02)", Tools(), async c =>
            {
                await using (RestTestServer node = await LargeObjectNodeAsync(c))
                {
                    Amazon.S3.AmazonS3Config config = new Amazon.S3.AmazonS3Config
                    {
                        ServiceURL = node.S3ServiceUrl,
                        ForcePathStyle = true,
                        UseHttp = true,
                        AuthenticationRegion = "us-west-1",
                        MaxErrorRetry = 0,
                        Timeout = TimeSpan.FromMinutes(10)
                    };
                    using (Amazon.S3.AmazonS3Client s3 = new Amazon.S3.AmazonS3Client(new Amazon.Runtime.BasicAWSCredentials(ExternalClientServer.AccessKey, ExternalClientServer.SecretKey), config))
                    {
                        string bucket = c.Unique("large");
                        await s3.PutBucketAsync(bucket, c.Token);
                        Amazon.S3.Model.PutObjectRequest put = new Amazon.S3.Model.PutObjectRequest { BucketName = bucket, Key = "big", InputStream = new GeneratedStream(LargeObjectBytes) };
                        put.Headers.ContentLength = LargeObjectBytes;
                        await s3.PutObjectAsync(put, c.Token);

                        using (Amazon.S3.Model.GetObjectResponse get = await s3.GetObjectAsync(bucket, "big", c.Token))
                        {
                            Check.Equal(LargeObjectBytes, get.ContentLength, "GetObject ContentLength");
                            Check.Equal(LargeObjectBytes, await S3StreamingGetCases.VerifyPatternAsync(get.ResponseStream, 0, LargeObjectBytes, c.Token), "GetObject returns every byte, in order");
                        }

                        long first = 2L * 1024 * 1024 * 1024 - 4096;
                        long last = first + 8191;
                        using (Amazon.S3.Model.GetObjectResponse range = await s3.GetObjectAsync(new Amazon.S3.Model.GetObjectRequest { BucketName = bucket, Key = "big", ByteRange = new Amazon.S3.Model.ByteRange(first, last) }, c.Token))
                        {
                            Check.Equal("bytes " + first + "-" + last + "/" + LargeObjectBytes, range.ContentRange, "ranged GetObject Content-Range");
                            Check.Equal(8192L, await S3StreamingGetCases.VerifyPatternAsync(range.ResponseStream, first, 8192, c.Token), "ranged GetObject returns the range's bytes");
                        }

                        await s3.DeleteObjectAsync(bucket, "big", c.Token);
                        await s3.DeleteBucketAsync(bucket, c.Token);
                    }
                }
            });

            add("T-EXT-91", "aws: s3api get-object downloads a 2.25 GiB object with one GetObject (s3 cp would split it into ranges), byte for byte (S02)", aws, async c =>
            {
                await using (RestTestServer node = await LargeObjectNodeAsync(c))
                {
                    int port = new Uri(node.S3ServiceUrl!).Port;
                    string bucket = c.Unique("large");
                    string source = Path.Combine(c.Work, "big.bin");
                    using (FileStream file = new FileStream(source, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024))
                    {
                        await new GeneratedStream(LargeObjectBytes).CopyToAsync(file, 1024 * 1024, c.Token);
                    }

                    Ok(await AwsAtAsync(c, port, "when_required", "s3", "mb", "s3://" + bucket), "s3 mb");
                    Ok(await AwsAtAsync(c, port, "when_required", "s3", "cp", "big.bin", "s3://" + bucket + "/big.bin", "--no-progress"), "s3 cp up (multipart)");
                    File.Delete(source);

                    ExternalRunResult get = await AwsAtAsync(c, port, "when_required", "s3api", "get-object", "--bucket", bucket, "--key", "big.bin", "big.out");
                    Ok(get, "s3api get-object of 2.25 GiB");
                    Same(LargeObjectBytes.ToString(System.Globalization.CultureInfo.InvariantCulture), Json(get.Output, "get-object").GetProperty("ContentLength").GetRawText(), "get-object ContentLength");
                    string downloaded = Path.Combine(c.Work, "big.out");
                    using (FileStream file = new FileStream(downloaded, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024))
                    {
                        Check.Equal(LargeObjectBytes, await S3StreamingGetCases.VerifyPatternAsync(file, 0, LargeObjectBytes + 1, c.Token), "the downloaded file is the object, byte for byte");
                    }
                    File.Delete(downloaded);

                    Ok(await AwsAtAsync(c, port, "when_required", "s3", "rb", "s3://" + bucket, "--force"), "s3 rb");
                }
            });

            add("T-EXT-95", "aws: s3api get-object and head-object with --part-number on a 3-part s3 cp upload (206, ContentRange, PartsCount, reassembled byte for byte), a single-part object, a version, and --if-none-match; a part past the last is InvalidPartNumber and --part-number with --range is InvalidRequest (S14)", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                const int Chunk = 8 * 1024 * 1024;
                byte[] data = Pattern(20 * 1024 * 1024, 95);
                c.WriteFile("big.bin", data);
                Ok(await AwsAsync(c, "s3", "cp", "big.bin", "s3://" + bucket + "/big.bin", "--no-progress"), "s3 cp (3 parts of 8, 8, and 4 MiB)");

                JsonElement head = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "big.bin", "--part-number", "1")).Output, "head-object --part-number 1");
                Same("3", head.GetProperty("PartsCount").GetRawText(), "head-object --part-number 1: PartsCount");
                Same(Chunk.ToString(System.Globalization.CultureInfo.InvariantCulture), head.GetProperty("ContentLength").GetRawText(), "head-object --part-number 1: ContentLength");
                Same("bytes 0-" + (Chunk - 1) + "/" + data.Length, Str(head, "ContentRange"), "head-object --part-number 1: ContentRange");
                string etag = Str(head, "ETag");

                using (MemoryStream whole = new MemoryStream())
                {
                    for (int n = 1; n <= 3; n++)
                    {
                        JsonElement get = Json((await AwsOkAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "big.bin", "--part-number", n.ToString(System.Globalization.CultureInfo.InvariantCulture), "part" + n + ".out")).Output, "get-object --part-number " + n);
                        Same("3", get.GetProperty("PartsCount").GetRawText(), "get-object --part-number " + n + ": PartsCount");
                        Same(etag, Str(get, "ETag"), "get-object --part-number " + n + ": the whole object's ETag");
                        long start = (long)(n - 1) * Chunk;
                        long length = Math.Min(Chunk, data.Length - start);
                        Same("bytes " + start + "-" + (start + length - 1) + "/" + data.Length, Str(get, "ContentRange"), "get-object --part-number " + n + ": ContentRange");
                        byte[] part = c.ReadFile("part" + n + ".out");
                        whole.Write(part, 0, part.Length);
                    }
                    SameBytes(data, whole.ToArray(), "the three parts reassemble the object");
                }

                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "big.bin", "--part-number", "4", "x.out"), "InvalidPartNumber", "get-object --part-number 4 of 3");
                AwsRefused(await AwsAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "big.bin", "--part-number", "4"), "416", "head-object --part-number 4 of 3");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "big.bin", "--part-number", "1", "--range", "bytes=0-9", "x.out"), "InvalidRequest", "get-object --part-number with --range");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "big.bin", "--part-number", "2", "--if-none-match", etag, "x.out"), "304", "get-object --part-number 2 --if-none-match the ETag");
                Ok(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "big.bin", "--part-number", "2", "--if-match", etag, "x.out"), "get-object --part-number 2 --if-match the ETag");

                // A single-part object: part 1 is the whole object, with no parts count; part 2 does not exist.
                c.WriteFile("small.txt", Encoding.ASCII.GetBytes("one part only\n"));
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "small.txt", "--body", "small.txt"), "put-object");
                JsonElement single = Json((await AwsOkAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "small.txt", "--part-number", "1", "small.out")).Output, "get-object --part-number 1 of a single-part object");
                Check.False(single.TryGetProperty("PartsCount", out _), "a single-part object reports no PartsCount: " + single.GetRawText());
                Same("bytes 0-13/14", Str(single, "ContentRange"), "a single-part object's part 1 is the whole object");
                Same("one part only\n", Encoding.ASCII.GetString(c.ReadFile("small.out")), "the single part's bytes");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "small.txt", "--part-number", "2", "x.out"), "InvalidPartNumber", "get-object --part-number 2 of a single-part object");

                // A version keeps its own layout.
                Ok(await AwsAsync(c, "s3api", "put-bucket-versioning", "--bucket", bucket, "--versioning-configuration", "Status=Enabled"), "put-bucket-versioning Enabled");
                Ok(await AwsAsync(c, "s3", "cp", "big.bin", "s3://" + bucket + "/v.bin", "--no-progress"), "s3 cp v1 (multipart)");
                string v1 = Str(Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "v.bin")).Output, "head-object v1"), "VersionId");
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "v.bin", "--body", "small.txt"), "put-object v2 (single part)");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "v.bin", "--part-number", "2", "x.out"), "InvalidPartNumber", "part 2 of the current, single-part version");
                JsonElement old = Json((await AwsOkAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "v.bin", "--version-id", v1, "--part-number", "3", "v1p3.out")).Output, "get-object --version-id v1 --part-number 3");
                Same(v1, Str(old, "VersionId"), "the part read names version one");
                SameBytes(data.AsSpan(2 * Chunk).ToArray(), c.ReadFile("v1p3.out"), "version one's part 3");

                await DropVersionedAsync(c, bucket);
            });

            add("T-EXT-96", "AWSSDK.S3: TransferUtility uploads a 3-part object and its part-based download (MultipartDownloadType.PART, the strategy of the AWS SDK for Java v2 transfer manager) reassembles it byte for byte, also for a named version and a single-part object; GetObjectMetadata with PartNumber reports PartsCount (S14)", Tools(), async c =>
            {
                Amazon.S3.AmazonS3Config config = new Amazon.S3.AmazonS3Config
                {
                    ServiceURL = "http://127.0.0.1:" + c.S3Port,
                    ForcePathStyle = true,
                    UseHttp = true,
                    AuthenticationRegion = "us-west-1",
                    MaxErrorRetry = 0
                };
                using (Amazon.S3.AmazonS3Client s3 = new Amazon.S3.AmazonS3Client(new Amazon.Runtime.BasicAWSCredentials(ExternalClientServer.AccessKey, ExternalClientServer.SecretKey), config))
                using (Amazon.S3.Transfer.TransferUtility transfer = new Amazon.S3.Transfer.TransferUtility(s3))
                {
                    string bucket = c.Unique("sdkparts");
                    await s3.PutBucketAsync(bucket, c.Token);
                    await s3.PutBucketVersioningAsync(new Amazon.S3.Model.PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new Amazon.S3.Model.S3BucketVersioningConfig { Status = Amazon.S3.VersionStatus.Enabled } }, c.Token);

                    byte[] data = Pattern(17 * 1024 * 1024 + 11, 96);
                    c.WriteFile("up.bin", data);
                    await transfer.UploadAsync(new Amazon.S3.Transfer.TransferUtilityUploadRequest { BucketName = bucket, Key = "obj", FilePath = Path.Combine(c.Work, "up.bin"), PartSize = 6 * 1024 * 1024 }, c.Token);
                    Amazon.S3.Model.GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new Amazon.S3.Model.GetObjectMetadataRequest { BucketName = bucket, Key = "obj", PartNumber = 1 }, c.Token);
                    Check.Equal(3, head.PartsCount ?? 0, "GetObjectMetadata PartNumber 1: PartsCount");
                    string v1 = head.VersionId;

                    await transfer.DownloadWithResponseAsync(new Amazon.S3.Transfer.TransferUtilityDownloadRequest { BucketName = bucket, Key = "obj", FilePath = Path.Combine(c.Work, "down.bin"), MultipartDownloadType = Amazon.S3.Transfer.MultipartDownloadType.PART }, c.Token);
                    SameBytes(data, c.ReadFile("down.bin"), "part-based download");

                    // Overwrite, then download the first version by its ID, part by part.
                    await s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = bucket, Key = "obj", ContentBody = "version two" }, c.Token);
                    await transfer.DownloadWithResponseAsync(new Amazon.S3.Transfer.TransferUtilityDownloadRequest { BucketName = bucket, Key = "obj", VersionId = v1, FilePath = Path.Combine(c.Work, "v1.bin"), MultipartDownloadType = Amazon.S3.Transfer.MultipartDownloadType.PART }, c.Token);
                    SameBytes(data, c.ReadFile("v1.bin"), "part-based download of version one");
                    await transfer.DownloadWithResponseAsync(new Amazon.S3.Transfer.TransferUtilityDownloadRequest { BucketName = bucket, Key = "obj", FilePath = Path.Combine(c.Work, "v2.bin"), MultipartDownloadType = Amazon.S3.Transfer.MultipartDownloadType.PART }, c.Token);
                    Same("version two", Encoding.ASCII.GetString(c.ReadFile("v2.bin")), "part-based download of a single-part object");

                    Amazon.S3.Model.ListVersionsResponse versions = await s3.ListVersionsAsync(new Amazon.S3.Model.ListVersionsRequest { BucketName = bucket }, c.Token);
                    foreach (Amazon.S3.Model.S3ObjectVersion version in versions.Versions ?? new List<Amazon.S3.Model.S3ObjectVersion>())
                    {
                        await s3.DeleteObjectAsync(new Amazon.S3.Model.DeleteObjectRequest { BucketName = bucket, Key = version.Key, VersionId = version.VersionId }, c.Token);
                    }
                    await s3.DeleteBucketAsync(bucket, c.Token);
                }
            });

            add("T-EXT-101", "aws: answers confirmed against Amazon S3 (S01.4): delete-object with a version ID the key does not have succeeds twice and echoes it, a malformed version ID is InvalidArgument, and complete-multipart-upload returns an absolute Location", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                const string Unknown = "0000000000zzzzzzzzzzzzzzzzzzzzzz";
                c.WriteFile("x.txt", Encoding.ASCII.GetBytes("x"));
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "kept", "--body", "x.txt"), "put kept");
                for (int i = 1; i <= 2; i++)
                {
                    JsonElement nullMissing = Json((await AwsOkAsync(c, "s3api", "delete-object", "--bucket", bucket, "--key", "never", "--version-id", "null")).Output, "delete-object null");
                    Same("null", Str(nullMissing, "VersionId"), "versionId null of a missing key echoed, attempt " + i);
                    JsonElement unknown = Json((await AwsOkAsync(c, "s3api", "delete-object", "--bucket", bucket, "--key", "kept", "--version-id", Unknown)).Output, "delete-object unknown");
                    Same(Unknown, Str(unknown, "VersionId"), "an unknown version ID echoed, attempt " + i);
                }
                Ok(await AwsAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "kept"), "kept is untouched");
                ExternalRunResult malformed = await AwsAsync(c, "s3api", "delete-object", "--bucket", bucket, "--key", "kept", "--version-id", "not-a-version");
                Check.True(malformed.ExitCode != 0 && malformed.Error.Contains("InvalidArgument", StringComparison.Ordinal), "a malformed version ID is InvalidArgument: " + malformed.Describe());

                string uploadId = Str(Json((await AwsOkAsync(c, "s3api", "create-multipart-upload", "--bucket", bucket, "--key", "dir/mp.bin")).Output, "create-multipart-upload"), "UploadId");
                string etag = Str(Json((await AwsOkAsync(c, "s3api", "upload-part", "--bucket", bucket, "--key", "dir/mp.bin", "--upload-id", uploadId, "--part-number", "1", "--body", "x.txt")).Output, "upload-part"), "ETag");
                JsonElement done = Json((await AwsOkAsync(c, "s3api", "complete-multipart-upload", "--bucket", bucket, "--key", "dir/mp.bin", "--upload-id", uploadId, "--multipart-upload", "{\"Parts\":[{\"PartNumber\":1,\"ETag\":" + JsonSerializer.Serialize(etag) + "}]}")).Output, "complete-multipart-upload");
                string location = Str(done, "Location");
                Check.True(location.StartsWith("http://", StringComparison.Ordinal) && location.EndsWith("/" + bucket + "/dir%2Fmp.bin", StringComparison.Ordinal), "an absolute path-style Location: " + location);
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-115", "aws: multipart checksums (S11): s3 cp of 200 MiB (64 MiB on the Memory node, which holds 512 MiB) at the CLI's defaults stores CRC64NVME FULL_OBJECT, and with --checksum-algorithm SHA256 a composite -N; s3api create-multipart-upload with CRC32 COMPOSITE, upload-part, list-parts, complete-multipart-upload with the part checksums, head-object and get-object --part-number report them; a wrong part checksum is InvalidPart", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                byte[] big = Pattern(MultipartChecksumMiB(c) * 1024 * 1024, 115);
                c.WriteFile("big.bin", big);
                string crc64 = PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Crc64Nvme, big);

                // s3 cp at the CLI's defaults (when_supported): CRC64NVME FULL_OBJECT, which the CLI validates on download.
                Ok(await AwsRunAsync(c, true, new string[] { "s3", "cp", "big.bin", "s3://" + bucket + "/default.bin" }), "s3 cp up at defaults");
                JsonElement head = Json((await AwsRunAsync(c, true, new string[] { "s3api", "head-object", "--bucket", bucket, "--key", "default.bin", "--checksum-mode", "ENABLED" })).Output, "head-object default.bin");
                Same(crc64, Str(head, "ChecksumCRC64NVME"), "the combined CRC64NVME is the whole object's");
                Same("FULL_OBJECT", Str(head, "ChecksumType"), "ChecksumType FULL_OBJECT");
                Ok(await AwsRunAsync(c, true, new string[] { "s3", "cp", "s3://" + bucket + "/default.bin", "default.out" }), "s3 cp down at defaults");
                SameBytes(big, c.ReadFile("default.out"), "s3 cp round trip at defaults");

                Ok(await AwsRunAsync(c, true, new string[] { "s3", "cp", "big.bin", "s3://" + bucket + "/sha256.bin", "--checksum-algorithm", "SHA256" }), "s3 cp up with SHA256");
                JsonElement sha = Json((await AwsRunAsync(c, true, new string[] { "s3api", "head-object", "--bucket", bucket, "--key", "sha256.bin", "--checksum-mode", "ENABLED" })).Output, "head-object sha256.bin");
                Check.True(System.Text.RegularExpressions.Regex.IsMatch(Str(sha, "ChecksumSHA256"), "^[A-Za-z0-9+/]{43}=-[0-9]+$"), "a composite SHA256: " + Str(sha, "ChecksumSHA256"));
                Same("COMPOSITE", Str(sha, "ChecksumType"), "ChecksumType COMPOSITE");
                Ok(await AwsRunAsync(c, true, new string[] { "s3", "cp", "s3://" + bucket + "/sha256.bin", "sha256.out" }), "s3 cp down of the composite object");
                SameBytes(big, c.ReadFile("sha256.out"), "s3 cp round trip with SHA256");

                // s3api, part by part, CRC32 COMPOSITE.
                byte[][] parts = new byte[][] { Pattern(5 * 1024 * 1024, 1151), Pattern(1000, 1152) };
                c.WriteFile("p1.bin", parts[0]);
                c.WriteFile("p2.bin", parts[1]);
                JsonElement created = Json((await AwsOkAsync(c, "s3api", "create-multipart-upload", "--bucket", bucket, "--key", "mp.bin", "--checksum-algorithm", "CRC32", "--checksum-type", "COMPOSITE")).Output, "create-multipart-upload");
                string uploadId = Str(created, "UploadId");
                Same("CRC32", Str(created, "ChecksumAlgorithm"), "create-multipart-upload ChecksumAlgorithm");
                Same("COMPOSITE", Str(created, "ChecksumType"), "create-multipart-upload ChecksumType");
                List<string> etags = new List<string>();
                List<string> crcs = new List<string>();
                for (int i = 0; i < parts.Length; i++)
                {
                    string crc = PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Crc32, parts[i]);
                    JsonElement up = Json((await AwsOkAsync(c, "s3api", "upload-part", "--bucket", bucket, "--key", "mp.bin", "--upload-id", uploadId, "--part-number", (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "--body", "p" + (i + 1) + ".bin", "--checksum-crc32", crc)).Output, "upload-part");
                    Same(crc, Str(up, "ChecksumCRC32"), "upload-part " + (i + 1) + " ChecksumCRC32");
                    etags.Add(Str(up, "ETag"));
                    crcs.Add(crc);
                }
                JsonElement listed = Json((await AwsOkAsync(c, "s3api", "list-parts", "--bucket", bucket, "--key", "mp.bin", "--upload-id", uploadId)).Output, "list-parts");
                Same("CRC32", Str(listed, "ChecksumAlgorithm"), "list-parts ChecksumAlgorithm");
                Same("COMPOSITE", Str(listed, "ChecksumType"), "list-parts ChecksumType");
                Same(crcs[1], Str(listed.GetProperty("Parts")[1], "ChecksumCRC32"), "list-parts part 2 ChecksumCRC32");

                string Body(string second) => "{\"Parts\":[{\"PartNumber\":1,\"ETag\":" + JsonSerializer.Serialize(etags[0]) + ",\"ChecksumCRC32\":\"" + crcs[0] + "\"},{\"PartNumber\":2,\"ETag\":" + JsonSerializer.Serialize(etags[1]) + ",\"ChecksumCRC32\":\"" + second + "\"}]}";
                AwsRefused(await AwsAsync(c, "s3api", "complete-multipart-upload", "--bucket", bucket, "--key", "mp.bin", "--upload-id", uploadId, "--multipart-upload", Body(crcs[0])), "InvalidPart", "complete-multipart-upload with a wrong part checksum");
                JsonElement done = Json((await AwsOkAsync(c, "s3api", "complete-multipart-upload", "--bucket", bucket, "--key", "mp.bin", "--upload-id", uploadId, "--multipart-upload", Body(crcs[1]))).Output, "complete-multipart-upload");
                string composite = PepperX.Core.S3.S3MultipartChecksum.Composite(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Crc32, crcs);
                Same(composite, Str(done, "ChecksumCRC32"), "complete-multipart-upload ChecksumCRC32");
                Same("COMPOSITE", Str(done, "ChecksumType"), "complete-multipart-upload ChecksumType");
                Same(composite, Str(Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "mp.bin", "--checksum-mode", "ENABLED")).Output, "head-object mp.bin"), "ChecksumCRC32"), "head-object ChecksumCRC32");
                JsonElement part2 = Json((await AwsOkAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "mp.bin", "--part-number", "2", "--checksum-mode", "ENABLED", "part2.out")).Output, "get-object --part-number 2");
                Same(crcs[1], Str(part2, "ChecksumCRC32"), "get-object --part-number 2 reports part 2's checksum");
                SameBytes(parts[1], c.ReadFile("part2.out"), "part 2's bytes");
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-116", "AWSSDK.S3: multipart checksums (S11): TransferUtility uploads 200 MiB (64 MiB on the Memory node) at its defaults and with SHA256; the checksums are reported, GetObject with ChecksumMode ENABLED validates the download and a part read; a low-level CRC32C FULL_OBJECT upload's combined checksum is the SDK's CRC32C of the whole object", Tools(), async c =>
            {
                Amazon.S3.AmazonS3Config config = new Amazon.S3.AmazonS3Config
                {
                    ServiceURL = "http://127.0.0.1:" + c.S3Port,
                    ForcePathStyle = true,
                    UseHttp = true,
                    AuthenticationRegion = "us-west-1",
                    MaxErrorRetry = 0
                };
                using (Amazon.S3.AmazonS3Client s3 = new Amazon.S3.AmazonS3Client(new Amazon.Runtime.BasicAWSCredentials(ExternalClientServer.AccessKey, ExternalClientServer.SecretKey), config))
                using (Amazon.S3.Transfer.TransferUtility transfer = new Amazon.S3.Transfer.TransferUtility(s3))
                {
                    string bucket = c.Unique("sdkck");
                    await s3.PutBucketAsync(bucket, c.Token);
                    byte[] data = Pattern(MultipartChecksumMiB(c) * 1024 * 1024, 116);
                    c.WriteFile("up.bin", data);

                    foreach (Amazon.S3.ChecksumAlgorithm? algorithm in new Amazon.S3.ChecksumAlgorithm?[] { null, Amazon.S3.ChecksumAlgorithm.SHA256 })
                    {
                        string key = algorithm == null ? "default" : "sha256";
                        Amazon.S3.Transfer.TransferUtilityUploadRequest upload = new Amazon.S3.Transfer.TransferUtilityUploadRequest { BucketName = bucket, Key = key, FilePath = Path.Combine(c.Work, "up.bin"), PartSize = 16 * 1024 * 1024 };
                        if (algorithm != null) upload.ChecksumAlgorithm = algorithm;
                        await transfer.UploadAsync(upload, c.Token);
                        Amazon.S3.Model.GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new Amazon.S3.Model.GetObjectMetadataRequest { BucketName = bucket, Key = key, ChecksumMode = Amazon.S3.ChecksumMode.ENABLED }, c.Token);
                        string? value = head.ChecksumCRC32 ?? head.ChecksumCRC32C ?? head.ChecksumCRC64NVME ?? head.ChecksumSHA1 ?? head.ChecksumSHA256;
                        Check.True(value != null, key + ": a checksum is reported");
                        if (algorithm != null) Check.True(head.ChecksumSHA256 != null && head.ChecksumSHA256.EndsWith("-" + ((MultipartChecksumMiB(c) + 15) / 16), StringComparison.Ordinal), key + ": a composite SHA256 of one part per 16 MiB: " + head.ChecksumSHA256);
                        using (Amazon.S3.Model.GetObjectResponse get = await s3.GetObjectAsync(new Amazon.S3.Model.GetObjectRequest { BucketName = bucket, Key = key, ChecksumMode = Amazon.S3.ChecksumMode.ENABLED }, c.Token))
                        {
                            await get.WriteResponseStreamToFileAsync(Path.Combine(c.Work, key + ".out"), false, c.Token);
                        }
                        SameBytes(data, c.ReadFile(key + ".out"), key + ": validated download");
                        using (Amazon.S3.Model.GetObjectResponse part = await s3.GetObjectAsync(new Amazon.S3.Model.GetObjectRequest { BucketName = bucket, Key = key, PartNumber = 2, ChecksumMode = Amazon.S3.ChecksumMode.ENABLED }, c.Token))
                        using (MemoryStream ms = new MemoryStream())
                        {
                            await part.ResponseStream.CopyToAsync(ms, c.Token);
                            Check.True(ms.ToArray().AsSpan().SequenceEqual(data.AsSpan(16 * 1024 * 1024, 16 * 1024 * 1024)), key + ": part 2 (validated)");
                        }
                    }

                    byte[] small = Pattern(11 * 1024 * 1024 + 7, 1161);
                    Amazon.S3.Model.InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new Amazon.S3.Model.InitiateMultipartUploadRequest { BucketName = bucket, Key = "full", ChecksumAlgorithm = Amazon.S3.ChecksumAlgorithm.CRC32C, ChecksumType = Amazon.S3.ChecksumType.FULL_OBJECT }, c.Token);
                    List<Amazon.S3.Model.PartETag> etags = new List<Amazon.S3.Model.PartETag>();
                    int[] cuts = new int[] { 0, 5 * 1024 * 1024 + 3, small.Length };
                    for (int i = 0; i < 2; i++)
                    {
                        Amazon.S3.Model.UploadPartResponse up = await s3.UploadPartAsync(new Amazon.S3.Model.UploadPartRequest { BucketName = bucket, Key = "full", UploadId = init.UploadId, PartNumber = i + 1, InputStream = new MemoryStream(small, cuts[i], cuts[i + 1] - cuts[i]), ChecksumAlgorithm = Amazon.S3.ChecksumAlgorithm.CRC32C }, c.Token);
                        etags.Add(new Amazon.S3.Model.PartETag(up));
                    }
                    Amazon.S3.Model.CompleteMultipartUploadResponse done = await s3.CompleteMultipartUploadAsync(new Amazon.S3.Model.CompleteMultipartUploadRequest { BucketName = bucket, Key = "full", UploadId = init.UploadId, PartETags = etags }, c.Token);
                    Same(Amazon.Util.CryptoUtilFactory.CryptoInstance.ComputeCRC32CHash(small), done.ChecksumCRC32C, "the combined CRC32C is the SDK's CRC32C of the whole object");
                    Same("FULL_OBJECT", done.ChecksumType?.Value ?? String.Empty, "CompleteMultipartUpload ChecksumType");

                    foreach (string key in new string[] { "default", "sha256", "full" }) await s3.DeleteObjectAsync(bucket, key, c.Token);
                    await s3.DeleteBucketAsync(bucket, c.Token);
                }
            });

            add("T-EXT-117", "boto3: tests/boto3/s3_multipart_checksums.py (S11) with 200 MiB uploads (24 MiB on the Memory node): upload_file at boto3's defaults and with CRC32, SHA1, and SHA256, validated downloads and part reads, and a FULL_OBJECT CRC32 equal to zlib's", Tools(ExternalToolEnum.Python), async c =>
            {
                ExternalTool python = await InteropPackages.Boto3Async(c.Token);
                string script = ClientPins.RepositoryPath("tests", "boto3", "s3_multipart_checksums.py") ?? throw new InvalidOperationException("tests/boto3/s3_multipart_checksums.py not found");
                ExternalRunRequest request = new ExternalRunRequest("-I", script, "--endpoint", "http://127.0.0.1:" + c.S3Port, "--size-mib", ScriptMiB(c));
                request.Environment["PEPPERX_S3_ACCESS_KEY"] = ExternalClientServer.AccessKey;
                request.Environment["PEPPERX_S3_SECRET_KEY"] = ExternalClientServer.SecretKey;
                request.Timeout = TimeSpan.FromMinutes(10);
                ExternalRunResult result = await python.RunAsync(request, c.Token);
                Ok(result, "s3_multipart_checksums.py");
                Check.True(LastLine(result.Output).EndsWith(" passed, 0 failed", StringComparison.Ordinal), "s3_multipart_checksums.py summary: " + result.Output);
            });

            add("T-EXT-118", "AWS SDK for JavaScript v3: tests/aws-sdk-js/s3_multipart_checksums.mjs (S11) with 200 MiB uploads (24 MiB on the Memory node): lib-storage Upload at the SDK's defaults and with each algorithm, low-level FULL_OBJECT CRC32, CRC32C, and CRC64NVME, and SDK-validated downloads and part reads", Tools(ExternalToolEnum.Node, ExternalToolEnum.Npm), async c =>
            {
                string dir = await InteropPackages.AwsSdkJsAsync(c.Token);
                ExternalRunRequest request = new ExternalRunRequest(Path.Combine(dir, "s3_multipart_checksums.mjs"), "--endpoint", "http://127.0.0.1:" + c.S3Port, "--size-mib", ScriptMiB(c));
                request.WorkDirectory = dir;
                request.Environment["PEPPERX_S3_ACCESS_KEY"] = ExternalClientServer.AccessKey;
                request.Environment["PEPPERX_S3_SECRET_KEY"] = ExternalClientServer.SecretKey;
                request.Timeout = TimeSpan.FromMinutes(10);
                ExternalRunResult result = await Tool(ExternalToolEnum.Node).RunAsync(request, c.Token);
                Ok(result, "s3_multipart_checksums.mjs");
                Check.True(LastLine(result.Output).EndsWith(" passed, 0 failed", StringComparison.Ordinal), "s3_multipart_checksums.mjs summary: " + result.Output);
            });
        }

        /// <summary>
        /// S17: a node with <c>S3.BaseDomains</c> <c>s3.localhost</c> and the external client keys, with authentication on
        /// unless <paramref name="anonymous"/>.
        /// </summary>
        private static async Task<RestTestServer> VirtualHostNodeAsync(Ctx c, bool anonymous)
        {
            return await RestTestServer.StartAsync(c.Target, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = anonymous;
                s.S3.StaticAccessKey = ExternalClientServer.AccessKey;
                s.S3.StaticSecretKey = ExternalClientServer.SecretKey;
                s.S3.BaseDomains = new List<string> { "s3.localhost" };
            }, c.Token).ConfigureAwait(false);
        }

        /// <summary>
        /// The AWS CLI with <c>s3.addressing_style = virtual</c> against <c>http://s3.localhost:{port}</c> (S17). The
        /// operating system resolves <c>*.localhost</c> to loopback; the CLI runs natively (T-EXT-85 is skipped for the
        /// docker image, whose resolver has no route to the host for those names).
        /// </summary>
        private static async Task<ExternalRunResult> AwsVirtualAsync(Ctx c, int s3Port, params string[] args)
        {
            ExternalTool aws = Tool(ExternalToolEnum.Aws);
            string config = Path.Combine(c.Work, "aws-config-virtual");
            File.WriteAllText(config, "[default]\ns3 =\n    addressing_style = virtual\n");
            ExternalRunRequest request = new ExternalRunRequest("--endpoint-url", "http://s3.localhost:" + s3Port, "--no-cli-pager", "--output", "json");
            request.Arguments.AddRange(args);
            request.WorkDirectory = c.Work;
            request.Timeout = TimeSpan.FromMinutes(3);
            request.Environment["AWS_ACCESS_KEY_ID"] = ExternalClientServer.AccessKey;
            request.Environment["AWS_SECRET_ACCESS_KEY"] = ExternalClientServer.SecretKey;
            request.Environment["AWS_DEFAULT_REGION"] = "us-west-1";
            request.Environment["AWS_EC2_METADATA_DISABLED"] = "true";
            request.Environment["AWS_PAGER"] = String.Empty;
            request.Environment["AWS_CONFIG_FILE"] = config;
            request.Environment["AWS_SHARED_CREDENTIALS_FILE"] = Path.Combine(c.Work, "aws-credentials-none");
            return await aws.RunAsync(request, c.Token).ConfigureAwait(false);
        }

        /// <summary>
        /// S02: 2.25 GiB, over the 2 GiB a buffered <c>GetObject</c> could hold.
        /// </summary>
        private const long LargeObjectBytes = 2304L * 1024 * 1024;

        /// <summary>
        /// S02: a node of the case's target that takes a <see cref="LargeObjectBytes"/> object (in Memory mode, with room
        /// for it in memory).
        /// </summary>
        /// <summary>
        /// S11: the upload size of T-EXT-115 and T-EXT-116 in MiB: 200, or 64 on the Memory node, whose 512 MiB holds the
        /// staged parts and the objects each case keeps (a full node answers <c>SlowDown</c>).
        /// </summary>
        private static int MultipartChecksumMiB(Ctx c)
        {
            return c.Target == TestTargetEnum.Memory ? 64 : 200;
        }

        /// <summary>
        /// S11: <c>--size-mib</c> for the multipart checksum scripts, which keep every object they upload until the end:
        /// 200, or 24 on the Memory node.
        /// </summary>
        private static string ScriptMiB(Ctx c)
        {
            return c.Target == TestTargetEnum.Memory ? "24" : "200";
        }

        private static Task<RestTestServer> LargeObjectNodeAsync(Ctx c)
        {
            return RestTestServer.StartAsync(c.Target, true, false, false, false, s =>
            {
                if (c.Target == TestTargetEnum.Memory)
                {
                    s.Storage.Memory.MaxMemoryBytes = 6L * 1024 * 1024 * 1024;
                    s.Storage.Memory.MaxObjectBytes = 3L * 1024 * 1024 * 1024;
                }
            }, c.Token);
        }

        private static void AwsRefused(ExternalRunResult result, string code, string label)
        {
            Check.True(result.ExitCode != 0, label + ": refused: " + result.Describe());
            Check.True(result.Error.Contains("(" + code + ")", StringComparison.Ordinal), label + ": " + code + ": " + result.Error);
        }

        /// <summary>
        /// S05: the AWS CLI's own upload modes at its defaults against one S3 port. <c>s3 cp</c> (the CRT transfer
        /// client) sends <c>STREAMING-UNSIGNED-PAYLOAD-TRAILER</c> with a CRC64NVME trailer even over HTTP, and switches
        /// to multipart above 8 MiB; <c>s3api put-object</c> sends a signed body with an <c>x-amz-checksum-crc64nvme</c>
        /// header.
        /// </summary>
        private static async Task AwsDefaultModesAsync(Ctx c, int port)
        {
            string bucket = c.Unique("awsmodes");
            byte[] small = Pattern(100 * 1024 + 9, 62);
            byte[] large = Pattern(9 * 1024 * 1024 + 5, 63);
            c.WriteFile("small.bin", small);
            c.WriteFile("large.bin", large);
            Ok(await AwsAtAsync(c, port, "when_supported", "s3", "mb", "s3://" + bucket), "s3 mb on port " + port);
            Ok(await AwsAtAsync(c, port, "when_supported", "s3", "cp", "small.bin", "s3://" + bucket + "/cp-small.bin", "--no-progress"), "s3 cp up at defaults");
            Ok(await AwsAtAsync(c, port, "when_supported", "s3", "cp", "large.bin", "s3://" + bucket + "/cp-large.bin", "--no-progress"), "s3 cp up at defaults (multipart)");
            ExternalRunResult put = await AwsAtAsync(c, port, "when_supported", "s3api", "put-object", "--bucket", bucket, "--key", "put.bin", "--body", "small.bin");
            Ok(put, "put-object at defaults");
            Same("\"" + Md5Hex(small) + "\"", Str(Json(put.Output, "put-object"), "ETag"), "put-object ETag is the MD5 of the bytes");

            foreach (string key in new string[] { "cp-small.bin", "cp-large.bin", "put.bin" })
            {
                Ok(await AwsAtAsync(c, port, "when_required", "s3", "cp", "s3://" + bucket + "/" + key, key + ".out", "--no-progress"), "s3 cp down " + key);
                SameBytes(key == "cp-large.bin" ? large : small, c.ReadFile(key + ".out"), key + " stored byte for byte (port " + port + ")");
            }

            Ok(await AwsAtAsync(c, port, "when_required", "s3", "rb", "s3://" + bucket, "--force"), "s3 rb");
        }

        /// <summary>
        /// GET a presigned URL from this machine, at 127.0.0.1 and the given port, with the Host the URL was signed for.
        /// Returns the status code, a space, and the body.
        /// </summary>
        private static async Task<string> FetchAsync(HttpClient http, string url, int port, System.Threading.CancellationToken token)
        {
            Uri signed = new Uri(url);
            UriBuilder local = new UriBuilder(signed);
            local.Host = "127.0.0.1";
            local.Port = port;
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, local.Uri))
            {
                request.Headers.Host = signed.Authority;
                using (HttpResponseMessage response = await http.SendAsync(request, token).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    return ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + body;
                }
            }
        }

        private static Task<ExternalRunResult> AwsAsync(Ctx c, params string[] args)
        {
            return AwsAtAsync(c, c.S3Port, "when_required", args);
        }

        // With checksumDefaults false the CLI sends checksums only when an operation requires one (how the T-EXT cases
        // have always run it); with true it runs at its own defaults, which add a CRC64NVME checksum to every upload
        // (S3_IMPROVEMENTS_PLAN.md S01, S05, S10).
        private static Task<ExternalRunResult> AwsRunAsync(Ctx c, bool checksumDefaults, string[] args)
        {
            return AwsAtAsync(c, c.S3Port, checksumDefaults ? "when_supported" : "when_required", args);
        }

        /// <summary>
        /// Run the AWS CLI against an S3 port with the given checksum settings (<c>when_required</c>, or
        /// <c>when_supported</c>, the CLI's default, which sends CRC checksums and <c>aws-chunked</c> trailers).
        /// </summary>
        private static async Task<ExternalRunResult> AwsAtAsync(Ctx c, int s3Port, string checksums, params string[] args)
        {
            ExternalTool aws = Tool(ExternalToolEnum.Aws);
            ExternalRunRequest request = new ExternalRunRequest("--endpoint-url", "http://" + aws.ServerHost + ":" + s3Port, "--no-cli-pager", "--output", "json");
            request.Arguments.AddRange(args);
            request.WorkDirectory = c.Work;
            request.Timeout = TimeSpan.FromMinutes(3);
            request.Environment["AWS_ACCESS_KEY_ID"] = ExternalClientServer.AccessKey;
            request.Environment["AWS_SECRET_ACCESS_KEY"] = ExternalClientServer.SecretKey;
            request.Environment["AWS_DEFAULT_REGION"] = "us-west-1";
            request.Environment["AWS_EC2_METADATA_DISABLED"] = "true";
            request.Environment["AWS_REQUEST_CHECKSUM_CALCULATION"] = checksums;
            request.Environment["AWS_RESPONSE_CHECKSUM_VALIDATION"] = checksums;
            request.Environment["AWS_PAGER"] = String.Empty;
            // Keep the user's own profiles out of the run.
            request.Environment["AWS_CONFIG_FILE"] = Path.Combine(c.Work, "aws-config-none");
            request.Environment["AWS_SHARED_CREDENTIALS_FILE"] = Path.Combine(c.Work, "aws-credentials-none");
            if (aws.Mode == ExternalToolModeEnum.Docker)
            {
                request.Environment["AWS_CONFIG_FILE"] = "/work/aws-config-none";
                request.Environment["AWS_SHARED_CREDENTIALS_FILE"] = "/work/aws-credentials-none";
            }
            return await aws.RunAsync(request, c.Token).ConfigureAwait(false);
        }

        private static async Task<ExternalRunResult> AwsOkAsync(Ctx c, params string[] args)
        {
            ExternalRunResult result = await AwsAsync(c, args).ConfigureAwait(false);
            Ok(result, "aws " + String.Join(" ", args));
            return result;
        }

        private static async Task<string> AwsBucketAsync(Ctx c)
        {
            string bucket = c.Unique("aws");
            await AwsOkAsync(c, "s3", "mb", "s3://" + bucket).ConfigureAwait(false);
            return bucket;
        }

        private static async Task AwsDropAsync(Ctx c, string bucket)
        {
            await AwsOkAsync(c, "s3", "rb", "s3://" + bucket, "--force").ConfigureAwait(false);
        }

        private static string Compact(string json)
        {
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                return JsonSerializer.Serialize(doc.RootElement);
            }
        }

        #endregion

        #region MinIO-Client

        private static void AddMcCases(Action<string, string, ExternalToolEnum[], Func<Ctx, Task>> add)
        {
            ExternalToolEnum[] mc = Tools(ExternalToolEnum.Mc);

            add("T-EXT-10", "mc: mb, ls lists the bucket, rb", mc, async c =>
            {
                string bucket = c.Unique("mcb");
                Same("Bucket created successfully `px/" + bucket + "`.\n", (await McOkAsync(c, "mb", "px/" + bucket)).Output, "mc mb");
                List<JsonElement> listed = JsonLines((await McOkAsync(c, "--json", "ls", "px")).Output).Where(e => Str(e, "key") == bucket + "/").ToList();
                Check.Equal(1, listed.Count, "mc ls lists the bucket once");
                Same("folder", Str(listed[0], "type"), "a bucket is a folder");
                Same("Removed `px/" + bucket + "` successfully.\n", (await McOkAsync(c, "rb", "px/" + bucket)).Output, "mc rb");
                Check.Equal(0, JsonLines((await McOkAsync(c, "--json", "ls", "px")).Output).Count(e => Str(e, "key") == bucket + "/"), "gone after rb");
            });

            add("T-EXT-11", "mc: cp up and down and cat, byte for byte", mc, async c =>
            {
                string bucket = await McBucketAsync(c);
                byte[] data = Pattern(64 * 1024 + 3, 11);
                c.WriteFile("data.bin", data);
                JsonElement up = JsonLines((await McOkAsync(c, "--json", "cp", "data.bin", "px/" + bucket + "/d/data.bin")).Output)[0];
                Same("success", Str(up, "status"), "cp status");
                Same(data.Length.ToString(), Str(up, "size"), "cp size");
                Ok(await McAsync(c, "cp", "px/" + bucket + "/d/data.bin", "back.bin"), "mc cp down");
                SameBytes(data, c.ReadFile("back.bin"), "downloaded bytes");
                SameBytes(data, (await McOkAsync(c, "cat", "px/" + bucket + "/d/data.bin")).OutputBytes, "mc cat");
                await McDropAsync(c, bucket);
            });

            add("T-EXT-12", "mc: stat reports size, ETag, type, content type, and the value type metadata", mc, async c =>
            {
                string bucket = await McBucketAsync(c);
                byte[] data = Encoding.UTF8.GetBytes("stat me");
                c.WriteFile("s.txt", data);
                Ok(await McAsync(c, "cp", "--attr", "Content-Type=text/x-stat", "s.txt", "px/" + bucket + "/s.txt"), "mc cp with a content type");
                JsonElement stat = JsonLines((await McOkAsync(c, "--json", "stat", "px/" + bucket + "/s.txt")).Output)[0];
                Same("s.txt", Str(stat, "name"), "name");
                Same("7", Str(stat, "size"), "size");
                Same(Md5Hex(data), Str(stat, "etag"), "etag");
                Same("file", Str(stat, "type"), "type");
                Same("text/x-stat", Str(stat.GetProperty("metadata"), "Content-Type"), "Content-Type");
                Same("String", Str(stat.GetProperty("metadata"), "X-Amz-Meta-Pepperx-Value-Type"), "value type metadata");
                await McDropAsync(c, bucket);
            });

            add("T-EXT-13", "mc: ls --recursive lists every key with its size and ETag", mc, async c =>
            {
                string bucket = await McBucketAsync(c);
                Dictionary<string, byte[]> files = new Dictionary<string, byte[]>
                {
                    { "a.txt", Encoding.ASCII.GetBytes("a") },
                    { "dir/b.txt", Encoding.ASCII.GetBytes("bb") },
                    { "dir/sub/c.txt", Encoding.ASCII.GetBytes("ccc") }
                };
                foreach (KeyValuePair<string, byte[]> file in files)
                {
                    c.WriteFile(file.Key, file.Value);
                    Ok(await McAsync(c, "cp", file.Key, "px/" + bucket + "/" + file.Key), "mc cp " + file.Key);
                }
                List<string> listed = JsonLines((await McOkAsync(c, "--json", "ls", "--recursive", "px/" + bucket)).Output)
                    .Select(e => Str(e, "key") + " " + Str(e, "size") + " " + Str(e, "etag")).ToList();
                List<string> expected = files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Key + " " + f.Value.Length + " " + Md5Hex(f.Value)).ToList();
                Same(String.Join("\n", expected), String.Join("\n", listed), "ls --recursive");
                await McDropAsync(c, bucket);
            });

            add("T-EXT-14", "mc: mirror a directory up and back down", mc, async c =>
            {
                string bucket = await McBucketAsync(c);
                Dictionary<string, byte[]> files = new Dictionary<string, byte[]>
                {
                    { "up/one.txt", Encoding.ASCII.GetBytes("one") },
                    { "up/nested/two.bin", Pattern(9000, 14) },
                    { "up/nested/deeper/three.txt", Encoding.ASCII.GetBytes("three") }
                };
                foreach (KeyValuePair<string, byte[]> file in files) c.WriteFile(file.Key, file.Value);
                Ok(await McAsync(c, "mirror", "up", "px/" + bucket + "/m"), "mc mirror up");
                List<string> listed = JsonLines((await McOkAsync(c, "--json", "ls", "--recursive", "px/" + bucket)).Output).Select(e => Str(e, "key")).ToList();
                Same("m/nested/deeper/three.txt\nm/nested/two.bin\nm/one.txt", String.Join("\n", listed), "mirrored keys");
                // Down from the bucket root: mirroring from a prefix needs a delimiter listing, which PepperX does not
                // implement yet (see the M20 Progress Log entry).
                Ok(await McAsync(c, "mirror", "px/" + bucket, "down"), "mc mirror down");
                foreach (KeyValuePair<string, byte[]> file in files) SameBytes(file.Value, c.ReadFile("down/m" + file.Key.Substring(2)), "mirrored back " + file.Key);
                await McDropAsync(c, bucket);
            });

            add("T-EXT-15", "mc: a server-side cp across buckets keeps the bytes and the ETag", mc, async c =>
            {
                string bucket = await McBucketAsync(c);
                string other = await McBucketAsync(c);
                byte[] data = Pattern(40000, 15);
                c.WriteFile("src.bin", data);
                Ok(await McAsync(c, "cp", "src.bin", "px/" + bucket + "/src.bin"), "mc cp up");
                Ok(await McAsync(c, "cp", "px/" + bucket + "/src.bin", "px/" + other + "/copy.bin"), "mc cp server-side");
                SameBytes(data, (await McOkAsync(c, "cat", "px/" + other + "/copy.bin")).OutputBytes, "copied bytes");
                Same(Md5Hex(data), Str(JsonLines((await McOkAsync(c, "--json", "stat", "px/" + other + "/copy.bin")).Output)[0], "etag"), "copy ETag");
                await McDropAsync(c, bucket);
                await McDropAsync(c, other);
            });

            add("T-EXT-16", "mc: rm --recursive --force empties a prefix and leaves the rest", mc, async c =>
            {
                string bucket = await McBucketAsync(c);
                c.WriteFile("f.txt", Encoding.ASCII.GetBytes("f"));
                foreach (string key in new string[] { "gone/1.txt", "gone/2.txt", "gone/sub/3.txt", "kept.txt" }) Ok(await McAsync(c, "cp", "f.txt", "px/" + bucket + "/" + key), "mc cp " + key);
                List<string> removed = JsonLines((await McOkAsync(c, "--json", "rm", "--recursive", "--force", "px/" + bucket + "/gone/")).Output).Select(e => Str(e, "key")).OrderBy(k => k, StringComparer.Ordinal).ToList();
                Check.Equal(3, removed.Count, "three objects removed: " + String.Join(",", removed));
                List<string> left = JsonLines((await McOkAsync(c, "--json", "ls", "--recursive", "px/" + bucket)).Output).Select(e => Str(e, "key")).ToList();
                Same("kept.txt", String.Join("\n", left), "only kept.txt is left");
                await McDropAsync(c, bucket);
            });
        }

        private static async Task<ExternalRunResult> McAsync(Ctx c, params string[] args)
        {
            ExternalTool mc = Tool(ExternalToolEnum.Mc);
            ExternalRunRequest request = new ExternalRunRequest(args);
            request.WorkDirectory = c.Work;
            request.Timeout = TimeSpan.FromMinutes(3);
            // The alias lives in the environment, credentials included, so they are on no command line.
            request.Environment["MC_HOST_px"] = "http://" + ExternalClientServer.AccessKey + ":" + ExternalClientServer.SecretKey + "@" + mc.ServerHost + ":" + c.S3Port;
            return await mc.RunAsync(request, c.Token).ConfigureAwait(false);
        }

        private static async Task<ExternalRunResult> McOkAsync(Ctx c, params string[] args)
        {
            ExternalRunResult result = await McAsync(c, args).ConfigureAwait(false);
            Ok(result, "mc " + String.Join(" ", args));
            return result;
        }

        private static async Task<string> McBucketAsync(Ctx c)
        {
            string bucket = c.Unique("mc");
            await McOkAsync(c, "mb", "px/" + bucket).ConfigureAwait(false);
            return bucket;
        }

        private static async Task McDropAsync(Ctx c, string bucket)
        {
            await McOkAsync(c, "rb", "--force", "px/" + bucket).ConfigureAwait(false);
        }

        private static List<JsonElement> JsonLines(string output)
        {
            List<JsonElement> lines = new List<JsonElement>();
            foreach (string line in output.Split('\n'))
            {
                if (line.Trim().Length == 0) continue;
                lines.Add(Json(line, "a JSON line"));
            }
            return lines;
        }

        #endregion

        #region S3-Conformance-Baseline

        // S3_IMPROVEMENTS_PLAN.md S01: the client matrix at today's behavior. A check named for an item (S03, S08, ...)
        // asserts what the node does today for that item's gap; the item flips it to the Amazon S3 behavior.
        private static void AddS3BaselineCases(Action<string, string, ExternalToolEnum[], Func<Ctx, Task>> add)
        {
            ExternalToolEnum[] aws = Tools(ExternalToolEnum.Aws);

            add("T-EXT-62", "aws at its default checksum settings (CRC64NVME): put-object, s3 cp of 20 MiB up and down, byte for byte", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                byte[] small = Encoding.ASCII.GetBytes("default checksums\n");
                byte[] big = Pattern(20 * 1024 * 1024, 62);
                c.WriteFile("small.txt", small);
                c.WriteFile("big.bin", big);
                Ok(await AwsRunAsync(c, true, new string[] { "s3api", "put-object", "--bucket", bucket, "--key", "small.txt", "--body", "small.txt" }), "put-object at defaults");
                Ok(await AwsRunAsync(c, true, new string[] { "s3api", "get-object", "--bucket", bucket, "--key", "small.txt", "small.out" }), "get-object at defaults");
                SameBytes(small, c.ReadFile("small.out"), "put-object round trip");
                Ok(await AwsRunAsync(c, true, new string[] { "s3", "cp", "big.bin", "s3://" + bucket + "/big.bin" }), "s3 cp up at defaults");
                Ok(await AwsRunAsync(c, true, new string[] { "s3", "cp", "s3://" + bucket + "/big.bin", "big.out" }), "s3 cp down at defaults");
                SameBytes(big, c.ReadFile("big.out"), "s3 cp round trip");
                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-63", "aws: the S08, S10, S12, S13, S14, S15, and S16 checks of the S3_IMPROVEMENTS_PLAN.md items that flipped them", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                c.WriteFile("x.txt", Encoding.ASCII.GetBytes("x"));

                // S12 (flipped): a matching --if-none-match is 304 (T-EXT-75 covers the rest). S13 (flipped): a write
                // condition that does not hold is 412 (T-EXT-92 covers the rest).
                string etag = Str(Json((await AwsOkAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "k", "--body", "x.txt")).Output, "put-object"), "ETag");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "k", "--if-none-match", etag, "k.out"), "304", "S12: get-object with a matching --if-none-match");
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "k", "--body", "x.txt", "--if-none-match", "*"), "PreconditionFailed", "S13: put-object --if-none-match * over an existing key");

                // S08 (flipped): user metadata and content headers are stored and returned.
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "m", "--body", "x.txt", "--metadata", "color=blue", "--content-disposition", "attachment"), "S08: put-object with metadata");
                JsonElement head = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "m")).Output, "head-object");
                Same("{\"pepperx-value-type\":\"String\",\"color\":\"blue\"}", Compact(head.GetProperty("Metadata").GetRawText()), "S08: user metadata and the value type metadata");
                Same("attachment", Str(head, "ContentDisposition"), "S08: ContentDisposition");

                // S10 (flipped): a wrong checksum is refused; the right one is stored and returned (T-EXT-80 covers the rest).
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "ck", "--body", "x.txt", "--checksum-crc32", "AAAAAA=="), "BadDigest", "S10: put-object with a wrong --checksum-crc32");
                string crc = PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Crc32, Encoding.ASCII.GetBytes("x"));
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "ck", "--body", "x.txt", "--checksum-crc32", crc), "S10: put-object with the right --checksum-crc32");
                JsonElement checksummed = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "ck", "--checksum-mode", "ENABLED")).Output, "head-object --checksum-mode");
                Same(crc, Str(checksummed, "ChecksumCRC32"), "S10: ChecksumCRC32");

                // S15 (done): encryption and a storage class other than STANDARD are refused; STANDARD is stored and reported.
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "sse", "--body", "x.txt", "--server-side-encryption", "aws:kms", "--storage-class", "GLACIER"), "NotImplemented", "S15: put-object with aws:kms");
                AwsRefused(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "sse", "--body", "x.txt", "--storage-class", "GLACIER"), "InvalidStorageClass", "S15: put-object with GLACIER");
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "sse", "--body", "x.txt", "--storage-class", "STANDARD"), "S15: put-object with STANDARD succeeds");
                Same("STANDARD", Str(Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "sse")).Output, "head-object"), "StorageClass"), "S15: reported as STANDARD");

                // S16 (flipped): the ACL read is the owner with FULL_CONTROL (T-EXT-73 covers the rest).
                Same("FULL_CONTROL\n", (await AwsOkAsync(c, "s3api", "get-bucket-acl", "--bucket", bucket, "--query", "Grants[0].Permission", "--output", "text")).Output, "S16: get-bucket-acl is FULL_CONTROL");

                // S14 (flipped): part 1 of a single-part object is the whole object, with no PartsCount; part 2 does not exist
                // (T-EXT-95 covers multipart objects).
                JsonElement part = Json((await AwsOkAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "k", "--part-number", "1")).Output, "head-object --part-number");
                Check.False(part.TryGetProperty("PartsCount", out JsonElement _), "S14: no PartsCount for a single-part object");
                Same("bytes 0-0/1", Str(part, "ContentRange"), "S14: part 1 is the whole object");
                AwsRefused(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "k", "--part-number", "2", "k.out"), "InvalidPartNumber", "S14: get-object --part-number 2 of a single-part object");

                await AwsDropAsync(c, bucket);
            });

            add("T-EXT-64", "boto3: tests/boto3/s3_conformance.py at boto3's default settings", Tools(ExternalToolEnum.Python), async c =>
            {
                ExternalTool python = await InteropPackages.Boto3Async(c.Token);
                string script = ClientPins.RepositoryPath("tests", "boto3", "s3_conformance.py") ?? throw new InvalidOperationException("tests/boto3/s3_conformance.py not found");
                ExternalRunRequest request = new ExternalRunRequest("-I", script, "--endpoint", "http://127.0.0.1:" + c.S3Port, "--work", c.Work);
                request.Environment["PEPPERX_S3_ACCESS_KEY"] = ExternalClientServer.AccessKey;
                request.Environment["PEPPERX_S3_SECRET_KEY"] = ExternalClientServer.SecretKey;
                request.Timeout = TimeSpan.FromMinutes(5);
                ExternalRunResult result = await python.RunAsync(request, c.Token);
                Ok(result, "s3_conformance.py");
                Check.True(LastLine(result.Output).EndsWith(" passed, 0 failed", StringComparison.Ordinal), "s3_conformance.py summary: " + result.Output);
            });

            add("T-EXT-65", "AWS SDK for JavaScript v3: tests/aws-sdk-js/s3_conformance.mjs at the SDK's default settings", Tools(ExternalToolEnum.Node, ExternalToolEnum.Npm), async c =>
            {
                string dir = await InteropPackages.AwsSdkJsAsync(c.Token);
                ExternalRunRequest request = new ExternalRunRequest(Path.Combine(dir, "s3_conformance.mjs"), "--endpoint", "http://127.0.0.1:" + c.S3Port);
                request.WorkDirectory = dir;
                request.Environment["PEPPERX_S3_ACCESS_KEY"] = ExternalClientServer.AccessKey;
                request.Environment["PEPPERX_S3_SECRET_KEY"] = ExternalClientServer.SecretKey;
                request.Timeout = TimeSpan.FromMinutes(5);
                ExternalRunResult result = await Tool(ExternalToolEnum.Node).RunAsync(request, c.Token);
                Ok(result, "s3_conformance.mjs");
                Check.True(LastLine(result.Output).EndsWith(" passed, 0 failed", StringComparison.Ordinal), "s3_conformance.mjs summary: " + result.Output);
            });

            add("T-EXT-66", "rclone: mkdir, copyto, cat, copy, check, sync back, deletefile, purge; it keeps a file's mtime (S08)", Tools(ExternalToolEnum.Rclone), async c =>
            {
                string bucket = c.Unique("rclone");
                byte[] big = Pattern(20 * 1024 * 1024, 66);
                c.WriteFile("a.txt", Encoding.ASCII.GetBytes("hello rclone\n"));
                c.WriteFile("dir/one.txt", Encoding.ASCII.GetBytes("one\n"));
                c.WriteFile("dir/sub/two.txt", Encoding.ASCII.GetBytes("two\n"));
                c.WriteFile("big.bin", big);
                File.SetLastWriteTimeUtc(Path.Combine(c.Work, "a.txt"), new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc));

                Ok(await RcloneAsync(c, "mkdir", "px:" + bucket), "rclone mkdir");
                Ok(await RcloneAsync(c, "copyto", "a.txt", "px:" + bucket + "/a.txt"), "rclone copyto");
                Same("hello rclone\n", (await RcloneOkAsync(c, "cat", "px:" + bucket + "/a.txt")).Output, "rclone cat");
                Ok(await RcloneAsync(c, "copy", "dir", "px:" + bucket + "/dir"), "rclone copy");
                Ok(await RcloneAsync(c, "copyto", "big.bin", "px:" + bucket + "/big.bin"), "rclone copyto of 20 MiB (multipart)");
                Ok(await RcloneAsync(c, "check", "dir", "px:" + bucket + "/dir"), "rclone check");
                Ok(await RcloneAsync(c, "sync", "px:" + bucket + "/dir", "back"), "rclone sync back");
                Same("two\n", Encoding.ASCII.GetString(c.ReadFile("back/sub/two.txt")), "rclone sync back bytes");
                Ok(await RcloneAsync(c, "copyto", "px:" + bucket + "/big.bin", "big.out"), "rclone copyto down");
                SameBytes(big, c.ReadFile("big.out"), "rclone 20 MiB round trip");

                // S08: rclone keeps mtime in x-amz-meta-mtime, which the node stores and returns.
                List<JsonElement> listed = Json((await RcloneOkAsync(c, "lsjson", "px:" + bucket + "/a.txt")).Output, "lsjson").EnumerateArray().ToList();
                Check.Equal(1, listed.Count, "one entry");
                Check.True(Str(listed[0], "ModTime").StartsWith("2001-02-03T04:05:06", StringComparison.Ordinal), "S08: the 2001 mtime is kept: " + Str(listed[0], "ModTime"));
                Ok(await RcloneAsync(c, "copyto", "px:" + bucket + "/a.txt", "a.back"), "rclone copyto down (mtime)");
                Check.Equal(new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc), File.GetLastWriteTimeUtc(Path.Combine(c.Work, "a.back")), "S08: the downloaded file has the 2001 mtime");

                Ok(await RcloneAsync(c, "deletefile", "px:" + bucket + "/a.txt"), "rclone deletefile");
                // S03: deletefile looks the object up first and fails in rclone itself when it is gone, so the second
                // delete is rclone delete, which succeeds with nothing to delete. The API cases cover DeleteObject itself.
                Ok(await RcloneAsync(c, "delete", "px:" + bucket + "/a.txt"), "S03: rclone delete of the deleted file");
                Ok(await RcloneAsync(c, "purge", "px:" + bucket), "rclone purge");
            });

            add("T-EXT-67", "s3cmd: mb, put, get, info, sync, ls, cp, setacl, del twice (S03), rb; setacl --acl-private is accepted and --acl-public is AccessControlListNotSupported (S16)", Tools(ExternalToolEnum.S3cmd), async c =>
            {
                string bucket = c.Unique("s3cmd");
                byte[] big = Pattern(20 * 1024 * 1024, 67);
                c.WriteFile("a.txt", Encoding.ASCII.GetBytes("hello s3cmd\n"));
                c.WriteFile("dir/one.txt", Encoding.ASCII.GetBytes("one\n"));
                c.WriteFile("big.bin", big);

                Ok(await S3cmdAsync(c, "mb", "s3://" + bucket), "s3cmd mb");
                Ok(await S3cmdAsync(c, "put", "a.txt", "s3://" + bucket + "/a.txt"), "s3cmd put");
                Ok(await S3cmdAsync(c, "get", "--force", "s3://" + bucket + "/a.txt", "a.out"), "s3cmd get");
                Same("hello s3cmd\n", Encoding.ASCII.GetString(c.ReadFile("a.out")), "s3cmd get bytes");
                Ok(await S3cmdAsync(c, "put", "big.bin", "s3://" + bucket + "/big.bin"), "s3cmd put of 20 MiB (multipart)");
                Ok(await S3cmdAsync(c, "get", "--force", "s3://" + bucket + "/big.bin", "big.out"), "s3cmd get of 20 MiB");
                SameBytes(big, c.ReadFile("big.out"), "s3cmd 20 MiB round trip");
                Ok(await S3cmdAsync(c, "sync", "dir/", "s3://" + bucket + "/dir/"), "s3cmd sync");
                Ok(await S3cmdAsync(c, "cp", "s3://" + bucket + "/a.txt", "s3://" + bucket + "/c.txt"), "s3cmd cp");
                string listing = (await S3cmdOkAsync(c, "ls", "-r", "s3://" + bucket)).Output;
                foreach (string key in new string[] { "a.txt", "big.bin", "c.txt", "dir/one.txt" }) Check.True(listing.Contains("s3://" + bucket + "/" + key, StringComparison.Ordinal), "s3cmd ls lists " + key);

                // S08: s3cmd keeps file attributes in x-amz-meta-s3cmd-attrs (--preserve, its default), which the node stores.
                string info = (await S3cmdOkAsync(c, "info", "s3://" + bucket + "/a.txt")).Output;
                Check.True(info.Contains("MD5 sum:", StringComparison.Ordinal) && info.Contains("s3cmd-attrs", StringComparison.Ordinal), "S08: s3cmd info has s3cmd-attrs: " + info);
                Ok(await S3cmdAsync(c, "info", "s3://" + bucket), "s3cmd info of the bucket");

                // S16: info reads the ACL, a private ACL is accepted, a public one refused.
                string objectInfo = (await S3cmdOkAsync(c, "info", "s3://" + bucket + "/a.txt")).Output;
                Check.True(objectInfo.Contains(": FULL_CONTROL", StringComparison.Ordinal), "S16: s3cmd info reports the owner's FULL_CONTROL: " + objectInfo);
                Ok(await S3cmdAsync(c, "setacl", "--acl-private", "s3://" + bucket + "/a.txt"), "S16: setacl --acl-private");
                ExternalRunResult setacl = await S3cmdAsync(c, "setacl", "--acl-public", "s3://" + bucket + "/a.txt");
                Check.True(setacl.ExitCode != 0 && (setacl.Output + setacl.Error).Contains("AccessControlListNotSupported", StringComparison.Ordinal), "S16: setacl --acl-public is AccessControlListNotSupported: " + setacl.Describe());

                // S03.
                Ok(await S3cmdAsync(c, "del", "s3://" + bucket + "/a.txt"), "s3cmd del");
                Ok(await S3cmdAsync(c, "del", "s3://" + bucket + "/a.txt"), "S03: a second del of the same key succeeds");

                Ok(await S3cmdAsync(c, "rb", "--recursive", "--force", "s3://" + bucket), "s3cmd rb");
            });
        }

        private static async Task<ExternalRunResult> RcloneAsync(Ctx c, params string[] args)
        {
            ExternalTool rclone = Tool(ExternalToolEnum.Rclone);
            ExternalRunRequest request = new ExternalRunRequest(args);
            request.WorkDirectory = c.Work;
            request.Timeout = TimeSpan.FromMinutes(3);
            // The remote lives in the environment, keys included, so they are on no command line.
            request.Environment["RCLONE_CONFIG"] = rclone.Mode == ExternalToolModeEnum.Docker ? "/work/rclone-none.conf" : Path.Combine(c.Work, "rclone-none.conf");
            request.Environment["RCLONE_CONFIG_PX_TYPE"] = "s3";
            request.Environment["RCLONE_CONFIG_PX_PROVIDER"] = "Other";
            request.Environment["RCLONE_CONFIG_PX_ACCESS_KEY_ID"] = ExternalClientServer.AccessKey;
            request.Environment["RCLONE_CONFIG_PX_SECRET_ACCESS_KEY"] = ExternalClientServer.SecretKey;
            request.Environment["RCLONE_CONFIG_PX_ENDPOINT"] = "http://" + rclone.ServerHost + ":" + c.S3Port;
            request.Environment["RCLONE_CONFIG_PX_REGION"] = "us-west-1";
            request.Environment["RCLONE_CONFIG_PX_FORCE_PATH_STYLE"] = "true";
            return await rclone.RunAsync(request, c.Token).ConfigureAwait(false);
        }

        private static async Task<ExternalRunResult> RcloneOkAsync(Ctx c, params string[] args)
        {
            ExternalRunResult result = await RcloneAsync(c, args).ConfigureAwait(false);
            Ok(result, "rclone " + String.Join(" ", args));
            return result;
        }

        private static async Task<ExternalRunResult> S3cmdAsync(Ctx c, params string[] args)
        {
            ExternalTool s3cmd = Tool(ExternalToolEnum.S3cmd);
            string host = s3cmd.ServerHost + ":" + c.S3Port;
            ExternalRunRequest request = new ExternalRunRequest("--config=" + (s3cmd.Mode == ExternalToolModeEnum.Local && OperatingSystem.IsWindows() ? "NUL" : "/dev/null"), "--host=" + host, "--host-bucket=" + host, "--no-ssl", "--region=us-west-1");
            request.Arguments.AddRange(args);
            request.WorkDirectory = c.Work;
            request.Timeout = TimeSpan.FromMinutes(3);
            // s3cmd reads the keys from the environment when its configuration has none.
            request.Environment["AWS_ACCESS_KEY_ID"] = ExternalClientServer.AccessKey;
            request.Environment["AWS_SECRET_ACCESS_KEY"] = ExternalClientServer.SecretKey;
            return await s3cmd.RunAsync(request, c.Token).ConfigureAwait(false);
        }

        private static async Task<ExternalRunResult> S3cmdOkAsync(Ctx c, params string[] args)
        {
            ExternalRunResult result = await S3cmdAsync(c, args).ConfigureAwait(false);
            Ok(result, "s3cmd " + String.Join(" ", args));
            return result;
        }

        #endregion
    }
}

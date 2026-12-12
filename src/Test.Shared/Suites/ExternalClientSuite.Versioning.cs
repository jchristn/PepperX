namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Shared.ExternalClients;

    /// <summary>
    /// T-EXT-59 to T-EXT-61 (S3_VERSIONING_PLAN.md V6 to V8): object versioning and the lifecycle subset with the AWS CLI
    /// and the MinIO client.
    /// </summary>
    public static partial class ExternalClientSuite
    {
        #region Versioning

        private static void AddVersioningCases(Action<string, string, ExternalToolEnum[], Func<Ctx, Task>> add)
        {
            ExternalToolEnum[] aws = Tools(ExternalToolEnum.Aws);
            ExternalToolEnum[] mc = Tools(ExternalToolEnum.Mc);

            add("T-EXT-59", "aws: put-bucket-versioning, two put-objects, list-object-versions, get-object --version-id, delete marker, undelete, and permanent delete", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                try
                {
                    Same("", (await AwsOkAsync(c, "s3api", "get-bucket-versioning", "--bucket", bucket)).Output.Trim(), "an unversioned bucket has no versioning status");
                    Ok(await AwsAsync(c, "s3api", "put-bucket-versioning", "--bucket", bucket, "--versioning-configuration", "Status=Enabled"), "put-bucket-versioning");
                    Same("Enabled", Str(Json((await AwsOkAsync(c, "s3api", "get-bucket-versioning", "--bucket", bucket)).Output, "get-bucket-versioning"), "Status"), "get-bucket-versioning");

                    c.WriteFile("one.txt", Encoding.ASCII.GetBytes("one"));
                    c.WriteFile("two.txt", Encoding.ASCII.GetBytes("two"));
                    string v1 = Str(Json((await AwsOkAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "k", "--body", "one.txt")).Output, "put-object 1"), "VersionId");
                    string v2 = Str(Json((await AwsOkAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "k", "--body", "two.txt")).Output, "put-object 2"), "VersionId");
                    Check.True(v1 != v2 && v1 != "null", "two versions: " + v1 + ", " + v2);

                    JsonElement listed = Json((await AwsOkAsync(c, "s3api", "list-object-versions", "--bucket", bucket)).Output, "list-object-versions");
                    Same(v2 + "," + v1, String.Join(",", listed.GetProperty("Versions").EnumerateArray().Select(v => Str(v, "VersionId"))), "versions, newest first");

                    Ok(await AwsAsync(c, "s3api", "get-object", "--bucket", bucket, "--key", "k", "--version-id", v1, "v1.out"), "get-object --version-id");
                    Same("one", Encoding.ASCII.GetString(c.ReadFile("v1.out")), "the first version's bytes");

                    JsonElement deleted = Json((await AwsOkAsync(c, "s3api", "delete-object", "--bucket", bucket, "--key", "k")).Output, "delete-object");
                    Same("true", Str(deleted, "DeleteMarker"), "a delete marker");
                    string marker = Str(deleted, "VersionId");
                    ExternalRunResult gone = await AwsAsync(c, "s3api", "head-object", "--bucket", bucket, "--key", "k");
                    Check.True(gone.ExitCode != 0 && gone.Error.Contains("404", StringComparison.Ordinal), "head-object of a deleted key is 404: " + gone.Describe());

                    // Undelete: remove the marker by its version ID.
                    Ok(await AwsAsync(c, "s3api", "delete-object", "--bucket", bucket, "--key", "k", "--version-id", marker), "delete the marker");
                    Same("two", (await AwsOkAsync(c, "s3", "cp", "s3://" + bucket + "/k", "-")).Output, "undeleted");

                    // Permanent delete of the current version: the first is current again.
                    Ok(await AwsAsync(c, "s3api", "delete-object", "--bucket", bucket, "--key", "k", "--version-id", v2), "permanent delete");
                    Same("one", (await AwsOkAsync(c, "s3", "cp", "s3://" + bucket + "/k", "-")).Output, "the first version is current");
                }
                finally
                {
                    await DropVersionedAsync(c, bucket);
                }
            });

            add("T-EXT-60", "aws: put-, get-, and delete-bucket-lifecycle-configuration round trip the retention subset", aws, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                try
                {
                    ExternalRunResult none = await AwsAsync(c, "s3api", "get-bucket-lifecycle-configuration", "--bucket", bucket);
                    Check.True(none.ExitCode != 0 && none.Error.Contains("NoSuchLifecycleConfiguration", StringComparison.Ordinal), "no configuration: " + none.Describe());

                    string rules = "{\"Rules\":[{\"ID\":\"r\",\"Filter\":{},\"Status\":\"Enabled\",\"NoncurrentVersionExpiration\":{\"NoncurrentDays\":30,\"NewerNoncurrentVersions\":3},\"Expiration\":{\"ExpiredObjectDeleteMarker\":true},\"AbortIncompleteMultipartUpload\":{\"DaysAfterInitiation\":7}}]}";
                    Ok(await AwsAsync(c, "s3api", "put-bucket-lifecycle-configuration", "--bucket", bucket, "--lifecycle-configuration", rules), "put-bucket-lifecycle-configuration");
                    JsonElement rule = Json((await AwsOkAsync(c, "s3api", "get-bucket-lifecycle-configuration", "--bucket", bucket)).Output, "get-bucket-lifecycle-configuration").GetProperty("Rules")[0];
                    Same("Enabled", Str(rule, "Status"), "Status");
                    Same("30", Str(rule.GetProperty("NoncurrentVersionExpiration"), "NoncurrentDays"), "NoncurrentDays");
                    Same("3", Str(rule.GetProperty("NoncurrentVersionExpiration"), "NewerNoncurrentVersions"), "NewerNoncurrentVersions");
                    Same("true", Str(rule.GetProperty("Expiration"), "ExpiredObjectDeleteMarker"), "ExpiredObjectDeleteMarker");
                    Same("7", Str(rule.GetProperty("AbortIncompleteMultipartUpload"), "DaysAfterInitiation"), "DaysAfterInitiation");

                    ExternalRunResult transition = await AwsAsync(c, "s3api", "put-bucket-lifecycle-configuration", "--bucket", bucket, "--lifecycle-configuration", "{\"Rules\":[{\"ID\":\"t\",\"Filter\":{\"Prefix\":\"logs/\"},\"Status\":\"Enabled\",\"Expiration\":{\"Days\":30}}]}");
                    Check.True(transition.ExitCode != 0 && transition.Error.Contains("NotImplemented", StringComparison.Ordinal), "a rule PepperX cannot express: " + transition.Describe());

                    Ok(await AwsAsync(c, "s3api", "delete-bucket-lifecycle", "--bucket", bucket), "delete-bucket-lifecycle");
                    ExternalRunResult cleared = await AwsAsync(c, "s3api", "get-bucket-lifecycle-configuration", "--bucket", bucket);
                    Check.True(cleared.ExitCode != 0 && cleared.Error.Contains("NoSuchLifecycleConfiguration", StringComparison.Ordinal), "cleared: " + cleared.Describe());
                }
                finally
                {
                    await DropVersionedAsync(c, bucket);
                }
            });

            add("T-EXT-61", "mc: version enable, two copies, ls --versions, rm leaves a marker, undo restores", mc, async c =>
            {
                string bucket = await McBucketAsync(c);
                try
                {
                    Ok(await McAsync(c, "version", "enable", "px/" + bucket), "mc version enable");
                    JsonElement info = JsonLines((await McOkAsync(c, "--json", "version", "info", "px/" + bucket)).Output)[0];
                    Same("Enabled", Str(info.GetProperty("versioning"), "status"), "mc version info");

                    c.WriteFile("one.txt", Encoding.ASCII.GetBytes("one"));
                    c.WriteFile("two.txt", Encoding.ASCII.GetBytes("two"));
                    Ok(await McAsync(c, "cp", "one.txt", "px/" + bucket + "/k"), "mc cp 1");
                    Ok(await McAsync(c, "cp", "two.txt", "px/" + bucket + "/k"), "mc cp 2");
                    List<JsonElement> versions = JsonLines((await McOkAsync(c, "--json", "ls", "--versions", "px/" + bucket)).Output);
                    Check.Equal(2, versions.Count, "mc ls --versions lists two versions");

                    Ok(await McAsync(c, "rm", "px/" + bucket + "/k"), "mc rm");
                    Check.Equal(0, JsonLines((await McOkAsync(c, "--json", "ls", "px/" + bucket)).Output).Count, "the key is gone from a plain listing");
                    Check.Equal(3, JsonLines((await McOkAsync(c, "--json", "ls", "--versions", "px/" + bucket)).Output).Count, "the marker is a version");

                    Ok(await McAsync(c, "undo", "px/" + bucket + "/k", "--force"), "mc undo");
                    Same("two", (await McOkAsync(c, "cat", "px/" + bucket + "/k")).Output, "undo removes the marker");
                }
                finally
                {
                    await DropVersionedAsync(c, bucket);
                }
            });
        }

        private static async Task DropVersionedAsync(Ctx c, string bucket)
        {
            // A versioned bucket keeps its versions after s3 rb --force deletes the current objects, so drop it over REST.
            using (HttpResponseMessage response = await c.Server.Client.DeleteAsync("/v1.0/containers/" + bucket + "?force=true", CancellationToken.None).ConfigureAwait(false))
            {
                Check.True(response.IsSuccessStatusCode || (int)response.StatusCode == 404, "bucket dropped: " + (int)response.StatusCode);
            }
        }

        #endregion
    }
}

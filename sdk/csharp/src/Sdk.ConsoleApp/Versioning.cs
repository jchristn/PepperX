namespace PepperX.Sdk.ConsoleApp
{
    using System;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Walks through object versioning against a live node: enable versioning, overwrite an object, list its versions,
    /// read an old version, delete it (leaving a delete marker), undelete it, restore an old version, and set retention.
    /// Run it with <c>dotnet run -- versioning</c>.
    /// </summary>
    public static class Versioning
    {
        #region Public-Methods

        /// <summary>
        /// Run the walkthrough.
        /// </summary>
        /// <param name="restUrl">REST base URL.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Exit code.</returns>
        public static async Task<int> RunAsync(string restUrl, CancellationToken token = default)
        {
            string c = "sdkversions" + Guid.NewGuid().ToString("N").Substring(0, 12);
            const string key = "report.txt";

            using (PepperXRestClient client = new PepperXRestClient(restUrl))
            {
                Console.WriteLine("PepperX C# SDK versioning walkthrough");
                Console.WriteLine("  Node: " + restUrl);
                Console.WriteLine("  Container: " + c);
                Console.WriteLine();

                await client.CreateContainerAsync(c, null, token).ConfigureAwait(false);
                try
                {
                    ContainerVersioningStateEnum state = await client.SetContainerVersioningAsync(c, ContainerVersioningStateEnum.Enabled, token).ConfigureAwait(false);
                    Console.WriteLine("Versioning: " + state);

                    ObjectWriteResponse first = await client.WriteObjectAsync(c, key, Encoding.UTF8.GetBytes("draft"), null, token).ConfigureAwait(false);
                    ObjectWriteResponse second = await client.WriteObjectAsync(c, key, Encoding.UTF8.GetBytes("final"), null, token).ConfigureAwait(false);
                    Console.WriteLine("Wrote " + key + " twice: " + first.VersionId + ", then " + second.VersionId);

                    Console.WriteLine("Versions of " + key + ", newest first:");
                    await foreach (ObjectVersion version in client.AllObjectVersionsAsync(c, new ObjectVersionQuery { Prefix = key }, token).ConfigureAwait(false))
                    {
                        Console.WriteLine("  " + version.VersionId + (version.IsLatest ? " (latest)" : String.Empty) + ", " + version.SizeBytes + " bytes");
                    }

                    ObjectReadResult? old = await client.ReadObjectAsync(c, key, first.VersionId, token).ConfigureAwait(false);
                    Console.WriteLine("Old version reads: " + Encoding.UTF8.GetString(old!.Data));

                    ObjectDeleteResult deleted = await client.DeleteObjectWithResultAsync(c, key, null, token).ConfigureAwait(false);
                    Console.WriteLine("Deleted: delete marker " + deleted.DeleteMarkerVersionId + "; the key now reads as "
                        + ((await client.ReadObjectAsync(c, key, token).ConfigureAwait(false)) == null ? "absent" : "present"));

                    ObjectDeleteResult undeleted = await client.DeleteObjectWithResultAsync(c, key, deleted.DeleteMarkerVersionId, token).ConfigureAwait(false);
                    ObjectReadResult? back = await client.ReadObjectAsync(c, key, token).ConfigureAwait(false);
                    Console.WriteLine("Removed the marker (" + undeleted.VersionId + "): the key reads " + Encoding.UTF8.GetString(back!.Data));

                    ObjectVersionRestoreResult restored = await client.RestoreObjectVersionAsync(c, key, first.VersionId, token).ConfigureAwait(false);
                    ObjectReadResult? now = await client.ReadObjectAsync(c, key, token).ConfigureAwait(false);
                    Console.WriteLine("Restored " + restored.SourceVersionId + " as " + restored.VersionId + ": the key reads " + Encoding.UTF8.GetString(now!.Data));

                    ContainerRetentionSettings retention = await client.SetContainerRetentionAsync(c, new ContainerRetentionSettings
                    {
                        NoncurrentVersionExpirationDays = 30,
                        NewerNoncurrentVersions = 5,
                        ExpiredObjectDeleteMarkerCleanup = true
                    }, token).ConfigureAwait(false);
                    Console.WriteLine("Retention: noncurrent versions expire after " + retention.NoncurrentVersionExpirationDays + " days, keeping the newest " + retention.NewerNoncurrentVersions);

                    ContainerResponse? record = await client.ReadContainerAsync(c, token).ConfigureAwait(false);
                    Console.WriteLine("Container: " + record!.ObjectCount + " current, " + record.NoncurrentVersionCount + " noncurrent, " + record.DeleteMarkerCount + " delete markers");

                    Console.WriteLine();
                    Console.WriteLine("Versioning walkthrough complete.");
                    return 0;
                }
                catch (PepperXException ex)
                {
                    Console.WriteLine("Failed: " + ex.ErrorType + " (" + ex.StatusCode + "): " + ex.Message);
                    return 1;
                }
                finally
                {
                    await client.DeleteContainerAsync(c, true, token).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}

namespace PepperX.Sdk.ConsoleApp
{
    using System;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Walks through binary keys and the empty key: object routes with a key that is not valid UTF-8, the
    /// empty key over the command interface, and the object routes refusing it. Needs a node that implements
    /// binary and empty keys. Run with the <c>keys</c> argument.
    /// </summary>
    public static class BinaryKeys
    {
        /// <summary>
        /// Run the walkthrough.
        /// </summary>
        /// <param name="baseUrl">Node base URL.</param>
        /// <returns>Exit code.</returns>
        public static async Task<int> RunAsync(string baseUrl)
        {
            string container = "sdkkeys" + Guid.NewGuid().ToString("N").Substring(0, 12);
            using (PepperXRestClient client = new PepperXRestClient(baseUrl))
            {
                await client.CreateContainerAsync(container).ConfigureAwait(false);
                try
                {
                    byte[] key = new byte[] { 0xff, 0x00, 0x61, 0x62, 0x63 };
                    Console.WriteLine("Writing an object at the binary key " + PepperXKey.Display(key) + " (sent as keyBase64)");
                    await client.WriteObjectAsync(container, key, Encoding.UTF8.GetBytes("binary-keyed")).ConfigureAwait(false);

                    ObjectMetadata? meta = await client.ReadObjectMetadataAsync(container, key).ConfigureAwait(false);
                    Console.WriteLine("  metadata Key is " + (meta!.Key == null ? "null" : "'" + meta.Key + "'") + ", KeyBase64 is " + meta.KeyBase64
                        + ", KeyBytes display " + PepperXKey.Display(meta.KeyBytes));

                    Console.WriteLine("Running HSET on another binary key through the command interface (KeyBase64)");
                    byte[] hashKey = new byte[] { 0x80, 0x01 };
                    await client.ExecuteKeyBytesCommandAsync(container, hashKey, "HSET", "field", "1").ConfigureAwait(false);
                    HashValue? hash = await client.ReadValueAsync<HashValue>(container, hashKey).ConfigureAwait(false);
                    Console.WriteLine("  field = " + hash!.Fields["field"]);

                    Console.WriteLine("Setting the empty key with \"Key\": \"\"");
                    await client.ExecuteCommandAsync(container, "", "SET", "empty-key value").ConfigureAwait(false);
                    CommandReply reply = await client.ExecuteCommandAsync(container, "", "GET").ConfigureAwait(false);
                    Console.WriteLine("  GET \"\" returned " + reply.AsString());

                    Console.WriteLine("Listing the container");
                    EnumerationResult<ObjectMetadata> page = await client.EnumerateObjectsAsync(container).ConfigureAwait(false);
                    foreach (ObjectMetadata item in page.Objects)
                    {
                        Console.WriteLine("  " + PepperXKey.Display(item.KeyBytes));
                    }

                    Console.WriteLine("Reading the empty key over an object route (refused)");
                    try
                    {
                        await client.ReadObjectAsync(container, "").ConfigureAwait(false);
                        Console.WriteLine("  unexpectedly allowed");
                    }
                    catch (PepperXException ex)
                    {
                        Console.WriteLine("  " + ex.StatusCode + ": " + ex.Message);
                    }

                    return 0;
                }
                finally
                {
                    await client.DeleteContainerAsync(container, true).ConfigureAwait(false);
                }
            }
        }
    }
}

namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-FTS REST cases on the shared server (per target): the read-only index routes and the write path from the
    /// REST command, transaction, and envelope routes.
    /// </summary>
    internal static class FtsRestCases
    {
        #region Internal-Methods

        /// <summary>
        /// Add the cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(FtsKit.Async("T-FTS-R01", "REST GET /indexes lists FT._LIST and GET /indexes/{name} returns the FT.INFO fields as JSON", ct => WithContainerAsync(ct, async c =>
            {
                await DataTypeApi.ReplyAsync(c, null, "FT.CREATE", new object?[] { "ri", "PREFIX", "1", "r:", "SCHEMA", "t", "TEXT", "n", "NUMERIC", "SORTABLE" }, ct).ConfigureAwait(false);
                await DataTypeApi.ReplyAsync(c, null, "FT.ALIASADD", new object?[] { "ria", "ri" }, ct).ConfigureAwait(false);
                await DataTypeApi.ReplyAsync(c, "r:1", "HSET", new object?[] { "t", "hello", "n", 1 }, ct).ConfigureAwait(false);
                JsonElement list = await GetAsync("/v1.0/containers/" + c + "/indexes", 200, ct).ConfigureAwait(false);
                Check.Equal(1, list.GetProperty("Indexes").GetArrayLength(), "one index");
                Check.Equal("ri", list.GetProperty("Indexes")[0].GetString(), "its name");
                JsonElement info = await GetAsync("/v1.0/containers/" + c + "/indexes/ri", 200, ct).ConfigureAwait(false);
                Check.Equal("ri", info.GetProperty("index_name").GetString(), "index_name");
                Check.Equal(1L, info.GetProperty("num_docs").GetInt64(), "num_docs");
                Check.Equal(2, info.GetProperty("attributes").GetArrayLength(), "attributes");
                Check.Equal("HASH", info.GetProperty("index_definition").GetProperty("key_type").GetString(), "key_type");
                JsonElement byAlias = await GetAsync("/v1.0/containers/" + c + "/indexes/ria", 200, ct).ConfigureAwait(false);
                Check.Equal("ri", byAlias.GetProperty("index_name").GetString(), "an alias resolves");
                await DataTypeApi.ReplyAsync(c, null, "FT.ALIASADD", new object?[] { "idx:ri", "ri" }, ct).ConfigureAwait(false);
                JsonElement encoded = await GetAsync("/v1.0/containers/" + c + "/indexes/idx%3Ari", 200, ct).ConfigureAwait(false);
                Check.Equal("ri", encoded.GetProperty("index_name").GetString(), "a percent-encoded name is decoded");
            })));

            cases.Add(FtsKit.Async("T-FTS-R02", "REST index routes: 404 for a missing index or container; the container is not created", ct => WithContainerAsync(ct, async c =>
            {
                JsonElement empty = await GetAsync("/v1.0/containers/" + c + "/indexes", 200, ct).ConfigureAwait(false);
                Check.Equal(0, empty.GetProperty("Indexes").GetArrayLength(), "no indexes");
                await GetAsync("/v1.0/containers/" + c + "/indexes/nosuch", 404, ct).ConfigureAwait(false);
                string missing = "nosuch" + Guid.NewGuid().ToString("N");
                await GetAsync("/v1.0/containers/" + missing + "/indexes", 404, ct).ConfigureAwait(false);
                HttpClient client = await DataTypeApi.ClientAsync(ct).ConfigureAwait(false);
                using (HttpResponseMessage r = await client.GetAsync("/v1.0/containers/" + missing, ct).ConfigureAwait(false))
                {
                    Check.Equal(404, (int)r.StatusCode, "the container was not created");
                }
            })));

            cases.Add(FtsKit.Async("T-FTS-R03", "Write path over REST: /command, /transaction, and a hash envelope PUT are indexed; DEL over /command unindexes", ct => WithContainerAsync(ct, async c =>
            {
                await DataTypeApi.ReplyAsync(c, null, "FT.CREATE", new object?[] { "wi", "PREFIX", "1", "w:", "SCHEMA", "t", "TEXT" }, ct).ConfigureAwait(false);
                await DataTypeApi.ReplyAsync(c, "w:1", "HSET", new object?[] { "t", "viacommand" }, ct).ConfigureAwait(false);
                await DataTypeApi.PostAsync("/v1.0/containers/" + c + "/transaction", "{\"Commands\":[{\"Key\":\"w:2\",\"Command\":\"HSET\",\"Arguments\":[\"t\",\"viatransaction\"]}]}", 200, ct).ConfigureAwait(false);
                await DataTypeApi.PutEnvelopeAsync(c, "w:3", "{\"Type\":\"Hash\",\"Value\":{\"t\":\"viaenvelope\"}}", 201, ct).ConfigureAwait(false);
                Check.Equal(1L, await TotalAsync(c, "wi", "viacommand", ct).ConfigureAwait(false), "/command");
                Check.Equal(1L, await TotalAsync(c, "wi", "viatransaction", ct).ConfigureAwait(false), "/transaction");
                Check.Equal(1L, await TotalAsync(c, "wi", "viaenvelope", ct).ConfigureAwait(false), "envelope PUT");
                await DataTypeApi.ReplyAsync(c, "w:1", "DEL", new object?[0], ct).ConfigureAwait(false);
                Check.Equal(0L, await TotalAsync(c, "wi", "viacommand", ct).ConfigureAwait(false), "DEL");
            })));
        }

        #endregion

        #region Private-Methods

        private static async Task WithContainerAsync(CancellationToken ct, Func<string, Task> body)
        {
            string c = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                await body(c).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    JsonElement list = await GetAsync("/v1.0/containers/" + c + "/indexes", 200, CancellationToken.None).ConfigureAwait(false);
                    foreach (JsonElement name in list.GetProperty("Indexes").EnumerateArray())
                    {
                        await DataTypeApi.CommandAsync(c, null, "FT.DROPINDEX", new object?[] { name.GetString() }, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception)
                {
                    // Best effort.
                }
                await DataTypeApi.DeleteContainerAsync(c, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task<long> TotalAsync(string container, string index, string query, CancellationToken ct)
        {
            JsonElement reply = await DataTypeApi.ReplyAsync(container, null, "FT.SEARCH", new object?[] { index, query, "NOCONTENT" }, ct).ConfigureAwait(false);
            return reply.GetProperty("total_results").GetInt64();
        }

        private static async Task<JsonElement> GetAsync(string path, int expect, CancellationToken ct)
        {
            HttpClient client = await DataTypeApi.ClientAsync(ct).ConfigureAwait(false);
            using (HttpResponseMessage r = await client.GetAsync(path, ct).ConfigureAwait(false))
            {
                string text = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(expect, (int)r.StatusCode, "status of GET " + path + ": " + text);
                return DataTypeApi.Parse(text);
            }
        }

        #endregion
    }
}

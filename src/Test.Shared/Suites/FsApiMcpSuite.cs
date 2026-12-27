namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-FSMCP-01 to T-FSMCP-05 (archive/FILE_PROTOCOLS_PLAN.md FP6.5): the MCP file tools (pepperx_file_list, pepperx_file_stat,
    /// pepperx_file_read, pepperx_file_write, pepperx_file_delete and its two others, pepperx_key_renames) over MCP TCP against the shared server. Durable and Memory.
    /// </summary>
    public static class FsApiMcpSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsApiMcp";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable; retarget for Memory).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("T-FSMCP-01", "pepperx_file_write creates folders and a file; pepperx_file_stat reads its attributes", async (server, c, ct) =>
                {
                    JsonElement written = await ToolAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"notes/2026/todo.txt\",\"text\":\"buy milk\",\"createParents\":true,\"mode\":\"0600\"}", ct);
                    Check.Equal("File", written.GetProperty("Kind").GetString(), "kind");
                    Check.Equal(8L, written.GetProperty("SizeBytes").GetInt64(), "size");
                    Check.Equal("0600", written.GetProperty("FileAttributes").GetProperty("Mode").GetString(), "mode");
                    JsonElement stat = await ToolAsync(server, "pepperx_file_stat", "{\"container\":\"" + c + "\",\"path\":\"notes/2026\"}", ct);
                    Check.Equal("Directory", stat.GetProperty("Object").GetProperty("Kind").GetString(), "folder");
                    string missing = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"no/such/file.txt\",\"text\":\"x\"}", ct);
                    Check.True(IsError(missing), "missing folders without createParents is an error: " + missing);
                }),

                Case("T-FSMCP-02", "pepperx_file_write replaces the whole file, or writes at an offset and keeps the rest", async (server, c, ct) =>
                {
                    await ToolAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"a.txt\",\"text\":\"0123456789\"}", ct);
                    await ToolAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"a.txt\",\"text\":\"XY\",\"offset\":3}", ct);
                    JsonElement patched = await ToolAsync(server, "pepperx_file_read", "{\"container\":\"" + c + "\",\"path\":\"a.txt\"}", ct);
                    Check.Equal("012XY56789", patched.GetProperty("Text").GetString(), "offset write keeps the rest");
                    await ToolAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"a.txt\",\"text\":\"short\"}", ct);
                    JsonElement replaced = await ToolAsync(server, "pepperx_file_read", "{\"container\":\"" + c + "\",\"path\":\"a.txt\"}", ct);
                    Check.Equal("short", replaced.GetProperty("Text").GetString(), "replaced");
                    Check.True(replaced.GetProperty("Eof").GetBoolean(), "eof");
                    string both = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"a.txt\",\"text\":\"x\",\"dataBase64\":\"eA==\"}", ct);
                    Check.True(IsError(both), "text and dataBase64 together");
                    string neither = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"a.txt\"}", ct);
                    Check.True(IsError(neither) && neither.Contains("Give text or dataBase64", StringComparison.Ordinal), "a write without content is refused: " + neither);
                    Check.Equal("short", (await ToolAsync(server, "pepperx_file_read", "{\"container\":\"" + c + "\",\"path\":\"a.txt\"}", ct)).GetProperty("Text").GetString(), "and leaves the file");
                    Check.Equal(0L, (await ToolAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"a.txt\",\"text\":\"\"}", ct)).GetProperty("SizeBytes").GetInt64(), "an empty text empties it");
                }),

                Case("T-FSMCP-03", "pepperx_file_read pages by offset and count, and answers base64 for bytes that are not UTF-8", async (server, c, ct) =>
                {
                    await ToolAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"b.bin\",\"dataBase64\":\"" + Convert.ToBase64String(new byte[] { 0xff, 0xfe, 0x00, 0x41 }) + "\"}", ct);
                    JsonElement auto = await ToolAsync(server, "pepperx_file_read", "{\"container\":\"" + c + "\",\"path\":\"b.bin\"}", ct);
                    Check.False(auto.TryGetProperty("Text", out JsonElement _), "not text");
                    Check.Equal(4, Convert.FromBase64String(auto.GetProperty("DataBase64").GetString()!).Length, "base64 bytes");
                    await ToolAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"c.txt\",\"text\":\"abcdef\"}", ct);
                    JsonElement page = await ToolAsync(server, "pepperx_file_read", "{\"container\":\"" + c + "\",\"path\":\"c.txt\",\"offset\":2,\"count\":2}", ct);
                    Check.Equal("cd", page.GetProperty("Text").GetString(), "range");
                    Check.False(page.GetProperty("Eof").GetBoolean(), "not at the end");
                    JsonElement forced = await ToolAsync(server, "pepperx_file_read", "{\"container\":\"" + c + "\",\"path\":\"c.txt\",\"encoding\":\"base64\"}", ct);
                    Check.Equal("abcdef", Encoding.ASCII.GetString(Convert.FromBase64String(forced.GetProperty("DataBase64").GetString()!)), "base64 on request");
                    string folder = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_file_read", "{\"container\":\"" + c + "\",\"path\":\"\"}", ct);
                    Check.True(IsError(folder), "reading a folder is an error");
                }),

                Case("T-FSMCP-04", "pepperx_file_list pages a folder with attributes", async (server, c, ct) =>
                {
                    for (int i = 0; i < 3; i++) await ToolAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"dir/f" + i + "\",\"text\":\"" + i + "\",\"createParents\":true}", ct);
                    JsonElement first = await ToolAsync(server, "pepperx_file_list", "{\"container\":\"" + c + "\",\"path\":\"dir\",\"maxResults\":2}", ct);
                    Check.Equal(2, first.GetProperty("Objects").GetArrayLength(), "first page");
                    Check.True(first.GetProperty("Objects")[0].GetProperty("Attributes").ValueKind == JsonValueKind.Object, "attributes by default");
                    string token = first.GetProperty("ContinuationToken").GetString()!;
                    JsonElement second = await ToolAsync(server, "pepperx_file_list", "{\"container\":\"" + c + "\",\"path\":\"dir\",\"maxResults\":2,\"continuationToken\":\"" + token + "\"}", ct);
                    Check.Equal(1, second.GetProperty("Objects").GetArrayLength(), "second page");
                    Check.True(second.GetProperty("EndOfResults").GetBoolean(), "end");
                    JsonElement root = await ToolAsync(server, "pepperx_file_list", "{\"container\":\"" + c + "\"}", ct);
                    Check.Equal("dir", root.GetProperty("Objects")[0].GetProperty("Name").GetString(), "root lists the folder");
                }),

                Case("T-FSMCP-05", "pepperx_key_renames answers a page (empty for a new container)", async (server, c, ct) =>
                {
                    JsonElement page = await ToolAsync(server, "pepperx_key_renames", "{\"container\":\"" + c + "\",\"maxResults\":10}", ct);
                    Check.Equal(0, page.GetProperty("Objects").GetArrayLength(), "no renames");
                    Check.True(page.GetProperty("EndOfResults").GetBoolean(), "end");
                }),

                Case("T-FSMCP-06", "pepperx_file_delete deletes files and folders; its status can be read and it can be stopped (FP28)", async (server, c, ct) =>
                {
                    foreach (string path in new string[] { "d/a", "d/e/b", "keep" }) await ToolAsync(server, "pepperx_file_write", "{\"container\":\"" + c + "\",\"path\":\"" + path + "\",\"text\":\"x\",\"createParents\":true}", ct);
                    JsonElement status = await ToolAsync(server, "pepperx_file_delete", "{\"container\":\"" + c + "\",\"paths\":[\"d\",\"missing\"]}", ct);
                    Check.Equal("Completed", status.GetProperty("State").GetString(), "state");
                    Check.Equal(4L, status.GetProperty("Deleted").GetInt64(), "two files and two folders");
                    Check.Equal("missing", status.GetProperty("Failures")[0].GetProperty("Path").GetString(), "the one that is not there");
                    foreach (string tool in new string[] { "pepperx_file_delete_read", "pepperx_file_delete_cancel" })
                    {
                        JsonElement read = await ToolAsync(server, tool, "{\"container\":\"" + c + "\",\"jobId\":\"" + status.GetProperty("JobId").GetString() + "\"}", ct);
                        Check.Equal(4L, read.GetProperty("Deleted").GetInt64(), tool);
                        Check.True(IsError(await AnalyticsTestApi.McpTcpAsync(server, tool, "{\"container\":\"" + c + "\",\"jobId\":\"job_none\"}", ct)), "no such delete");
                    }
                    JsonElement root = await ToolAsync(server, "pepperx_file_list", "{\"container\":\"" + c + "\"}", ct);
                    Check.Equal("keep", String.Join(",", root.GetProperty("Objects").EnumerateArray().Select(e => e.GetProperty("Name").GetString())), "the rest stays");
                    Check.True(IsError(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_file_delete", "{\"container\":\"" + c + "\"}", ct)), "paths are required");
                    Check.True(IsError(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_file_delete", "{\"container\":\"" + c + "\",\"paths\":[\"\"]}", ct)), "the root folder is refused");
                })
            };

            return new TestSuiteDescriptor(SuiteId, "MCP file tools (FP6.5)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<RestTestServer, string, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                FsApiClient fs = await FsApiClient.CreateAsync(server.Client, null, ct).ConfigureAwait(false);
                await body(server, fs.Container, ct).ConfigureAwait(false);
            });
        }

        private static async Task<JsonElement> ToolAsync(RestTestServer server, string tool, string arguments, CancellationToken ct)
        {
            string rpc = await AnalyticsTestApi.McpTcpAsync(server, tool, arguments, ct).ConfigureAwait(false);
            if (IsError(rpc)) throw new InvalidOperationException(tool + " failed: " + rpc);
            return AnalyticsTestApi.McpResult(rpc);
        }

        private static bool IsError(string rpc)
        {
            return rpc.Contains("\"isError\":true", StringComparison.Ordinal) || rpc.Contains("\"error\":{", StringComparison.Ordinal);
        }

        #endregion
    }
}

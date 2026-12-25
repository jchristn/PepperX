namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using Touchstone.Core;

    /// <summary>
    /// FP6.2: the listing route's enumeration cases (clamp at 1000, three pages by skip and by token, GET equals POST
    /// enumerate, an empty page).
    /// </summary>
    public static partial class FsApiSuite
    {
        #region Private-Members

        private const int _ThreePages = 250;
        private const int _PageSize = 100;
        private const int _ClampedPage = 1000;

        #endregion

        #region Private-Methods

        private static List<TestCaseDescriptor> ListingCases()
        {
            return new List<TestCaseDescriptor>
            {
                Case("T-FSAPI-08", "Listing (FP6.2): three pages by token and by skip, GET equals POST enumerate", async (fs, ct) =>
                {
                    long folder = await fs.NewFolderAsync("many", ct);
                    for (int i = 0; i < _ThreePages; i++)
                    {
                        (await fs.CreateAsync(folder.ToString(), "{\"Name\":\"f" + i.ToString("D3") + "\",\"Kind\":\"File\"}", ct)).Expect(201, "create " + i);
                    }
                    List<string> byToken = new List<string>();
                    string? token = null;
                    int pages = 0;
                    do
                    {
                        FsApiReply page = (await fs.GetAsync("/objects/" + folder + "/entries?maxResults=" + _PageSize + (token != null ? "&continuationToken=" + Uri.EscapeDataString(token) : ""), ct)).Expect(200, "page " + pages);
                        foreach (JsonElement e in page.Json.GetProperty("Objects").EnumerateArray()) byToken.Add(e.GetProperty("Name").GetString()!);
                        token = page.Str("ContinuationToken");
                        bool end = page.Json.GetProperty("EndOfResults").GetBoolean();
                        Check.Equal(token == null, end, "token absent exactly at the end");
                        pages++;
                    }
                    while (token != null);
                    Check.Equal(3, pages, "three pages by token");
                    Check.Equal(_ThreePages, byToken.Count, "every name once by token");
                    Check.Equal(_ThreePages, byToken.Distinct(StringComparer.Ordinal).Count(), "no duplicates by token");

                    List<string> bySkip = new List<string>();
                    for (int skip = 0; skip < _ThreePages; skip += _PageSize)
                    {
                        FsApiReply page = (await fs.GetAsync("/objects/" + folder + "/entries?maxResults=" + _PageSize + "&skip=" + skip, ct)).Expect(200, "skip " + skip);
                        foreach (JsonElement e in page.Json.GetProperty("Objects").EnumerateArray()) bySkip.Add(e.GetProperty("Name").GetString()!);
                    }
                    Check.True(byToken.SequenceEqual(bySkip, StringComparer.Ordinal), "skip pages equal token pages");

                    FsApiReply get = (await fs.GetAsync("/objects/" + folder + "/entries?maxResults=50&prefix=f1&includeAttributes=true", ct)).Expect(200, "GET");
                    FsApiReply post = (await fs.PostAsync("/objects/" + folder + "/entries/enumerate", "{\"MaxResults\":50,\"Prefix\":\"f1\",\"IncludeAttributes\":true}", ct)).Expect(200, "POST enumerate");
                    Check.Equal(Names(get), Names(post), "GET equals POST");
                    Check.Equal(50, get.Json.GetProperty("Objects").GetArrayLength(), "prefix page size");
                    Check.True(get.Json.GetProperty("Objects")[0].GetProperty("Attributes").ValueKind == JsonValueKind.Object, "attributes included");
                    Check.True(Names(get).Split(',').All(n => n.StartsWith("f1", StringComparison.Ordinal)), "prefix filter");
                }),

                Case("T-FSAPI-09", "Listing (FP6.2): MaxResults clamps at 1000; an empty folder is an empty last page", async (fs, ct) =>
                {
                    long empty = await fs.NewFolderAsync("empty", ct);
                    FsApiReply page = (await fs.GetAsync("/objects/" + empty + "/entries", ct)).Expect(200, "empty");
                    Check.Equal(0, page.Json.GetProperty("Objects").GetArrayLength(), "no entries");
                    Check.True(page.Json.GetProperty("EndOfResults").GetBoolean(), "end");
                    Check.True(page.Str("ContinuationToken") == null, "no token");
                    FsApiReply big = await fs.GetAsync("/objects/" + empty + "/entries?maxResults=5000", ct);
                    if (big.Status == 200) Check.Equal(_ClampedPage, (int)big.Long("MaxResults"), "clamped to 1000");
                    else big.Expect(400, "out of range");
                    FsApiReply post = (await fs.PostAsync("/objects/" + empty + "/entries/enumerate", "{\"MaxResults\":5000}", ct));
                    Check.Equal(big.Status, post.Status, "GET and POST agree on the limit");
                    (await fs.GetAsync("/objects/" + empty + "/entries?maxResults=10&skip=1&continuationToken=abc", ct)).Expect(400, "skip with a token");
                    long file = await fs.NewFileAsync("plain", ct);
                    (await fs.GetAsync("/objects/" + file + "/entries", ct)).ExpectError(409, "NotADirectory", "list a file");
                })
            };
        }

        #endregion
    }
}

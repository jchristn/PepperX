namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;

    /// <summary>
    /// Key renames and the file-path error codes: unit tests that run <c>sdk/fixtures/files/key-renames.json</c> through a
    /// fake HTTP handler, and a live test that lists key renames on a node (none in Memory mode).
    /// </summary>
    public static class KeyRenameSuites
    {
        #region Private-Members

        private const string U = "SdkKeyRenamesUnit";
        private const string L = "SdkKeyRenames";
        private const string CsvHeader = "container,old_key,old_key_base64,new_key,rule,renamed_utc";

        private static readonly JsonObject _Fixture = LoadFixture();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(U, "SDK: key renames and file-path errors (unit)", new List<TestCaseDescriptor>
            {
                Unit("Enumerate", "EnumerateKeyRenames sends its query and maps every field, text and binary old keys", EnumerateAsync),
                Unit("AllPages", "AllKeyRenames follows tokens and keeps the query", AllPagesAsync),
                Unit("Csv", "ExportKeyRenamesCsv asks for text/csv with the filters and returns the body as sent", CsvAsync),
                Unit("CsvNoFilters", "ExportKeyRenamesCsv without a query sends no query string; a refusal throws", CsvNoFiltersAsync),
                Unit("ErrorCodes", "The seven file-path codes are classified as themselves and throw their own exceptions", ErrorCodesAsync),
                Unit("InvalidKeyContext", "InvalidKeyException carries Key, Reason, and Part, and tolerates a missing or unknown Context", InvalidKeyContextAsync)
            });
        }

        /// <summary>
        /// Build the live suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor(L, "SDK: key renames", new List<TestCaseDescriptor>
            {
                SdkSuites.AdminCase(L, "List", "Enumerate, every page, and CSV agree", LiveListAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(U, caseId, displayName, _ => body());
        }

        private static JsonObject LoadFixture()
        {
            DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                string candidate = Path.Combine(directory.FullName, "sdk", "fixtures", "files", "key-renames.json");
                if (!File.Exists(candidate)) candidate = Path.Combine(directory.FullName, "fixtures", "files", "key-renames.json");
                if (File.Exists(candidate)) return JsonNode.Parse(File.ReadAllText(candidate))!.AsObject();
                directory = directory.Parent;
            }
            throw new FileNotFoundException("Key renames fixture not found.");
        }

        private static PepperXRestClient FakeRest(HttpMessageHandler handler)
        {
            return new PepperXRestClient("http://127.0.0.1:1", new HttpClient(handler));
        }

        private static KeyRenameQuery FixtureQuery()
        {
            return new KeyRenameQuery
            {
                MaxResults = 25,
                Ordering = EnumerationOrderEnum.CreatedAscending,
                Container = "shop",
                Rule = KeyRenameRuleEnum.NulByte
            };
        }

        private static async Task EnumerateAsync()
        {
            JsonObject call = _Fixture["Enumerate"]!.AsObject();
            RecordingHandler handler = new RecordingHandler(_ => 200, _ => _Fixture["Page"]!.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                EnumerationResult<KeyRename> page = await client.EnumerateKeyRenamesAsync(FixtureQuery(), CancellationToken.None).ConfigureAwait(false);
                SdkSuites.AssertEqual(call["Rest"]!["Method"] + " " + call["Rest"]!["Path"], handler.Lines[0], "request line");
                foreach (KeyValuePair<string, JsonNode?> field in call["Request"]!.AsObject())
                {
                    SdkSuites.Assert(JsonNode.DeepEquals(field.Value, handler.Bodies[0]![field.Key]), "body " + field.Key + ": expected " + field.Value + ", got " + handler.Bodies[0]![field.Key]);
                }

                SdkSuites.AssertEqual(2, page.Objects.Count, "records");
                SdkSuites.AssertEqual(2L, page.TotalRecords, "total");
                SdkSuites.Assert(page.EndOfResults, "end of results");

                JsonArray records = _Fixture["Page"]!["Objects"]!.AsArray();
                for (int i = 0; i < records.Count; i++)
                {
                    JsonObject expected = records[i]!.AsObject();
                    KeyRename actual = page.Objects[i];
                    string what = "record " + i + " ";
                    SdkSuites.AssertEqual(expected["Id"]!.GetValue<string>(), actual.Id, what + "Id");
                    SdkSuites.AssertEqual(expected["ContainerId"]!.GetValue<string>(), actual.ContainerId, what + "ContainerId");
                    SdkSuites.AssertEqual(expected["ContainerName"]!.GetValue<string>(), actual.ContainerName, what + "ContainerName");
                    SdkSuites.AssertEqual(expected["ObjectId"]?.GetValue<long>(), actual.ObjectId, what + "ObjectId");
                    SdkSuites.AssertEqual(expected["OldKey"]?.GetValue<string>(), actual.OldKey, what + "OldKey");
                    SdkSuites.AssertEqual(expected["OldKeyBase64"]?.GetValue<string>(), actual.OldKeyBase64, what + "OldKeyBase64");
                    SdkSuites.AssertEqual(expected["NewKey"]!.GetValue<string>(), actual.NewKey, what + "NewKey");
                    SdkSuites.AssertEqual(Enum.Parse<KeyRenameRuleEnum>(expected["Rule"]!.GetValue<string>()), actual.Rule, what + "Rule");
                    SdkSuites.AssertEqual(new DateTime(2026, 12, 21, 4, 0, 12, DateTimeKind.Utc), actual.RenamedUtc.ToUniversalTime(), what + "RenamedUtc");
                }
            }
        }

        private static async Task AllPagesAsync()
        {
            RecordingHandler handler = new RecordingHandler(_ => 200, index => new JsonObject
            {
                ["Success"] = true,
                ["MaxResults"] = 1,
                ["EndOfResults"] = index == 2,
                ["ContinuationToken"] = index < 2 ? "t" + index : null,
                ["Objects"] = new JsonArray { new JsonObject { ["Id"] = "kre_" + index, ["NewKey"] = "k" + index, ["Rule"] = "DotSegment" } }
            }.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                KeyRenameQuery query = new KeyRenameQuery { MaxResults = 1, Container = "shop" };
                List<string> ids = new List<string>();
                await foreach (KeyRename rename in client.AllKeyRenamesAsync(query, CancellationToken.None).ConfigureAwait(false)) ids.Add(rename.Id);
                SdkSuites.AssertEqual("kre_0,kre_1,kre_2", String.Join(",", ids), "renames");
                List<string> pages = handler.Bodies.ConvertAll(body => body!["Container"] + ":" + body["ContinuationToken"]);
                SdkSuites.AssertEqual("shop:,shop:t0,shop:t1", String.Join(",", pages), "pages asked for");
                SdkSuites.Assert(query.ContinuationToken == null && query.Skip == 0, "the query is unchanged");
            }
        }

        private static async Task CsvAsync()
        {
            JsonObject csv = _Fixture["Csv"]!.AsObject();
            string body = csv["Body"]!.GetValue<string>();
            RecordingHandler handler = new RecordingHandler(_ => 200, _ => body, "text/csv");
            using (PepperXRestClient client = FakeRest(handler))
            {
                string text = await client.ExportKeyRenamesCsvAsync(FixtureQuery(), CancellationToken.None).ConfigureAwait(false);
                SdkSuites.AssertEqual(csv["Rest"]!["Method"] + " " + csv["Rest"]!["Path"], handler.Lines[0], "request line");
                SdkSuites.AssertEqual(csv["Rest"]!["Accept"]!.GetValue<string>(), handler.Accepts[0], "Accept");
                SdkSuites.Assert(handler.Bodies[0] == null, "no body");
                SdkSuites.AssertEqual(body, text, "the CSV as sent");
                SdkSuites.Assert(text.StartsWith(CsvHeader + "\n", StringComparison.Ordinal), "header row first");
            }

            RecordingHandler dated = new RecordingHandler(_ => 200, _ => CsvHeader + "\n", "text/csv");
            using (PepperXRestClient client = FakeRest(dated))
            {
                KeyRenameQuery query = new KeyRenameQuery
                {
                    Container = "a b",
                    CreatedAfterUtc = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc),
                    CreatedBeforeUtc = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc)
                };
                await client.ExportKeyRenamesCsvAsync(query, CancellationToken.None).ConfigureAwait(false);
                SdkSuites.AssertEqual(
                    "GET /v1.0/admin/key-renames?container=a%20b&createdAfterUtc=2026-12-20T00%3A00%3A00.0000000Z&createdBeforeUtc=2026-12-22T00%3A00%3A00.0000000Z",
                    dated.Lines[0], "dates and an escaped container");
            }
        }

        private static async Task CsvNoFiltersAsync()
        {
            RecordingHandler handler = new RecordingHandler(_ => 200, _ => CsvHeader + "\n", "text/csv");
            using (PepperXRestClient client = FakeRest(handler))
            {
                string text = await client.ExportKeyRenamesCsvAsync(null, CancellationToken.None).ConfigureAwait(false);
                SdkSuites.AssertEqual("GET /v1.0/admin/key-renames", handler.Lines[0], "request line");
                SdkSuites.AssertEqual(CsvHeader + "\n", text, "only the header row");
            }

            string refusal = "{\"Error\":\"BadRequest\",\"Message\":\"rule must be one of EmptySegment.\",\"StatusCode\":400}";
            using (PepperXRestClient client = FakeRest(new RecordingHandler(_ => 400, _ => refusal)))
            {
                PepperXException thrown = await ExpectAsync<PepperXException>(() => client.ExportKeyRenamesCsvAsync(new KeyRenameQuery { Container = "shop" }, CancellationToken.None), "refused").ConfigureAwait(false);
                SdkSuites.AssertEqual(ApiErrorEnum.BadRequest, thrown.ErrorType, "classification");
                SdkSuites.AssertEqual(400, thrown.StatusCode, "status");
            }
        }

        private static async Task ErrorCodesAsync()
        {
            Dictionary<string, Type> types = new Dictionary<string, Type>(StringComparer.Ordinal)
            {
                { "InvalidKey", typeof(InvalidKeyException) },
                { "AlreadyExists", typeof(AlreadyExistsException) },
                { "NotADirectory", typeof(NotADirectoryException) },
                { "IsADirectory", typeof(IsADirectoryException) },
                { "NotAFile", typeof(NotAFileException) },
                { "RenameCycle", typeof(RenameCycleException) },
                { "NameCaseConflict", typeof(NameCaseConflictException) }
            };

            foreach (JsonNode? node in _Fixture["Errors"]!.AsArray())
            {
                JsonObject error = node!.AsObject();
                string code = error["Exception"]!.GetValue<string>();
                JsonObject body = error["Body"]!.AsObject();
                int status = body["StatusCode"]!.GetValue<int>();
                ApiErrorEnum expected = Enum.Parse<ApiErrorEnum>(code);
                SdkSuites.AssertEqual(expected, PepperXErrorMap.Classify(code, status), code + " classified");
                SdkSuites.AssertEqual(types[code], PepperXException.Create(expected, status, "x").GetType(), code + " Create");

                using (PepperXRestClient client = FakeRest(new RecordingHandler(_ => status, _ => body.ToJsonString())))
                {
                    PepperXException thrown = await ExpectAsync<PepperXException>(() => client.EnumerateKeyRenamesAsync(null, CancellationToken.None), code).ConfigureAwait(false);
                    SdkSuites.AssertEqual(types[code], thrown.GetType(), code + " type");
                    SdkSuites.AssertEqual(expected, thrown.ErrorType, code + " ErrorType");
                    SdkSuites.AssertEqual(status, thrown.StatusCode, code + " status");
                    SdkSuites.AssertEqual(body["Message"]!.GetValue<string>(), thrown.Message, code + " message");
                }
            }

            SdkSuites.AssertEqual(ApiErrorEnum.ClusterUpgradeRequired + 1, ApiErrorEnum.InvalidKey, "InvalidKey follows ClusterUpgradeRequired");
            SdkSuites.AssertEqual(ApiErrorEnum.InvalidKey + 6, ApiErrorEnum.NameCaseConflict, "the seven codes are in order");
        }

        private static Task InvalidKeyContextAsync()
        {
            JsonObject body = _Fixture["Errors"]![0]!["Body"]!.AsObject();
            InvalidKeyException typed = new InvalidKeyException(400, "x", body.ToJsonString());
            SdkSuites.AssertEqual("logs//a.txt", typed.Key, "Key");
            SdkSuites.AssertEqual((InvalidKeyReasonEnum?)InvalidKeyReasonEnum.EmptyPart, typed.Reason, "Reason");
            SdkSuites.AssertEqual("EmptyPart", typed.ReasonText, "ReasonText");
            SdkSuites.AssertEqual(String.Empty, typed.Part, "Part");

            InvalidKeyException longPart = new InvalidKeyException(400, "x", "{\"Error\":\"InvalidKey\",\"context\":{\"key\":\"a/b\",\"reason\":\"longpart\",\"part\":\"b\"}}");
            SdkSuites.AssertEqual((InvalidKeyReasonEnum?)InvalidKeyReasonEnum.LongPart, longPart.Reason, "any case");
            SdkSuites.AssertEqual("b", longPart.Part, "Part in any case");

            InvalidKeyException unknown = new InvalidKeyException(400, "x", "{\"Error\":\"InvalidKey\",\"Context\":{\"Key\":\"a\",\"Reason\":\"SomethingNew\"}}");
            SdkSuites.Assert(unknown.Reason == null, "an unknown reason is null");
            SdkSuites.AssertEqual("SomethingNew", unknown.ReasonText, "and keeps its text");
            SdkSuites.Assert(unknown.Part == null, "no Part");

            InvalidKeyException bare = new InvalidKeyException(400, "x", "{\"Error\":\"InvalidKey\",\"Message\":\"x\"}");
            SdkSuites.Assert(bare.Key == null && bare.Reason == null && bare.Part == null, "no Context");
            SdkSuites.Assert(new InvalidKeyException(400, "x", "not json").Key == null, "a body that is not JSON");
            SdkSuites.Assert(new InvalidKeyException(400, "x").Key == null, "no body");
            return Task.CompletedTask;
        }

        private static async Task LiveListAsync(CancellationToken token)
        {
            using (PepperXRestClient client = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            {
                EnumerationResult<KeyRename> page = await client.EnumerateKeyRenamesAsync(new KeyRenameQuery { MaxResults = 10 }, token).ConfigureAwait(false);
                SdkSuites.Assert(page.Success, "success");
                List<string> all = new List<string>();
                await foreach (KeyRename rename in client.AllKeyRenamesAsync(new KeyRenameQuery { MaxResults = 100 }, token).ConfigureAwait(false)) all.Add(rename.Id);
                SdkSuites.Assert(all.Count >= page.Objects.Count, "every page has at least the first");
                string csv = await client.ExportKeyRenamesCsvAsync(null, token).ConfigureAwait(false);
                SdkSuites.Assert(csv.StartsWith(CsvHeader, StringComparison.Ordinal), "CSV header row");
                string[] lines = csv.TrimEnd('\n').Split('\n');
                SdkSuites.Assert(lines.Length >= all.Count + 1 || csv.Contains('"'), "one CSV row per rename");
                EnumerationResult<KeyRename> none = await client.EnumerateKeyRenamesAsync(new KeyRenameQuery { Container = SdkSuites.NewContainerName() }, token).ConfigureAwait(false);
                SdkSuites.AssertEqual(0, none.Objects.Count, "a container with no renames");
            }
        }

        private static async Task<T> ExpectAsync<T>(Func<Task> action, string what) where T : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (T ex)
            {
                return ex;
            }
            throw new Exception("expected " + typeof(T).Name + ": " + what);
        }

        #endregion
    }
}

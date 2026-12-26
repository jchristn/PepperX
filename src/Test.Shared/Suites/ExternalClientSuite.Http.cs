namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Test.Shared.ExternalClients;

    /// <summary>
    /// T-EXT: cURL with jq against REST and MCP over HTTP, and websocat against the WebSocket listener.
    /// </summary>
    public static partial class ExternalClientSuite
    {
        #region cURL-REST

        private static void AddHttpCases(Action<string, string, ExternalToolEnum[], Func<Ctx, Task>> add)
        {
            ExternalToolEnum[] curl = Tools(ExternalToolEnum.Curl);
            ExternalToolEnum[] curlJq = Tools(ExternalToolEnum.Curl, ExternalToolEnum.Jq);

            add("T-EXT-34", "curl+jq: GET /, HEAD /, and the health route", curlJq, async c =>
            {
                string mode = c.Target.ToString();
                HttpReply root = await CurlAsync(c, c.RestPort, "GET", "/");
                Check.Equal(200, root.Status, "GET /");
                string version = Str(root.Json(), "Version");
                Same("{\"Name\":\"PepperX\",\"Mode\":\"" + mode + "\"}\n", await JqAsync(c, "{Name,Mode}", root.Text, "-c"), "GET / identity");
                HttpReply head = await CurlAsync(c, c.RestPort, "HEAD", "/");
                Check.Equal(200, head.Status, "HEAD /");
                Check.Equal(0, head.Body.Length, "HEAD has no body");
                HttpReply health = await CurlAsync(c, c.RestPort, "GET", "/v1.0/api/health");
                Check.Equal(200, health.Status, "health");
                Same("{\"Status\":\"Healthy\",\"Product\":\"PepperX\",\"Version\":\"" + version + "\",\"Mode\":\"" + mode + "\"}\n", await JqAsync(c, ".", health.Text, "-c"), "health body");
            });

            add("T-EXT-35", "curl+jq: container create, conflict, read, head, list, enumerate, tags, cache, default TTL, RESP index, delete", curlJq, async c =>
            {
                string ct = c.Unique("curlct");
                HttpReply created = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers", "{\"Name\":\"" + ct + "\",\"Tags\":{\"team\":\"platform\"}}", "Content-Type: application/json");
                Check.Equal(201, created.Status, "create");
                Same("{\"Name\":\"" + ct + "\",\"Tags\":{\"team\":\"platform\"},\"ObjectCount\":0,\"TotalBytes\":0}\n", await JqAsync(c, "{Name,Tags,ObjectCount,TotalBytes}", created.Text, "-c"), "created container");
                Check.Equal(409, (await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers", "{\"Name\":\"" + ct + "\"}", "Content-Type: application/json")).Status, "create again is a conflict");
                HttpReply read = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct);
                Same(ct + "\n", await JqAsync(c, ".Name", read.Text, "-r"), "read");
                Check.Equal(200, (await CurlAsync(c, c.RestPort, "HEAD", "/v1.0/containers/" + ct)).Status, "HEAD existing");
                Check.Equal(404, (await CurlAsync(c, c.RestPort, "HEAD", "/v1.0/containers/" + ct + "-missing")).Status, "HEAD missing");
                HttpReply list = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers?prefix=" + ct);
                Same("[\"" + ct + "\"]\n", await JqAsync(c, "[.Objects[].Name]", list.Text, "-c"), "list by prefix");
                HttpReply enumerated = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/enumerate", "{\"Prefix\":\"" + ct + "\",\"MaxResults\":5}", "Content-Type: application/json");
                Same("{\"TotalRecords\":1,\"EndOfResults\":true,\"Names\":[\"" + ct + "\"]}\n", await JqAsync(c, "{TotalRecords,EndOfResults,Names:[.Objects[].Name]}", enumerated.Text, "-c"), "enumerate");
                HttpReply tags = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/tags", "{\"env\":\"staging\",\"team\":\"data\"}", "Content-Type: application/json");
                Same("{\"env\":\"staging\",\"team\":\"data\"}\n", await JqAsync(c, ".Tags", tags.Text, "-c"), "tags replaced");
                HttpReply cache = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/cache");
                Check.Equal(200, cache.Status, "cache");
                Same((c.Target == TestTargetEnum.Durable ? "true" : "false") + "\n", await JqAsync(c, ".Applicable", cache.Text), "the container cache applies only in Durable mode");
                HttpReply ttl = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/default-ttl", "{\"Seconds\":3600}", "Content-Type: application/json");
                Same("3600\n", await JqAsync(c, ".DefaultTtlSeconds", ttl.Text), "default TTL");
                HttpReply cleared = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/default-ttl", "{\"Seconds\":null}", "Content-Type: application/json");
                Same("null\n", await JqAsync(c, ".DefaultTtlSeconds", cleared.Text), "default TTL cleared");
                HttpReply index = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/resp-index", "{\"Index\":15}", "Content-Type: application/json");
                Same("15\n", await JqAsync(c, ".RespDatabaseIndex", index.Text), "RESP index claimed");
                Check.Equal(200, (await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/resp-index", "{\"Index\":null}", "Content-Type: application/json")).Status, "RESP index cleared");
                Check.Equal(204, (await CurlAsync(c, c.RestPort, "DELETE", "/v1.0/containers/" + ct + "?force=true")).Status, "delete");
                Check.Equal(404, (await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct)).Status, "gone");
            });

            add("T-EXT-36", "curl: object PUT, GET, HEAD (with Content-Length), range, metadata, expiry, JSON POST, and DELETE", curlJq, async c =>
            {
                string ct = await RestContainerAsync(c);
                string path = "/v1.0/containers/" + ct + "/object?key=" + Uri.EscapeDataString("dir/hello.txt");
                byte[] body = Encoding.UTF8.GetBytes("hello pepperx over curl");
                HttpReply put = await CurlAsync(c, c.RestPort, "PUT", path, Encoding.UTF8.GetString(body), "Content-Type: text/plain", "x-pepperx-labels: note,curl", "x-pepperx-tags: team=platform&env=dev");
                Check.Equal(201, put.Status, "PUT");
                Same("{\"Key\":\"dir/hello.txt\",\"SizeBytes\":23,\"Md5\":\"" + Md5Hex(body) + "\",\"ContentType\":\"text/plain\",\"Replaced\":false,\"ValueType\":\"String\",\"MemberCount\":0,\"Deleted\":false}\n",
                    await JqAsync(c, "{Key,SizeBytes,Md5,ContentType,Replaced,ValueType,MemberCount,Deleted}", put.Text, "-c"), "write result");
                HttpReply get = await CurlAsync(c, c.RestPort, "GET", path);
                Check.Equal(200, get.Status, "GET");
                SameBytes(body, get.Body, "GET bytes");
                Same(Md5Hex(body), get.Header("x-pepperx-md5"), "x-pepperx-md5");
                Same("String", get.Header("x-pepperx-value-type"), "x-pepperx-value-type");
                HttpReply head = await CurlAsync(c, c.RestPort, "HEAD", path);
                Check.Equal(200, head.Status, "HEAD");
                Same("23", head.Header("Content-Length"), "HEAD reports the size a GET would send");
                Same("text/plain", head.Header("Content-Type"), "HEAD content type");
                Same(Md5Hex(body), head.Header("x-pepperx-md5"), "HEAD x-pepperx-md5");
                HttpReply range = await CurlAsync(c, c.RestPort, "GET", path, null, "Range: bytes=6-12");
                Check.Equal(206, range.Status, "range");
                Same("pepperx", Encoding.UTF8.GetString(range.Body), "range bytes");
                Same("bytes 6-12/23", range.Header("Content-Range"), "Content-Range");
                HttpReply meta = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/object/metadata?key=" + Uri.EscapeDataString("dir/hello.txt"));
                Same("{\"Labels\":[\"note\",\"curl\"],\"Tags\":{\"team\":\"platform\",\"env\":\"dev\"},\"ValueType\":\"String\",\"SizeBytes\":23}\n", await JqAsync(c, "{Labels,Tags,ValueType,SizeBytes}", meta.Text, "-c"), "metadata");
                HttpReply updated = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/object/metadata?key=" + Uri.EscapeDataString("dir/hello.txt"), "{\"Labels\":[\"reviewed\"],\"Tags\":null,\"Object\":{\"step\":2}}", "Content-Type: application/json");
                Check.Equal(200, updated.Status, "metadata update");
                HttpReply meta2 = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/object/metadata?key=" + Uri.EscapeDataString("dir/hello.txt"));
                Same("{\"Labels\":[\"reviewed\"],\"Tags\":{\"team\":\"platform\",\"env\":\"dev\"},\"Object\":{\"step\":2}}\n", await JqAsync(c, "{Labels,Tags,Object}", meta2.Text, "-c"), "labels replaced, tags kept, object set");
                HttpReply expiry = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/object/expiry?key=" + Uri.EscapeDataString("dir/hello.txt"), "{\"ExpiresUtc\":\"2099-01-01T00:00:00Z\"}", "Content-Type: application/json");
                Same("{\"Applied\":true,\"ExpiresUtc\":\"2099-01-01T00:00:00.000000Z\"}\n", await JqAsync(c, "{Applied,ExpiresUtc}", expiry.Text, "-c"), "expiry set");
                HttpReply persist = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/object/expiry?key=" + Uri.EscapeDataString("dir/hello.txt"), "{}", "Content-Type: application/json");
                Same("{\"Applied\":true,\"ExpiresUtc\":null}\n", await JqAsync(c, "{Applied,ExpiresUtc}", persist.Text, "-c"), "expiry cleared");
                HttpReply posted = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/object?key=json1", "{\"ContentType\":\"text/plain\",\"DataBase64\":\"aGVsbG8=\",\"Labels\":[\"b64\"]}", "Content-Type: application/json");
                Check.Equal(201, posted.Status, "POST JSON write");
                Same("hello", (await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/object?key=json1")).Text, "POSTed bytes");
                Check.Equal(409, (await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/object?key=json1&nooverwrite=true", "x")).Status, "nooverwrite");
                Check.Equal(204, (await CurlAsync(c, c.RestPort, "DELETE", path)).Status, "DELETE");
                Check.Equal(404, (await CurlAsync(c, c.RestPort, "GET", path)).Status, "gone");
                await RestDropAsync(c, ct);
            });

            add("T-EXT-37", "curl+jq: object listing, enumeration in one and every container, value type filters, and search indexes", curlJq, async c =>
            {
                string ct = await RestContainerAsync(c);
                Check.Equal(201, (await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/object?key=metrics/cpu.json", "{\"cpu\":1}", "Content-Type: application/json", "x-pepperx-labels: metric,cpu")).Status, "write cpu");
                Check.Equal(201, (await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/object?key=metrics/mem.json", "{\"mem\":2}", "Content-Type: application/json", "x-pepperx-labels: metric")).Status, "write mem");
                Check.Equal(200, (await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/command?key=user:1", "{\"Command\":\"HSET\",\"Arguments\":[\"name\",\"ada\",\"age\",36]}", "Content-Type: application/json")).Status, "HSET user:1");
                HttpReply listed = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/objects?ordering=KeyAscending");
                Same("[\"metrics/cpu.json\",\"metrics/mem.json\",\"user:1\"]\n", await JqAsync(c, "[.Objects[].Key]", listed.Text, "-c"), "list");
                HttpReply hashes = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/objects?valueType=Hash");
                Same("[{\"Key\":\"user:1\",\"ValueType\":\"Hash\",\"MemberCount\":2}]\n", await JqAsync(c, "[.Objects[]|{Key,ValueType,MemberCount}]", hashes.Text, "-c"), "valueType filter");
                HttpReply labelled = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/objects/enumerate", "{\"Labels\":[\"metric\",\"cpu\"]}", "Content-Type: application/json");
                Same("[\"metrics/cpu.json\"]\n", await JqAsync(c, "[.Objects[].Key]", labelled.Text, "-c"), "labels are conjunctive");
                HttpReply all = await CurlAsync(c, c.RestPort, "POST", "/v1.0/objects/enumerate", "{\"Containers\":[\"" + ct + "\"],\"Prefix\":\"metrics/\",\"Ordering\":\"KeyDescending\"}", "Content-Type: application/json");
                Same("{\"TotalRecords\":2,\"Keys\":[\"metrics/mem.json\",\"metrics/cpu.json\"]}\n", await JqAsync(c, "{TotalRecords,Keys:[.Objects[].Key]}", all.Text, "-c"), "cross-container search");
                HttpReply create = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/command", "{\"Command\":\"FT.CREATE\",\"Arguments\":[\"idx:users\",\"ON\",\"HASH\",\"PREFIX\",1,\"user:\",\"SCHEMA\",\"name\",\"TEXT\",\"age\",\"NUMERIC\"]}", "Content-Type: application/json");
                Same("{\"Reply\":\"OK\"}", create.Text, "FT.CREATE");
                HttpReply indexes = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/indexes");
                Same("{\"Indexes\":[\"idx:users\"]}", indexes.Text, "indexes");
                HttpReply info = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/indexes/" + Uri.EscapeDataString("idx:users"));
                Same("{\"index_name\":\"idx:users\",\"attributes\":[\"name\",\"age\"]}\n", await JqAsync(c, "{index_name,attributes:[.attributes[].identifier]}", info.Text, "-c"), "index info");
                Check.Equal(404, (await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/indexes/nope")).Status, "unknown index");
                HttpReply search = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/command", "{\"Command\":\"FT.SEARCH\",\"Arguments\":[\"idx:users\",\"@name:ada\",\"NOCONTENT\"]}", "Content-Type: application/json");
                Same("{\"total_results\":1,\"ids\":[\"user:1\"]}\n", await JqAsync(c, "{total_results:.Reply.total_results,ids:[.Reply.results[].id]}", search.Text, "-c"), "FT.SEARCH");
                await RestDropAsync(c, ct);
            });

            add("T-EXT-38", "curl+jq: REST multipart upload: initiate, part, list, complete, read, and abort", curlJq, async c =>
            {
                string ct = await RestContainerAsync(c);
                HttpReply initiated = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/multipart-uploads?key=mp.bin");
                Check.Equal(201, initiated.Status, "initiate");
                string upload = (await JqAsync(c, ".UploadId", initiated.Text, "-r")).Trim();
                HttpReply part = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/multipart-uploads/" + upload + "/parts/1", "one part body");
                Check.Equal(200, part.Status, "part");
                string partEtag = (await JqAsync(c, ".ETag", part.Text, "-r")).Trim();
                Same(Md5Hex(Encoding.UTF8.GetBytes("one part body")), partEtag.Trim('"'), "part ETag is its MD5");
                HttpReply parts = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/multipart-uploads/" + upload + "/parts");
                Same("[1]\n", await JqAsync(c, "[.Parts[].PartNumber]", parts.Text, "-c"), "list parts");
                HttpReply uploads = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/multipart-uploads");
                Same("[\"mp.bin\"]\n", await JqAsync(c, "[.Uploads[].Key]", uploads.Text, "-c"), "list uploads");
                HttpReply complete = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/multipart-uploads/" + upload + "/complete", "{\"Parts\":[{\"PartNumber\":1,\"ETag\":" + JsonSerializer.Serialize(partEtag) + "}]}", "Content-Type: application/json");
                Check.Equal(200, complete.Status, "complete: " + complete.Text);
                Same("one part body", (await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/object?key=mp.bin")).Text, "assembled object");
                HttpReply abortable = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/multipart-uploads?key=abort.bin");
                string abortId = (await JqAsync(c, ".UploadId", abortable.Text, "-r")).Trim();
                Check.Equal(204, (await CurlAsync(c, c.RestPort, "DELETE", "/v1.0/containers/" + ct + "/multipart-uploads/" + abortId)).Status, "abort");
                Same("[]\n", await JqAsync(c, "[.Uploads[].Key]", (await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/multipart-uploads")).Text, "-c"), "no uploads left");
                await RestDropAsync(c, ct);
            });

            add("T-EXT-39", "curl: /command replies for each reply kind, a Redis error verbatim, and a refused command", curl, async c =>
            {
                string ct = c.Unique("curlcmd");
                string Cmd(string key, string body)
                {
                    return "/v1.0/containers/" + ct + "/command" + (key.Length == 0 ? String.Empty : "?key=" + Uri.EscapeDataString(key));
                }
                async Task Expect(string key, string body, int status, string reply)
                {
                    HttpReply r = await CurlAsync(c, c.RestPort, "POST", Cmd(key, body), body, "Content-Type: application/json");
                    Check.Equal(status, r.Status, body + ": " + r.Text);
                    Same(reply, r.Text, body);
                }
                await Expect("s", "{\"Command\":\"SET\",\"Arguments\":[\"v\"]}", 200, "{\"Reply\":\"OK\"}");
                await Expect("s", "{\"Command\":\"GET\"}", 200, "{\"Reply\":\"v\"}");
                await Expect("missing", "{\"Command\":\"GET\"}", 200, "{\"Reply\":null}");
                await Expect("h", "{\"Command\":\"HSET\",\"Arguments\":[\"a\",\"1\",\"b\",2]}", 200, "{\"Reply\":2}");
                await Expect("h", "{\"Command\":\"HGETALL\"}", 200, "{\"Reply\":{\"a\":\"1\",\"b\":\"2\"}}");
                await Expect("z", "{\"Command\":\"ZADD\",\"Arguments\":[1.5,\"m\"]}", 200, "{\"Reply\":1}");
                await Expect("z", "{\"Command\":\"ZSCORE\",\"Arguments\":[\"m\"]}", 200, "{\"Reply\":1.5}");
                await Expect("l", "{\"Command\":\"RPUSH\",\"Arguments\":[\"x\",\"y\"]}", 200, "{\"Reply\":2}");
                await Expect("l", "{\"Command\":\"LRANGE\",\"Arguments\":[0,-1]}", 200, "{\"Reply\":[\"x\",\"y\"]}");
                await Expect("set", "{\"Command\":\"SADD\",\"Arguments\":[\"q\"]}", 200, "{\"Reply\":1}");
                await Expect("set", "{\"Command\":\"SISMEMBER\",\"Arguments\":[\"q\"]}", 200, "{\"Reply\":1}");
                await Expect("b", "{\"Command\":\"SET\",\"Arguments\":[\"/w==\"],\"ArgumentEncoding\":\"Base64\"}", 200, "{\"Reply\":\"OK\"}");
                await Expect("b", "{\"Command\":\"GET\"}", 200, "{\"Reply\":\"/w==\",\"ReplyEncoding\":\"Base64\"}");
                await Expect("h", "{\"Command\":\"LPUSH\",\"Arguments\":[\"x\"]}", 400, "{\"Error\":\"CommandError\",\"Message\":\"WRONGTYPE Operation against a key holding the wrong kind of value\",\"StatusCode\":400}");
                await Expect("", "{\"Command\":\"DBSIZE\"}", 200, "{\"Reply\":6}");
                HttpReply refused = await CurlAsync(c, c.RestPort, "POST", Cmd("", String.Empty), "{\"Command\":\"BLPOP\",\"Arguments\":[\"l\",0]}", "Content-Type: application/json");
                Check.Equal(400, refused.Status, "BLPOP refused");
                Same("CommandNotAllowed", Str(refused.Json(), "Error"), "CommandNotAllowed");
                await RestDropAsync(c, ct);
            });

            add("T-EXT-40", "curl: /transaction commits with a runtime error in place, aborts on a changed watch, and EXECABORTs on a bad command", curl, async c =>
            {
                string ct = c.Unique("curltx");
                string path = "/v1.0/containers/" + ct + "/transaction";
                HttpReply committed = await CurlAsync(c, c.RestPort, "POST", path, "{\"Commands\":[{\"Key\":\"n\",\"Command\":\"INCRBY\",\"Arguments\":[5]},{\"Key\":\"n\",\"Command\":\"LPUSH\",\"Arguments\":[\"x\"]},{\"Key\":\"l\",\"Command\":\"RPUSH\",\"Arguments\":[\"a\",\"b\"]}]}", "Content-Type: application/json");
                Check.Equal(200, committed.Status, "commit");
                Same("{\"Executed\":true,\"Replies\":[5,{\"Error\":\"WRONGTYPE Operation against a key holding the wrong kind of value\"},2]}", committed.Text, "replies in order");
                HttpReply head = await CurlAsync(c, c.RestPort, "HEAD", "/v1.0/containers/" + ct + "/object?key=n");
                long version = Int64.Parse(head.Header("x-pepperx-version"), CultureInfo.InvariantCulture);
                Check.Equal(200, (await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/command?key=n", "{\"Command\":\"INCR\"}", "Content-Type: application/json")).Status, "change n");
                HttpReply aborted = await CurlAsync(c, c.RestPort, "POST", path, "{\"Watch\":[{\"Key\":\"n\",\"Version\":" + version + "}],\"Commands\":[{\"Key\":\"n\",\"Command\":\"INCR\"}]}", "Content-Type: application/json");
                Same("{\"Executed\":false,\"Replies\":null}", aborted.Text, "watch abort");
                HttpReply current = await CurlAsync(c, c.RestPort, "HEAD", "/v1.0/containers/" + ct + "/object?key=n");
                HttpReply watched = await CurlAsync(c, c.RestPort, "POST", path, "{\"Watch\":[{\"Key\":\"n\",\"Version\":" + current.Header("x-pepperx-version") + "}],\"Commands\":[{\"Key\":\"n\",\"Command\":\"INCR\"}]}", "Content-Type: application/json");
                Same("{\"Executed\":true,\"Replies\":[7]}", watched.Text, "unchanged watch commits");
                HttpReply bad = await CurlAsync(c, c.RestPort, "POST", path, "{\"Commands\":[{\"Key\":\"n\",\"Command\":\"INCR\"},{\"Key\":\"l\",\"Command\":\"RPUSH\"}]}", "Content-Type: application/json");
                Check.Equal(400, bad.Status, "bad command");
                Same("CommandError", Str(bad.Json(), "Error"), "CommandError");
                Same("EXECABORT Transaction discarded because of previous errors: Commands[1] (RPUSH): ERR wrong number of arguments for 'rpush' command", Str(bad.Json(), "Message"), "EXECABORT names the entry");
                Same("{\"Reply\":\"7\"}", (await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/command?key=n", "{\"Command\":\"GET\"}", "Content-Type: application/json")).Text, "nothing ran");
                await RestDropAsync(c, ct);
            });

            add("T-EXT-41", "curl: envelope PUT and GET for a hash, list, set, and sorted set, paging, and a malformed envelope", curl, async c =>
            {
                string ct = await RestContainerAsync(c);
                string[][] samples = new string[][]
                {
                    new string[] { "h", "{\"Type\":\"Hash\",\"Value\":{\"b\":\"2\",\"a\":\"1\"}}", "{\"Type\":\"Hash\",\"Encoding\":\"Utf8\",\"Count\":2,\"Value\":{\"a\":\"1\",\"b\":\"2\"}}" },
                    new string[] { "l", "{\"Type\":\"List\",\"Value\":[\"x\",\"y\",\"z\"]}", "{\"Type\":\"List\",\"Encoding\":\"Utf8\",\"Count\":3,\"Value\":[\"x\",\"y\",\"z\"]}" },
                    new string[] { "s", "{\"Type\":\"Set\",\"Value\":[\"m\"]}", "{\"Type\":\"Set\",\"Encoding\":\"Utf8\",\"Count\":1,\"Value\":[\"m\"]}" },
                    new string[] { "z", "{\"Type\":\"SortedSet\",\"Value\":[{\"Member\":\"b\",\"Score\":2},{\"Member\":\"a\",\"Score\":1}]}", "{\"Type\":\"SortedSet\",\"Encoding\":\"Utf8\",\"Count\":2,\"Value\":[{\"Member\":\"a\",\"Score\":1},{\"Member\":\"b\",\"Score\":2}]}" }
                };
                foreach (string[] sample in samples)
                {
                    string path = "/v1.0/containers/" + ct + "/object?key=" + sample[0];
                    HttpReply put = await CurlAsync(c, c.RestPort, "PUT", path, sample[1], "Content-Type: " + EnvelopeType);
                    Check.Equal(201, put.Status, "PUT envelope " + sample[0] + ": " + put.Text);
                    HttpReply get = await CurlAsync(c, c.RestPort, "GET", path);
                    Same(sample[2], get.Text, "GET envelope " + sample[0]);
                    Same(EnvelopeType, get.Header("Content-Type"), "envelope content type");
                    Same("\"" + Md5Hex(get.Body) + "\"", get.Header("ETag"), "envelope ETag");
                }
                HttpReply page = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/object?key=l&offset=1&count=1");
                Same("{\"Type\":\"List\",\"Encoding\":\"Utf8\",\"Count\":3,\"Value\":[\"y\"]}", page.Text, "a page of the list");
                HttpReply bad = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/object?key=bad", "{\"Type\":\"Set\",\"Value\":[\"a\",\"a\"]}", "Content-Type: " + EnvelopeType);
                Check.Equal(400, bad.Status, "malformed envelope");
                Same("InvalidValueEnvelope", Str(bad.Json(), "Error"), "InvalidValueEnvelope");
                Check.True(Str(bad.Json(), "Message").Contains("$.Value[1]", StringComparison.Ordinal), "the message names the JSON path: " + bad.Text);
                await RestDropAsync(c, ct);
            });

            add("T-EXT-42", "curl+jq: /openapi.json fetches and parses, with the route families present", curlJq, async c =>
            {
                HttpReply openApi = await CurlAsync(c, c.RestPort, "GET", "/openapi.json");
                Check.Equal(200, openApi.Status, "openapi.json");
                Same("3.0.3\n", await JqAsync(c, ".openapi", openApi.Text, "-r"), "OpenAPI version");
                string[] required = new string[]
                {
                    "/", "/v1.0/api/health", "/v1.0/containers", "/v1.0/containers/{container}", "/v1.0/containers/{container}/object",
                    "/v1.0/containers/{container}/object/metadata", "/v1.0/containers/{container}/object/expiry", "/v1.0/containers/{container}/command",
                    "/v1.0/containers/{container}/transaction", "/v1.0/containers/{container}/indexes", "/v1.0/objects/enumerate",
                    "/v1.0/backups", "/v1.0/admin/memory", "/v1.0/admin/settings", "/v1.0/admin/stats"
                };
                string filter = "[" + String.Join(",", required.Select(r => "(.paths | has(" + JsonSerializer.Serialize(r) + "))")) + "] | all";
                Same("true\n", await JqAsync(c, filter, openApi.Text), "every route family is in the document");
                Same("true\n", await JqAsync(c, "[.paths[][] | objects | has(\"responses\")] | all", openApi.Text), "every operation has responses");
            });

            add("T-EXT-43", "curl+jq: admin stats, nodes, settings without secrets, and request history", curlJq, async c =>
            {
                HttpReply stats = await CurlAsync(c, c.RestPort, "GET", "/v1.0/admin/stats");
                Check.Equal(200, stats.Status, "stats");
                Same(c.Target + "\n", await JqAsync(c, ".Mode", stats.Text, "-r"), "stats mode");
                HttpReply nodes = await CurlAsync(c, c.RestPort, "GET", "/v1.0/admin/nodes");
                Check.Equal(200, nodes.Status, "nodes");
                HttpReply settings = await CurlAsync(c, c.RestPort, "GET", "/v1.0/admin/settings");
                Check.Equal(200, settings.Status, "settings");
                Same(c.Target + "\n", await JqAsync(c, ".Mode", settings.Text, "-r"), "settings mode");
                Check.False(settings.Text.Contains(ExternalClientServer.SecretKey, StringComparison.Ordinal) || settings.Text.Contains("SecretKey", StringComparison.OrdinalIgnoreCase) || settings.Text.Contains("AccessKey", StringComparison.OrdinalIgnoreCase), "no S3 keys in settings");
                Same("[\"MCP\",\"RESP\",\"REST\",\"S3\",\"WebSockets\"]\n", await JqAsync(c, "[.Protocols[] | select(.Enabled) | .Name] | sort", settings.Text, "-c"), "every listener enabled");
                HttpReply history = await CurlAsync(c, c.RestPort, "GET", "/v1.0/api/request-history?maxResults=5");
                Check.Equal(200, history.Status, "request history");
                HttpReply summary = await CurlAsync(c, c.RestPort, "GET", "/v1.0/api/request-history/summary");
                Check.Equal(200, summary.Status, "request history summary");
            });

            add("T-EXT-44", "curl+jq: the memory routes in each mode", curlJq, async c =>
            {
                HttpReply memory = await CurlAsync(c, c.RestPort, "GET", "/v1.0/admin/memory");
                Check.Equal(200, memory.Status, "memory");
                HttpReply top = await CurlAsync(c, c.RestPort, "GET", "/v1.0/admin/memory/top-keys?count=3");
                Check.Equal(200, top.Status, "top keys");
                if (c.Target == TestTargetEnum.Memory)
                {
                    Same("{\"Applicable\":true,\"Mode\":\"Memory\",\"EvictionPolicy\":\"noeviction\",\"MaxMemoryBytes\":536870912}\n", await JqAsync(c, "{Applicable,Mode,EvictionPolicy,MaxMemoryBytes}", memory.Text, "-c"), "memory report");
                    Same("true\n", await JqAsync(c, ".Applicable and (.Keys | length) <= 3", top.Text), "top keys");
                    HttpReply bad = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/admin/memory", "{\"EvictionSampleSize\":0}", "Content-Type: application/json");
                    Check.Equal(400, bad.Status, "an out-of-range value is a 400");
                    Check.True(bad.Text.Contains("EvictionSampleSize", StringComparison.Ordinal), "the 400 names the field: " + bad.Text);
                }
                else
                {
                    Same("{\"Applicable\":false,\"Mode\":\"Durable\"}\n", await JqAsync(c, "{Applicable,Mode}", memory.Text, "-c"), "memory report on Durable");
                    Same("false\n", await JqAsync(c, ".Applicable", top.Text), "top keys on Durable");
                    HttpReply refused = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/admin/memory", "{\"EvictionPolicy\":\"allkeys-lru\"}", "Content-Type: application/json");
                    Check.Equal(409, refused.Status, "PUT memory on Durable");
                    Same("NotSupportedInMode", Str(refused.Json(), "Error"), "NotSupportedInMode");
                }
            });

            add("T-EXT-45", "curl+jq: backups (Durable: create, list, read, restore, delete; Memory: 409)", curlJq, async c =>
            {
                string ct = await RestContainerAsync(c);
                Check.Equal(201, (await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/object?key=keep.txt", "keep me")).Status, "write");
                HttpReply created = await CurlAsync(c, c.RestPort, "POST", "/v1.0/backups", "{\"Name\":\"ext\",\"Container\":\"" + ct + "\"}", "Content-Type: application/json");
                if (c.Target == TestTargetEnum.Memory)
                {
                    Check.Equal(409, created.Status, "backup refused in Memory mode");
                    Same("NotSupportedInMode", Str(created.Json(), "Error"), "NotSupportedInMode");
                    Check.Equal(409, (await CurlAsync(c, c.RestPort, "GET", "/v1.0/backups")).Status, "list refused");
                    await RestDropAsync(c, ct);
                    return;
                }

                Check.Equal(201, created.Status, "backup: " + created.Text);
                Same("{\"Name\":\"ext\",\"State\":\"Completed\",\"ObjectCount\":1}\n", await JqAsync(c, "{Name,State,ObjectCount}", created.Text, "-c"), "backup record");
                string id = (await JqAsync(c, ".Id", created.Text, "-r")).Trim();
                Same("true\n", await JqAsync(c, "[.Backups[]?.Id // .Objects[]?.Id] | index(\"" + id + "\") != null", (await CurlAsync(c, c.RestPort, "GET", "/v1.0/backups?container=" + ct)).Text), "listed");
                Same("Completed\n", await JqAsync(c, ".State", (await CurlAsync(c, c.RestPort, "GET", "/v1.0/backups/" + id)).Text, "-r"), "read");
                string restored = c.Unique("restored");
                HttpReply restore = await CurlAsync(c, c.RestPort, "POST", "/v1.0/backups/" + id + "/restore", "{\"TargetContainer\":\"" + restored + "\"}", "Content-Type: application/json");
                Check.Equal(200, restore.Status, "restore: " + restore.Text);
                Same("1\n", await JqAsync(c, ".ObjectsRestored", restore.Text), "one object restored");
                Same("keep me", (await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + restored + "/object?key=keep.txt")).Text, "restored bytes");
                Check.Equal(204, (await CurlAsync(c, c.RestPort, "DELETE", "/v1.0/backups/" + id)).Status, "delete backup");
                Check.Equal(404, (await CurlAsync(c, c.RestPort, "GET", "/v1.0/backups/" + id)).Status, "backup gone");
                await RestDropAsync(c, restored);
                await RestDropAsync(c, ct);
            });

            add("T-EXT-46", "curl: MCP initialize returns a session id, and requests without it are refused", curl, async c =>
            {
                HttpReply init = await McpPostAsync(c, null, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"curl\",\"version\":\"1.0\"}}}");
                Check.Equal(200, init.Status, "initialize");
                string session = init.Header("MCP-Session-Id");
                Check.True(session.Length > 0, "MCP-Session-Id header");
                JsonElement result = McpBody(init).GetProperty("result");
                Same("2025-03-26", Str(result, "protocolVersion"), "negotiated revision");
                Same("PepperX", Str(result.GetProperty("serverInfo"), "name"), "server name");
                Check.Equal(202, (await McpPostAsync(c, session, "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}")).Status, "initialized notification is accepted");
                Same("{}", McpBody(await McpPostAsync(c, session, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}")).GetProperty("result").GetRawText(), "ping");
                HttpReply missing = await McpPostAsync(c, null, "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/list\"}");
                Check.Equal(400, missing.Status, "no session id");
                Check.True(missing.Text.Contains("Missing MCP-Session-Id header", StringComparison.Ordinal), "the refusal says why: " + missing.Text);
                Same("-32601", Str(McpBody(await McpPostAsync(c, session, "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"pepperx_stats\"}")).GetProperty("error"), "code"), "a tool name as the method is -32601");
            });

            add("T-EXT-47", "curl+jq: MCP tools/list returns exactly the 55 documented tools", curlJq, async c =>
            {
                string session = await McpSessionAsync(c);
                HttpReply list = await McpPostAsync(c, session, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
                string names = await JqAsync(c, "[.result.tools[].name] | sort | join(\",\")", McpBody(list).GetRawText(), "-r");
                Same(String.Join(",", new string[]
                {
                    "pepperx_analytics", "pepperx_backup_create", "pepperx_backup_delete", "pepperx_backup_list", "pepperx_backup_read", "pepperx_backup_restore",
                    "pepperx_clone_create", "pepperx_clone_read", "pepperx_cluster", "pepperx_command", "pepperx_container_create", "pepperx_container_delete",
                    "pepperx_container_enumerate", "pepperx_container_lineage", "pepperx_container_list", "pepperx_container_read", "pepperx_container_set_default_ttl", "pepperx_container_set_retention",
                    "pepperx_container_set_versioning", "pepperx_container_update_tags", "pepperx_file_delete", "pepperx_file_delete_cancel", "pepperx_file_delete_read", "pepperx_file_hold_list", "pepperx_file_hold_release", "pepperx_file_list", "pepperx_file_read", "pepperx_file_stat", "pepperx_file_write",
                    "pepperx_job_cancel", "pepperx_job_get", "pepperx_job_kinds", "pepperx_job_list", "pepperx_job_retry", "pepperx_job_schedule_list",
                    "pepperx_job_schedule_run", "pepperx_job_schedule_update", "pepperx_job_summary", "pepperx_key_renames", "pepperx_liveness_list", "pepperx_memory_stats",
                    "pepperx_memory_top_keys", "pepperx_memory_update", "pepperx_nodes", "pepperx_object_delete", "pepperx_object_enumerate", "pepperx_object_exists",
                    "pepperx_object_read", "pepperx_object_read_metadata", "pepperx_object_restore_version", "pepperx_object_set_expiry", "pepperx_object_update_metadata", "pepperx_object_versions",
                    "pepperx_object_write", "pepperx_search", "pepperx_snapshot_create", "pepperx_snapshot_delete", "pepperx_snapshot_list", "pepperx_snapshot_object_list",
                    "pepperx_snapshot_object_read", "pepperx_snapshot_read", "pepperx_snapshot_restore", "pepperx_snapshot_schedule_list", "pepperx_snapshot_schedule_read", "pepperx_snapshot_space",
                    "pepperx_stats", "pepperx_storage_health", "pepperx_storage_job_list", "pepperx_storage_policy_list", "pepperx_transaction"
                }) + "\n", names, "tool names");
                Same("true\n", await JqAsync(c, "[.result.tools[] | .inputSchema.type == \"object\" and (.description | length) > 0] | all", McpBody(list).GetRawText()), "every tool has a schema and a description");
            });

            add("T-EXT-48", "curl: MCP tools/call writes, reads, runs a command and a transaction, and reports a tool error", curl, async c =>
            {
                string session = await McpSessionAsync(c);
                string ct = c.Unique("mcp");
                async Task<string> Call(string name, string arguments)
                {
                    HttpReply r = await McpPostAsync(c, session, "{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/call\",\"params\":{\"name\":\"" + name + "\",\"arguments\":" + arguments + "}}");
                    Check.Equal(200, r.Status, name);
                    JsonElement res = McpBody(r).GetProperty("result");
                    JsonElement isError;
                    if (res.TryGetProperty("isError", out isError) && isError.GetBoolean()) return "ERROR " + res.GetProperty("content")[0].GetProperty("text").GetString();
                    return res.GetProperty("content")[0].GetProperty("text").GetString()!;
                }
                Check.True((await Call("pepperx_container_create", "{\"name\":\"" + ct + "\"}")).Contains("\"Name\":\"" + ct + "\"", StringComparison.Ordinal), "container created");
                string written = await Call("pepperx_object_write", "{\"container\":\"" + ct + "\",\"key\":\"note\",\"dataBase64\":\"aGVsbG8gZnJvbSBNQ1A=\",\"contentType\":\"text/plain\"}");
                Same("{\"Key\":\"note\",\"SizeBytes\":14,\"ValueType\":\"String\"}", Compact(Pick(written, "Key", "SizeBytes", "ValueType")), "write result");
                string read = await Call("pepperx_object_read", "{\"container\":\"" + ct + "\",\"key\":\"note\"}");
                Same("aGVsbG8gZnJvbSBNQ1A=", Str(Json(read, "read"), "DataBase64"), "read bytes");
                Same("{\"Reply\":7}", await Call("pepperx_command", "{\"container\":\"" + ct + "\",\"key\":\"n\",\"command\":\"INCRBY\",\"arguments\":[7]}"), "command");
                Same("{\"Executed\":true,\"Replies\":[8,\"OK\"]}", await Call("pepperx_transaction", "{\"container\":\"" + ct + "\",\"commands\":[{\"key\":\"n\",\"command\":\"INCR\"},{\"key\":\"s\",\"command\":\"SET\",\"arguments\":[\"v\"]}]}"), "transaction");
                Same("ERROR CommandError: WRONGTYPE Operation against a key holding the wrong kind of value", await Call("pepperx_command", "{\"container\":\"" + ct + "\",\"key\":\"n\",\"command\":\"LPUSH\",\"arguments\":[\"x\"]}"), "a Redis error is a tool error");
                Check.True((await Call("pepperx_container_read", "{\"container\":\"" + ct + "-missing\"}")).StartsWith("ERROR ", StringComparison.Ordinal), "a missing container is a tool error");
                Check.False((await Call("pepperx_container_delete", "{\"container\":\"" + ct + "\",\"force\":true}")).StartsWith("ERROR ", StringComparison.Ordinal), "container deleted");
            });
        }

        private static async Task<string> RestContainerAsync(Ctx c)
        {
            string ct = c.Unique("curl");
            HttpReply created = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers", "{\"Name\":\"" + ct + "\"}", "Content-Type: application/json").ConfigureAwait(false);
            Check.Equal(201, created.Status, "create container " + ct + ": " + created.Text);
            return ct;
        }

        private static async Task RestDropAsync(Ctx c, string ct)
        {
            HttpReply deleted = await CurlAsync(c, c.RestPort, "DELETE", "/v1.0/containers/" + ct + "?force=true").ConfigureAwait(false);
            Check.Equal(204, deleted.Status, "delete container " + ct + ": " + deleted.Text);
        }

        private static string Pick(string json, params string[] properties)
        {
            JsonElement root = Json(json, "tool result");
            Dictionary<string, JsonElement> picked = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (string p in properties) picked[p] = root.GetProperty(p);
            return JsonSerializer.Serialize(picked);
        }

        private static async Task<HttpReply> McpPostAsync(Ctx c, string? session, string body)
        {
            List<string> headers = new List<string> { "Content-Type: application/json", "Accept: application/json, text/event-stream" };
            if (session != null) headers.Add("MCP-Session-Id: " + session);
            return await CurlAsync(c, c.Server.McpHttpPort, "POST", "/mcp", body, headers.ToArray()).ConfigureAwait(false);
        }

        private static async Task<string> McpSessionAsync(Ctx c)
        {
            HttpReply init = await McpPostAsync(c, null, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"curl\",\"version\":\"1.0\"}}}").ConfigureAwait(false);
            Check.Equal(200, init.Status, "initialize");
            string session = init.Header("MCP-Session-Id");
            await McpPostAsync(c, session, "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}").ConfigureAwait(false);
            return session;
        }

        private static JsonElement McpBody(HttpReply reply)
        {
            // Streamable HTTP may answer with JSON or with an event stream carrying the JSON in a data line.
            if (reply.Header("Content-Type").StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                string data = String.Join("\n", reply.Text.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l.Substring(5).Trim()));
                return Json(data, "MCP event data");
            }
            return Json(reply.Text, "MCP reply");
        }

        private static async Task<HttpReply> CurlAsync(Ctx c, int port, string method, string path, string? body = null, params string[] headers)
        {
            ExternalTool curl = Tool(ExternalToolEnum.Curl);
            ExternalRunRequest request = new ExternalRunRequest("-sS", "-i");
            if (method == "HEAD") request.Arguments.Add("--head");
            else
            {
                request.Arguments.Add("-X");
                request.Arguments.Add(method);
            }
            foreach (string header in headers)
            {
                request.Arguments.Add("-H");
                request.Arguments.Add(header);
            }
            if (body != null)
            {
                string file = "curl-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".body";
                c.WriteFile(file, Encoding.UTF8.GetBytes(body));
                request.Arguments.Add("--data-binary");
                request.Arguments.Add("@" + file);
            }
            request.Arguments.Add("http://" + curl.ServerHost + ":" + port.ToString(CultureInfo.InvariantCulture) + path);
            request.WorkDirectory = c.Work;
            request.Timeout = TimeSpan.FromMinutes(2);
            ExternalRunResult result = await curl.RunAsync(request, c.Token).ConfigureAwait(false);
            Ok(result, "curl " + method + " " + path);
            return HttpReply.Parse(result.OutputBytes, result.Describe());
        }

        private static async Task<string> JqAsync(Ctx c, string filter, string input, params string[] flags)
        {
            ExternalTool jq = Tool(ExternalToolEnum.Jq);
            ExternalRunRequest request = new ExternalRunRequest(flags);
            request.Arguments.Add(filter);
            request.Input = Encoding.UTF8.GetBytes(input);
            request.Timeout = TimeSpan.FromMinutes(1);
            ExternalRunResult result = await jq.RunAsync(request, c.Token).ConfigureAwait(false);
            Ok(result, "jq " + filter + " on " + (input.Length > 300 ? input.Substring(0, 300) + "..." : input));
            return result.Output.Replace("\r\n", "\n");
        }

        #endregion

        #region websocat

        private static void AddWebsocketCases(Action<string, string, ExternalToolEnum[], Func<Ctx, Task>> add)
        {
            ExternalToolEnum[] ws = Tools(ExternalToolEnum.Websocat);

            add("T-EXT-49", "websocat: connect and Health", ws, async c =>
            {
                string version = Str(Json(await c.Server.Client.GetStringAsync("/", c.Token), "GET /"), "Version");
                ExternalRunResult result = await WebsocatOnceAsync(c, "{\"RequestId\":\"h1\",\"Operation\":\"Health\"}");
                Same("{\"RequestId\":\"h1\",\"Type\":\"Response\",\"Success\":true,\"StatusCode\":200,\"Result\":{\"Name\":\"PepperX\",\"Version\":\"" + version + "\",\"Mode\":\"" + c.Target + "\"}}\n", result.Output, "Health response");
            });

            add("T-EXT-50", "websocat: a Command and its typed reply, and a Redis error as a failed response", ws, async c =>
            {
                string ct = c.Unique("wsc");
                Same("{\"RequestId\":\"c1\",\"Type\":\"Response\",\"Success\":true,\"StatusCode\":200,\"Result\":{\"Reply\":2}}\n",
                    (await WebsocatOnceAsync(c, "{\"RequestId\":\"c1\",\"Operation\":\"Command\",\"Container\":\"" + ct + "\",\"Key\":\"h\",\"Body\":{\"Command\":\"HSET\",\"Arguments\":[\"f\",\"v\",\"n\",1]}}")).Output, "HSET");
                Same("{\"RequestId\":\"c2\",\"Type\":\"Response\",\"Success\":true,\"StatusCode\":200,\"Result\":{\"Reply\":{\"f\":\"v\",\"n\":\"1\"}}}\n",
                    (await WebsocatOnceAsync(c, "{\"RequestId\":\"c2\",\"Operation\":\"Command\",\"Container\":\"" + ct + "\",\"Key\":\"h\",\"Body\":{\"Command\":\"HGETALL\"}}")).Output, "HGETALL");
                JsonElement error = Json((await WebsocatOnceAsync(c, "{\"RequestId\":\"c3\",\"Operation\":\"Command\",\"Container\":\"" + ct + "\",\"Key\":\"h\",\"Body\":{\"Command\":\"INCR\"}}")).Output, "error response");
                Same("false", Str(error, "Success"), "Success");
                Same("400", Str(error, "StatusCode"), "StatusCode");
                Same("{\"Error\":\"CommandError\",\"Message\":\"WRONGTYPE Operation against a key holding the wrong kind of value\",\"StatusCode\":400}", Compact(error.GetProperty("Error").GetRawText()), "Error");
                await RestDropAsync(c, ct);
            });

            add("T-EXT-51", "websocat: a subscription sees a write made with curl", Tools(ExternalToolEnum.Websocat, ExternalToolEnum.Curl), async c =>
            {
                string ct = await RestContainerAsync(c);
                ExternalTool ws2 = Tool(ExternalToolEnum.Websocat);
                await using (ExternalSession session = await ws2.StartAsync(WebsocatRequest(c, false), c.Token))
                {
                    TimeSpan wait = TimeSpan.FromSeconds(30);
                    await session.WriteLineAsync("{\"RequestId\":\"s1\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"" + ct + "\"],\"EventTypes\":[\"Written\"]}}", c.Token);
                    string? subscribed = await session.ReadLineAsync(wait, c.Token);
                    Check.NotNull(subscribed, "subscription reply; stderr: " + session.Error);
                    JsonElement reply = Json(subscribed!, "subscription reply");
                    Same("201", Str(reply, "StatusCode"), "subscribed");
                    Same((c.Target == TestTargetEnum.Durable ? "true" : "false"), Str(reply.GetProperty("Result"), "ClusterWide"), "ClusterWide by mode");

                    Check.Equal(201, (await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/object?key=seen.txt", "fresh")).Status, "write over REST");
                    string? line = await session.ReadUntilAsync(l => l.Contains("\"Notification\"", StringComparison.Ordinal), wait, c.Token);
                    Check.NotNull(line, "a notification arrives; stderr: " + session.Error);
                    JsonElement notification = Json(line!, "notification");
                    Same(Str(reply.GetProperty("Result"), "SubscriptionId"), Str(notification, "SubscriptionId"), "subscription id");
                    JsonElement ev = notification.GetProperty("Event");
                    Same("{\"EventType\":\"Written\",\"ContainerName\":\"" + ct + "\",\"Key\":\"seen.txt\",\"ValueType\":\"String\",\"SizeBytes\":5,\"Created\":true}", Compact(Pick(ev.GetRawText(), "EventType", "ContainerName", "Key", "ValueType", "SizeBytes", "Created")), "the event");
                }
                await RestDropAsync(c, ct);
            });
        }

        private static ExternalRunRequest WebsocatRequest(Ctx c, bool once)
        {
            ExternalTool ws = Tool(ExternalToolEnum.Websocat);
            string port = c.Server.WsPort.ToString(CultureInfo.InvariantCulture);
            ExternalRunRequest request = new ExternalRunRequest("--text");
            if (once)
            {
                // Keep the connection open after stdin ends (-n) and exit after one reply (-1).
                request.Arguments.Add("-n");
                request.Arguments.Add("-1");
            }
            if (ws.ServerHost == "127.0.0.1")
            {
                request.Arguments.Add("ws://127.0.0.1:" + port + "/");
            }
            else
            {
                // The WebSocket listener matches the Host header against its bound name, so a container connects to
                // host.docker.internal but sends the loopback URI in its handshake.
                request.Arguments.Add("--ws-c-uri=ws://127.0.0.1:" + port + "/");
                request.Arguments.Add("-");
                request.Arguments.Add("ws-c:tcp:" + ws.ServerHost + ":" + port);
            }
            request.Timeout = TimeSpan.FromMinutes(1);
            return request;
        }

        private static async Task<ExternalRunResult> WebsocatOnceAsync(Ctx c, string message)
        {
            ExternalRunRequest request = WebsocatRequest(c, true);
            request.Input = Encoding.UTF8.GetBytes(message + "\n");
            ExternalRunResult result = await Tool(ExternalToolEnum.Websocat).RunAsync(request, c.Token).ConfigureAwait(false);
            Ok(result, "websocat");
            return result;
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// A response printed by <c>curl -i</c>: status, headers, and body.
        /// </summary>
        private sealed class HttpReply
        {
            public int Status { get; private set; }

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public byte[] Body { get; private set; } = Array.Empty<byte>();

            public string Text
            {
                get
                {
                    return Encoding.UTF8.GetString(Body);
                }
            }

            public string Header(string name)
            {
                string? value;
                return Headers.TryGetValue(name, out value) ? value : String.Empty;
            }

            public JsonElement Json()
            {
                return ExternalClientSuite.Json(Text, "response body");
            }

            public static HttpReply Parse(byte[] output, string context)
            {
                HttpReply reply = new HttpReply();
                int offset = 0;
                while (true)
                {
                    int end = IndexOf(output, offset, new byte[] { 13, 10, 13, 10 });
                    if (end < 0) throw new Exception("Assertion failed: curl printed a header block: " + context);
                    string[] lines = Encoding.ASCII.GetString(output, offset, end - offset).Split("\r\n");
                    string[] statusLine = lines[0].Split(' ');
                    int status = Int32.Parse(statusLine[1], CultureInfo.InvariantCulture);
                    offset = end + 4;
                    if (status == 100) continue;
                    reply.Status = status;
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon > 0) reply.Headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                    }
                    break;
                }
                byte[] body = new byte[output.Length - offset];
                Array.Copy(output, offset, body, 0, body.Length);
                reply.Body = body;
                return reply;
            }

            private static int IndexOf(byte[] haystack, int start, byte[] needle)
            {
                for (int i = start; i <= haystack.Length - needle.Length; i++)
                {
                    bool match = true;
                    for (int j = 0; j < needle.Length; j++)
                    {
                        if (haystack[i + j] != needle[j])
                        {
                            match = false;
                            break;
                        }
                    }
                    if (match) return i;
                }
                return -1;
            }
        }

        #endregion
    }
}

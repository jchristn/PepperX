namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Test.Shared.ExternalClients;

    /// <summary>
    /// T-EXT-55 to T-EXT-58 (M24-07, M24-08, D42): binary keys and the empty key with real clients. cURL addresses a
    /// binary key with <c>?keyBase64=</c> and octet <c>?key=</c> and receives the documented refusals; the AWS CLI and
    /// <c>mc</c> list around keys S3 cannot carry. Keys that are not file paths (F15: NUL, the empty key) are refused on every
    /// interface, the command interface included.
    /// </summary>
    public static partial class ExternalClientSuite
    {
        #region Binary-Keys

        // "bk/" then 0xFF, 0x01, "z": not UTF-8, and a valid path (F15 refuses NUL).
        private static readonly byte[] _BinaryKey = new byte[] { 0x62, 0x6B, 0x2F, 0xFF, 0x01, 0x7A };

        // "bk/" then 0xFF, NUL, "z": refused (F15).
        private static readonly byte[] _NulKey = new byte[] { 0x62, 0x6B, 0x2F, 0xFF, 0x00, 0x7A };

        private static void AddKeyCases(Action<string, string, ExternalToolEnum[], Func<Ctx, Task>> add)
        {
            ExternalToolEnum[] curlJq = Tools(ExternalToolEnum.Curl, ExternalToolEnum.Jq);
            ExternalToolEnum[] curl = Tools(ExternalToolEnum.Curl);
            ExternalToolEnum[] awsCurl = Tools(ExternalToolEnum.Aws, ExternalToolEnum.Curl);
            ExternalToolEnum[] mcCurl = Tools(ExternalToolEnum.Mc, ExternalToolEnum.Curl);

            add("T-EXT-55", "curl+jq: a binary key through /command KeyBase64, ?keyBase64= (both alphabets), and octet ?key=, with Key null plus KeyBase64 in results; a NUL key is refused", curlJq, async c =>
            {
                string ct = await RestContainerAsync(c);
                string b64 = Convert.ToBase64String(_BinaryKey);
                string urlSafe = b64.TrimEnd('=').Replace('+', '-').Replace('/', '_');
                HttpReply set = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/command", "{\"KeyBase64\":\"" + b64 + "\",\"Command\":\"SET\",\"Arguments\":[\"v1\"]}", "Content-Type: application/json");
                Same("{\"Reply\":\"OK\"}", set.Text, "SET through KeyBase64");
                HttpReply get = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/object?keyBase64=" + urlSafe);
                Check.Equal(200, get.Status, "GET ?keyBase64= URL-safe");
                Same("v1", get.Text, "GET bytes");
                HttpReply octets = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/object?key=bk%2F%FF%01z");
                Check.Equal(200, octets.Status, "GET ?key= as octets: " + octets.Text);
                Same("v1", octets.Text, "octet key bytes");
                HttpReply meta = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/object/metadata?keyBase64=" + Uri.EscapeDataString(b64));
                Same("{\"Key\":null,\"KeyBase64\":\"" + b64 + "\"}\n", await JqAsync(c, "{Key,KeyBase64}", meta.Text, "-c"), "metadata");
                HttpReply listed = await CurlAsync(c, c.RestPort, "GET", "/v1.0/containers/" + ct + "/objects");
                Same("[{\"Key\":null,\"KeyBase64\":\"" + b64 + "\"}]\n", await JqAsync(c, "[.Objects[] | {Key,KeyBase64}]", listed.Text, "-c"), "listing");
                HttpReply put = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/object?keyBase64=" + Uri.EscapeDataString(b64), "v2", "Content-Type: text/plain");
                Check.Equal(201, put.Status, "PUT ?keyBase64=");
                Same("{\"Key\":null,\"KeyBase64\":\"" + b64 + "\",\"Replaced\":true}\n", await JqAsync(c, "{Key,KeyBase64,Replaced}", put.Text, "-c"), "write result");
                HttpReply scan = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/command", "{\"Command\":\"KEYS\",\"Arguments\":[\"*\"]}", "Content-Type: application/json");
                Same("{\"Reply\":[\"" + b64 + "\"],\"ReplyEncoding\":\"Base64\"}", scan.Text, "KEYS with ReplyEncoding Base64");
                Check.Equal(204, (await CurlAsync(c, c.RestPort, "DELETE", "/v1.0/containers/" + ct + "/object?keyBase64=" + urlSafe)).Status, "DELETE ?keyBase64=");
                // F15: a key holding NUL is refused, through /command and the object routes alike.
                HttpReply nulCommand = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + ct + "/command", "{\"KeyBase64\":\"" + Convert.ToBase64String(_NulKey) + "\",\"Command\":\"SET\",\"Arguments\":[\"v1\"]}", "Content-Type: application/json");
                Check.Equal(400, nulCommand.Status, "SET of a NUL key through /command: " + nulCommand.Text);
                Check.True(nulCommand.Text.Contains("invalid key", StringComparison.OrdinalIgnoreCase) || nulCommand.Text.Contains("InvalidKey", StringComparison.Ordinal), "the refusal names the key rule: " + nulCommand.Text);
                HttpReply nulPut = await CurlAsync(c, c.RestPort, "PUT", "/v1.0/containers/" + ct + "/object?key=bk%2F%FF%00z", "v", "Content-Type: text/plain");
                Check.Equal(400, nulPut.Status, "PUT of a NUL key: " + nulPut.Text);
                Check.Equal("InvalidKey", Str(nulPut.Json(), "Error"), "InvalidKey");
                await RestDropAsync(c, ct);
            });

            add("T-EXT-56", "curl: the empty key is refused on every object route and on /command (F15), and disagreeing key sources and invalid base64 are 400", curl, async c =>
            {
                string ct = await RestContainerAsync(c);
                string o = "/v1.0/containers/" + ct + "/object";
                string message = "Keys must be file paths, so the empty key is refused on every protocol.";
                string[][] routes = new string[][]
                {
                    new string[] { "PUT", o + "?key=" }, new string[] { "GET", o + "?key=" }, new string[] { "DELETE", o + "?key=" },
                    new string[] { "GET", o + "/metadata?key=" }, new string[] { "PUT", o + "/expiry?keyBase64=" }, new string[] { "GET", o + "?keyBase64=" }
                };
                foreach (string[] route in routes)
                {
                    HttpReply refused = await CurlAsync(c, c.RestPort, route[0], route[1], route[0] == "PUT" ? "{}" : null, "Content-Type: application/json");
                    Check.Equal(400, refused.Status, route[0] + " " + route[1]);
                    Same("{\"Error\":\"BadRequest\",\"Message\":\"" + message + "\",\"StatusCode\":400}", refused.Text, route[0] + " " + route[1] + " body");
                }
                HttpReply differ = await CurlAsync(c, c.RestPort, "GET", o + "?key=a&keyBase64=" + Convert.ToBase64String(Encoding.ASCII.GetBytes("b")));
                Check.Equal(400, differ.Status, "key and keyBase64 differ");
                Check.Equal("BadRequest", Str(differ.Json(), "Error"), "BadRequest");
                HttpReply invalid = await CurlAsync(c, c.RestPort, "GET", o + "?keyBase64=%21%21");
                Check.Equal(400, invalid.Status, "invalid keyBase64");
                // curl sends a malformed escape as is (HttpClient would rewrite it to %25ZZ).
                HttpReply malformed = await CurlAsync(c, c.RestPort, "GET", o + "?key=%ZZ");
                Check.Equal(400, malformed.Status, "a malformed percent escape");
                Check.True(Str(malformed.Json(), "Message").Contains("two hexadecimal digits", StringComparison.Ordinal), "malformed escape message: " + malformed.Text);
                string cmd = "/v1.0/containers/" + ct + "/command";
                // F15: the empty key is refused on /command too, with the RESP error text.
                HttpReply emptySet = await CurlAsync(c, c.RestPort, "POST", cmd, "{\"Key\":\"\",\"Command\":\"SET\",\"Arguments\":[\"e\"]}", "Content-Type: application/json");
                Check.Equal(400, emptySet.Status, "SET at \"\": " + emptySet.Text);
                Check.True(emptySet.Text.Contains("ERR invalid key ''", StringComparison.Ordinal), "SET at \"\" names the rule: " + emptySet.Text);
                // A read of a key that cannot exist finds nothing, as for any missing key.
                Same("{\"Reply\":null}", (await CurlAsync(c, c.RestPort, "POST", cmd + "?keyBase64=", "{\"Command\":\"GET\"}", "Content-Type: application/json")).Text, "an empty ?keyBase64= is the empty key on /command, and nothing is there");
                Same("{\"Reply\":0}", (await CurlAsync(c, c.RestPort, "POST", cmd + "?key=", "{\"Command\":\"DBSIZE\"}", "Content-Type: application/json")).Text, "an empty ?key= is no key on /command");
                HttpReply mixed = await CurlAsync(c, c.RestPort, "POST", cmd + "?key=x", "{\"Key\":\"\",\"Command\":\"GET\"}", "Content-Type: application/json");
                Check.Equal(400, mixed.Status, "?key=x and \"Key\": \"\" differ");
                await RestDropAsync(c, ct);
            });

            add("T-EXT-57", "aws: list-objects-v2 and list-objects omit keys S3 cannot carry, and a key holding \"%00\" is text", awsCurl, async c =>
            {
                string bucket = await AwsBucketAsync(c);
                await HiddenKeysAsync(c, bucket);
                c.WriteFile("v.txt", Encoding.ASCII.GetBytes("v"));
                Ok(await AwsAsync(c, "s3api", "put-object", "--bucket", bucket, "--key", "visible", "--body", "v.txt"), "put-object visible");
                Same("visible\n", (await AwsOkAsync(c, "s3api", "list-objects-v2", "--bucket", bucket, "--query", "Contents[].Key", "--output", "text")).Output, "list-objects-v2 lists only the text key");
                Same("visible\n", (await AwsOkAsync(c, "s3api", "list-objects", "--bucket", bucket, "--query", "Contents[].Key", "--output", "text")).Output, "list-objects lists only the text key");
                Check.True((await AwsOkAsync(c, "s3", "ls", "s3://" + bucket + "/")).Output.TrimEnd().EndsWith(" visible", StringComparison.Ordinal), "s3 ls");

                // The CLI cannot send NUL in a key (argv is NUL-terminated and "%" is sent as %25); T-BIN-88 covers the
                // NUL refusal with the SDK. A key holding "%00" is ordinary text and lists.
                Ok(await AwsAsync(c, "s3api", "copy-object", "--bucket", bucket, "--key", "pct%00text", "--copy-source", bucket + "/visible"), "copy-object to a key holding %00");
                Same("pct%00text\tvisible\n", (await AwsOkAsync(c, "s3api", "list-objects-v2", "--bucket", bucket, "--query", "Contents[].Key", "--output", "text")).Output, "the listing after the copy");
                // S3 cannot list or delete the hidden keys, so the container goes over REST.
                await RestDropAsync(c, bucket);
            });

            add("T-EXT-58", "mc: ls --recursive lists around keys S3 cannot carry", mcCurl, async c =>
            {
                string bucket = await McBucketAsync(c);
                await HiddenKeysAsync(c, bucket);
                c.WriteFile("v.txt", Encoding.ASCII.GetBytes("v"));
                Ok(await McAsync(c, "cp", "v.txt", "px/" + bucket + "/dir/visible"), "mc cp");
                List<string> listed = JsonLines((await McOkAsync(c, "--json", "ls", "--recursive", "px/" + bucket)).Output).Select(e => Str(e, "key")).ToList();
                Same("dir/visible", String.Join("|", listed), "ls --recursive lists only the text key");
                await RestDropAsync(c, bucket);
            });
        }

        private static async Task HiddenKeysAsync(Ctx c, string container)
        {
            // Keys S3 cannot carry, written through the command interface: not UTF-8, a C0 control, and U+FFFE. NUL and the empty
            // key are refused (F15).
            byte[][] hidden = new byte[][]
            {
                _BinaryKey,
                new byte[] { 0x68, 0x2F, 0x01 },
                new byte[] { 0x68, 0x2F, 0xEF, 0xBF, 0xBE }
            };
            foreach (byte[] key in hidden)
            {
                HttpReply set = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + container + "/command", "{\"KeyBase64\":\"" + Convert.ToBase64String(key) + "\",\"Command\":\"SET\",\"Arguments\":[\"h\"]}", "Content-Type: application/json");
                Check.Equal(200, set.Status, "SET a hidden key: " + set.Text);
            }
            HttpReply nul = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + container + "/command", "{\"KeyBase64\":\"" + Convert.ToBase64String(new byte[] { 0x68, 0x2F, 0x00 }) + "\",\"Command\":\"SET\",\"Arguments\":[\"h\"]}", "Content-Type: application/json");
            Check.Equal(400, nul.Status, "SET a NUL key is refused: " + nul.Text);
            HttpReply empty = await CurlAsync(c, c.RestPort, "POST", "/v1.0/containers/" + container + "/command", "{\"Key\":\"\",\"Command\":\"SET\",\"Arguments\":[\"h\"]}", "Content-Type: application/json");
            Check.Equal(400, empty.Status, "SET the empty key is refused: " + empty.Text);
        }

        #endregion
    }
}

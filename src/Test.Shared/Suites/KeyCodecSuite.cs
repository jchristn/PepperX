namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Serialization;
    using Touchstone.Core;

    /// <summary>
    /// T-BIN-01 to T-BIN-10 (V020_PLAN.md Appendix A, M24-01): the key codec, comparer, and JSON converter
    /// in isolation. Needs no server and no database.
    /// </summary>
    public static class KeyCodecSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public static string SuiteId => _SuiteId;

        #endregion

        #region Private-Members

        private static readonly string _SuiteId = "KeyCodec";
        private static readonly int _RandomRoundTrips = 1000000;
        private static readonly int _RandomOrderKeys = 5000;
        private static readonly int _RandomOrderPairs = 200000;
        private static readonly int _AllocationIterations = 1000;

        // Lock ids computed by KeyLockOrder.LockId before M24 (UTF-8 over container "c", a zero byte, the key).
        // Text keys must keep these ids after M24-02 so a mixed-version cluster agrees on advisory locks.
        private static readonly string _GoldenContainer = "c";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("T-BIN-01", "Every 1- and 2-byte string, the nasty set, and 1,000,000 random byte strings round-trip", RoundTrips),
                Case("T-BIN-02", "Valid UTF-8 decodes exactly as Encoding.UTF8, and text keys round-trip through Encode", ValidUtf8),
                Case("T-BIN-03", "Escapes appear only as U+DC80..U+DCFF, one per ill-formed byte", EscapesOnly),
                Case("T-BIN-04", "Encode and GetByteCount throw on a stray surrogate", StraySurrogates),
                Case("T-BIN-05", "RedisKeyComparer equals unsigned memcmp on random pairs, sorts, and surrogate edges", ComparerOrder),
                Case("T-BIN-06", "StartsWith with a byte prefix ending inside a character", StartsWithBytes),
                Case("T-BIN-07", "IsText, ValidateText, base64 in both alphabets, and Display", TextAndBase64),
                Case("T-BIN-08", "KeyLockOrder ids of text keys equal the golden values from before M24", LockIdGolden),
                Case("T-BIN-08B", "Binary keys get distinct KeyLockOrder ids", LockIdBinary),
                Case("T-BIN-09", "RedisKeyJsonConverter writes Key null plus KeyBase64 and reads KeyBase64 in preference", JsonConverter),
                Case("T-BIN-10", "Decode of a valid key allocates only the string; Encode into a span allocates nothing", Allocations)
            };

            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Key codec (T-BIN-01 to T-BIN-10)",
                cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Action body)
        {
            return new TestCaseDescriptor(_SuiteId, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        private static void RoundTrips()
        {
            byte[] one = new byte[1];
            for (int a = 0; a < 256; a++)
            {
                one[0] = (byte)a;
                AssertRoundTrip(one);
            }

            byte[] two = new byte[2];
            for (int a = 0; a < 256; a++)
            {
                for (int b = 0; b < 256; b++)
                {
                    two[0] = (byte)a;
                    two[1] = (byte)b;
                    AssertRoundTrip(two);
                }
            }

            foreach (byte[] nasty in NastySet()) AssertRoundTrip(nasty);
            AssertRoundTrip(Array.Empty<byte>());
            Check.Equal(String.Empty, RedisKeyCodec.Decode(ReadOnlySpan<byte>.Empty), "empty bytes decode to the empty key");
            Check.Equal(0, RedisKeyCodec.Encode(String.Empty).Length, "the empty key encodes to no bytes");

            // Long keys cross the stack limit and use pooled buffers.
            Random random = new Random(2401);
            for (int i = 0; i < 200; i++) AssertRoundTrip(RandomBytes(random, RedisKeyCodec.StackLimit - 4 + random.Next(0, 4096)));

            for (int i = 0; i < _RandomRoundTrips; i++)
            {
                int length = random.Next(0, 24);
                byte[] bytes = (i & 1) == 0 ? RandomBytes(random, length) : RandomFragments(random, length / 2);
                AssertRoundTrip(bytes);
            }
        }

        private static void ValidUtf8()
        {
            Random random = new Random(2402);
            UTF8Encoding strict = new UTF8Encoding(false, true);
            for (int i = 0; i < 100000; i++)
            {
                string text = RandomText(random, random.Next(0, 16));
                byte[] utf8 = strict.GetBytes(text);
                string decoded = RedisKeyCodec.Decode(utf8);
                Check.True(String.Equals(strict.GetString(utf8), decoded, StringComparison.Ordinal), "valid UTF-8 decodes as Encoding.UTF8");
                Check.True(String.Equals(text, decoded, StringComparison.Ordinal), "text key decodes back to itself");
                Check.True(utf8.AsSpan().SequenceEqual(RedisKeyCodec.Encode(text)), "text key encodes to its UTF-8");
                Check.Equal(utf8.Length, RedisKeyCodec.GetByteCount(text), "byte count of a text key");
            }

            // U+FFFD itself is valid text and is not the same key as byte 0xFF or byte 0x80.
            string replacement = RedisKeyCodec.Decode(new byte[] { 0xEF, 0xBF, 0xBD });
            string ff = RedisKeyCodec.Decode(new byte[] { 0xFF });
            string x80 = RedisKeyCodec.Decode(new byte[] { 0x80 });
            Check.Equal("\uFFFD", replacement, "EF BF BD is U+FFFD");
            Check.True(RedisKeyCodec.IsText(replacement), "U+FFFD is text");
            Check.Equal("\uDCFF", ff, "0xFF is an escape");
            Check.Equal("\uDC80", x80, "0x80 is an escape");
            Check.False(String.Equals(replacement, ff, StringComparison.Ordinal), "U+FFFD differs from 0xFF");
            Check.False(String.Equals(ff, x80, StringComparison.Ordinal), "0xFF differs from 0x80");

            Check.Equal("caf\u00E9", RedisKeyCodec.Decode(new byte[] { 0x63, 0x61, 0x66, 0xC3, 0xA9 }), "two-byte character");
            Check.Equal("\u20AC", RedisKeyCodec.Decode(new byte[] { 0xE2, 0x82, 0xAC }), "three-byte character");
            Check.Equal("\U0001F600", RedisKeyCodec.Decode(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }), "four-byte character");
            Check.Equal("\U0010FFFF", RedisKeyCodec.Decode(new byte[] { 0xF4, 0x8F, 0xBF, 0xBF }), "U+10FFFF");
            Check.Equal("a\0b", RedisKeyCodec.Decode(new byte[] { 0x61, 0x00, 0x62 }), "NUL is text");
        }

        private static void EscapesOnly()
        {
            byte[] two = new byte[2];
            for (int a = 0; a < 256; a++)
            {
                for (int b = 0; b < 256; b++)
                {
                    two[0] = (byte)a;
                    two[1] = (byte)b;
                    AssertEscapesOnly(RedisKeyCodec.Decode(two));
                }
            }

            Random random = new Random(2403);
            for (int i = 0; i < 100000; i++) AssertEscapesOnly(RedisKeyCodec.Decode(RandomFragments(random, random.Next(0, 12))));

            ExpectDecode(new byte[] { 0xC0, 0x80 }, "\uDCC0\uDC80", "overlong NUL");
            ExpectDecode(new byte[] { 0xC1, 0xBF }, "\uDCC1\uDCBF", "overlong 0x7F");
            ExpectDecode(new byte[] { 0xE0, 0x80, 0xAF }, "\uDCE0\uDC80\uDCAF", "overlong three-byte slash");
            ExpectDecode(new byte[] { 0xF0, 0x80, 0x80, 0xAF }, "\uDCF0\uDC80\uDC80\uDCAF", "overlong four-byte slash");
            ExpectDecode(new byte[] { 0xED, 0xA0, 0x80 }, "\uDCED\uDCA0\uDC80", "encoded high surrogate D800");
            ExpectDecode(new byte[] { 0xED, 0xBF, 0xBF }, "\uDCED\uDCBF\uDCBF", "encoded low surrogate DFFF");
            ExpectDecode(new byte[] { 0xE2, 0x82 }, "\uDCE2\uDC82", "truncated three-byte sequence at the end");
            ExpectDecode(new byte[] { 0xE2, 0x82, 0x41 }, "\uDCE2\uDC82A", "truncated three-byte sequence before ASCII");
            ExpectDecode(new byte[] { 0xF0, 0x9F, 0x98 }, "\uDCF0\uDC9F\uDC98", "truncated four-byte sequence");
            ExpectDecode(new byte[] { 0xF4, 0x90, 0x80, 0x80 }, "\uDCF4\uDC90\uDC80\uDC80", "above U+10FFFF");
            for (int b = 0xF5; b <= 0xFF; b++)
            {
                ExpectDecode(new byte[] { (byte)b }, ((char)(0xDC00 + b)).ToString(), "lead byte 0x" + b.ToString("X2", CultureInfo.InvariantCulture));
                ExpectDecode(new byte[] { (byte)b, 0x80, 0x80, 0x80 }, ((char)(0xDC00 + b)).ToString() + "\uDC80\uDC80\uDC80", "never-valid lead 0x" + b.ToString("X2", CultureInfo.InvariantCulture) + " with continuations");
            }
            ExpectDecode(new byte[] { 0x80, 0xC3, 0xA9, 0xFF }, "\uDC80\u00E9\uDCFF", "escapes around a valid character");
            ExpectDecode(new byte[] { 0xC3, 0xC3, 0xA9 }, "\uDCC3\u00E9", "a stray lead before a valid character");
            ExpectDecode(new byte[] { 0xF0, 0x9F, 0x98, 0x80, 0x80 }, "\U0001F600\uDC80", "an escape right after a supplementary character");
        }

        private static void StraySurrogates()
        {
            string[] invalid = new string[] { "\uD800", "a\uDBFF", "\uDBFFb", "\uDC7F", "\uDC00", "\uDD00", "\uDFFF", "x\uDE00y", "\uD83D\uD83D", "\uDE00\uD83D" };
            Span<byte> buffer = stackalloc byte[64];
            foreach (string key in invalid)
            {
                string shown = RedisKeyCodec.Display(key);
                Check.Throws<ArgumentException>(() => RedisKeyCodec.Encode(key), "Encode refuses " + shown);
                Check.Throws<ArgumentException>(() => RedisKeyCodec.GetByteCount(key), "GetByteCount refuses " + shown);
                Check.Throws<ArgumentException>(() => RedisKeyCodec.ToBase64(key), "ToBase64 refuses " + shown);
                Check.Throws<ArgumentException>(() => RedisKeyCodec.ValidateText(key), "ValidateText refuses " + shown);
                Check.False(RedisKeyCodec.IsText(key), "a lone surrogate is not text: " + shown);
                bool threw = false;
                try
                {
                    RedisKeyCodec.Encode(key, buffer);
                }
                catch (ArgumentException)
                {
                    threw = true;
                }
                Check.True(threw, "Encode into a span refuses " + shown);
            }

            // A high surrogate followed by an escape-range char is a valid pair, not an escape.
            Check.True(new byte[] { 0xF0, 0x90, 0x82, 0x80 }.AsSpan().SequenceEqual(RedisKeyCodec.Encode("\uD800\uDC80")), "D800 DC80 is U+10080");
            Check.True(new byte[] { 0x80 }.AsSpan().SequenceEqual(RedisKeyCodec.Encode("\uDC80")), "a lone DC80 is byte 0x80");
            Check.True(new byte[] { 0xFF }.AsSpan().SequenceEqual(RedisKeyCodec.Encode("\uDCFF")), "a lone DCFF is byte 0xFF");

            Check.Throws<ArgumentNullException>(() => RedisKeyCodec.Encode((string)null!), "null key");
            Check.Throws<ArgumentException>(() => RedisKeyCodec.Encode("caf\u00E9", new byte[4]), "destination too small for text");
            Check.Throws<ArgumentException>(() => RedisKeyCodec.Encode("ab\uDC80", new byte[2]), "destination too small for an escape");
        }

        private static void ComparerOrder()
        {
            RedisKeyComparer comparer = RedisKeyComparer.Instance;
            Check.True(ReferenceEquals(comparer, RedisKeyComparer.Instance), "singleton");
            Random random = new Random(2405);

            for (int i = 0; i < _RandomOrderPairs; i++)
            {
                byte[] a = RandomFragments(random, random.Next(0, 8));
                byte[] b;
                int mode = i % 3;
                if (mode == 0) b = RandomFragments(random, random.Next(0, 8));
                else if (mode == 1) b = Concat(a, RandomFragments(random, random.Next(0, 3)));
                else
                {
                    // A shared prefix, then different tails: exercises the CommonPrefixLength fast path.
                    byte[] prefix = RandomFragments(random, random.Next(0, 5));
                    a = Concat(prefix, RandomFragments(random, random.Next(0, 3)));
                    b = Concat(prefix, RandomFragments(random, random.Next(0, 3)));
                }
                AssertOrder(comparer, a, b);
            }

            // Sorting thousands of keys gives the byte-array reference order.
            List<byte[]> byBytes = new List<byte[]>();
            for (int i = 0; i < _RandomOrderKeys; i++) byBytes.Add(RandomFragments(random, random.Next(0, 6)));
            List<string> byKeys = new List<string>();
            foreach (byte[] bytes in byBytes) byKeys.Add(RedisKeyCodec.Decode(bytes));
            byBytes.Sort(CompareBytes);
            byKeys.Sort(comparer);
            for (int i = 0; i < byBytes.Count; i++)
                Check.True(byBytes[i].AsSpan().SequenceEqual(RedisKeyCodec.Encode(byKeys[i])), "sorted position " + i.ToString(CultureInfo.InvariantCulture));

            // Surrogate edges: UTF-16 order and UTF-8 order disagree here, so these must take the slow path.
            List<byte[]> edges = new List<byte[]>
            {
                new byte[] { 0xEE, 0x80, 0x80 },                 // U+E000, above the surrogates in UTF-16, below F0 in UTF-8
                new byte[] { 0xEF, 0xBF, 0xBF },                 // U+FFFF
                new byte[] { 0xEF, 0xBF, 0xBD },                 // U+FFFD
                new byte[] { 0xF0, 0x90, 0x80, 0x80 },           // U+10000
                new byte[] { 0xF0, 0x9F, 0x98, 0x80 },           // U+1F600
                new byte[] { 0xF4, 0x8F, 0xBF, 0xBF },           // U+10FFFF
                new byte[] { 0x80 },
                new byte[] { 0xC3 },
                new byte[] { 0xC3, 0xA9 },                       // U+00E9 vs a lone C3 escape
                new byte[] { 0xC3, 0xC3 },
                new byte[] { 0xEF },
                new byte[] { 0xF0 },
                new byte[] { 0xFF },
                new byte[] { 0xFF, 0x00 },
                new byte[] { 0x7F },
                new byte[] { 0x00 },
                new byte[] { 0xDF, 0xBF },                       // U+07FF
                new byte[] { 0xE0, 0xA0, 0x80 },                 // U+0800
                new byte[] { 0xED, 0x9F, 0xBF },                 // U+D7FF, just below the surrogates
                Array.Empty<byte>()
            };
            foreach (byte[] a in edges)
            {
                foreach (byte[] b in edges)
                {
                    AssertOrder(comparer, a, b);
                    AssertOrder(comparer, Concat(new byte[] { 0x6B }, a), Concat(new byte[] { 0x6B }, b));
                    AssertOrder(comparer, Concat(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, a), Concat(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, b));
                    AssertOrder(comparer, Concat(a, new byte[] { 0x01 }), b);
                }
            }

            // Pairs that share the high surrogate and differ in the low one.
            AssertOrder(comparer, new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, new byte[] { 0xF0, 0x9F, 0x98, 0x81 });
            AssertOrder(comparer, new byte[] { 0xF0, 0x9F, 0x98, 0x81 }, new byte[] { 0xF0, 0x9F, 0x98, 0x80 });

            Check.True(comparer.Compare(null, "") < 0, "null sorts first");
            Check.True(comparer.Compare("", null) > 0, "null sorts first (reversed)");
            Check.Equal(0, comparer.Compare(null, null), "null equals null");
            Check.Equal(0, comparer.Compare("abc", "abc"), "equal keys");
            Check.True(comparer.Compare("\uFFFF", "\U0001F600") < 0, "U+FFFF sorts before U+1F600 in bytes (ordinal says the opposite)");
            Check.True(comparer.Compare("\uE000", "\uDC80") > 0, "U+E000 (EE..) sorts after byte 0x80");

            // Long suffixes past the stack limit.
            string longA = new string('x', 600) + "\U0001F600" + new string('y', 600);
            string longB = new string('x', 600) + "\uFFFF" + new string('y', 600);
            Check.True(comparer.Compare(longA, longB) > 0, "long keys differing at a surrogate");
        }

        private static void StartsWithBytes()
        {
            string cafe = "caf\u00E9";
            Check.True(RedisKeyCodec.StartsWith(cafe, new byte[] { 0x63, 0x61, 0x66, 0xC3 }), "caf\\xc3 is a byte prefix of cafe-acute");
            Check.True(RedisKeyCodec.StartsWith(cafe, new byte[] { 0x63, 0x61, 0x66, 0xC3, 0xA9 }), "the whole key is its own prefix");
            Check.False(RedisKeyCodec.StartsWith(cafe, new byte[] { 0x63, 0x61, 0x66, 0xC3, 0xA9, 0x00 }), "longer than the key");
            Check.False(RedisKeyCodec.StartsWith(cafe, new byte[] { 0x63, 0x61, 0x66, 0xC4 }), "a different lead byte");
            Check.True(RedisKeyCodec.StartsWith(cafe, ReadOnlySpan<byte>.Empty), "the empty prefix");
            Check.True(RedisKeyCodec.StartsWith("", ReadOnlySpan<byte>.Empty), "the empty key starts with the empty prefix");
            Check.False(RedisKeyCodec.StartsWith("", new byte[] { 0x00 }), "the empty key has no NUL prefix");

            // The prefix given as a key string ends in the escape for C3; decoded strings alone would say no.
            string prefixKey = RedisKeyCodec.Decode(new byte[] { 0x63, 0x61, 0x66, 0xC3 });
            Check.Equal("caf\uDCC3", prefixKey, "the prefix decodes with a trailing escape");
            Check.False(cafe.StartsWith(prefixKey, StringComparison.Ordinal), "string StartsWith misses it");
            Check.True(RedisKeyCodec.StartsWith(cafe, prefixKey), "byte StartsWith finds it");

            string emoji = "k\U0001F600z";
            Check.True(RedisKeyCodec.StartsWith(emoji, new byte[] { 0x6B, 0xF0, 0x9F }), "a prefix ending inside a four-byte character");
            Check.True(RedisKeyCodec.StartsWith(emoji, new byte[] { 0x6B, 0xF0, 0x9F, 0x98, 0x80, 0x7A }), "the whole emoji key");
            Check.True(RedisKeyCodec.StartsWith("\uDCFF\uDC80x", new byte[] { 0xFF, 0x80 }), "escaped bytes as a prefix");

            Random random = new Random(2406);
            for (int i = 0; i < 100000; i++)
            {
                byte[] bytes = RandomFragments(random, random.Next(0, 8));
                string key = RedisKeyCodec.Decode(bytes);
                int cut = random.Next(0, bytes.Length + 1);
                Check.True(RedisKeyCodec.StartsWith(key, bytes.AsSpan(0, cut)), "every byte prefix matches");
                if (cut < bytes.Length)
                {
                    byte[] other = bytes.AsSpan(0, cut + 1).ToArray();
                    other[cut] = unchecked((byte)(other[cut] + 1));
                    Check.False(RedisKeyCodec.StartsWith(key, other), "a prefix with one changed byte does not match");
                }
            }

            string longKey = new string('a', 700) + "\u00E9";
            Check.True(RedisKeyCodec.StartsWith(longKey, Concat(Encoding.ASCII.GetBytes(new string('a', 700)), new byte[] { 0xC3 })), "long key past the stack limit");
        }

        private static void TextAndBase64()
        {
            Check.True(RedisKeyCodec.IsText(""), "the empty key is text");
            Check.True(RedisKeyCodec.IsText("caf\u00E9 \U0001F600 \uFFFD \0"), "valid text with a pair, U+FFFD, and NUL");
            Check.False(RedisKeyCodec.IsText("a\uDC80"), "an escape is not text");
            Check.False(RedisKeyCodec.IsText("\U0001F600\uDCFF"), "a pair then an escape is not text");
            RedisKeyCodec.ValidateText("caf\u00E9 \U0001F600");
            RedisKeyCodec.ValidateText("");
            Check.Throws<ArgumentException>(() => RedisKeyCodec.ValidateText("\uDC80"), "ValidateText refuses an escape arriving as text");
            Check.Throws<ArgumentNullException>(() => RedisKeyCodec.IsText(null!), "IsText null");

            // Base64: standard and URL-safe, padding optional.
            string key = RedisKeyCodec.Decode(new byte[] { 0xFB, 0xFF, 0xBF });
            Check.Equal("+/+/", RedisKeyCodec.ToBase64(key), "standard alphabet out");
            Check.Equal(key, RedisKeyCodec.FromBase64("+/+/"), "standard alphabet in");
            Check.Equal(key, RedisKeyCodec.FromBase64("-_-_"), "URL-safe alphabet in");
            string two = RedisKeyCodec.Decode(new byte[] { 0xFF, 0xFE });
            Check.Equal("//4=", RedisKeyCodec.ToBase64(two), "padded output");
            Check.Equal(two, RedisKeyCodec.FromBase64("//4="), "padded");
            Check.Equal(two, RedisKeyCodec.FromBase64("//4"), "unpadded");
            Check.Equal(two, RedisKeyCodec.FromBase64("__4"), "URL-safe unpadded");
            string one = RedisKeyCodec.Decode(new byte[] { 0x80 });
            Check.Equal(one, RedisKeyCodec.FromBase64("gA=="), "two pad chars");
            Check.Equal(one, RedisKeyCodec.FromBase64("gA"), "no pad chars");
            Check.Equal("", RedisKeyCodec.FromBase64(""), "empty base64 is the empty key");
            Check.Equal("", RedisKeyCodec.ToBase64(""), "the empty key is empty base64");
            Check.Equal("caf\u00E9", RedisKeyCodec.FromBase64(Convert.ToBase64String(new byte[] { 0x63, 0x61, 0x66, 0xC3, 0xA9 })), "text bytes");

            string[] invalid = new string[] { "g", "gA=", "gA===", "g===", "gA=A", "=gA", "gA ==", " gA", "g\nA", "gA*", "gA==gA==", "\u00E9A==" };
            foreach (string bad in invalid)
            {
                Check.False(RedisKeyCodec.TryFromBase64(bad, out string? ignored), "refused: " + RedisKeyCodec.Display(bad));
                Check.True(ignored == null, "no key on failure");
                Check.Throws<FormatException>(() => RedisKeyCodec.FromBase64(bad), "FromBase64 throws: " + RedisKeyCodec.Display(bad));
            }
            Check.False(RedisKeyCodec.TryFromBase64(null, out string? none), "null base64");

            Random random = new Random(2407);
            for (int i = 0; i < 20000; i++)
            {
                byte[] bytes = RandomBytes(random, random.Next(0, 40));
                string k = RedisKeyCodec.Decode(bytes);
                string standard = RedisKeyCodec.ToBase64(k);
                Check.Equal(Convert.ToBase64String(bytes), standard, "ToBase64 is standard base64 of the bytes");
                string urlSafe = standard.Replace('+', '-').Replace('/', '_').TrimEnd('=');
                Check.True(String.Equals(k, RedisKeyCodec.FromBase64(standard), StringComparison.Ordinal), "standard round trip");
                Check.True(String.Equals(k, RedisKeyCodec.FromBase64(urlSafe), StringComparison.Ordinal), "URL-safe unpadded round trip");
            }
            string longKey = RedisKeyCodec.Decode(RandomBytes(random, 3000));
            Check.True(String.Equals(longKey, RedisKeyCodec.FromBase64(RedisKeyCodec.ToBase64(longKey)), StringComparison.Ordinal), "long key past the stack limit");

            // Display: printable, one line, unambiguous; never throws.
            Check.Equal("plain key", RedisKeyCodec.Display("plain key"), "plain text unchanged");
            Check.Equal("caf\u00E9 \U0001F600", RedisKeyCodec.Display("caf\u00E9 \U0001F600"), "printable non-ASCII unchanged");
            Check.Equal("a\\xff\\x80b", RedisKeyCodec.Display("a\uDCFF\uDC80b"), "escapes as \\xHH");
            Check.Equal("\\x00\\x0d\\x0a\\x09", RedisKeyCodec.Display("\0\r\n\t"), "controls as \\xHH");
            Check.Equal("a\\\\xff", RedisKeyCodec.Display("a\\xff"), "a literal backslash is doubled");
            Check.Equal("\\u{202E}x", RedisKeyCodec.Display("\u202Ex"), "a bidi override is shown as a code point");
            Check.Equal("\\u{D800}", RedisKeyCodec.Display("\uD800"), "a stray surrogate does not throw");
            Check.Equal("\uFFFD", RedisKeyCodec.Display("\uFFFD"), "U+FFFD stays as itself, distinct from \\xff");
            Check.Equal("(null)", RedisKeyCodec.Display(null), "null");
            string shown = RedisKeyCodec.Display(new string('k', 1000));
            Check.True(shown.Length <= RedisKeyCodec.DisplayMaxChars + 3 && shown.EndsWith("...", StringComparison.Ordinal), "truncated");
        }

        private static void LockIdGolden()
        {
            string[] keys = GoldenKeys();
            long[] golden = GoldenIds();
            for (int i = 0; i < keys.Length; i++)
                Check.Equal(golden[i], KeyLockOrder.LockId(_GoldenContainer, keys[i]), "lock id of " + RedisKeyCodec.Display(keys[i]));
        }

        private static void LockIdBinary()
        {
            // Every nasty key, every 1-byte key, and the U+FFFD text key hash to distinct ids, and an escaped key
            // hashes exactly as its bytes would (a text key with the same bytes cannot exist, so compare with the
            // id computed over the raw bytes by hand).
            List<byte[]> keys = NastySet();
            for (int b = 0; b < 256; b++) keys.Add(new byte[] { (byte)b });
            keys.Add(new byte[] { 0xEF, 0xBF, 0xBD, 0x00 });
            HashSet<long> ids = new HashSet<long>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (byte[] bytes in keys)
            {
                string key = RedisKeyCodec.Decode(bytes);
                if (!seen.Add(key)) continue;
                long id = KeyLockOrder.LockId(_GoldenContainer, key);
                Check.True(ids.Add(id), "distinct lock id for " + RedisKeyCodec.Display(key));
                byte[] buffer = new byte[2 + bytes.Length];
                buffer[0] = (byte)'c';
                buffer[1] = 0;
                Array.Copy(bytes, 0, buffer, 2, bytes.Length);
                Check.Equal(unchecked((long)MurmurHash64A.Hash(buffer, KeyLockOrder.Seed)), id, "lock id hashes the key bytes of " + RedisKeyCodec.Display(key));
            }
            Check.True(KeyLockOrder.LockId(_GoldenContainer, "\uDCFF") != KeyLockOrder.LockId(_GoldenContainer, "\uFFFD"), "an escaped 0xFF and U+FFFD differ");
        }

        private static void JsonConverter()
        {
            PepperXSerializer serializer = new PepperXSerializer();
            JsonSerializerOptions plain = new JsonSerializerOptions();

            RedisKeyJsonSample text = new RedisKeyJsonSample { Key = "caf\u00E9", Size = 1 };
            string textJson = JsonSerializer.Serialize(text, plain);
            using (JsonDocument doc = JsonDocument.Parse(textJson))
            {
                Check.Equal("caf\u00E9", doc.RootElement.GetProperty("Key").GetString(), "text key written as Key");
                Check.False(doc.RootElement.TryGetProperty("KeyBase64", out JsonElement ignored), "no KeyBase64 for a text key");
            }

            RedisKeyJsonSample empty = new RedisKeyJsonSample { Key = "" };
            using (JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(empty, plain)))
            {
                Check.Equal("", doc.RootElement.GetProperty("Key").GetString(), "the empty key is \"Key\": \"\"");
                Check.False(doc.RootElement.TryGetProperty("KeyBase64", out JsonElement ignored), "no KeyBase64 for the empty key");
            }

            byte[] binaryBytes = new byte[] { 0x61, 0xFF, 0x00, 0xC3 };
            string binary = RedisKeyCodec.Decode(binaryBytes);
            RedisKeyJsonSample bin = new RedisKeyJsonSample { Key = binary, Size = 2 };
            foreach (string json in new string[] { JsonSerializer.Serialize(bin, plain), serializer.SerializeJson(bin)! })
            {
                using (JsonDocument doc = JsonDocument.Parse(json))
                {
                    Check.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("Key").ValueKind, "non-text key written as Key null: " + json);
                    Check.Equal(Convert.ToBase64String(binaryBytes), doc.RootElement.GetProperty("KeyBase64").GetString(), "KeyBase64 carries the bytes");
                }
                RedisKeyJsonSample back = JsonSerializer.Deserialize<RedisKeyJsonSample>(json, plain)!;
                Check.True(String.Equals(binary, back.Key, StringComparison.Ordinal), "binary key read back");
                RedisKeyJsonSample back2 = serializer.DeserializeJson<RedisKeyJsonSample>(json);
                Check.True(String.Equals(binary, back2.Key, StringComparison.Ordinal), "binary key read back through PepperXSerializer");
                Check.Equal(Convert.ToBase64String(binaryBytes), back2.KeyBase64, "KeyBase64 recomputed after reading");
            }

            // KeyBase64 wins whatever the property order, and URL-safe unpadded base64 is accepted.
            string[] orders = new string[]
            {
                "{\"Key\":\"decoy\",\"KeyBase64\":\"Yf8Aww==\",\"Size\":3}",
                "{\"KeyBase64\":\"Yf8Aww==\",\"Key\":\"decoy\",\"Size\":3}",
                "{\"Size\":3,\"KeyBase64\":\"Yf8Aww\"}",
                "{\"KeyBase64\":\"Yf8Aww==\",\"Size\":3,\"Key\":null}"
            };
            foreach (string json in orders)
            {
                RedisKeyJsonSample back = JsonSerializer.Deserialize<RedisKeyJsonSample>(json, plain)!;
                Check.True(String.Equals(binary, back.Key, StringComparison.Ordinal), "KeyBase64 preferred: " + json);
                Check.Equal(3, back.Size, "other properties read: " + json);
            }

            RedisKeyJsonSample textBack = JsonSerializer.Deserialize<RedisKeyJsonSample>("{\"Key\":\"caf\\u00e9\"}", plain)!;
            Check.Equal("caf\u00E9", textBack.Key, "text Key read");
            Check.True(textBack.KeyBase64 == null, "no KeyBase64 after reading a text key");

            RedisKeyJsonSample ffffd = JsonSerializer.Deserialize<RedisKeyJsonSample>("{\"Key\":\"\\ufffd\"}", plain)!;
            Check.Equal("\uFFFD", ffffd.Key, "U+FFFD read as text, not as 0xFF");

            Check.True(ThrowsOnRead("{\"KeyBase64\":\"not base64!\"}"), "invalid KeyBase64 refused");
            Check.True(ThrowsOnRead("{\"Key\":\"\\udc80\"}"), "a lone surrogate in Key text refused");
            Check.True(ThrowsOnRead("{\"Key\":5}"), "a non-string Key refused");

            Check.True(RedisKeyJsonConverter.GetKeyBase64(null) == null, "GetKeyBase64 null");
            Check.True(RedisKeyJsonConverter.GetKeyBase64("text") == null, "GetKeyBase64 text");
            Check.Equal("/w==", RedisKeyJsonConverter.GetKeyBase64("\uDCFF"), "GetKeyBase64 binary");
            Check.Equal("x", RedisKeyJsonConverter.ResolveKey("x", null), "ResolveKey without base64");
            Check.Equal("\uDCFF", RedisKeyJsonConverter.ResolveKey("x", "_w"), "ResolveKey prefers base64");
            Check.True(RedisKeyJsonConverter.ResolveKey(null, null) == null, "ResolveKey neither");
        }

        private static void Allocations()
        {
            byte[] ascii = Encoding.ASCII.GetBytes("user:1000:profile:settings");
            byte[] utf8 = new UTF8Encoding(false).GetBytes("caf\u00E9:\u20AC:\U0001F600:\u65E5\u672C");
            string asciiKey = RedisKeyCodec.Decode(ascii);
            string utf8Key = RedisKeyCodec.Decode(utf8);
            string pairKey = "k:\U0001F600:a";
            string bmpKey = "k:\uFFFF:a";

            // Warm up so tiering and first-call costs are out of the measurement.
            for (int i = 0; i < 2000; i++)
            {
                RedisKeyCodec.Decode(ascii);
                RedisKeyCodec.Decode(utf8);
                new string(asciiKey.AsSpan());
                new string(utf8Key.AsSpan());
                EncodeIntoStack(asciiKey);
                EncodeIntoStack(utf8Key);
                RedisKeyComparer.Instance.Compare(asciiKey, utf8Key);
                RedisKeyComparer.Instance.Compare(pairKey, bmpKey);
                RedisKeyCodec.IsText(utf8Key);
                RedisKeyCodec.StartsWith(utf8Key, utf8.AsSpan(0, 5));
            }

            long asciiDecode = Measure(() => RedisKeyCodec.Decode(ascii));
            long asciiString = Measure(() => new string(asciiKey.AsSpan()));
            long utf8Decode = Measure(() => RedisKeyCodec.Decode(utf8));
            long utf8String = Measure(() => new string(utf8Key.AsSpan()));
            Check.Equal(asciiString, asciiDecode, "ASCII Decode allocates only the result string (bytes per " + _AllocationIterations.ToString(CultureInfo.InvariantCulture) + " calls)");
            Check.Equal(utf8String, utf8Decode, "UTF-8 Decode allocates only the result string (bytes per " + _AllocationIterations.ToString(CultureInfo.InvariantCulture) + " calls)");

            Check.Equal(0L, Measure(() => EncodeIntoStack(asciiKey)), "Encode into a stack span allocates nothing (ASCII)");
            Check.Equal(0L, Measure(() => EncodeIntoStack(utf8Key)), "Encode into a stack span allocates nothing (UTF-8)");
            Check.Equal(0L, Measure(() => RedisKeyComparer.Instance.Compare(asciiKey, utf8Key)), "Compare allocates nothing");
            Check.Equal(0L, Measure(() => RedisKeyComparer.Instance.Compare(pairKey, bmpKey)), "Compare at a surrogate allocates nothing");
            Check.Equal(0L, Measure(() => RedisKeyCodec.IsText(utf8Key)), "IsText allocates nothing");
            Check.Equal(0L, Measure(() => RedisKeyCodec.GetByteCount(utf8Key)), "GetByteCount allocates nothing");
            Check.Equal(0L, Measure(() => RedisKeyCodec.StartsWith(utf8Key, utf8.AsSpan(0, 5))), "StartsWith allocates nothing");
        }

        private static long Measure(Action action)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < _AllocationIterations; i++) action();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        private static int EncodeIntoStack(string key)
        {
            Span<byte> buffer = stackalloc byte[256];
            return RedisKeyCodec.Encode(key, buffer);
        }

        private static bool ThrowsOnRead(string json)
        {
            try
            {
                JsonSerializer.Deserialize<RedisKeyJsonSample>(json, new JsonSerializerOptions());
                return false;
            }
            catch (JsonException)
            {
                return true;
            }
            catch (InvalidOperationException)
            {
                // System.Text.Json refuses invalid UTF-16 escapes before the converter sees them.
                return true;
            }
        }

        private static void AssertRoundTrip(byte[] bytes)
        {
            string key = RedisKeyCodec.Decode(bytes);
            byte[] back = RedisKeyCodec.Encode(key);
            if (!bytes.AsSpan().SequenceEqual(back))
                throw new Exception("Assertion failed: round trip of " + Convert.ToHexString(bytes) + " gave " + Convert.ToHexString(back));
            if (RedisKeyCodec.GetByteCount(key) != bytes.Length)
                throw new Exception("Assertion failed: GetByteCount of " + Convert.ToHexString(bytes));
            string again = RedisKeyCodec.Decode(back);
            if (!String.Equals(key, again, StringComparison.Ordinal))
                throw new Exception("Assertion failed: decode is not stable for " + Convert.ToHexString(bytes));
            bool valid = System.Text.Unicode.Utf8.IsValid(bytes);
            if (valid != RedisKeyCodec.IsText(key))
                throw new Exception("Assertion failed: IsText disagrees with UTF-8 validity for " + Convert.ToHexString(bytes));
        }

        private static void AssertEscapesOnly(string key)
        {
            for (int i = 0; i < key.Length; i++)
            {
                char c = key[i];
                if (Char.IsHighSurrogate(c) && i + 1 < key.Length && Char.IsLowSurrogate(key[i + 1]))
                {
                    i++;
                    continue;
                }
                if (Char.IsSurrogate(c) && (c < '\uDC80' || c > '\uDCFF'))
                    throw new Exception("Assertion failed: lone surrogate U+" + ((int)c).ToString("X4", CultureInfo.InvariantCulture) + " outside the escape range");
            }
        }

        private static void ExpectDecode(byte[] bytes, string expected, string what)
        {
            string actual = RedisKeyCodec.Decode(bytes);
            if (!String.Equals(expected, actual, StringComparison.Ordinal))
                throw new Exception("Assertion failed: " + what + ": expected " + RedisKeyCodec.Display(expected) + ", got " + RedisKeyCodec.Display(actual));
            AssertRoundTrip(bytes);
        }

        private static void AssertOrder(RedisKeyComparer comparer, byte[] a, byte[] b)
        {
            int expected = Math.Sign(CompareBytes(a, b));
            int actual = Math.Sign(comparer.Compare(RedisKeyCodec.Decode(a), RedisKeyCodec.Decode(b)));
            if (expected != actual)
                throw new Exception("Assertion failed: order of " + Convert.ToHexString(a) + " and " + Convert.ToHexString(b) + ": expected " + expected + ", got " + actual);
        }

        private static int CompareBytes(byte[] a, byte[] b)
        {
            return a.AsSpan().SequenceCompareTo(b);
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] result = new byte[a.Length + b.Length];
            a.CopyTo(result, 0);
            b.CopyTo(result, a.Length);
            return result;
        }

        private static byte[] RandomBytes(Random random, int length)
        {
            byte[] bytes = new byte[length];
            random.NextBytes(bytes);

            // Bias toward the interesting ranges: NUL, ASCII, continuation bytes, and lead bytes.
            for (int i = 0; i < length; i++)
            {
                int pick = random.Next(0, 8);
                if (pick == 0) bytes[i] = 0x00;
                else if (pick == 1) bytes[i] = (byte)random.Next(0x80, 0xC0);
            }
            return bytes;
        }

        private static byte[] RandomFragments(Random random, int count)
        {
            byte[][] fragments = Fragments();
            List<byte> bytes = new List<byte>();
            for (int i = 0; i < count; i++) bytes.AddRange(fragments[random.Next(0, fragments.Length)]);
            return bytes.ToArray();
        }

        private static byte[][] Fragments()
        {
            return new byte[][]
            {
                new byte[] { 0x00 }, new byte[] { 0x41 }, new byte[] { 0x61 }, new byte[] { 0x7F }, new byte[] { 0x0D, 0x0A },
                new byte[] { 0xC3, 0xA9 }, new byte[] { 0xDF, 0xBF }, new byte[] { 0xE2, 0x82, 0xAC }, new byte[] { 0xED, 0x9F, 0xBF },
                new byte[] { 0xEE, 0x80, 0x80 }, new byte[] { 0xEF, 0xBF, 0xBD }, new byte[] { 0xEF, 0xBF, 0xBF },
                new byte[] { 0xF0, 0x90, 0x80, 0x80 }, new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, new byte[] { 0xF4, 0x8F, 0xBF, 0xBF },
                new byte[] { 0x80 }, new byte[] { 0xBF }, new byte[] { 0xC0, 0x80 }, new byte[] { 0xC3 }, new byte[] { 0xE2, 0x82 },
                new byte[] { 0xED, 0xA0, 0x80 }, new byte[] { 0xF0 }, new byte[] { 0xF0, 0x9F }, new byte[] { 0xF4, 0x90, 0x80, 0x80 },
                new byte[] { 0xF5 }, new byte[] { 0xFE }, new byte[] { 0xFF }
            };
        }

        private static List<byte[]> NastySet()
        {
            return new List<byte[]>
            {
                new byte[] { 0x00, 0x6B }, new byte[] { 0x6B, 0x00, 0x6B }, new byte[] { 0x6B, 0x00 },
                new byte[] { 0x80 }, new byte[] { 0xFF }, new byte[] { 0xEF, 0xBF, 0xBD }, new byte[] { 0xC0, 0x80 },
                new byte[] { 0xED, 0xA0, 0x80 }, new byte[] { 0xE2, 0x82 }, new byte[] { 0xC3, 0xA9 }, new byte[] { 0xE2, 0x82, 0xAC },
                new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, new byte[] { 0x0D, 0x0A, 0x09, 0x20 }, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }
            };
        }

        private static string RandomText(Random random, int scalars)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < scalars; i++)
            {
                int range = random.Next(0, 5);
                int scalar;
                if (range == 0) scalar = random.Next(0, 0x80);
                else if (range == 1) scalar = random.Next(0x80, 0x800);
                else if (range == 2) scalar = random.Next(0x800, 0xD800);
                else if (range == 3) scalar = random.Next(0xE000, 0x10000);
                else scalar = random.Next(0x10000, 0x110000);
                sb.Append(Char.ConvertFromUtf32(scalar));
            }
            return sb.ToString();
        }

        private static string[] GoldenKeys()
        {
            return new string[] { "", "a", "user:1000", "caf\u00E9", "\u65E5\u672C", "\U0001F600", "\uFFFD", "k\0k", new string('x', 600) };
        }

        private static long[] GoldenIds()
        {
            return new long[] { 5638919332372390693L, 4724434298385092739L, 515950375140124344L, 8576510116648063173L, 1076625165208608722L, -6715916876069559074L, -3049783454649888071L, 3919419028845949268L, 5795790085478159762L };
        }

        #endregion
    }
}

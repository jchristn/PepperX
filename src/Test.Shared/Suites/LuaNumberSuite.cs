namespace Test.Shared.Suites
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-SNUM: random doubles written and read by scripts in every way that shows their digits, compared with the pinned Redis:
    /// <c>tostring</c>, <c>string.format</c>, arguments of <c>redis.call</c>, and <c>cjson</c>. The doubles travel as bytes.
    /// <para><c>LUA_FUZZ_SECONDS</c> makes the runs longer and <c>LUA_FUZZ_SEED</c> sets the seed.</para>
    /// </summary>
    public static class LuaNumberSuite
    {
        #region Private-Members

        private const string Suite = "LuaNumber";
        private const int Batch = 1000;

        private const string Write =
            "local s, o = ARGV[1], {} for i = 1, #s, 8 do local x = struct.unpack('<d', s, i) local ok, j = pcall(cjson.encode, {x}) "
            + "o[#o + 1] = tostring(x) .. ' ' .. string.format('%.17g', x) .. ' ' .. redis.call('echo', x) .. ' ' .. (x .. '') .. ' ' .. (ok and j or 'refused') "
            + ".. ' ' .. tostring(tonumber(tostring(x))) .. ' ' .. string.format('%.3f %e', x % 1000, x) end return table.concat(o, '\\n')";

        private const string ReadBack =
            "local o = {} for i, s in ipairs(ARGV) do local ok, j = pcall(cjson.decode, '[' .. s .. ']') "
            + "o[i] = string.format('%.17g', tonumber(s) or 0/0) .. ' ' .. string.format('%.17g', s + 0) .. ' ' .. (ok and string.format('%.17g', j[1]) or 'refused') end return table.concat(o, '\\n')";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(Suite, "Lua: numbers against Redis", new List<TestCaseDescriptor>
            {
                Case("T-SNUM-01", "Random doubles have Redis's digits in tostring, string.format, redis.call arguments, and cjson", (redis, pepperx, ct) => RunAsync(redis, pepperx, Write, Doubles, ct)),
                Case("T-SNUM-02", "Random decimal text gives Redis's double in tonumber, arithmetic, and cjson", (redis, pepperx, ct) => RunAsync(redis, pepperx, ReadBack, Decimals, ct))
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<RawResp, RawResp, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, async ct =>
            {
                // The numbers do not depend on the storage, so one mode is enough.
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct).ConfigureAwait(false);
                using RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, ct).ConfigureAwait(false);
                using RawResp pepperx = await MemoryRespServer.ConnectAsync(server, ct).ConfigureAwait(false);
                await body(redis, pepperx, ct).ConfigureAwait(false);
            }, skipReason: RedisReference.IsAvailable() ? null : RedisReference.SkipReason);
        }

        private static async Task RunAsync(RawResp redis, RawResp pepperx, string script, Func<Random, byte[][]> arguments, CancellationToken token)
        {
            int seconds = Int32.TryParse(Environment.GetEnvironmentVariable("LUA_FUZZ_SECONDS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int configured) ? configured : 2;
            int seed = Int32.TryParse(Environment.GetEnvironmentVariable("LUA_FUZZ_SEED"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int own) ? own : Random.Shared.Next();
            Random random = new Random(seed);
            Stopwatch clock = Stopwatch.StartNew();
            long numbers = 0;
            do
            {
                token.ThrowIfCancellationRequested();
                byte[][] values = arguments(random);
                byte[][] command = new byte[values.Length + 3][];
                command[0] = Encoding.ASCII.GetBytes("EVAL");
                command[1] = Encoding.ASCII.GetBytes(script);
                command[2] = Encoding.ASCII.GetBytes("0");
                Array.Copy(values, 0, command, 3, values.Length);
                Task<string> reference = Task.Run(() => redis.CommandAsync(command), token);
                string actual = await pepperx.CommandAsync(command).ConfigureAwait(false);
                string expected = await reference.ConfigureAwait(false);
                Check.True(expected.StartsWith('$'), "Redis: " + RedisParityRunner.Escape(expected));
                numbers += Batch;
                if (expected == actual) continue;
                string[] left = expected.Split('\n');
                string[] right = actual.Split('\n');
                for (int i = 0; i < left.Length; i++)
                {
                    // The first line is the length of the reply.
                    string value = values.Length == 1 || i == 0 || i > Batch ? String.Empty : " for " + Encoding.ASCII.GetString(values[i - 1]);
                    if (i > 0 || right.Length == 1) Check.Equal(left[i], i < right.Length ? right[i] : "(nothing)", "seed " + seed + ", after " + (numbers - Batch) + " numbers, number " + i + value);
                }
                Check.Equal(left[0], right[0], "seed " + seed + ": length");
            }
            while (clock.Elapsed < TimeSpan.FromSeconds(seconds));
            Console.WriteLine("Lua numbers: " + numbers + " compared, seed " + seed);
        }

        private static byte[][] Doubles(Random random)
        {
            byte[] bytes = new byte[Batch * 8];
            for (int i = 0; i < Batch; i++) BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * 8, 8), NextDouble(random));
            return new byte[][] { bytes };
        }

        private static double NextDouble(Random random)
        {
            double sign = random.Next(2) == 0 ? 1 : -1;
            switch (random.Next(10))
            {
                case 0:
                case 1:
                case 2:
                    // Any bits: every exponent, infinities, NaN, and denormal numbers.
                    return BitConverter.Int64BitsToDouble(random.NextInt64(Int64.MinValue, Int64.MaxValue));
                case 3:
                    return random.NextInt64(-1000000, 1000000);
                case 4:
                    // Around powers of two, where integers stop being exact.
                    return sign * (Math.ScaleB(1, random.Next(30, 66)) + random.Next(-3, 4));
                case 5:
                    // Around powers of ten, where the format changes to an exponent.
                    return sign * Math.BitIncrement(Math.Pow(10, random.Next(-8, 20))) * (random.Next(2) == 0 ? 1 : 1 - Math.ScaleB(1, -random.Next(40, 54)));
                case 6:
                    return sign * random.Next(100000) / 1000.0;
                case 7:
                    // Ties in the last digit.
                    return sign * (random.Next(1000000) + 0.5) / Math.ScaleB(1, random.Next(0, 12));
                case 8:
                    return BitConverter.Int64BitsToDouble(random.NextInt64(0, 1L << random.Next(1, 53)));
                default:
                    return sign * random.NextDouble() * Math.Pow(10, random.Next(-10, 20));
            }
        }

        private static byte[][] Decimals(Random random)
        {
            byte[][] values = new byte[Batch][];
            for (int i = 0; i < Batch; i++)
            {
                StringBuilder text = new StringBuilder(random.Next(3) == 0 ? "-" : String.Empty);
                int digits = random.Next(1, random.Next(2) == 0 ? 8 : 30);
                // cjson refuses a leading zero in another way than tonumber; both answers are compared.
                for (int d = 0; d < digits; d++) text.Append((char)('0' + random.Next(d == 0 ? 1 : 0, 10)));
                if (random.Next(3) != 0)
                {
                    text.Append('.');
                    for (int d = random.Next(1, 25); d > 0; d--) text.Append((char)('0' + random.Next(10)));
                }
                if (random.Next(2) == 0) text.Append(random.Next(2) == 0 ? 'e' : 'E').Append(random.Next(-340, 320).ToString(CultureInfo.InvariantCulture));
                values[i] = Encoding.ASCII.GetBytes(text.ToString());
            }
            return values;
        }

        #endregion
    }
}

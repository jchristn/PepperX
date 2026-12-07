namespace Test.Shared.Suites.Probabilistic
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// T-TDG: t-digest (TDIGEST.*). Replies, errors, INFO fields, and dumps are compared byte for byte with vectors captured from Redis
    /// 8.12.1 (RESP2 and RESP3), each replayed in Memory style and in Durable style (reload from pages per command).
    /// Envelope, snapshot, and page cases cover the stored forms. Engine cases run the family through the real Memory and Durable engines (M11B-03).
    /// </summary>
    public static class TDigestSuite
    {
        private const string Suite = "TDigest";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int n = 1;
            SketchSuiteCases.AddVectorCases(cases, Suite, "TDG", ref n);
            SketchSuiteCases.AddEnvelopeCases(cases, Suite, "TDG", ref n, new string[][]
            {
                new[] { "TDIGEST.CREATE", "k", "COMPRESSION", "50" },
                new[] { "TDIGEST.ADD", "k", "0.0", "1.5", "3.0", "4.5", "6.0", "7.5", "9.0", "10.5", "12.0", "13.5", "15.0", "16.5", "18.0", "19.5", "21.0", "22.5", "24.0", "25.5", "27.0", "28.5", "30.0", "31.5", "33.0", "34.5", "36.0", "37.5", "39.0", "40.5", "42.0", "43.5", "45.0", "46.5", "48.0", "49.5", "51.0", "52.5", "54.0", "55.5", "57.0", "58.5", "60.0", "61.5", "63.0", "64.5", "66.0", "67.5", "69.0", "70.5", "72.0", "73.5", "75.0", "76.5", "78.0", "79.5", "81.0", "82.5", "84.0", "85.5", "87.0", "88.5", "90.0", "91.5", "93.0", "94.5", "96.0", "97.5", "99.0", "100.5", "102.0", "103.5", "105.0", "106.5", "108.0", "109.5", "111.0", "112.5", "114.0", "115.5", "117.0", "118.5", "120.0", "121.5", "123.0", "124.5", "126.0", "127.5", "129.0", "130.5", "132.0", "133.5", "135.0", "136.5", "138.0", "139.5", "141.0", "142.5", "144.0", "145.5", "147.0", "148.5", "150.0", "151.5", "153.0", "154.5", "156.0", "157.5", "159.0", "160.5", "162.0", "163.5", "165.0", "166.5", "168.0", "169.5", "171.0", "172.5", "174.0", "175.5", "177.0", "178.5", "180.0", "181.5", "183.0", "184.5", "186.0", "187.5", "189.0", "190.5", "192.0", "193.5", "195.0", "196.5", "198.0", "199.5", "201.0", "202.5", "204.0", "205.5", "207.0", "208.5", "210.0", "211.5", "213.0", "214.5", "216.0", "217.5", "219.0", "220.5", "222.0", "223.5", "225.0", "226.5", "228.0", "229.5", "231.0", "232.5", "234.0", "235.5", "237.0", "238.5", "240.0", "241.5", "243.0", "244.5", "246.0", "247.5", "249.0", "250.5", "252.0", "253.5", "255.0", "256.5", "258.0", "259.5", "261.0", "262.5", "264.0", "265.5", "267.0", "268.5", "270.0", "271.5", "273.0", "274.5", "276.0", "277.5", "279.0", "280.5", "282.0", "283.5", "285.0", "286.5", "288.0", "289.5", "291.0", "292.5", "294.0", "295.5", "297.0", "298.5" },
                new[] { "TDIGEST.QUANTILE", "k", "0.5" },
                new[] { "TDIGEST.ADD", "k", "7", "8", "9" }
            });
            SketchFamily f = SketchFamily.TDigest();
            SketchEngineCases.AddCommon(cases, Suite, f, ref n);
            cases.Add(SketchEngineCases.DurableOnly(Suite, f, ref n, "Durable: a merge rewrites the destination's pages and drops those past its new end", SketchEngineExtras.TDigestMergePagesAsync));
            cases.Add(SketchEngineCases.Both(Suite, f, ref n, "TDIGEST.MERGE locks the destination and every source in key order (concurrent rotating merges finish)", (s, ct) => SketchEngineExtras.MergeOrderAsync(s, false, ct)));
            SketchEngineCases.AddLater(cases, Suite, f, ref n);
            return new TestSuiteDescriptor(Suite, "T-TDG: t-digest (TDIGEST.*)", cases);
        }
    }
}

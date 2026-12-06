namespace Test.Shared.Suites.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// What the engine cases of one probabilistic family need: its codes, the commands that build a small sketch at
    /// a key (with the <c>Modified</c> command names they publish), a write, and read commands whose replies must
    /// survive copies, renames, envelopes, and reloads. Commands use <c>{k}</c> for the key.
    /// </summary>
    internal sealed class SketchFamily
    {
        #region Internal-Members

        internal string Code { get; }

        internal string Display { get; }

        internal string TypeName { get; }

        internal ValueTypeEnum ValueType { get; }

        internal string[][] Build { get; set; } = Array.Empty<string[]>();

        internal string[] BuildEvents { get; set; } = Array.Empty<string>();

        internal string[] Write { get; set; } = Array.Empty<string>();

        internal string WriteEvent { get; set; } = String.Empty;

        internal string[][] Reads { get; set; } = Array.Empty<string[]>();

        /// <summary>Durable dirty-page check: the create on a large sketch, one write, and the most pages it may rewrite.</summary>
        internal string[] BigCreate { get; set; } = Array.Empty<string>();

        internal string[] BigWrite { get; set; } = Array.Empty<string>();

        internal int BigMaxPages { get; set; }

        #endregion

        #region Constructors-and-Factories

        internal SketchFamily(string code, string display, string typeName, ValueTypeEnum valueType)
        {
            Code = code;
            Display = display;
            TypeName = typeName;
            ValueType = valueType;
        }

        internal static SketchFamily Bloom()
        {
            return new SketchFamily("BLM", "Bloom", "MBbloom--", ValueTypeEnum.BloomFilter)
            {
                Build = new string[][] { new[] { "BF.RESERVE", "{k}", "0.01", "100" }, new[] { "BF.MADD", "{k}", "a", "b", "c" } },
                BuildEvents = new[] { "bf.reserve", "bf.madd" },
                Write = new[] { "BF.ADD", "{k}", "d" },
                WriteEvent = "bf.add",
                Reads = new string[][] { new[] { "BF.INFO", "{k}" }, new[] { "BF.MEXISTS", "{k}", "a", "b", "c", "d", "zz" }, new[] { "BF.CARD", "{k}" }, new[] { "BF.SCANDUMP", "{k}", "0" } },
                BigCreate = new[] { "BF.RESERVE", "{k}", "0.001", "1000000" },
                BigWrite = new[] { "BF.ADD", "{k}", "one" },
                BigMaxPages = 10
            };
        }

        internal static SketchFamily Cuckoo()
        {
            return new SketchFamily("CUK", "Cuckoo", "MBbloomCF", ValueTypeEnum.CuckooFilter)
            {
                Build = new string[][] { new[] { "CF.RESERVE", "{k}", "64" }, new[] { "CF.INSERT", "{k}", "ITEMS", "a", "b", "c" } },
                BuildEvents = new[] { "cf.reserve", "cf.insert" },
                Write = new[] { "CF.ADDNX", "{k}", "d" },
                WriteEvent = "cf.addnx",
                Reads = new string[][] { new[] { "CF.INFO", "{k}" }, new[] { "CF.MEXISTS", "{k}", "a", "b", "c", "d", "zz" }, new[] { "CF.COUNT", "{k}", "a" }, new[] { "CF.SCANDUMP", "{k}", "0" } },
                BigCreate = new[] { "CF.RESERVE", "{k}", "4000000" },
                BigWrite = new[] { "CF.ADD", "{k}", "one" },
                BigMaxPages = 21
            };
        }

        internal static SketchFamily CountMin()
        {
            return new SketchFamily("CMS", "count-min", "CMSk-TYPE", ValueTypeEnum.CountMinSketch)
            {
                Build = new string[][] { new[] { "CMS.INITBYDIM", "{k}", "50", "4" }, new[] { "CMS.INCRBY", "{k}", "a", "3", "b", "4" } },
                BuildEvents = new[] { "cms.initbydim", "cms.incrby" },
                Write = new[] { "CMS.INCRBY", "{k}", "c", "1" },
                WriteEvent = "cms.incrby",
                Reads = new string[][] { new[] { "CMS.INFO", "{k}" }, new[] { "CMS.QUERY", "{k}", "a", "b", "c", "zz" } },
                BigCreate = new[] { "CMS.INITBYDIM", "{k}", "100000", "10" },
                BigWrite = new[] { "CMS.INCRBY", "{k}", "one", "5" },
                BigMaxPages = 11
            };
        }

        internal static SketchFamily TopK()
        {
            return new SketchFamily("TPK", "Top-K", "TopK-TYPE", ValueTypeEnum.TopK)
            {
                Build = new string[][] { new[] { "TOPK.RESERVE", "{k}", "3", "20", "4", "0.9" }, new[] { "TOPK.ADD", "{k}", "a", "b", "a", "c" } },
                BuildEvents = new[] { "topk.reserve", "topk.add" },
                Write = new[] { "TOPK.INCRBY", "{k}", "d", "5" },
                WriteEvent = "topk.incrby",
                Reads = new string[][] { new[] { "TOPK.INFO", "{k}" }, new[] { "TOPK.LIST", "{k}", "WITHCOUNT" }, new[] { "TOPK.QUERY", "{k}", "a", "d", "zz" }, new[] { "TOPK.COUNT", "{k}", "a", "b" } },
                BigCreate = new[] { "TOPK.RESERVE", "{k}", "10", "40000", "8", "0.9" },
                BigWrite = new[] { "TOPK.ADD", "{k}", "one" },
                BigMaxPages = 12
            };
        }

        internal static SketchFamily TDigest()
        {
            return new SketchFamily("TDG", "t-digest", "TDIS-TYPE", ValueTypeEnum.TDigest)
            {
                Build = new string[][] { new[] { "TDIGEST.CREATE", "{k}", "COMPRESSION", "100" }, new[] { "TDIGEST.ADD", "{k}", "1", "2", "3", "4", "5" } },
                BuildEvents = new[] { "tdigest.create", "tdigest.add" },
                Write = new[] { "TDIGEST.ADD", "{k}", "6" },
                WriteEvent = "tdigest.add",
                Reads = new string[][] { new[] { "TDIGEST.QUANTILE", "{k}", "0", "0.5", "1" }, new[] { "TDIGEST.CDF", "{k}", "3" }, new[] { "TDIGEST.MIN", "{k}" }, new[] { "TDIGEST.INFO", "{k}" } }
            };
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Commands with <c>{k}</c> replaced by a key.
        /// </summary>
        internal static string[] At(string[] command, string key)
        {
            string[] copy = new string[command.Length];
            for (int i = 0; i < command.Length; i++) copy[i] = command[i] == "{k}" ? key : command[i];
            return copy;
        }

        internal static List<string[]> At(string[][] commands, string key)
        {
            List<string[]> list = new List<string[]>();
            foreach (string[] c in commands) list.Add(At(c, key));
            return list;
        }

        #endregion
    }
}

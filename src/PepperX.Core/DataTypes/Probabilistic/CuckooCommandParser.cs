namespace PepperX.Core.DataTypes.Probabilistic
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the <c>CF.*</c> commands with RedisBloom 8.12's arity, argument checks, and error texts.
    /// </summary>
    public static class CuckooCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries. <c>CF.COMPACT</c> carries Redis's flags (<c>readonly</c> and
        /// <c>fast</c>, as <c>COMMAND INFO</c> reports them) although it changes the filter; the engines still
        /// persist and version the change.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("CF.RESERVE", -3, DataTypeFamilyEnum.Cuckoo, W, ParseReserve),
            new DataTypeCommandSpec("CF.ADD", 3, DataTypeFamilyEnum.Cuckoo, W, ParseAdd),
            new DataTypeCommandSpec("CF.ADDNX", 3, DataTypeFamilyEnum.Cuckoo, W, ParseAdd),
            new DataTypeCommandSpec("CF.INSERT", -4, DataTypeFamilyEnum.Cuckoo, W, ParseInsert),
            new DataTypeCommandSpec("CF.INSERTNX", -4, DataTypeFamilyEnum.Cuckoo, W, ParseInsert),
            new DataTypeCommandSpec("CF.EXISTS", 3, DataTypeFamilyEnum.Cuckoo, R, ParseCheck),
            new DataTypeCommandSpec("CF.MEXISTS", -3, DataTypeFamilyEnum.Cuckoo, R, ParseCheck),
            new DataTypeCommandSpec("CF.COUNT", 3, DataTypeFamilyEnum.Cuckoo, R, ParseCheck),
            new DataTypeCommandSpec("CF.DEL", 3, DataTypeFamilyEnum.Cuckoo, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseDelete),
            new DataTypeCommandSpec("CF.COMPACT", 2, DataTypeFamilyEnum.Cuckoo, R, ParseCompact),
            new DataTypeCommandSpec("CF.INFO", 2, DataTypeFamilyEnum.Cuckoo, R, ParseInfo),
            new DataTypeCommandSpec("CF.DEBUG", 2, DataTypeFamilyEnum.Cuckoo, R, ParseDebug),
            new DataTypeCommandSpec("CF.SCANDUMP", 3, DataTypeFamilyEnum.Cuckoo, R, ParseScanDump),
            new DataTypeCommandSpec("CF.LOADCHUNK", 4, DataTypeFamilyEnum.Cuckoo, W, ParseLoadChunk)
        };

        #endregion

        #region Private-Members

        private const DataTypeCommandFlagsEnum W = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom;
        private const DataTypeCommandFlagsEnum R = DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast;

        #endregion

        #region Private-Methods

        private static long Option(CommandArguments args, DataTypeCommandSpec spec, string name, long value, long min, long max)
        {
            int loc = SketchArgs.ArgIndex(args, name, 0);
            if (loc == -1) return value;
            // Redis 8.12.1 reads past argv here (a crash); PepperX reports the arity error instead.
            if (loc + 1 >= args.Count) throw SketchArgs.WrongArity(spec);
            if (!SketchArgs.TryLong(args, loc + 1, out value)) throw new CommandException("Couldn't parse " + name);
            if (value < min || value > max) throw new CommandException(name + ": value must be in the range [" + min + ", " + max + "]");
            return value;
        }

        private static DataTypeCommand ParseReserve(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count % 2 == 0) throw SketchArgs.WrongArity(spec);
            ProbabilisticSettings settings = ProbabilisticSettings.Default;
            long capacity;
            if (!SketchArgs.TryLong(args, 2, out capacity)) throw new CommandException("Bad capacity");
            long maxIterations = Option(args, spec, "MAXITERATIONS", settings.CuckooMaxIterations, 1, ProbabilisticSettings.CuckooMaxIterationsMax);
            long bucketSize = Option(args, spec, "BUCKETSIZE", settings.CuckooBucketSize, 1, ProbabilisticSettings.CuckooBucketSizeMax);
            long expansion = Option(args, spec, "EXPANSION", settings.CuckooExpansion, ProbabilisticSettings.ExpansionMin, ProbabilisticSettings.ExpansionMax);
            if (bucketSize * 2 > capacity || capacity > ProbabilisticSettings.CuckooInitialSizeMax)
            {
                throw new CommandException("Capacity must be in the range [2 * BUCKETSIZE, " + ProbabilisticSettings.CuckooInitialSizeMax + "]");
            }
            CuckooReserveRequest request = new CuckooReserveRequest
            {
                Key = args.Key(1),
                Capacity = capacity,
                BucketSize = bucketSize,
                MaxIterations = maxIterations,
                Expansion = expansion
            };
            return new DataTypeCommand<CuckooReserveRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Cuckoo(e).CuckooReserveAsync(c, r, t), CuckooReplies.Reserve);
        }

        private static DataTypeCommand ParseAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            CuckooInsertRequest request = new CuckooInsertRequest
            {
                Key = args.Key(1),
                Items = args.BytesList(2, 1),
                NotExisting = spec.Name.EndsWith("X", System.StringComparison.Ordinal),
                Capacity = ProbabilisticSettings.Default.CuckooInitialSize
            };
            return Insert(spec, request);
        }

        private static DataTypeCommand ParseInsert(CommandArguments args, DataTypeCommandSpec spec)
        {
            ProbabilisticSettings settings = ProbabilisticSettings.Default;
            CuckooInsertRequest request = new CuckooInsertRequest
            {
                Key = args.Key(1),
                Multi = true,
                NotExisting = spec.Name.EndsWith("X", System.StringComparison.Ordinal),
                Capacity = settings.CuckooInitialSize
            };
            int pos = 2;
            int itemsPos = -1;
            while (pos < args.Count && itemsPos < 0)
            {
                switch (SketchArgs.LowerAt(args, pos, 0))
                {
                    case 'c':
                        {
                            if (++pos == args.Count) throw SketchArgs.WrongArity(spec);
                            long capacity;
                            if (!SketchArgs.TryLong(args, pos++, out capacity)) throw new CommandException("Bad capacity");
                            if (capacity < settings.CuckooInitialSizeMin || capacity > ProbabilisticSettings.CuckooInitialSizeMax)
                            {
                                throw new CommandException("Capacity must be in the range [cf-bucket-size * 2, " + ProbabilisticSettings.CuckooInitialSizeMax + "]");
                            }
                            request.Capacity = capacity;
                            break;
                        }
                    case 'i':
                        itemsPos = ++pos;
                        break;
                    case 'n':
                        request.NoCreate = true;
                        pos++;
                        break;
                    default:
                        throw new CommandException("Unknown argument received");
                }
            }
            if (itemsPos < 0 || itemsPos == args.Count) throw SketchArgs.WrongArity(spec);
            request.Items = args.BytesList(itemsPos, args.Count - itemsPos);
            return Insert(spec, request);
        }

        private static DataTypeCommand Insert(DataTypeCommandSpec spec, CuckooInsertRequest request)
        {
            return new DataTypeCommand<CuckooInsertRequest, SketchItemsResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Cuckoo(e).CuckooAddAsync(c, r, t), CuckooReplies.Add);
        }

        private static DataTypeCommand ParseCheck(CommandArguments args, DataTypeCommandSpec spec)
        {
            SketchItemsRequest request = new SketchItemsRequest
            {
                Key = args.Key(1),
                Items = args.BytesList(2, args.Count - 2),
                Multi = spec.Name == "CF.MEXISTS"
            };
            if (spec.Name == "CF.COUNT")
            {
                return new DataTypeCommand<SketchItemsRequest, SketchItemsResult>(spec, request,
                    (e, c, r, t) => ProbabilisticEngines.Cuckoo(e).CuckooCountAsync(c, r, t), CuckooReplies.Count);
            }
            return new DataTypeCommand<SketchItemsRequest, SketchItemsResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Cuckoo(e).CuckooExistsAsync(c, r, t), CuckooReplies.Exists);
        }

        private static DataTypeCommand ParseDelete(CommandArguments args, DataTypeCommandSpec spec)
        {
            SketchItemsRequest request = new SketchItemsRequest { Key = args.Key(1), Items = args.BytesList(2, 1) };
            return new DataTypeCommand<SketchItemsRequest, SketchItemsResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Cuckoo(e).CuckooDeleteAsync(c, r, t), CuckooReplies.Delete);
        }

        private static DataTypeCommand ParseCompact(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Cuckoo(e).CuckooCompactAsync(c, r, t), CuckooReplies.Compact);
        }

        private static DataTypeCommand ParseInfo(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, SketchInfoResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Cuckoo(e).CuckooInfoAsync(c, r, t), CuckooReplies.Info);
        }

        private static DataTypeCommand ParseDebug(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, SketchTextResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Cuckoo(e).CuckooDebugAsync(c, r, t), CuckooReplies.Debug);
        }

        private static DataTypeCommand ParseScanDump(CommandArguments args, DataTypeCommandSpec spec)
        {
            long position;
            if (!SketchArgs.TryLong(args, 2, out position) || position < 0) throw new CommandException("Invalid position");
            SketchScanDumpRequest request = new SketchScanDumpRequest { Key = args.Key(1), Iterator = position };
            return new DataTypeCommand<SketchScanDumpRequest, SketchDumpResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Cuckoo(e).CuckooScanDumpAsync(c, r, t), CuckooReplies.ScanDump);
        }

        private static DataTypeCommand ParseLoadChunk(CommandArguments args, DataTypeCommandSpec spec)
        {
            long position;
            if (!SketchArgs.TryLong(args, 2, out position) || position == 0) throw new CommandException("Invalid position");
            SketchLoadChunkRequest request = new SketchLoadChunkRequest { Key = args.Key(1), Iterator = position, Data = args.Bytes(3) };
            return new DataTypeCommand<SketchLoadChunkRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Cuckoo(e).CuckooLoadChunkAsync(c, r, t), CuckooReplies.LoadChunk);
        }

        #endregion
    }
}

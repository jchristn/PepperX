namespace PepperX.Core.DataTypes.Probabilistic
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the <c>BF.*</c> commands with RedisBloom 8.12's arity, argument checks, and error texts. Arity is
    /// checked by <see cref="ProbabilisticCommandParser"/> before these run; argument errors Redis reports only
    /// after its key checks are carried in the request.
    /// </summary>
    public static class BloomCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("BF.RESERVE", -4, DataTypeFamilyEnum.Bloom, W, ParseReserve),
            new DataTypeCommandSpec("BF.ADD", 3, DataTypeFamilyEnum.Bloom, W, ParseAdd),
            new DataTypeCommandSpec("BF.MADD", -3, DataTypeFamilyEnum.Bloom, W, ParseAdd),
            new DataTypeCommandSpec("BF.INSERT", -4, DataTypeFamilyEnum.Bloom, W, ParseInsert),
            new DataTypeCommandSpec("BF.EXISTS", 3, DataTypeFamilyEnum.Bloom, R, ParseExists),
            new DataTypeCommandSpec("BF.MEXISTS", -3, DataTypeFamilyEnum.Bloom, R, ParseExists),
            new DataTypeCommandSpec("BF.CARD", 2, DataTypeFamilyEnum.Bloom, R, ParseCard),
            new DataTypeCommandSpec("BF.INFO", -2, DataTypeFamilyEnum.Bloom, R, ParseInfo),
            new DataTypeCommandSpec("BF.DEBUG", 2, DataTypeFamilyEnum.Bloom, R, ParseDebug),
            new DataTypeCommandSpec("BF.SCANDUMP", 3, DataTypeFamilyEnum.Bloom, R, ParseScanDump),
            new DataTypeCommandSpec("BF.LOADCHUNK", 4, DataTypeFamilyEnum.Bloom, W, ParseLoadChunk)
        };

        #endregion

        #region Private-Members

        private const DataTypeCommandFlagsEnum W = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom;
        private const DataTypeCommandFlagsEnum R = DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast;

        #endregion

        #region Private-Methods

        private static DataTypeCommand ParseReserve(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 7) throw SketchArgs.WrongArity(spec);
            ProbabilisticSettings settings = ProbabilisticSettings.Default;
            double errorRate;
            if (!SketchArgs.TryDouble(args, 2, out errorRate)) throw new CommandException("ERR bad error rate");
            if (!(errorRate > 0 && errorRate < 1)) throw new CommandException("ERR error rate must be in the range (0.000000, 1.000000)");
            if (errorRate > ProbabilisticSettings.BloomErrorRateCap) errorRate = ProbabilisticSettings.BloomErrorRateCap;

            long capacity;
            if (!SketchArgs.TryLong(args, 3, out capacity)) throw new CommandException("ERR bad capacity");
            if (capacity < ProbabilisticSettings.BloomInitialSizeMin || capacity > ProbabilisticSettings.BloomInitialSizeMax)
            {
                throw new CommandException("ERR capacity must be in the range [" + ProbabilisticSettings.BloomInitialSizeMin + ", " + ProbabilisticSettings.BloomInitialSizeMax + "]");
            }

            bool nonScaling = settings.BloomExpansion == 0;
            if (SketchArgs.ArgIndex(args, "NONSCALING", 0) != -1) nonScaling = true;

            long expansion = settings.BloomExpansion;
            int exLoc = SketchArgs.ArgIndex(args, "EXPANSION", 0);
            if (exLoc + 1 == args.Count) throw new CommandException("ERR no expansion");
            if (exLoc != -1)
            {
                if (!SketchArgs.TryLong(args, exLoc + 1, out expansion)) throw new CommandException("ERR bad expansion");
                if (expansion == 0) nonScaling = true;
                else if (nonScaling) throw new CommandException("Nonscaling filters cannot expand");
                if (expansion < ProbabilisticSettings.ExpansionMin || expansion > ProbabilisticSettings.ExpansionMax)
                {
                    throw new CommandException("ERR expansion must be in the range [" + ProbabilisticSettings.ExpansionMin + ", " + ProbabilisticSettings.ExpansionMax + "]");
                }
            }

            BloomReserveRequest request = new BloomReserveRequest
            {
                Key = args.Key(1),
                ErrorRate = errorRate,
                Capacity = capacity,
                Expansion = expansion,
                NonScaling = nonScaling
            };
            return new DataTypeCommand<BloomReserveRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Bloom(e).BloomReserveAsync(c, r, t), BloomReplies.Reserve);
        }

        private static BloomInsertRequest Defaults(CommandArguments args)
        {
            ProbabilisticSettings settings = ProbabilisticSettings.Default;
            return new BloomInsertRequest
            {
                Key = args.Key(1),
                Capacity = settings.BloomInitialSize,
                ErrorRate = settings.BloomErrorRate,
                Expansion = settings.BloomExpansion,
                NonScaling = settings.BloomExpansion == 0
            };
        }

        private static DataTypeCommand ParseAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            BloomInsertRequest request = Defaults(args);
            request.Multi = spec.Name == "BF.MADD";
            request.Command = spec.Name.ToLowerInvariant();
            request.Items = args.BytesList(2, args.Count - 2);
            return Insert(spec, request);
        }

        private static DataTypeCommand ParseInsert(CommandArguments args, DataTypeCommandSpec spec)
        {
            BloomInsertRequest request = Defaults(args);
            request.Multi = true;
            request.Command = "bf.insert";
            int itemsIndex = -1;
            int pos = 2;
            while (pos < args.Count && itemsIndex < 0)
            {
                int first = SketchArgs.LowerAt(args, pos, 0);
                switch (first)
                {
                    case 'i':
                        itemsIndex = ++pos;
                        break;
                    case 'e':
                        {
                            bool isError = SketchArgs.LowerAt(args, pos, 1) == 'r';
                            if (++pos == args.Count) throw SketchArgs.WrongArity(spec);
                            if (isError)
                            {
                                double rate;
                                if (!SketchArgs.TryDouble(args, pos++, out rate) || !(rate > 0 && rate < 1)) throw new CommandException("Bad error rate");
                                if (rate > ProbabilisticSettings.BloomErrorRateCap) rate = ProbabilisticSettings.BloomErrorRateCap;
                                request.ErrorRate = rate;
                            }
                            else
                            {
                                long expansion;
                                if (!SketchArgs.TryLong(args, pos++, out expansion) || expansion < ProbabilisticSettings.ExpansionMin || expansion > ProbabilisticSettings.ExpansionMax)
                                {
                                    throw new CommandException("Bad expansion");
                                }
                                request.Expansion = expansion;
                            }
                            break;
                        }
                    case 'c':
                        {
                            if (++pos == args.Count) throw SketchArgs.WrongArity(spec);
                            long capacity;
                            if (!SketchArgs.TryLong(args, pos++, out capacity) || capacity < ProbabilisticSettings.BloomInitialSizeMin || capacity > ProbabilisticSettings.BloomInitialSizeMax)
                            {
                                throw new CommandException("Bad capacity");
                            }
                            request.Capacity = capacity;
                            break;
                        }
                    case 'n':
                        if (SketchArgs.LowerAt(args, pos, 2) == 'c') request.NoCreate = true;
                        else request.NonScaling = true;
                        pos++;
                        break;
                    default:
                        throw new CommandException("Unknown argument received");
                }
            }
            if (request.Expansion == 0) request.NonScaling = true;
            if (itemsIndex < 0 || itemsIndex == args.Count) throw SketchArgs.WrongArity(spec);
            request.Items = args.BytesList(itemsIndex, args.Count - itemsIndex);
            return Insert(spec, request);
        }

        private static DataTypeCommand Insert(DataTypeCommandSpec spec, BloomInsertRequest request)
        {
            return new DataTypeCommand<BloomInsertRequest, SketchItemsResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Bloom(e).BloomAddAsync(c, r, t), BloomReplies.Add);
        }

        private static DataTypeCommand ParseExists(CommandArguments args, DataTypeCommandSpec spec)
        {
            SketchItemsRequest request = new SketchItemsRequest
            {
                Key = args.Key(1),
                Items = args.BytesList(2, args.Count - 2),
                Multi = spec.Name == "BF.MEXISTS"
            };
            return new DataTypeCommand<SketchItemsRequest, SketchItemsResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Bloom(e).BloomExistsAsync(c, r, t), BloomReplies.Exists);
        }

        private static DataTypeCommand ParseCard(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, CountResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Bloom(e).BloomCardAsync(c, r, t), BloomReplies.Card);
        }

        private static DataTypeCommand ParseInfo(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 3) throw SketchArgs.WrongArity(spec);
            BloomInfoRequest request = new BloomInfoRequest
            {
                Key = args.Key(1),
                Field = args.Count == 3 ? args.Text(2) : null
            };
            return new DataTypeCommand<BloomInfoRequest, SketchInfoResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Bloom(e).BloomInfoAsync(c, r, t), BloomReplies.Info);
        }

        private static DataTypeCommand ParseDebug(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, SketchTextResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Bloom(e).BloomDebugAsync(c, r, t), BloomReplies.Debug);
        }

        private static DataTypeCommand ParseScanDump(CommandArguments args, DataTypeCommandSpec spec)
        {
            long iterator;
            bool ok = SketchArgs.TryLong(args, 2, out iterator);
            SketchScanDumpRequest request = new SketchScanDumpRequest
            {
                Key = args.Key(1),
                Iterator = iterator,
                ArgumentError = ok ? null : "Second argument must be numeric"
            };
            return new DataTypeCommand<SketchScanDumpRequest, SketchDumpResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Bloom(e).BloomScanDumpAsync(c, r, t), BloomReplies.ScanDump);
        }

        private static DataTypeCommand ParseLoadChunk(CommandArguments args, DataTypeCommandSpec spec)
        {
            long iterator;
            if (!SketchArgs.TryLong(args, 2, out iterator)) throw new CommandException("ERR Second argument must be numeric");
            SketchLoadChunkRequest request = new SketchLoadChunkRequest
            {
                Key = args.Key(1),
                Iterator = iterator,
                Data = args.Bytes(3)
            };
            return new DataTypeCommand<SketchLoadChunkRequest, OkResult>(spec, request,
                (e, c, r, t) => ProbabilisticEngines.Bloom(e).BloomLoadChunkAsync(c, r, t), BloomReplies.LoadChunk);
        }

        #endregion
    }
}

namespace PepperX.Core.DataTypes.Bits
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the bitmap and bitfield commands into requests, with Redis's argument errors. Arity is checked by
    /// <see cref="DataTypeCommandParser"/> before these run.
    /// </summary>
    public static class BitCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("SETBIT", 4, DataTypeFamilyEnum.Bit, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseSetBit),
            new DataTypeCommandSpec("GETBIT", 3, DataTypeFamilyEnum.Bit, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseGetBit),
            new DataTypeCommandSpec("BITCOUNT", -2, DataTypeFamilyEnum.Bit, DataTypeCommandFlagsEnum.ReadOnly, ParseCount),
            new DataTypeCommandSpec("BITPOS", -3, DataTypeFamilyEnum.Bit, DataTypeCommandFlagsEnum.ReadOnly, ParsePosition),
            new DataTypeCommandSpec("BITOP", -4, DataTypeFamilyEnum.Bit, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseOperation),
            new DataTypeCommandSpec("BITFIELD", -2, DataTypeFamilyEnum.Bit, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseField),
            new DataTypeCommandSpec("BITFIELD_RO", -2, DataTypeFamilyEnum.Bit, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseField),
            new DataTypeCommandSpec("BITRANGEINTARRAY", -4, DataTypeFamilyEnum.Bit, DataTypeCommandFlagsEnum.ReadOnly, ParseRangeIntArray)
        };

        #endregion

        #region Private-Members

        // Redis's proto-max-bulk-len default (512 MB): bit offsets address at most this many bytes.
        private const long _MaxBytes = 512L * 1024 * 1024;

        private static string BitArgument => "ERR The bit argument must be 1 or 0.";
        private static string NotSingleSource => "ERR BITOP NOT must be called with a single source key.";
        private static string InvalidOverflow => "ERR Invalid OVERFLOW type specified";
        private static string ReadOnlyField => "ERR BITFIELD_RO only supports the GET subcommand";
        private static string NegativeLimit => "ERR LIMIT can't be negative";

        #endregion

        #region Private-Methods

        private static DataTypeCommand ParseSetBit(CommandArguments args, DataTypeCommandSpec spec)
        {
            long offset = BitOffset(args, 2, false, 0);
            long value;
            if (!CommandArguments.TryParseLong(args.Span(3), out value) || (value & ~1L) != 0) throw new CommandException(RedisErrors.BitValueOutOfRange);
            BitSetRequest request = new BitSetRequest { Key = args.Key(1), Offset = offset, Value = value == 1 };
            return new DataTypeCommand<BitSetRequest, BitValueResult>(spec, request,
                (e, c, r, t) => e.BitSetAsync(c, r, t), BitReplies.SetBit);
        }

        private static DataTypeCommand ParseGetBit(CommandArguments args, DataTypeCommandSpec spec)
        {
            BitGetRequest request = new BitGetRequest { Key = args.Key(1), Offset = BitOffset(args, 2, false, 0) };
            return new DataTypeCommand<BitGetRequest, BitValueResult>(spec, request,
                (e, c, r, t) => e.BitGetAsync(c, r, t), BitReplies.GetBit);
        }

        private static DataTypeCommand ParseCount(CommandArguments args, DataTypeCommandSpec spec)
        {
            BitCountRequest request = new BitCountRequest { Key = args.Key(1) };
            if (args.Count == 4 || args.Count == 5)
            {
                request.Start = args.Long(2);
                request.End = args.Long(3);
                if (args.Count == 5) request.BitUnit = Unit(args, 4);
            }
            else if (args.Count != 2)
            {
                throw new CommandException(RedisErrors.Syntax);
            }
            return new DataTypeCommand<BitCountRequest, CountResult>(spec, request,
                (e, c, r, t) => e.BitCountAsync(c, r, t), BitReplies.Count);
        }

        private static DataTypeCommand ParsePosition(CommandArguments args, DataTypeCommandSpec spec)
        {
            long bit = args.Long(2);
            if (bit != 0 && bit != 1) throw new CommandException(BitArgument);
            BitPositionRequest request = new BitPositionRequest { Key = args.Key(1), Bit = (int)bit };
            if (args.Count >= 4 && args.Count <= 6)
            {
                request.Start = args.Long(3);
                if (args.Count == 6) request.BitUnit = Unit(args, 5);
                if (args.Count >= 5) request.End = args.Long(4);
            }
            else if (args.Count != 3)
            {
                throw new CommandException(RedisErrors.Syntax);
            }
            return new DataTypeCommand<BitPositionRequest, CountResult>(spec, request,
                (e, c, r, t) => e.BitPositionAsync(c, r, t), BitReplies.Position);
        }

        private static DataTypeCommand ParseOperation(CommandArguments args, DataTypeCommandSpec spec)
        {
            BitOpEnum op;
            if (args.Is(1, "AND")) op = BitOpEnum.And;
            else if (args.Is(1, "OR")) op = BitOpEnum.Or;
            else if (args.Is(1, "XOR")) op = BitOpEnum.Xor;
            else if (args.Is(1, "NOT")) op = BitOpEnum.Not;
            else if (args.Is(1, "DIFF")) op = BitOpEnum.Diff;
            else if (args.Is(1, "DIFF1")) op = BitOpEnum.Diff1;
            else if (args.Is(1, "ANDOR")) op = BitOpEnum.AndOr;
            else if (args.Is(1, "ONE")) op = BitOpEnum.One;
            else throw new CommandException(RedisErrors.Syntax);

            if (op == BitOpEnum.Not && args.Count != 4) throw new CommandException(NotSingleSource);
            if ((op == BitOpEnum.Diff || op == BitOpEnum.Diff1 || op == BitOpEnum.AndOr) && args.Count < 5)
            {
                throw new CommandException("ERR BITOP " + args.Text(1).ToUpperInvariant() + " must be called with at least two source keys.");
            }
            BitOperationRequest request = new BitOperationRequest
            {
                Operation = op,
                Destination = args.Key(2),
                Sources = args.Keys(3, args.Count - 3)
            };
            return new DataTypeCommand<BitOperationRequest, CountResult>(spec, request,
                (e, c, r, t) => e.BitOperationAsync(c, r, t), BitReplies.Operation);
        }

        private static DataTypeCommand ParseField(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool readOnlyCommand = spec.Name == "BITFIELD_RO";
            BitFieldRequest request = new BitFieldRequest { Key = args.Key(1), ReadOnly = readOnlyCommand };
            BitFieldOverflowEnum overflow = BitFieldOverflowEnum.Wrap;
            bool writes = false;
            for (int j = 2; j < args.Count; j++)
            {
                int remaining = args.Count - j - 1;
                BitFieldOpKindEnum kind;
                if (args.Is(j, "GET") && remaining >= 2)
                {
                    kind = BitFieldOpKindEnum.Get;
                }
                else if (args.Is(j, "SET") && remaining >= 3)
                {
                    kind = BitFieldOpKindEnum.Set;
                }
                else if (args.Is(j, "INCRBY") && remaining >= 3)
                {
                    kind = BitFieldOpKindEnum.IncrBy;
                }
                else if (args.Is(j, "OVERFLOW") && remaining >= 1)
                {
                    j++;
                    if (args.Is(j, "WRAP")) overflow = BitFieldOverflowEnum.Wrap;
                    else if (args.Is(j, "SAT")) overflow = BitFieldOverflowEnum.Sat;
                    else if (args.Is(j, "FAIL")) overflow = BitFieldOverflowEnum.Fail;
                    else throw new CommandException(InvalidOverflow);
                    continue;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }

                BitFieldType type = FieldType(args, j + 1);
                long offset = BitOffset(args, j + 2, true, type.Bits);
                long value = 0;
                if (kind != BitFieldOpKindEnum.Get)
                {
                    writes = true;
                    value = args.Long(j + 3);
                }
                request.Operations.Add(new BitFieldSubcommand
                {
                    Kind = kind,
                    Type = type,
                    Offset = (ulong)offset,
                    Value = value,
                    Overflow = overflow
                });
                j += kind == BitFieldOpKindEnum.Get ? 2 : 3;
            }

            if (writes && readOnlyCommand) throw new CommandException(ReadOnlyField);
            return new DataTypeCommand<BitFieldRequest, BitFieldResult>(spec, request,
                (e, c, r, t) => e.BitFieldAsync(c, r, t), BitReplies.Field);
        }

        private static DataTypeCommand ParseRangeIntArray(CommandArguments args, DataTypeCommandSpec spec)
        {
            BitRangeIntArrayRequest request = new BitRangeIntArrayRequest { Key = args.Key(1), Start = args.Long(2), End = args.Long(3) };
            for (int j = 4; j < args.Count; j++)
            {
                if (args.Is(j, "BIT"))
                {
                    request.BitUnit = true;
                }
                else if (args.Is(j, "BYTE"))
                {
                    request.BitUnit = false;
                }
                else if (args.Is(j, "ZEROS"))
                {
                    request.Zeros = true;
                }
                else if (args.Is(j, "LIMIT") && j + 1 < args.Count)
                {
                    long limit = args.Long(j + 1);
                    if (limit < 0) throw new CommandException(NegativeLimit);
                    request.Limit = limit;
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            return new DataTypeCommand<BitRangeIntArrayRequest, BitOffsetsResult>(spec, request,
                (e, c, r, t) => e.BitRangeIntArrayAsync(c, r, t), BitReplies.RangeIntArray);
        }

        private static bool Unit(CommandArguments args, int index)
        {
            if (args.Is(index, "BIT")) return true;
            if (args.Is(index, "BYTE")) return false;
            throw new CommandException(RedisErrors.Syntax);
        }

        /// <summary>
        /// Redis <c>getBitOffsetFromArgument</c>: a non-negative integer addressing at most 512 MB, with an
        /// optional <c>#</c> prefix (bitfields only) that multiplies by the field width without overflow checks.
        /// </summary>
        private static long BitOffset(CommandArguments args, int index, bool hash, int bits)
        {
            ReadOnlySpan<byte> s = args.Span(index);
            bool useHash = false;
            if (hash && s.Length > 0 && s[0] == '#')
            {
                useHash = true;
                s = s.Slice(1);
            }
            long offset;
            if (!CommandArguments.TryParseLong(s, out offset)) throw new CommandException(RedisErrors.BitOffsetOutOfRange);
            if (useHash) offset = unchecked(offset * bits);
            if (offset < 0 || (offset >> 3) >= _MaxBytes) throw new CommandException(RedisErrors.BitOffsetOutOfRange);
            return offset;
        }

        /// <summary>
        /// Redis <c>getBitfieldTypeFromArgument</c>: a lowercase <c>i</c> or <c>u</c>, then a <c>string2ll</c>
        /// width of 1 to 64 (signed) or 63 (unsigned).
        /// </summary>
        private static BitFieldType FieldType(CommandArguments args, int index)
        {
            ReadOnlySpan<byte> s = args.Span(index);
            if (s.Length < 2 || (s[0] != 'i' && s[0] != 'u')) throw new CommandException(RedisErrors.InvalidBitFieldType);
            bool signed = s[0] == 'i';
            long bits;
            if (!CommandArguments.TryParseLong(s.Slice(1), out bits) || bits < 1 || (signed && bits > 64) || (!signed && bits > 63))
            {
                throw new CommandException(RedisErrors.InvalidBitFieldType);
            }
            return new BitFieldType(signed, (int)bits);
        }

        #endregion
    }
}

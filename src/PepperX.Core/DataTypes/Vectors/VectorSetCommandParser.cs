namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the vector set commands of Redis 8.12.1 (<c>VADD</c>, <c>VSIM</c>, <c>VREM</c>, <c>VCARD</c>,
    /// <c>VDIM</c>, <c>VEMB</c>, <c>VGETATTR</c>, <c>VSETATTR</c>, <c>VINFO</c>, <c>VLINKS</c>, <c>VRANDMEMBER</c>,
    /// <c>VISMEMBER</c>, <c>VRANGE</c>) into requests, with Redis's arity checks and argument errors in Redis's
    /// order. Commands execute against an engine implementing <see cref="IVectorSetEngine"/>.
    /// <para>
    /// Arity errors name the command in upper case (<c>ERR wrong number of arguments for 'VADD' command</c>), as
    /// Redis does for module commands, so <see cref="TryParse"/> checks arity itself rather than relying on
    /// <see cref="DataTypeCommandParser"/>.
    /// </para>
    /// </summary>
    public static class VectorSetCommandParser
    {
        #region Public-Members

        /// <summary>
        /// Largest vector dimension accepted (<c>VSET_MAX_VECTOR_DIM</c>).
        /// </summary>
        public static int MaxDimension => 65536;

        /// <summary>
        /// The family's command table entries, with Redis's arity and flags (<c>COMMAND INFO</c>).
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("VADD", -5, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseAdd),
            new DataTypeCommandSpec("VREM", 3, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.Write, ParseRemove),
            new DataTypeCommandSpec("VSIM", -4, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.ReadOnly, ParseSimilarity),
            new DataTypeCommandSpec("VDIM", 2, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseDimension),
            new DataTypeCommandSpec("VCARD", 2, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseCardinality),
            new DataTypeCommandSpec("VEMB", -3, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseEmbedding),
            new DataTypeCommandSpec("VLINKS", -3, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseLinks),
            new DataTypeCommandSpec("VINFO", 2, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseInfo),
            new DataTypeCommandSpec("VSETATTR", 4, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseSetAttribute),
            new DataTypeCommandSpec("VGETATTR", 3, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseGetAttribute),
            new DataTypeCommandSpec("VRANDMEMBER", -2, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.ReadOnly, ParseRandomMember),
            new DataTypeCommandSpec("VISMEMBER", 3, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.ReadOnly, ParseIsMember),
            new DataTypeCommandSpec("VRANGE", -4, DataTypeFamilyEnum.VectorSet, DataTypeCommandFlagsEnum.ReadOnly, ParseRange)
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a vector set command.
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="command">The parsed command, or null when the name is not a vector set command.</param>
        /// <returns>True when the name is a vector set command.</returns>
        /// <exception cref="CommandException">Wrong arity or invalid arguments, with Redis's text.</exception>
        public static bool TryParse(CommandArguments args, out DataTypeCommand? command)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            command = null;
            if (args.Count == 0) return false;
            DataTypeCommandSpec? spec = FindSpec(args.Text(0));
            if (spec == null) return false;
            if (!spec.AcceptsArgumentCount(args.Count)) throw new CommandException(VectorSetErrors.WrongArity(spec.Name));
            command = spec.Parse(args);
            return true;
        }

        /// <summary>
        /// Parse a vector set command given as text arguments (UTF-8).
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <returns>The parsed command.</returns>
        /// <exception cref="ArgumentException">The name is not a vector set command.</exception>
        public static DataTypeCommand Parse(params string[] args)
        {
            DataTypeCommand? command;
            if (!TryParse(CommandArguments.FromStrings(args), out command) || command == null)
            {
                throw new ArgumentException("Not a vector set command.", nameof(args));
            }
            return command;
        }

        /// <summary>
        /// Find a command's table entry.
        /// </summary>
        /// <param name="name">Command name in any case.</param>
        /// <returns>Entry, or null.</returns>
        public static DataTypeCommandSpec? FindSpec(string name)
        {
            foreach (DataTypeCommandSpec spec in Specs)
            {
                if (String.Equals(spec.Name, name, StringComparison.OrdinalIgnoreCase)) return spec;
            }
            return null;
        }

        /// <summary>
        /// Parse a vector specification as Redis's <c>parseVector</c> does: optional <c>REDUCE dim</c> (only when
        /// <paramref name="allowReduce"/>), then <c>FP32 blob</c> or <c>VALUES n v1 .. vn</c>.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="start">Index of the first argument of the specification.</param>
        /// <param name="allowReduce">Whether <c>REDUCE</c> is accepted (<c>VADD</c>).</param>
        /// <param name="reduce">The <c>REDUCE</c> dimension, or 0.</param>
        /// <param name="consumed">Arguments consumed.</param>
        /// <returns>The vector, or null for an invalid specification.</returns>
        public static float[]? ParseVector(CommandArguments args, int start, bool allowReduce, out int reduce, out int consumed)
        {
            reduce = 0;
            consumed = 0;
            int argc = args.Count;
            uint reduceDim = 0;
            if (allowReduce && argc > start + 2 && args.Is(start, "REDUCE"))
            {
                long rdim;
                if (!CommandArguments.TryParseLong(args.Span(start + 1), out rdim) || rdim <= 0) return null;
                reduceDim = unchecked((uint)rdim);
                start += 2;
                consumed += 2;
            }
            if (start >= argc) return null;

            float[] vector;
            if (args.Is(start, "FP32"))
            {
                if (argc < start + 2) return null;
                ReadOnlySpan<byte> blob = args.Span(start + 1);
                if (blob.Length % 4 != 0 || blob.Length < 4) return null;
                if (blob.Length / 4 > MaxDimension) return null;
                vector = VectorQuantizer.FromFp32(blob);
                consumed += 2;
            }
            else if (args.Is(start, "VALUES"))
            {
                if (argc < start + 2) return null;
                long vdim;
                if (!CommandArguments.TryParseLong(args.Span(start + 1), out vdim) || vdim < 1 || vdim > MaxDimension) return null;
                if (argc < start + 2 + vdim) return null;
                vector = new float[vdim];
                for (int j = 0; j < vdim; j++)
                {
                    double value;
                    if (!RedisDouble.TryParseStrict(args.Span(start + 2 + j), out value)) return null;
                    vector[j] = (float)value;
                }
                consumed += (int)vdim + 2;
            }
            else
            {
                return null;
            }

            if (reduceDim != 0 && reduceDim > (uint)vector.Length) return null;
            reduce = (int)reduceDim;
            return vector;
        }

        #endregion

        #region Private-Methods

        private static IVectorSetEngine Engine(IDataTypeEngine engine)
        {
            IVectorSetEngine? v = engine as IVectorSetEngine;
            if (v == null) throw new NotSupportedException("The engine does not implement vector sets.");
            return v;
        }

        private static DataTypeCommand ParseAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            int reduce;
            int consumed;
            float[]? vector = ParseVector(args, 2, true, out reduce, out consumed);
            if (vector == null) throw new CommandException(VectorSetErrors.InvalidVectorSpecification);
            if (args.Count - 2 - consumed < 1) throw new CommandException(VectorSetErrors.WrongArity(spec.Name));

            VectorAddRequest request = new VectorAddRequest
            {
                Key = args.Key(1),
                Vector = vector,
                ReduceDimension = reduce,
                Element = args.Bytes(2 + consumed)
            };

            int argc = args.Count;
            for (int j = 2 + consumed + 1; j < argc; j++)
            {
                if (args.Is(j, "CAS"))
                {
                    request.Cas = true;
                }
                else if (args.Is(j, "EF") && j + 1 < argc)
                {
                    long ef;
                    if (!CommandArguments.TryParseLong(args.Span(j + 1), out ef) || ef <= 0 || ef > 1000000) throw new CommandException(VectorSetErrors.InvalidEf);
                    request.Ef = (int)ef;
                    j++;
                }
                else if (args.Is(j, "M") && j + 1 < argc)
                {
                    long m;
                    if (!CommandArguments.TryParseLong(args.Span(j + 1), out m) || m < HnswGraph.MinM || m > HnswGraph.MaxM) throw new CommandException(VectorSetErrors.InvalidM);
                    request.M = (int)m;
                    j++;
                }
                else if (args.Is(j, "SETATTR") && j + 1 < argc)
                {
                    request.Attributes = args.Bytes(j + 1);
                    j++;
                }
                else if (args.Is(j, "NOQUANT"))
                {
                    request.Quantization = VectorQuantizationEnum.NoQuant;
                }
                else if (args.Is(j, "BIN"))
                {
                    request.Quantization = VectorQuantizationEnum.Bin;
                }
                else if (args.Is(j, "Q8"))
                {
                    request.Quantization = VectorQuantizationEnum.Q8;
                }
                else
                {
                    throw new CommandException(VectorSetErrors.InvalidOptionAfterElement);
                }
            }

            return new DataTypeCommand<VectorAddRequest, BooleanResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorAddAsync(c, r, t), VectorSetReplies.Boolean);
        }

        private static DataTypeCommand ParseSimilarity(CommandArguments args, DataTypeCommandSpec spec)
        {
            VectorSimilarityRequest request = new VectorSimilarityRequest { Key = args.Key(1) };
            int vectorArgs;
            if (args.Is(2, "ELE"))
            {
                request.Element = args.Bytes(3);
                vectorArgs = 2;
            }
            else
            {
                int reduce;
                int consumed;
                float[]? vector = ParseVector(args, 2, false, out reduce, out consumed);
                if (vector == null)
                {
                    request.VectorSpecificationError = VectorSetErrors.InvalidVectorSpecification;
                    return Similarity(spec, request);
                }
                request.Vector = vector;
                vectorArgs = consumed;
            }

            request.OptionError = ParseSimilarityOptions(args, 2 + vectorArgs, request);
            return Similarity(spec, request);
        }

        private static string? ParseSimilarityOptions(CommandArguments args, int j, VectorSimilarityRequest request)
        {
            int argc = args.Count;
            while (j < argc)
            {
                if (args.Is(j, "WITHSCORES"))
                {
                    request.WithScores = true;
                    j++;
                }
                else if (args.Is(j, "WITHATTRIBS"))
                {
                    request.WithAttributes = true;
                    j++;
                }
                else if (args.Is(j, "TRUTH"))
                {
                    request.Truth = true;
                    j++;
                }
                else if (args.Is(j, "NOTHREAD"))
                {
                    request.NoThread = true;
                    j++;
                }
                else if (args.Is(j, "COUNT") && j + 1 < argc)
                {
                    long count;
                    if (!CommandArguments.TryParseLong(args.Span(j + 1), out count) || count <= 0) return VectorSetErrors.InvalidCount;
                    request.Count = count;
                    j += 2;
                }
                else if (args.Is(j, "EPSILON") && j + 1 < argc)
                {
                    double epsilon;
                    if (!RedisDouble.TryParseStrict(args.Span(j + 1), out epsilon) || !(epsilon > 0)) return VectorSetErrors.InvalidEpsilon;
                    request.Epsilon = epsilon;
                    j += 2;
                }
                else if (args.Is(j, "EF") && j + 1 < argc)
                {
                    long ef;
                    if (!CommandArguments.TryParseLong(args.Span(j + 1), out ef) || ef <= 0 || ef > 1000000) return VectorSetErrors.InvalidEf;
                    request.Ef = ef;
                    j += 2;
                }
                else if (args.Is(j, "FILTER-EF") && j + 1 < argc)
                {
                    long filterEf;
                    if (!CommandArguments.TryParseLong(args.Span(j + 1), out filterEf) || filterEf <= 0) return VectorSetErrors.InvalidFilterEf;
                    request.FilterEf = filterEf;
                    j += 2;
                }
                else if (args.Is(j, "FILTER") && j + 1 < argc)
                {
                    ReadOnlySpan<byte> text = args.Span(j + 1);
                    VectorFilterExpression? filter;
                    int position;
                    if (!VectorFilterExpression.TryCompile(text, out filter, out position) || filter == null)
                    {
                        if (position >= text.Length) position = 0;
                        ReadOnlySpan<byte> rest = text.Slice(position);
                        int nul = rest.IndexOf((byte)0);
                        if (nul >= 0) rest = rest.Slice(0, nul);
                        return VectorSetErrors.FilterSyntax(Encoding.UTF8.GetString(rest));
                    }
                    request.Filter = filter;
                    j += 2;
                }
                else
                {
                    return VectorSetErrors.VsimSyntax;
                }
            }
            return null;
        }

        private static DataTypeCommand Similarity(DataTypeCommandSpec spec, VectorSimilarityRequest request)
        {
            return new DataTypeCommand<VectorSimilarityRequest, VectorSimilarityResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorSimilarityAsync(c, r, t), VectorSetReplies.Similarity);
        }

        private static DataTypeCommand ParseRemove(CommandArguments args, DataTypeCommandSpec spec)
        {
            VectorElementRequest request = new VectorElementRequest { Key = args.Key(1), Element = args.Bytes(2) };
            return new DataTypeCommand<VectorElementRequest, BooleanResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorRemoveAsync(c, r, t), VectorSetReplies.Boolean);
        }

        private static DataTypeCommand ParseDimension(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, CountResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorDimensionAsync(c, r, t), VectorSetReplies.Count);
        }

        private static DataTypeCommand ParseCardinality(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, CountResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorCardinalityAsync(c, r, t), VectorSetReplies.Count);
        }

        private static DataTypeCommand ParseEmbedding(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool raw = false;
            for (int j = 3; j < args.Count; j++)
            {
                if (args.Is(j, "RAW")) raw = true;
                else throw new CommandException(VectorSetErrors.InvalidOption);
            }
            VectorEmbeddingRequest request = new VectorEmbeddingRequest { Key = args.Key(1), Element = args.Bytes(2), Raw = raw };
            return new DataTypeCommand<VectorEmbeddingRequest, VectorEmbeddingResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorEmbeddingAsync(c, r, t), VectorSetReplies.Embedding);
        }

        private static DataTypeCommand ParseLinks(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 4) throw new CommandException(VectorSetErrors.WrongArity(spec.Name));
            bool withScores = false;
            if (args.Count == 4)
            {
                if (!args.Is(3, "WITHSCORES")) throw new CommandException(VectorSetErrors.WrongArity(spec.Name));
                withScores = true;
            }
            VectorLinksRequest request = new VectorLinksRequest { Key = args.Key(1), Element = args.Bytes(2), WithScores = withScores };
            return new DataTypeCommand<VectorLinksRequest, VectorLinksResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorLinksAsync(c, r, t), VectorSetReplies.Links);
        }

        private static DataTypeCommand ParseInfo(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, VectorInfoResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorInfoAsync(c, r, t), VectorSetReplies.Info);
        }

        private static DataTypeCommand ParseSetAttribute(CommandArguments args, DataTypeCommandSpec spec)
        {
            VectorSetAttributeRequest request = new VectorSetAttributeRequest { Key = args.Key(1), Element = args.Bytes(2), Attributes = args.Bytes(3) };
            return new DataTypeCommand<VectorSetAttributeRequest, BooleanResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorSetAttributeAsync(c, r, t), VectorSetReplies.Boolean);
        }

        private static DataTypeCommand ParseGetAttribute(CommandArguments args, DataTypeCommandSpec spec)
        {
            VectorElementRequest request = new VectorElementRequest { Key = args.Key(1), Element = args.Bytes(2) };
            return new DataTypeCommand<VectorElementRequest, VectorAttributeResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorGetAttributeAsync(c, r, t), VectorSetReplies.Attribute);
        }

        private static DataTypeCommand ParseRandomMember(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 3) throw new CommandException(VectorSetErrors.WrongArity(spec.Name));
            VectorRandomMemberRequest request = new VectorRandomMemberRequest { Key = args.Key(1) };
            if (args.Count == 3)
            {
                long count;
                if (!CommandArguments.TryParseLong(args.Span(2), out count)) throw new CommandException(VectorSetErrors.CountNotInteger);
                if (count == 0) return DataTypeCommandParser.Constant(spec, CommandReply.EmptyArray);
                if (count == Int64.MinValue) throw new CommandException(VectorSetErrors.CountOutOfRange);
                request.Count = count;
            }
            return new DataTypeCommand<VectorRandomMemberRequest, VectorElementsResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorRandomMemberAsync(c, r, t), VectorSetReplies.RandomMember);
        }

        private static DataTypeCommand ParseIsMember(CommandArguments args, DataTypeCommandSpec spec)
        {
            VectorElementRequest request = new VectorElementRequest { Key = args.Key(1), Element = args.Bytes(2) };
            return new DataTypeCommand<VectorElementRequest, BooleanResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorIsMemberAsync(c, r, t), VectorSetReplies.Boolean);
        }

        private static DataTypeCommand ParseRange(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 5) throw new CommandException(VectorSetErrors.WrongArity(spec.Name));
            VectorRangeRequest request = new VectorRangeRequest { Key = args.Key(1) };
            if (args.Count == 5)
            {
                long count;
                if (!CommandArguments.TryParseLong(args.Span(4), out count)) throw new CommandException(VectorSetErrors.InvalidCountValue);
                request.Count = count;
            }

            bool startMin;
            bool startMax;
            bool startIncl;
            byte[]? start;
            if (!ParseRangeOp(args.Span(2), out startMin, out startMax, out startIncl, out start)) throw new CommandException(VectorSetErrors.InvalidStartRange);
            bool endMin;
            bool endMax;
            bool endIncl;
            byte[]? end;
            if (!ParseRangeOp(args.Span(3), out endMin, out endMax, out endIncl, out end)) throw new CommandException(VectorSetErrors.InvalidEndRange);
            if (startMax || endMin) throw new CommandException(VectorSetErrors.RangeMinMaxPlacement);

            request.Start = startMin ? null : start;
            request.StartInclusive = startMin || startIncl;
            request.End = endMax ? null : end;
            request.EndInclusive = endMax || endIncl;
            return new DataTypeCommand<VectorRangeRequest, VectorElementsResult>(spec, request,
                (e, c, r, t) => Engine(e).VectorRangeAsync(c, r, t), VectorSetReplies.Elements);
        }

        private static bool ParseRangeOp(ReadOnlySpan<byte> s, out bool min, out bool max, out bool inclusive, out byte[]? element)
        {
            min = false;
            max = false;
            inclusive = false;
            element = null;
            if (s.Length == 0) return false;
            if (s.Length == 1 && s[0] == '-')
            {
                min = true;
                return true;
            }
            if (s.Length == 1 && s[0] == '+')
            {
                max = true;
                return true;
            }
            if (s[0] == '[') inclusive = true;
            else if (s[0] == '(') inclusive = false;
            else return false;
            if (s.Length < 2) return false;
            element = s.Slice(1).ToArray();
            return true;
        }

        #endregion
    }
}

namespace PepperX.Core.DataTypes.HyperLogLogs
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;

    /// <summary>
    /// Parses the HyperLogLog commands (<c>PFADD</c>, <c>PFCOUNT</c>, <c>PFMERGE</c>) into requests, with Redis's
    /// arity and argument errors. Arity is checked by <see cref="DataTypeCommandParser"/> before these run.
    /// </summary>
    public static class HyperLogLogCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("PFADD", -2, DataTypeFamilyEnum.HyperLogLog, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.Fast, ParseAdd),
            new DataTypeCommandSpec("PFCOUNT", -2, DataTypeFamilyEnum.HyperLogLog, DataTypeCommandFlagsEnum.ReadOnly, ParseCount),
            new DataTypeCommandSpec("PFMERGE", -2, DataTypeFamilyEnum.HyperLogLog, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseMerge)
        };

        #endregion

        #region Private-Methods

        private static DataTypeCommand ParseAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            HyperLogLogAddRequest request = new HyperLogLogAddRequest
            {
                Key = args.Key(1),
                Elements = args.BytesList(2, args.Count - 2)
            };
            return new DataTypeCommand<HyperLogLogAddRequest, BooleanResult>(spec, request,
                (e, c, r, t) => e.HyperLogLogAddAsync(c, r, t), HyperLogLogReplies.Add);
        }

        private static DataTypeCommand ParseCount(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeysRequest request = new KeysRequest { Keys = args.Keys(1, args.Count - 1) };
            return new DataTypeCommand<KeysRequest, CountResult>(spec, request,
                (e, c, r, t) => e.HyperLogLogCountAsync(c, r, t), HyperLogLogReplies.Count);
        }

        private static DataTypeCommand ParseMerge(CommandArguments args, DataTypeCommandSpec spec)
        {
            HyperLogLogMergeRequest request = new HyperLogLogMergeRequest
            {
                Destination = args.Key(1),
                Sources = args.Keys(2, args.Count - 2)
            };
            return new DataTypeCommand<HyperLogLogMergeRequest, OkResult>(spec, request,
                (e, c, r, t) => e.HyperLogLogMergeAsync(c, r, t), HyperLogLogReplies.Merge);
        }

        #endregion
    }
}

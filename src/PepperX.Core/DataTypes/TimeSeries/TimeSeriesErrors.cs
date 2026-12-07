namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// Error texts of the RedisTimeSeries commands, exactly as Redis 8.12.1 sends them. Most carry the
    /// <c>ERR</c> prefix the module adds (<c>RTS_ReplyGeneralError</c>); the few the module sends with
    /// <c>RedisModule_ReplyWithError</c> have none, as Redis replies them.
    /// </summary>
    public static class TimeSeriesErrors
    {
        /// <summary>
        /// <c>ERR TSDB: the key does not exist</c>
        /// </summary>
        public const string KeyDoesNotExist = "ERR TSDB: the key does not exist";
        /// <summary>
        /// <c>WRONGTYPE Operation against a key holding the wrong kind of value</c>
        /// </summary>
        public const string WrongType = "WRONGTYPE Operation against a key holding the wrong kind of value";

        /// <summary>
        /// <c>ERR WRONGTYPE Operation against a key holding the wrong kind of value</c> (the module prefixes <c>ERR</c>
        /// when it opens a key of another type).
        /// </summary>
        public const string ErrWrongType = "ERR WRONGTYPE Operation against a key holding the wrong kind of value";
        /// <summary>
        /// <c>ERR TSDB: the key is not a TSDB key</c>
        /// </summary>
        public const string NotTsdbKey = "ERR TSDB: the key is not a TSDB key";
        /// <summary>
        /// <c>ERR TSDB: key already exists</c>
        /// </summary>
        public const string KeyExists = "ERR TSDB: key already exists";
        /// <summary>
        /// <c>ERR TSDB: invalid value</c>
        /// </summary>
        public const string InvalidValue = "ERR TSDB: invalid value";
        /// <summary>
        /// <c>ERR TSDB: invalid timestamp</c>
        /// </summary>
        public const string InvalidTimestamp = "ERR TSDB: invalid timestamp";
        /// <summary>
        /// <c>ERR TSDB: invalid timestamp, must be a nonnegative integer</c>
        /// </summary>
        public const string NegativeTimestamp = "ERR TSDB: invalid timestamp, must be a nonnegative integer";
        /// <summary>
        /// <c>ERR TSDB: Timestamp is older than retention</c>
        /// </summary>
        public const string OlderThanRetention = "ERR TSDB: Timestamp is older than retention";
        /// <summary>
        /// <c>ERR TSDB: Error at upsert, update is not supported when DUPLICATE_POLICY is set to BLOCK mode, or either current or new value is NaN and DUPLICATE_POLICY is MAX/MIN/SUM</c>
        /// </summary>
        public const string UpsertRejected = "ERR TSDB: Error at upsert, update is not supported when DUPLICATE_POLICY is set to BLOCK mode, or either current or new value is NaN and DUPLICATE_POLICY is MAX/MIN/SUM";
        /// <summary>
        /// <c>ERR TSDB: Couldn't parse LABELS</c>
        /// </summary>
        public const string ParseLabels = "ERR TSDB: Couldn't parse LABELS";
        /// <summary>
        /// <c>ERR TSDB: Couldn't parse RETENTION</c>
        /// </summary>
        public const string ParseRetention = "ERR TSDB: Couldn't parse RETENTION";
        /// <summary>
        /// <c>TSDB: Couldn't parse RETENTION</c>
        /// </summary>
        public const string NegativeRetention = "TSDB: Couldn't parse RETENTION";
        /// <summary>
        /// <c>ERR TSDB: Couldn't parse CHUNK_SIZE</c>
        /// </summary>
        public const string ParseChunkSize = "ERR TSDB: Couldn't parse CHUNK_SIZE";
        /// <summary>
        /// <c>ERR TSDB: CHUNK_SIZE value must be a multiple of 8 in the range [48 .. 1048576]</c>
        /// </summary>
        public const string ChunkSizeRange = "ERR TSDB: CHUNK_SIZE value must be a multiple of 8 in the range [48 .. 1048576]";
        /// <summary>
        /// <c>ERR TSDB: unknown ENCODING parameter</c>
        /// </summary>
        public const string UnknownEncoding = "ERR TSDB: unknown ENCODING parameter";
        /// <summary>
        /// <c>ERR TSDB: Couldn't parse DUPLICATE_POLICY</c>
        /// </summary>
        public const string ParseDuplicatePolicy = "ERR TSDB: Couldn't parse DUPLICATE_POLICY";
        /// <summary>
        /// <c>ERR TSDB: Unknown DUPLICATE_POLICY</c>
        /// </summary>
        public const string UnknownDuplicatePolicy = "ERR TSDB: Unknown DUPLICATE_POLICY";
        /// <summary>
        /// <c>ERR TSDB: Couldn't parse IGNORE</c>
        /// </summary>
        public const string ParseIgnore = "ERR TSDB: Couldn't parse IGNORE";
        /// <summary>
        /// <c>ERR TSDB: IGNORE arguments cannot be negative</c>
        /// </summary>
        public const string NegativeIgnore = "ERR TSDB: IGNORE arguments cannot be negative";
        /// <summary>
        /// <c>ERR TSDB: invalid increase/decrease value</c>
        /// </summary>
        public const string InvalidIncrement = "ERR TSDB: invalid increase/decrease value";
        /// <summary>
        /// <c>TSDB: timestamp must be equal to or higher than the maximum existing timestamp</c>
        /// </summary>
        public const string IncrementTimestampTooOld = "TSDB: timestamp must be equal to or higher than the maximum existing timestamp";
        /// <summary>
        /// <c>ERR TSDB: cannot increment/decrement NaN value</c>
        /// </summary>
        public const string IncrementNaN = "ERR TSDB: cannot increment/decrement NaN value";
        /// <summary>
        /// <c>ERR TSDB: wrong 3rd argument</c>
        /// </summary>
        public const string WrongThirdArgument = "ERR TSDB: wrong 3rd argument";
        /// <summary>
        /// <c>ERR TSDB: wrong fromTimestamp</c>
        /// </summary>
        public const string WrongFromTimestamp = "ERR TSDB: wrong fromTimestamp";
        /// <summary>
        /// <c>ERR TSDB: wrong toTimestamp</c>
        /// </summary>
        public const string WrongToTimestamp = "ERR TSDB: wrong toTimestamp";
        /// <summary>
        /// <c>ERR TSDB: COUNT argument is missing</c>
        /// </summary>
        public const string CountMissing = "ERR TSDB: COUNT argument is missing";
        /// <summary>
        /// <c>ERR TSDB: Couldn't parse COUNT</c>
        /// </summary>
        public const string ParseCount = "ERR TSDB: Couldn't parse COUNT";
        /// <summary>
        /// <c>ERR TSDB: Invalid COUNT value</c>
        /// </summary>
        public const string InvalidCount = "ERR TSDB: Invalid COUNT value";
        /// <summary>
        /// <c>ERR TSDB: Couldn't parse AGGREGATION</c>
        /// </summary>
        public const string ParseAggregation = "ERR TSDB: Couldn't parse AGGREGATION";
        /// <summary>
        /// <c>ERR TSDB: Empty aggregation type in list</c>
        /// </summary>
        public const string EmptyAggregationType = "ERR TSDB: Empty aggregation type in list";
        /// <summary>
        /// <c>ERR TSDB: Too many aggregation types</c>
        /// </summary>
        public const string TooManyAggregationTypes = "ERR TSDB: Too many aggregation types";
        /// <summary>
        /// <c>ERR TSDB: Unknown aggregation type</c>
        /// </summary>
        public const string UnknownAggregationType = "ERR TSDB: Unknown aggregation type";
        /// <summary>
        /// <c>ERR TSDB: bucketDuration must be greater than zero</c>
        /// </summary>
        public const string BucketDurationPositive = "ERR TSDB: bucketDuration must be greater than zero";
        /// <summary>
        /// <c>ERR TSDB: EMPTY flag should be the 3rd or 5th flag after AGGREGATION flag</c>
        /// </summary>
        public const string EmptyPosition = "ERR TSDB: EMPTY flag should be the 3rd or 5th flag after AGGREGATION flag";
        /// <summary>
        /// <c>ERR TSDB: BUCKETTIMESTAMP flag should be the 3rd or 4th flag after AGGREGATION flag</c>
        /// </summary>
        public const string BucketTimestampPosition = "ERR TSDB: BUCKETTIMESTAMP flag should be the 3rd or 4th flag after AGGREGATION flag";
        /// <summary>
        /// <c>ERR TSDB: unknown BUCKETTIMESTAMP parameter</c>
        /// </summary>
        public const string UnknownBucketTimestamp = "ERR TSDB: unknown BUCKETTIMESTAMP parameter";
        /// <summary>
        /// <c>ERR TSDB: unknown ALIGN parameter</c>
        /// </summary>
        public const string UnknownAlign = "ERR TSDB: unknown ALIGN parameter";
        /// <summary>
        /// <c>ERR TSDB: ALIGN parameter can only be used with AGGREGATION</c>
        /// </summary>
        public const string AlignWithoutAggregation = "ERR TSDB: ALIGN parameter can only be used with AGGREGATION";
        /// <summary>
        /// <c>ERR TSDB: start alignment can only be used with explicit start timestamp</c>
        /// </summary>
        public const string StartAlignmentNeedsStart = "ERR TSDB: start alignment can only be used with explicit start timestamp";
        /// <summary>
        /// <c>ERR TSDB: end alignment can only be used with explicit end timestamp</c>
        /// </summary>
        public const string EndAlignmentNeedsEnd = "ERR TSDB: end alignment can only be used with explicit end timestamp";
        /// <summary>
        /// <c>ERR TSDB: FILTER_BY_VALUE one or more arguments are missing</c>
        /// </summary>
        public const string FilterByValueMissing = "ERR TSDB: FILTER_BY_VALUE one or more arguments are missing";
        /// <summary>
        /// <c>ERR TSDB: Couldn't parse MIN</c>
        /// </summary>
        public const string ParseMin = "ERR TSDB: Couldn't parse MIN";
        /// <summary>
        /// <c>ERR TSDB: Couldn't parse MAX</c>
        /// </summary>
        public const string ParseMax = "ERR TSDB: Couldn't parse MAX";
        /// <summary>
        /// <c>ERR TSDB: FILTER_BY_TS one or more arguments are missing</c>
        /// </summary>
        public const string FilterByTimestampMissing = "ERR TSDB: FILTER_BY_TS one or more arguments are missing";
        /// <summary>
        /// <c>ERR TSDB: Couldn't parse alignTimestamp</c>
        /// </summary>
        public const string ParseAlignTimestamp = "ERR TSDB: Couldn't parse alignTimestamp";
        /// <summary>
        /// <c>ERR TSDB: CREATERULE requires exactly one aggregation type</c>
        /// </summary>
        public const string CreateRuleOneAggregation = "ERR TSDB: CREATERULE requires exactly one aggregation type";
        /// <summary>
        /// <c>ERR TSDB: the source key and destination key should be different</c>
        /// </summary>
        public const string SameSourceAndDestination = "ERR TSDB: the source key and destination key should be different";
        /// <summary>
        /// <c>ERR TSDB: the source key already has a source rule</c>
        /// </summary>
        public const string SourceHasSourceRule = "ERR TSDB: the source key already has a source rule";
        /// <summary>
        /// <c>ERR TSDB: the destination key already has a dst rule</c>
        /// </summary>
        public const string DestinationHasDestinationRule = "ERR TSDB: the destination key already has a dst rule";
        /// <summary>
        /// <c>ERR TSDB: the destination key already has a src rule</c>
        /// </summary>
        public const string DestinationHasSourceRule = "ERR TSDB: the destination key already has a src rule";
        /// <summary>
        /// <c>ERR TSDB: compaction rule does not exist</c>
        /// </summary>
        public const string RuleDoesNotExist = "ERR TSDB: compaction rule does not exist";
        /// <summary>
        /// <c>ERR TSDB: missing FILTER argument</c>
        /// </summary>
        public const string MissingFilter = "ERR TSDB: missing FILTER argument";
        /// <summary>
        /// <c>ERR TSDB: cannot accept WITHLABELS and SELECT_LABELS together</c>
        /// </summary>
        public const string WithLabelsAndSelectedLabels = "ERR TSDB: cannot accept WITHLABELS and SELECT_LABELS together";
        /// <summary>
        /// <c>ERR TSDB: reached max size for SELECT_LABELS</c>
        /// </summary>
        public const string SelectedLabelsTooMany = "ERR TSDB: reached max size for SELECT_LABELS";
        /// <summary>
        /// <c>ERR TSDB: SELECT_LABELS should have at least 1 parameter</c>
        /// </summary>
        public const string SelectedLabelsEmpty = "ERR TSDB: SELECT_LABELS should have at least 1 parameter";
        /// <summary>
        /// <c>ERR TSDB: GROUPBY should always come after filter</c>
        /// </summary>
        public const string GroupByBeforeFilter = "ERR TSDB: GROUPBY should always come after filter";
        /// <summary>
        /// <c>ERR TSDB: missing labels for filter argument</c>
        /// </summary>
        public const string MissingFilterLabels = "ERR TSDB: missing labels for filter argument";
        /// <summary>
        /// <c>ERR TSDB: failed parsing labels</c>
        /// </summary>
        public const string FailedParsingLabels = "ERR TSDB: failed parsing labels";
        /// <summary>
        /// <c>ERR TSDB: please provide at least one matcher</c>
        /// </summary>
        public const string NoMatcher = "ERR TSDB: please provide at least one matcher";
        /// <summary>
        /// <c>ERR TSDB: EXCLUDEEMPTY is not allowed with GROUPBY</c>
        /// </summary>
        public const string ExcludeEmptyWithGroupBy = "ERR TSDB: EXCLUDEEMPTY is not allowed with GROUPBY";
        /// <summary>
        /// <c>ERR TSDB: GROUPBY is not allowed when multiple aggregators are specified</c>
        /// </summary>
        public const string GroupByMultipleAggregators = "ERR TSDB: GROUPBY is not allowed when multiple aggregators are specified";
        /// <summary>
        /// <c>ERR TSDB: Invalid reducer type</c>
        /// </summary>
        public const string InvalidReducer = "ERR TSDB: Invalid reducer type";
        /// <summary>
        /// <c>ERR TSDB: unknown subtype, must be one of LABELS|VALUES</c>
        /// </summary>
        public const string QueryLabelsSubtype = "ERR TSDB: unknown subtype, must be one of LABELS|VALUES";
        /// <summary>
        /// <c>ERR TSDB: unknown argument, expected FILTER</c>
        /// </summary>
        public const string QueryLabelsExpectedFilter = "ERR TSDB: unknown argument, expected FILTER";
        /// <summary>
        /// <c>ERR TSDB: FILTER given with no filter expressions</c>
        /// </summary>
        public const string QueryLabelsEmptyFilter = "ERR TSDB: FILTER given with no filter expressions";
        /// <summary>
        /// <c>ERR TSDB: numkeys must be a positive integer</c>
        /// </summary>
        public const string NumKeysPositive = "ERR TSDB: numkeys must be a positive integer";
        /// <summary>
        /// <c>ERR TSDB: the number of AGGREGATION arguments must be equal to numkeys</c>
        /// </summary>
        public const string NRangeAggregationCount = "ERR TSDB: the number of AGGREGATION arguments must be equal to numkeys";
        /// <summary>
        /// <c>TSDB: BLOCK milliseconds must be a non-negative integer</c>
        /// </summary>
        public const string ReadBlockMilliseconds = "TSDB: BLOCK milliseconds must be a non-negative integer";
        /// <summary>
        /// <c>TSDB: BLOCK min_count must be a positive integer</c>
        /// </summary>
        public const string ReadBlockMinCount = "TSDB: BLOCK min_count must be a positive integer";
        /// <summary>
        /// <c>TSDB: MAX_COUNT must be a positive integer</c>
        /// </summary>
        public const string ReadMaxCount = "TSDB: MAX_COUNT must be a positive integer";
        /// <summary>
        /// <c>TSDB: BLOCK min_count must be &lt;= MAX_COUNT</c>
        /// </summary>
        public const string ReadMinCountAboveMaxCount = "TSDB: BLOCK min_count must be <= MAX_COUNT";
        /// <summary>
        /// <c>TSDB: invalid timestamp</c>
        /// </summary>
        public const string ReadInvalidTimestamp = "TSDB: invalid timestamp";
        /// <summary>
        /// <c>TSDB: blocking TS.READ (with BLOCK) is not allowed inside MULTI, EVAL, or a deny-blocking context</c>
        /// </summary>
        public const string ReadBlockingNotAllowed = "TSDB: blocking TS.READ (with BLOCK) is not allowed inside MULTI, EVAL, or a deny-blocking context";
        /// <summary>
        /// <c>ERR TSDB: When a series has compactions, deleting samples or compaction buckets beyond the series retention period is not possible</c>
        /// </summary>
        public const string DeleteBeyondRetention = "ERR TSDB: When a series has compactions, deleting samples or compaction buckets beyond the series retention period is not possible";

        /// <summary>
        /// The module's own arity error (<c>RedisModule_WrongArity</c>), which names the command as the client typed it.
        /// </summary>
        /// <param name="typedName">Command name as typed.</param>
        /// <returns>Message.</returns>
        public static string WrongArity(string typedName)
        {
            return "ERR wrong number of arguments for '" + typedName + "' command";
        }
    }
}

namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Reference implementations of the <c>CF.*</c> commands over <see cref="CuckooFilter"/>, ported from
    /// RedisBloom 8.12's <c>rebloom.c</c>. See <see cref="SketchKeyState"/> for how engines apply the outcome.
    /// </summary>
    public static class CuckooOperations
    {
        #region Public-Methods

        /// <summary>
        /// <c>CF.RESERVE</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>OK.</returns>
        public static OkResult Reserve(SketchKeyState state, CuckooReserveRequest request, ProbabilisticSettings settings)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (!state.IsMissing) throw new CommandException(Get(state) != null ? BloomOperations.ItemExists : RedisErrors.WrongType);
            state.Create(CreateFilter(request.Capacity, request.BucketSize, request.MaxIterations, request.Expansion, settings));
            return new OkResult();
        }

        /// <summary>
        /// <c>CF.ADD</c>, <c>CF.ADDNX</c>, <c>CF.INSERT</c>, <c>CF.INSERTNX</c>: per item 1 inserted, 0 possibly
        /// present (NX), or -1 no space (multi forms); the single forms raise <c>Filter is full</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>Items.</returns>
        public static SketchItemsResult Insert(SketchKeyState state, CuckooInsertRequest request, ProbabilisticSettings settings)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            CuckooFilter? cf = Get(state);
            if (cf == null)
            {
                if (!state.IsMissing) throw new CommandException(RedisErrors.WrongType);
                if (request.NoCreate) throw new CommandException(BloomOperations.NotFound);
                cf = CreateFilter(request.Capacity, settings.CuckooBucketSize, settings.CuckooMaxIterations, settings.CuckooExpansion, settings);
                state.Create(cf);
            }

            if (cf.NumFilters >= settings.CuckooMaxExpansions) throw new CommandException("Maximum expansions reached");

            state.Written = true;
            SketchItemsResult result = new SketchItemsResult();
            foreach (byte[] item in request.Items)
            {
                ulong hash = CuckooFilter.Hash(item);
                CuckooInsertStatusEnum status = request.NotExisting ? cf.InsertUnique(hash) : cf.Insert(hash);
                switch (status)
                {
                    case CuckooInsertStatusEnum.Inserted:
                        state.StateChanged = true;
                        Value(result, 1);
                        break;
                    case CuckooInsertStatusEnum.Exists:
                        Value(result, 0);
                        break;
                    default:
                        state.StateChanged = true;
                        if (!request.Multi)
                        {
                            throw new CommandException(status == CuckooInsertStatusEnum.NoSpace ? "Filter is full" : "ERR Insufficient memory");
                        }
                        Value(result, -1);
                        break;
                }
            }
            return result;
        }

        /// <summary>
        /// <c>CF.EXISTS</c>, <c>CF.MEXISTS</c> (1 or 0) and <c>CF.COUNT</c> (matches); a missing key or one of
        /// another type answers 0.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="count">True for <c>CF.COUNT</c>.</param>
        /// <returns>Items.</returns>
        public static SketchItemsResult Check(SketchKeyState state, SketchItemsRequest request, bool count)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            CuckooFilter? cf = Get(state);
            SketchItemsResult result = new SketchItemsResult();
            foreach (byte[] item in request.Items)
            {
                if (cf == null)
                {
                    Value(result, 0);
                    continue;
                }
                ulong hash = CuckooFilter.Hash(item);
                Value(result, count ? (long)cf.Count(hash) : (cf.Check(hash) ? 1 : 0));
            }
            return result;
        }

        /// <summary>
        /// <c>CF.DEL</c>: 1 when a copy was removed.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request (one item).</param>
        /// <returns>Items (one).</returns>
        public static SketchItemsResult Delete(SketchKeyState state, SketchItemsRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            CuckooFilter? cf = Get(state);
            if (cf == null) throw new CommandException("Not found");
            state.Written = true;
            bool removed = cf.Delete(CuckooFilter.Hash(request.Items[0]));
            if (removed) state.StateChanged = true;
            SketchItemsResult result = new SketchItemsResult();
            Value(result, removed ? 1 : 0);
            return result;
        }

        /// <summary>
        /// <c>CF.COMPACT</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>OK.</returns>
        public static OkResult Compact(SketchKeyState state, KeyRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            CuckooFilter? cf = Get(state);
            if (cf == null) throw new CommandException("Cuckoo filter was not found");
            cf.Compact(true);
            state.MarkWritten();
            return new OkResult();
        }

        /// <summary>
        /// <c>CF.INFO</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Fields.</returns>
        public static SketchInfoResult Info(SketchKeyState state, KeyRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            CuckooFilter cf = Require(state);
            return new SketchInfoResult
            {
                Fields = new List<SketchInfoField>
                {
                    SketchInfoField.Int("Size", cf.AllocatedBytes),
                    SketchInfoField.Int("Number of buckets", (long)cf.NumBuckets),
                    SketchInfoField.Int("Number of filters", cf.NumFilters),
                    SketchInfoField.Int("Number of items inserted", (long)cf.NumItems),
                    SketchInfoField.Int("Number of items deleted", (long)cf.NumDeletes),
                    SketchInfoField.Int("Bucket size", cf.BucketSize),
                    SketchInfoField.Int("Expansion rate", cf.Expansion),
                    SketchInfoField.Int("Max iterations", cf.MaxIterations)
                }
            };
        }

        /// <summary>
        /// <c>CF.DEBUG</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>One line.</returns>
        public static SketchTextResult Debug(SketchKeyState state, KeyRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            CuckooFilter cf = Require(state);
            SketchTextResult result = new SketchTextResult();
            result.Lines.Add(String.Format(CultureInfo.InvariantCulture, "bktsize:{0} buckets:{1} items:{2} deletes:{3} filters:{4} max_iterations:{5} expansion:{6}",
                cf.BucketSize, cf.NumBuckets, cf.NumItems, cf.NumDeletes, cf.NumFilters, cf.MaxIterations, cf.Expansion));
            return result;
        }

        /// <summary>
        /// <c>CF.SCANDUMP</c> (the position was checked by the parser).
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Step.</returns>
        public static SketchDumpResult ScanDump(SketchKeyState state, SketchScanDumpRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            CuckooFilter cf = Require(state);
            long next;
            byte[]? data = ChunkDumpCodec.CuckooScanDump(cf, request.Iterator, out next);
            return new SketchDumpResult { Iterator = next, Data = data };
        }

        /// <summary>
        /// <c>CF.LOADCHUNK</c>: position 1 on an empty key creates the filter from the header.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>OK.</returns>
        public static OkResult LoadChunk(SketchKeyState state, SketchLoadChunkRequest request, ProbabilisticSettings settings)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (request.Iterator == 1)
            {
                if (!state.IsMissing) throw new CommandException(Get(state) != null ? BloomOperations.ItemExists : RedisErrors.WrongType);
                if (request.Data.Length != ChunkDumpCodec.CuckooHeaderBytes) throw new CommandException("Invalid header");
                CuckooFilter? created = ChunkDumpCodec.DecodeCuckooHeader(request.Data, settings);
                if (created == null) throw new CommandException("Couldn't create filter!");
                state.Create(created);
                return new OkResult();
            }
            CuckooFilter cf = Require(state);
            if (!ChunkDumpCodec.CuckooLoadChunk(cf, request.Iterator, request.Data)) throw new CommandException("Couldn't load chunk!");
            state.MarkWritten();
            return new OkResult();
        }

        #endregion

        #region Private-Methods

        private static CuckooFilter? Get(SketchKeyState state)
        {
            return state.Sketch as CuckooFilter;
        }

        private static CuckooFilter Require(SketchKeyState state)
        {
            if (state.IsMissing) throw new CommandException(BloomOperations.NotFound);
            CuckooFilter? cf = Get(state);
            if (cf == null) throw new CommandException(RedisErrors.WrongType);
            return cf;
        }

        private static CuckooFilter CreateFilter(long capacity, long bucketSize, long maxIterations, long expansion, ProbabilisticSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (capacity < bucketSize * 2) throw new CommandException("ERR Could not create filter");
            CuckooFilter? cf = CuckooFilter.Create((ulong)capacity, (ushort)bucketSize, (ushort)maxIterations, (ushort)expansion, settings.MaxSketchBytes);
            if (cf == null) throw new CommandException("ERR Insufficient memory to create filter");
            return cf;
        }

        private static void Value(SketchItemsResult result, long value)
        {
            result.Values.Add(value);
            result.Errors.Add(null);
        }

        #endregion
    }
}

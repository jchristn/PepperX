namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Reference implementations of the <c>BF.*</c> commands over <see cref="ScalingBloomFilter"/>, ported from
    /// RedisBloom 8.12's <c>rebloom.c</c> (checks, error texts, and their order). Both engines call these with a
    /// <see cref="SketchKeyState"/> for the key and apply the outcome; errors are thrown as
    /// <see cref="CommandException"/>.
    /// </summary>
    public static class BloomOperations
    {
        #region Public-Members

        /// <summary><c>ERR not found</c>.</summary>
        public static string NotFound => "ERR not found";

        /// <summary><c>ERR item exists</c>.</summary>
        public static string ItemExists => "ERR item exists";

        #endregion

        #region Public-Methods

        /// <summary>
        /// <c>BF.RESERVE</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>OK.</returns>
        public static OkResult Reserve(SketchKeyState state, BloomReserveRequest request, ProbabilisticSettings settings)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (!state.IsMissing) throw new CommandException(Get(state) != null ? ItemExists : RedisErrors.WrongType);
            state.Create(CreateFilter(request.Capacity, request.ErrorRate, request.Expansion, request.NonScaling, settings));
            return new OkResult();
        }

        /// <summary>
        /// <c>BF.ADD</c>, <c>BF.MADD</c>, <c>BF.INSERT</c>: per item 1 when added, 0 when possibly present, or an
        /// error item; the loop stops after a non-scaling filter reports full.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>Items.</returns>
        public static SketchItemsResult Insert(SketchKeyState state, BloomInsertRequest request, ProbabilisticSettings settings)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            ScalingBloomFilter? sb = Get(state);
            if (sb == null)
            {
                if (!state.IsMissing) throw new CommandException(RedisErrors.WrongType);
                if (request.NoCreate) throw new CommandException(NotFound);
                sb = CreateFilter(request.Capacity, request.ErrorRate, request.Expansion, request.NonScaling, settings);
                state.Create(sb);
            }

            state.Written = true;
            SketchItemsResult result = new SketchItemsResult();
            int rv = 0;
            for (int i = 0; i < request.Items.Count && rv != -2; i++)
            {
                rv = sb.Add(request.Items[i]);
                if (rv == -2)
                {
                    Error(result, "ERR non scaling filter is full");
                }
                else if (rv == -1)
                {
                    Error(result, "ERR problem inserting into filter");
                    state.StateChanged = true;
                }
                else
                {
                    Value(result, rv != 0 ? 1 : 0);
                    if (rv != 0) state.StateChanged = true;
                }
            }
            return result;
        }

        /// <summary>
        /// <c>BF.EXISTS</c>, <c>BF.MEXISTS</c>: 1 when possibly present; a missing key or one of another type
        /// answers 0 for every item, as in Redis.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Items.</returns>
        public static SketchItemsResult Exists(SketchKeyState state, SketchItemsRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            ScalingBloomFilter? sb = Get(state);
            SketchItemsResult result = new SketchItemsResult();
            foreach (byte[] item in request.Items) Value(result, sb != null && sb.Check(item) ? 1 : 0);
            return result;
        }

        /// <summary>
        /// <c>BF.CARD</c>: items added, 0 for a missing key.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Count.</returns>
        public static CountResult Card(SketchKeyState state, KeyRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (state.IsMissing) return new CountResult { Count = 0 };
            return new CountResult { Count = (long)Require(state).Size };
        }

        /// <summary>
        /// <c>BF.INFO</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Fields.</returns>
        public static SketchInfoResult Info(SketchKeyState state, BloomInfoRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            ScalingBloomFilter sb = Require(state);
            List<SketchInfoField> all = new List<SketchInfoField>
            {
                SketchInfoField.Int("Capacity", (long)sb.Capacity),
                SketchInfoField.Int("Size", sb.AllocatedBytes),
                SketchInfoField.Int("Number of filters", sb.Links.Count),
                SketchInfoField.Int("Number of items inserted", (long)sb.Size),
                sb.NonScaling ? SketchInfoField.Null("Expansion rate") : SketchInfoField.Int("Expansion rate", sb.Growth)
            };
            if (request.Field == null) return new SketchInfoResult { Fields = all };

            string[] names = new string[] { "capacity", "size", "filters", "items", "expansion" };
            for (int i = 0; i < names.Length; i++)
            {
                if (String.Equals(request.Field, names[i], StringComparison.OrdinalIgnoreCase))
                {
                    return new SketchInfoResult { Fields = new List<SketchInfoField> { all[i] }, SingleField = true };
                }
            }
            throw new CommandException("Invalid information value");
        }

        /// <summary>
        /// <c>BF.DEBUG</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Lines.</returns>
        public static SketchTextResult Debug(SketchKeyState state, KeyRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            ScalingBloomFilter sb = Require(state);
            SketchTextResult result = new SketchTextResult();
            result.Lines.Add("size:" + sb.Size.ToString(CultureInfo.InvariantCulture));
            uint width = (sb.Options & BloomOptionsEnum.Force64) != 0 ? 64U : 32U;
            foreach (BloomFilter l in sb.Links)
            {
                ulong bits = l.Bits != 0 ? l.Bits : (l.N2 < 64 ? 1UL << l.N2 : 0UL);
                result.Lines.Add(String.Format(CultureInfo.InvariantCulture, "bytes:{0} bits:{1} hashes:{2} hashwidth:{3} capacity:{4} size:{5} ratio:{6}",
                    l.Bytes, bits, l.Hashes, width, l.Entries, l.Size, CFormat.G(l.Error)));
            }
            return result;
        }

        /// <summary>
        /// <c>BF.SCANDUMP</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Step.</returns>
        public static SketchDumpResult ScanDump(SketchKeyState state, SketchScanDumpRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            ScalingBloomFilter sb = Require(state);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            long next;
            byte[] data = ChunkDumpCodec.BloomScanDump(sb, request.Iterator, out next);
            return new SketchDumpResult { Iterator = next, Data = data };
        }

        /// <summary>
        /// <c>BF.LOADCHUNK</c>: iterator 1 on an empty key creates the filter from the header; later chunks fill
        /// the bit arrays.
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
            if (state.IsMissing && request.Iterator == 1)
            {
                ScalingBloomFilter? created = ChunkDumpCodec.DecodeBloomHeader(request.Data, settings.MaxSketchBytes);
                if (created == null) throw new CommandException(ChunkDumpCodec.BloomBadData);
                state.Create(created);
                return new OkResult();
            }
            if (state.IsMissing) throw new CommandException(NotFound);
            ScalingBloomFilter sb = Require(state);
            string? error = ChunkDumpCodec.BloomLoadChunk(sb, request.Iterator, request.Data);
            if (error != null) throw new CommandException(error);
            state.MarkWritten();
            return new OkResult();
        }

        #endregion

        #region Private-Methods

        private static ScalingBloomFilter? Get(SketchKeyState state)
        {
            return state.Sketch as ScalingBloomFilter;
        }

        private static ScalingBloomFilter Require(SketchKeyState state)
        {
            if (state.IsMissing) throw new CommandException(NotFound);
            ScalingBloomFilter? sb = Get(state);
            if (sb == null) throw new CommandException(RedisErrors.WrongType);
            return sb;
        }

        private static ScalingBloomFilter CreateFilter(long capacity, double errorRate, long expansion, bool nonScaling, ProbabilisticSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            BloomOptionsEnum options = BloomOptionsEnum.Force64 | BloomOptionsEnum.NoRound;
            if (nonScaling) options |= BloomOptionsEnum.NoScaling;
            ScalingBloomFilter? sb;
            int rc = ScalingBloomFilter.TryCreate((ulong)capacity, errorRate, options, (uint)expansion, settings.MaxSketchBytes, out sb);
            if (rc == -1 || (rc == 0 && sb == null)) throw new CommandException("ERR Insufficient memory to create filter");
            if (rc != 0 || sb == null) throw new CommandException("ERR could not create filter");
            return sb;
        }

        private static void Value(SketchItemsResult result, long value)
        {
            result.Values.Add(value);
            result.Errors.Add(null);
        }

        private static void Error(SketchItemsResult result, string error)
        {
            result.Values.Add(0);
            result.Errors.Add(error);
        }

        #endregion
    }
}

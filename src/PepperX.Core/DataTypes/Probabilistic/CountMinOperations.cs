namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Reference implementations of the <c>CMS.*</c> commands over <see cref="CountMinSketch"/>, ported from
    /// RedisBloom 8.12's <c>rm_cms.c</c>. See <see cref="SketchKeyState"/> for how engines apply the outcome.
    /// </summary>
    public static class CountMinOperations
    {
        #region Public-Members

        /// <summary><c>CMS: key does not exist</c>.</summary>
        public static string KeyMissing => "CMS: key does not exist";

        #endregion

        #region Public-Methods

        /// <summary>
        /// <c>CMS.INITBYDIM</c>, <c>CMS.INITBYPROB</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>OK.</returns>
        public static OkResult Init(SketchKeyState state, CountMinInitRequest request, ProbabilisticSettings settings)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (!state.IsMissing) throw new CommandException("CMS: key already exists");
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            CountMinSketch? cms = CountMinSketch.Create(request.Width, request.Depth, request.CellSize, settings.MaxSketchBytes);
            if (cms == null) throw new CommandException("CMS: Insufficient memory to create the key");
            state.Create(cms);
            return new OkResult();
        }

        /// <summary>
        /// <c>CMS.INCRBY</c>: per item the new estimate, or an overflow or underflow error item (that item changes
        /// nothing).
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Items.</returns>
        public static SketchItemsResult IncrementBy(SketchKeyState state, CountMinIncrementRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            CountMinSketch cms = Require(state);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            state.Written = true;
            SketchItemsResult result = new SketchItemsResult();
            for (int i = 0; i < request.Items.Count; i++)
            {
                ulong count;
                CountMinStatusEnum status = cms.IncrementBy(request.Items[i], request.Increments[i], out count);
                if (status == CountMinStatusEnum.Ok)
                {
                    state.StateChanged = true;
                    result.Values.Add((long)count);
                    result.Errors.Add(null);
                }
                else
                {
                    result.Values.Add(0);
                    result.Errors.Add(status == CountMinStatusEnum.Overflow ? "CMS: INCRBY overflow" : "CMS: INCRBY underflow");
                }
            }
            return result;
        }

        /// <summary>
        /// <c>CMS.QUERY</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Items.</returns>
        public static SketchItemsResult Query(SketchKeyState state, SketchItemsRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            CountMinSketch cms = Require(state);
            SketchItemsResult result = new SketchItemsResult();
            foreach (byte[] item in request.Items)
            {
                result.Values.Add((long)cms.Query(item));
                result.Errors.Add(null);
            }
            return result;
        }

        /// <summary>
        /// <c>CMS.MERGE</c>. The engine passes one state per entry of <see cref="CountMinMergeRequest.Sources"/>
        /// (the destination's own state object where a source names it).
        /// </summary>
        /// <param name="destination">Destination state.</param>
        /// <param name="sources">Source states, aligned with the request's sources.</param>
        /// <param name="request">Request.</param>
        /// <returns>OK.</returns>
        public static OkResult Merge(SketchKeyState destination, IReadOnlyList<SketchKeyState> sources, CountMinMergeRequest request)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            if (request == null) throw new ArgumentNullException(nameof(request));
            CountMinSketch dest = Require(destination);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            List<CountMinSketch> list = new List<CountMinSketch>();
            List<long> weights = new List<long>();
            for (int i = 0; i < request.Sources.Count; i++)
            {
                if (i == request.WeightErrorIndex) throw new CommandException("CMS: invalid weight value");
                CountMinSketch src = Require(sources[i]);
                if (src.Width != dest.Width || src.Depth != dest.Depth) throw new CommandException("CMS: width/depth is not equal");
                if (src.CellSize != dest.CellSize) throw new CommandException("CMS: cell size is not equal");
                list.Add(src);
                weights.Add(request.Weights[i]);
            }
            if (!dest.Merge(list, weights)) throw new CommandException("CMS: MERGE overflow");
            destination.MarkWritten();
            return new OkResult();
        }

        /// <summary>
        /// <c>CMS.INFO</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Fields.</returns>
        public static SketchInfoResult Info(SketchKeyState state, KeyRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            CountMinSketch cms = Require(state);
            return new SketchInfoResult
            {
                Fields = new List<SketchInfoField>
                {
                    SketchInfoField.Int("width", (long)cms.Width),
                    SketchInfoField.Int("depth", (long)cms.Depth),
                    SketchInfoField.Int("count", (long)cms.Counter),
                    SketchInfoField.Int("cell_size", cms.CellSize)
                }
            };
        }

        #endregion

        #region Private-Methods

        private static CountMinSketch Require(SketchKeyState state)
        {
            if (state.IsMissing) throw new CommandException(KeyMissing);
            CountMinSketch? cms = state.Sketch as CountMinSketch;
            if (cms == null) throw new CommandException(RedisErrors.WrongType);
            return cms;
        }

        #endregion
    }
}

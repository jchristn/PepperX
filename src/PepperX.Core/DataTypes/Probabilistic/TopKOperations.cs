namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Reference implementations of the <c>TOPK.*</c> commands over <see cref="TopK"/>, ported from RedisBloom
    /// 8.12's <c>rm_topk.c</c>. See <see cref="SketchKeyState"/> for how engines apply the outcome.
    /// </summary>
    public static class TopKOperations
    {
        #region Public-Members

        /// <summary>The error item <c>TOPK.INCRBY</c> stops with at an invalid increment (Redis's text, with the 28
        /// spaces its C line continuation leaves).</summary>
        public static string InvalidIncrement => "TopK: increment must be an integer greater or equal to 0" + new string(' ', 28) + "and smaller or equal to 100,000";

        #endregion

        #region Public-Methods

        /// <summary>
        /// <c>TOPK.RESERVE</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>OK.</returns>
        public static OkResult Reserve(SketchKeyState state, TopKReserveRequest request, ProbabilisticSettings settings)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (!state.IsMissing) throw new CommandException("TopK: key already exists");
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            TopK? topk = TopK.Create(request.K, request.Width, request.Depth, request.Decay, settings.MaxSketchBytes);
            if (topk == null) throw new CommandException("ERR Insufficient memory to create topk data structure");
            state.Create(topk);
            return new OkResult();
        }

        /// <summary>
        /// <c>TOPK.ADD</c> and <c>TOPK.INCRBY</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="seed">The command's random seed (Redis draws one per command and replicates it), or null to
        /// draw one with <see cref="TopK.NextCommandSeed"/>.</param>
        /// <returns>Expelled items.</returns>
        public static TopKItemsResult Add(SketchKeyState state, TopKAddRequest request, ulong? seed)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            TopK topk = Require(state);
            ulong rng = seed ?? TopK.NextCommandSeed();
            state.Written = true;
            TopKItemsResult result = new TopKItemsResult();
            for (int i = 0; i < request.Items.Count; i++)
            {
                if (i == request.IncrementErrorIndex)
                {
                    result.Error = InvalidIncrement;
                    break;
                }
                uint increment = request.Increments == null ? 1U : request.Increments[i];
                byte[]? expelled;
                topk.Add(request.Items[i], increment, ref rng, out expelled);
                state.StateChanged = true;
                result.Expelled.Add(expelled);
            }
            return result;
        }

        /// <summary>
        /// <c>TOPK.QUERY</c> (1 or 0) and <c>TOPK.COUNT</c> (estimates).
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <param name="count">True for <c>TOPK.COUNT</c>.</param>
        /// <returns>Items.</returns>
        public static SketchItemsResult Query(SketchKeyState state, SketchItemsRequest request, bool count)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (request == null) throw new ArgumentNullException(nameof(request));
            TopK topk = Require(state);
            SketchItemsResult result = new SketchItemsResult();
            foreach (byte[] item in request.Items)
            {
                result.Values.Add(count ? topk.Count(item) : (topk.Query(item) ? 1 : 0));
                result.Errors.Add(null);
            }
            return result;
        }

        /// <summary>
        /// <c>TOPK.LIST</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Entries.</returns>
        public static TopKListResult List(SketchKeyState state, TopKListRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            TopK topk = Require(state);
            return new TopKListResult { Entries = topk.List() };
        }

        /// <summary>
        /// <c>TOPK.INFO</c>.
        /// </summary>
        /// <param name="state">Key state.</param>
        /// <param name="request">Request.</param>
        /// <returns>Fields.</returns>
        public static SketchInfoResult Info(SketchKeyState state, KeyRequest request)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            TopK topk = Require(state);
            return new SketchInfoResult
            {
                Fields = new List<SketchInfoField>
                {
                    SketchInfoField.Int("k", topk.K),
                    SketchInfoField.Int("width", topk.Width),
                    SketchInfoField.Int("depth", topk.Depth),
                    SketchInfoField.Dbl("decay", topk.Decay)
                }
            };
        }

        #endregion

        #region Private-Methods

        private static TopK Require(SketchKeyState state)
        {
            if (state.IsMissing) throw new CommandException("TopK: key does not exist");
            TopK? topk = state.Sketch as TopK;
            if (topk == null) throw new CommandException(RedisErrors.WrongType);
            return topk;
        }

        #endregion
    }
}

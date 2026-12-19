namespace PepperX.Core.DataTypes.Vectors
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Maps vector set results to Redis 8.12.1's RESP2 and RESP3 replies. Booleans are integers in RESP2 and
    /// booleans in RESP3, maps are flat arrays in RESP2, and doubles are bulk strings in RESP2; the RESP writers do
    /// those conversions from the reply kinds built here.
    /// </summary>
    public static class VectorSetReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>VADD</c>, <c>VREM</c>, <c>VSETATTR</c>, <c>VISMEMBER</c>: a boolean.
        /// </summary>
        /// <typeparam name="TRequest">Request type.</typeparam>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Boolean<TRequest>(TRequest request, BooleanResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Bool(result.Value);
        }

        /// <summary>
        /// <c>VCARD</c>, <c>VDIM</c>: an integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count(KeyRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>VSIM</c>: elements, followed in RESP2 by the score and/or attributes of each; in RESP3 with
        /// <c>WITHSCORES</c> or <c>WITHATTRIBS</c> a map of element to score, attributes, or <c>[score, attributes]</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Similarity(VectorSimilarityRequest request, VectorSimilarityResult result, ReplyProtocolEnum protocol)
        {
            if (!result.Exists) return CommandReply.EmptyArray;
            bool resp3 = protocol == ReplyProtocolEnum.Resp3;
            bool scores = request.WithScores;
            bool attribs = request.WithAttributes;
            if (resp3 && (scores || attribs))
            {
                List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>(result.Items.Count);
                foreach (VectorSimilarityItem item in result.Items)
                {
                    CommandReply value;
                    if (scores && attribs) value = CommandReply.Arr(CommandReply.Dbl(item.Score), CommandReply.BulkOrNil(item.Attributes));
                    else if (scores) value = CommandReply.Dbl(item.Score);
                    else value = CommandReply.BulkOrNil(item.Attributes);
                    entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(item.Element), value));
                }
                return CommandReply.MapOf(entries);
            }

            List<CommandReply> items = new List<CommandReply>();
            foreach (VectorSimilarityItem item in result.Items)
            {
                items.Add(CommandReply.Bulk(item.Element));
                if (scores) items.Add(CommandReply.Dbl(item.Score));
                if (attribs) items.Add(CommandReply.BulkOrNil(item.Attributes));
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>VEMB</c>: the components as doubles; with <c>RAW</c>, the quantization name, the raw bytes, the norm,
        /// and (for <c>Q8</c>) the range; nil for a missing key or element.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Embedding(VectorEmbeddingRequest request, VectorEmbeddingResult result, ReplyProtocolEnum protocol)
        {
            if (!result.Exists) return CommandReply.Nil;
            if (request.Raw)
            {
                List<CommandReply> raw = new List<CommandReply>
                {
                    CommandReply.Simple(VectorQuantizer.RedisName(result.Quantization)),
                    CommandReply.Bulk(result.RawBytes),
                    CommandReply.Dbl(result.L2)
                };
                if (result.Quantization == VectorQuantizationEnum.Q8) raw.Add(CommandReply.Dbl(result.Range));
                return CommandReply.Arr(raw);
            }
            CommandReply[] values = new CommandReply[result.Values.Length];
            for (int i = 0; i < values.Length; i++) values[i] = CommandReply.Dbl(result.Values[i]);
            return CommandReply.Arr(values);
        }

        /// <summary>
        /// <c>VGETATTR</c>: the attributes or nil.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Attribute(VectorElementRequest request, VectorAttributeResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.BulkOrNil(result.Attributes);
        }

        /// <summary>
        /// <c>VLINKS</c>: one array per level from the highest, of elements, or with <c>WITHSCORES</c> a map of
        /// element to similarity; nil for a missing key or element.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Links(VectorLinksRequest request, VectorLinksResult result, ReplyProtocolEnum protocol)
        {
            if (!result.Exists) return CommandReply.Nil;
            List<CommandReply> levels = new List<CommandReply>(result.Levels.Count);
            foreach (List<VectorSimilarityItem> level in result.Levels)
            {
                if (request.WithScores)
                {
                    List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>(level.Count);
                    foreach (VectorSimilarityItem item in level)
                    {
                        entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(item.Element), CommandReply.Dbl(item.Score)));
                    }
                    levels.Add(CommandReply.MapOf(entries));
                }
                else
                {
                    List<CommandReply> items = new List<CommandReply>(level.Count);
                    foreach (VectorSimilarityItem item in level) items.Add(CommandReply.Bulk(item.Element));
                    levels.Add(CommandReply.Arr(items));
                }
            }
            return CommandReply.Arr(levels);
        }

        /// <summary>
        /// <c>VINFO</c>: a map of nine fields in Redis's order; a null array for a missing key.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Info(KeyRequest request, VectorInfoResult result, ReplyProtocolEnum protocol)
        {
            if (!result.Exists) return CommandReply.NilArray;
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>
            {
                Field("quant-type", CommandReply.Simple(VectorQuantizer.RedisName(result.Quantization))),
                Field("hnsw-m", CommandReply.Int(result.M)),
                Field("vector-dim", CommandReply.Int(result.Dimension)),
                Field("projection-input-dim", CommandReply.Int(result.ProjectionInputDimension)),
                Field("size", CommandReply.Int(result.Size)),
                Field("max-level", CommandReply.Int(result.MaxLevel)),
                Field("attributes-count", CommandReply.Int(result.AttributesCount)),
                Field("vset-uid", CommandReply.Int(result.Uid)),
                Field("hnsw-max-node-uid", CommandReply.Int(result.MaxNodeUid))
            };
            return CommandReply.MapOf(entries);
        }

        /// <summary>
        /// <c>VRANDMEMBER</c>: without a count one element or nil; with a count an array.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply RandomMember(VectorRandomMemberRequest request, VectorElementsResult result, ReplyProtocolEnum protocol)
        {
            if (!request.Count.HasValue) return CommandReply.BulkOrNil(result.Elements.Count > 0 ? result.Elements[0] : null);
            if (result.Draws != null) return CommandReply.Arr(new CommandReplyList<byte[]>(result.Draws, 1, static (e, i) => CommandReply.Bulk(e)));
            return Elements(result);
        }

        /// <summary>
        /// <c>VRANGE</c>: an array of elements.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Elements(VectorRangeRequest request, VectorElementsResult result, ReplyProtocolEnum protocol)
        {
            return Elements(result);
        }

        #endregion

        #region Private-Methods

        private static CommandReply Elements(VectorElementsResult result)
        {
            List<CommandReply> items = new List<CommandReply>(result.Elements.Count);
            foreach (byte[] e in result.Elements) items.Add(CommandReply.Bulk(e));
            return CommandReply.Arr(items);
        }

        private static KeyValuePair<CommandReply, CommandReply> Field(string name, CommandReply value)
        {
            return new KeyValuePair<CommandReply, CommandReply>(CommandReply.Simple(name), value);
        }

        #endregion
    }
}

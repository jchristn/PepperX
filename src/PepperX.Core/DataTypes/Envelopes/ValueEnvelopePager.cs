namespace PepperX.Core.DataTypes.Envelopes
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Puts an envelope's members in their deterministic order and cuts the requested page: hash fields by
    /// field bytes, set members by member bytes, sorted set entries by score then member, list elements by
    /// position, and stream entries by id. <see cref="ValueEnvelope.Count"/> keeps the total member count, and
    /// <see cref="ValueEnvelope.Truncated"/> says whether the render limit (not the requested count) cut the
    /// page short.
    /// </summary>
    public static class ValueEnvelopePager
    {
        #region Public-Methods

        /// <summary>
        /// Order and page a complete envelope.
        /// </summary>
        /// <param name="envelope">Envelope holding every member of the value.</param>
        /// <param name="offset">Members to skip (0 or more).</param>
        /// <param name="count">Members to return, or null for all that the render limit allows.</param>
        /// <param name="maxRenderMembers">Render limit (<c>Storage.MaxRenderMembers</c>).</param>
        /// <returns>A new envelope with the page; the input is not modified.</returns>
        public static ValueEnvelope Page(ValueEnvelope envelope, long offset, long? count, int maxRenderMembers)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count.HasValue && count.Value < 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (maxRenderMembers < 1) throw new ArgumentOutOfRangeException(nameof(maxRenderMembers));

            long total = envelope.PresentCount();
            long available = Math.Max(0, total - offset);
            long wanted = count.HasValue ? Math.Min(count.Value, available) : available;
            long take = Math.Min(wanted, maxRenderMembers);
            bool truncated = take < wanted;
            int skip = (int)Math.Min(offset, Int32.MaxValue);
            int takeInt = (int)take;

            ValueEnvelope result;
            switch (envelope)
            {
                case HashEnvelope h:
                    result = new HashEnvelope { Fields = h.Fields.OrderBy(f => f.Field, ByteOrder.Instance).Skip(skip).Take(takeInt).ToList() };
                    break;
                case ListEnvelope l:
                    result = new ListEnvelope { Elements = l.Elements.Skip(skip).Take(takeInt).ToList() };
                    break;
                case SetEnvelope s:
                    {
                        SetEnvelope page = new SetEnvelope { Members = s.Members.OrderBy(m => m, ByteOrder.Instance).Skip(skip).Take(takeInt).ToList() };
                        if (s.MemberExpiries.Count > 0)
                        {
                            HashSet<byte[]> kept = new HashSet<byte[]>(page.Members, ByteOrder.Instance);
                            foreach (SetMemberExpiry e in s.MemberExpiries)
                            {
                                if (kept.Contains(e.Member)) page.MemberExpiries.Add(e);
                            }
                        }
                        result = page;
                        break;
                    }
                case SortedSetEnvelope z:
                    List<SortedSetEntry> entries = new List<SortedSetEntry>(z.Entries);
                    entries.Sort(SortedSetEntry.Compare);
                    result = new SortedSetEnvelope { Entries = entries.Skip(skip).Take(takeInt).ToList() };
                    break;
                case StreamEnvelope x:
                    result = new StreamEnvelope
                    {
                        Entries = x.Entries.OrderBy(e => e.Id).Skip(skip).Take(takeInt).ToList(),
                        LastId = x.LastId,
                        EntriesAdded = x.EntriesAdded,
                        MaxDeletedId = x.MaxDeletedId,
                        Groups = x.Groups.OrderBy(g => g.Name, ByteOrder.Instance).ToList()
                    };
                    break;
                case PepperX.Core.DataTypes.Probabilistic.SketchEnvelope k:
                    result = new PepperX.Core.DataTypes.Probabilistic.SketchEnvelope(k.Sketch);
                    total = k.PresentCount();
                    truncated = false;
                    break;
                case PepperX.Core.DataTypes.Vectors.VectorSetEnvelope v:
                    result = new PepperX.Core.DataTypes.Vectors.VectorSetEnvelope
                    {
                        Dimensions = v.Dimensions,
                        Quantization = v.Quantization,
                        M = v.M,
                        ProjectionInputDimension = v.ProjectionInputDimension,
                        Entries = v.Entries.OrderBy(e => e.Element, ByteOrder.Instance).Skip(skip).Take(takeInt).ToList()
                    };
                    break;
                case PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope t:
                    result = new PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope { Meta = t.Meta.Clone(), Samples = t.Samples.Skip(skip).Take(takeInt).ToList() };
                    break;
                case JsonEnvelope j:
                    result = new JsonEnvelope { Document = j.Document };
                    total = 1;
                    truncated = false;
                    break;
                default:
                    throw new NotSupportedException("No pager for " + envelope.ValueType + ".");
            }

            result.Count = total;
            result.Truncated = truncated;
            return result;
        }

        #endregion
    }
}

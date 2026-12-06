namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The envelope of a Bloom filter, Cuckoo filter, count-min sketch, Top-K, or t-digest: the sketch itself,
    /// written by <see cref="SketchEnvelopeCodec"/> as its parameters, its <c>*.INFO</c> fields, and its raw bytes in
    /// base64 (for Bloom and Cuckoo, the <c>SCANDUMP</c> header and data, so a dump taken from Redis can be pasted in).
    /// </summary>
    public sealed class SketchEnvelope : ValueEnvelope
    {
        #region Public-Members

        /// <inheritdoc />
        public override ValueTypeEnum ValueType => Sketch.ValueType;

        /// <summary>
        /// The sketch.
        /// </summary>
        public ProbabilisticSketch Sketch { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="sketch">Sketch.</param>
        public SketchEnvelope(ProbabilisticSketch sketch)
        {
            Sketch = sketch ?? throw new ArgumentNullException(nameof(sketch));
            Count = PresentCount();
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override long PresentCount()
        {
            return Math.Max(0, Sketch.MemberCount);
        }

        /// <summary>
        /// The sketch's <c>*.INFO</c> fields, in Redis's order.
        /// </summary>
        /// <returns>Fields.</returns>
        public IReadOnlyList<SketchInfoField> InfoFields()
        {
            SketchKeyState state = SketchKeyState.ForSketch("envelope", Sketch);
            KeyRequest key = new KeyRequest { Key = "envelope" };
            switch (Sketch)
            {
                case ScalingBloomFilter _:
                    return BloomOperations.Info(state, new BloomInfoRequest { Key = "envelope" }).Fields;
                case CuckooFilter _:
                    return CuckooOperations.Info(state, key).Fields;
                case CountMinSketch _:
                    return CountMinOperations.Info(state, key).Fields;
                case TopK _:
                    return TopKOperations.Info(state, key).Fields;
                default:
                    return TDigestOperations.Info(state, key).Fields;
            }
        }

        #endregion
    }
}

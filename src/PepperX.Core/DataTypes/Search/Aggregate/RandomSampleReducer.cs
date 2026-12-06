namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>RANDOM_SAMPLE 2 @prop n</c>: a reservoir sample of up to n non-missing values.
    /// </summary>
    public sealed class RandomSampleReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "RANDOM_SAMPLE";

        /// <summary>
        /// Sample size.
        /// </summary>
        public int Size { get; }

        /// <summary>
        /// Random source (replace for deterministic tests).
        /// </summary>
        public Random Random { get; set; } = new Random();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="property">Property.</param>
        /// <param name="size">Sample size.</param>
        public RandomSampleReducer(string property, int size)
        {
            Property = property ?? throw new ArgumentNullException(nameof(property));
            if (size < 0) throw new ArgumentOutOfRangeException(nameof(size));
            Size = size;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new RandomSampleState();
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            RandomSampleState s = (RandomSampleState)state;
            SearchValue? v = Read(row);
            if (v == null) return;
            if (s.Values.Count < Size)
            {
                s.Values.Add(v);
            }
            else
            {
                long i = (long)(Random.NextDouble() * (s.Seen + 1));
                if (i < Size) s.Values[(int)i] = v;
            }
            s.Seen++;
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            return SearchValue.FromArray(((RandomSampleState)state).Values);
        }

        #endregion

        #region Private-Classes

        private sealed class RandomSampleState
        {
            internal List<SearchValue> Values { get; } = new List<SearchValue>();

            internal long Seen { get; set; } = 0;
        }

        #endregion
    }
}

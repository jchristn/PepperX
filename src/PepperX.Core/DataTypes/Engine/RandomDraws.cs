namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Items drawn at random from a source, with repeats. The draws follow from their positions and a seed, so that a command can
    /// answer with millions of them without holding them. Reading a position again gives the same item.
    /// </summary>
    /// <typeparam name="T">Item type.</typeparam>
    internal sealed class RandomDraws<T> : IReadOnlyList<T>
    {
        #region Public-Members

        /// <inheritdoc/>
        public int Count { get; }

        /// <inheritdoc/>
        public T this[int index]
        {
            get
            {
                if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
                return _Source[(int)Math.BigMul(Mix(_Seed + (ulong)index), (ulong)_Source.Count, out _)];
            }
        }

        #endregion

        #region Private-Members

        // So that a reply with two items per draw still has a length.
        private const int _MaxCount = Int32.MaxValue / 2;
        // What a caller gets who wants all draws in a list.
        private const int _MaxListed = 64 * 1024 * 1024;

        private readonly IReadOnlyList<T> _Source;
        private readonly ulong _Seed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="source">What to draw from. At least one item. The caller does not change it any more.</param>
        /// <param name="count">Number of draws as the command has it, below zero.</param>
        /// <exception cref="CommandException">A reply cannot have that many items.</exception>
        internal RandomDraws(IReadOnlyList<T> source, long count)
        {
            _Source = source ?? throw new ArgumentNullException(nameof(source));
            if (source.Count == 0) throw new ArgumentException("There is nothing to draw from.", nameof(source));
            if (count > 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (count < -_MaxCount) throw new CommandException(RedisErrors.ValueOutOfRange);
            Count = (int)-count;
            _Seed = (ulong)Random.Shared.NextInt64();
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public IEnumerator<T> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// All draws in a list, for a caller that does not read them one after the other.
        /// </summary>
        /// <returns>List.</returns>
        /// <exception cref="CommandException">The list would be too long.</exception>
        internal List<T> ToList()
        {
            if (Count > _MaxListed) throw new CommandException(RedisErrors.OutOfMemory);
            CommandBudget.Hold((long)Count * IntPtr.Size);
            return new List<T>(this);
        }

        #endregion

        #region Private-Methods

        // SplitMix64: the numbers of a counter, spread evenly over 64 bits.
        private static ulong Mix(ulong position)
        {
            ulong z = unchecked(position * 0x9E3779B97F4A7C15UL);
            z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
            z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
            return z ^ (z >> 31);
        }

        #endregion
    }
}

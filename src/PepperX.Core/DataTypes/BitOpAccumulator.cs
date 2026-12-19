namespace PepperX.Core.DataTypes
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.InteropServices;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>BITOP</c> one source at a time, so that it holds two or three strings however many sources there are. Shorter sources
    /// count as padded with zeros.
    /// </summary>
    internal sealed class BitOpAccumulator
    {
        #region Private-Members

        private readonly BitOpEnum _Operation;
        private bool _Started = false;
        // Only where the first source has a role of its own. It belongs to the caller.
        private byte[] _First = Array.Empty<byte>();
        private byte[] _Result = Array.Empty<byte>();
        // For BITOP ONE, the bits that more than one source has.
        private byte[] _More = Array.Empty<byte>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="operation">Operation.</param>
        internal BitOpAccumulator(BitOpEnum operation)
        {
            _Operation = operation;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Combine keys, reading each source once for all its places.
        /// </summary>
        /// <param name="operation">Operation.</param>
        /// <param name="keys">Source keys.</param>
        /// <returns>The distinct sources in the order in which to add them, each with its number of places.</returns>
        internal static List<KeyValuePair<string, int>> Plan(BitOpEnum operation, IReadOnlyList<string> keys)
        {
            List<KeyValuePair<string, int>> plan = new List<KeyValuePair<string, int>>();
            Dictionary<string, int> positions = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++)
            {
                int position;
                if (positions.TryGetValue(keys[i], out position))
                {
                    plan[position] = new KeyValuePair<string, int>(keys[i], plan[position].Value + 1);
                    continue;
                }
                // The first source of BITOP DIFF and the like is not one of the others, even if it is there again.
                if (i > 0 || !HasFirst(operation)) positions[keys[i]] = plan.Count;
                plan.Add(new KeyValuePair<string, int>(keys[i], 1));
            }
            return plan;
        }

        /// <summary>
        /// Add a source.
        /// </summary>
        /// <param name="source">Bytes; empty for a missing key.</param>
        /// <param name="times">How many of the sources are this one.</param>
        internal void Add(byte[] source, int times)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            CommandBudget.Work(source.Length >> 3);
            bool first = !_Started;
            _Started = true;
            if (first && HasFirst(_Operation))
            {
                _First = source;
                return;
            }
            int shared = Math.Min(source.Length, _Result.Length);
            _Result = Grow(_Result, source.Length);
            switch (_Operation)
            {
                case BitOpEnum.Not:
                    Invert(source, _Result);
                    return;
                case BitOpEnum.And:
                    if (first)
                    {
                        source.CopyTo(_Result, 0);
                        return;
                    }
                    And(source.AsSpan(0, shared), _Result);
                    Array.Clear(_Result, shared, _Result.Length - shared);
                    return;
                case BitOpEnum.Xor:
                    if ((times & 1) != 0) Xor(source, _Result);
                    return;
                case BitOpEnum.One:
                    _More = Grow(_More, source.Length);
                    One(source, _Result, _More);
                    if (times > 1) One(source, _Result, _More);
                    return;
                default:
                    Or(source, _Result);
                    return;
            }
        }

        /// <summary>
        /// The result. Nothing can be added afterwards.
        /// </summary>
        /// <returns>Bytes, as many as the longest source has.</returns>
        internal byte[] Finish()
        {
            if (!HasFirst(_Operation)) return _Result;
            _Result = Grow(_Result, _First.Length);
            Span<byte> head = _Result.AsSpan(0, _First.Length);
            Span<byte> tail = _Result.AsSpan(_First.Length);
            switch (_Operation)
            {
                case BitOpEnum.Diff:
                    AndNot(_First, head);
                    tail.Clear();
                    break;
                case BitOpEnum.Diff1:
                    NotAnd(_First, head);
                    break;
                default:
                    And(_First, head);
                    tail.Clear();
                    break;
            }
            return _Result;
        }

        #endregion

        #region Private-Methods

        private static bool HasFirst(BitOpEnum operation)
        {
            return operation == BitOpEnum.Diff || operation == BitOpEnum.Diff1 || operation == BitOpEnum.AndOr;
        }

        private static byte[] Grow(byte[] bytes, int length)
        {
            if (length <= bytes.Length) return bytes;
            CommandBudget.Hold(length);
            byte[] grown = new byte[length];
            bytes.CopyTo(grown, 0);
            CommandBudget.Release(bytes.Length);
            return grown;
        }

        private static int Words(ReadOnlySpan<byte> source, Span<byte> target, out ReadOnlySpan<ulong> from, out Span<ulong> to)
        {
            from = MemoryMarshal.Cast<byte, ulong>(source);
            to = MemoryMarshal.Cast<byte, ulong>(target).Slice(0, from.Length);
            return from.Length * sizeof(ulong);
        }

        private static void And(ReadOnlySpan<byte> source, Span<byte> target)
        {
            int done = Words(source, target, out ReadOnlySpan<ulong> from, out Span<ulong> to);
            for (int i = 0; i < from.Length; i++) to[i] &= from[i];
            for (int i = done; i < source.Length; i++) target[i] &= source[i];
        }

        private static void Or(ReadOnlySpan<byte> source, Span<byte> target)
        {
            int done = Words(source, target, out ReadOnlySpan<ulong> from, out Span<ulong> to);
            for (int i = 0; i < from.Length; i++) to[i] |= from[i];
            for (int i = done; i < source.Length; i++) target[i] |= source[i];
        }

        private static void Xor(ReadOnlySpan<byte> source, Span<byte> target)
        {
            int done = Words(source, target, out ReadOnlySpan<ulong> from, out Span<ulong> to);
            for (int i = 0; i < from.Length; i++) to[i] ^= from[i];
            for (int i = done; i < source.Length; i++) target[i] ^= source[i];
        }

        private static void Invert(ReadOnlySpan<byte> source, Span<byte> target)
        {
            int done = Words(source, target, out ReadOnlySpan<ulong> from, out Span<ulong> to);
            for (int i = 0; i < from.Length; i++) to[i] = ~from[i];
            for (int i = done; i < source.Length; i++) target[i] = (byte)~source[i];
        }

        // target = source and not target
        private static void AndNot(ReadOnlySpan<byte> source, Span<byte> target)
        {
            int done = Words(source, target, out ReadOnlySpan<ulong> from, out Span<ulong> to);
            for (int i = 0; i < from.Length; i++) to[i] = from[i] & ~to[i];
            for (int i = done; i < source.Length; i++) target[i] = (byte)(source[i] & ~target[i]);
        }

        // target = target and not source
        private static void NotAnd(ReadOnlySpan<byte> source, Span<byte> target)
        {
            int done = Words(source, target, out ReadOnlySpan<ulong> from, out Span<ulong> to);
            for (int i = 0; i < from.Length; i++) to[i] &= ~from[i];
            for (int i = done; i < source.Length; i++) target[i] &= (byte)~source[i];
        }

        private static void One(ReadOnlySpan<byte> source, Span<byte> ones, Span<byte> more)
        {
            int done = Words(source, ones, out ReadOnlySpan<ulong> from, out Span<ulong> one);
            Span<ulong> many = MemoryMarshal.Cast<byte, ulong>(more);
            for (int i = 0; i < from.Length; i++)
            {
                many[i] |= one[i] & from[i];
                one[i] = (one[i] ^ from[i]) & ~many[i];
            }
            for (int i = done; i < source.Length; i++)
            {
                more[i] |= (byte)(ones[i] & source[i]);
                ones[i] = (byte)((ones[i] ^ source[i]) & ~more[i]);
            }
        }

        #endregion
    }
}

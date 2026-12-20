namespace PepperX.StorageNode.Core.Models
{
    using System;
    using System.Globalization;

    /// <summary>
    /// Names one shard: its extent, its position in the extent, and its generation. Repair and rebalancing write a shard again under a
    /// higher generation, so an old copy and a new one never share a name and a late delete of the old one cannot remove the new one.
    /// Immutable.
    /// </summary>
    public sealed class ShardId : IEquatable<ShardId>
    {
        /// <summary>
        /// Extent identifier. 1 to 64 letters, digits, underscores, or hyphens.
        /// </summary>
        public string ExtentId { get; }

        /// <summary>
        /// Position of the shard in its extent. 0 to 255.
        /// </summary>
        public int Index { get; }

        /// <summary>
        /// Generation. 1 or higher.
        /// </summary>
        public int Generation { get; }

        /// <summary>
        /// Instantiate the identifier.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="index">Position, 0 to 255.</param>
        /// <param name="generation">Generation, 1 or higher.</param>
        /// <exception cref="ArgumentException">A part is malformed. File names are built from it, so nothing else is let in.</exception>
        public ShardId(string extentId, int index, int generation)
        {
            if (!IsValidName(extentId)) throw new ArgumentException("An extent identifier is 1 to 64 letters, digits, underscores, or hyphens.", nameof(extentId));
            if (index < 0 || index > 255) throw new ArgumentException("A shard index is 0 to 255.", nameof(index));
            if (generation < 1) throw new ArgumentException("A shard generation is 1 or higher.", nameof(generation));
            ExtentId = extentId;
            Index = index;
            Generation = generation;
        }

        /// <summary>
        /// Parse <c>{extentId}.{index}.{generation}</c>.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>The identifier, or null when the text is no shard identifier.</returns>
        public static ShardId? TryParse(string? text)
        {
            if (String.IsNullOrEmpty(text)) return null;
            string[] parts = text.Split('.');
            if (parts.Length != 3 || !IsValidName(parts[0])) return null;
            if (!Int32.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index > 255) return null;
            if (!Int32.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int generation) || generation < 1) return null;
            return new ShardId(parts[0], index, generation);
        }

        /// <inheritdoc />
        public bool Equals(ShardId? other)
        {
            return other != null && Index == other.Index && Generation == other.Generation && String.Equals(ExtentId, other.ExtentId, StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public override bool Equals(object? obj)
        {
            return Equals(obj as ShardId);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            return HashCode.Combine(ExtentId, Index, Generation);
        }

        /// <summary>
        /// <c>{extentId}.{index}.{generation}</c>, which is also the name of the shard's file.
        /// </summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            return ExtentId + "." + Index.ToString(CultureInfo.InvariantCulture) + "." + Generation.ToString(CultureInfo.InvariantCulture);
        }

        private static bool IsValidName(string? name)
        {
            if (String.IsNullOrEmpty(name) || name.Length > 64) return false;
            foreach (char c in name)
            {
                if (!Char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-') return false;
            }
            return true;
        }
    }
}

namespace PepperX.Core.Helpers
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Converts between <see cref="EvictionPolicyEnum"/> and Redis's policy names (<c>allkeys-lru</c> and so
    /// on). Parsing is case-insensitive and also accepts the PascalCase enum names.
    /// </summary>
    public static class EvictionPolicyNames
    {
        #region Public-Methods

        /// <summary>
        /// The Redis name of a policy.
        /// </summary>
        /// <param name="policy">Policy.</param>
        /// <returns>Redis name.</returns>
        public static string ToRedisName(EvictionPolicyEnum policy)
        {
            switch (policy)
            {
                case EvictionPolicyEnum.AllKeysLru: return "allkeys-lru";
                case EvictionPolicyEnum.AllKeysLfu: return "allkeys-lfu";
                case EvictionPolicyEnum.AllKeysRandom: return "allkeys-random";
                case EvictionPolicyEnum.VolatileLru: return "volatile-lru";
                case EvictionPolicyEnum.VolatileLfu: return "volatile-lfu";
                case EvictionPolicyEnum.VolatileRandom: return "volatile-random";
                case EvictionPolicyEnum.VolatileTtl: return "volatile-ttl";
                default: return "noeviction";
            }
        }

        /// <summary>
        /// Parse a Redis name or a PascalCase enum name.
        /// </summary>
        /// <param name="value">Name.</param>
        /// <param name="policy">Parsed policy.</param>
        /// <returns>True when the name is known.</returns>
        public static bool TryParse(string? value, out EvictionPolicyEnum policy)
        {
            policy = EvictionPolicyEnum.NoEviction;
            if (String.IsNullOrWhiteSpace(value)) return false;

            string trimmed = value.Trim();
            foreach (EvictionPolicyEnum candidate in Enum.GetValues<EvictionPolicyEnum>())
            {
                if (String.Equals(trimmed, ToRedisName(candidate), StringComparison.OrdinalIgnoreCase)
                    || String.Equals(trimmed, candidate.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    policy = candidate;
                    return true;
                }
            }
            return false;
        }

        #endregion
    }
}

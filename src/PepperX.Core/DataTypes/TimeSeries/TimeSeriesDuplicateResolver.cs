namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;

    /// <summary>
    /// Resolves a sample written at an existing timestamp under a duplicate policy (RedisTimeSeries
    /// <c>handleDuplicateSample</c>): NaN only replaces or is replaced when the policy is not <c>BLOCK</c>, and
    /// <c>MIN</c>, <c>MAX</c>, and <c>SUM</c> reject a NaN mixed with a number.
    /// </summary>
    public static class TimeSeriesDuplicateResolver
    {
        #region Public-Methods

        /// <summary>
        /// Resolve a duplicate.
        /// </summary>
        /// <param name="policy">Policy.</param>
        /// <param name="existing">Stored value.</param>
        /// <param name="incoming">New value.</param>
        /// <param name="result">Value to store.</param>
        /// <returns>False when the write is rejected.</returns>
        public static bool TryResolve(TimeSeriesDuplicatePolicyEnum policy, double existing, double incoming, out double result)
        {
            result = existing;
            bool existingNaN = Double.IsNaN(existing);
            bool incomingNaN = Double.IsNaN(incoming);
            if (existingNaN != incomingNaN
                && (policy == TimeSeriesDuplicatePolicyEnum.Min || policy == TimeSeriesDuplicatePolicyEnum.Max || policy == TimeSeriesDuplicatePolicyEnum.Sum))
            {
                return false;
            }
            if ((existingNaN || incomingNaN) && policy != TimeSeriesDuplicatePolicyEnum.Block)
            {
                result = incomingNaN ? existing : incoming;
                return true;
            }
            switch (policy)
            {
                case TimeSeriesDuplicatePolicyEnum.First:
                    result = existing;
                    return true;
                case TimeSeriesDuplicatePolicyEnum.Last:
                    result = incoming;
                    return true;
                case TimeSeriesDuplicatePolicyEnum.Min:
                    result = existing < incoming ? existing : incoming;
                    return true;
                case TimeSeriesDuplicatePolicyEnum.Max:
                    result = existing > incoming ? existing : incoming;
                    return true;
                case TimeSeriesDuplicatePolicyEnum.Sum:
                    result = incoming + existing;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Parse a policy name, ignoring case (<c>BLOCK</c>, <c>FIRST</c>, <c>LAST</c>, <c>MIN</c>, <c>MAX</c>, <c>SUM</c>).
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="policy">Policy.</param>
        /// <returns>True when known.</returns>
        public static bool TryParse(string name, out TimeSeriesDuplicatePolicyEnum policy)
        {
            policy = TimeSeriesDuplicatePolicyEnum.Block;
            switch ((name ?? String.Empty).ToLowerInvariant())
            {
                case "block": policy = TimeSeriesDuplicatePolicyEnum.Block; return true;
                case "first": policy = TimeSeriesDuplicatePolicyEnum.First; return true;
                case "last": policy = TimeSeriesDuplicatePolicyEnum.Last; return true;
                case "min": policy = TimeSeriesDuplicatePolicyEnum.Min; return true;
                case "max": policy = TimeSeriesDuplicatePolicyEnum.Max; return true;
                case "sum": policy = TimeSeriesDuplicatePolicyEnum.Sum; return true;
                default: return false;
            }
        }

        /// <summary>
        /// Lower-case name as <c>TS.INFO</c> replies it (<c>block</c>, <c>last</c>, ...).
        /// </summary>
        /// <param name="policy">Policy.</param>
        /// <returns>Name.</returns>
        public static string Name(TimeSeriesDuplicatePolicyEnum policy)
        {
            return policy.ToString().ToLowerInvariant();
        }

        #endregion
    }
}

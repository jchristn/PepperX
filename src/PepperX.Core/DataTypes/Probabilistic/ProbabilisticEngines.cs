namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Reaches the probabilistic family interfaces from an <see cref="IDataTypeEngine"/>. Until the engines are
    /// integrated (M11B-03) the families are not part of <see cref="IDataTypeEngine"/>; an engine that implements
    /// them is found by a type test, and one that does not raises <see cref="NotSupportedException"/>.
    /// </summary>
    public static class ProbabilisticEngines
    {
        #region Public-Methods

        /// <summary>
        /// The Bloom family.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <returns>Family interface.</returns>
        public static IBloomEngine Bloom(IDataTypeEngine engine)
        {
            return Cast<IBloomEngine>(engine, "Bloom");
        }

        /// <summary>
        /// The Cuckoo family.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <returns>Family interface.</returns>
        public static ICuckooEngine Cuckoo(IDataTypeEngine engine)
        {
            return Cast<ICuckooEngine>(engine, "Cuckoo");
        }

        /// <summary>
        /// The count-min family.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <returns>Family interface.</returns>
        public static ICountMinEngine CountMin(IDataTypeEngine engine)
        {
            return Cast<ICountMinEngine>(engine, "count-min");
        }

        /// <summary>
        /// The Top-K family.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <returns>Family interface.</returns>
        public static ITopKEngine TopK(IDataTypeEngine engine)
        {
            return Cast<ITopKEngine>(engine, "Top-K");
        }

        /// <summary>
        /// The t-digest family.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <returns>Family interface.</returns>
        public static ITDigestEngine TDigest(IDataTypeEngine engine)
        {
            return Cast<ITDigestEngine>(engine, "t-digest");
        }

        #endregion

        #region Private-Methods

        private static T Cast<T>(IDataTypeEngine engine, string family) where T : class
        {
            if (engine == null) throw new ArgumentNullException(nameof(engine));
            T? typed = engine as T;
            if (typed == null) throw new NotSupportedException("This engine does not implement the " + family + " commands yet.");
            return typed;
        }

        #endregion
    }
}

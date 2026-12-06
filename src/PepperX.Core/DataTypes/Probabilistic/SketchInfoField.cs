namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;

    /// <summary>
    /// One field of a <c>*.INFO</c> reply: an integer, a double (<c>TOPK.INFO</c> decay), or null (<c>BF.INFO</c>
    /// Expansion rate of a non-scaling filter).
    /// </summary>
    public sealed class SketchInfoField
    {
        #region Public-Members

        /// <summary>Field name as Redis prints it.</summary>
        public string Name { get; }

        /// <summary>Integer value (when not <see cref="IsDouble"/> or <see cref="IsNull"/>).</summary>
        public long Integer { get; }

        /// <summary>Double value (when <see cref="IsDouble"/>).</summary>
        public double Double { get; }

        /// <summary>Whether the value is a double.</summary>
        public bool IsDouble { get; }

        /// <summary>Whether the value is null.</summary>
        public bool IsNull { get; }

        #endregion

        #region Constructors-and-Factories

        private SketchInfoField(string name, long integer, double value, bool isDouble, bool isNull)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Integer = integer;
            Double = value;
            IsDouble = isDouble;
            IsNull = isNull;
        }

        /// <summary>
        /// An integer field.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="value">Value.</param>
        /// <returns>Field.</returns>
        public static SketchInfoField Int(string name, long value)
        {
            return new SketchInfoField(name, value, 0, false, false);
        }

        /// <summary>
        /// A double field.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="value">Value.</param>
        /// <returns>Field.</returns>
        public static SketchInfoField Dbl(string name, double value)
        {
            return new SketchInfoField(name, 0, value, true, false);
        }

        /// <summary>
        /// A null field.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Field.</returns>
        public static SketchInfoField Null(string name)
        {
            return new SketchInfoField(name, 0, 0, false, true);
        }

        #endregion
    }
}

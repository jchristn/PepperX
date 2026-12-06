namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// One of the largest keys on a Memory-mode node. Shape from V020_PLAN.md M13-03; verify at merge.
    /// </summary>
    public class TopKeyEntry
    {
        #region Public-Members

        /// <summary>Container name.</summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>Key.</summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>Type of the value.</summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>Bytes the key accounts for.</summary>
        public long Bytes { get; set; } = 0;

        /// <summary>Member count of a structured value; zero for strings.</summary>
        public long MemberCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty entry.
        /// </summary>
        public TopKeyEntry()
        {
        }

        #endregion
    }
}

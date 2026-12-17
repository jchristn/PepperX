namespace PepperX.Warden.Core.Services
{
    using System;

    /// <summary>
    /// Limits of <see cref="AuditQueue"/>.
    /// </summary>
    public sealed class AuditQueueOptions
    {
        /// <summary>
        /// How long repeats of a stored event are collected before they are stored as one record. Default 5 seconds.
        /// </summary>
        public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Units of one source that may wait to be stored before its callers wait too. A source is a tenant, or an address
        /// when the tenant is not known. A record takes one unit, and one more per 1,024 characters of details. Default
        /// 1,000.
        /// </summary>
        public int SourceLimit { get; set; } = 1000;

        /// <summary>
        /// Units of all sources together that may wait to be stored. Default 20,000.
        /// </summary>
        public int TotalLimit { get; set; } = 20000;

        /// <summary>
        /// Records stored in one transaction. Default 100.
        /// </summary>
        public int BatchSize { get; set; } = 100;
    }
}

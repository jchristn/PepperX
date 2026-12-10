namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// What one run of <see cref="PepperX.Warden.Core.Services.ExampleDataSeeder"/> did.
    /// </summary>
    public enum ExampleDataOutcomeEnum
    {
        /// <summary>
        /// This run created the example container and object and recorded that the example data was seeded.
        /// </summary>
        Seeded,

        /// <summary>
        /// The example data was seeded before (by this replica, another replica, or an earlier start). Nothing changed.
        /// </summary>
        AlreadySeeded,

        /// <summary>
        /// The default tenant already had containers, so nothing was created; the example data is recorded as seeded
        /// and never offered again.
        /// </summary>
        Skipped,

        /// <summary>
        /// There is no default tenant. Nothing was created or recorded.
        /// </summary>
        NoTenant,

        /// <summary>
        /// The nodes did not become ready, or did not accept the writes, within the retries. Nothing was recorded, so
        /// the next start tries again.
        /// </summary>
        GaveUp
    }
}

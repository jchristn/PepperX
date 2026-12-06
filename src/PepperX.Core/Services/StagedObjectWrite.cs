namespace PepperX.Core.Services
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// A string write whose extent file is on storage but whose database row is not committed yet: the Durable
    /// engine (M8-02) stages a string with <see cref="ObjectWriteService.StageAsync"/>, inserts the row inside its
    /// own key-locked transaction, and then calls <see cref="ObjectWriteService.CompleteStaged"/> after commit or
    /// <see cref="ObjectWriteService.AbandonStagedAsync"/> after a rollback. Not thread-safe; owned by one command.
    /// </summary>
    public sealed class StagedObjectWrite
    {
        #region Public-Members

        /// <summary>
        /// The container written to.
        /// </summary>
        public Container Container { get; }

        /// <summary>
        /// The extent row to insert (id, location, checksums, size, expiry, labels, tags).
        /// </summary>
        public Extent Extent { get; }

        /// <summary>
        /// The payload written, kept so later commands in the same transaction can read it before commit.
        /// </summary>
        public byte[] Payload { get; }

        /// <summary>
        /// The freeform metadata object written into the header, or null.
        /// </summary>
        public object? MetadataObject { get; }

        /// <summary>
        /// Redis event name for the <c>Written</c> event published when the write completes (for example
        /// <c>restore</c>), or null for none.
        /// </summary>
        public string? EventCommand { get; set; } = null;

        /// <summary>
        /// Reason on the <c>Written</c> event (for example <c>overwritten</c>), or null for none.
        /// </summary>
        public string? EventReason { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="extent">Extent row.</param>
        /// <param name="payload">Payload.</param>
        /// <param name="metadataObject">Metadata object, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public StagedObjectWrite(Container container, Extent extent, byte[] payload, object? metadataObject)
        {
            Container = container ?? throw new ArgumentNullException(nameof(container));
            Extent = extent ?? throw new ArgumentNullException(nameof(extent));
            Payload = payload ?? throw new ArgumentNullException(nameof(payload));
            MetadataObject = metadataObject;
        }

        #endregion
    }
}

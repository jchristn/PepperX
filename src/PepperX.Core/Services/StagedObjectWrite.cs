namespace PepperX.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// A string write whose extent file is on storage but whose database row is not committed yet: the Durable
    /// engine (M8-02) stages a string with <see cref="ObjectWriteService.StageAsync(PepperX.Core.Models.Container, string, byte[], string?, System.Collections.Generic.List{string}?, System.Collections.Generic.Dictionary{string, string}?, object?, System.DateTime?, bool, System.Threading.CancellationToken)"/>, inserts the row inside its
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
        /// The Redis event name the <c>Written</c> event carries (<c>set</c>, <c>append</c>, <c>incrby</c>, ...), or
        /// null for a plain object write. Empty publishes a <c>Written</c> event that notifies no keyspace event.
        /// </summary>
        public string? Command { get; set; } = null;

        /// <summary>
        /// A second event name published right after <see cref="Command"/> as <c>ExpiryChanged</c> (<c>SET ... EX</c>
        /// notifies <c>set</c> then <c>expire</c>), or null.
        /// </summary>
        public string? ExpiryCommand { get; set; } = null;

        /// <summary>
        /// Whether the write created the key (no value was replaced).
        /// </summary>
        public bool Created { get; set; } = false;

        /// <summary>
        /// Reason on the <c>Written</c> event (for example <c>overwritten</c> for <c>RESTORE</c>), or null for none.
        /// </summary>
        public string? Reason { get; set; } = null;

        #endregion

        #region Internal-Members

        /// <summary>
        /// Writes the extent file, when the write was staged without it; null once the file is written. The caller runs it,
        /// and flushes the file, before the row commits, or never when the value was replaced before then.
        /// </summary>
        internal Func<CancellationToken, Task>? WriteFile { get; set; } = null;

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

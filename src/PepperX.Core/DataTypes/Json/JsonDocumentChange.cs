namespace PepperX.Core.DataTypes.Json
{
    using System;

    /// <summary>
    /// A document a JSON operation changed. The engine stores <see cref="Root"/> (or deletes the key when it is
    /// null), recomputes the key's accounting estimate, and raises the <see cref="Event"/> keyspace event (class
    /// <c>MODULE</c>, Redis's <c>d</c> flag) on <see cref="Key"/>. Changes are listed in the order Redis raises the
    /// events; one key may appear more than once (<c>JSON.MSET</c>), and the last entry for a key holds its final
    /// document.
    /// </summary>
    public sealed class JsonDocumentChange
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// The new document root (possibly the instance the store returned, mutated in place), or null when the key
        /// is deleted.
        /// </summary>
        public JsonValue? Root { get; }

        /// <summary>
        /// The keyspace event name, for example <c>json.set</c>.
        /// </summary>
        public string Event { get; }

        /// <summary>
        /// True when the key did not exist before the operation (a new key, with no expiry to keep).
        /// </summary>
        public bool Created { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="root">New root, or null to delete.</param>
        /// <param name="eventName">Keyspace event.</param>
        /// <param name="created">True for a new key.</param>
        public JsonDocumentChange(string key, JsonValue? root, string eventName, bool created)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            Root = root;
            Event = eventName ?? throw new ArgumentNullException(nameof(eventName));
            Created = created;
        }

        #endregion
    }
}

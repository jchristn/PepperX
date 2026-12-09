namespace PepperX.Warden.Server.Serialization
{
    using System;
    using WatsonWebserver.Core;

    /// <summary>
    /// Adapts <see cref="WardenSerializer"/> to Watson's serialization interface, so route results use Warden's
    /// wire format. This type is thread-safe.
    /// </summary>
    public class WardenWatsonSerializer : ISerializationHelper
    {
        private readonly WardenSerializer _Serializer = new WardenSerializer();

        /// <summary>
        /// Instantiate the adapter.
        /// </summary>
        public WardenWatsonSerializer()
        {
        }

        /// <summary>
        /// Deserialize JSON.
        /// </summary>
        /// <typeparam name="T">Target type.</typeparam>
        /// <param name="json">JSON text.</param>
        /// <returns>The instance, or default for empty input.</returns>
        public T DeserializeJson<T>(string json)
        {
            if (String.IsNullOrEmpty(json)) return default!;
            return _Serializer.DeserializeJson<T>(json)!;
        }

        /// <summary>
        /// Serialize an object.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="pretty">Whether to indent.</param>
        /// <returns>JSON text.</returns>
        public string SerializeJson(object obj, bool pretty = true)
        {
            if (obj == null) return null!;
            return _Serializer.SerializeJson(obj, pretty);
        }
    }
}

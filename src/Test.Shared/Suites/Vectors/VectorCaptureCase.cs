namespace Test.Shared.Suites.Vectors
{
    using System.Collections.Generic;

    /// <summary>
    /// A captured command sequence, replayed from an empty keyspace once per protocol.
    /// </summary>
    internal sealed class VectorCaptureCase
    {
        /// <summary>
        /// Description.
        /// </summary>
        internal string Name { get; }

        /// <summary>
        /// Keys the sequence uses.
        /// </summary>
        internal string[] Keys { get; }

        /// <summary>
        /// Steps.
        /// </summary>
        internal List<VectorCaptureStep> Steps { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        internal VectorCaptureCase(string name, string[] keys, List<VectorCaptureStep> steps)
        {
            Name = name;
            Keys = keys;
            Steps = steps;
        }
    }
}

namespace Test.Shared.Suites.Warden
{
    using System;

    /// <summary>
    /// One finding of the W21.1 coverage gate: a PepperX operation the operation scope map does not cover, or a map
    /// row that nothing in PepperX can reach. Immutable.
    /// </summary>
    public sealed class CoverageGap
    {
        /// <summary>
        /// Surface: <c>REST</c>, <c>WebSocket</c>, <c>MCP</c>, or <c>RESP</c>. Never null.
        /// </summary>
        public string Surface { get; }

        /// <summary>
        /// The operation, such as <c>GET /v1.0/containers/{container}</c>, <c>ObjectRead</c>, <c>pepperx_stats</c>, or
        /// <c>xgroup|create</c>. Never null.
        /// </summary>
        public string Item { get; }

        /// <summary>
        /// What is wrong and where to fix it. Never null.
        /// </summary>
        public string Problem { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">Surface.</param>
        /// <param name="item">Operation.</param>
        /// <param name="problem">Problem.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public CoverageGap(string surface, string item, string problem)
        {
            Surface = surface ?? throw new ArgumentNullException(nameof(surface));
            Item = item ?? throw new ArgumentNullException(nameof(item));
            Problem = problem ?? throw new ArgumentNullException(nameof(problem));
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return "[" + Surface + "] " + Item + ": " + Problem;
        }
    }
}

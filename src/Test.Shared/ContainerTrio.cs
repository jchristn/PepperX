namespace Test.Shared
{
    using System;

    /// <summary>
    /// Three container names a test filters among: two it keeps and one it leaves out.
    /// </summary>
    public sealed class ContainerTrio
    {
        #region Public-Members

        /// <summary>
        /// First kept container.
        /// </summary>
        public string A { get; }

        /// <summary>
        /// Second kept container.
        /// </summary>
        public string B { get; }

        /// <summary>
        /// The container left out.
        /// </summary>
        public string C { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="a">First kept container.</param>
        /// <param name="b">Second kept container.</param>
        /// <param name="c">The container left out.</param>
        /// <exception cref="ArgumentNullException">A name is null.</exception>
        public ContainerTrio(string a, string b, string c)
        {
            A = a ?? throw new ArgumentNullException(nameof(a));
            B = b ?? throw new ArgumentNullException(nameof(b));
            C = c ?? throw new ArgumentNullException(nameof(c));
        }

        #endregion
    }
}

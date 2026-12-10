namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Memory;

    /// <summary>
    /// A <see cref="MemoryStripeWork"/> for lock tests: running it appends its name to a shared list.
    /// </summary>
    internal sealed class RecordingWork : MemoryStripeWork
    {
        #region Private-Members

        private readonly List<string> _Ran;
        private readonly string _Name;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="ran">List the name is appended to when the work runs.</param>
        /// <param name="name">Name.</param>
        internal RecordingWork(List<string> ran, string name)
        {
            _Ran = ran ?? throw new ArgumentNullException(nameof(ran));
            _Name = name ?? throw new ArgumentNullException(nameof(name));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Append the name.
        /// </summary>
        internal override void Run()
        {
            lock (_Ran)
            {
                _Ran.Add(_Name);
            }
        }

        #endregion
    }
}

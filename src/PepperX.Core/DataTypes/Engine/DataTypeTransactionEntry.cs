namespace PepperX.Core.DataTypes.Engine
{
    using System;

    /// <summary>
    /// One queued command of a transaction and the context it runs in. Contexts may name different containers
    /// (RESP <c>SELECT</c> inside <c>MULTI</c>).
    /// </summary>
    public sealed class DataTypeTransactionEntry
    {
        #region Public-Members

        /// <summary>
        /// Context for this command.
        /// </summary>
        public DataTypeContext Context { get; }

        /// <summary>
        /// The parsed command.
        /// </summary>
        public DataTypeCommand Command { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="command">Command.</param>
        public DataTypeTransactionEntry(DataTypeContext context, DataTypeCommand command)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
            Command = command ?? throw new ArgumentNullException(nameof(command));
        }

        #endregion
    }
}

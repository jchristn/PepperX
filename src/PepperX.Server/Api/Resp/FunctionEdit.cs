namespace PepperX.Server.Api.Resp
{
    using System;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Scripting.Functions;

    /// <summary>
    /// What a <c>FUNCTION</c> command does to the libraries, and its reply.
    /// </summary>
    internal sealed class FunctionEdit
    {
        #region Internal-Members

        /// <summary>Reply after the change.</summary>
        internal CommandReply Reply { get; }

        /// <summary>Gives the catalog after the change. It can run more than once.</summary>
        internal Func<FunctionCatalog, FunctionCatalog> Apply { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <param name="apply">The change.</param>
        internal FunctionEdit(CommandReply reply, Func<FunctionCatalog, FunctionCatalog> apply)
        {
            Reply = reply ?? throw new ArgumentNullException(nameof(reply));
            Apply = apply ?? throw new ArgumentNullException(nameof(apply));
        }

        #endregion
    }
}

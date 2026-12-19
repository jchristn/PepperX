namespace PepperX.Core.Database.Postgresql
{
    using System;
    using Npgsql;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Reads bytes that stay in memory until the command has its reply, and counts them for the command's budget.
    /// </summary>
    internal static class HeldReaderExtensions
    {
        #region Private-Members

        // The array's header, and the row's share of objects and lists.
        private const int _RowSize = 64;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read a column. A loop that drops a page before it reads the next one calls <see cref="CommandBudget.ReleaseTo"/>.
        /// </summary>
        /// <param name="reader">Reader, on a row.</param>
        /// <param name="ordinal">Column.</param>
        /// <returns>Bytes.</returns>
        /// <exception cref="OperationCanceledException">A limit is reached.</exception>
        internal static byte[] GetHeldBytes(this NpgsqlDataReader reader, int ordinal)
        {
            byte[] bytes = (byte[])reader.GetValue(ordinal);
            CommandBudget.Hold(bytes.Length + _RowSize);
            return bytes;
        }

        #endregion
    }
}

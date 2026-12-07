namespace PepperX.Core.Memory
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.Memory.Engine;

    /// <summary>
    /// <c>DUMP</c> and <c>RESTORE</c> (<see cref="IDumpEngine"/>, D36) in Memory mode.
    /// </summary>
    public sealed partial class MemoryDataTypeEngine
    {
        #region Public-Methods-Dump

        /// <inheritdoc />
        public Task<DumpResult> DumpAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return new MemoryDumpOperations(_Core).DumpAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> RestoreAsync(DataTypeContext context, RestoreRequest request, CancellationToken token = default)
        {
            return new MemoryDumpOperations(_Core).RestoreAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        #endregion
    }
}

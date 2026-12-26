namespace PepperX.Core.Services
{
    using System;
    using System.Diagnostics;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Telemetry of the state kept for servers outside the cluster: their opens, locks, conflicts, and reclaims count like those of
    /// the controllers' own clients.
    /// </summary>
    public sealed partial class FileSystemApiService
    {
        #region Private-Members

        private const int _Granted = 200;
        private const int _BadRequest = 400;
        private const int _Conflicted = 409;
        private const int _Fenced = 412;
        private const int _TooMany = 429;
        private const int _Failed = 500;

        #endregion

        #region Private-Methods

        // The operation of a client that a call stands for, or null for the calls a server makes on its own.
        private static string? OperationOf(FileNfsStateOperationEnum operation)
        {
            switch (operation)
            {
                case FileNfsStateOperationEnum.AddOpen:
                    return "OPEN";
                case FileNfsStateOperationEnum.RemoveOpen:
                    return "CLOSE";
                case FileNfsStateOperationEnum.AcquireLock:
                    return "LOCK";
                case FileNfsStateOperationEnum.TestLock:
                    return "LOCKT";
                case FileNfsStateOperationEnum.SetLocks:
                    // What is left after an unlock.
                    return "LOCKU";
                default:
                    return null;
            }
        }

        private static async Task<FileNfsStateResult> RecordNfsAsync(FileNfsStateRequest request, Func<Task<FileNfsStateResult>> body)
        {
            string? operation = OperationOf(request.Operation);
            if (operation == null)
            {
                long asked = Stopwatch.GetTimestamp();
                FileNfsStateResult answer = await body().ConfigureAwait(false);
                // OpenNFS checks an NFS 4.0 open before it adds it. A refusal ends the OPEN; one that may go on is recorded then.
                if (request.Operation == FileNfsStateOperationEnum.CheckOpen && answer.Outcome == FileNfsStateOutcomeEnum.Conflict)
                    FileOperationTelemetry.Record(FileOperationTelemetry.Nfs, "OPEN", StatusOf(request.Operation, answer), Stopwatch.GetElapsedTime(asked));
                if (request.Operation == FileNfsStateOperationEnum.CanReclaimOpen || request.Operation == FileNfsStateOperationEnum.CanReclaimLock) FileStateTelemetry.RecordReclaim(answer.Value);
                return answer;
            }

            long started = Stopwatch.GetTimestamp();
            Activity? span = FileOperationTelemetry.Start(FileOperationTelemetry.Nfs, operation);
            int status = _Granted;
            Exception? error = null;
            try
            {
                FileNfsStateResult result = await body().ConfigureAwait(false);
                // A held range is the answer to LOCKT, not a refusal.
                if (request.Operation != FileNfsStateOperationEnum.TestLock) status = StatusOf(request.Operation, result);
                return result;
            }
            catch (Exception ex)
            {
                error = ex;
                status = StatusOf(ex);
                throw;
            }
            finally
            {
                // A change that came after a later one of the same item was recorded with that one.
                if (error is FileStateRefusedException refused && refused.Reason == FileStateRefusalEnum.Stale) span?.Dispose();
                else FileOperationTelemetry.Record(FileOperationTelemetry.Nfs, operation, status, Stopwatch.GetElapsedTime(started), span, error);
            }
        }

        private static int StatusOf(FileNfsStateOperationEnum operation, FileNfsStateResult result)
        {
            if (result.Outcome == FileNfsStateOutcomeEnum.LimitReached) return _TooMany;
            if (result.Outcome != FileNfsStateOutcomeEnum.Conflict) return _Granted;
            FileStateTelemetry.RecordConflict(FileOperationTelemetry.Nfs, operation == FileNfsStateOperationEnum.AcquireLock ? FileStateTelemetry.KindLock : result.Delegated ? FileStateTelemetry.KindDelegation : FileStateTelemetry.KindShare);
            return _Conflicted;
        }

        private static int StatusOf(Exception error)
        {
            if (error is PepperXException known) return known.StatusCode;
            if (error is FileStateRefusedException refused) return refused.Reason == FileStateRefusalEnum.Grace ? _Conflicted : _Fenced;
            return error is ArgumentException || error is OperationCanceledException ? _BadRequest : _Failed;
        }

        #endregion
    }
}

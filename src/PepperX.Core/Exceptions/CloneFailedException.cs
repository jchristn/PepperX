namespace PepperX.Core.Exceptions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// A clone that the caller waited for ended Failed (409 <c>CloneFailed</c>). The context holds the clone record under
    /// <c>Clone</c>.
    /// </summary>
    public class CloneFailedException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The clone's record, in state Failed.
        /// </summary>
        public CloneRecord Clone { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="clone">The failed clone's record.</param>
        public CloneFailedException(CloneRecord clone)
            : base(ApiErrorEnum.CloneFailed, 409, MessageOf(clone))
        {
            Clone = clone ?? throw new ArgumentNullException(nameof(clone));
            Context = new Dictionary<string, object> { ["Clone"] = clone };
        }

        #endregion

        #region Private-Methods

        private static string MessageOf(CloneRecord? clone)
        {
            if (clone == null) return "The clone failed.";
            string reason = String.IsNullOrWhiteSpace(clone.Error) ? "the copy did not finish" : clone.Error!.TrimEnd('.');
            return "The clone of snapshot '" + clone.SourceSnapshotName + "' into container '" + clone.ContainerName + "' failed: " + reason
                + ". Container '" + clone.ContainerName + "' holds a partial copy; delete it and clone again.";
        }

        #endregion
    }
}

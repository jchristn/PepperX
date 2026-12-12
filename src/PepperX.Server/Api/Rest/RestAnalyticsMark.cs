namespace PepperX.Server.Api.Rest
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// What a REST handler leaves in <c>HttpContextBase.Metadata</c> when it answered with a typed error, so the
    /// post-request analytics record carries the error kind (the <c>Error</c> of the JSON error body, such as
    /// <c>PreconditionFailed</c> or <c>NotFound</c>), as S3 records its error code. One shared instance per kind, so
    /// marking allocates nothing.
    /// </summary>
    internal sealed class RestAnalyticsMark
    {
        #region Internal-Members

        /// <summary>
        /// Error kind: the <see cref="ApiErrorEnum"/> name.
        /// </summary>
        internal readonly string ErrorKind;

        #endregion

        #region Private-Members

        private static readonly RestAnalyticsMark[] _Marks = Build();

        #endregion

        #region Constructors-and-Factories

        private RestAnalyticsMark(string errorKind)
        {
            ErrorKind = errorKind;
        }

        /// <summary>
        /// The mark of an error kind.
        /// </summary>
        /// <param name="error">Error.</param>
        /// <returns>The shared mark.</returns>
        internal static RestAnalyticsMark Of(ApiErrorEnum error)
        {
            int index = (int)error;
            if (index >= 0 && index < _Marks.Length) return _Marks[index];
            return new RestAnalyticsMark(error.ToString());
        }

        #endregion

        #region Private-Methods

        private static RestAnalyticsMark[] Build()
        {
            ApiErrorEnum[] values = (ApiErrorEnum[])Enum.GetValues(typeof(ApiErrorEnum));
            int max = 0;
            foreach (ApiErrorEnum value in values) max = Math.Max(max, (int)value);
            RestAnalyticsMark[] marks = new RestAnalyticsMark[max + 1];
            for (int i = 0; i < marks.Length; i++) marks[i] = new RestAnalyticsMark(((ApiErrorEnum)i).ToString());
            return marks;
        }

        #endregion
    }
}

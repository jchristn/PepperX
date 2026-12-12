namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// Part-aware reads (S14): the <c>partNumber</c> query parameter of <c>GetObject</c> and <c>HeadObject</c>, and the
    /// bytes it selects from an object's part layout (<c>ObjectAttributes.PartSizes</c>, recorded by
    /// <c>CompleteMultipartUpload</c>). An object without a layout (a single <c>PutObject</c>, a <c>CopyObject</c>, or a
    /// multipart object completed before the layout was recorded) is one part: <c>partNumber=1</c> is the whole object,
    /// and any other number is not satisfiable (<c>416 InvalidPartNumber</c>).
    /// </summary>
    public static class S3PartNumber
    {
        #region Public-Members

        /// <summary>
        /// The query parameter's name, as Amazon S3 documents it. <see cref="TryGetRequested"/> also accepts
        /// <c>partnumber</c> and <c>PartNumber</c>, as S3Server does.
        /// </summary>
        public const string QueryParameter = "partNumber";

        /// <summary>
        /// The smallest part number.
        /// </summary>
        public const int Min = 1;

        /// <summary>
        /// The largest part number (Amazon S3's limit on parts in an upload).
        /// </summary>
        public const int Max = 10000;

        /// <summary>
        /// The error code for a part number past the object's last part (HTTP <c>416</c>).
        /// </summary>
        public const string InvalidPartNumberCode = "InvalidPartNumber";

        /// <summary>
        /// The message Amazon S3 sends with <see cref="InvalidPartNumberCode"/>.
        /// </summary>
        public const string InvalidPartNumberMessage = "The requested partnumber is not satisfiable";

        /// <summary>
        /// The message for a request that carries both <c>partNumber</c> and a <c>Range</c> header
        /// (<c>400 InvalidRequest</c>).
        /// </summary>
        public const string RangeConflictMessage = "Cannot specify both Range header and partNumber query parameter";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find the <c>partNumber</c> parameter in a parsed query (<see cref="S3Operations.ParseQuery"/>), under any of
        /// the spellings S3Server accepts (<c>partNumber</c>, <c>partnumber</c>, <c>PartNumber</c>).
        /// </summary>
        /// <param name="query">Query parameters, names and values decoded.</param>
        /// <param name="raw">The value as sent, or null when the parameter is absent.</param>
        /// <returns>True when the parameter is present, whatever its value.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
        public static bool TryGetRequested(IReadOnlyDictionary<string, string> query, out string? raw)
        {
            ArgumentNullException.ThrowIfNull(query);
            foreach (string name in new[] { QueryParameter, "partnumber", "PartNumber" })
            {
                string? value;
                if (query.TryGetValue(name, out value))
                {
                    raw = value;
                    return true;
                }
            }

            raw = null;
            return false;
        }

        /// <summary>
        /// Parse a part number: a decimal integer from <see cref="Min"/> to <see cref="Max"/>, no sign, no spaces.
        /// </summary>
        /// <param name="raw">The value as sent.</param>
        /// <param name="partNumber">The part number, or zero when the value is not one.</param>
        /// <returns>True when the value is a valid part number.</returns>
        public static bool TryParse(string? raw, out int partNumber)
        {
            partNumber = 0;
            if (String.IsNullOrEmpty(raw)) return false;
            int value;
            if (!Int32.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value)) return false;
            if (value < Min || value > Max) return false;
            partNumber = value;
            return true;
        }

        /// <summary>
        /// The number of parts an object reports in <c>x-amz-mp-parts-count</c>: the length of its part layout, or zero
        /// for an object without one.
        /// </summary>
        /// <param name="partSizes">The part layout, or null.</param>
        /// <param name="objectSize">The object's size, which a valid layout sums to.</param>
        /// <returns>The parts count, or zero.</returns>
        public static int PartsCount(IReadOnlyList<long>? partSizes, long objectSize)
        {
            return IsValidLayout(partSizes, objectSize) ? partSizes!.Count : 0;
        }

        /// <summary>
        /// The bytes of a part. A layout that does not sum to the object's size is ignored (the object is then one
        /// part), so a damaged layout can never address bytes outside the object.
        /// </summary>
        /// <param name="partSizes">The object's part layout, or null for a single-part object.</param>
        /// <param name="objectSize">The object's size in bytes.</param>
        /// <param name="partNumber">The requested part number.</param>
        /// <returns>The part's range, or null when the object has no such part (<c>416 InvalidPartNumber</c>).</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="objectSize"/> is negative.</exception>
        public static S3PartRange? Resolve(IReadOnlyList<long>? partSizes, long objectSize, int partNumber)
        {
            if (objectSize < 0) throw new ArgumentOutOfRangeException(nameof(objectSize));
            if (partNumber < Min) return null;

            if (!IsValidLayout(partSizes, objectSize))
            {
                if (partNumber != 1) return null;
                return new S3PartRange(1, 0, objectSize, objectSize, 0);
            }

            if (partNumber > partSizes!.Count) return null;
            long start = 0;
            for (int i = 0; i < partNumber - 1; i++) start += partSizes[i];
            return new S3PartRange(partNumber, start, partSizes[partNumber - 1], objectSize, partSizes.Count);
        }

        #endregion

        #region Private-Methods

        private static bool IsValidLayout(IReadOnlyList<long>? partSizes, long objectSize)
        {
            if (partSizes == null || partSizes.Count == 0) return false;
            long sum = 0;
            foreach (long size in partSizes)
            {
                if (size < 0) return false;
                sum += size;
            }

            return sum == objectSize;
        }

        #endregion
    }
}

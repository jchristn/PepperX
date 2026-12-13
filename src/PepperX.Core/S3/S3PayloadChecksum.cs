namespace PepperX.Core.S3
{
    using System;
    using System.IO;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The flexible checksum one upload is checked against or stamped with (S10 in <c>S3_IMPROVEMENTS_PLAN.md</c>): its
    /// algorithm, where the expected value comes from (an <c>x-amz-checksum-&lt;algorithm&gt;</c> header, a trailer of an
    /// <c>aws-chunked</c> body, or nowhere when the node computes the checksum itself), and, once the body has ended, the
    /// value computed over the bytes received. <see cref="Wrap"/> gives the stream that hashes the body as it is read and
    /// refuses a mismatch from the read that reaches its end, before anything is committed. One instance per upload; not
    /// thread-safe.
    /// </summary>
    public sealed class S3PayloadChecksum
    {
        #region Public-Members

        /// <summary>
        /// The algorithm. Never <see cref="S3ChecksumAlgorithmEnum.None"/>.
        /// </summary>
        public S3ChecksumAlgorithmEnum Algorithm { get; }

        /// <summary>
        /// Where the expected value comes from: the header name (<c>x-amz-checksum-crc32</c>), or null when the checksum
        /// is computed and nothing is compared.
        /// </summary>
        public string? ExpectedName { get; }

        /// <summary>
        /// True when the expected value is a trailer of an <c>aws-chunked</c> body, read when the body ends.
        /// </summary>
        public bool IsTrailer { get; }

        /// <summary>
        /// True when the client sent a value to compare (as a header or a trailer).
        /// </summary>
        public bool IsVerified
        {
            get
            {
                return _Expected != null;
            }
        }

        /// <summary>
        /// The base64 checksum of the bytes received, set once the body has ended (and matched the expected value, if
        /// any). Null before.
        /// </summary>
        public string? Value { get; private set; } = null;

        /// <summary>
        /// What the end of the body decided, as an <see cref="S3TelemetryLabels"/> checksum outcome (S25):
        /// <c>verified</c> (the value sent matched), <c>computed</c> (no value sent; one was computed), <c>mismatch</c>,
        /// or <c>invalid</c> (the expected value was missing or malformed). Null until the body has ended.
        /// </summary>
        public string? Outcome { get; private set; } = null;

        #endregion

        #region Private-Members

        private readonly Func<string?>? _Expected;

        #endregion

        #region Constructors-and-Factories

        private S3PayloadChecksum(S3ChecksumAlgorithmEnum algorithm, string? expectedName, bool isTrailer, Func<string?>? expected)
        {
            if (algorithm == S3ChecksumAlgorithmEnum.None || !Enum.IsDefined(algorithm)) throw new ArgumentException("No checksum algorithm " + algorithm + ".", nameof(algorithm));
            Algorithm = algorithm;
            ExpectedName = expectedName;
            IsTrailer = isTrailer;
            _Expected = expected;
        }

        /// <summary>
        /// A checksum the node computes over the body and stores, with nothing to compare (D6's default, or
        /// <c>CopyObject</c> with <c>x-amz-checksum-algorithm</c>).
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <returns>The checksum request.</returns>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is <see cref="S3ChecksumAlgorithmEnum.None"/>.</exception>
        public static S3PayloadChecksum Compute(S3ChecksumAlgorithmEnum algorithm)
        {
            return new S3PayloadChecksum(algorithm, null, false, null);
        }

        /// <summary>
        /// A checksum the client sent in an <c>x-amz-checksum-&lt;algorithm&gt;</c> header. The value is checked for form
        /// here, before the body is read.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <param name="value">The header value.</param>
        /// <returns>The checksum request.</returns>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is <see cref="S3ChecksumAlgorithmEnum.None"/>.</exception>
        /// <exception cref="InvalidChecksumException">The value is not base64 of the algorithm's digest length.</exception>
        public static S3PayloadChecksum FromHeader(S3ChecksumAlgorithmEnum algorithm, string? value)
        {
            string name = S3ChecksumAlgorithm.HeaderName(algorithm);
            string? trimmed = value?.Trim();
            if (!S3ChecksumAlgorithm.IsWellFormed(algorithm, trimmed)) throw new InvalidChecksumException("Value for " + name + " header is invalid.");
            return new S3PayloadChecksum(algorithm, name, false, () => trimmed);
        }

        /// <summary>
        /// A checksum the client sends as a trailer of an <c>aws-chunked</c> body (named by <c>x-amz-trailer</c>). The
        /// value is read from <paramref name="decoder"/>'s trailers when the body ends.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <param name="decoder">The body's decoder, which parses the trailer.</param>
        /// <returns>The checksum request.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="decoder"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is <see cref="S3ChecksumAlgorithmEnum.None"/>.</exception>
        public static S3PayloadChecksum FromTrailer(S3ChecksumAlgorithmEnum algorithm, AwsChunkedStream decoder)
        {
            ArgumentNullException.ThrowIfNull(decoder);
            string name = S3ChecksumAlgorithm.HeaderName(algorithm);
            return new S3PayloadChecksum(algorithm, name, true, () =>
            {
                string? value;
                return decoder.Trailers.TryGetValue(name, out value) ? value : null;
            });
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A read-only stream over <paramref name="source"/> that hashes the body as it is read. The read that reaches
        /// the end compares the expected value (if any), sets <see cref="Value"/>, and calls
        /// <paramref name="completed"/>; a mismatch throws <see cref="ChecksumMismatchException"/> there instead, and a
        /// missing or malformed trailer <see cref="InvalidChecksumException"/>. Does not dispose the source.
        /// </summary>
        /// <param name="source">The body, already decoded from any <c>aws-chunked</c> framing.</param>
        /// <param name="completed">Called with the base64 checksum once the body has ended and matched, before that read
        /// returns, so a storage driver that writes its header after reading the payload records it. Null for none.</param>
        /// <returns>The hashing stream. The caller disposes it.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
        public Stream Wrap(Stream source, Action<string>? completed = null)
        {
            ArgumentNullException.ThrowIfNull(source);
            return new S3ChecksumStream(source, this, completed);
        }

        /// <summary>
        /// The algorithm as the object model stores it.
        /// </summary>
        /// <returns>The stored algorithm.</returns>
        public ChecksumAlgorithmEnum StoredAlgorithm()
        {
            return S3ChecksumAlgorithm.ToStored(Algorithm);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Check the computed value against the expected one, and record it. Called once, at the end of the body.
        /// </summary>
        /// <param name="computed">The base64 checksum of the bytes received.</param>
        internal void Complete(string computed)
        {
            if (_Expected != null)
            {
                string? expected = _Expected()?.Trim();
                if (expected == null)
                {
                    Outcome = S3TelemetryLabels.ChecksumInvalid;
                    throw new MalformedTrailerException();
                }

                if (!S3ChecksumAlgorithm.IsWellFormed(Algorithm, expected))
                {
                    Outcome = S3TelemetryLabels.ChecksumInvalid;
                    throw new InvalidChecksumException("Value for " + ExpectedName + (IsTrailer ? " trailing header" : " header") + " is invalid.");
                }

                if (!Convert.FromBase64String(expected).AsSpan().SequenceEqual(Convert.FromBase64String(computed)))
                {
                    Outcome = S3TelemetryLabels.ChecksumMismatch;
                    throw new ChecksumMismatchException(MismatchMessage(Algorithm));
                }
            }

            Outcome = _Expected != null ? S3TelemetryLabels.ChecksumVerified : S3TelemetryLabels.ChecksumComputed;
            Value = computed;
        }

        /// <summary>
        /// Amazon S3's message for a mismatch: "The CRC32 you specified did not match the calculated checksum."
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <returns>The message.</returns>
        internal static string MismatchMessage(S3ChecksumAlgorithmEnum algorithm)
        {
            return "The " + S3ChecksumAlgorithm.Name(algorithm) + " you specified did not match the calculated checksum.";
        }

        /// <summary>
        /// Amazon S3's message for a whole-object checksum header on <c>CompleteMultipartUpload</c> that does not match
        /// the object's checksum, which names the algorithm in lower case (probe MPC-7): "The crc32 you specified did
        /// not match the calculated checksum."
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <returns>The message.</returns>
        internal static string CompleteMismatchMessage(S3ChecksumAlgorithmEnum algorithm)
        {
            return "The " + S3ChecksumAlgorithm.Name(algorithm).ToLowerInvariant() + " you specified did not match the calculated checksum.";
        }

        #endregion
    }
}

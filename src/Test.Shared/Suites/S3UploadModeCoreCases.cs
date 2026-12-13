namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;
    using PepperX.Core.S3;
    using Test.Shared.Suites.Warden;
    using Touchstone.Core;

    /// <summary>
    /// The upload modes current SDKs use (S05 in <c>S3_IMPROVEMENTS_PLAN.md</c>), in <c>PepperX.Core.S3</c> without a
    /// server: the table of <c>x-amz-content-sha256</c> modes, the trailer after the terminal chunk, the
    /// <c>x-amz-decoded-content-length</c> check, the completion hook S10 uses, and the <c>Content-Encoding</c> without
    /// <c>aws-chunked</c>. Part of <see cref="S3CoreSuite"/>.
    /// </summary>
    public static class S3UploadModeCoreCases
    {
        private const string SuiteId = "S3Core";

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Test cases.</returns>
        public static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "PayloadModes", "S3PayloadMode classifies every x-amz-content-sha256 value and parses x-amz-decoded-content-length", _ => PayloadModesAsync()),
                new TestCaseDescriptor(SuiteId, "ChunkedTrailer", "The trailer after the terminal chunk is read and exposed, signed or not, whole or trickled; a broken trailer is refused", ct => ChunkedTrailerAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChunkedTrailerBareLf", "Trailer lines that end in a bare LF (MinIO mc cp --checksum) are read like CRLF ones, with or without the final empty line, mixed with CRLF, and with a trailer signature; chunk headers and the CRLF after chunk data stay strict", ct => ChunkedTrailerBareLfAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChunkedDecodedLength", "A decoded length other than x-amz-decoded-content-length throws AwsChunkedLengthMismatchException, short or long", ct => ChunkedDecodedLengthAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChunkedCompleting", "The Completing hook runs once after the trailer and before the end, and its exception refuses the body", ct => ChunkedCompletingAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ContentEncodingWithoutAwsChunked", "WithoutAwsChunked removes aws-chunked from Content-Encoding and keeps the other codings", _ => ContentEncodingAsync())
            };
        }

        private static Task PayloadModesAsync()
        {
            Check.Equal(S3PayloadModeEnum.Signed, S3PayloadMode.Parse(null), "absent");
            Check.Equal(S3PayloadModeEnum.Signed, S3PayloadMode.Parse("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"), "hex digest");
            Check.Equal(S3PayloadModeEnum.Unsigned, S3PayloadMode.Parse("UNSIGNED-PAYLOAD"), "unsigned");
            Check.Equal(S3PayloadModeEnum.StreamingSigned, S3PayloadMode.Parse("STREAMING-AWS4-HMAC-SHA256-PAYLOAD"), "signed streaming");
            Check.Equal(S3PayloadModeEnum.StreamingSignedTrailer, S3PayloadMode.Parse("STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER"), "signed streaming with a trailer");
            Check.Equal(S3PayloadModeEnum.StreamingUnsignedTrailer, S3PayloadMode.Parse("STREAMING-UNSIGNED-PAYLOAD-TRAILER"), "unsigned streaming with a trailer");
            Check.Equal(S3PayloadModeEnum.StreamingSigV4a, S3PayloadMode.Parse("STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD"), "SigV4a streaming");
            Check.Equal(S3PayloadModeEnum.StreamingSigV4a, S3PayloadMode.Parse("STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD-TRAILER"), "SigV4a streaming with a trailer");
            Check.Equal(S3PayloadModeEnum.StreamingUnknown, S3PayloadMode.Parse("STREAMING-SOMETHING-ELSE"), "another STREAMING- value");
            Check.Equal(S3PayloadModeEnum.StreamingUnknown, S3PayloadMode.Parse("streaming-unsigned-payload-trailer"), "the modes are matched exactly, as the signature check does");
            Check.Equal(S3PayloadModeEnum.Invalid, S3PayloadMode.Parse("not-a-hash"), "neither a digest nor a mode");

            foreach (S3PayloadModeEnum mode in Enum.GetValues<S3PayloadModeEnum>())
            {
                bool streaming = mode == S3PayloadModeEnum.StreamingSigned || mode == S3PayloadModeEnum.StreamingSignedTrailer || mode == S3PayloadModeEnum.StreamingUnsignedTrailer
                    || mode == S3PayloadModeEnum.StreamingSigV4a || mode == S3PayloadModeEnum.StreamingUnknown;
                Check.Equal(streaming, S3PayloadMode.IsStreaming(mode), mode + " streaming");
                Check.Equal(streaming && mode != S3PayloadModeEnum.StreamingSigV4a && mode != S3PayloadModeEnum.StreamingUnknown, S3PayloadMode.IsSupportedStreaming(mode), mode + " supported");
                Check.Equal(mode == S3PayloadModeEnum.StreamingSignedTrailer || mode == S3PayloadModeEnum.StreamingUnsignedTrailer, S3PayloadMode.HasTrailer(mode), mode + " trailer");
            }

            long? length;
            Check.True(S3PayloadMode.TryParseDecodedContentLength(null, out length) && length == null, "absent is fine");
            Check.True(S3PayloadMode.TryParseDecodedContentLength("0", out length) && length == 0, "zero");
            Check.True(S3PayloadMode.TryParseDecodedContentLength(" 3145728 ", out length) && length == 3145728, "trimmed");
            Check.False(S3PayloadMode.TryParseDecodedContentLength("-1", out length), "negative");
            Check.False(S3PayloadMode.TryParseDecodedContentLength("1e3", out length), "not decimal");
            Check.False(S3PayloadMode.TryParseDecodedContentLength("", out length), "empty");
            Check.False(S3PayloadMode.TryParseDecodedContentLength("99999999999999999999", out length), "out of range");
            return Task.CompletedTask;
        }

        private static async Task ChunkedTrailerAsync(CancellationToken ct)
        {
            byte[] payload = new byte[20000];
            new Random(20000).NextBytes(payload);
            string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, payload);
            string signature = new string('c', 64);

            // STREAMING-UNSIGNED-PAYLOAD-TRAILER, as aws s3 cp sends it.
            string unsigned = "x-amz-checksum-crc32:" + crc + "\r\n\r\n";
            foreach (int trickle in new int[] { 0, 1, 5 })
            {
                using (AwsChunkedStream decoder = Decoder(Frame(payload, 8192, null, unsigned), trickle, null))
                {
                    Check.Equal(0, decoder.Trailers.Count, "no trailer before the end");
                    byte[] decoded = await ReadAllAsync(decoder, ct).ConfigureAwait(false);
                    Check.True(decoded.AsSpan().SequenceEqual(payload), "unsigned trailer body, trickle " + trickle);
                    Check.True(decoder.IsComplete, "complete");
                    Check.Equal(1, decoder.Trailers.Count, "one trailer field");
                    Check.Equal(crc, decoder.Trailers["x-amz-checksum-crc32"], "the checksum, trickle " + trickle);
                    Check.True(decoder.TrailerSignature == null, "no trailer signature");
                    Check.Equal((long)payload.Length, decoder.DecodedLength, "decoded length");
                }
            }

            // STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER, as AWSSDK.S3 sends it over HTTP: the field name in another case
            // is lowercased, and the trailer signature is kept apart.
            string signedTrailer = "X-Amz-Checksum-CRC32:" + crc + "\r\nx-amz-trailer-signature:" + new string('d', 64) + "\r\n\r\n";
            using (AwsChunkedStream decoder = Decoder(Frame(payload, 8192, ";chunk-signature=" + signature, signedTrailer), 0, payload.Length))
            {
                Check.True((await ReadAllAsync(decoder, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(payload), "signed trailer body");
                Check.Equal(crc, decoder.Trailers["x-amz-checksum-crc32"], "the checksum by its lowercase name");
                Check.False(decoder.Trailers.ContainsKey(AwsChunkedStream.TrailerSignatureName), "the signature is not a trailer field");
                Check.Equal(new string('d', 64), decoder.TrailerSignature, "the trailer signature");
            }

            // No trailer, and the lenient ends: right after the terminal chunk, and after the last field.
            using (AwsChunkedStream decoder = Decoder(Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\n\r\n"), 0, 3))
            {
                Check.Equal("abc", Encoding.ASCII.GetString(await ReadAllAsync(decoder, ct).ConfigureAwait(false)), "no trailer");
                Check.Equal(0, decoder.Trailers.Count, "no fields");
            }

            using (AwsChunkedStream decoder = Decoder(Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\n"), 0, 3))
            {
                Check.Equal("abc", Encoding.ASCII.GetString(await ReadAllAsync(decoder, ct).ConfigureAwait(false)), "ends after the terminal chunk");
                Check.True(decoder.IsComplete, "complete without the final line");
            }

            using (AwsChunkedStream decoder = Decoder(Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\nx-amz-checksum-crc32:" + crc + "\r\n"), 0, 3))
            {
                await ReadAllAsync(decoder, ct).ConfigureAwait(false);
                Check.Equal(crc, decoder.Trailers["x-amz-checksum-crc32"], "a trailer without the final empty line");
            }

            // Broken trailers.
            string[] broken = new string[]
            {
                "3\r\nabc\r\n0\r\nno-colon-here\r\n\r\n",
                "3\r\nabc\r\n0\r\n:value\r\n\r\n",
                "3\r\nabc\r\n0\r\nbad name:value\r\n\r\n",
                "3\r\nabc\r\n0\r\nx-amz-checksum-crc32:a\nx\r\n\r\n",
                "3\r\nabc\r\n0\r\nx-amz-checksum-crc32:a\r\nx-amz-checksum-crc32:b\r\n\r\n",
                "3\r\nabc\r\n0\r\nx-amz-trailer-signature:a\r\nx-amz-trailer-signature:b\r\n\r\n",
                "3\r\nabc\r\n0\r\nx-amz-checksum-crc32:" + new string('a', 5000) + "\r\n\r\n",
                "3\r\nabc\r\n0\r\n" + Fields(AwsChunkedStream.MaxTrailerFields + 1) + "\r\n"
            };

            foreach (string body in broken)
            {
                await ExpectAsync<AwsChunkedFormatException>(Encoding.ASCII.GetBytes(body), null, Label(body), ct).ConfigureAwait(false);
            }

            await ExpectAsync<AwsChunkedTruncatedException>(Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\nx-amz-checksum-crc32:AAAA"), null, "cut inside a trailer line", ct).ConfigureAwait(false);
            await ExpectAsync<AwsChunkedTruncatedException>(Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\nx-amz-checksum-crc32:AAAA\r"), null, "cut inside a trailer CRLF", ct).ConfigureAwait(false);

            using (AwsChunkedStream decoder = Decoder(Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\n" + Fields(AwsChunkedStream.MaxTrailerFields) + "\r\n"), 0, 3))
            {
                await ReadAllAsync(decoder, ct).ConfigureAwait(false);
                Check.Equal(AwsChunkedStream.MaxTrailerFields, decoder.Trailers.Count, "the most fields accepted");
            }
        }

        private static async Task ChunkedTrailerBareLfAsync(CancellationToken ct)
        {
            byte[] payload = Encoding.ASCII.GetBytes("abc");
            string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, payload);
            string[] accepted = new string[]
            {
                "3\r\nabc\r\n0\r\nx-amz-checksum-crc32:" + crc + "\n\n",
                "3\r\nabc\r\n0\r\nx-amz-checksum-crc32:" + crc + "\n",
                "3\r\nabc\r\n0\r\nx-amz-checksum-crc32:" + crc + "\n\r\n",
                "3\r\nabc\r\n0\r\nx-amz-checksum-crc32:" + crc + "\r\n\n"
            };

            foreach (string body in accepted)
            {
                using (AwsChunkedStream decoder = Decoder(Encoding.ASCII.GetBytes(body), 0, 3))
                {
                    Check.Equal("abc", Encoding.ASCII.GetString(await ReadAllAsync(decoder, ct).ConfigureAwait(false)), Label(body) + ": payload");
                    Check.Equal(crc, decoder.Trailers["x-amz-checksum-crc32"], Label(body) + ": checksum field");
                    Check.True(decoder.IsComplete, Label(body) + ": complete");
                }
            }

            using (AwsChunkedStream decoder = Decoder(Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\n\n"), 0, 3))
            {
                await ReadAllAsync(decoder, ct).ConfigureAwait(false);
                Check.Equal(0, decoder.Trailers.Count, "a bare LF after the terminal chunk ends an empty trailer");
            }

            using (AwsChunkedStream decoder = Decoder(Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\nx-amz-checksum-crc32:" + crc + "\nx-amz-trailer-signature:" + new string('d', 64) + "\n\n"), 0, 3))
            {
                await ReadAllAsync(decoder, ct).ConfigureAwait(false);
                Check.Equal(crc, decoder.Trailers["x-amz-checksum-crc32"], "LF lines with a trailer signature: checksum");
                Check.Equal(new string('d', 64), decoder.TrailerSignature, "LF lines with a trailer signature: signature");
            }

            // The leniency is for trailer lines only.
            await ExpectAsync<AwsChunkedFormatException>(Encoding.ASCII.GetBytes("3\nabc\r\n0\r\n\r\n"), null, "a chunk header ending in LF", ct).ConfigureAwait(false);
            await ExpectAsync<AwsChunkedFormatException>(Encoding.ASCII.GetBytes("3\r\nabc\n0\r\n\r\n"), null, "chunk data followed by LF", ct).ConfigureAwait(false);
            await ExpectAsync<AwsChunkedFormatException>(Encoding.ASCII.GetBytes("3\r\nabc\r\n0\n\r\n"), null, "a terminal chunk header ending in LF", ct).ConfigureAwait(false);
        }

        private static async Task ChunkedDecodedLengthAsync(CancellationToken ct)
        {
            byte[] payload = Encoding.ASCII.GetBytes("hello, decoded length");
            byte[] framed = Frame(payload, 5, null, "x-amz-checksum-crc32:AAAAAA==\r\n\r\n");

            using (AwsChunkedStream decoder = Decoder(framed, 0, payload.Length))
            {
                Check.True((await ReadAllAsync(decoder, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(payload), "the declared length decodes");
                Check.Equal((long?)payload.Length, decoder.ExpectedDecodedLength, "expected length kept");
            }

            await ExpectAsync<AwsChunkedLengthMismatchException>(framed, payload.Length + 1, "declared longer than the body", ct).ConfigureAwait(false);
            await ExpectAsync<AwsChunkedLengthMismatchException>(framed, payload.Length - 1, "declared shorter than the body", ct).ConfigureAwait(false);
            await ExpectAsync<AwsChunkedLengthMismatchException>(framed, 0, "declared empty", ct).ConfigureAwait(false);
            await ExpectAsync<AwsChunkedLengthMismatchException>(Encoding.ASCII.GetBytes("0\r\n\r\n"), 1, "an empty body declared as one byte", ct).ConfigureAwait(false);

            // A long body is refused as soon as it passes the declared length, before the rest is read.
            using (MemoryStream source = new MemoryStream(Frame(new byte[100000], 8192, null, null), false))
            using (AwsChunkedStream decoder = new AwsChunkedStream(source, 10000))
            {
                Exception? caught = null;
                try
                {
                    await ReadAllAsync(decoder, ct).ConfigureAwait(false);
                }
                catch (AwsChunkedLengthMismatchException ex)
                {
                    caught = ex;
                }

                Check.True(caught != null, "refused");
                Check.True(source.Position < source.Length / 2, "stopped early, at " + source.Position + " of " + source.Length);
                Check.Throws<AwsChunkedLengthMismatchException>(() => decoder.ReadByte(), "a refused body stays refused");
            }

            Check.True(new AwsChunkedLengthMismatchException("x") is AwsChunkedFormatException, "a framing error too");
            Check.Equal(400, new AwsChunkedLengthMismatchException("x").StatusCode, "maps to 400");
            Check.Throws<ArgumentOutOfRangeException>(() => new AwsChunkedStream(new MemoryStream(), -1), "a negative expected length");
        }

        private static async Task ChunkedCompletingAsync(CancellationToken ct)
        {
            byte[] payload = Encoding.ASCII.GetBytes("completing hook");
            string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, payload);
            byte[] framed = Frame(payload, 4, null, "x-amz-checksum-crc32:" + crc + "\r\n\r\n");

            int calls = 0;
            string? seen = null;
            long seenLength = -1;
            using (AwsChunkedStream decoder = Decoder(framed, 0, payload.Length))
            {
                decoder.Completing = (d, token) =>
                {
                    calls++;
                    seen = d.Trailers["x-amz-checksum-crc32"];
                    seenLength = d.DecodedLength;
                    Check.False(d.IsComplete, "not complete while the hook runs");
                    return Task.CompletedTask;
                };
                await ReadAllAsync(decoder, ct).ConfigureAwait(false);
                byte[] buffer = new byte[8];
                Check.Equal(0, await decoder.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false), "end stays end");
                Check.True(decoder.IsComplete, "complete after the hook");
            }

            Check.Equal(1, calls, "the hook runs once");
            Check.Equal(crc, seen, "the hook sees the trailer");
            Check.Equal((long)payload.Length, seenLength, "the hook sees the decoded length");

            // A hook that refuses (as S10 does on a checksum mismatch) fails the read that would end the body, and every
            // later read.
            using (AwsChunkedStream decoder = Decoder(framed, 0, payload.Length))
            {
                decoder.Completing = (d, token) => throw new InvalidDataException("checksum mismatch");
                Exception? caught = null;
                try
                {
                    await ReadAllAsync(decoder, ct).ConfigureAwait(false);
                }
                catch (InvalidDataException ex)
                {
                    caught = ex;
                }

                Check.True(caught != null, "the hook's exception is thrown from the read");
                Check.False(decoder.IsComplete, "not complete");
                Check.Throws<InvalidDataException>(() => decoder.ReadByte(), "and from every later read");
            }

            // A length mismatch is found before the hook runs.
            using (AwsChunkedStream decoder = Decoder(framed, 0, payload.Length + 1))
            {
                bool ran = false;
                decoder.Completing = (d, token) =>
                {
                    ran = true;
                    return Task.CompletedTask;
                };
                Exception? caught = null;
                try
                {
                    await ReadAllAsync(decoder, ct).ConfigureAwait(false);
                }
                catch (AwsChunkedLengthMismatchException ex)
                {
                    caught = ex;
                }

                Check.True(caught != null, "length mismatch");
                Check.False(ran, "the hook does not run on a refused body");
            }
        }

        private static Task ContentEncodingAsync()
        {
            Check.True(AwsChunkedStream.WithoutAwsChunked(null) == null, "absent");
            Check.True(AwsChunkedStream.WithoutAwsChunked("aws-chunked") == null, "only aws-chunked");
            Check.True(AwsChunkedStream.WithoutAwsChunked("AWS-CHUNKED") == null, "any case");
            Check.Equal("gzip", AwsChunkedStream.WithoutAwsChunked("aws-chunked, gzip"), "aws-chunked first");
            Check.Equal("gzip", AwsChunkedStream.WithoutAwsChunked("gzip,aws-chunked"), "aws-chunked last");
            Check.Equal("gzip,br", AwsChunkedStream.WithoutAwsChunked("gzip, aws-chunked, br"), "aws-chunked between");
            Check.Equal("gzip", AwsChunkedStream.WithoutAwsChunked("gzip"), "no aws-chunked");
            Check.True(AwsChunkedStream.WithoutAwsChunked(" , ") == null, "empty codings");
            return Task.CompletedTask;
        }

        private static string Fields(int count)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < count; i++) sb.Append("x-field-" + i + ":v\r\n");
            return sb.ToString();
        }

        private static string Label(string body)
        {
            string shown = body.Replace("\r", "\\r").Replace("\n", "\\n");
            return shown.Length > 60 ? shown.Substring(0, 60) + "..." : shown;
        }

        private static byte[] Frame(byte[] payload, int chunkSize, string? extension, string? trailer)
        {
            using (MemoryStream output = new MemoryStream())
            {
                int offset = 0;
                while (offset < payload.Length)
                {
                    int size = Math.Min(chunkSize, payload.Length - offset);
                    Ascii(output, size.ToString("x") + (extension ?? String.Empty) + "\r\n");
                    output.Write(payload, offset, size);
                    Ascii(output, "\r\n");
                    offset += size;
                }

                Ascii(output, "0" + (extension ?? String.Empty) + "\r\n");
                Ascii(output, trailer ?? "\r\n");
                return output.ToArray();
            }
        }

        private static void Ascii(MemoryStream output, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            output.Write(bytes, 0, bytes.Length);
        }

        private static AwsChunkedStream Decoder(byte[] framed, int trickle, long? expected)
        {
            Stream source = trickle > 0 ? new TrickleStream(framed, trickle) : new MemoryStream(framed, false);
            return new AwsChunkedStream(source, expected);
        }

        private static async Task<byte[]> ReadAllAsync(AwsChunkedStream decoder, CancellationToken ct)
        {
            using (MemoryStream output = new MemoryStream())
            {
                await decoder.CopyToAsync(output, 4096, ct).ConfigureAwait(false);
                return output.ToArray();
            }
        }

        private static async Task ExpectAsync<T>(byte[] framed, long? expected, string label, CancellationToken ct) where T : Exception
        {
            Exception? caught = null;
            try
            {
                using (AwsChunkedStream decoder = Decoder(framed, 0, expected))
                {
                    await ReadAllAsync(decoder, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                caught = ex;
            }

            Check.True(caught != null, label + ": expected " + typeof(T).Name + ", nothing thrown");
            Check.Equal(typeof(T).Name, caught!.GetType().Name, label + ": " + caught.Message);
        }
    }
}

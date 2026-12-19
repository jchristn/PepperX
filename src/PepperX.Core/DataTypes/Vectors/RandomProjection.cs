namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Buffers.Binary;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// The dimension reduction of <c>VADD ... REDUCE</c>, exactly as Redis 8.12.1 builds and applies it
    /// (<c>createProjectionMatrix</c> and <c>applyProjection</c> in <c>vset.c</c>). Despite the option's name the
    /// matrix is not random: entry <c>(i, j)</c> is <c>+1</c> when <c>popcount(i &amp; j)</c> is even and <c>-1</c>
    /// otherwise (a Hadamard sign pattern), scaled by <c>1 / sqrt(input dimension)</c>. It is therefore a pure
    /// function of the two dimensions, the same on every node and in Redis, so PepperX stores only the dimensions
    /// and computes the entries when needed. Redis also saves the matrix in its RDB, which
    /// <see cref="FromBytes"/> accepts.
    /// </summary>
    public sealed class RandomProjection
    {
        #region Public-Members

        /// <summary>
        /// Input dimension (what <c>VADD</c> receives; <c>VINFO projection-input-dim</c>).
        /// </summary>
        public int InputDimension { get; }

        /// <summary>
        /// Output dimension (the set's vector dimension).
        /// </summary>
        public int OutputDimension { get; }

        /// <summary>
        /// The matrix, row-major, <see cref="OutputDimension"/> rows of <see cref="InputDimension"/> entries.
        /// </summary>
        public ReadOnlyMemory<float> Matrix => _Matrix ?? Build();

        #endregion

        #region Private-Members

        // Null for a matrix of the formula above, which would take 4 bytes for each pair of an input and an output component.
        private readonly float[]? _Matrix;
        private readonly float _Scale;

        #endregion

        #region Constructors-and-Factories

        private RandomProjection(int input, int output, float[]? matrix)
        {
            InputDimension = input;
            OutputDimension = output;
            _Matrix = matrix;
            _Scale = (float)(1.0 / Math.Sqrt(input));
        }

        /// <summary>
        /// Build Redis's projection for the given dimensions.
        /// </summary>
        /// <param name="inputDimension">Input dimension (1 to 65,536).</param>
        /// <param name="outputDimension">Output dimension (1 to the input dimension).</param>
        /// <returns>Projection.</returns>
        public static RandomProjection Create(int inputDimension, int outputDimension)
        {
            if (inputDimension < 1) throw new ArgumentOutOfRangeException(nameof(inputDimension));
            if (outputDimension < 1 || outputDimension > inputDimension) throw new ArgumentOutOfRangeException(nameof(outputDimension));

            return new RandomProjection(inputDimension, outputDimension, null);
        }

        /// <summary>
        /// Load a matrix saved as little-endian 32-bit floats (Redis's RDB form).
        /// </summary>
        /// <param name="inputDimension">Input dimension.</param>
        /// <param name="outputDimension">Output dimension.</param>
        /// <param name="bytes">Matrix bytes, <c>4 * input * output</c> long.</param>
        /// <returns>Projection.</returns>
        public static RandomProjection FromBytes(int inputDimension, int outputDimension, ReadOnlySpan<byte> bytes)
        {
            if (inputDimension < 1) throw new ArgumentOutOfRangeException(nameof(inputDimension));
            if (outputDimension < 1 || outputDimension > inputDimension) throw new ArgumentOutOfRangeException(nameof(outputDimension));
            if (bytes.Length != 4L * inputDimension * outputDimension) throw new ArgumentException("The matrix length does not match the dimensions.", nameof(bytes));
            float[] matrix = new float[(long)inputDimension * outputDimension];
            for (int k = 0; k < matrix.Length; k++) matrix[k] = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(k * 4));
            return new RandomProjection(inputDimension, outputDimension, matrix);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Project a vector (Redis <c>applyProjection</c>: a single-precision dot product per output row, summed left
        /// to right).
        /// </summary>
        /// <param name="input">Vector of <see cref="InputDimension"/> components.</param>
        /// <returns>Vector of <see cref="OutputDimension"/> components.</returns>
        public float[] Apply(ReadOnlySpan<float> input)
        {
            if (input.Length != InputDimension) throw new ArgumentException("The vector does not have the projection's input dimension.", nameof(input));
            float[] output = new float[OutputDimension];
            for (int i = 0; i < OutputDimension; i++)
            {
                CommandBudget.Work(InputDimension);
                float sum = 0.0f;
                if (_Matrix == null)
                {
                    for (int j = 0; j < input.Length; j++) sum = sum + Entry(i, j) * input[j];
                }
                else
                {
                    ReadOnlySpan<float> row = _Matrix.AsSpan(i * InputDimension, InputDimension);
                    for (int j = 0; j < InputDimension; j++) sum = sum + row[j] * input[j];
                }
                output[i] = sum;
            }
            return output;
        }

        /// <summary>
        /// The matrix as little-endian 32-bit floats (Redis's RDB form).
        /// </summary>
        /// <returns>Bytes.</returns>
        public byte[] ToBytes()
        {
            long length = 4L * InputDimension * OutputDimension;
            CommandBudget.Hold(length);
            byte[] bytes = new byte[length];
            for (int k = 0; k < bytes.Length / 4; k++)
            {
                float entry = _Matrix != null ? _Matrix[k] : Entry(k / InputDimension, k % InputDimension);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(k * 4), entry);
            }
            return bytes;
        }

        #endregion

        #region Private-Methods

        private float Entry(int output, int input)
        {
            return (System.Numerics.BitOperations.PopCount((uint)(output & input)) & 1) == 0 ? _Scale : -_Scale;
        }

        private float[] Build()
        {
            float[] matrix = new float[(long)InputDimension * OutputDimension];
            for (int k = 0; k < matrix.Length; k++) matrix[k] = Entry(k / InputDimension, k % InputDimension);
            return matrix;
        }

        #endregion
    }
}

namespace PepperX.Core.Scripting
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// The arguments of a command that runs a script.
    /// </summary>
    public sealed class ScriptCommandRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The source (<c>EVAL</c>), or the SHA-1 as the caller wrote it (<c>EVALSHA</c>).
        /// </summary>
        public byte[] Script { get; }

        /// <summary>
        /// The declared keys (<c>KEYS</c>).
        /// </summary>
        public IReadOnlyList<byte[]> Keys { get; }

        /// <summary>
        /// The further arguments (<c>ARGV</c>).
        /// </summary>
        public IReadOnlyList<byte[]> Arguments { get; }

        #endregion

        #region Private-Members

        private readonly List<string> _Keys = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="script">Source or SHA-1.</param>
        /// <param name="keys">Declared keys.</param>
        /// <param name="arguments">Further arguments.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public ScriptCommandRequest(byte[] script, IReadOnlyList<byte[]> keys, IReadOnlyList<byte[]> arguments)
        {
            Script = script ?? throw new ArgumentNullException(nameof(script));
            Keys = keys ?? throw new ArgumentNullException(nameof(keys));
            Arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));
            foreach (byte[] key in keys) _Keys.Add(RedisKeyCodec.Decode(key));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override IReadOnlyList<string> GetKeys()
        {
            return _Keys;
        }

        #endregion
    }
}

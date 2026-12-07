namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;

    /// <summary>
    /// What an operation in <see cref="BloomOperations"/> and the other reference implementations sees of one key,
    /// and what it reports back. The engine builds one per distinct key (the same object when a key appears twice),
    /// runs the operation, and then applies the outcome:
    /// <list type="bullet">
    /// <item><description><see cref="StateChanged"/>: the sketch's bytes or header changed, so persist it (Durable:
    /// write the dirty pages and the header; Memory: re-account <see cref="ProbabilisticSketch.AllocatedBytes"/>).
    /// This can be true for a read, because t-digest reads compress the digest as in Redis.</description></item>
    /// <item><description><see cref="Written"/>: a logical write (bump the key version, notify watchers).</description></item>
    /// <item><description><see cref="Created"/> or <see cref="Replaced"/>: <see cref="Sketch"/> is a new object to
    /// store under the key (a new <c>sketch_meta</c> row, or a full rewrite).</description></item>
    /// </list>
    /// An operation that throws may already have changed state (an auto-created Cuckoo filter that is then full,
    /// a <c>TDIGEST.ADD</c> stopped by overflow part way); the engine checks the flags and persists before it
    /// rethrows, as Redis keeps those changes.
    /// </summary>
    public sealed class SketchKeyState
    {
        #region Public-Members

        /// <summary>The key.</summary>
        public string Key { get; }

        /// <summary>Whether the key holds a value that is not a probabilistic sketch.</summary>
        public bool IsOtherType { get; }

        /// <summary>The sketch, or null when the key is missing (or holds another type).</summary>
        public ProbabilisticSketch? Sketch { get; private set; }

        /// <summary>Whether the key holds no value.</summary>
        public bool IsMissing => Sketch == null && !IsOtherType;

        /// <summary>Whether the operation created the sketch.</summary>
        public bool Created { get; private set; }

        /// <summary>Whether the operation replaced the sketch with a new object.</summary>
        public bool Replaced { get; private set; }

        /// <summary>Whether the operation performed a logical write.</summary>
        public bool Written { get; set; }

        /// <summary>Whether the sketch's stored form changed.</summary>
        public bool StateChanged { get; set; }

        #endregion

        #region Constructors-and-Factories

        private SketchKeyState(string key, ProbabilisticSketch? sketch, bool otherType)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            Sketch = sketch;
            IsOtherType = otherType;
        }

        /// <summary>
        /// A missing key.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>State.</returns>
        public static SketchKeyState Missing(string key)
        {
            return new SketchKeyState(key, null, false);
        }

        /// <summary>
        /// A key holding a sketch (of any of the five types; the operation checks the type).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="sketch">Sketch.</param>
        /// <returns>State.</returns>
        public static SketchKeyState ForSketch(string key, ProbabilisticSketch sketch)
        {
            if (sketch == null) throw new ArgumentNullException(nameof(sketch));
            return new SketchKeyState(key, sketch, false);
        }

        /// <summary>
        /// A key holding a value of another type.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>State.</returns>
        public static SketchKeyState OtherType(string key)
        {
            return new SketchKeyState(key, null, true);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Store a new sketch under a missing key.
        /// </summary>
        /// <param name="sketch">Sketch.</param>
        public void Create(ProbabilisticSketch sketch)
        {
            if (sketch == null) throw new ArgumentNullException(nameof(sketch));
            if (!IsMissing) throw new InvalidOperationException("The key is not empty.");
            Sketch = sketch;
            Created = true;
            Written = true;
            StateChanged = true;
        }

        /// <summary>
        /// Replace the key's value with a new sketch (a missing key becomes created).
        /// </summary>
        /// <param name="sketch">Sketch.</param>
        public void Replace(ProbabilisticSketch sketch)
        {
            if (sketch == null) throw new ArgumentNullException(nameof(sketch));
            if (IsOtherType) throw new InvalidOperationException("The key holds another type.");
            if (Sketch == null) Created = true;
            else Replaced = true;
            Sketch = sketch;
            Written = true;
            StateChanged = true;
        }

        /// <summary>
        /// Mark a logical write that changed the sketch.
        /// </summary>
        public void MarkWritten()
        {
            Written = true;
            StateChanged = true;
        }

        #endregion
    }
}

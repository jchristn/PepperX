namespace PepperX.Warden.Core.Models
{
    using System;

    /// <summary>
    /// The range Warden allocates POSIX uids from (<c>Files.PosixIdFirst</c> and <c>Files.PosixIdLast</c>).
    /// </summary>
    public class PosixIdRange
    {
        /// <summary>
        /// Smallest id an administrator may set: ids under 1000 are system accounts on most clients.
        /// </summary>
        public const long MinId = 1000;

        /// <summary>
        /// Largest id: 2^31 - 2.
        /// </summary>
        public const long MaxId = 2147483646;

        /// <summary>
        /// The id clients use for <c>nobody</c>, never allocated or accepted.
        /// </summary>
        public const long Nobody = 65534;

        /// <summary>
        /// First uid allocated.
        /// </summary>
        public long First { get; set; } = 100000;

        /// <summary>
        /// Last uid allocated.
        /// </summary>
        public long Last { get; set; } = MaxId;

        /// <summary>
        /// Whether an administrator may set an id.
        /// </summary>
        /// <param name="id">Id.</param>
        /// <returns>True when it is between <see cref="MinId"/> and <see cref="MaxId"/> and is not <see cref="Nobody"/>.</returns>
        public static bool Settable(long id)
        {
            return id >= MinId && id <= MaxId && id != Nobody;
        }

        /// <summary>
        /// Describe the settable range for error messages.
        /// </summary>
        /// <returns>Text.</returns>
        public static string Describe()
        {
            return "between " + MinId + " and " + MaxId + ", and not " + Nobody;
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        public PosixIdRange()
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="first">First uid.</param>
        /// <param name="last">Last uid.</param>
        /// <exception cref="ArgumentOutOfRangeException">The range is empty or outside the settable ids.</exception>
        public PosixIdRange(long first, long last)
        {
            if (first < MinId || first > MaxId) throw new ArgumentOutOfRangeException(nameof(first));
            if (last < first || last > MaxId) throw new ArgumentOutOfRangeException(nameof(last));
            First = first;
            Last = last;
        }
    }
}

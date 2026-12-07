namespace Test.Shared.Suites.Vectors
{
    /// <summary>
    /// One captured command and Redis's RESP2 and RESP3 replies.
    /// </summary>
    internal sealed class VectorCaptureStep
    {
        /// <summary>
        /// 0 compare exactly, 1 run only, 2 compare with <c>max-level</c> and <c>vset-uid</c> masked.
        /// </summary>
        internal int Mode { get; }

        /// <summary>
        /// Arguments; <c>@f:</c> marks an FP32 blob given as comma-separated floats.
        /// </summary>
        internal string[] Args { get; }

        /// <summary>
        /// RESP2 reply (Latin-1 wire text).
        /// </summary>
        internal string Resp2 { get; }

        /// <summary>
        /// RESP3 reply (Latin-1 wire text).
        /// </summary>
        internal string Resp3 { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        internal VectorCaptureStep(int mode, string[] args, string resp2, string resp3)
        {
            Mode = mode;
            Args = args;
            Resp2 = resp2;
            Resp3 = resp3;
        }
    }
}

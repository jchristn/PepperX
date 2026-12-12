namespace Test.Shared.ExternalClients
{
    /// <summary>
    /// A third-party client the real-client tests run (D42). The environment override for a tool is
    /// <c>PEPPERX_CLIENT_&lt;NAME&gt;</c>, where the name is given by <see cref="ExternalToolResolver.OverrideVariable"/>.
    /// </summary>
    public enum ExternalToolEnum
    {
        /// <summary>
        /// The AWS CLI v2 (<c>aws</c>), image <c>AWS_IMAGE</c>.
        /// </summary>
        Aws,

        /// <summary>
        /// The MinIO client (<c>mc</c>), image <c>MC_IMAGE</c>.
        /// </summary>
        Mc,

        /// <summary>
        /// <c>redis-cli</c>, image <c>REDIS_IMAGE</c>.
        /// </summary>
        RedisCli,

        /// <summary>
        /// <c>redis-benchmark</c>, image <c>REDIS_IMAGE</c>.
        /// </summary>
        RedisBenchmark,

        /// <summary>
        /// cURL, image <c>CURL_IMAGE</c>.
        /// </summary>
        Curl,

        /// <summary>
        /// jq, image <c>JQ_IMAGE</c>.
        /// </summary>
        Jq,

        /// <summary>
        /// websocat, image <c>WEBSOCAT_IMAGE</c>.
        /// </summary>
        Websocat,

        /// <summary>
        /// Python 3 (for redis-py). No image: used only from the PATH.
        /// </summary>
        Python,

        /// <summary>
        /// Node.js (for ioredis). No image: used only from the PATH.
        /// </summary>
        Node,

        /// <summary>
        /// npm (installs ioredis). No image: used only from the PATH.
        /// </summary>
        Npm,

        /// <summary>
        /// Newman, from the PATH or through <c>npx</c>. No image.
        /// </summary>
        Newman,

        /// <summary>
        /// rclone, image <c>RCLONE_IMAGE</c> (S3_IMPROVEMENTS_PLAN.md S01.2).
        /// </summary>
        Rclone,

        /// <summary>
        /// s3cmd, image <c>S3CMD_IMAGE</c> (S3_IMPROVEMENTS_PLAN.md S01.2).
        /// </summary>
        S3cmd
    }
}

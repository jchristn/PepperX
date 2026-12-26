namespace PepperX.Core.Smb
{
    /// <summary>
    /// Records one SMB request for analytics (FP8, FP14).
    /// </summary>
    /// <param name="operation">Operation, such as READ or CREATE.</param>
    /// <param name="statusCode">Outcome as an HTTP-style status: 200, 403 (refused), 404 (not found), 409 (held by another client), 400, 500.</param>
    /// <param name="startTicks">Start, in <see cref="System.Diagnostics.Stopwatch"/> ticks.</param>
    /// <param name="endTicks">End, in <see cref="System.Diagnostics.Stopwatch"/> ticks.</param>
    /// <param name="bytesIn">Bytes the client sent (WRITE data).</param>
    /// <param name="bytesOut">Bytes returned (READ data).</param>
    /// <param name="container">Container name, or null.</param>
    /// <param name="client">Client address, or null.</param>
    public delegate void SmbRequestRecorder(string operation, int statusCode, long startTicks, long endTicks, long bytesIn, long bytesOut, string? container, string? client);
}

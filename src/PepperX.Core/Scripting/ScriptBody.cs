namespace PepperX.Core.Scripting
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// The part of a script run that the host supplies: run the script's commands through the session and return its reply.
    /// It may suspend and resume on another thread. The script is over when the returned task completes.
    /// </summary>
    /// <param name="session">The running script.</param>
    /// <param name="token">Cancellation token of the run.</param>
    /// <returns>The script's reply.</returns>
    public delegate Task<CommandReply> ScriptBody(IScriptSession session, CancellationToken token);
}

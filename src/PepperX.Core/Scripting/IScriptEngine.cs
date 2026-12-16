namespace PepperX.Core.Scripting
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Runs a script isolated from every other operation on its container, over every protocol. The engine sets up the
    /// isolation and then calls <see cref="ScriptExecutionRequest.Body"/>, which holds the interpreter.
    /// </summary>
    public interface IScriptEngine
    {
        /// <summary>
        /// Run a script. Memory mode: the script holds the write gate of its container (of every container, when
        /// <see cref="ScriptExecutionRequest.ReachesOtherDatabases"/> is set) from before its first command until the body's
        /// task completes, and keeps what it wrote when the body throws.
        /// </summary>
        /// <param name="context">Context of the caller: container, reply protocol, container resolver. Its
        /// <see cref="DataTypeContext.NowUtc"/>, when null, is fixed for the whole script once the gates are held.</param>
        /// <param name="request">The script.</param>
        /// <param name="token">Cancellation token, also passed to the body. A caller canceled while it waits for the
        /// container runs nothing.</param>
        /// <returns>The body's reply and whether the script wrote.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="PepperX.Core.Exceptions.ScriptBusyException">Another script has held the container longer than
        /// the busy threshold; nothing ran.</exception>
        /// <exception cref="PepperX.Core.Exceptions.ScriptIsolationException">The script tried to leave the containers it
        /// holds, which means it was classed wrongly.</exception>
        Task<ScriptExecutionResult> ScriptExecuteAsync(DataTypeContext context, ScriptExecutionRequest request, CancellationToken token = default);
    }
}

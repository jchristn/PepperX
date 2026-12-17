namespace Test.Performance
{
    /// <summary>
    /// How a script workload calls its script.
    /// </summary>
    public enum ScriptInvocationEnum
    {
        /// <summary>
        /// EVALSHA: the 40-character hash of a script that the server has cached.
        /// </summary>
        EvalSha,

        /// <summary>
        /// EVAL: the whole source with every call.
        /// </summary>
        Eval,

        /// <summary>
        /// FCALL: a function of a library that was loaded once.
        /// </summary>
        FCall
    }
}

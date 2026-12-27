namespace Test.Shared.FileProtocols
{
    /// <summary>
    /// What a test client does when the server recalls a delegation.
    /// </summary>
    public enum NfsRecallAnswerEnum
    {
        /// <summary>
        /// Return it, as a real client does.
        /// </summary>
        Return,

        /// <summary>
        /// Acknowledge the recall, and keep the delegation.
        /// </summary>
        Keep,

        /// <summary>
        /// Answer nothing on the callback path, probes included.
        /// </summary>
        Silent
    }
}

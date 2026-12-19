namespace PepperX.StorageNode.Server
{
    using System.Threading.Tasks;

    /// <summary>
    /// Process entry point.
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// Run a storage node.
        /// </summary>
        /// <param name="args">Command-line arguments. None are defined.</param>
        /// <returns>Process exit code.</returns>
        public static Task<int> Main(string[] args)
        {
            return Bootstrapper.RunAsync();
        }
    }
}

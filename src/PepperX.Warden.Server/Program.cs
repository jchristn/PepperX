namespace PepperX.Warden.Server
{
    using System.Threading.Tasks;

    /// <summary>
    /// Process entry point.
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// Run Warden.
        /// </summary>
        /// <param name="args">Command-line arguments.</param>
        /// <returns>Process exit code.</returns>
        public static Task<int> Main(string[] args)
        {
            return Bootstrapper.Run(args);
        }
    }
}

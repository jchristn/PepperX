namespace PepperX.Core.Enums
{
    /// <summary>
    /// A <c>BITFIELD</c> subcommand.
    /// </summary>
    public enum BitFieldOpKindEnum
    {
        /// <summary>
        /// <c>GET type offset</c>.
        /// </summary>
        Get,

        /// <summary>
        /// <c>SET type offset value</c>.
        /// </summary>
        Set,

        /// <summary>
        /// <c>INCRBY type offset increment</c>.
        /// </summary>
        IncrBy
    }
}

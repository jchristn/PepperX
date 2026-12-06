namespace PepperX.Core.DataTypes.Rdb
{
    /// <summary>
    /// The names a <c>RESTORE</c> puts on its object event: the command (<see cref="Restore"/>, Redis's
    /// <c>restore</c> keyspace event) and, when it replaced a live key, the reason Redis 8 also reports for the replace
    /// (<see cref="Overwritten"/>, or <see cref="TypeChanged"/> when the new value has another type, which Redis
    /// reports in addition to <c>overwritten</c>).
    /// </summary>
    public static class DumpEvents
    {
        #region Public-Members

        /// <summary>
        /// The command name on the event (<c>restore</c>).
        /// </summary>
        public static string Restore => "restore";

        /// <summary>
        /// The event reason when a live key of the same type was replaced (<c>overwritten</c>).
        /// </summary>
        public static string Overwritten => "overwritten";

        /// <summary>
        /// The event reason when a live key of another type was replaced (<c>type_changed</c>).
        /// </summary>
        public static string TypeChanged => "type_changed";

        #endregion
    }
}

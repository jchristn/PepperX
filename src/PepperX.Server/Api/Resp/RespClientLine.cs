namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.Enums;

    /// <summary>
    /// Formats one connection as a <c>CLIENT INFO</c> or <c>CLIENT LIST</c> line, with the fields Redis 8.12.1
    /// prints in its order. Fields with no PepperX equivalent (buffers, file descriptors, I/O threads) carry Redis's
    /// idle values, so client libraries that parse the line keep working.
    /// </summary>
    public static class RespClientLine
    {
        #region Public-Methods

        /// <summary>
        /// Format a connection, ending with a line feed.
        /// </summary>
        /// <param name="state">Connection.</param>
        /// <param name="mode">Server mode (not printed; reserved for mode-specific fields).</param>
        /// <returns>Line.</returns>
        public static string Format(RespConnectionState state, ServerModeEnum mode)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            DateTime now = DateTime.UtcNow;
            long age = (long)(now - state.ConnectedUtc).TotalSeconds;
            long idle = (long)(now - state.LastCommandUtc).TotalSeconds;
            string flags = state.NoEvict ? "e" : String.Empty;
            if (state.NoTouch) flags += "T";
            if (flags.Length == 0) flags = "N";

            StringBuilder sb = new StringBuilder();
            sb.Append("id=").Append(state.Id.ToString(CultureInfo.InvariantCulture));
            sb.Append(" addr=").Append(state.RemoteAddress);
            sb.Append(" laddr=").Append(state.LocalAddress);
            sb.Append(" fd=0");
            sb.Append(" name=").Append(state.Name);
            sb.Append(" age=").Append(age.ToString(CultureInfo.InvariantCulture));
            sb.Append(" idle=").Append(idle.ToString(CultureInfo.InvariantCulture));
            sb.Append(" flags=").Append(flags);
            sb.Append(" db=").Append(state.DatabaseIndex.ToString(CultureInfo.InvariantCulture));
            sb.Append(" sub=0 psub=0 ssub=0 multi=-1 watch=0 qbuf=0 qbuf-free=0 argv-mem=0 multi-mem=0 rbs=0 rbp=0 obl=0 oll=0 omem=0 omem-shared=0 omem-unshared=0 tot-mem=0 events=r");
            sb.Append(" cmd=").Append(state.LastCommand);
            sb.Append(" user=default redir=-1");
            sb.Append(" resp=").Append(state.Resp3 ? "3" : "2");
            sb.Append(" lib-name=").Append(state.LibraryName);
            sb.Append(" lib-ver=").Append(state.LibraryVersion);
            sb.Append(" io-thread=0");
            sb.Append(" tot-net-in=").Append(state.BytesIn.ToString(CultureInfo.InvariantCulture));
            sb.Append(" tot-net-out=").Append(state.BytesOut.ToString(CultureInfo.InvariantCulture));
            sb.Append(" tot-cmds=").Append(state.CommandCount.ToString(CultureInfo.InvariantCulture));
            sb.Append('\n');
            return sb.ToString();
        }

        #endregion
    }
}

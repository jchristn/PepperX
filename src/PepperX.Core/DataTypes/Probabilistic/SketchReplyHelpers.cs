namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.Enums;

    /// <summary>
    /// Reply building shared by the five probabilistic reply mappers.
    /// </summary>
    internal static class SketchReplyHelpers
    {
        #region Internal-Methods

        internal static CommandReply Item(SketchItemsResult result, int index, bool asBool, ReplyProtocolEnum protocol)
        {
            string? error = result.Errors[index];
            if (error != null) return CommandReply.Error(error);
            long v = result.Values[index];
            if (asBool && protocol == ReplyProtocolEnum.Resp3) return CommandReply.Bool(v == 1);
            return CommandReply.Int(v);
        }

        internal static CommandReply Items(SketchItemsResult result, bool asBool, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Values.Count);
            for (int i = 0; i < result.Values.Count; i++) items.Add(Item(result, i, asBool, protocol));
            return CommandReply.Arr(items);
        }

        internal static CommandReply Single(SketchItemsResult result, bool asBool, ReplyProtocolEnum protocol)
        {
            if (result.Values.Count == 0) return CommandReply.EmptyArray;
            return Item(result, 0, asBool, protocol);
        }

        internal static CommandReply Info(SketchInfoResult result)
        {
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
            foreach (SketchInfoField f in result.Fields) entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Simple(f.Name), Value(f)));
            return CommandReply.MapOf(entries);
        }

        internal static CommandReply InfoSingle(SketchInfoResult result, ReplyProtocolEnum protocol)
        {
            if (protocol == ReplyProtocolEnum.Resp3) return Info(result);
            List<CommandReply> items = new List<CommandReply>();
            foreach (SketchInfoField f in result.Fields) items.Add(Value(f));
            return CommandReply.Arr(items);
        }

        internal static CommandReply Doubles(SketchDoublesResult result)
        {
            List<CommandReply> items = new List<CommandReply>(result.Values.Count);
            foreach (double v in result.Values) items.Add(CommandReply.Dbl(v));
            return CommandReply.Arr(items);
        }

        internal static CommandReply CString(byte[] bytes)
        {
            int nul = Array.IndexOf(bytes, (byte)0);
            if (nul < 0) return CommandReply.Bulk(bytes);
            byte[] cut = new byte[nul];
            Array.Copy(bytes, cut, nul);
            return CommandReply.Bulk(cut);
        }

        internal static CommandReply Text(string s)
        {
            return CommandReply.Bulk(Encoding.ASCII.GetBytes(s));
        }

        #endregion

        #region Private-Methods

        private static CommandReply Value(SketchInfoField f)
        {
            if (f.IsNull) return CommandReply.Nil;
            if (f.IsDouble) return CommandReply.Dbl(f.Double);
            return CommandReply.Int(f.Integer);
        }

        #endregion
    }
}

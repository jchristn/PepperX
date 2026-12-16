// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Text;

namespace PepperX.Core.Scripting.Lua.IO;

/// <summary>Maps one byte to one <see cref="char"/> (0x00-0xFF) and back.</summary>
static class LuaByteEncoding
{
    public static string GetString(ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);

    public static byte[] GetBytes(string text) => Encoding.Latin1.GetBytes(text);

    public static void GetChars(ReadOnlySpan<byte> bytes, Span<char> chars) =>
        Encoding.Latin1.GetChars(bytes, chars);
}

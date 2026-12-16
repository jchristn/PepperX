// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Text;
using PepperX.Core.Scripting.Lua.Internal;
using PepperX.Core.Scripting.Lua.IO;

namespace PepperX.Core.Scripting.Lua;

/// <summary>
/// Conversions between .NET strings and Lua byte strings (see
/// <see cref="LuaStringMode.Bytes"/>), where every <see cref="char"/> holds one byte.
/// </summary>
internal static class LuaByteString
{
    /// <summary>
    /// Converts raw bytes (for example UTF-8 text) to a byte string.
    /// </summary>
    public static string FromBytes(ReadOnlySpan<byte> bytes)
    {
        return LuaByteEncoding.GetString(bytes);
    }

    /// <summary>
    /// Converts a byte string back to raw bytes. Chars above 0xFF are written as '?'.
    /// </summary>
    public static byte[] ToBytes(string byteString)
    {
        return LuaByteEncoding.GetBytes(byteString);
    }

    /// <summary>
    /// Converts a .NET string to a byte string holding its UTF-8 bytes.
    /// Unpaired UTF-16 surrogates are replaced with U+FFFD.
    /// </summary>
    public static string EncodeUtf8(string text)
    {
        var count = Encoding.UTF8.GetByteCount(text);
        if (count == text.Length)
        {
            return text; // ASCII already has the byte-string representation.
        }
        return string.Create(
            count,
            text,
            static (destination, source) => Utf8CharEncoder.Encode(source, destination)
        );
    }

    /// <summary>
    /// Decodes the UTF-8 bytes held by a byte string into a .NET string.
    /// Invalid UTF-8 is replaced with U+FFFD.
    /// </summary>
    public static string DecodeUtf8(string byteString)
    {
        return Encoding.UTF8.GetString(ToBytes(byteString));
    }
}

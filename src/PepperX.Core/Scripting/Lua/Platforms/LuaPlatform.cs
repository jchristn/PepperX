// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;

namespace PepperX.Core.Scripting.Lua.Platforms;

/// <summary>String and number representation of a Lua state. Scripts have no access to files, processes, or the console.</summary>
internal sealed record LuaPlatform
{
    /// <summary>
    /// In <see cref="LuaStringMode.Bytes"/> mode, every <see cref="char"/> holds one byte (0x00-0xFF),
    /// so <c>#s</c>, <c>string.len</c>, <c>string.sub</c> and <c>string.byte</c> count bytes exactly
    /// like the reference C implementation (UTF-8 text such as "ế" has length 3 instead of 1).
    /// Character classes (<c>%a</c>, <c>%w</c>, ...), <c>string.upper</c> and <c>string.lower</c> follow the
    /// C locale (ASCII only) and <c>string.char</c> rejects values above 255.
    /// Use <see cref="EncodeText"/> and <see cref="DecodeText"/> to convert .NET text,
    /// or <see cref="LuaByteString"/> for raw bytes.
    /// </summary>
    public LuaStringMode StringMode { get; init; }

    /// <summary>
    /// Controls numeric text produced by Lua execution, including implicit conversions and I/O.
    /// Defaults to <see cref="LuaNumberFormat.DotNet"/>. Explicit floating-point formats retain
    /// their requested precision; this option selects their infinity and NaN spellings.
    /// Does not change <see cref="LuaValue.ToString()"/>, arithmetic or parsing of numeric strings.
    /// </summary>
    public LuaNumberFormat NumberFormat { get; init; }

    /// <summary>
    /// Converts .NET text to this platform's Lua string representation.
    /// Returns the text unchanged in UTF-16 mode or encodes it as UTF-8 in byte mode.
    /// </summary>
    /// <remarks>Use <see cref="LuaByteString.FromBytes"/> for binary data.</remarks>
    public string EncodeText(string text)
    {
        return StringMode == LuaStringMode.Bytes ? LuaByteString.EncodeUtf8(text) : text;
    }

    /// <summary>
    /// Converts a Lua string in this platform's representation to .NET text.
    /// Returns the string unchanged in UTF-16 mode or decodes its UTF-8 bytes in byte mode.
    /// Invalid UTF-8 is replaced with U+FFFD.
    /// </summary>
    /// <remarks>Use <see cref="LuaByteString.ToBytes"/> for binary data.</remarks>
    public string DecodeText(string luaString)
    {
        return StringMode == LuaStringMode.Bytes ? LuaByteString.DecodeUtf8(luaString) : luaString;
    }

    internal string GetErrorMessage(Exception exception)
    {
        // Lua diagnostics already contain Lua strings (including chunk names).
        // Only host exceptions carry .NET text that needs UTF-8 conversion.
        return exception is LuaRuntimeException or LuaCompileException
            ? exception.Message
            : EncodeText(exception.Message);
    }

    /// <summary>UTF-16 strings and .NET number formatting.</summary>
    public static LuaPlatform Default { get; } = new();

    /// <summary>Byte strings and .NET number formatting.</summary>
    public static LuaPlatform DefaultByteStrings { get; } =
        new() { StringMode = LuaStringMode.Bytes };
}

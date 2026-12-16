// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;

namespace PepperX.Core.Scripting.Lua.Internal;

internal class Constants
{
    public const int VersionMajor = 5;
    public const int VersionMinor = 1;
    public const int MultipleReturns = -1;
    // Not a valid name, so a script cannot declare or reach it.
    public const string EnvironmentName = "(environment)";

    public const int MaxStack = 1000000;
    public const int MaxUpValue = 60;
    public const int MaxCallCount = 200;
    public const int MaxLine = 1000000;
}

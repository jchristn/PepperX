# Lua interpreter

This folder is a **vendored and modified** copy of [Lua-CSharp](https://github.com/nuskey8/Lua-CSharp) by Yusuke Nakada and
contributors. It runs the Lua scripts that PepperX accepts over RESP.

| | |
|---|---|
| Original | <https://github.com/nuskey8/Lua-CSharp>, folder `src/Lua` |
| Commit | `0fb05ff0457b7174baec4b546c86d900090f0f5c` (2026-11-12, main branch, later than package 0.5.8) |
| Licence | MIT, in [LICENSE](LICENSE). Parts come from UniTask (MIT); the notice is in those files |

Do not report problems with this copy to the Lua-CSharp project unless they also happen there.

## Code style

The code stays close to upstream's style (`var`, tuples, several types in a file, no documentation on internal members), so
that upstream fixes can still be compared and brought over. PepperX's code style applies to everything outside this folder.
All types are internal.

## Changes

"Upstream" says whether the change was offered to Lua-CSharp. Keep this list complete.

| Change | Why | Upstream |
|---|---|---|
| Namespace `Lua` became `PepperX.Core.Scripting.Lua`; types are internal; explicit `using` lines; code for older frameworks removed | Fits PepperX.Core | No, local |
| Removed files, modules, `io`, `os`, `debug`, hooks, the debugger, the syntax tree, bytecode loading, and `string.dump` | Scripts must not reach the host, and bytecode can break the VM's assumptions | No, local |
| Removed unchecked memory access (`Unsafe.Add`, `Unsafe.As`, pointers). The project compiles without unsafe code | A mistake in the VM must raise an exception, not corrupt memory | Not yet |
| `LuaBudget`: limits on time, work, and memory, checked in the VM, the parser, and library loops. An abort cannot be caught | Scripts come from tenants | Not yet |
| `LuaHeapTracer`: measures the memory a script can reach | Memory limit | Not yet |
| The pattern matcher checks the budget, and plain `string.find` searches in pieces | Patterns can take exponential time | Not yet |
| Nested entries into the interpreter are limited to 200, and calls to 20,000 | .NET cannot catch a stack overflow | Not yet |
| A resumed task leaves the thread when its stack runs low | An error that unwound through nested `pcall`s after a suspended call overflowed the stack | Not yet |
| Coroutines do not register on the host's cancellation token | Abandoned coroutines stayed in memory until the host's token was disposed | Not yet |
| Running out of memory cannot be caught by a script | The state may be inconsistent afterwards | Not yet |
| `collectgarbage` does not run the .NET collector | A script could stall the whole process | No, local |
| String table hashing uses .NET's randomized hash | Chosen collisions | Not yet |
| Large coroutine stacks are not kept in the pool | Memory held after a script ends | No, local |

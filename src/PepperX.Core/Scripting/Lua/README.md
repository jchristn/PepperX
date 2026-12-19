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
| Removed files, modules, `io`, `debug`, hooks, the debugger, the syntax tree, and bytecode loading. `string.dump` raises an error, and `os` has only `clock` | Scripts must not reach the host, and bytecode can break the VM's assumptions | No, local |
| Removed unchecked memory access (`Unsafe.Add`, `Unsafe.As`, pointers). The project compiles without unsafe code | A mistake in the VM must raise an exception, not corrupt memory | Not yet |
| `LuaBudget`: limits on time, work, and memory, checked in the VM, the parser, and library loops. An abort cannot be caught | Scripts come from tenants | Not yet |
| `LuaHeapTracer`: measures the memory a script can reach | Memory limit | Not yet |
| The pattern matcher checks the budget, and plain `string.find` searches in pieces | Patterns can take exponential time | Not yet |
| Nested entries into the interpreter are limited to 199, and calls to 19,999 | .NET cannot catch a stack overflow | Not yet |
| A resumed task leaves the thread when its stack runs low | An error that unwound through nested `pcall`s after a suspended call overflowed the stack | Not yet |
| Coroutines do not register on the host's cancellation token | Abandoned coroutines stayed in memory until the host's token was disposed | Not yet |
| Running out of memory cannot be caught by a script | The state may be inconsistent afterwards | Not yet |
| `collectgarbage` does not run the .NET collector | A script could stall the whole process | No, local |
| String table hashing uses .NET's randomized hash | Chosen collisions | Not yet |
| Large coroutine stacks are not kept in the pool | Memory held after a script ends | No, local |
| Lua 5.1 syntax: no `goto`, `\x`, `\z`, hexadecimal fractions, or empty statements; `break` ends a block; the local table `arg`; the ambiguous call check; 60 upvalues; 262,143 constants; 200 levels of nesting; compile error texts | Redis scripts are Lua 5.1 | No, local |
| Lua 5.1 libraries: `loadstring`, `unpack`, `gcinfo`, `table.getn`, `maxn`, `foreach`, `foreachi`, `setn`, `math.mod`, `log10`, `string.gfind`; no `rawlen`, `table.pack`, `bit32`; argument rules and error texts | As above | No, local |
| Lua 5.1 metamethods: `__len` is ignored for tables, and comparisons need two values of one type with the same metamethod | As above | No, local |
| A coroutine cannot yield through `pcall`, a metamethod, or an iterator | As above | No, local |
| Error messages name the operand as Lua 5.1 does, and their position is found when the error is raised. A library function called with `return f()` keeps its caller on the stack | As above | No, local |
| The length of a table with holes follows Lua 5.1's search, and arrays grow by its rule of half-full powers of two | `#{a, nil, b}` and `unpack` depend on it | No, local |
| `LuaNumber`: numbers are read as `strtod` does and converted to integers as x86-64 does, on every processor | Redis answers differ by processor, and most servers are x86-64 | No, local |
| `LuaRandom`: `math.random` gives the sequence of POSIX `lrand48`, as Redis does | Same numbers for the same seed | No, local |
| The hidden variable that holds the globals cannot be named in a script (upstream uses `_ENV`) | `_ENV` is an ordinary name in Lua 5.1 | No, local |
| Fixed: hexadecimal numbers with more than 53 bits were rounded at every digit, and a huge exponent wrapped around | `tonumber` and `cjson.decode` follow C's `strtod` | Not yet |
| Light userdata is called `userdata` in error messages | `cjson.null` is one, and Redis answers so | No, local |
| `tostring` of a table, function, coroutine, or userdata gives `<opaque>` instead of an address | As Redis does; also reveals nothing about the process | No, local |
| Tables have a read-only flag that the host can lift; `LuaState.TryReset` clears a state for the next script | Shared states | No, local |
| Fixed: a `for` loop with more than three expressions left registers reserved | Found by fuzzing | [Pull request 401](https://github.com/nuskey8/Lua-CSharp/pull/401) |
| Fixed: an error in a function reached by a tail call lost its position, because a flag mask was written `0 ^ flag` instead of `~flag` | Found by the probes | [Pull request 401](https://github.com/nuskey8/Lua-CSharp/pull/401) |
| The error of an operator that spans lines names the line where its right operand ends | As Lua 5.1 does | No, local |
| `^`, `math.abs`, `acos`, `asin`, and `log10` give a NaN the sign it has on x86-64; `math.ldexp` and `string.format('%c')` convert large numbers as C does there | Redis answers so | No, local |
| Fixed: after a generic `for` loop, a call or a table that ends in `...` could count registers of the loop as arguments, so `select('#', ...)` gave too many | Found by fuzzing | Not yet |
| Fixed: calling a value that is not a function reported "a nil value" for every type | Found by the probes | [Pull request 401](https://github.com/nuskey8/Lua-CSharp/pull/401) |
| `pcall` returns the text of an error table; an error remembers the line of the innermost Lua function; `LuaGlobalState.HostData` | For Redis's error texts and the script host | No, local |
| Work is charged by size: jumps by distance, calls by the length of the function, each step of an `__index` chain and of a hash chain, and every scan of a string or table | Security review: long code without loops or calls could run for an hour between two checks | No, needs the budget |
| Numbers are hashed with a secret key | Security review: the old hash let a script choose colliding keys | No, local |
| The memory count includes chunk names, variable names, what callbacks are given, and text that `load` has read; coroutines keep no traceback | Security review: scripts could hold gigabytes that were not counted | No, local |
| After each eighth of the memory limit, a nested call continues on a fresh native stack; suspended calls that complete inside each other do the same when the stack gets short | Native frames keep values alive that the script has dropped, and nothing can count them | No, local |
| Compiler buffers above 1,024 elements are not pooled; buffers grow without integer overflow | Security review: they stayed in memory for good, or grew for ever | Possible later |
| Suspended calls keep the caller's `ExecutionContext` | The Durable engine keeps a script's transaction in an `AsyncLocal` | Possible later |
| `LuaMemoryPool`: scripts that run at once share one memory limit, and `LuaBudget` takes from it in steps and gives it back at the end | Limit for the whole node | No, local |
| `LuaStateExtensions.ExecuteAsync` for a function with arguments on the stack | `FCALL` calls one function of a library | No, local |
| `LuaBudget.CheckNow` and `HeldBytes`, `LuaMemoryPool.Add`; `LuaBudget.End` lifts the limits | The host checks the time around slow commands, counts replies, and cleans up after a stopped script | No, local |
| `LuaBudget.Adopt` and `HandOver` | In Durable mode, what a script wrote stays reserved after it, until the transaction ends | No, local |
| `LuaBudget.TryHold` and `Spare` | The host counts what it keeps only to save time, and drops it before a script would stop for want of memory | No, local |
| `NEWTABLE` carries the size of a constructor as a rounded number (`Instruction.EncodeSize`) | Sizes above 511 did not fit, so a long constructor copied its array for every 50 items, and `#` of a longer table with holes could differ from Lua 5.1 | Yes |
| `LuaBudget` accepts `TimeSpan.MaxValue` as no time limit | The time limit can be turned off | No, local |
| `LuaCanceledException` carries the source and line where the script was stopped, and the cost of a jump is charged before the jump | The message of a stopped script names the right line | No, local |
| `LuaBudget.GiveBack` and `HoldDeferred`; a measurement adds what is about to be allocated to what is held, instead of taking the larger of the two | What a command holds for its reply counts and goes again within one call | No, local |

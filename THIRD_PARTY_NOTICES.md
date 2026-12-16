# Third-party notices

PepperX contains source code from other projects. NuGet and npm packages carry their own licences and are not listed here.

## Lua-CSharp

`src/PepperX.Core/Scripting/Lua/` is a vendored and modified copy of
[Lua-CSharp](https://github.com/nuskey8/Lua-CSharp) at commit `0fb05ff0457b7174baec4b546c86d900090f0f5c`. The changes are
listed in that folder's [README.md](src/PepperX.Core/Scripting/Lua/README.md).

MIT License

Copyright (c) 2025 Yusuke Nakada

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## UniTask

Parts of `src/PepperX.Core/Scripting/Lua/Internal/CompilerServices/`, which came with Lua-CSharp, are based on
[UniTask](https://github.com/Cysharp/UniTask). MIT License, Copyright (c) 2019 Cysharp, Inc. The full notice is in those
files.

## Test scripts

`src/Test.Shared/Fixtures/scripting/corpus/` holds Lua scripts from client libraries, for tests only. They are not part of any
PepperX binary that ships. Their sources and licences are in that folder's
[SOURCES.md](src/Test.Shared/Fixtures/scripting/corpus/SOURCES.md).

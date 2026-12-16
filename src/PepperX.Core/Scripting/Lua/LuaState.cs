// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using PepperX.Core.Scripting.Lua.CodeAnalysis.Compilation;
using PepperX.Core.Scripting.Lua.Internal;
using PepperX.Core.Scripting.Lua.Internal.CompilerServices;
using PepperX.Core.Scripting.Lua.IO;
using PepperX.Core.Scripting.Lua.Platforms;
using PepperX.Core.Scripting.Lua.Runtime;

namespace PepperX.Core.Scripting.Lua;

internal class LuaState : IDisposable
{
    internal LuaState(LuaGlobalState globalState)
    {
        GlobalState = globalState;
        Budget = globalState.Budget;
        CoreData = ThreadCoreData.Create(Budget);
    }

    internal LuaState(LuaGlobalState globalState, LuaFunction function, bool isProtectedMode)
    {
        GlobalState = globalState;
        Budget = globalState.Budget;
        CoreData = ThreadCoreData.Create(Budget);
        coroutine = new(this, function, isProtectedMode);
    }

    public static LuaState Create()
    {
        var globalState = LuaGlobalState.Create();
        return globalState.MainThread;
    }

    public static LuaState Create(LuaPlatform platform)
    {
        return LuaGlobalState.Create(platform).MainThread;
    }

    /// <summary>
    /// Clears what the last script left on this main state, so that another script can use it.
    /// False if the state is not reusable: it is still in a call, or its buffers have grown large.
    /// </summary>
    internal bool TryReset()
    {
        if (
            coroutine != null
            || nativeDepth != 0
            || CallStackFrameCount != 0
            || GlobalState.ActiveExecutions != 0
            || Budget.Reason != LuaAbortReason.None
            || Stack.Capacity > 4096
        )
            return false;
        Stack.Clear();
        openUpValues.Clear();
        ExceptionTrace.Clear();
        CurrentException = null;
        ErrorHandlerIndex = 0;
        NonYieldableCallCount = 0;
        CallCount = 0;
        Budget.Resumed.Clear();
        return true;
    }

    /// <summary>The work and memory limits shared by this state and its coroutines.</summary>
    public LuaBudget Budget { get; }

    // Nested entries into native code on this thread, and those of the threads that resumed it.
    int nativeDepth;
    int nativeBase;

    internal void EnterNative()
    {
        if (nativeBase + nativeDepth >= LuaBudget.MaxNativeDepth)
            throw new LuaStackOverflowException("C stack overflow");
        nativeDepth++;
    }

    internal int NativeDepth => nativeBase + nativeDepth;

    internal void ExitNative() => nativeDepth--;

    internal void SetResumer(LuaState? resumer) =>
        nativeBase = resumer == null ? 0 : resumer.nativeBase + resumer.nativeDepth + 1;

    internal long Trace(LuaHeapTracer tracer)
    {
        tracer.AddObject(coroutine?.Function);
        foreach (var upValue in openUpValues.AsSpan())
            tracer.AddObject(upValue);
        if (CoreData == null)
            return 0;
        tracer.AddRange(CoreData.Stack.AsSpan());
        foreach (ref readonly var frame in CoreData.CallStack.AsSpan())
            tracer.AddObject(frame.Function);
        return (CoreData.Stack.Capacity * (long)LuaHeapTracer.ValueSize)
            + (CoreData.CallStack.Capacity * (long)LuaHeapTracer.FrameSize);
    }

    /// <summary>Creates a thread sharing this state's globals and copying its host hook settings.</summary>
    public LuaState CreateThread()
    {
        var thread = new LuaState(GlobalState);
        return thread;
    }

    /// <summary>Creates a coroutine sharing this state's globals and copying its host hook settings.</summary>
    public LuaState CreateCoroutine(LuaFunction function, bool isProtectedMode = false)
    {
        Budget.Spend(20);
        Budget.Charge(LuaHeapTracer.NewThreadSize);
        var thread = new LuaState(GlobalState, function, isProtectedMode);
        return thread;
    }

    public LuaThreadStatus GetStatus()
    {
        if (coroutine is not null)
        {
            return (LuaThreadStatus)coroutine.status;
        }

        return LuaThreadStatus.Running;
    }

    public void UnsafeSetStatus(LuaThreadStatus status)
    {
        if (coroutine is null)
        {
            return;
        }

        coroutine.status = (byte)status;
    }

    public ValueTask<int> ResumeAsync(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken = default
    )
    {
        if (coroutine is not null)
        {
            return coroutine.ResumeAsyncCore(
                context.State.Stack,
                context.ArgumentCount,
                context.ReturnFrameBase,
                context.State,
                cancellationToken
            );
        }

        return new(context.Return(false, "cannot resume non-suspended coroutine"));
    }

    public ValueTask<int> ResumeAsync(LuaStack stack, CancellationToken cancellationToken = default)
    {
        if (coroutine is not null)
        {
            return coroutine.ResumeAsyncCore(stack, stack.Count, 0, null, cancellationToken);
        }

        stack.Push(false);
        stack.Push("cannot resume non-suspended coroutine");
        return new(2);
    }

    internal ValueTask<int> ResumeWrappedAsync(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    ) =>
        coroutine != null
            ? coroutine.ResumeAsyncCore(
                context.State.Stack,
                context.ArgumentCount,
                context.ReturnFrameBase,
                context.State,
                cancellationToken,
                includeStatus: false
            )
            : ResumeAsync(context, cancellationToken);

    internal CancellationToken GetCancellationOrigin(CancellationToken token) =>
        coroutine == null ? token : coroutine.GetCancellationOrigin(token);

    public ValueTask<int> YieldAsync(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken = default
    )
    {
        if (!CanYield())
            throw YieldError();
        if (coroutine is not null)
        {
            return coroutine.YieldAsyncCore(
                context.State.Stack,
                context.ArgumentCount,
                context.ReturnFrameBase,
                context.State,
                cancellationToken
            );
        }

        throw YieldError();
    }

    public ValueTask<int> YieldAsync(LuaStack stack, CancellationToken cancellationToken = default)
    {
        if (NonYieldableCallCount != 0)
            throw YieldError();
        if (coroutine is not null)
        {
            return coroutine.YieldAsyncCore(stack, stack.Count, 0, null, cancellationToken);
        }

        throw YieldError();
    }

    LuaRuntimeException YieldError() =>
        new(this, "attempt to yield across metamethod/C-call boundary", 0);

    // Lua 5.1 can suspend only plain calls: no library function, metamethod, or iterator in between.
    bool CanYield()
    {
        if (NonYieldableCallCount != 0)
            return false;
        var frames = GetCallStackFrames();
        Budget.Debit(frames.Length >> 2);
        for (var index = 1; index < frames.Length; index++)
        {
            if (frames[index - 1].Function is not LuaClosure caller)
                return false;
            var pc = frames[index].CallerInstructionIndex;
            var code = caller.Proto.Code;
            if (
                (uint)pc >= (uint)code.Length
                || code[pc].OpCode is not (OpCode.Call or OpCode.TailCall)
            )
                return false;
        }
        return true;
    }

    class ThreadCoreData : IPoolNode<ThreadCoreData>
    {
        // internal LuaCoroutineData? coroutineData;
        internal readonly LuaStack Stack = new();
        internal FastStackCore<CallStackFrame> CallStack;

        void Clear()
        {
            Stack.Clear();
            CallStack.Clear();
        }

        static LinkedPool<ThreadCoreData> pool;
        ThreadCoreData? nextNode;

        public ref ThreadCoreData? NextNode => ref nextNode;

        public static ThreadCoreData Create(LuaBudget budget)
        {
            if (!pool.TryPop(out var result))
            {
                result = new();
            }

            result.Stack.Budget = budget;
            return result;
        }

        public void Release()
        {
            Clear();
            Stack.Budget = null;
            // A script that grew these buffers must not leave them behind in the shared pool.
            if (Stack.Capacity <= 1024 && CallStack.Capacity <= 256)
                pool.TryPush(this);
        }
    }

    FastListCore<UpValue> openUpValues;
    WeakReference<LuaState>? suspendedReference;
    internal int CallCount;
    internal LuaGlobalState GlobalState { get; }
    ThreadCoreData? CoreData;
    CoroutineCore? coroutine;

    internal ILuaTracebackBuildable? CurrentException;
    internal int ErrorHandlerIndex;
    internal int NonYieldableCallCount;
    internal readonly ReversedStack<CallStackFrame> ExceptionTrace = new();

    internal ref FastListCore<UpValue> OpenUpValues => ref openUpValues;
    public bool IsRunning => CallStackFrameCount != 0;
    public bool IsCoroutine => coroutine != null;

    /// <summary>The entry function, or null for non-coroutines and completed coroutines.</summary>
    public LuaFunction? CoroutineFunction => coroutine?.Function;
    public bool CanResume => GetStatus() == LuaThreadStatus.Suspended;
    public LuaStack Stack => CoreData!.Stack;
    public LuaTable Environment => GlobalState.Environment;
    public LuaTable Registry => GlobalState.Registry;
    public LuaState MainThread => GlobalState.MainThread;

    /// <summary>
    /// Gets or sets the positive call-frame limit shared by this state and its coroutines.
    /// The default is 100,000. Lua and C# frames count toward the limit; tail calls reuse a frame.
    /// Changing this value also applies to existing threads sharing the same global state.
    /// </summary>
    public int MaxCallDepth
    {
        get => GlobalState.MaxCallDepth;
        set
        {
            if (value <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(value),
                    "Call depth must be positive."
                );
            }
            GlobalState.MaxCallDepth = value;
        }
    }

    public LuaPlatform Platform
    {
        get => GlobalState.Platform;
        set => GlobalState.Platform = value;
    }

    public int CallStackFrameCount => CoreData == null ? 0 : CoreData!.CallStack.Count;

    public ref readonly CallStackFrame GetCurrentFrame()
    {
        return ref CoreData!.CallStack.PeekRef();
    }

    public ReadOnlySpan<LuaValue> GetStackValues()
    {
        return CoreData == null ? default : CoreData!.Stack.AsSpan();
    }

    public ReadOnlySpan<CallStackFrame> GetCallStackFrames()
    {
        if (CoreData == null)
            return default;
        return CoreData.CallStack.AsSpan()!;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal CallStackFrame CreateCallStackFrame(
        LuaFunction function,
        int argumentCount,
        int returnBase,
        int callerInstructionIndex
    )
    {
        var state = this;
        var varArgumentCount = function.GetArgumentAdjustment(argumentCount);
        if (varArgumentCount != 0)
        {
            if (varArgumentCount < 0)
            {
                state.Stack.SetTop(state.Stack.Count - varArgumentCount);
                argumentCount -= varArgumentCount;
                varArgumentCount = 0;
            }
            else
            {
                LuaVirtualMachine.PrepareVariableArgument(
                    state.Stack,
                    argumentCount,
                    varArgumentCount
                );
            }

            argumentCount -= varArgumentCount;
        }

        CallStackFrame frame = new()
        {
            Base = state.Stack.Count - argumentCount,
            VariableArgumentCount = varArgumentCount,
            Function = function,
            ReturnBase = returnBase,
            CallerInstructionIndex = callerInstructionIndex,
        };

        return frame;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void PushCallStackFrame(in CallStackFrame frame)
    {
        ref var callStack = ref CoreData!.CallStack;
        if (callStack.Count >= GlobalState.MaxCallDepth)
        {
            throw new LuaStackOverflowException();
        }

        CurrentException?.BuildOrGet();
        CurrentException = null;
        if (callStack.Count == callStack.Capacity)
            Budget.Charge(callStack.Count * (long)LuaHeapTracer.FrameSize * 2);
        callStack.Push(frame);
    }

    /// <summary>Records where the running function is, for the position in an error. Not limited: it is never called.</summary>
    internal void PushErrorFrame(int pc)
    {
        ref var callStack = ref CoreData!.CallStack;
        var frame = callStack.Peek();
        frame.CallerInstructionIndex = pc;
        frame.Flags &= ~CallStackFrameFlags.TailCall;
        CurrentException?.BuildOrGet();
        CurrentException = null;
        callStack.Push(frame);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ReplaceCallStackFrame(in CallStackFrame frame)
    {
        ref var callStack = ref CoreData!.CallStack;
        if (callStack.Count > GlobalState.MaxCallDepth)
        {
            throw new LuaStackOverflowException();
        }

        // Tail calls retain the depth. Replacing the slot avoids clearing and repushing it,
        // but a pending exception must still capture the outgoing frame before it is overwritten.
        if (CurrentException != null)
        {
            ExceptionTrace.Push(callStack.Peek());
            CurrentException.BuildOrGet();
            CurrentException = null;
        }
        callStack.PeekRef() = frame;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void PopCallStackFrameWithStackPop()
    {
        var coreData = CoreData!;
        ref var callStack = ref coreData.CallStack;
        var popFrame = callStack.Pop();
        if (CurrentException != null)
        {
            ExceptionTrace.Push(popFrame);
            CompleteExceptionTrace(callStack.Count);
        }

        coreData.Stack.PopUntil(popFrame.ReturnBase);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void PopCallStackFrameWithStackPop(int frameBase)
    {
        var coreData = CoreData!;
        ref var callStack = ref coreData.CallStack;
        var popFrame = callStack.Pop();
        if (CurrentException != null)
        {
            ExceptionTrace.Push(popFrame);
            CompleteExceptionTrace(callStack.Count);
        }

        {
            coreData.Stack.PopUntil(frameBase);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void PopCallStackFrame()
    {
        var coreData = CoreData!;
        ref var callStack = ref coreData.CallStack;
        var popFrame = callStack.Pop();
        if (CurrentException != null)
        {
            ExceptionTrace.Push(popFrame);
            CompleteExceptionTrace(callStack.Count);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void PopCallStackFrameUntil(int top)
    {
        var coreData = CoreData!;
        ref var callStack = ref coreData.CallStack;
        if (CurrentException != null)
        {
            ExceptionTrace.Push(callStack.AsSpan()[top..]!);
            CompleteExceptionTrace(top);
        }

        callStack.PopUntil(top);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void CompleteExceptionTrace(int remainingFrameCount)
    {
        // Nested calls must keep collecting frames until the outermost call unwinds.
        if (remainingFrameCount != 0)
            return;

        CurrentException!.BuildOrGet();
        CurrentException = null;
        ExceptionTrace.Clear();
    }

    public LuaTable GetCurrentEnvironment()
    {
        var callStack = GetCallStackFrames();
        for (int i = callStack.Length - 1; i >= 0; i--)
        {
            var function = callStack[i].Function;
            if (function is not LuaClosure closure)
            {
                continue;
            }

            var descriptions = closure.Proto.UpValues;
            for (var index = 0; index < descriptions.Length; index++)
            {
                if (descriptions[index].Name == Internal.Constants.EnvironmentName)
                    return closure.UpValues[index].GetValue().Read<LuaTable>();
            }
        }

        return Environment;
    }

    public Traceback GetTraceback()
    {
        return new(this, GetCallStackFrames());
    }

    public ValueTask<int> RunAsync(
        LuaFunction function,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(function, 0, Stack.Count, cancellationToken);
    }

    public ValueTask<int> RunAsync(
        LuaFunction function,
        int argumentCount,
        CancellationToken cancellationToken = default
    )
    {
        return RunAsync(function, argumentCount, Stack.Count - argumentCount, cancellationToken);
    }

    public ValueTask<int> RunAsync(
        LuaFunction function,
        int argumentCount,
        int returnBase,
        CancellationToken cancellationToken = default
    )
    {
        if (ErrorHandlerIndex == 0)
            return RunCoreAsync(function, argumentCount, returnBase, cancellationToken);
        return RunProtectedAsync(this, function, argumentCount, returnBase, cancellationToken);

        [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
        static async ValueTask<int> RunProtectedAsync(
            LuaState state,
            LuaFunction function,
            int argumentCount,
            int returnBase,
            CancellationToken cancellationToken
        )
        {
            var previousHandler = state.ErrorHandlerIndex;
            state.ErrorHandlerIndex = 0;
            try
            {
                return await state.RunCoreAsync(
                    function,
                    argumentCount,
                    returnBase,
                    cancellationToken
                );
            }
            finally
            {
                state.ErrorHandlerIndex = previousHandler;
            }
        }
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    internal async ValueTask<int> RunCoreAsync(
        LuaFunction function,
        int argumentCount,
        int returnBase,
        CancellationToken cancellationToken
    )
    {
        if (function == null)
        {
            throw new ArgumentNullException(nameof(function));
        }

        var state = this;
        var callStackTop = state.CallStackFrameCount;
        var entered = EnterExecution();
        var native = false;
        try
        {
            state.ThrowIfCancellationRequested(cancellationToken);
            var frame = state.CreateCallStackFrame(function, argumentCount, returnBase, 0);
            argumentCount = state.Stack.Count - frame.Base;
            state.PushCallStackFrame(frame);
            if (function is not LuaClosure)
            {
                state.EnterNative();
                native = true;
            }
            LuaFunctionExecutionContext context = new()
            {
                State = state,
                ArgumentCount = argumentCount,
                ReturnFrameBase = returnBase,
            };
            return await function.Func(context, cancellationToken);
        }
        catch (Exception exception)
            when (ErrorHandlerIndex != 0 && exception is not OperationCanceledException)
        {
            Budget.ThrowIfFatal(exception);
            var handled = await HandleErrorAsync(exception, cancellationToken);
            Stack.PopUntil(returnBase);
            throw handled;
        }
        catch (Exception exception)
        {
            Budget.ThrowIfFatal(exception);
            Stack.PopUntil(returnBase);
            throw;
        }
        finally
        {
            if (native)
                ExitNative();
            PopCallStackFrameUntil(callStackTop);
            ExitExecution(entered);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool EnterExecution()
    {
        // Nested host re-entry (Lua calling C# that calls Lua again) must not count: only the
        // outermost entry owns the 0 -> 1 transition that later reports global quiescence.
        // A compare-exchange keeps that decision atomic across coroutine resumes and host calls.
        return Interlocked.CompareExchange(ref GlobalState.ActiveExecutions, 1, 0) == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExitExecution(bool entered)
    {
        if (!entered)
            return;
        Interlocked.Decrement(ref GlobalState.ActiveExecutions);
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    internal async ValueTask<Exception> HandleErrorAsync(
        Exception exception,
        CancellationToken cancellationToken
    )
    {
        if (ErrorHandlerIndex == 0 || exception is OperationCanceledException)
            return exception;

        Budget.Debit(200);
        // Consume this protected call's handler before entering it. Nested protected
        // calls can install their own handler without handling the same error twice.
        var handlerIndex = ErrorHandlerIndex - 1;
        var handler = Stack.Get(handlerIndex);
        ErrorHandlerIndex = 0;
        LuaValue error;
        if (exception is LuaRuntimeException luaException)
        {
            error =
                luaException.InnerException is { } inner ? Platform.GetErrorMessage(inner)
                : luaException.ErrorObject.Type == LuaValueType.String
                    ? luaException.MinimalMessage(Platform)
                : luaException.ErrorObject;
            luaException.Forget();
        }
        else
            error = Platform.GetErrorMessage(exception);
        // An error text can be as long as the value it describes.
        if (error.TryReadString(out var errorText))
            Budget.ChargeString(errorText.Length);

        if (handler.Type != LuaValueType.Function)
        {
            Stack.Get(handlerIndex) = "error in error handling";
            return exception;
        }

        var top = Stack.Count;
        NonYieldableCallCount++;
        try
        {
            Stack.PushRange(handler, error);
            var count = await LuaVirtualMachine.Call(this, top, top, cancellationToken);
            error = count > 0 ? Stack.Get(top) : LuaValue.Nil;
        }
        catch (Exception handlerException)
        {
            if (handlerException is OperationCanceledException)
                return handlerException;
            if (handlerException is LuaRuntimeException luaHandlerException)
                luaHandlerException.Forget();
            error = "error in error handling";
        }
        finally
        {
            NonYieldableCallCount--;
            Stack.PopUntil(top);
        }
        Stack.Get(handlerIndex) = error;
        return exception;
    }

    /// <summary>
    /// Loads .NET source text and a .NET chunk name. In byte-string mode, text is
    /// encoded as UTF-8. Use the byte overload for source that is already encoded.
    /// </summary>
    public LuaClosure Load(ReadOnlySpan<char> chunk, string chunkName, LuaTable? environment = null)
    {
        var name = Platform.EncodeText(chunkName);
        if (Platform.StringMode != LuaStringMode.Bytes)
        {
            return LoadCore(chunk, name, environment);
        }

        var byteCount = Encoding.UTF8.GetByteCount(chunk);
        if (byteCount > 4 && chunk[0] == '\e')
        {
            throw new Exception("attempt to load a binary chunk (mode is 't')");
        }
        // Match the byte-source loader's handling of an initial UTF-8 BOM.
        if (!chunk.IsEmpty && chunk[0] == '\uFEFF')
        {
            chunk = chunk[1..];
            byteCount -= 3;
        }
        if (byteCount == chunk.Length)
        {
            return LoadCore(chunk, name, environment);
        }
        using PooledArray<char> chars = new(byteCount);
        var count = Utf8CharEncoder.Encode(chunk, chars.AsSpan());
        return LoadCore(chars.AsSpan()[..count], name, environment);
    }

    // Source and chunk name already use this state's Lua string representation.
    internal LuaClosure LoadCore(
        ReadOnlySpan<char> chunk,
        string chunkName,
        LuaTable? environment = null
    )
    {
        // A source character compiles to at most about thirty bytes of prototype.
        Budget.Hold(chunk.Length * 32L);
        Prototype prototype;
        try
        {
            prototype = Parser.Parse(this, new(chunk.ToString()), chunkName);
        }
        finally
        {
            Budget.Release(chunk.Length * 32L);
        }

        return new(this, prototype, environment);
    }

    /// <summary>
    /// Loads encoded source bytes with a .NET chunk name. Byte-string mode preserves
    /// the source bytes, except for an initial UTF-8 BOM.
    /// </summary>
    public LuaClosure Load(
        ReadOnlySpan<byte> chunk,
        string? chunkName = null,
        string mode = "bt",
        LuaTable? environment = null
    )
    {
        return LoadCore(
            chunk,
            chunkName is null ? null : Platform.EncodeText(chunkName),
            mode,
            environment
        );
    }

    // Source is encoded bytes; an explicit chunk name already uses the Lua string representation.
    internal LuaClosure LoadCore(
        ReadOnlySpan<byte> chunk,
        string? chunkName = null,
        string mode = "bt",
        LuaTable? environment = null
    )
    {
        static bool AllowsMode(string mode, char chunkMode)
        {
            return mode.IndexOf(chunkMode) >= 0;
        }

        // Bytecode is never loaded: a crafted chunk could break the rules the compiler enforces.
        if (chunk.Length > 0 && chunk[0] == '\e')
            throw new Exception("attempt to load a binary chunk (mode is 't')");

        if (!AllowsMode(mode, 't'))
        {
            throw new Exception("attempt to load a text chunk (mode is 'b')");
        }

        Encoding encoding;
        if (Platform.StringMode == LuaStringMode.Bytes)
        {
            // Byte strings: like luaL_loadfile, skip a UTF-8 BOM and keep every other byte as one char.
            chunk = BomUtility.SkipUtf8Bom(chunk);
            encoding = Encoding.Latin1;
        }
        else
        {
            chunk = BomUtility.GetEncodingFromBytes(chunk, out encoding);
        }

        var charCount = encoding.GetCharCount(chunk);
        var pooled = ArrayPool<char>.Shared.Rent(charCount);
        try
        {
            var chars = pooled.AsSpan(0, charCount);
            encoding.GetChars(chunk, chars);
            chunkName ??= chars.ToString();

            return LoadCore(chars, chunkName, environment);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(pooled);
        }
    }

    internal UpValue GetOrAddUpValue(int registerIndex)
    {
        Budget.Debit(openUpValues.Length >> 3);
        foreach (ref var upValue in openUpValues.AsSpan())
        {
            if (upValue.RegisterIndex == registerIndex)
            {
                if (upValue.IsClosed)
                    upValue = UpValue.Open(this, registerIndex);
                return upValue;
            }
        }

        Budget.Charge(LuaHeapTracer.UpValueSize + 16);
        var newUpValue = UpValue.Open(this, registerIndex);
        openUpValues.Add(newUpValue);
        return newUpValue;
    }

    internal void CloseUpValues(int frameBase)
    {
        if (openUpValues.Length > 8)
            Budget.Debit(openUpValues.Length >> 3);
        for (var i = 0; i < openUpValues.Length; i++)
        {
            var upValue = openUpValues[i];

            if (upValue.RegisterIndex >= frameBase)
            {
                upValue.Close();
                openUpValues.RemoveAtSwapBack(i);
                i--;
            }
        }
    }

    internal void SuspendUpValues()
    {
        if (openUpValues.Length == 0)
            return;

        var reference = suspendedReference ??= new(this);
        foreach (var upValue in openUpValues.AsSpan())
            upValue.Suspend(reference);
    }

    internal void ResumeUpValues()
    {
        for (var i = 0; i < openUpValues.Length; i++)
        {
            if (!openUpValues[i].Resume(this))
                openUpValues.RemoveAtSwapBack(i--);
        }
    }

    internal ref LuaValue GetLocalReference(int registerIndex)
    {
        foreach (var upValue in openUpValues.AsSpan())
        {
            if (upValue.RegisterIndex == registerIndex && !upValue.IsClosed)
                return ref upValue.GetValueRef();
        }
        return ref Stack.Get(registerIndex);
    }

    public void Dispose()
    {
        if (CoreData == null)
            return;
        if (CoreData.CallStack.Count != 0)
        {
            throw new InvalidOperationException("This state is running! Call stack is not empty!!");
        }

        CoreData.Release();
        CoreData = null!;
    }
}

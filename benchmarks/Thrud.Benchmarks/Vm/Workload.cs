using System.Diagnostics;
using KeraLua;
using Thrud.Compiler;
using Thrud.Compiler.Assembly;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;

namespace Thrud.Benchmarks.Vm;

/// <summary>
/// The same program in C#, Lua, LuaJIT and bytecode. Each version has a function <c>run</c>, without parameters, that
/// gives the same number; or, if <see cref="EventCalls"/> is not 0, one that the host calls that many times with a
/// creature and an amount.
/// </summary>
public sealed class Workload(string name, Func<long> csharp, string lua, string thrud)
{
    private static readonly ulong[] s_results = new ulong[1];

    private Lua? _lua;
    private LuaJit? _luaJit;
    private int _luaRun;
    private Instance? _instance;
    private FunctionHandle _run;
    private Instance? _compiled;
    private FunctionHandle _compiledRun;
    private Instance? _translated;
    private FunctionHandle _translatedRun;

    public int EventCalls { get; init; }

    /// <summary>
    /// If not 0, the frames that the host runs after <c>run</c>: the result is then that of <c>total</c>. In Lua and C#,
    /// <c>run</c> goes through the frames itself.
    /// </summary>
    public int Frames { get; init; }

    /// <summary>The program in Thrud, for the ones the compiler can already build; the bytecode above is its hand-written version.</summary>
    public string? Source { get; init; }

    /// <summary>The hand-written bytecode, in assembly.</summary>
    public string Bytecode => thrud;

    /// <summary>The program in Lua 5.4.</summary>
    public string LuaSource => lua;

    /// <summary>Whether the result is an f64. All the versions must give exactly the same one.</summary>
    public bool IsFloat { get; init; }

    public override string ToString() => name;

    public void Prepare()
    {
        _lua = new Lua();
        _lua.PushCFunction(Game.LuaGetHp);
        _lua.SetGlobal("get_hp");
        _lua.PushCFunction(Game.LuaSetHp);
        _lua.SetGlobal("set_hp");
        if (_lua.DoString(lua))
        {
            throw new InvalidOperationException(_lua.ToString(-1));
        }

        _lua.GetGlobal("run");
        _luaRun = _lua.Ref(LuaRegistry.Index);

        var runtime = new ThrudRuntime();
        Game.Register(runtime);
        _instance = runtime.CreateInstance();
        using ThrudModule module = Assembler.Assemble("module bench\n" + thrud);
        Check(_instance.Load(module), _instance);
        _run = _instance.GetFunction("bench", "run");

        if (Source is not null)
        {
            _compiled = runtime.CreateInstance();
            using ThrudModule compiled = Compile("module bench\n" + Source, $"{name}.thrud");
            Check(_compiled.Load(compiled), _compiled);
            _compiledRun = _compiled.GetFunction("bench", "run");

            if (IlBackend.Create() is { } translator)
            {
                _translated = runtime.CreateInstance(new InstanceOptions { Translator = translator });
                Check(_translated.Load(compiled), _translated);
                _translatedRun = _translated.GetFunction("bench", "run");
            }
        }

        if (LuaJit.IsAvailable)
        {
            _luaJit = new LuaJit(LuaJitPrograms.For(this));
        }

        long expected = RunCSharp();
        if (RunLua() != expected || RunThrud() != expected || RunThrud() != RunCSharp()
            || (_compiled is not null && (RunCompiled() != expected || RunCompiled() != expected))
            || (_translated is not null && (RunIl() != expected || RunIl() != expected))
            || (_luaJit is not null && (RunLuaJit() != expected || RunLuaJit() != expected)))
        {
            throw new InvalidOperationException(
                $"{name}: C# gives {expected}, Lua {RunLua()}, LuaJIT {(_luaJit is null ? "-" : RunLuaJit())}, Thrud {RunThrud()} compiled Thrud {(_compiled is null ? "-" : RunCompiled())} and in IL {(_translated is null ? "-" : RunIl())}.");
        }
    }

    public void Close()
    {
        _instance?.Dispose();
        _compiled?.Dispose();
        _compiled = null;
        _translated?.Dispose();
        _translated = null;
        _lua?.Dispose();
        _luaJit?.Dispose();
        _luaJit = null;
    }

    public long RunCSharp()
    {
        Game.Target.Hp = 100;
        return csharp();
    }

    public long RunLua()
    {
        Lua lua = _lua!;
        Game.Target.Hp = 100;
        if (EventCalls == 0)
        {
            lua.RawGetInteger(LuaRegistry.Index, _luaRun);
            return CallLua(lua, 0);
        }

        long sum = 0;
        for (int i = 0; i < EventCalls; i++)
        {
            lua.RawGetInteger(LuaRegistry.Index, _luaRun);
            lua.PushInteger((long)Game.Handle);
            lua.PushInteger(i & 15);
            sum += CallLua(lua, 2);
        }

        return sum;
    }

    /// <summary>Whether LuaJIT runs this program: only if <c>lua51.dll</c> was found.</summary>
    public bool HasLuaJit => _luaJit is not null;

    public long RunLuaJit()
    {
        LuaJit luaJit = _luaJit ?? throw new InvalidOperationException("LuaJIT is not built: run benchmarks/luajit/build.ps1.");
        Game.Target.Hp = 100;
        if (EventCalls == 0)
        {
            return luaJit.Run(IsFloat);
        }

        long sum = 0;
        for (int i = 0; i < EventCalls; i++)
        {
            sum += luaJit.Run((long)Game.Handle, i & 15);
        }

        return sum;
    }

    /// <summary>The hand-written bytecode.</summary>
    public long RunThrud() => Run(_instance!, _run);

    /// <summary>What the compiler makes of <see cref="Source"/>.</summary>
    public long RunCompiled() => Run(_compiled!, _compiledRun);

    /// <summary>Whether the bytecode can be translated to IL: only with a JIT.</summary>
    public bool HasIl => _translated is not null;

    /// <summary>The same bytecode as <see cref="RunCompiled"/>, translated to IL.</summary>
    public long RunIl() => Run(_translated!, _translatedRun);

    /// <summary>
    /// Milliseconds from loading the compiled program in a new instance until it has run once, 10 times and 100 times.
    /// </summary>
    public double[] WarmUp(CodeTranslator? translator)
    {
        var runtime = new ThrudRuntime();
        Game.Register(runtime);
        using ThrudModule module = Compile("module bench\n" + Source, $"{name}.thrud");
        long start = Stopwatch.GetTimestamp();
        using Instance instance = runtime.CreateInstance(new InstanceOptions { Translator = translator });
        Check(instance.Load(module), instance);
        FunctionHandle run = instance.GetFunction("bench", "run");
        var times = new List<double>();
        for (int i = 1; i <= 100; i++)
        {
            Run(instance, run);
            if (i is 1 or 10 or 100)
            {
                times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
        }

        return [.. times];
    }

    private static ThrudModule Compile(string source, string path)
    {
        CompileResult result = Compilation.Create([SourceText.From(source, path)], [SourceText.From(Game.Api, "game/api.d.thrud")]).Emit();
        if (!result.Success)
        {
            throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
        }

        return ThrudModule.Load(result.Modules[0].File);
    }

    private long Run(Instance instance, FunctionHandle run)
    {
        Game.Target.Hp = 100;
        if (EventCalls == 0)
        {
            Check(instance.Invoke(run, [], s_results), instance);
            if (Frames > 0)
            {
                for (int i = 0; i < Frames; i++)
                {
                    instance.RunFrame(0.01, 0.01);
                }

                Check(instance.Invoke(instance.GetFunction("bench", "total"), [], s_results), instance);
            }

            return (long)s_results[0];
        }

        long sum = 0;
        Span<ulong> results = stackalloc ulong[1];
        for (int i = 0; i < EventCalls; i++)
        {
            Check(instance.Invoke(run, [Game.Handle, (uint)(i & 15)], results), instance);
            sum += (int)results[0];
        }

        return sum;
    }

    private long CallLua(Lua lua, int arguments)
    {
        if (lua.PCall(arguments, 1, 0) != LuaStatus.OK)
        {
            throw new InvalidOperationException(lua.ToString(-1));
        }

        long result = IsFloat ? BitConverter.DoubleToInt64Bits(lua.ToNumber(-1)) : lua.ToInteger(-1);
        lua.Pop(1);
        return result;
    }

    private void Check(Status status, Instance instance)
    {
        if (status != Status.Ok)
        {
            throw new InvalidOperationException($"{name}: {status} {instance.DescribeException(instance.TakeException())} {instance.LastTrap}");
        }
    }
}

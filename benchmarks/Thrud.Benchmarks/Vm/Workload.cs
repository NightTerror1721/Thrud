using KeraLua;
using Thrud.Compiler.Assembly;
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

    public int EventCalls { get; init; }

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
        Check(_instance.Load(module));
        _run = _instance.GetFunction("bench", "run");

        if (LuaJit.IsAvailable)
        {
            _luaJit = new LuaJit(LuaJitPrograms.For(this));
        }

        long expected = RunCSharp();
        if (RunLua() != expected || RunThrud() != expected || RunThrud() != RunCSharp()
            || (_luaJit is not null && (RunLuaJit() != expected || RunLuaJit() != expected)))
        {
            throw new InvalidOperationException(
                $"{name}: C# gives {expected}, Lua {RunLua()}, LuaJIT {(_luaJit is null ? "-" : RunLuaJit())} and Thrud {RunThrud()}.");
        }
    }

    public void Close()
    {
        _instance?.Dispose();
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

    public long RunThrud()
    {
        Instance instance = _instance!;
        Game.Target.Hp = 100;
        if (EventCalls == 0)
        {
            Check(instance.Invoke(_run, [], s_results));
            return (long)s_results[0];
        }

        long sum = 0;
        Span<ulong> results = stackalloc ulong[1];
        for (int i = 0; i < EventCalls; i++)
        {
            Check(instance.Invoke(_run, [Game.Handle, (uint)(i & 15)], results));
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

    private void Check(Status status)
    {
        if (status != Status.Ok)
        {
            throw new InvalidOperationException($"{name}: {status} {_instance!.DescribeException(_instance.TakeException())} {_instance.LastTrap}");
        }
    }
}

using System.Runtime.CompilerServices;
using KeraLua;
using Thrud.Runtime;

namespace Thrud.Benchmarks.Vm;

internal sealed class Creature
{
    public int Hp { get; set; } = 100;
}

/// <summary>The API of an imaginary game, offered to the three languages. They all do the same work in C#.</summary>
internal static unsafe class Game
{
    // First, because the rest uses it.
    private static readonly HandleTable<Creature> Creatures = new();

    public static readonly LuaFunction LuaGetHp = state =>
    {
        Lua lua = Lua.FromIntPtr(state);
        lua.PushInteger(Creatures.Get((ulong)lua.ToInteger(1))!.Hp);
        return 1;
    };

    public static readonly LuaFunction LuaSetHp = state =>
    {
        Lua lua = Lua.FromIntPtr(state);
        Creatures.Get((ulong)lua.ToInteger(1))!.Hp = (int)lua.ToInteger(2);
        return 0;
    };

    /// <summary>What get_hp does for LuaJIT, which reaches it through a C function, as Lua does.</summary>
    public static int HpOf(ulong handle) => Creatures.Get(handle)!.Hp;

    /// <summary>What set_hp does for LuaJIT.</summary>
    public static void SetHpOf(ulong handle, int hp) => Creatures.Get(handle)!.Hp = hp;

    /// <summary>
    /// The host module that compiled scripts import. Handles of the host are not in the compiler yet, so a creature
    /// is an i64 there; the functions behind it are the same.
    /// </summary>
    public const string Api = """
        module game.api

        extern fn get_hp(creature: i64) -> int
        extern fn set_hp(creature: i64, hp: int)
        """;

    public static Creature Target { get; } = new();

    public static ulong Handle { get; } = Creatures.Add(Target);

    public static void Register(ThrudRuntime runtime)
    {
        runtime.Register("game", "get_hp", "(handle) -> (i32)", &GetHp);
        runtime.Register("game", "set_hp", "(handle, i32)", &SetHp);
        runtime.Register("game.api", "get_hp", "(i64) -> (i32)", &GetHp);
        runtime.Register("game.api", "set_hp", "(i64, i32)", &SetHp);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int GetHp(Creature creature) => creature.Hp;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetHp(Creature creature, int hp) => creature.Hp = hp;

    private static Status GetHp(HostContext* context, ulong* window)
    {
        if (Creatures.Get(window[0]) is not { } creature)
        {
            return Status.InvalidHandle;
        }

        window[0] = (uint)creature.Hp;
        return Status.Ok;
    }

    private static Status SetHp(HostContext* context, ulong* window)
    {
        if (Creatures.Get(window[0]) is not { } creature)
        {
            return Status.InvalidHandle;
        }

        creature.Hp = (int)window[1];
        return Status.Ok;
    }
}

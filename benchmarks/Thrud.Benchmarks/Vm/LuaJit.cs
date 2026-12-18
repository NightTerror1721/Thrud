using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Thrud.Benchmarks.Vm;

/// <summary>
/// LuaJIT 2.1 in-process, through the Lua 5.1 C API of <c>lua51.dll</c>. The library is not in the repository:
/// <c>benchmarks/luajit/build.ps1</c> builds it from the official sources, and the project copies it next to the
/// program. Without it the LuaJIT columns are empty. <c>THRUD_LUAJIT</c> can name another copy of the library.
/// </summary>
internal sealed unsafe class LuaJit : IDisposable
{
    private const int RegistryIndex = -10000;
    private const int GlobalsIndex = -10002;
    private const int TypeNumber = 3;
    private const int TypeString = 4;

    private static readonly nint s_library = Load();

    private static readonly delegate* unmanaged[Cdecl]<nint> s_newState = (delegate* unmanaged[Cdecl]<nint>)Export("luaL_newstate");
    private static readonly delegate* unmanaged[Cdecl]<nint, void> s_openLibs = (delegate* unmanaged[Cdecl]<nint, void>)Export("luaL_openlibs");
    private static readonly delegate* unmanaged[Cdecl]<nint, void> s_close = (delegate* unmanaged[Cdecl]<nint, void>)Export("lua_close");
    private static readonly delegate* unmanaged[Cdecl]<nint, byte*, int> s_loadString = (delegate* unmanaged[Cdecl]<nint, byte*, int>)Export("luaL_loadstring");
    private static readonly delegate* unmanaged[Cdecl]<nint, int, int, int, int> s_pcall = (delegate* unmanaged[Cdecl]<nint, int, int, int, int>)Export("lua_pcall");
    private static readonly delegate* unmanaged[Cdecl]<nint, int, byte*, void> s_getField = (delegate* unmanaged[Cdecl]<nint, int, byte*, void>)Export("lua_getfield");
    private static readonly delegate* unmanaged[Cdecl]<nint, int, byte*, void> s_setField = (delegate* unmanaged[Cdecl]<nint, int, byte*, void>)Export("lua_setfield");
    private static readonly delegate* unmanaged[Cdecl]<nint, nint, int, void> s_pushCClosure = (delegate* unmanaged[Cdecl]<nint, nint, int, void>)Export("lua_pushcclosure");
    private static readonly delegate* unmanaged[Cdecl]<nint, nint, void> s_pushInteger = (delegate* unmanaged[Cdecl]<nint, nint, void>)Export("lua_pushinteger");
    private static readonly delegate* unmanaged[Cdecl]<nint, int, nint> s_toInteger = (delegate* unmanaged[Cdecl]<nint, int, nint>)Export("lua_tointeger");
    private static readonly delegate* unmanaged[Cdecl]<nint, int, double> s_toNumber = (delegate* unmanaged[Cdecl]<nint, int, double>)Export("lua_tonumber");
    private static readonly delegate* unmanaged[Cdecl]<nint, int, nuint*, byte*> s_toLString = (delegate* unmanaged[Cdecl]<nint, int, nuint*, byte*>)Export("lua_tolstring");
    private static readonly delegate* unmanaged[Cdecl]<nint, int, int> s_type = (delegate* unmanaged[Cdecl]<nint, int, int>)Export("lua_type");
    private static readonly delegate* unmanaged[Cdecl]<nint, int, void> s_setTop = (delegate* unmanaged[Cdecl]<nint, int, void>)Export("lua_settop");
    private static readonly delegate* unmanaged[Cdecl]<nint, int, int, void> s_rawGetI = (delegate* unmanaged[Cdecl]<nint, int, int, void>)Export("lua_rawgeti");
    private static readonly delegate* unmanaged[Cdecl]<nint, int, int> s_ref = (delegate* unmanaged[Cdecl]<nint, int, int>)Export("luaL_ref");

    private nint _state;
    private int _run;

    /// <summary>Whether <c>lua51.dll</c> was found.</summary>
    public static bool IsAvailable => s_library != 0;

    public LuaJit(string source)
    {
        if (!IsAvailable)
        {
            throw new InvalidOperationException("LuaJIT is not built: run benchmarks/luajit/build.ps1.");
        }

        _state = s_newState();
        s_openLibs(_state);
        Register("get_hp", &GetHp);
        Register("set_hp", &SetHp);
        if (Load(source) != 0 || s_pcall(_state, 0, 0, 0) != 0)
        {
            string error = ToText(-1);
            Dispose();
            throw new InvalidOperationException("LuaJIT: " + error);
        }

        fixed (byte* name = "run\0"u8)
        {
            s_getField(_state, GlobalsIndex, name);
        }

        _run = s_ref(_state, RegistryIndex);
    }

    /// <summary>
    /// Calls <c>run</c>. A result of 64-bit integer FFI type comes back as text, such as <c>-12LL</c>: Lua 5.1
    /// numbers are doubles, which cannot hold every i64.
    /// </summary>
    public long Run(bool isFloat)
    {
        s_rawGetI(_state, RegistryIndex, _run);
        return Call(0, isFloat);
    }

    public long Run(long creature, long amount)
    {
        s_rawGetI(_state, RegistryIndex, _run);
        s_pushInteger(_state, (nint)creature);
        s_pushInteger(_state, (nint)amount);
        return Call(2, isFloat: false);
    }

    public void Dispose()
    {
        if (_state != 0)
        {
            s_close(_state);
            _state = 0;
        }
    }

    private long Call(int arguments, bool isFloat)
    {
        if (s_pcall(_state, arguments, 1, 0) != 0)
        {
            throw new InvalidOperationException("LuaJIT: " + ToText(-1));
        }

        long result = s_type(_state, -1) switch
        {
            TypeNumber when isFloat => BitConverter.DoubleToInt64Bits(s_toNumber(_state, -1)),
            TypeNumber => s_toInteger(_state, -1),
            TypeString => long.Parse(ToText(-1).TrimEnd('L', 'U'), CultureInfo.InvariantCulture),
            int type => throw new InvalidOperationException($"LuaJIT: run gave a value of type {type}."),
        };
        s_setTop(_state, -2);
        return result;
    }

    private int Load(string source)
    {
        byte[] bytes = new byte[System.Text.Encoding.UTF8.GetByteCount(source) + 1];
        System.Text.Encoding.UTF8.GetBytes(source, bytes);
        fixed (byte* text = bytes)
        {
            return s_loadString(_state, text);
        }
    }

    private string ToText(int index)
    {
        nuint length;
        byte* text = s_toLString(_state, index, &length);
        return text is null ? "?" : System.Text.Encoding.UTF8.GetString(text, (int)length);
    }

    private void Register(string name, delegate* unmanaged[Cdecl]<nint, int> function)
    {
        s_pushCClosure(_state, (nint)function, 0);
        byte[] bytes = System.Text.Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* text = bytes)
        {
            s_setField(_state, GlobalsIndex, text);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int GetHp(nint state)
    {
        s_pushInteger(state, Game.HpOf((ulong)s_toInteger(state, 1)));
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int SetHp(nint state)
    {
        Game.SetHpOf((ulong)s_toInteger(state, 1), (int)s_toInteger(state, 2));
        return 0;
    }

    private static nint Load()
    {
        string? path = Environment.GetEnvironmentVariable("THRUD_LUAJIT");
        if (path is not null && NativeLibrary.TryLoad(path, out nint library))
        {
            return library;
        }

        return NativeLibrary.TryLoad("lua51", Assembly.GetExecutingAssembly(), null, out library)
            || NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, "lua51.dll"), out library)
            ? library
            : 0;
    }

    private static nint Export(string name) => s_library == 0 ? 0 : NativeLibrary.GetExport(s_library, name);
}

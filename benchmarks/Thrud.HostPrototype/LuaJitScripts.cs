using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Thrud.HostPrototype;

/// <summary>
/// LuaJIT 2.1 doing the same as <see cref="LuaScripts"/>, with the same script; and a third way that only LuaJIT
/// has: its FFI reads and writes the host's bodies in place, through a pointer, in the machine code of its traces.
/// </summary>
internal sealed unsafe partial class LuaJitScripts : IDisposable
{
    private const string Library = "lua51";
    private const int GlobalsIndex = -10002;

    private const string MemorySource = """

        local ffi = require("ffi")
        ffi.cdef[[ typedef struct { float px, py, pz, vx, vy, vz; } Body; ]]
        local pointer = ffi.typeof("Body*")
        function update_memory(address, n, dt)
          local bodies = ffi.cast(pointer, address)
          for i = 0, n - 1 do
            local b = bodies[i]
            b.px = b.px + b.vx * dt
            b.py = b.py + b.vy * dt
            b.pz = b.pz + b.vz * dt
            if b.py < 0 then b.py = -b.py; b.vy = -b.vy end
            b.vy = b.vy - g * dt
          end
        end
        """;

    // The C functions are static, so the world they work on is too.
    private static World? s_world;

    private readonly nint _state;

    public LuaJitScripts(World world)
    {
        s_world = world;
        _state = NewState();
        OpenLibs(_state);
        PushCClosure(_state, &GetBody, 0);
        SetField(_state, GlobalsIndex, "body");
        PushCClosure(_state, &SetBody, 0);
        SetField(_state, GlobalsIndex, "set_body");
        if (LoadString(_state, LuaScripts.Source + MemorySource) != 0)
        {
            throw Error();
        }

        Call(0, 0);
    }

    /// <summary>Whether <c>lua51.dll</c> was built: see <c>benchmarks/luajit/build.ps1</c>.</summary>
    public static bool IsAvailable { get; } = NativeLibrary.TryLoad(Library, typeof(LuaJitScripts).Assembly, null, out _);

    public void UpdateEach(float dt)
    {
        GetField(_state, GlobalsIndex, "update_each");
        PushNumber(_state, s_world!.Count);
        PushNumber(_state, dt);
        Call(2, 0);
    }

    public void LoadTables()
    {
        GetField(_state, GlobalsIndex, "load_bodies");
        PushNumber(_state, s_world!.Count);
        Call(1, 0);
    }

    public void UpdateTables(float dt)
    {
        GetField(_state, GlobalsIndex, "update_tables");
        PushNumber(_state, dt);
        Call(1, 0);
    }

    public double TablesChecksum()
    {
        GetField(_state, GlobalsIndex, "tables_checksum");
        Call(0, 1);
        double sum = ToNumber(_state, -1);
        SetTop(_state, -2);
        return sum;
    }

    public void UpdateMemory(float dt)
    {
        fixed (Body* first = s_world!.Bodies)
        {
            GetField(_state, GlobalsIndex, "update_memory");
            PushLightUserData(_state, first);
            PushNumber(_state, s_world.Count);
            PushNumber(_state, dt);
            Call(3, 0);
        }
    }

    public void Dispose() => Close(_state);

    private void Call(int arguments, int results)
    {
        if (PCall(_state, arguments, results, 0) != 0)
        {
            throw Error();
        }
    }

    private InvalidOperationException Error()
    {
        nuint length;
        byte* text = ToLString(_state, -1, &length);
        return new InvalidOperationException("LuaJIT: " + (text is null ? "?" : Encoding.UTF8.GetString(text, (int)length)));
    }

    // An index out of range gives no results, and the script fails on the nil: a Lua error must not cross .NET frames.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int GetBody(nint state)
    {
        Body[] bodies = s_world!.Bodies;
        nint i = ToInteger(state, 1);
        if ((nuint)i >= (nuint)bodies.Length)
        {
            return 0;
        }

        ref Body b = ref bodies[i];
        PushNumber(state, b.Position.X);
        PushNumber(state, b.Position.Y);
        PushNumber(state, b.Position.Z);
        PushNumber(state, b.Velocity.X);
        PushNumber(state, b.Velocity.Y);
        PushNumber(state, b.Velocity.Z);
        return 6;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int SetBody(nint state)
    {
        Body[] bodies = s_world!.Bodies;
        nint i = ToInteger(state, 1);
        if ((nuint)i >= (nuint)bodies.Length)
        {
            return 0;
        }

        ref Body b = ref bodies[i];
        b.Position.X = (float)ToNumber(state, 2);
        b.Position.Y = (float)ToNumber(state, 3);
        b.Position.Z = (float)ToNumber(state, 4);
        b.Velocity.X = (float)ToNumber(state, 5);
        b.Velocity.Y = (float)ToNumber(state, 6);
        b.Velocity.Z = (float)ToNumber(state, 7);
        return 0;
    }

    [LibraryImport(Library, EntryPoint = "luaL_newstate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint NewState();

    [LibraryImport(Library, EntryPoint = "luaL_openlibs")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void OpenLibs(nint state);

    [LibraryImport(Library, EntryPoint = "lua_close")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void Close(nint state);

    [LibraryImport(Library, EntryPoint = "luaL_loadstring", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int LoadString(nint state, string source);

    [LibraryImport(Library, EntryPoint = "lua_pcall")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PCall(nint state, int arguments, int results, int handler);

    [LibraryImport(Library, EntryPoint = "lua_getfield", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void GetField(nint state, int index, string name);

    [LibraryImport(Library, EntryPoint = "lua_setfield", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void SetField(nint state, int index, string name);

    [LibraryImport(Library, EntryPoint = "lua_pushcclosure")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void PushCClosure(nint state, delegate* unmanaged[Cdecl]<nint, int> function, int upvalues);

    [LibraryImport(Library, EntryPoint = "lua_pushlightuserdata")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void PushLightUserData(nint state, void* pointer);

    [LibraryImport(Library, EntryPoint = "lua_pushnumber")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void PushNumber(nint state, double value);

    [LibraryImport(Library, EntryPoint = "lua_tonumber")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial double ToNumber(nint state, int index);

    [LibraryImport(Library, EntryPoint = "lua_tointeger")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint ToInteger(nint state, int index);

    [LibraryImport(Library, EntryPoint = "lua_tolstring")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte* ToLString(nint state, int index, nuint* length);

    [LibraryImport(Library, EntryPoint = "lua_settop")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void SetTop(nint state, int index);
}

using KeraLua;

namespace Thrud.HostPrototype;

/// <summary>
/// Lua 5.4 doing the same: with the bodies in the host, read and written through C functions, one call each way
/// per body; and with the bodies in Lua tables, with no crossing, to see the cost of the interpreter alone.
/// </summary>
internal sealed class LuaScripts : IDisposable
{
    /// <summary>It is also Lua 5.1, so <see cref="LuaJitScripts"/> runs it too.</summary>
    internal const string Source = """
        local g = 9.8
        local function advance(px, py, pz, vx, vy, vz, dt)
          px = px + vx * dt
          py = py + vy * dt
          pz = pz + vz * dt
          if py < 0 then py = -py; vy = -vy end
          vy = vy - g * dt
          return px, py, pz, vx, vy, vz
        end

        function update_each(n, dt)
          for i = 0, n - 1 do
            local px, py, pz, vx, vy, vz = body(i)
            set_body(i, advance(px, py, pz, vx, vy, vz, dt))
          end
        end

        local bodies = {}
        function load_bodies(n)
          for i = 0, n - 1 do
            local px, py, pz, vx, vy, vz = body(i)
            bodies[i + 1] = { px = px, py = py, pz = pz, vx = vx, vy = vy, vz = vz }
          end
        end

        function tables_checksum()
          local sum = 0
          for i = 1, #bodies do
            local b = bodies[i]
            sum = sum + b.px + b.py + b.pz + b.vx + b.vy + b.vz
          end
          return sum
        end

        function update_tables(dt)
          for i = 1, #bodies do
            local b = bodies[i]
            b.px = b.px + b.vx * dt
            b.py = b.py + b.vy * dt
            b.pz = b.pz + b.vz * dt
            if b.py < 0 then b.py = -b.py; b.vy = -b.vy end
            b.vy = b.vy - g * dt
          end
        end
        """;

    private readonly Lua _lua = new();
    private readonly World _world;

    // Kept here: Lua holds only a pointer to them.
    private readonly LuaFunction _body;
    private readonly LuaFunction _setBody;

    public LuaScripts(World world)
    {
        _world = world;
        _body = GetBody;
        _setBody = SetBody;
        _lua.PushCFunction(_body);
        _lua.SetGlobal("body");
        _lua.PushCFunction(_setBody);
        _lua.SetGlobal("set_body");
        if (_lua.DoString(Source))
        {
            throw new InvalidOperationException(_lua.ToString(-1));
        }
    }

    public void UpdateEach(float dt)
    {
        _lua.GetGlobal("update_each");
        _lua.PushInteger(_world.Count);
        _lua.PushNumber(dt);
        Call(2);
    }

    public void LoadTables()
    {
        _lua.GetGlobal("load_bodies");
        _lua.PushInteger(_world.Count);
        Call(1);
    }

    public void UpdateTables(float dt)
    {
        _lua.GetGlobal("update_tables");
        _lua.PushNumber(dt);
        Call(1);
    }

    public double TablesChecksum()
    {
        _lua.GetGlobal("tables_checksum");
        if (_lua.PCall(0, 1, 0) != LuaStatus.OK)
        {
            throw new InvalidOperationException(_lua.ToString(-1));
        }

        double sum = _lua.ToNumber(-1);
        _lua.Pop(1);
        return sum;
    }

    public void Dispose() => _lua.Dispose();

    private void Call(int arguments)
    {
        if (_lua.PCall(arguments, 0, 0) != LuaStatus.OK)
        {
            throw new InvalidOperationException(_lua.ToString(-1));
        }
    }

    private int GetBody(IntPtr state)
    {
        Lua lua = Lua.FromIntPtr(state);
        // An exception must not cross Lua's C frames: an index out of range is a Lua error.
        long i = lua.ToInteger(1);
        if ((ulong)i >= (ulong)_world.Count)
        {
            return lua.Error("no such body");
        }

        ref Body b = ref _world.Bodies[i];
        lua.PushNumber(b.Position.X);
        lua.PushNumber(b.Position.Y);
        lua.PushNumber(b.Position.Z);
        lua.PushNumber(b.Velocity.X);
        lua.PushNumber(b.Velocity.Y);
        lua.PushNumber(b.Velocity.Z);
        return 6;
    }

    private int SetBody(IntPtr state)
    {
        Lua lua = Lua.FromIntPtr(state);
        long i = lua.ToInteger(1);
        if ((ulong)i >= (ulong)_world.Count)
        {
            return lua.Error("no such body");
        }

        ref Body b = ref _world.Bodies[i];
        b.Position.X = (float)lua.ToNumber(2);
        b.Position.Y = (float)lua.ToNumber(3);
        b.Position.Z = (float)lua.ToNumber(4);
        b.Velocity.X = (float)lua.ToNumber(5);
        b.Velocity.Y = (float)lua.ToNumber(6);
        b.Velocity.Z = (float)lua.ToNumber(7);
        return 0;
    }
}

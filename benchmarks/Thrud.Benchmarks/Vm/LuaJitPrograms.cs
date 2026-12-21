namespace Thrud.Benchmarks.Vm;

/// <summary>
/// The programs for LuaJIT. LuaJIT speaks Lua 5.1, so most programs run unchanged; the ones that use what Lua
/// 5.3 added (integer operators <c>//</c>, <c>&amp;</c>, <c>~</c>, <c>&gt;&gt;</c> and 64-bit integers) are
/// written here with the <c>bit</c> library and FFI integers, which is how LuaJIT code does it. They must give
/// exactly the result of the other languages.
/// </summary>
internal static class LuaJitPrograms
{
    public static string For(Workload workload) => workload.ToString() switch
    {
        // Lua 5.1 numbers are doubles; the hash overflows, so it needs 64-bit FFI integers, which wrap like C#'s.
        "loop" => """
            local bit = require("bit")
            local bxor, rshift = bit.bxor, bit.rshift
            function run()
              local sum = 1LL
              for i = 0, 999999 do
                sum = bxor(sum * 31 + i, rshift(sum, 7))
              end
              return tostring(sum)
            end
            """,

        // Lua 5.1 has no to-be-closed variables: the cleanup is called on the way out, as LuaJIT code does it.
        "cleanup" => """
            local function take(p, i)
              p.open = p.open + 1
              p.total = (p.total + i) % 1000003
              return p
            end
            local function step(p, i)
              local lease = take(p, i)
              local n = lease.open
              p.total = (p.total * 3 + 1) % 1000003
              lease.open = lease.open - 1
              return n
            end
            function run()
              local p = { open = 0, total = 0 }
              local sum = 0
              for i = 0, 99999 do sum = (sum + step(p, i)) % 1000003 end
              return (sum + p.total + p.open) % 1000003
            end
            """,

        "states" => """
            local band = require("bit").band
            function run()
              local state, score = 0, 0
              for i = 0, 999999 do
                if state == 0 then
                  score = score + 1
                  state = 1
                elseif state == 1 then
                  score = score + 2
                  if band(i, 1) == 0 then state = 2 else state = 3 end
                elseif state == 2 then
                  score = score + 3
                  state = 3
                elseif state == 3 then
                  score = score + band(i, 7)
                  state = 4
                else
                  score = score - 1
                  state = 0
                end
              end
              return score
            end
            """,

        // The dispatch programs only use "//" on positive numbers.
        _ => workload.LuaSource.Replace("self.b * self.h // 2", "math.floor(self.b * self.h / 2)", StringComparison.Ordinal),
    };
}

using System.Diagnostics;
using Thrud.HostPrototype;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;

// The prototype host: the same frame of N bodies, done by C#, by a Thrud script in three ways of crossing the
// boundary, by Lua in two and by LuaJIT in three. "dotnet run -c Release -- [bodies]" on CoreCLR; published with
// NativeAOT, the same.
int count = args.Length > 0 ? int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture) : 10_000;
const float Dt = 1f / 60;
const int CheckFrames = 30;

var world = new World(count);
long compileStart = Stopwatch.GetTimestamp();
ThrudModule module = Scripts.Compile();
double compileMs = Stopwatch.GetElapsedTime(compileStart).TotalMilliseconds;

var runtime = new ThrudRuntime();
Scripts.Register(runtime);
using Instance instance = runtime.CreateInstance(new InstanceOptions { UserData = world });
Check(instance.Load(module));
module.Dispose();
FunctionHandle update = instance.GetFunction("sim", "update");
FunctionHandle updateEach = instance.GetFunction("sim", "updateEach");
FunctionHandle step = instance.GetFunction("sim", "step");
using var lua = new LuaScripts(world);
using LuaJitScripts? luaJit = LuaJitScripts.IsAvailable ? new LuaJitScripts(world) : null;

var variants = new List<(string Name, string Crossings, Action Frame, Action? Setup, Func<double>? Checksum)>
{
    ("C#", "none", CSharp, null, null),
    ("Thrud, batched entry", "1 call into the script", Batched, null, null),
    ("Thrud, host calls per body", "2 host calls per body", Each, null, null),
    ("Thrud, entry per body", "1 call into the script per body", PerBody, null, null),
    ("Lua, host calls per body", "2 C calls per body", () => lua.UpdateEach(Dt), null, null),
    ("Lua, bodies in tables", "none", () => lua.UpdateTables(Dt), lua.LoadTables, lua.TablesChecksum),
};
if (luaJit is not null)
{
    variants.Add(("LuaJIT, host calls per body", "2 C calls per body", () => luaJit.UpdateEach(Dt), null, null));
    variants.Add(("LuaJIT, bodies in tables", "none", () => luaJit.UpdateTables(Dt), luaJit.LoadTables, luaJit.TablesChecksum));
    variants.Add(("LuaJIT, FFI on host memory", "1 call into the script", () => luaJit.UpdateMemory(Dt), null, null));
}
else
{
    Console.WriteLine("LuaJIT is not built, so its versions are missing: run benchmarks/luajit/build.ps1.");
}

// PublishAot turns IsDynamicCodeSupported off in every build; only a NativeAOT program has compiled no method.
bool isNativeAot = System.Runtime.JitInfo.GetCompiledMethodCount() == 0;
Console.WriteLine($"{(isNativeAot ? "NativeAOT" : "CoreCLR")} {Environment.Version}. {count:N0} bodies; script compiled in {compileMs:F1} ms (first compile, cold).");

// Each version runs the same frames from the same start and must leave the same bodies.
world.Reset();
for (int f = 0; f < CheckFrames; f++)
{
    CSharp();
}

double expected = world.Checksum();
foreach ((string name, _, Action frame, Action? setup, Func<double>? checksum) in variants)
{
    world.Reset();
    setup?.Invoke();
    for (int f = 0; f < CheckFrames; f++)
    {
        frame();
    }

    // Lua computes in doubles and the others in f32. Its tables stay in Lua, which gives their checksum.
    double sum = checksum is null ? world.Checksum() : checksum();
    bool same = name.StartsWith("Lua", StringComparison.Ordinal) ? Math.Abs(sum - expected) <= Math.Abs(expected) * 1e-4 : sum == expected;
    if (!same)
    {
        throw new InvalidOperationException($"{name} gives {sum}, C# {expected}.");
    }
}

Console.WriteLine($"{"Version",-28} {"µs/frame",10} {"ns/body",9} {"÷ C#",7}  Crossings");
double csharp = 0;
foreach ((string name, string crossings, Action frame, Action? setup, _) in variants)
{
    world.Reset();
    setup?.Invoke();
    double us = Measure(frame);
    if (csharp == 0)
    {
        csharp = us;
    }

    Console.WriteLine($"{name,-28} {us,10:F1} {us * 1000 / count,9:F2} {us / csharp,7:F1}  {crossings}");
}

void CSharp()
{
    foreach (ref Body b in world.Bodies.AsSpan())
    {
        World.Advance(ref b, Dt);
    }
}

unsafe void Batched()
{
    fixed (Body* first = world.Bodies)
    {
        Check(instance.Invoke(update, [(ulong)first, (ulong)world.Count, BitConverter.SingleToUInt32Bits(Dt)], []));
    }
}

void Each() => Check(instance.Invoke(updateEach, [BitConverter.SingleToUInt32Bits(Dt)], []));

void PerBody()
{
    Span<ulong> arguments = stackalloc ulong[7];
    Span<ulong> results = stackalloc ulong[6];
    arguments[6] = BitConverter.SingleToUInt32Bits(Dt);
    foreach (ref Body b in world.Bodies.AsSpan())
    {
        arguments[0] = BitConverter.SingleToUInt32Bits(b.Position.X);
        arguments[1] = BitConverter.SingleToUInt32Bits(b.Position.Y);
        arguments[2] = BitConverter.SingleToUInt32Bits(b.Position.Z);
        arguments[3] = BitConverter.SingleToUInt32Bits(b.Velocity.X);
        arguments[4] = BitConverter.SingleToUInt32Bits(b.Velocity.Y);
        arguments[5] = BitConverter.SingleToUInt32Bits(b.Velocity.Z);
        Check(instance.Invoke(step, arguments, results));
        b.Position.X = BitConverter.UInt32BitsToSingle((uint)results[0]);
        b.Position.Y = BitConverter.UInt32BitsToSingle((uint)results[1]);
        b.Position.Z = BitConverter.UInt32BitsToSingle((uint)results[2]);
        b.Velocity.X = BitConverter.UInt32BitsToSingle((uint)results[3]);
        b.Velocity.Y = BitConverter.UInt32BitsToSingle((uint)results[4]);
        b.Velocity.Z = BitConverter.UInt32BitsToSingle((uint)results[5]);
    }
}

void Check(Status status)
{
    if (status != Status.Ok)
    {
        throw new InvalidOperationException($"{status}: {instance.LastTrap}");
    }
}

// The median frame of the second half of 0.8 s of frames, as the other quick benchmarks measure.
static double Measure(Action frame)
{
    var times = new List<double>();
    long end = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 8 / 10;
    while (Stopwatch.GetTimestamp() < end || times.Count < 20)
    {
        long start = Stopwatch.GetTimestamp();
        frame();
        times.Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds);
    }

    List<double> second = [.. times.Skip(times.Count / 2).Order()];
    return second[second.Count / 2];
}

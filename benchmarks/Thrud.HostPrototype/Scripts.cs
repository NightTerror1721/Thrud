using Thrud.Compiler;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;

namespace Thrud.HostPrototype;

/// <summary>
/// The game's API as a host module, the script that moves the bodies, and the host functions behind the API.
/// A body crosses as six <c>f32</c> registers, its leaves, in the order of its fields.
/// </summary>
internal static unsafe class Scripts
{
    public const string Api = """
        module game.world

        public struct Vec3 {
            var x: f32
            var y: f32
            var z: f32
        }

        public struct Body {
            var position: Vec3
            var velocity: Vec3
        }

        extern fn count() -> int
        extern fn body(i: int) -> Body
        extern fn setBody(i: int, b: Body)
        """;

    public const string Script = """
        module sim

        import game.world.{Body, count, body, setBody}

        fn advance(ref b: Body, dt: f32) {
            b.position.x += b.velocity.x * dt
            b.position.y += b.velocity.y * dt
            b.position.z += b.velocity.z * dt
            if b.position.y < 0 {
                b.position.y = -b.position.y
                b.velocity.y = -b.velocity.y
            }

            b.velocity.y -= 9.8 * dt
        }

        // Batched entry: the host calls once per frame with a view of its bodies.
        public fn update(bodies: Span<Body>, dt: f32) {
            for ref b in bodies { advance(ref b, dt) }
        }

        // One crossing to read each body and one to write it back.
        public fn updateEach(dt: f32) {
            for i in 0..count() {
                var b = body(i)
                advance(ref b, dt)
                setBody(i, b)
            }
        }

        // The host calls once per body.
        public fn step(b: Body, dt: f32) -> Body {
            var c = b
            advance(ref c, dt)
            return c
        }
        """;

    public static void Register(ThrudRuntime runtime)
    {
        runtime.Register("game.world", "count", "() -> (i32)", &Count);
        runtime.Register("game.world", "body", "(i32) -> (f32, f32, f32, f32, f32, f32)", &GetBody);
        runtime.Register("game.world", "setBody", "(i32, f32, f32, f32, f32, f32, f32) -> ()", &SetBody);
    }

    /// <summary>Compiles the script against the API; the compiler runs in the host, as it does for mods.</summary>
    public static ThrudModule Compile()
    {
        CompileResult result = Compilation.Create([SourceText.From(Script, "sim.thrud")], [SourceText.From(Api, "game/world.d.thrud")]).Emit();
        if (!result.Success)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
        }

        return ThrudModule.Load(result.Modules[0].File);
    }

    private static World Of(HostContext* context) => (World)context->UserData!;

    private static Status Count(HostContext* context, ulong* window)
    {
        window[0] = (uint)Of(context).Count;
        return Status.Ok;
    }

    private static Status GetBody(HostContext* context, ulong* window)
    {
        Body[] bodies = Of(context).Bodies;
        uint i = (uint)window[0];
        if (i >= (uint)bodies.Length)
        {
            return context->Fail("No such body.");
        }

        ref Body b = ref bodies[i];
        window[0] = BitConverter.SingleToUInt32Bits(b.Position.X);
        window[1] = BitConverter.SingleToUInt32Bits(b.Position.Y);
        window[2] = BitConverter.SingleToUInt32Bits(b.Position.Z);
        window[3] = BitConverter.SingleToUInt32Bits(b.Velocity.X);
        window[4] = BitConverter.SingleToUInt32Bits(b.Velocity.Y);
        window[5] = BitConverter.SingleToUInt32Bits(b.Velocity.Z);
        return Status.Ok;
    }

    private static Status SetBody(HostContext* context, ulong* window)
    {
        Body[] bodies = Of(context).Bodies;
        uint i = (uint)window[0];
        if (i >= (uint)bodies.Length)
        {
            return context->Fail("No such body.");
        }

        ref Body b = ref bodies[i];
        b.Position.X = BitConverter.UInt32BitsToSingle((uint)window[1]);
        b.Position.Y = BitConverter.UInt32BitsToSingle((uint)window[2]);
        b.Position.Z = BitConverter.UInt32BitsToSingle((uint)window[3]);
        b.Velocity.X = BitConverter.UInt32BitsToSingle((uint)window[4]);
        b.Velocity.Y = BitConverter.UInt32BitsToSingle((uint)window[5]);
        b.Velocity.Z = BitConverter.UInt32BitsToSingle((uint)window[6]);
        return Status.Ok;
    }
}

using System.Runtime.InteropServices;

namespace Thrud.HostPrototype;

[StructLayout(LayoutKind.Sequential)]
internal struct Vec3
{
    public float X;
    public float Y;
    public float Z;
}

/// <summary>A host object: what the game keeps of a moving body, in the same layout as the script's <c>Body</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Body
{
    public Vec3 Position;
    public Vec3 Velocity;
}

/// <summary>The bodies of the game, in one array that the GC does not move, so a script can see it as a span.</summary>
internal sealed class World
{
    public const float Gravity = 9.8f;

    public World(int count)
    {
        Bodies = GC.AllocateArray<Body>(count, pinned: true);
        Reset();
    }

    public Body[] Bodies { get; }

    public int Count => Bodies.Length;

    /// <summary>The same start for every language: positions and velocities from the index.</summary>
    public void Reset()
    {
        for (int i = 0; i < Bodies.Length; i++)
        {
            Bodies[i] = new Body
            {
                Position = new Vec3 { X = i % 100, Y = 1 + (i % 7), Z = i / 100 },
                Velocity = new Vec3 { X = (i % 3) - 1, Y = 2 + (i % 5), Z = (i % 2) - 0.5f },
            };
        }
    }

    /// <summary>One frame of one body: move, bounce off the ground, fall. Every language does exactly this.</summary>
    public static void Advance(ref Body b, float dt)
    {
        b.Position.X += b.Velocity.X * dt;
        b.Position.Y += b.Velocity.Y * dt;
        b.Position.Z += b.Velocity.Z * dt;
        if (b.Position.Y < 0)
        {
            b.Position.Y = -b.Position.Y;
            b.Velocity.Y = -b.Velocity.Y;
        }

        b.Velocity.Y -= Gravity * dt;
    }

    /// <summary>A sum of every coordinate, to check that the languages did the same work.</summary>
    public double Checksum()
    {
        double sum = 0;
        foreach (ref Body b in Bodies.AsSpan())
        {
            sum += b.Position.X + b.Position.Y + b.Position.Z + b.Velocity.X + b.Velocity.Y + b.Velocity.Z;
        }

        return sum;
    }
}

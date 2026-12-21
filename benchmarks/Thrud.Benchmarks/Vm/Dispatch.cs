namespace Thrud.Benchmarks.Vm;

/// <summary>
/// Calls through an abstract class and through an interface, over an array of 300 objects read a million times.
/// "1" uses one class everywhere, so every call site always sees the same type; "3" cycles through three.
/// </summary>
internal static class Dispatch
{
    private const int Count = 300;
    private const int Rounds = 3334;

    public static Workload[] All { get; } =
    [
        Make("virtual1", isInterface: false, ["Sq", "Sq", "Sq"]),
        Make("virtual3", isInterface: false, ["Sq", "Rect", "Tri"]),
        Make("iface1", isInterface: true, ["Sq", "Sq", "Sq"]),
        Make("iface3", isInterface: true, ["Sq", "Rect", "Tri"]),
    ];

    private static Workload Make(string name, bool isInterface, string[] kinds) =>
        new(name, () => CSharp(isInterface, kinds), Lua(kinds), Thrud(isInterface, kinds)) { Source = Source(isInterface, kinds) };

    private static long CSharp(bool isInterface, string[] kinds)
    {
        var shapes = new Base[Count];
        var ifaces = new IShape[Count];
        for (int i = 0; i < Count; i++)
        {
            shapes[i] = kinds[i % 3] switch { "Sq" => new Sq(), "Rect" => new Rect(), _ => new Tri() };
            ifaces[i] = shapes[i];
        }

        long sum = 0;
        for (int round = 0; round < Rounds; round++)
        {
            if (isInterface)
            {
                foreach (IShape shape in ifaces)
                {
                    sum += shape.Area();
                }
            }
            else
            {
                foreach (Base shape in shapes)
                {
                    sum += shape.Area();
                }
            }
        }

        return sum;
    }

    private static string Lua(string[] kinds) => $$"""
        local Sq = {} Sq.__index = Sq
        function Sq:area() return self.s * self.s end
        local Rect = {} Rect.__index = Rect
        function Rect:area() return self.w * self.h end
        local Tri = {} Tri.__index = Tri
        function Tri:area() return self.b * self.h // 2 end
        local function make(kind)
          if kind == 0 then return setmetatable({ s = 5 }, Sq) end
          if kind == 1 then return setmetatable({ w = 3, h = 4 }, Rect) end
          return setmetatable({ b = 4, h = 6 }, Tri)
        end
        local kinds = { {{string.Join(", ", kinds.Select(Kind))}} }
        function run()
          local shapes = {}
          for i = 1, {{Count}} do shapes[i] = make(kinds[(i - 1) % 3 + 1]) end
          local sum = 0
          for round = 1, {{Rounds}} do
            for i = 1, {{Count}} do sum = sum + shapes[i]:area() end
          end
          return sum
        end
        """;

    private static int Kind(string kind) => kind switch { "Sq" => 0, "Rect" => 1, _ => 2 };

    private static string Thrud(bool isInterface, string[] kinds)
    {
        string fill = string.Concat(kinds.Select((kind, j) => $"""
              New o, {kind}
            {Fields(kind)}
              AddK32 t, i, {j}
              StElemRef o, shapes, t
              RefRelease o

            """));
        string call = isInterface
            ? """
                  CallIface w0, Shape, Shape.area
              """
            : "      CallVirt w0, Base.area, Base";
        return $$"""
            interface Shape {
              area() -> (i32)
            }
            abstract class Base {
              virtual area
              impl Shape = virtual area
            }
            class Sq : Base {
              s: i32
              override area = sq_area
            }
            class Rect : Base {
              w: i32
              h: i32
              override area = rect_area
            }
            class Tri : Base {
              b: i32
              h: i32
              override area = tri_area
            }
            array Shapes = ref
            fn sq_area(self: ref) -> (i32) {
              var r
              LdFld32 r, self, Sq.s
              Mul32 r, r, r
              Ret1 r
            }
            fn rect_area(self: ref) -> (i32) {
              var r, t
              LdFld32 r, self, Rect.w
              LdFld32 t, self, Rect.h
              Mul32 r, r, t
              Ret1 r
            }
            fn tri_area(self: ref) -> (i32) {
              var r, t
              LdFld32 r, self, Tri.b
              LdFld32 t, self, Tri.h
              Mul32 r, r, t
              ShrSK32 r, r, 1
              Ret1 r
            }
            public fn run() -> (i64) {
              strong shapes, o
              var n, i, t, rounds, limit, sum
              window 1
              LoadK32 n, {{Count}}
              NewArray shapes, n, Shapes
              LoadK32 i, 0
            fill:
            {{fill}}  AddK32 i, i, 3
              JmpLtS32 i, n, fill
              LoadK64 sum, 0
              LoadK32 rounds, 0
              LoadK32 limit, {{Rounds}}
            outer:
              LoadK32 i, 0
            inner:
              LdElemRefB w0, shapes, i
            {{call}}
              ExtS32To64 w0, w0
              Add64 sum, sum, w0
              AddK32 i, i, 1
              JmpLtS32 i, n, inner
              AddK32 rounds, rounds, 1
              JmpLtS32 rounds, limit, outer
              Ret1 sum
            }
            """;
    }

    /// <summary>The program in Thrud.</summary>
    private static string Source(bool isInterface, string[] kinds)
    {
        string fill = string.Concat(kinds.Select((kind, j) => $"""
                    shapes[i + {j}] = {kind}()

            """));
        string type = isInterface ? "Shape" : "Base";
        return $$"""
            interface Shape { fn area() -> int }

            abstract class Base : Shape {
                abstract fn area() -> int
            }

            class Sq : Base {
                let s = 5
                override fn area() -> int => s * s
            }

            class Rect : Base {
                let w = 3
                let h = 4
                override fn area() -> int => w * h
            }

            class Tri : Base {
                let b = 4
                let h = 6
                override fn area() -> int => b * h >> 1
            }

            public fn run() -> i64 {
                let shapes: {{type}}[] = Array({{Count}}, fill: Sq())
                var i = 0
                while i < shapes.length {
            {{fill}}        i += 3
                }

                var sum: i64 = 0
                for round in 0..{{Rounds}} {
                    for shape in shapes {
                        sum += shape.area()
                    }
                }

                return sum
            }
            """;
    }

    private static string Fields(string kind) => kind switch
    {
        "Sq" => "  LoadK32 t, 5\n  StFld32 t, o, Sq.s",
        "Rect" => "  LoadK32 t, 3\n  StFld32 t, o, Rect.w\n  LoadK32 t, 4\n  StFld32 t, o, Rect.h",
        _ => "  LoadK32 t, 4\n  StFld32 t, o, Tri.b\n  LoadK32 t, 6\n  StFld32 t, o, Tri.h",
    };

    private interface IShape
    {
        public int Area();
    }

    private abstract class Base : IShape
    {
        public abstract int Area();
    }

    private sealed class Sq : Base
    {
        private readonly int _s = 5;

        public override int Area() => _s * _s;
    }

    private sealed class Rect : Base
    {
        private readonly int _w = 3, _h = 4;

        public override int Area() => _w * _h;
    }

    private sealed class Tri : Base
    {
        private readonly int _b = 4, _h = 6;

        public override int Area() => (_b * _h) >> 1;
    }
}

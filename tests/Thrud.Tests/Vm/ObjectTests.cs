using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Vm;

public sealed class ObjectTests
{
    private const string Node = """
        class Node {
          next: ref
          value: i32
          tag: u8
          delta: i16
          back: weak
        }

        """;

    [Fact]
    public void FieldsKeepTheirWidthAndSign()
    {
        using var script = new Script(Node + """
            public fn f() -> (i32) {
              strong n
              var a, b
              New n, Node
              LoadK32 a, -2
              StFld8 a, n, Node.tag
              StFld16 a, n, Node.delta
              StFld32 a, n, Node.value
              LdFld8U a, n, Node.tag        ; 254
              LdFld16S b, n, Node.delta     ; -2
              Add32 a, a, b
              LdFld16U b, n, Node.delta     ; 65534
              Add32 a, a, b
              LdFld8S b, n, Node.tag        ; -2
              Add32 a, a, b
              LdFld32 b, n, Node.value      ; -2
              Add32 a, a, b
              Ret1 a
            }
            """);
        Assert.Equal(254u - 2 + 65534 - 2 - 2, script.Call("f"));
        script.AssertNoLeaks();
    }

    [Fact]
    public void VeryLongListsAreFreedWithoutRecursion()
    {
        using var script = new Script(Node + """
            public fn f(count: i32) -> (i32) {
              strong head, n
              var i, sum
              LoadK32 i, 0
            build:
              New n, Node
              StFld32 i, n, Node.value
              StFldRef head, n, Node.next
              RefMove head, n
              AddK32 i, i, 1
              JmpLtS32 i, count, build
              LoadK32 sum, 0
              RefMove n, head
            walk:
              LdFld32 i, n, Node.value
              Add32 sum, sum, i
              LdFldRef n, n, Node.next
              JmpIfNotNull n, walk
              Ret1 sum
            }
            public fn drop(count: i32) {
              strong head, n
              var i
              LoadK32 i, 0
            build:
              New n, Node
              StFldRef head, n, Node.next
              RefMove head, n
              AddK32 i, i, 1
              JmpLtS32 i, count, build
              Ret0
            }
            """);
        Assert.Equal(499_500ul, script.Call("f", 1000));
        script.AssertNoLeaks();
        script.Call("drop", 1_000_000);
        script.AssertNoLeaks();
    }

    /// <summary>With sizes at both sides of each limit between classes of blocks.</summary>
    [Fact]
    public unsafe void NewObjectsAreZeroedWhateverTheirSize()
    {
        int[] fields = [0, 1, 2, 3, 4, 5, 61, 62, 63, 94, 95, 126, 127, 190, 191, 253, 254, 255, 300];
        var text = new System.Text.StringBuilder();
        foreach (int count in fields)
        {
            text.Append($"class C{count} {{\n");
            for (int i = 0; i < count; i++)
            {
                text.Append($"  f{i}: i64\n");
            }

            text.Append($"}}\npublic fn make{count}() -> (ref) {{\n  strong o\n  New o, C{count}\n  RefTake w0, o\n  Ret1 w0\n}}\n");
        }

        using var script = new Script(text.ToString());
        foreach (int count in fields)
        {
            for (int round = 0; round < 3; round++)
            {
                ulong first = script.Call($"make{count}");
                ulong second = script.Call($"make{count}");
                foreach (ulong o in (ulong[])[first, second])
                {
                    var data = new Span<ulong>((ulong*)o + 2, count);
                    Assert.Equal(-1, data.IndexOfAnyExcept(0ul));
                    data.Fill(ulong.MaxValue);
                }

                script.Instance.Release(first);
                script.Instance.Release(second);
            }

            script.AssertNoLeaks();
        }
    }

    [Fact]
    public void AnotherThreadCanReleaseWhileScriptsRun()
    {
        using var script = new Script("""
            class Node {
              next: ref
            }
            public fn make() -> (ref) {
              strong o
              New o, Node
              RefTake w0, o
              Ret1 w0
            }
            """);
        var made = new System.Collections.Concurrent.BlockingCollection<ulong>(16);
        var thread = new Thread(() =>
        {
            foreach (ulong o in made.GetConsumingEnumerable())
            {
                script.Instance.ReleaseDeferred(o);
            }
        });
        thread.Start();

        // Not with Script.Call, which compares how many objects each backend has, and here that depends on the thread.
        FunctionHandle make = script.Instance.GetFunction("test", "make");
        var results = new ulong[1];
        for (int i = 0; i < 20_000; i++)
        {
            Assert.Equal(Status.Ok, script.Instance.Invoke(make, [], results));
            made.Add(results[0], TestContext.Current.CancellationToken);
        }

        made.CompleteAdding();
        thread.Join();

        // Each call releases what was waiting before it starts.
        Assert.Equal(Status.Ok, script.Instance.Invoke(make, [], results));
        script.Instance.Release(results[0]);
        script.AssertNoLeaks();
    }

    [Fact]
    public void WeakReferencesBecomeNullAndBreakCycles()
    {
        using var script = new Script(Node + """
            public fn f() -> (i32) {
              strong a, b, up
              weak w, w2
              var result
              New a, Node
              New b, Node
              StFldRef b, a, Node.next
              WeakFromRef w, a
              StFldWeak w, b, Node.back     ; a -> b, b ~> a
              WeakCopy w2, w
              LdFldWeak w, b, Node.back
              WeakUpgrade up, w
              RefEq result, up, a           ; 1
              RefRelease up
              RefRelease a
              WeakUpgrade up, w2
              JmpIfNotNull up, bad
              AddK32 result, result, 10
              WeakRelease w
            bad:
              Ret1 result
            }
            """);
        Assert.Equal(11ul, script.Call("f"));
        script.AssertNoLeaks();
    }

    [Fact]
    public void ArraysOfEveryWidth()
    {
        using var script = new Script("""
            array Bytes = i8
            array Shorts = u16
            array Ints = i32
            array Longs = i64
            public fn f(n: i32) -> (i64) {
              strong bytes, shorts, ints, longs
              var i, t, sum
              NewArray bytes, n, Bytes
              NewArray shorts, n, Shorts
              NewArray ints, n, Ints
              NewArray longs, n, Longs
              LoadK32 i, 0
            fill:
              Neg32 t, i
              StElem8 t, bytes, i
              StElem16 t, shorts, i
              StElem32 t, ints, i
              ExtS32To64 t, t
              StElem64 t, longs, i
              AddK32 i, i, 1
              JmpLtS32 i, n, fill
              AddK32 i, i, -1
              LdElem8S sum, bytes, i
              LdElem8U t, bytes, i
              Add32 sum, sum, t
              LdElem16S t, shorts, i
              Add32 sum, sum, t
              LdElem16U t, shorts, i
              Add32 sum, sum, t
              LdElem32 t, ints, i
              Add32 sum, sum, t
              ExtS32To64 sum, sum
              LdElem64 t, longs, i
              Add64 sum, sum, t
              ArrayLen t, longs
              Add64 sum, sum, t
              Ret1 sum
            }
            """);

        // -9 + 247 - 9 + 65527 - 9 - 9 + 10
        Assert.Equal(65748ul, script.Call("f", 10));
        script.AssertNoLeaks();
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(3, -1)]
    [InlineData(0, 0)]
    [InlineData(-1, 0)]
    public void ArrayErrorsReleaseEverything(int length, int index)
    {
        using var script = new Script("""
            array Refs = ref
            public fn f(n: i32, i: i32) {
              strong a
              NewArray a, n, Refs
              StElemRef a, a, i
              Ret0
            }
            """);
        script.Fails("IndexOutOfRangeException", "f", (uint)length, (uint)index);
        script.AssertNoLeaks();
    }

    [Fact]
    public void ArraysOfStructsAreReachedThroughPointers()
    {
        using var script = new Script("""
            struct Item {
              name: ref
              count: i32
            }
            array Items = Item
            public fn f() -> (i32) {
              strong items, s, u
              var i, p, t, sum
              LoadK32 i, 4
              NewArray items, i, Items
              LoadStr s, "potion"
              LoadK32 i, 0
            fill:
              ElemPtr p, items, i, 16, 0
              StIndRef s, p, 0
              ElemPtr p, items, i, 16, 8
              StInd32 i, p, 0
              AddK32 i, i, 1
              JmpLtSK32 i, 4, fill
              RefRelease s
              LoadK32 i, 3
              ElemPtr p, items, i, 16
              LdInd32 sum, p, Item.count
              LdIndRef u, p, Item.name
              LdIndRefB t, p, Item.name
              RefEq t, t, u
              Add32 sum, sum, t
              ArrayLen t, u
              Add32 sum, sum, t
              Ret1 sum
            }
            """);
        Assert.Equal(3ul + 1 + 6, script.Call("f"));
        script.AssertNoLeaks();
    }

    [Fact]
    public void GlobalsKeepTheirValueBetweenCalls()
    {
        using var script = new Script("""
            global counter: i32 = 40
            global small: u8 = 200
            global last: ref
            public fn f(text: ref) -> (i32) {
              strong old
              var a, p
              LdGlobRef old, last
              StGlobRef text, last
              LdGlob32 a, counter
              AddK32 a, a, 1
              StGlob32 a, counter
              GlobPtr p, small
              LdInd8U p, p, 0
              Add32 a, a, p
              JmpIfNull old, end
              ArrayLen p, old
              Add32 a, a, p
            end:
              Ret1 a
            }
            """);
        ulong text = script.Instance.CreateString("hola");
        Assert.Equal(241ul, script.Call("f", text));
        Assert.Equal(242ul + 4, script.Call("f", 0));
        script.Instance.Release(text);
        script.AssertNoLeaks();
    }

    [Fact]
    public void VirtualAndInterfaceCallsUseTheDynamicType()
    {
        using var script = new Script("""
            interface Shape {
              sides() -> (i32)
              scaled(i32) -> (i32)
            }
            abstract class Base {
              size: i32
              virtual sides
              virtual area = base_area
              impl Shape = virtual sides, scaled
            }
            class Square : Base {
              extra: i32
              override sides = four
              override area = square_area
            }
            class Triangle : Base {
              override sides = three
            }
            class Odd : Triangle {
              impl Shape = seven, scaled
            }
            class Other {
              x: i32
            }
            fn four(self: ref) -> (i32) {
              var r
              LoadK32 r, 4
              Ret1 r
            }
            fn three(self: ref) -> (i32) {
              var r
              LoadK32 r, 3
              Ret1 r
            }
            fn seven(self: ref) -> (i32) {
              var r
              LoadK32 r, 7
              Ret1 r
            }
            fn base_area(self: ref) -> (i32) {
              var r
              LoadK32 r, 0
              Ret1 r
            }
            fn square_area(self: ref) -> (i32) {
              var r
              LdFld32 r, self, Square.size
              Mul32 r, r, r
              Ret1 r
            }
            fn scaled(self: ref, k: i32) -> (i32) {
              var r
              LdFld32 r, self, Base.size
              Mul32 r, r, k
              Ret1 r
            }
            fn describe(o: ref) -> (i32) {
              var total, t
              window 2
              Mov w0, o
              CallVirt w0, Base.area, Base
              MulK32 total, w0, 1000
              Mov w0, o
              CallIface w0, Shape, Shape.sides
              MulK32 t, w0, 100
              Add32 total, total, t
              Mov w0, o
              LoadK32 w1, 2
              CallIface w0, Shape, Shape.scaled
              Add32 total, total, w0
              Ret1 total
            }
            public fn f(which: i32) -> (i32) {
              strong o
              var t
              Switch which, square, square, triangle, odd
            square:
              New o, Square
              Jmp go
            triangle:
              New o, Triangle
              Jmp go
            odd:
              New o, Odd
            go:
              LoadK32 t, 5
              StFld32 t, o, Base.size
              Mov w0, o
              Call w0, describe
              Ret1 w0
            }
            public fn tests() -> (i32) {
              strong o
              var bits, t
              New o, Odd
              IsType bits, o, Triangle
              IsType t, o, Square
              ShlK32 t, t, 1
              Or32 bits, bits, t
              IsIface t, o, Shape
              ShlK32 t, t, 2
              Or32 bits, bits, t
              CheckType o, Base
              RefRelease o
              CheckType o, Other            ; null passes
              IsType t, o, Base             ; but it is of no type
              ShlK32 t, t, 3
              Or32 bits, bits, t
              New o, Other
              IsIface t, o, Shape
              ShlK32 t, t, 4
              Or32 bits, bits, t
              Ret1 bits
            }
            public fn cast() {
              strong o
              New o, Other
              CheckType o, Base
              Ret0
            }
            public fn badcall() -> (i32) {
              strong o
              window 1
              New o, Other
              Mov w0, o
              CallIface w0, Shape, Shape.sides
              Ret1 w0
            }
            """);
        Assert.Equal(25_410ul, script.Call("f", 0));
        Assert.Equal(310ul, script.Call("f", 1));
        Assert.Equal(710ul, script.Call("f", 2));
        Assert.Equal(25_410ul, script.Call("f", 0));
        Assert.Equal(0b00101ul, script.Call("tests"));
        script.Fails("InvalidCastException", "cast");
        script.Fails("InvalidCastException", "badcall");
        script.AssertNoLeaks();
    }

    [Fact]
    public void BoxedValuesWorkAsInterfaces()
    {
        using var script = new Script("""
            interface Named {
              length() -> (i32)
            }
            struct Tag {
              level: u8
              name: ref
            }
            boxed TagBox = Tag {
              impl Named = length
            }
            fn length(self: ref) -> (i32) {
              var n, t
              LdFldRefB n, self, TagBox.value.name
              ArrayLen n, n
              LdFld8U t, self, TagBox.value.level
              Add32 n, n, t
              Ret1 n
            }
            public fn f() -> (i32) {
              strong name, box
              var level, copy
              window 1
              LoadStr name, "abc"
              LoadK32 level, 10
              Mov copy, name
              Box box, level, TagBox
              RefRelease name
              Mov w0, box
              CallIface w0, Named, Named.length
              Ret1 w0
            }
            """);
        Assert.Equal(13ul, script.Call("f"));
        script.AssertNoLeaks();
    }

    [Fact]
    public void ClosuresCaptureAndPlainFunctionsDoNotAllocate()
    {
        using var script = new Script("""
            class Env {
              total: i32
            }
            fn add(x: i32) -> (i32) {
              var env, t
              LdEnv env
              LdFld32 t, env, Env.total
              Add32 t, t, x
              StFld32 t, env, Env.total
              Ret1 t
            }
            fn double(x: i32) -> (i32) {
              Add32 x, x, x
              Ret1 x
            }
            fn apply(f: fn, env: ref, x: i32) -> (i32) {
              window 1
              Mov w0, x
              CallFunc w0, f
              Ret1 w0
            }
            public fn f(x: i32) -> (i32) {
              strong env
              var sum
              New env, Env
              LoadFunc w0, add
              Mov w1, env
              Mov w2, x
              Call w0, apply
              LoadFunc w0, add
              Mov w1, env
              Mov w2, x
              Call w0, apply
              Mov sum, w0
              LoadFunc w0, double
              ZeroN w1, 1
              Mov w2, x
              Call w0, apply
              Add32 sum, sum, w0
              Ret1 sum
            }
            """);
        Assert.Equal(28ul, script.Call("f", 7));
        script.AssertNoLeaks();
    }

    [Fact]
    public void TypesKnownOnlyAtRunTime()
    {
        using var script = new Script("""
            import type std.i32 as Int
            class A {
              x: i32
            }
            class B : A {
              y: i32
            }
            array As = ref A
            public fn f() -> (i32) {
              strong o, a
              var ta, tb, n, bits, t
              LoadType ta, A
              LoadType tb, B
              NewDyn o, tb
              IsTypeDyn bits, o, ta
              CheckTypeDyn o, ta
              LoadK32 n, 5
              NewArrayDyn a, n, ta
              IsType t, a, As               ; the same type as the declared array
              ShlK32 t, t, 1
              Or32 bits, bits, t
              LoadType ta, Int
              NewArrayDyn a, n, ta
              ArrayLen t, a
              ShlK32 t, t, 2
              Or32 bits, bits, t
              Ret1 bits
            }
            """);
        Assert.Equal(1ul + 2 + 20, script.Call("f"));
        script.AssertNoLeaks();
    }

    [Fact]
    public void FrameMemoryIsZeroedAndReleased()
    {
        using var script = new Script("""
            fn set(p: ptr, text: ref) {
              var t
              StIndRef text, p, 0
              LoadK32 t, 7
              StInd32 t, p, 8
              Ret0
            }
            public fn f() -> (i32) {
              strong s
              var p, t, sum
              memory name: ref, count: i32
              FramePtr p, name
              LdInd32 sum, p, 8             ; 0
              LoadStr s, "abc"
              Mov w0, p
              Mov w1, s
              Call w0, set
              FramePtr p, count
              LdInd32 t, p, 0
              Add32 sum, sum, t
              Ret1 sum
            }
            public fn twice() -> (i32) {
              var a
              Call w0, f
              Mov a, w0
              Call w0, f
              Add32 a, a, w0
              Ret1 a
            }
            """);
        Assert.Equal(14ul, script.Call("twice"));
        script.AssertNoLeaks();
    }

    [Fact]
    public void Views()
    {
        using var script = new Script("""
            public fn sum(data: ptr, count: i32) -> (f32) {
              var i, p, v, total
              LoadK32 total, 0.0
              LoadK32 i, 0
            loop:
              ViewPtr p, data, i, 12, 4
              LdInd32 v, p, 0
              AddF32 total, total, v
              AddK32 i, i, 1
              JmpLtS32 i, count, loop
              Ret1 total
            }
            public fn beyond(data: ptr, count: i32) -> (i32) {
              ViewPtr data, data, count, 12
              Ret1 count
            }
            """);
        Span<System.Numerics.Vector3> data = [new(1, 2, 3), new(4, 5, 6), new(7, 8, 9)];
        unsafe
        {
            fixed (void* p = data)
            {
                Assert.Equal(Script.F32(15), script.Call("sum", (ulong)p, 3));
                script.Fails("IndexOutOfRangeException", "beyond", (ulong)p, 3);
            }
        }
    }

    [Fact]
    public void ViewsOfArrays()
    {
        using var script = new Script("""
            array Ints = i32
            fn make() -> (ref) {
              strong a
              var n, i, v
              LoadK32 n, 5
              NewArray a, n, Ints
              LoadK32 i, 0
            fill:
              MulK32 v, i, 10
              StElem32 v, a, i
              AddK32 i, i, 1
              JmpLtS32 i, n, fill
              RefTake w0, a
              Ret1 w0
            }
            ; The sum of the elements from start to end, through a view and a slice of it.
            public fn sum(start: i32, end: i32) -> (i32) {
              strong a
              var p, length, from, to, i, x, total
              window 1
              Call w0, make
              RefMove a, w0
              ArrayView p, a
              Mov from, start
              Mov to, end
              ViewSlice p, p, from, 4
              LoadK32 total, 0
              LoadK32 i, 0
              JmpLeS32 length, i, done
            loop:
              ViewPtr x, p, i, 4
              LdInd32 x, x, 0
              Add32 total, total, x
              AddK32 i, i, 1
              JmpLtS32 i, length, loop
            done:
              Ret1 total
            }
            public fn count() -> (i32) {
              strong a
              var p, length
              window 1
              Call w0, make
              RefMove a, w0
              ArrayView p, a
              Ret1 length
            }
            """);
        Assert.Equal(5ul, script.Call("count"));
        Assert.Equal(100ul, script.Call("sum", 0, 5));
        Assert.Equal(50ul, script.Call("sum", 2, 4));
        Assert.Equal(0ul, script.Call("sum", 3, 3));
        Assert.Equal(0ul, script.Call("sum", 5, 5));
        script.Fails("IndexOutOfRangeException", "sum", 4, 3);
        script.Fails("IndexOutOfRangeException", "sum", 0, 6);
        script.AssertNoLeaks();
    }
}

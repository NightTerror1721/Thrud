using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>toString()</c> of every type, those of the compiler and those of a type, in calls and interpolations.</summary>
public sealed class TextTests
{
    private static int Run(string source)
    {
        using var script = new CompiledScript(source);
        int before = script.Instance.LiveBlocks;
        int result = (int)script.Call("run");
        Assert.Equal(before, script.Instance.LiveBlocks);
        return result;
    }

    [Fact]
    public void EveryTypeHasAText() => Assert.Equal(30, Run("""
        struct V { var x: int
         var y: float }
        struct Dot { }
        struct Pair<T> { let a: T
         let b: T }
        struct Own { let n: int
         fn toString() -> string => $"<{n}>" }
        enum Rar { Common
         Epic
         Legend = 100 }
        [Flags] enum K { Up
         Jump
         Fire
         Both = 3 }
        enum E { Hit(n: int, who: string)
         Miss
         At(v: V) }
        class A { public var x: int = 1 }
        class B: A { }
        class C { public override fn toString() -> string => "C!" }
        class D: C { }
        class F: C { public override fn toString() -> string => "F" + super.toString() }
        class G: A { public override fn toString() -> string => "G" + super.toString() }
        class Pool<T> { public var t: T? = null }
        interface I { fn go() }
        struct S1: I { let k: int
         fn go() { } }
        class S2: I { public fn go() { } }
        var bad = 0
        var n = 0
        fn ck(a: string, b: string) { n += 1
         if a != b { bad += 1 } }
        fn gen<T>(x: T) -> string => x.toString()
        fn gen2<T>(x: T) -> string => $"{x}:{Pair(x, x)}"
        public fn run() -> int {
         let v = V(3, 4.5)
         ck(v.toString(), "V(x: 3, y: 4.5)")
         ck($"{Dot()} {Pair(1, 2)} {Pair("a", "b")}", "Dot() Pair(a: 1, b: 2) Pair(a: a, b: b)")
         ck($"{Own(5)} {Pair(Own(1), Own(2))}", "<5> Pair(a: <1>, b: <2>)")
         ck(Rar.Epic.toString(), "Epic")
         var r = Rar.Legend
         ck($"{r} {Rar.Common}", "Legend Common")
         var k = K.Up | K.Fire
         ck($"{k} {K.None}", "Up | Fire None")
         k = K.Up | K.Jump
         ck($"{k}", "Both")
         k = ~K.None
         ck($"{k}", "Up | Jump | Fire | -8")
         var e: E = .Hit(3, "bob")
         ck($"{e}", "Hit(n: 3, who: bob)")
         e = .Miss
         ck($"{e}", "Miss")
         let a: A = B()
         ck($"{a} {A()}", "B A")
         let c: C = D()
         ck($"{c} {F()} {G()}", "C! FC! GG")
         let ag: A = G()
         ck(ag.toString(), "GG")
         let i: I = S1(4)
         let i2: I = S2()
         ck($"{i} {i2}", "S1(k: 4) S2")
         let t = (1, "x", true)
         ck($"{t} {(a: 1, b: 'c')}", "(1, x, true) (a: 1, b: c)")
         var o: int? = 5
         ck($"{o}", "5")
         o = null
         ck($"{o} {null}", "null null")
         var s: string? = null
         ck($"{s}", "null")
         s = "q"
         ck($"{s}", "q")
         var ca: C? = null
         ck($"{ca}", "null")
         ca = F()
         ck($"{ca}", "FC!")
         var aa: A? = null
         ck($"{aa}", "null")
         let l = [1, 2, 3]
         let ll: List<int> = [1]
         ck($"{l} {ll} {["a": 1]}", "List<int> List<int> Map<string, int>")
         var ln: int[]? = null
         ck($"{ln}", "null")
         let fa: int[3] = [1, 2, 3]
         ck($"{fa}", "[1, 2, 3]")
         ck(gen(5) + gen("s") + gen(v) + gen(C()) + gen(a) + gen(Rar.Epic) + gen(i) + gen(true) + gen('x') + gen(2.5), "5sV(x: 3, y: 4.5)C!BEpicS1(k: 4)truex2.5")
         ck(gen2(5) + gen2("s") + gen2(C()), "5:Pair(a: 5, b: 5)s:Pair(a: s, b: s)C!:Pair(a: C!, b: C!)")
         ck($"{Pool<int>()} {Pool<A>()} {Pool<C>()}", "Pool<int> Pool<A> Pool<C>")
         let f = (x: int) => x + 1
         ck($"{f}", "fn(int) -> int")
         ck($"{1u8} {3i64} {'c'.toString()} {(5).toString()} {"z".toString()}", "1 3 c 5 z")
         return bad * 100 + n }
        """));

    [Fact]
    public void GenericCodeGivesTheTextOfItsArguments() => Assert.Equal(10, Run("""
        class A { }
        class B: A { }
        struct P { let n: int }
        enum O<T> { Some(v: T)
         No }
        class Bx<T> { public let v: T
         constructor(v: T) { this.v = v }
         public override fn toString() -> string => $"Bx({v})" }
        struct H<T> { let l: List<T>
         fn toString() -> string => $"H{l}" }
        fn arr<T>(x: T) -> string { let a: T[] = [x]
         let l = [x]
         let m: Map<string, T> = ["a": x]
         let s: O<T> = .Some(x)
         let n: T[]? = null
         return $"{a} {l} {m} {s} {n} {(x, x)} {Bx(x)} {H(l)}" }
        fn opt<T>(x: T?) -> string => $"{x}"
        fn cons<T: A>(x: T) -> string => x.toString() + $"{x}"
        fn cc<T: A>(x: T) -> int => x.hash()
        var bad = 0
        var n = 0
        fn ck(a: string, b: string) { n += 1
         if a != b { bad += 1 } }
        public fn run() -> int {
         ck(arr(1), "int[] List<int> Map<string, int> Some(v: 1) null (1, 1) Bx(1) HList<int>")
         ck(arr("s"), "string[] List<string> Map<string, string> Some(v: s) null (s, s) Bx(s) HList<string>")
         ck(arr(A()), "A[] List<A> Map<string, A> Some(v: A) null (A, A) Bx(A) HList<A>")
         ck(arr(P(2)), "P[] List<P> Map<string, P> Some(v: P(n: 2)) null (P(n: 2), P(n: 2)) Bx(P(n: 2)) HList<P>")
         let a: A[] = [A()]
         let p: P[] = [P(1)]
         ck($"{a} {p} {[[1], [2]]} {[A()]} {Bx(Bx(1))}", "A[] P[] List<List<int>> List<A> Bx(Bx(1))")
         ck(opt(P(1)) + opt("x") + opt<int>(null) + opt<A>(null), "P(n: 1)xnullnull")
         ck(cons(B()) + cons(A()), "BBAA")
         var i = 0
         let f = () => { i += 1
          return A() }
         ck($"{f()} {f().toString()} {i}", "A A 2")
         let g: fn() -> A = f
         ck(g.toString(), "fn() -> A")
         let sp: (P, A)? = (P(1), B())
         ck($"{sp}", "(P(n: 1), B)")
         return bad * 100 + n }
        """));

    [Theory]
    [InlineData("class Q { public fn toString() -> string => \"q\" }", "TH2169")]
    [InlineData("struct P { fn toString() -> int => 1 }", "TH2169")]
    [InlineData("class R { public override fn toString() -> string? => \"q\" }", "TH2169")]
    [InlineData("struct W { var n: int\n fn toString() -> string { n += 1\n return \"\" } }", "TH2045")]
    [InlineData("fn f(s: Span<int>) -> string => $\"{s}\"", "TH2001")]
    public void WrongTextsAreReported(string source, string code) => Assert.Contains(code, CompiledScript.Codes(source));

    [Fact]
    public void AnotherOverloadLeavesTheAutomaticOne() =>
        Assert.Empty(CompiledScript.Codes("struct U { fn toString(x: int) -> string => \"u\"\n fn g() -> string => this.toString() }"));
}

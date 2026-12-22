using Thrud.Compiler;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary>The order in which globals get their initial values and static constructors run: by what each one uses.</summary>
public sealed class InitialValueTests
{
    [Theory]
    // The order of the file when nothing asks for another.
    [InlineData("var log = 1\nfn put(n: int) -> int { log = log * 10 + n; return n }\nlet a: int = put(2)\nlet b: int = put(3)\nlet c: int = put(4)\npublic fn run() -> int => log", 1234)]
    // A value written after the one that reads it, itself or through functions.
    [InlineData("let a: int = b + 1\nlet b: int = two()\nfn two() -> int => 2\npublic fn run() -> int => a * 10 + b", 32)]
    [InlineData("let a: int = twice()\nlet b: int = list.length\nlet list: List<int> = [1, 2, 3]\nfn twice() -> int => half() * 2\nfn half() -> int => b\npublic fn run() -> int => a", 6)]
    [InlineData("let a: int = even(4)\nlet n: List<int> = [7]\nfn even(k: int) -> int => k == 0 ? n[0] : odd(k - 1)\nfn odd(k: int) -> int => k == 0 ? 0 : even(k - 1)\npublic fn run() -> int => a", 7)]
    [InlineData("let a: int = first.n\nlet first: S = S(6)\nclass S { let n: int; constructor(n: int) { this.n = n + extra.length } }\nlet extra: List<int> = [1, 2]\npublic fn run() -> int => a", 8)]
    // Only what must go before moves.
    [InlineData("var log = 0\nfn put(n: int) -> int { log = log * 10 + n; return n }\nlet a: int = put(1)\nlet b: int = d + put(2)\nlet c: int = put(3)\nlet d: int = put(4)\npublic fn run() -> int => log", 1423)]
    // What is assigned has its value before too, or it would be lost.
    [InlineData("let a: int = note()\nvar last: List<int> = [1]\nfn note() -> int { last = [1, 2, 3]; return 1 }\npublic fn run() -> int => last.length", 3)]
    [InlineData("let a: int = note()\nvar x: int = one()\nvar y: int = one()\nfn one() -> int => 1\nfn note() -> int { (x, y) = (5, 6); return 1 }\npublic fn run() -> int => x * 10 + y", 56)]
    // A value can assign its own global while it is made.
    [InlineData("var last: Node? = Node()\nclass Node { let n: int = 4; constructor() { keep(this) } }\nfn keep(n: Node) { last = n }\npublic fn run() -> int => last!.n", 4)]
    // Static fields and constructors.
    [InlineData("let a: int = Table.size\nclass Table { static var size: int = one(); static constructor { size += 4 } }\nfn one() -> int => 1\npublic fn run() -> int => a", 5)]
    [InlineData("let a: int = Table.size\nclass Table { static var size: int = 0; static constructor { size = base() } }\nfn base() -> int => start.length\nlet start: List<int> = [1, 2]\npublic fn run() -> int => a", 2)]
    [InlineData("class A { static var x: int = 0; static constructor { x = B.y + 1 } }\nclass B { static var y: int = 0; static constructor { y = 5 } }\npublic fn run() -> int => A.x * 10 + B.y", 65)]
    [InlineData("class A { static let x: int = A.y + 1; static let y: int = two(); static var z = 0; static constructor { z = x + y } }\nfn two() -> int => 2\npublic fn run() -> int => A.x * 100 + A.y * 10 + A.z", 325)]
    [InlineData("class Conf<T> { static let m: int = Conf<T>.n + 1; static let n: int = five() }\nfn five() -> int => 5\nlet a: int = Conf<int>.m\npublic fn run() -> int => a * 10 + Conf<string>.m", 66)]
    [InlineData("let a: int = P.sum\nclass P { static prop sum: int => q + 1; static prop q: int { get } = two() }\nfn two() -> int => 2\npublic fn run() -> int => a", 3)]
    // Function values: those that can be there when the value is made.
    [InlineData("let a: int = apply(() => b.length)\nlet b: List<int> = [1, 2]\nfn apply(f: fn() -> int) -> int => f()\npublic fn run() -> int => a", 2)]
    [InlineData("let f: fn() -> int = later\nlet a: int = f() + 1\nlet b: List<int> = [1, 2]\nfn later() -> int => b.length\npublic fn run() -> int => a", 3)]
    [InlineData("let list: List<fn() -> int> = [read, () => 1]\nlet a: List<int> = [list.length]\nfn read() -> int => a[0]\npublic fn run() -> int => list[0]() * 10 + list[1]()", 21)]
    [InlineData("let a: List<int> = map([1, 2], x => x + 1)\nlet b: List<int> = map(a, x => x * a.length)\nfn map(xs: List<int>, f: fn(int) -> int) -> List<int> { let to: List<int> = []; for x in xs { to.add(f(x)) }; return to }\npublic fn run() -> int => b[0] * 10 + b[1]", 46)]
    [InlineData("let a: List<int> = map([1, 2], x => x * b.length)\nlet b: List<int> = map([5], x => x + 1)\nfn map(xs: List<int>, f: fn(int) -> int) -> List<int> { let to: List<int> = []; for x in xs { to.add(f(x)) }; return to }\npublic fn run() -> int => a[1] * 10 + b[0]", 26)]
    [InlineData("var hooks: List<fn() -> int> = []\nlet x: int = add()\nlet a: int = all()\nlet b: List<int> = [1, 2, 3]\nfn add() -> int { hooks.add(() => b.length); return 1 }\nfn all() -> int { var t = 0; for h in hooks { t += h() }; return t }\npublic fn run() -> int => a", 3)]
    [InlineData("event hit(n: int)\nvar t = 0\nlet x: int = join()\nlet a: int = go()\nlet b: List<int> = [1, 2]\nfn join() -> int { hit += n => { t += n * b.length }; return 1 }\nfn go() -> int { hit(5); return t }\npublic fn run() -> int => a", 10)]
    [InlineData("class C { let n: int = 3; fn get() -> int => n * k.length }\nlet a: int = call(C().get)\nlet k: List<int> = [1, 2]\nfn call(f: fn() -> int) -> int => f()\npublic fn run() -> int => a", 6)]
    // Virtual calls: the methods of classes with objects.
    [InlineData("abstract class A { abstract fn n() -> int }\nclass B: A { override fn n() -> int => k.length }\nclass C: A { override fn n() -> int => a }\nlet a: int = use(B())\nlet k: List<int> = [1, 2]\nfn use(x: A) -> int => x.n()\npublic fn run() -> int => a * 10 + use(C())", 22)]
    [InlineData("interface I { fn n() -> int => d.length }\nclass B: I { }\nstruct P: I { fn n() -> int => 1 }\nlet a: int = use(B())\nlet d: List<int> = [1, 2]\nfn use(x: I) -> int => x.n()\npublic fn run() -> int => a", 2)]
    [InlineData("class A { constructor() { hook() }; virtual fn hook() { } }\nclass B: A { override fn hook() { seen.add(1) } }\nlet a: B = B()\nlet seen: List<int> = []\npublic fn run() -> int => seen.length", 1)]
    [InlineData("class K { let n: int; constructor(n: int) { this.n = n }; override fn equals(o: K) -> bool => n == o.n; override fn hash() -> int => salt.length; override fn toString() -> string => name }\nlet m: Map<K, int> = [K(1): 5]\nlet s: string = $\"{K(2)}\"\nlet salt: List<int> = [1]\nlet name: string = $\"a{salt.length}\"\npublic fn run() -> int => m[K(1)] * 10 + s.byteLength", 52)]
    // Generators and coroutines.
    [InlineData("co fn gen() yields int { yield k.length; yield 4 }\nlet a: int = sum()\nlet k: List<int> = [1, 2]\nfn sum() -> int { var t = 0; for x in start gen() { t += x }; return t }\npublic fn run() -> int => a", 6)]
    [InlineData("co fn gen() yields int { yield 1; yield k.length }\nlet g: Generator<int> = start gen()\nlet a: int = sum()\nlet k: List<int> = [1, 2]\nfn sum() -> int { var t = 0; for x in g { t += x }; return t }\npublic fn run() -> int => a", 3)]
    // Exceptions and values with statements of their own.
    [InlineData("let a: int = try? risky() ?? -1\nlet k: List<int> = []\nfn risky() -> int { if k.length == 0 { throw Exception(\"none\") }; return 1 }\npublic fn run() -> int => a", -1)]
    [InlineData("let a: int = match k.length { case 2 => j.length; case _ => 0 }\nlet j: List<int> = [1, 2, 3]\nlet k: List<int> = [1, 2]\npublic fn run() -> int => a", 3)]
    public void ValuesAreThereWhenTheyAreRead(string source, int expected)
    {
        CompileResult result = Compile(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(expected, (int)script.Call("run"));
    }

    [Theory]
    [InlineData("let a: int = a2()\nfn a2() -> int => a + 1", "a → a2() → a")]
    [InlineData("let a: int = b + 1\nlet b: int = f()\nfn f() -> int => g()\nfn g() -> int => a", "a → b → f() → g() → a")]
    [InlineData("let one: int = 1 + b\nlet a: int = b + 1\nlet b: int = a + 1", "b → a → b")]
    [InlineData("class A { static var x: int = 0; static constructor { x = B.y + 1 } }\nclass B { static var y: int = 0; static constructor { y = A.x } }", "static constructor of A → B.y → static constructor of B → A.x → static constructor of A")]
    [InlineData("let a: int = S(1).n\nclass S { let n: int; constructor(n: int) { this.n = n + a } }", "a → S() → a")]
    [InlineData("let a: int = apply(() => a)\nfn apply(f: fn() -> int) -> int => f()", "a → apply() → a lambda → a")]
    [InlineData("let a: int = apply(S().get)\nclass S { fn get() -> int => a }\nfn apply(f: fn() -> int) -> int => f()", "a → apply() → get() → S.get() → a")]
    [InlineData("class S { prop n: int => a; virtual fn m() -> int => n }\nclass T: S { override fn m() -> int => super.m() }\nlet a: int = f(T())\nfn f(s: S) -> int => s.m()", "a → f() → S.m() → S.n → a")]
    [InlineData("class P<T> { static let x: int = P<T>.y; static let y: int = P<T>.x }\nlet a: int = P<int>.x", "P<int>.x → P<int>.y → P<int>.x")]
    public void AValueThatNeedsItself(string source, string chain)
    {
        CompileResult result = Compile(source);
        Diagnostic error = Assert.Single(result.Diagnostics);
        Assert.Equal("TH4005", error.Code);
        Assert.Equal($"An initial value depends on itself: {chain}.", error.Message);
        Assert.NotEmpty(error.Related);
        Assert.All(error.Related, r => Assert.EndsWith("is used here", r.Message, StringComparison.Ordinal));
        Assert.Empty(result.Modules);
    }

    [Fact]
    public void EachCycleIsReportedOnce()
    {
        CompileResult result = Compile("let a: int = b + 1\nlet b: int = a + c\nlet c: int = d + 1\nlet d: int = c + a\nlet e: int = a + c");
        Assert.Equal(["a → b → a", "c → d → c"],
            result.Diagnostics.Select(d => (string)d.Arguments[0]).OrderBy(c => c.Length).ThenBy(c => c, StringComparer.Ordinal));
    }

    [Fact]
    public void ALongChain()
    {
        const int Count = 20_000;
        string values = string.Concat(Enumerable.Range(0, Count).Select(i => $"let v{i}: int = v{i + 1} + 1\n"));
        CompileResult result = Compile(values + $"let v{Count}: int = one()\nfn one() -> int => 1\npublic fn run() -> int => v0");
        Assert.True(result.Success);
        using var script = new CompiledScript(result);
        Assert.Equal(Count + 1, (int)script.Call("run"));

        Diagnostic error = Assert.Single(Compile(values + $"let v{Count}: int = v0").Diagnostics);
        Assert.StartsWith("An initial value depends on itself: v0 → v1 → ", error.Message, StringComparison.Ordinal);
        Assert.EndsWith(" → v19999 → v20000 → v0.", error.Message, StringComparison.Ordinal);
        Assert.InRange(error.Message.Length, 100, 400);
    }

    [Theory]
    // Each module has values that need those of the other.
    [InlineData("let a: int = b.y + 1\nlet c: int = b.z + 1\nfn two() -> int => 2\npublic fn run() -> int => a * 10 + c", "let y: int = test.two()\nlet z: int = test.a * 2", 37)]
    [InlineData("let a: int = b.y + 1\npublic fn run() -> int => a", "let y: int = one()\nfn one() -> int => 1", 2)]
    [InlineData("let a: List<int> = [1]\nlet d: int = b.first() + 1\npublic fn run() -> int => d", "let y: List<int> = [test.a.length, 5]\nfn first() -> int => y[1]", 6)]
    // Static constructors, and types of the other.
    [InlineData("class S { static var n: int = 0; static constructor { n = b.T.n + 1 } }\npublic fn run() -> int => S.n * 10 + b.w", "class T { static var n: int = 0; static constructor { n = 4 } }\nlet w: int = test.S.n + 1", 56)]
    [InlineData("class Node: b.Base { override fn kind() -> int => names.length }\nlet names: List<string> = [\"a\", \"b\"]\npublic fn run() -> int => b.kinds[0]", "abstract class Base { abstract fn kind() -> int }\nlet kinds: List<int> = [kindOf(test.Node())]\nfn kindOf(x: Base) -> int => x.kind()", 2)]
    // Generic code of the other module, and static fields of generic types.
    [InlineData("let a: List<int> = b.map([1, 2], x => x * k)\nlet k: int = b.three()\npublic fn run() -> int => a[1]", "fn map<T, R>(xs: List<T>, f: fn(T) -> R) -> List<R> { let to = List<R>(); for x in xs { to.add(f(x)) }; return to }\nfn three() -> int => 3\nlet m: List<int> = map(test.a, x => x)", 6)]
    [InlineData("let a: int = b.Pool<int>.size\npublic fn run() -> int => a * 100 + b.Pool<int>.size * 10 + b.runs", "class Pool<T> { static var size: int = Pool<T>.first + 1; static let first: int = start(); static constructor { size += 1 } }\nfn start() -> int { runs += 1; return 3 }\nvar runs: int = 0\nlet z: int = Pool<int>.first", 551)]
    [InlineData("let a: int = b.Pool<int>.size\npublic fn run() -> int => a * 100 + b.Pool<int>.size * 10 + b.runs", "class Pool<T> { static var size: int = Pool<T>.first + 1; static let first: int = start(); static constructor { size += 1 } }\nfn start() -> int { runs += 1; return 3 }\nvar runs: int = 0", 551)]
    public void ModulesOfACycleGiveTheirValuesTogether(string test, string other, int expected)
    {
        // Whatever module comes first in the result, and whatever order the host gives.
        foreach (string name in new[] { "b", "z" })
        {
            (string first, string second) = name == "b" ? (test, other) : (test.Replace("b.", "z.", StringComparison.Ordinal), other);
            CompileResult result = Compile($"import {name}\n{first}", (name, "import test\n" + second));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            ThrudModule[] modules = [.. result.Modules.Select(m => ThrudModule.Load(m.File))];
            foreach (ThrudModule[] order in new[] { modules, [modules[1], modules[0]] })
            {
                using Instance instance = Backends.CreateInstance();
                Assert.Equal(Status.Ok, instance.Load(order));
                var results = new ulong[1];
                Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("test", "run"), [], results));
                Assert.Equal(expected, (int)results[0]);
            }
        }
    }

    [Fact]
    public void StaticFieldsOfAGenericTypeOfAnotherModuleAreInOrderToo()
    {
        const string Other = "class Conf<T> { static let m: int = Conf<T>.n + 1; static let n: int = five(); static var k: int = 0; static constructor { k = m + n } }\nfn five() -> int => 5";
        CompileResult result = Compile("import other.{Conf}\nlet a: int = Conf<int>.m\npublic fn run() -> int => a * 1000 + Conf<string>.m * 100 + Conf<int>.k", ("other", Other));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(6611, (int)script.Call("run"));

        result = Compile("import other.{P}\npublic fn run() -> int => P<int>.x", ("other", "class P<T> { static let x: int = P<T>.y; static let y: int = P<T>.x }"));
        Diagnostic error = Assert.Single(result.Diagnostics);
        Assert.Equal("An initial value depends on itself: P<int>.x → P<int>.y → P<int>.x.", error.Message);
        Assert.Equal("other.thrud", error.Source.Path);

        // Two modules that use it order it twice.
        const string Use = "import other.{P}\npublic fn run() -> int => P<int>.x";
        Assert.Single(Compile(Use, ("second", Use), ("other", "class P<T> { static let x: int = P<T>.y; static let y: int = P<T>.x }")).Diagnostics);
    }

    [Fact]
    public void ATypeArgumentCanNeedAValueOfItsModule()
    {
        CompileResult result = Compile("import other.{Keeper}\nlet a: int = Keeper<S>.held.n\nlet list: List<int> = [1, 2, 3]\nclass S { let n: int = list.length }\npublic fn run() -> int => a",
            ("other", "class Keeper<T: constructor()> { static let held: T = T() }"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(3, (int)script.Call("run"));
    }

    [Fact]
    public void ThreeModulesInACycle()
    {
        CompileResult result = Compile("import b\nlet x: int = b.y + 1\nlet last: int = b.v + 1\npublic fn run() -> int => last * 10 + x",
            ("b", "import c\nlet y: int = c.z + 1\nlet v: int = c.w + 1"),
            ("c", "import test\nlet z: int = one()\nlet w: int = test.x + 1\nfn one() -> int => 1"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(63, (int)script.Call("run"));
    }

    [Fact]
    public void AModuleUsesWhatOneLoadedBeforeKeeps()
    {
        // The module before has the functions of this one in its hands: what they read goes before the call.
        CompileResult result = Compile("import other\nlet x: int = add()\nlet a: int = other.all()\nlet b: List<int> = [1, 2, 3]\nfn add() -> int { other.hooks.add(() => b.length); return 1 }\npublic fn run() -> int => a",
            ("other", "let hooks: List<fn() -> int> = [() => 40]\nfn all() -> int { var t = 0; for h in hooks { t += h() }; return t }\nlet before: int = all()"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using var script = new CompiledScript(result);
        Assert.Equal(43, (int)script.Call("run"));
    }

    [Fact]
    public void CyclesAcrossModules()
    {
        CompileResult result = Compile("import b\nlet x: int = f()\nfn f() -> int => b.y", ("b", "import test\nlet y: int = g()\nfn g() -> int => test.x"));
        Diagnostic error = Assert.Single(result.Diagnostics);
        Assert.Equal("TH4005", error.Code);
        Assert.Equal(["b.thrud", "test.thrud"], error.Related.Select(r => r.Source.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AFailureStopsTheWholeCycle()
    {
        CompileResult result = Compile("import b\nlet x: int = b.y\npublic fn run() -> int => x", ("b", "import test\nlet y: int = fail()\nlet z: int = test.x\nfn fail() -> int { throw Exception(\"no\") }"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        using Instance instance = Backends.CreateInstance();
        Assert.NotEqual(Status.Ok, instance.Load([.. result.Modules.Select(m => ThrudModule.Load(m.File))]));
    }

    private static CompileResult Compile(string test, params (string Name, string Text)[] others) =>
        Compilation.Create([SourceText.From("module test\n" + test, "test.thrud"), .. others.Select(o => SourceText.From($"module {o.Name}\n{o.Text}", o.Name + ".thrud"))]).Emit();
}

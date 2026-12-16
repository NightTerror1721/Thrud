using Thrud.Compiler.Assembly;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Vm;

public sealed class LinkingTests
{
    private const string Library = """
        module lib
        public global score: i32 = 5
        public abstract class Animal {
          legs: i32
          virtual noise = silence
          virtual name
        }
        public interface Pet {
          cuddle(i32) -> (i32)
        }
        fn silence(self: ref) -> (i32) {
          LoadK32 w0, 0
          Ret1 w0
        }
        public fn add(x: i32) -> (i32) {
          LdGlob32 w0, score
          Add32 x, x, w0
          StGlob32 x, score
          Ret1 x
        }
        fn secret() {
          Ret0
        }
        public fn noise_of(a: ref) -> (i32) {
          Mov w0, a
          CallVirt w0, Animal.noise
          Ret1 w0
        }
        """;

    private const string Game = """
        module game
        import fn lib.add(i32) -> (i32)
        import fn lib.noise_of(ref) -> (i32)
        import type lib.Animal
        import type lib.Pet
        import global lib.score: i32
        class Dog : Animal {
          age: i32
          override 0 = bark
          override 1 = bark
          impl Pet = cuddle
        }
        fn bark(self: ref) -> (i32) {
          LdFld32 w0, self, Dog.age
          Ret1 w0
        }
        fn cuddle(self: ref, times: i32) -> (i32) {
          LdFld32 w0, self, Dog.legs
          Mul32 w0, w0, times
          Ret1 w0
        }
        public fn f() -> (i32) {
          strong dog
          var it, total, p
          window 2
          New dog, Dog
          LoadK32 total, 4
          StFld32 total, dog, Dog.legs
          LoadK32 total, 9
          StFld32 total, dog, Dog.age
          Mov w0, dog
          Call w0, noise_of
          Mov total, w0               ; 9
          ToIface it, dog, Pet
          Mov w0, dog
          LoadK32 w1, 10
          CallIface w0, it, Pet.cuddle
          Add32 total, total, w0      ; 40
          LoadK32 w0, 100
          Call w0, add                ; score 105
          ExtGlobPtr p, score
          LdInd32 w0, p, 0
          Add32 total, total, w0
          Ret1 total
        }
        """;

    [Fact]
    public void ModulesShareTypesFunctionsAndGlobals()
    {
        using ThrudModule library = Assembler.Assemble(Library);
        using ThrudModule game = Assembler.Assemble(Game, library);

        // Together in the wrong order, or the library first.
        foreach (bool isTogether in (bool[])[true, false])
        {
            using Instance instance = new ThrudRuntime().CreateInstance();
            if (isTogether)
            {
                instance.Load(game, library);
            }
            else
            {
                instance.Load(library);
                instance.Load(game);
            }

            var results = new ulong[1];
            Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("game", "f"), [], results));
            Assert.Equal(9ul + 40 + 105, results[0]);
            Assert.Equal(105, BitConverter.ToInt32(instance.GetGlobal("lib", "score")));
            Assert.Throws<ArgumentException>(() => instance.GetGlobal("lib", "nope"));
        }
    }

    [Fact]
    public void AModuleLivesWhileAnInstanceUsesIt()
    {
        ThrudModule module = Assembler.Assemble("""
            module m
            public fn f() -> (i32) {
              LoadK32 w0, 5
              Ret1 w0
            }
            """);
        using (Instance instance = new ThrudRuntime().CreateInstance())
        {
            instance.Load(module);
            module.Dispose();
            module.Dispose();
            Assert.Equal(2, module.Code.Length);
            var results = new ulong[1];
            Assert.Equal(Status.Ok, instance.Invoke(instance.GetFunction("m", "f"), [], results));
            Assert.Equal(5ul, results[0]);
        }

        Assert.Equal(0, module.Code.Length);
        using Instance late = new ThrudRuntime().CreateInstance();
        Assert.Throws<ObjectDisposedException>(() => late.Load(module));
    }

    [Fact]
    public void CyclesAreLoadedTogether()
    {
        using ThrudModule even = Assembler.Assemble("""
            module even
            import fn odd.is_odd(i32) -> (bool)
            public fn is_even(n: i32) -> (bool) {
              JmpEqK32 n, 0, yes
              AddK32 w0, n, -1
              Call w0, is_odd
              Ret1 w0
            yes:
              LoadK32 n, 1
              Ret1 n
            }
            """);
        using ThrudModule odd = Assembler.Assemble("""
            module odd
            import fn even.is_even(i32) -> (bool)
            public fn is_odd(n: i32) -> (bool) {
              JmpEqK32 n, 0, no
              AddK32 w0, n, -1
              Call w0, is_even
              Ret1 w0
            no:
              Ret1 n
            }
            """);
        using Instance instance = new ThrudRuntime().CreateInstance();
        Assert.Throws<ModuleLoadException>(() => instance.Load(even));
        Assert.Equal(Status.Ok, instance.Load(even, odd));
        var results = new ulong[1];
        instance.Invoke(instance.GetFunction("even", "is_even"), [7], results);
        Assert.Equal(0ul, results[0]);
        Assert.Throws<ModuleLoadException>(() => instance.Load(odd));
    }

    [Theory]
    [InlineData("import fn lib.secret()", "lib.secret")]
    [InlineData("import fn lib.nope()", "lib.nope")]
    [InlineData("import fn nolib.add(i32)", "nolib.add")]
    [InlineData("import fn lib.add(f32) -> (i32)", "but it is (i32) -> (i32)")]
    [InlineData("import type lib.Nope", "lib.Nope")]
    [InlineData("import global lib.score: f32", "but it is I32")]
    public void WrongImportsFailTheLoad(string import, string message)
    {
        using ThrudModule library = Assembler.Assemble(Library);
        using ThrudModule user = Assembler.Assemble($$"""
            module user
            {{import}}
            fn f() {
              Ret0
            }
            """);
        using Instance instance = new ThrudRuntime().CreateInstance();
        instance.Load(library);
        var error = Assert.Throws<ModuleLoadException>(() => instance.Load(user));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADifferentLayoutFailsTheLoad()
    {
        using ThrudModule old = Assembler.Assemble(Library);
        using ThrudModule current = Assembler.Assemble(Library.Replace("legs: i32", "wings: i32\n  legs: i32", StringComparison.Ordinal));
        using ThrudModule game = Assembler.Assemble(Game, old);
        using Instance instance = new ThrudRuntime().CreateInstance();
        var error = Assert.Throws<ModuleLoadException>(() => instance.Load(current, game));
        Assert.Contains("another version of 'lib.Animal'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingVirtualMethodsFailTheLoad()
    {
        using ThrudModule library = Assembler.Assemble(Library.Replace("abstract ", "", StringComparison.Ordinal));
        using Instance instance = new ThrudRuntime().CreateInstance();
        var error = Assert.Throws<ModuleLoadException>(() => instance.Load(library));
        Assert.Contains("has no implementation", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InitializersRunOnceAndCanFail()
    {
        using ThrudModule module = Assembler.Assemble("""
            module m
            public global ready: i32
            init setup
            fn setup() {
              LdGlob32 w0, ready
              AddK32 w0, w0, 1
              StGlob32 w0, ready
              Ret0
            }
            """);
        using ThrudModule broken = Assembler.Assemble("""
            module broken
            init setup
            fn setup() {
              Panic "no"
            }
            """);
        using Instance first = new ThrudRuntime().CreateInstance(), second = new ThrudRuntime().CreateInstance();
        Assert.Equal(Status.Ok, first.Load(module));
        Assert.Equal(Status.Ok, second.Load(module));
        Assert.Equal(1, BitConverter.ToInt32(first.GetGlobal("m", "ready")));
        Assert.Equal(Status.Panic, first.Load(broken));
        Assert.Equal("broken.setup", first.LastTrap.Function);
    }

    [Fact]
    public void WeakReferencesTravelThroughGlobalsAndCalls()
    {
        using var script = new Script("""
            class Node {
              x: i32
            }
            array Watchers = weak
            global watched: weak
            fn get() -> (weak) {
              weak k
              var p
              GlobPtr p, watched
              LdIndWeak k, p, 0
              RefTake w0, k
              Ret1 w0
            }
            public fn f() -> (i32) {
              strong n, again, list
              weak k
              var p, i, result
              New n, Node
              WeakFromRef k, n
              GlobPtr p, watched
              StIndWeak k, p, 0
              LoadK32 i, 3
              NewArray list, i, Watchers
              LoadK32 i, 1
              ElemPtr p, list, i, 8, 0
              StIndWeak k, p, 0
              Call w0, get
              WeakMove k, w0
              WeakUpgrade again, k
              RefEq result, again, n
              RefRelease n
              RefRelease again
              Call w0, get
              WeakMove k, w0
              WeakUpgrade again, k
              IsNull i, again
              Add32 result, result, i
              GlobPtr p, watched
              WeakRelease k
              StIndWeak k, p, 0
              Ret1 result
            }
            """);
        Assert.Equal(2ul, script.Call("f"));
        script.AssertNoLeaks();
    }
}

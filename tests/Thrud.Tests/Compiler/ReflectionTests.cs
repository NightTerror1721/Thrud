using Thrud.Compiler;
using Thrud.Compiler.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;
using Xunit;

namespace Thrud.Tests.Compiler;

/// <summary><c>typeof</c>, <c>nameof</c>, <c>sizeof</c> and <c>alignof</c>, and what <c>Type</c> and its lists say.</summary>
public sealed class ReflectionTests
{
    /// <summary>The checks that a source counts as wrong; it runs twice, and the second time leaves nothing behind.</summary>
    private static void Check(string declarations, string checks, params (string Name, string Text)[] others)
    {
        using var script = new CompiledScript(Modules.Compile($$"""
            {{declarations}}
            var wrong = ""
            fn ck(got: string, expected: string, at: string) {
                if got != expected { wrong += $"{at}: {got} | " }
            }
            fn run() {
            {{checks}}
            }
            public fn check() -> string {
                wrong = ""
                run()
                let all = wrong
                wrong = ""
                return all
            }
            """, others));
        for (int time = 0; time < 2; time++)
        {
            int before = script.Instance.LiveBlocks;
            Status status = script.TryCall("check", out ulong text);
            Assert.True(status == Status.Ok, $"{status}: {script.Instance.DescribeException(script.Instance.TakeException())}");
            string wrong = script.Instance.GetString(text);
            script.Instance.Release(text);
            Assert.True(wrong.Length == 0, wrong);
            if (time == 1)
            {
                Assert.Equal(before, script.Instance.LiveBlocks);
            }
        }
    }

    [Fact]
    public void SizesAndNames() => Check("""
        struct P { var a: i8
         var b: i64
         var c: i8 }
        struct Empty { }
        class C { public var hp: int = 1
         public prop full: bool => true
         public fn hit(n: int) -> int => n }
        enum Color { Red, Green }
        const size = sizeof(P)
        fn of<T>() -> string => $"{sizeof(T)}/{alignof(T)}"
        fn name<T>(x: T) -> string => nameof(T) + nameof(x)
        """, """
         ck($"{sizeof(i8)} {sizeof(int)} {sizeof(i64)} {sizeof(float)} {sizeof(bool)}", "1 4 8 4 1", "sizeof")
         ck($"{sizeof(P)} {alignof(P)} {size}", "24 8 24", "struct")
         ck($"{sizeof(C)} {alignof(C)} {sizeof(string)}", "8 8 8", "references")
         ck($"{alignof(i16)} {alignof(Empty)} {alignof(Color)}", "2 1 4", "alignof")
         ck($"{of<i8>()} {of<P>()} {of<C>()} {of<i16>()}", "1/1 24/8 8/8 2/2", "generic")
         let c = C()
         let items = [c]
         ck(nameof(c) + nameof(C.hp) + nameof(c.full) + nameof(c.hit) + nameof(Color.Red) + nameof(items.count) + nameof(int), "chpfullhitRedcountint", "nameof")
         ck(name(3), "Tx", "nameof generic")
        """);

    [Fact]
    public void TypesOfNamesAndValues() => Check("""
        interface Walks { }
        class Animal: Walks { }
        class Dog: Animal { public var age: int = 3 }
        sealed class Cat: Animal { }
        struct V { var x: int }
        enum Color { Red, Green }
        class Box<T> { public var item: T? = null }
        var calls = 0
        fn made() -> V { calls += 1
         return V(1) }
        fn of<T>() -> Type => typeof(T)
        fn full<T>() -> string => typeof(Box<T>).name
        """, """
         ck(typeof(Dog).name, "Dog", "name")
         ck(typeof(Dog).fullName, "test::Dog", "fullName")
         ck(typeof(Dog).module, "test", "module")
         ck(typeof(int).name + typeof(string).name + typeof(int[]).name, "intstringint[]", "language")
         let a: Animal = Dog()
         let w: Walks = Cat()
         let x: any = 5
         ck(typeof(a).name + typeof(w).name + typeof(x).name, "DogCatint", "dynamic")
         let y: any = V(3)
         ck($"{typeof(y)} {typeof(made())} {calls % 2}", "V V 1", "values")
         calls += 1
         ck($"{typeof(a) == typeof(Dog)} {typeof(a) == typeof(Animal)} {of<Dog>() == typeof(Dog)}", "true false true", "same object")
         ck($"{of<int>()} {of<Box<int>>()} {full<string>()}", "int Box<int> Box<string>", "generic")
         let b: any = Box<V>()
         let l: any = [1, 2]
         ck($"{typeof(b)} {typeof(l)}", "Box<V> List<int>", "instances")
         if let p = typeof(Dog).parent { ck(p.name, "Animal", "parent") } else { ck("none", "", "parent") }
         ck($"{typeof(Animal).parent == null} {typeof(int).parent == null}", "true true", "no parent")
         ck($"{typeof(Dog).isSubtypeOf(typeof(Animal))} {typeof(Dog).isSubtypeOf(typeof(Walks))} {typeof(Animal).isSubtypeOf(typeof(Dog))} {typeof(int).isSubtypeOf(typeof(any))} {typeof(Dog).isSubtypeOf(typeof(Dog))}", "true true false true true", "isSubtypeOf")
         ck($"{typeof(Dog).interfaces.length} {typeof(Dog).interfaces[0]}", "1 Walks", "interfaces")
         let Dog = 3
         ck($"{typeof(Dog)} {typeof(type Dog)}", "int Dog", "the value wins")
         let items = [V(1)]
         ck(typeof(items[0]).name, "V", "indexed")
        """);

    [Fact]
    public void Members() => Check("""
        class Base { public var hp: int = 7
         public virtual fn hit(n: int) { }
         private var secret: int = 1 }
        class Hero: Base { public let name: string = "Ana"
         public static var count: int = 4
         public var other: Hero? = null
         public var at: V? = V(1.5)
         public var none: V? = null
         public prop level: int => 3
         public prop title: string { get; set } = "x"
         public override fn hit(n: int) { }
         public static fn make(a: string, b: V) -> Hero => Hero()
         fn seen() -> string { var s = ""
          for f in typeof(Hero).fields { s += f.name + " " }
          return s } }
        struct V { var x: float }
        enum Shape { Dot, Circle(r: float, at: V) }
        enum Rar { Low = 2, High = 9 }
        """, """
         let t = typeof(Hero)
         var s = ""
         for f in t.fields { s += $"{f.name}:{f.type}:{f.owner}:{f.isReadonly}:{f.isStatic} " }
         ck(s, "hp:int:Base:false:false name:string:Hero:true:false count:int:Hero:false:true other:Hero?:Hero:false:false at:V?:Hero:false:false none:V?:Hero:false:false ", "fields")
         s = ""
         for p in t.properties { s += $"{p.name}:{p.type}:{p.isReadonly} " }
         ck(s, "level:int:true title:string:false ", "properties")
         s = ""
         for m in t.methods {
             s += m.name + "("
             for p in m.parameters { s += $"{p.name}:{p.type} " }
             s += $"){m.owner}{m.isStatic}{m.returnType?.name ?? "-"} "
         }
         ck(s, "hit(n:int )Herofalse- make(a:string b:V )HerotrueHero seen()Herofalsestring ", "methods")
         s = ""
         for c in typeof(Shape).cases { s += $"{c.name}:{c.owner}:{c.value}:{c.fields.length} " }
         for c in typeof(Rar).cases { s += $"{c.name}:{c.value} " }
         ck(s, "Dot:Shape:0:0 Circle:Shape:1:2 Low:2 High:9 ", "cases")
         let h = Hero()
         h.hp = 12
         s = ""
         for f in t.fields { s += $"{f.read(h)?.toString() ?? "null"} " }
         ck(s, "12 Ana 4 null V(x: 1.5) null ", "read")
         ck($"{typeof(Base).fields.length} {typeof(int).fields.length}", "1 0", "private")
        """);

    [Fact]
    public void AttributesAreMadeWhenAsked() => Check("""
        class Range: Attribute { public let min: int
         public let max: int
         public constructor(min: int, max: int = 10) { this.min = min
          this.max = max
          made += 1 } }
        class Tag: Attribute { public let text: string
         public constructor(text: string) { this.text = text } }
        class Special: Tag { public constructor() : super("special") { } }
        class Kind: Attribute { public let type: Type
         public constructor(type: Type) { this.type = type } }
        var made = 0
        [Tag("data"), Kind(typeof(Data))] class Data { [Range(1, 5)] public var a: int = 1
         [Range(2), Special] public var b: int = 2
         public var c: int = 3
         [Tag("m")] public fn m([Range(7)] n: int) { } }
        enum E { [Tag("one")] One, Two }
        fn find<A: Attribute>(f: FieldInfo) -> bool => f.attribute<A>() != null
        """, """
         made = 0
         let t = typeof(Data)
         var s = ""
         for f in t.fields { if let r = f.attribute<Range>() { s += $"{f.name}:{r.min}-{r.max} " } }
         ck(s + $"{made}", "a:1-5 b:2-10 2", "attribute")
         ck(t.attribute<Tag>()?.text ?? "none", "data", "type")
         ck(t.attribute<Kind>()?.type?.name ?? "none", "Data", "a type")
         ck(t.fields[1].attribute<Tag>()?.text ?? "none", "special", "subclass")
         ck($"{t.fields[2].attribute<Tag>() == null} {t.fields[2].attributes.length} {t.fields[1].attributes.length} {t.attributes.length}", "true 0 2 2", "attributes")
         ck(typeof(t.fields[1].attributes[1]).name, "Special", "in order")
         ck(t.methods[0].attribute<Tag>()?.text ?? "none", "m", "method")
         ck($"{t.methods[0].parameters[0].attribute<Range>()?.min ?? 0}", "7", "parameter")
         ck(typeof(E).cases[0].attribute<Tag>()?.text ?? "none", "one", "case")
         ck($"{find<Range>(t.fields[0])} {find<Tag>(t.fields[0])}", "true false", "generic")
        """);

    [Fact]
    public void OnlyWhatTheCodeCouldUse() => Check("""
        import lib.{Data, Open, plain, seenInside, Node}
        class Mine: Data { fn names() -> string { var s = ""
          for f in typeof(Data).fields { s += f.name + " " }
          return s } }
        """, """
         var s = ""
         for f in typeof(Data).fields { s += f.name + " " }
         ck(s, "open inner ", "from outside")
         ck(Mine().names(), "open inner kept ", "from a subclass")
         ck(seenInside(), "open inner own kept ", "from inside")
         ck($"{typeof(plain()).fields.length} {typeof(plain())} {typeof(plain()).module}", "0 Hidden lib", "of a private class")
         ck(typeof(Mine).parent?.fullName ?? "none", "lib::Data", "parent of another module")
         s = ""
         for f in typeof(Open<int>).fields { s += $"{f.name}:{f.type}:{f.read(Open(3))?.toString() ?? "null"} " }
         ck(s, "item:int:3 ", "generic of another module")
         ck($"{typeof(Data).fields[0].read(Data())?.toString() ?? "null"}", "1", "read")
         ck($"{typeof(Node<int>).fields[0].type} {typeof(Node<int>).fields[1].type}", "Node<int>? int?", "recursive generic")
        """, ("lib", """
        public class Data { public var open: int = 1
         internal var inner: int = 2
         private var own: int = 3
         protected var kept: int = 4
         public fn seen() -> string { var s = ""
          for f in typeof(Data).fields { s += f.name + " " }
          return s } }
        private class Hidden { public var x: int = 1 }
        public class Open<T> { public let item: T
         public constructor(item: T) { this.item = item } }
        public class Node<T> { public var next: Node<T>? = null
         public var value: T? = null }
        public fn plain() -> any => Hidden()
        public fn seenInside() -> string => Data().seen()
        """));

    [Fact]
    public void GenericsKeepWhatTheirDefinitionSays() => Check("""
        class Note: Attribute { public let n: int
         public constructor(n: int) { this.n = n } }
        [Note(1)] class Box<T> { [Note(2)] public var item: T? = null
         public var pair: (T, int)? = null
         public static var made: int = 6
         [Note(3)] public fn put(x: T) { item = x }
         public fn mine() -> Type => typeof(T)
         public fn whole() -> string => typeof(this).name }
        class Deep<T>: Box<List<T>> { public var more: T[] = [] }
        fn note<T>() -> int => typeof(T).attribute<Note>()?.n ?? 0
        fn field<T>(x: T, at: int) -> string => typeof(x).fields[at].read(x)?.toString() ?? "null"
        """, """
         let b = Box<string>()
         b.put("hi")
         b.pair = ("a", 2)
         let t = typeof(b)
         ck($"{t} {t.fields[0].type} {t.fields[1].type} {t.methods[0].parameters[0].type}", "Box<string> string? (string, int)? string", "types")
         ck($"{note<Box<int>>()} {t.fields[0].attribute<Note>()?.n ?? 0} {t.methods[0].attribute<Note>()?.n ?? 0}", "1 2 3", "attributes")
         ck($"{field(b, 0)} {field(b, 1)} {field(b, 2)}", "hi (a, 2) 6", "read")
         ck($"{b.mine()} {b.whole()} {Box<Box<int>>().mine()}", "string Box<string> Box<int>", "inside")
         let d = Deep<int>()
         ck($"{typeof(d).parent?.name ?? "-"} {typeof(d).fields.length} {typeof(d).fields[3].type}", "Box<List<int>> 4 int[]", "parent")
         ck($"{typeof(d).isSubtypeOf(typeof(Box<List<int>>))} {typeof(d).isSubtypeOf(typeof(Box<int>))}", "true false", "subtype")
        """);

    [Fact]
    public void ReadsEveryKindOfField() => Check("""
        struct In { var a: i8
         var s: string }
        enum Color { Red, Green }
        enum Shape { Dot, At(x: int, name: string) }
        class All { public var a: bool = true
         public var b: i8 = -3
         public var c: float = 1.5
         public var d: char = 'x'
         public var e: string = "e"
         public var f: In = In(1, "in")
         public var g: Color = .Green
         public var h: Shape = .At(1, "n")
         public var i: int? = 5
         public var j: In? = In(2, "j")
         public var k: fn(int) -> int = x => x + 1
         public var l: (fn() -> int)? = null
         public weak var m: All? = null
         public var n: int[] = [1, 2]
         public var o: (int, string) = (1, "o")
         public var p: i64 = 9
         public static var q: string = "static"
         public static let r: In = In(7, "r")
         public var last: int[2] = [4, 5] }
        """, """
         let all = All()
         all.m = all
         var s = ""
         for f in typeof(All).fields {
             let v = f.read(all)
             s += f.name
             if f.name != "k" && f.name != "m" && f.name != "n" && f.name != "last" { s += (v?.toString() ?? "null") + " " }
         }
         ck(s, "atrue b-3 c1.5 dx ee fIn(a: 1, s: in) gGreen hAt(x: 1, name: n) i5 jIn(a: 2, s: j) klnull mno(1, o) p9 qstatic rIn(a: 7, s: r) last", "all")
         let add = typeof(All).fields[10].read(all)! as! fn(int) -> int
         ck($"{typeof(All).fields[12].read(all) == all} {add(4)}", "true 5", "references")
         let i: any = In(5, "five")
         ck(typeof(In).fields[1].read(i)?.toString() ?? "null", "five", "of a box")
         var failed = ""
         try { typeof(All).fields[0].read("no") } catch e: InvalidCastException { failed += "cast " }
         try { typeof(All).fields[0].read(null) } catch e: NullReferenceException { failed += "null " }
         ck(failed + (typeof(All).fields[16].read(null)?.toString() ?? "-"), "cast null static", "failures")
        """);

    [Fact]
    public void AnywhereInTheCode() => Check("""
        import lib.{Holder, nameIn, tell}
        import lib as l
        interface Named { prop id: int { get }
         fn go(n: int) -> string }
        interface More: Named { fn stop() }
        struct S: Named { let k: int
         prop id: int => k
         fn go(n: int) -> string => typeof(this).name }
        class Animal { public fn who() -> Type => typeof(this)
         public static let kind: Type = typeof(Animal) }
        class Dog: Animal { public event barked(loud: bool)
         public prop this[i: int]: int => i
         public fn many<T>(x: T) -> T => x }
        class Uses: Attribute { public let types: Type[]
         public constructor(types: Type[]) { this.types = types } }
        [Uses([typeof(S), typeof(int[]), typeof(l.Holder<int>)])] class Wide { }
        let first: Type = typeof(Dog)
        extend Animal { fn text() -> string => typeof(this).name }
        co fn names() yields string { yield typeof(S).name
         yield typeof(Dog).name }
        fn deep<T>() -> string { let f = () => typeof(T[]).name
         return f() }
        enum Way { Up, Down }
        fn show<T: Named>(x: T) -> string => typeof(x).name + typeof(T).name
        """, """
         ck($"{first} {Dog().who()} {Animal.kind} {Dog().text()} {typeof(S(1))}", "Dog Dog Animal Dog S", "globals and this")
         var s = ""
         for n in start names() { s += n + " " }
         ck(s + deep<S>() + " " + deep<(int, S)>(), "S Dog S[] (int, S)[]", "generator and lambda")
         ck($"{show(S(1))} {show<Named>(S(1))}", "SS SNamed", "interfaces")
         ck($"{typeof(int?)} {typeof((int, string))} {typeof(any)} {typeof(fn(int) -> int)} {typeof(Way)} {typeof(Way.Up)} {typeof(int[3])} {typeof(List<S>)} {typeof(Map<string, int>)}",
            "int? (int, string) any fn(int) -> int Way Way int[3] List<S> Map<string, int>", "written types")
         ck($"{typeof(1)} {typeof("a")} {typeof(1.5)} {typeof([1])} {typeof((1, "a"))} {typeof('a')} {typeof((1 + 2))}", "int string float List<int> (int, string) char int", "literals")
         var seen: Map<Type, int> = [:]
         seen[typeof(Dog)] = 1
         seen[typeof(S)] = 2
         seen[Dog().who()] = 5
         ck($"{seen.length} {seen[typeof(Dog)]}", "2 5", "a key")
         ck($"{typeof(More).methods.length} {typeof(More).interfaces.length} {typeof(S).properties[0].name} {typeof(Dog).methods.length}", "2 1 id 2", "interfaces")
         let types = typeof(Wide).attribute<Uses>()!.types
         ck($"{types[0]} {types[1]} {types[2]}", "S int[] Holder<int>", "types in an attribute")
         ck($"{nameIn<S>()} {Holder<Dog>().name()} {Holder<Dog>().fields()} {tell(S(1))} {l.nameIn<Way>()}", "S Dog 2 S Way", "generic code of another module")
         ck(nameof(l.Holder) + nameof(l) + nameof(More.stop) + nameof(Way.Up) + nameof(first.name) + nameof(seen.length), "HolderlstopUpnamelength", "nameof")
         ck($"{typeof(typeof(int))} {typeof(first.fields)}", "Type FieldInfo[]", "reflection itself")
         let whole = typeof(first) == typeof(Type)
         ck($"{whole} {first.isSubtypeOf(Animal.kind)}", "true true", "comparisons")
        """, ("lib", """
        public class Holder<T> { private var item: T? = null
         private var other: int = 1
         public fn name() -> string => typeof(T).name
         public fn fields() -> int => typeof(Holder<T>).fields.length }
        public fn nameIn<T>() -> string => typeof(T).name
        public fn tell<T>(x: T) -> string => typeof(x).name
        """));

    [Fact]
    public void ATypeOfTheProgramCanHaveTheName() => Check("""
        class Type { public var n: int = 1 }
        class FieldInfo { }
        """, """
         ck($"{typeof(Type).fullName} {typeof(Type()).fields.length} {typeof(FieldInfo).name} {Type().n}", "test::Type 1 FieldInfo 1", "own Type")
        """);

    [Fact]
    public void TheFileKeepsTheTypesInAttributes()
    {
        CompileResult result = CompiledScript.Compile("class Of: Attribute { public constructor(type: Type, more: Type? = null) { } }\n[Of(typeof(Item))] class A { }\nclass Item { }");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        AttributeDefinition attribute = Assert.Single(ThrudModule.Load(result.Modules[0].File).Attributes);
        Assert.Equal(new AttributeTypeValue("test::Item"), attribute["type"]);
        Assert.Null(attribute["more"]);
    }

    [Fact]
    public void WithoutTypeofTheFileSaysNothing()
    {
        const string source = "class A { [Obsolete] public var x: int = 1 }\n// typeof\nfn f(typeofs: int) -> string => nameof(typeofs) + $\"{sizeof(A)}\"";
        CompileResult result = CompiledScript.Compile(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Null(ThrudModule.Load(result.Modules[0].File).Reflection);
    }

    [Fact]
    public void TheLimitsThatAreDocumented() => Check("""
        class Fault: Exception { public let code: int
         public constructor(code: int) : super("m") { this.code = code } }
        class Own { private var a: int = 1
         fn seen() -> int { let f = () => typeof(Own).fields.length
          return f() } }
        extend Own { fn outside() -> int => typeof(Own).fields.length }
        class Lone<T> { public static var n: int = 1
         public var x: int = 1 }
        co fn count() yields int { yield 1 }
        """, """
         ck($"{typeof(Exception).fields.length} {typeof(Fault).fields.length} {typeof(Fault).parent?.name ?? "-"} {typeof(Fault).parent?.module ?? "-"}", "0 1 Exception std", "exceptions")
         ck($"{Own().seen()} {Own().outside()}", "1 0", "private in a lambda and in an extension")
         let g: any = start count()
         ck($"{typeof(start count())} {typeof(g)}", "Generator<int> coroutine", "generator")
         var e: Exception? = null
         try { throw Fault(3) } catch x { e = x }
         if e != null { ck($"{typeof(e)} {typeof(e).fields[0].read(e)?.toString() ?? "-"}", "Fault 3", "thrown") }
         var failed = ""
         try { typeof(Lone<int>).fields[0].read(null) } catch x: InvalidOperationException { failed = x.message }
         ck(failed, "No module uses test::Lone<int>.n, so it has no value.", "static of a generic")
        """);

    [Fact]
    public void ValuesOfTheStructsOfAnotherModule() => Check("""
        import lib.{Point, boxed}
        """, """
         let own: any = Point(3)
         let f = typeof(Point).fields[0]
         ck($"{f.read(own)?.toString() ?? "-"} {f.read(boxed())?.toString() ?? "-"} {f.read(own)?.toString() ?? "-"}", "3 8 3", "boxes of both")
        """, ("lib", """
        public struct Point { public var x: int }
        public fn boxed() -> any => Point(8)
        public fn kind() -> Type => typeof(Point)
        """));

    [Fact]
    public void AttributesOfTheParametersOfAGenericType() => Check("""
        class Rate: Attribute { public let n: int
         public constructor(n: int) { this.n = n } }
        class Pool<T> { public fn add([Rate(4)] x: T) -> int => 1 }
        """, """
         let p = typeof(Pool<int>).methods[0].parameters[0]
         ck($"{p.name} {p.attribute<Rate>()?.n ?? 0} {p.attributes.length}", "x 4 1", "of a parameter")
        """);

    [Fact]
    public void InterfacesHaveWhatTheyExtend() => Check("""
        interface Gives<out T> { fn give() -> T }
        interface Both<T>: Gives<T> { fn take(x: T) }
        """, """
         let t = typeof(Both<string>)
         ck($"{t.interfaces.length} {t.methods.length} {t.methods[0].name} {t.methods[0].returnType?.name ?? "-"} {t.methods[1].name}", "1 2 give string take", "generic interfaces that nothing implements")
        """);

    [Theory]
    [InlineData("fn f() -> string => nameof(nothing)", "TH2003")]
    [InlineData("class C { }\n fn f() -> string => nameof(C.nothing)", "TH2042")]
    [InlineData("class C { private var x: int = 1 }\n fn f() -> string => nameof(C.x)", "TH2043")]
    [InlineData("class C { }\n fn f(c: C?) -> Type => typeof(c)", "TH2079")]
    [InlineData("fn f() -> Type => typeof(nothing)", "TH2003")]
    [InlineData("fn f() -> int => sizeof(Nothing)", "TH2001")]
    [InlineData("class C { }\n fn f() -> bool => typeof(C).attribute<C>() == null", "TH2195")]
    [InlineData("fn f() { let t = typeof(int)\n t.name = \"x\" }", "TH2044")]
    [InlineData("fn f() -> Type => Type()", "TH2091")]
    [InlineData("fn f() -> Exception => HostException()", "TH2091")]
    [InlineData("class Of: Attribute { public constructor(t: Type) { } }\n[Of(typeof(T))] class G<T> { }", "TH2003")]
    [InlineData("class Of: Attribute { public constructor(t: Type) { } }\nclass G<T> { [Of(typeof(T))] var x: int = 1 }", "TH2003")]
    [InlineData("fn of<T>(x: T) -> Type => typeof(x)\nfn f(n: int?) -> Type => of(n)", "TH2159")]
    [InlineData("fn f<T>() { const n = sizeof(T) }", "TH4001")]
    public void WhatIsWrong(string source, string code) => Assert.Equal([code], CompiledScript.Codes(source));

    [Fact]
    public void AModuleWithoutDataSaysSo()
    {
        CompileResult library = Compilation.Create([SourceText.From("module lib\npublic class C { public var x: int = 1 }", "lib.thrud")], [], [], new() { Metadata = true }).Emit();
        Assert.Null(ThrudModule.Load(library.Modules[0].File).Reflection);
        CompileResult reflected = Compilation.Create([SourceText.From("module lib\npublic class C { public var x: int = 1 }", "lib.thrud")], [], [], new() { Metadata = true, Reflection = true }).Emit();
        Assert.Equal(("InvalidOperationException: The module of lib::C was compiled without data for reflection.", 0ul), Run(library.Modules[0].File));
        Assert.Equal(("none", 1ul), Run(reflected.Modules[0].File));

        static (string, ulong) Run(byte[] file)
        {
            CompileResult user = Compilation.Create([SourceText.From("module test\nimport lib.{C}\npublic fn run() -> int => typeof(C).fields.length", "test.thrud")], [], [ModuleReference.From(file)]).Emit();
            Assert.True(user.Success, string.Join("\n", user.Diagnostics));
            using Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions());
            Assert.Equal(Status.Ok, instance.Load([ThrudModule.Load(file), ThrudModule.Load(user.Modules[0].File)]));
            var results = new ulong[1];
            instance.Invoke(instance.GetFunction("test", "run"), [], results);
            ulong exception = instance.TakeException();
            string failed = instance.DescribeException(exception).Split('\n')[0].TrimEnd();
            instance.Release(exception);
            return (failed, results[0]);
        }
    }

    /// <summary>Whatever byte is wrong, the file is refused, or the script ends by itself: nothing reads where it should not.</summary>
    [Fact]
    public void DamagedDataIsSafe()
    {
        CompileResult result = CompiledScript.Compile("""
            class Tag: Attribute { public let n: int
             public constructor(n: int) { this.n = n } }
            struct V { var x: int
             var s: string }
            [Tag(1)] class A { [Tag(2)] public var x: int? = 1
             public var v: V = V(1, "a")
             public var o: A? = null
             public static var z: V = V(2, "b") }
            class B: A { public fn m(n: int) { } }
            public fn run() -> int {
                var n = 0
                let b = B()
                for f in typeof(b).fields {
                    if f.read(b) != null { n += 1 }
                    n += f.attributes.length + (f.attribute<Tag>()?.n ?? 0) + f.type.name.byteLength
                }
                for m in typeof(b).methods { n += m.parameters.length }
                return n + typeof(b).attributes.length + typeof(A).attributes.length
            }
            """);
        byte[] file = result.Modules[0].File;
        byte[] section = Section(file, out int start);
        var random = new Random(7);
        int refused = 0, ran = 0;
        for (int i = 0; i < section.Length * 2; i++)
        {
            byte[] damaged = [.. file];
            damaged[start + (i / 2)] = (byte)(i % 2 == 0 ? damaged[start + (i / 2)] + 1 : random.Next(256));
            using Instance instance = new ThrudRuntime().CreateInstance(new InstanceOptions());
            Assert.Equal(Status.Ok, instance.Load([ThrudModule.Load(damaged)]));
            Status status = instance.Invoke(instance.GetFunction("test", "run"), [], new ulong[1]);
            instance.Release(instance.TakeException());
            ran += status == Status.Ok ? 1 : 0;
            refused += status != Status.Ok ? 1 : 0;
        }

        Assert.True(ran > 0 && refused > 0, $"{ran} {refused}");
    }

    private static byte[] Section(byte[] file, out int start)
    {
        // The last one of the table after the header.
        int first = BitConverter.ToInt32(file, 8), last = 8;
        for (int at = 8; at < first && BitConverter.ToInt32(file, at) is var offset && offset >= first && offset <= file.Length && BitConverter.ToInt32(file, at + 4) is var size && size >= 0 && offset + size <= file.Length; at += 8)
        {
            last = at;
        }

        start = BitConverter.ToInt32(file, last);
        return file[start..(start + BitConverter.ToInt32(file, last + 4))];
    }
}

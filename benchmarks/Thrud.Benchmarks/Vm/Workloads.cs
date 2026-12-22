using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Thrud.Benchmarks.Vm;

/// <summary>
/// The programs planned in docs/vm.md. The bytecode is what a simple compiler would produce: no trick that
/// needs knowledge of the whole program.
/// </summary>
internal static class Workloads
{
    private const double TimeStep = 0.01;

    /// <summary>x, y, z, vx, vy, vz and mass.</summary>
    private static readonly double[][] s_bodies =
    [
        [0, 0, 0, 0, 0, 0, 39.47841760435743],
        [4.841431442464721, -1.1603200440274284, -0.10362204447112311, 0.606326392995832, 2.81198684491626, -0.02521836165988763, 0.03769367487038949],
        [8.34336671824458, 4.124798564124305, -0.4035234171143214, -1.0107743461787924, 1.8256623712304119, 0.008415761376584154, 0.011286326131968767],
        [12.894369562139131, -15.111151401698631, -0.22330757889265573, 1.0827910064415354, 0.8687130181696082, -0.010832637401363636, 0.0017237240570597112],
        [15.379697114850917, -25.919314609987964, 0.17925877295037118, 0.979090732243898, 0.5946989986476762, -0.034755955504078104, 0.0020336868699246304],
    ];

    public static Workload[] All { get; } =
    [
        new("loop", Loop,
            """
            function run()
              local sum = 1
              for i = 0, 999999 do
                sum = (sum * 31 + i) ~ (sum >> 7)
              end
              return sum
            end
            """,
            """
            public fn run() -> (i64) {
              var sum, i, n, t
              LoadK32 sum, 1
              LoadK32 i, 0
              LoadK64 n, 1000000
            loop:
              ShrUK64 t, sum, 7
              MulK64 sum, sum, 31
              Add64 sum, sum, i
              Xor64 sum, sum, t
              AddK64 i, i, 1
              JmpLtS64 i, n, loop
              Ret1 sum
            }
            """)
        {
            Source = """
                public fn run() -> i64 {
                  var sum: i64 = 1
                  for i in 0..1_000_000i64 {
                    sum = (sum * 31 + i) ^ i64(u64(sum) >> 7)
                  }
                  return sum
                }
                """,
        },

        new("fib", () => Fib(27),
            """
            local function fib(n)
              if n < 2 then return n end
              return fib(n - 1) + fib(n - 2)
            end
            function run() return fib(27) end
            """,
            """
            fn fib(n: i32) -> (i32) {
              var a
              JmpGeSK32 n, 2, more
              Ret1 n
            more:
              AddK32 w0, n, -1
              Call w0, fib
              Mov a, w0
              AddK32 w0, n, -2
              Call w0, fib
              Add32 w0, a, w0
              Ret1 w0
            }
            public fn run() -> (i64) {
              LoadK32 w0, 27
              Call w0, fib
              Ret1 w0
            }
            """)
        {
            Source = """
                fn fib(n: int) -> int {
                  if n < 2 { return n }
                  return fib(n - 1) + fib(n - 2)
                }
                public fn run() -> i64 => fib(27)
                """,
        },

        new("nbody", NBody, NBodyInLua(), NBodyInThrud()) { IsFloat = true, Source = NBodySource() },

        // The same simulation with the bodies in five struct locals, which helpers change through ref.
        new("nbody-local", NBody, NBodyInLua(), NBodyLocalBytecode()) { IsFloat = true, Source = NBodyLocalSource() },

        new("events", Events,
            """
            function run(creature, amount)
              local hp = get_hp(creature) - amount
              if hp <= 0 then
                hp = 100
              end
              set_hp(creature, hp)
              return hp
            end
            """,
            """
            import host game.get_hp(handle) -> (i32)
            import host game.set_hp(handle, i32)
            public fn run(creature: handle, amount: i32) -> (i32) {
              var hp
              Mov w0, creature
              CallHost w0, get_hp
              Sub32 hp, w0, amount
              JmpGtSK32 hp, 0, alive
              LoadK32 hp, 100
            alive:
              Mov w0, creature
              Mov w1, hp
              CallHost w0, set_hp
              Ret1 hp
            }
            """)
        {
            EventCalls = 10_000,
            Source = """
                import game.api.{get_hp, set_hp}

                public fn run(creature: i64, amount: int) -> int {
                    var hp = get_hp(creature) - amount
                    if hp <= 0 { hp = 100 }
                    set_hp(creature, hp)
                    return hp
                }
                """,
        },

        new("host", Host,
            $$"""
            function run()
              local sum = 0
              for i = 1, 100000 do
                sum = sum + get_hp({{(long)Game.Handle}})
              end
              return sum
            end
            """,
            $$"""
            import host game.get_hp(handle) -> (i32)
            public fn run() -> (i64) {
              var sum, i, n, creature
              LoadK64 creature, {{(long)Game.Handle}}
              LoadK32 sum, 0
              LoadK32 i, 0
              LoadK32 n, 100000
            loop:
              Mov w0, creature
              CallHost w0, get_hp
              Add32 sum, sum, w0
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
              Ret1 sum
            }
            """)
        {
            Source = $$"""
                import game.api.{get_hp}

                public fn run() -> i64 {
                    let creature: i64 = {{(long)Game.Handle}}
                    var sum: i64 = 0
                    for i in 0..100000 { sum += get_hp(creature) }
                    return sum
                }
                """,
        },

        new("strings", StringBuilding,
            """
            function run()
              local total = 0
              for i = 0, 9999 do
                local s = "item " .. i .. ":" .. i % 10
                total = total + #s
                if s == "item 500:0" then total = total + 1000000 end
              end
              return total
            end
            """,
            """
            public fn run() -> (i64) {
              strong item, colon, target, s, t
              var i, total, digit
              LoadStr item, "item "
              LoadStr colon, ":"
              LoadStr target, "item 500:0"
              LoadK32 i, 0
              LoadK32 total, 0
            loop:
              Mov w0, i
              CallIntrinsic w0, string.from_i32
              RefMove t, w0
              Mov w0, item
              Mov w1, t
              CallIntrinsic w0, string.concat
              RefMove s, w0
              Mov w0, s
              Mov w1, colon
              CallIntrinsic w0, string.concat
              RefMove s, w0
              LoadK32 digit, 10
              RemS32 w0, i, digit
              CallIntrinsic w0, string.from_i32
              RefMove t, w0
              Mov w0, s
              Mov w1, t
              CallIntrinsic w0, string.concat
              RefMove s, w0
              ArrayLen w0, s
              Add32 total, total, w0
              Mov w0, s
              Mov w1, target
              CallIntrinsic w0, string.equals
              JmpIfNot w0, next
              LoadK32 w0, 1000000
              Add32 total, total, w0
            next:
              AddK32 i, i, 1
              JmpLtSK32 i, 10000, loop
              Ret1 total
            }
            """)
        {
            Source = """
                public fn run() -> i64 {
                  var total: i64 = 0
                  for i in 0..10000 {
                    let s = $"item {i}:{i % 10}"
                    total += s.byteLength
                    if s == "item 500:0" { total += 1000000 }
                  }
                  return total
                }
                """,
        },

        new("dictionary", Dictionary,
            """
            local keys, items = {}, {}
            for i = 0, 99 do
              keys[i] = "item " .. i
              items[keys[i]] = { count = 0 }
            end
            function run()
              local total = 0
              for i = 0, 99999 do
                local item = items[keys[i * 7 % 100]]
                item.count = i
                total = total + item.count
              end
              return total
            end
            """,
            """
            import type std.string
            class Item {
              count: i32
            }
            class Dictionary {
              hashes: ref
              keys: ref
              values: ref
              mask: i32
            }
            array Numbers = u32
            array Strings = ref string
            array Items = ref Item
            global keys: ref
            global items: ref
            init setup
            fn setup() {
              strong d, a, s, item
              var i, n
              New d, Dictionary
              LoadK32 n, 256
              NewArray a, n, Numbers
              StFldRef a, d, Dictionary.hashes
              NewArray a, n, Strings
              StFldRef a, d, Dictionary.keys
              NewArray a, n, Items
              StFldRef a, d, Dictionary.values
              LoadK32 n, 255
              StFld32 n, d, Dictionary.mask
              StGlobRef d, items
              LoadK32 n, 100
              NewArray a, n, Strings
              StGlobRef a, keys
              LoadK32 i, 0
            next:
              Mov w0, i
              CallIntrinsic w0, string.from_i32
              RefMove s, w0
              LoadStr item, "item "
              Mov w0, item
              Mov w1, s
              CallIntrinsic w0, string.concat
              RefMove s, w0
              StElemRef s, a, i
              New item, Item
              Mov w0, d
              Mov w1, s
              Mov w2, item
              Call w0, insert
              AddK32 i, i, 1
              JmpLtS32 i, n, next
              Ret0
            }
            ; Returns the slot of a key, or where it would go.
            fn find(d: ref, key: ref, hash: u32) -> (i32) {
              strong hashes, keys
              var i, h, mask, k
              LdFldRef hashes, d, Dictionary.hashes
              LdFldRef keys, d, Dictionary.keys
              LdFld32 mask, d, Dictionary.mask
              Mov i, hash
            probe:
              And32 i, i, mask
              LdElemRefB k, keys, i
              JmpIfNull k, found
              LdElem32 h, hashes, i
              JmpNe32 h, hash, other
              RefEq h, k, key
              JmpIf h, found
              Mov w0, k
              Mov w1, key
              CallIntrinsic w0, string.equals
              JmpIf w0, found
            other:
              AddK32 i, i, 1
              Jmp probe
            found:
              Ret1 i
            }
            fn insert(d: ref, key: ref, item: ref) {
              strong a
              var i, hash
              window 3
              Mov w0, key
              CallIntrinsic w0, string.hash
              Mov hash, w0
              Mov w0, d
              Mov w1, key
              Mov w2, hash
              Call w0, find
              Mov i, w0
              LdFldRef a, d, Dictionary.hashes
              StElem32 hash, a, i
              LdFldRef a, d, Dictionary.keys
              StElemRef key, a, i
              LdFldRef a, d, Dictionary.values
              StElemRef item, a, i
              Ret0
            }
            fn get(d: ref, key: ref) -> (ref) {
              strong a, item
              window 3
              Mov w0, key
              CallIntrinsic w0, string.hash
              Mov w2, w0
              Mov w0, d
              Mov w1, key
              Call w0, find
              LdFldRef a, d, Dictionary.values
              LdElemRef item, a, w0
              RefTake w0, item
              Ret1 w0
            }
            public fn run() -> (i64) {
              strong d, names, item
              var i, n, k, total
              LdGlobRef d, items
              LdGlobRef names, keys
              LoadK32 i, 0
              LoadK32 n, 100000
              LoadK64 total, 0
            loop:
              LoadK32 w0, 100
              MulK32 k, i, 7
              RemS32 k, k, w0
              LdElemRefB w1, names, k
              Mov w0, d
              Call w0, get
              RefMove item, w0
              StFld32 i, item, Item.count
              LdFld32 w0, item, Item.count
              ExtS32To64 w0, w0
              Add64 total, total, w0
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
              Ret1 total
            }
            """)
        {
            // The map of the runtime, against the hash table in bytecode above.
            Source = """
                class Item { var count: int = 0 }
                var keys: List<string> = makeKeys()
                var items: Map<string, Item> = makeItems()
                fn makeKeys() -> List<string> {
                  let l = List<string>()
                  for i in 0..100 { l.add($"item {i}") }
                  return l
                }
                fn makeItems() -> Map<string, Item> {
                  let m = Map<string, Item>()
                  for k in keys { m[k] = Item() }
                  return m
                }
                public fn run() -> i64 {
                  var total: i64 = 0
                  for i in 0..100_000 {
                    let item = items[keys[i * 7 % 100]]
                    item.count = i
                    total += item.count
                  }
                  return total
                }
                """,
        },

        new("sieve", Sieve,
            """
            function run()
              local composite, count = {}, 0
              for i = 0, 99999 do composite[i] = false end
              for i = 2, 99999 do
                if not composite[i] then
                  count = count + 1
                  for j = i + i, 99999, i do composite[j] = true end
                end
              end
              return count
            end
            """,
            """
            array Flags = bool
            public fn run() -> (i64) {
              strong composite
              var n, i, j, t, count, yes
              LoadK32 n, 100000
              NewArray composite, n, Flags
              LoadK32 count, 0
              LoadK32 yes, 1
              LoadK32 i, 2
            next:
              LdElem8U t, composite, i
              JmpIf t, skip
              AddK32 count, count, 1
              Add32 j, i, i
              JmpLeS32 n, j, skip
            mark:
              StElem8 yes, composite, j
              Add32 j, j, i
              JmpLtS32 j, n, mark
            skip:
              AddK32 i, i, 1
              JmpLtS32 i, n, next
              Ret1 count
            }
            """)
        {
            Source = """
                public fn run() -> i64 {
                  let composite = Array<bool>(100000)
                  var count = 0
                  for i in 2..composite.length {
                    if !composite[i] {
                      count += 1
                      var j = i + i
                      while j < composite.length {
                        composite[j] = true
                        j += i
                      }
                    }
                  }
                  return count
                }
                """,
        },

        // A list that grows from empty, is walked, changed in place and emptied from the end.
        new("lists", Lists,
            """
            function run()
              local l = {}
              for i = 0, 99999 do l[#l + 1] = i * 7 % 1000 end
              local total = 0
              for _, x in ipairs(l) do total = total + x end
              for i = 1, #l do l[i] = l[i] + 1 end
              while #l > 0 do
                total = total + l[#l]
                l[#l] = nil
              end
              return total
            end
            """,
            """
            class List {
              items: ref
              count: i32
            }
            array Ints = i32
            public fn run() -> (i64) {
              strong l, a
              var i, n, c, v, t, b, total, wide
              New l, List
              LoadK32 n, 0
              NewArray a, n, Ints
              StFldRef a, l, List.items
              LoadK32 n, 100000
              LoadK32 i, 0
            fill:
              MulK32 v, i, 7
              LoadK32 t, 1000
              RemS32 v, v, t
              LdFld32 c, l, List.count
              LdFldRefB b, l, List.items
              ArrayLen t, b
              JmpNe32 c, t, room
              Mov w0, l
              AddK32 w1, c, 1
              CallIntrinsic w0, list.grow
              LdFldRefB b, l, List.items
            room:
              StElem32 v, b, c
              AddK32 c, c, 1
              StFld32 c, l, List.count
              AddK32 i, i, 1
              JmpLtS32 i, n, fill
              LoadKS64 total, 0
              LdFld32 n, l, List.count
              LdFldRefB b, l, List.items
              LoadK32 i, 0
            walk:
              LdElem32 v, b, i
              ExtS32To64 wide, v
              Add64 total, total, wide
              AddK32 i, i, 1
              JmpLtS32 i, n, walk
              LoadK32 i, 0
            bump:
              LdElem32 v, b, i
              AddK32 v, v, 1
              StElem32 v, b, i
              AddK32 i, i, 1
              JmpLtS32 i, n, bump
            pop:
              LdFld32 c, l, List.count
              JmpEqK32 c, 0, done
              LdFldRefB b, l, List.items
              AddK32 c, c, -1
              LdElem32 v, b, c
              ExtS32To64 wide, v
              Add64 total, total, wide
              Mov w0, l
              Mov w1, c
              CallIntrinsic w0, list.truncate
              Jmp pop
            done:
              Ret1 total
            }
            """)
        {
            Source = """
                public fn run() -> i64 {
                  let l = List<int>()
                  for i in 0..100_000 { l.add(i * 7 % 1000) }
                  var total: i64 = 0
                  for x in l { total += x }
                  for i in 0..l.length { l[i] += 1 }
                  while !l.isEmpty { total += l.pop() ?? 0 }
                  return total
                }
                """,
        },

        // A map that counts, is walked in order and loses half its keys, and a set that sees repeated numbers.
        new("maps", Maps,
            """
            function run()
              local counts = {}
              for i = 0, 99999 do
                local k = i * 7 % 1000
                counts[k] = (counts[k] or 0) + 1
              end
              local total = 0
              for k, v in pairs(counts) do total = total + k * v end
              for i = 0, 999 do
                if i % 2 == 0 then counts[i] = nil end
              end
              for _ in pairs(counts) do total = total + 1 end
              local seen = {}
              for i = 0, 99999 do
                local x = i * 13 % 4096
                if not seen[x] then
                  seen[x] = true
                  total = total + 1
                end
              end
              return total
            end
            """,
            """
            class Map {
              entries: ref
              buckets: ref
              count: i32
              used: i32
              version: i32
            }
            struct Entry {
              next: i32
              hash: i32
              key: i32
              value: i32
            }
            array Entries = Entry
            class Set {
              entries: ref
              buckets: ref
              count: i32
              used: i32
              version: i32
            }
            struct Seen {
              next: i32
              hash: i32
              key: i32
            }
            array Seens = Seen
            public fn run() -> (i64) {
              strong m, a, s
              var i, n, k, v, t, e, b, used, total, wide
              New m, Map
              LoadK32 n, 0
              NewArray a, n, Entries
              StFldRef a, m, Map.entries
              LoadK32 n, 100000
              LoadK32 i, 0
            count:
              MulK32 k, i, 7
              LoadK32 t, 1000
              RemS32 k, k, t
              Mov w0, m
              Mov w1, k
              CallIntrinsic w0, map.find
              LoadK32 v, 0
              JmpEqK32 w0, -1, absent
              LdFldRefB b, m, Map.entries
              ElemPtr e, b, w0, 16
              LdInd32 v, e, Entry.value
            absent:
              AddK32 v, v, 1
              Mov w0, m
              Mov w1, k
              CallIntrinsic w0, map.insert
              LdFldRefB b, m, Map.entries
              ElemPtr e, b, w0, 16
              StInd32 v, e, Entry.value
              AddK32 i, i, 1
              JmpLtS32 i, n, count
              LoadKS64 total, 0
              LdFldRefB b, m, Map.entries
              LdFld32 used, m, Map.used
              LoadK32 i, 0
            walk:
              ElemPtr e, b, i, 16
              LdInd32 t, e, Entry.next
              JmpEqK32 t, -1, skip
              LdInd32 k, e, Entry.key
              LdInd32 v, e, Entry.value
              Mul32 t, k, v
              ExtS32To64 wide, t
              Add64 total, total, wide
            skip:
              AddK32 i, i, 1
              JmpLtS32 i, used, walk
              LoadK32 i, 0
              LoadK32 n, 1000
            drop:
              LoadK32 t, 2
              RemS32 t, i, t
              JmpNeK32 t, 0, kept
              Mov w0, m
              Mov w1, i
              CallIntrinsic w0, map.remove
            kept:
              AddK32 i, i, 1
              JmpLtS32 i, n, drop
              LdFld32 t, m, Map.count
              ExtS32To64 wide, t
              Add64 total, total, wide
              New s, Set
              LoadK32 n, 0
              NewArray a, n, Seens
              StFldRef a, s, Set.entries
              LoadK32 n, 100000
              LoadK32 i, 0
            see:
              MulK32 k, i, 13
              LoadK32 t, 4096
              RemS32 k, k, t
              Mov w0, s
              Mov w1, k
              CallIntrinsic w0, map.add
              AddK32 i, i, 1
              JmpLtS32 i, n, see
              LdFld32 t, s, Set.count
              ExtS32To64 wide, t
              Add64 total, total, wide
              Ret1 total
            }
            """)
        {
            Source = """
                public fn run() -> i64 {
                  let counts = Map<int, int>()
                  for i in 0..100_000 {
                    let k = i * 7 % 1000
                    counts[k] = (counts.get(k) ?? 0) + 1
                  }
                  var total: i64 = 0
                  for (k, v) in counts { total += k * v }
                  for i in 0..1000 {
                    if i % 2 == 0 { counts.remove(i) }
                  }
                  total += counts.length
                  let seen = Set<int>()
                  for i in 0..100_000 { seen.add(i * 13 % 4096) }
                  return total + seen.length
                }
                """,
        },

        // Windows of an array summed through spans, and half of it changed in place with for ref.
        new("spans", Spans,
            """
            local function sum(a, first, last)
              local t = 0
              for i = first + 1, last do t = t + a[i] end
              return t
            end
            function run()
              local a = {}
              for i = 0, 9999 do a[i + 1] = i * 7 % 1000 end
              local total = 0
              for w = 0, 99 do total = total + sum(a, w * 50, w * 50 + 5000) end
              for i = 1, 5000 do a[i] = a[i] + 1 end
              return total + sum(a, 0, #a)
            end
            """,
            """
            array Ints = i32
            fn sum(p: ptr, n: i32) -> (i64) {
              var i, x, wide, total
              LoadKS64 total, 0
              LoadK32 i, 0
              JmpLeS32 n, i, done
            loop:
              ViewPtr x, p, i, 4
              LdInd32 x, x, 0
              ExtS32To64 wide, x
              Add64 total, total, wide
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
            done:
              Ret1 total
            }
            public fn run() -> (i64) {
              strong a
              var n, i, v, t, view, length, from, to, w, x, total
              window 2
              LoadK32 n, 10000
              NewArray a, n, Ints
              LoadK32 i, 0
            fill:
              MulK32 v, i, 7
              LoadK32 t, 1000
              RemS32 v, v, t
              StElem32 v, a, i
              AddK32 i, i, 1
              JmpLtS32 i, n, fill
              ArrayView view, a
              LoadKS64 total, 0
              LoadK32 w, 0
              LoadK32 t, 100
            windows:
              MulK32 from, w, 50
              AddK32 to, from, 5000
              ViewSlice w0, view, from, 4
              Call w0, sum
              Add64 total, total, w0
              AddK32 w, w, 1
              JmpLtS32 w, t, windows
              LoadK32 i, 0
              LoadK32 n, 5000
            bump:
              ViewPtr x, view, i, 4
              LdInd32 v, x, 0
              AddK32 v, v, 1
              StInd32 v, x, 0
              AddK32 i, i, 1
              JmpLtS32 i, n, bump
              ArrayView w0, a
              Call w0, sum
              Add64 total, total, w0
              Ret1 total
            }
            """)
        {
            Source = """
                fn sum(xs: Span<int>) -> i64 {
                  var t: i64 = 0
                  for x in xs { t += x }
                  return t
                }
                public fn run() -> i64 {
                  let a = Array<int>(10_000)
                  for i in 0..a.length { a[i] = i * 7 % 1000 }
                  var total: i64 = 0
                  for w in 0..100 { total += sum(a[w * 50..w * 50 + 5000]) }
                  for ref x in a[..5000] { x += 1 }
                  return total + sum(a)
                }
                """,
        },

        // An inventory of eight counters in a struct, changed by variable index, and sums of params.
        new("fixed", FixedArrays,
            """
            local function sum(...)
              local xs = {...}
              local t = 0
              for i = 1, #xs do t = t + xs[i] end
              return t
            end
            local function add(inv, slot, n)
              inv[slot + 1] = inv[slot + 1] + n
            end
            local function total(inv)
              local t = 0
              for i = 1, #inv do t = t + inv[i] end
              return t
            end
            function run()
              local inv = { 0, 0, 0, 0, 0, 0, 0, 0 }
              local t = 0
              for i = 0, 99999 do
                add(inv, i % 8, i % 5)
                t = t + sum(i, i % 3, 7)
              end
              return t + total(inv)
            end
            """,
            """
            struct Inv {
              c0: i32
              c1: i32
              c2: i32
              c3: i32
              c4: i32
              c5: i32
              c6: i32
              c7: i32
            }
            struct Args {
              a: i32
              b: i32
              c: i32
            }
            fn add(c0: i32, c1: i32, c2: i32, c3: i32, c4: i32, c5: i32, c6: i32, c7: i32, slot: i32, n: i32) -> (i32, i32, i32, i32, i32, i32, i32, i32) {
              var view, length, x, v
              memory m: Inv
              FramePtr view, m
              StInd32 c0, view, Inv.c0
              StInd32 c1, view, Inv.c1
              StInd32 c2, view, Inv.c2
              StInd32 c3, view, Inv.c3
              StInd32 c4, view, Inv.c4
              StInd32 c5, view, Inv.c5
              StInd32 c6, view, Inv.c6
              StInd32 c7, view, Inv.c7
              LoadK32 length, 8
              ViewPtr x, view, slot, 4
              LdInd32 v, x, 0
              Add32 v, v, n
              StInd32 v, x, 0
              LdInd32 c0, view, Inv.c0
              LdInd32 c1, view, Inv.c1
              LdInd32 c2, view, Inv.c2
              LdInd32 c3, view, Inv.c3
              LdInd32 c4, view, Inv.c4
              LdInd32 c5, view, Inv.c5
              LdInd32 c6, view, Inv.c6
              LdInd32 c7, view, Inv.c7
              Ret c0, 8
            }
            fn total(c0: i32, c1: i32, c2: i32, c3: i32, c4: i32, c5: i32, c6: i32, c7: i32) -> (i64) {
              var view, length, i, x, wide, t
              memory m: Inv
              FramePtr view, m
              StInd32 c0, view, Inv.c0
              StInd32 c1, view, Inv.c1
              StInd32 c2, view, Inv.c2
              StInd32 c3, view, Inv.c3
              StInd32 c4, view, Inv.c4
              StInd32 c5, view, Inv.c5
              StInd32 c6, view, Inv.c6
              StInd32 c7, view, Inv.c7
              LoadK32 length, 8
              LoadKS64 t, 0
              LoadK32 i, 0
            loop:
              ViewPtr x, view, i, 4
              LdInd32 x, x, 0
              ExtS32To64 wide, x
              Add64 t, t, wide
              AddK32 i, i, 1
              JmpLtS32 i, length, loop
              Ret1 t
            }
            fn sum(p: ptr, n: i32) -> (i64) {
              var i, x, wide, total
              LoadKS64 total, 0
              LoadK32 i, 0
              JmpLeS32 n, i, done
            loop:
              ViewPtr x, p, i, 4
              LdInd32 x, x, 0
              ExtS32To64 wide, x
              Add64 total, total, wide
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
            done:
              Ret1 total
            }
            public fn run() -> (i64) {
              var c0, c1, c2, c3, c4, c5, c6, c7, i, k, t, p, total, last
              window 10
              memory args: Args
              LoadK32 c0, 0
              LoadK32 c1, 0
              LoadK32 c2, 0
              LoadK32 c3, 0
              LoadK32 c4, 0
              LoadK32 c5, 0
              LoadK32 c6, 0
              LoadK32 c7, 0
              LoadKS64 total, 0
              LoadK32 i, 0
              LoadK32 last, 100000
              FramePtr p, args
            again:
              Mov w0, c0
              Mov w1, c1
              Mov w2, c2
              Mov w3, c3
              Mov w4, c4
              Mov w5, c5
              Mov w6, c6
              Mov w7, c7
              LoadK32 k, 8
              RemS32 w8, i, k
              LoadK32 k, 5
              RemS32 w9, i, k
              Call w0, add
              Mov c0, w0
              Mov c1, w1
              Mov c2, w2
              Mov c3, w3
              Mov c4, w4
              Mov c5, w5
              Mov c6, w6
              Mov c7, w7
              StInd32 i, p, Args.a
              LoadK32 k, 3
              RemS32 t, i, k
              StInd32 t, p, Args.b
              LoadK32 t, 7
              StInd32 t, p, Args.c
              Mov w0, p
              LoadK32 w1, 3
              Call w0, sum
              Add64 total, total, w0
              AddK32 i, i, 1
              JmpLtS32 i, last, again
              Mov w0, c0
              Mov w1, c1
              Mov w2, c2
              Mov w3, c3
              Mov w4, c4
              Mov w5, c5
              Mov w6, c6
              Mov w7, c7
              Call w0, total
              Add64 total, total, w0
              Ret1 total
            }
            """)
        {
            Source = """
                struct Inventory {
                  var counts: int[8]
                  fn add(slot: int, n: int) { counts[slot] += n }
                  readonly fn total() -> i64 {
                    var t: i64 = 0
                    for c in counts { t += c }
                    return t
                  }
                }
                fn sum(params xs: Span<int>) -> i64 {
                  var t: i64 = 0
                  for x in xs { t += x }
                  return t
                }
                public fn run() -> i64 {
                  var inv = Inventory()
                  var total: i64 = 0
                  for i in 0..100_000 {
                    inv.add(i % 8, i % 5)
                    total += sum(i, i % 3, 7)
                  }
                  return total + inv.total()
                }
                """,
        },

        // A reader over an array: a stack struct with a span and a position, advanced by a method that changes it.
        new("stackstructs", StackStructs,
            """
            local function more(r) return r.pos < #r.data end
            local function next(r)
              local x = r.data[r.pos + 1]
              r.pos = r.pos + 1
              return x
            end
            function run()
              local a = {}
              for i = 0, 99999 do a[i + 1] = i * 7 % 1000 end
              local r = { data = a, pos = 0 }
              local total = 0
              while more(r) do total = total + next(r) * next(r) end
              return total
            end
            """,
            """
            array Ints = i32
            fn more(p: ptr, n: i32, pos: i32) -> (bool) {
              var r
              LtS32 r, pos, n
              Ret1 r
            }
            fn next(p: ptr, n: i32, pos: i32) -> (i32, i32) {
              var x, v, q
              ViewPtr x, p, pos, 4
              LdInd32 v, x, 0
              AddK32 q, pos, 1
              Ret v, 2
            }
            public fn run() -> (i64) {
              strong a
              var n, i, v, t, view, length, pos, x, y, wide, total
              LoadK32 n, 100000
              NewArray a, n, Ints
              LoadK32 i, 0
            fill:
              MulK32 v, i, 7
              LoadK32 t, 1000
              RemS32 v, v, t
              StElem32 v, a, i
              AddK32 i, i, 1
              JmpLtS32 i, n, fill
              ArrayView view, a
              LoadK32 pos, 0
              LoadKS64 total, 0
              Jmp test
            loop:
              Mov w0, view
              Mov w1, length
              Mov w2, pos
              Call w0, next
              Mov x, w0
              Mov pos, w1
              Mov w0, view
              Mov w1, length
              Mov w2, pos
              Call w0, next
              Mov y, w0
              Mov pos, w1
              Mul32 x, x, y
              ExtS32To64 wide, x
              Add64 total, total, wide
            test:
              Mov w0, view
              Mov w1, length
              Mov w2, pos
              Call w0, more
              JmpIf w0, loop
              Ret1 total
            }
            """)
        {
            Source = """
                stack struct Reader {
                  let data: Span<int>
                  var pos: int
                  readonly fn more() -> bool => pos < data.length
                  fn next() -> int { let x = data[pos]; pos += 1; return x }
                }
                public fn run() -> i64 {
                  let a = Array<int>(100_000)
                  for i in 0..a.length { a[i] = i * 7 % 1000 }
                  var r = Reader(a, 0)
                  var total: i64 = 0
                  while r.more() { total += r.next() * r.next() }
                  return total
                }
                """,
        },

        new("trees", () => Count(Build(14)),
            """
            local function build(depth)
              if depth == 0 then return {} end
              return { left = build(depth - 1), right = build(depth - 1) }
            end
            local function count(node)
              if node.left == nil then return 1 end
              return count(node.left) + count(node.right) + 1
            end
            function run() return count(build(14)) end
            """,
            """
            class Node {
              left: ref
              right: ref
            }
            fn build(depth: i32) -> (ref) {
              strong node, child
              New node, Node
              JmpEqK32 depth, 0, done
              AddK32 depth, depth, -1
              Mov w0, depth
              Call w0, build
              RefMove child, w0
              StFldRef child, node, Node.left
              Mov w0, depth
              Call w0, build
              RefMove child, w0
              StFldRef child, node, Node.right
            done:
              RefTake w0, node
              Ret1 w0
            }
            fn count(node: ref) -> (i32) {
              var sum
              LdFldRefB w0, node, Node.left
              JmpIfNotNull w0, inner
              LoadK32 sum, 1
              Ret1 sum
            inner:
              Call w0, count
              AddK32 sum, w0, 1
              LdFldRefB w0, node, Node.right
              Call w0, count
              Add32 sum, sum, w0
              Ret1 sum
            }
            public fn run() -> (i64) {
              strong tree
              LoadK32 w0, 14
              Call w0, build
              RefMove tree, w0
              Mov w0, tree
              Call w0, count
              Ret1 w0
            }
            """)
        {
            Source = """
                class Node {
                  var left: Node? = null
                  var right: Node? = null
                }
                fn build(depth: int) -> Node {
                  let node = Node()
                  if depth > 0 {
                    node.left = build(depth - 1)
                    node.right = build(depth - 1)
                  }
                  return node
                }
                fn count(node: Node) -> int {
                  let left = node.left else { return 1 }
                  return count(left) + count(node.right!) + 1
                }
                public fn run() -> i64 => i64(count(build(14)))
                """,
        },
        .. Dispatch.All,
        // A state machine: a match on an enum, which the compiler turns into a Switch.
        new("states", States,
            """
            function run()
              local state, score = 0, 0
              for i = 0, 999999 do
                if state == 0 then
                  score = score + 1
                  state = 1
                elseif state == 1 then
                  score = score + 2
                  if i & 1 == 0 then state = 2 else state = 3 end
                elseif state == 2 then
                  score = score + 3
                  state = 3
                elseif state == 3 then
                  score = score + (i & 7)
                  state = 4
                else
                  score = score - 1
                  state = 0
                end
              end
              return score
            end
            """,
            """
            public fn run() -> (i64) {
              var state, score, i, n, t, u
              LoadK32 state, 0
              LoadK64 score, 0
              LoadK32 i, 0
              LoadK32 n, 1000000
            loop:
              Switch state, fall, idle, walk, running, jump, fall
            idle:
              AddK64 score, score, 1
              LoadK32 state, 1
              Jmp next
            walk:
              AddK64 score, score, 2
              AndK32 t, i, 1
              JmpNeK32 t, 0, odd
              LoadK32 state, 2
              Jmp next
            odd:
              LoadK32 state, 3
              Jmp next
            running:
              AddK64 score, score, 3
              LoadK32 state, 3
              Jmp next
            jump:
              AndK32 t, i, 7
              ExtS32To64 u, t
              Add64 score, score, u
              LoadK32 state, 4
              Jmp next
            fall:
              AddK64 score, score, -1
              LoadK32 state, 0
            next:
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
              Ret1 score
            }
            """)
        {
            Source = """
                enum State { Idle, Walk, Run, Jump, Fall }
                public fn run() -> i64 {
                  var state = State.Idle
                  var score: i64 = 0
                  for i in 0..1_000_000 {
                    match state {
                      case .Idle => { score += 1; state = .Walk }
                      case .Walk => { score += 2; state = (i & 1) == 0 ? State.Run : State.Jump }
                      case .Run => { score += 3; state = .Jump }
                      case .Jump => { score += i64(i & 7); state = .Fall }
                      case .Fall => { score -= 1; state = .Idle }
                    }
                  }
                  return score
                }
                """,
        },
        // Functions as values: an array of four, one called per iteration. A plain function allocates nothing.
        new("funcs", Funcs,
            """
            local function f0(s, i) return (s * 31 + i) % 1000003 end
            local function f1(s, i) return (s + i * 7) % 1000003 end
            local function f2(s, i) return (s * 17 + 5) % 1000003 end
            local function f3(s, i) return (s + i) % 1000003 end
            function run()
              local ops = { f0, f1, f2, f3 }
              local sum = 1
              for i = 0, 999999 do
                sum = ops[i % 4 + 1](sum, i)
              end
              return sum
            end
            """,
            """
            struct Func {
              f: fn
              env: ref
            }
            array Funcs = Func
            fn f0(s: i32, i: i32) -> (i32) {
              var t, k
              MulK32 t, s, 31
              Add32 t, t, i
              LoadK32 k, 1000003
              RemS32 t, t, k
              Ret1 t
            }
            fn f1(s: i32, i: i32) -> (i32) {
              var t, k
              MulK32 t, i, 7
              Add32 t, s, t
              LoadK32 k, 1000003
              RemS32 t, t, k
              Ret1 t
            }
            fn f2(s: i32, i: i32) -> (i32) {
              var t, k
              MulK32 t, s, 17
              AddK32 t, t, 5
              LoadK32 k, 1000003
              RemS32 t, t, k
              Ret1 t
            }
            fn f3(s: i32, i: i32) -> (i32) {
              var t, k
              Add32 t, s, i
              LoadK32 k, 1000003
              RemS32 t, t, k
              Ret1 t
            }
            public fn run() -> (i32) {
              strong ops
              var f, e, p, n, i, j, k, sum
              LoadK32 n, 4
              NewArray ops, n, Funcs
              LoadK32 i, 0
              ElemPtr p, ops, i, 16, 0
              LoadFunc f, f0
              StInd64 f, p, 0
              LoadK32 i, 1
              ElemPtr p, ops, i, 16, 0
              LoadFunc f, f1
              StInd64 f, p, 0
              LoadK32 i, 2
              ElemPtr p, ops, i, 16, 0
              LoadFunc f, f2
              StInd64 f, p, 0
              LoadK32 i, 3
              ElemPtr p, ops, i, 16, 0
              LoadFunc f, f3
              StInd64 f, p, 0
              LoadK32 sum, 1
              LoadK32 i, 0
              LoadK32 n, 1000000
            loop:
              LoadK32 k, 4
              RemS32 j, i, k
              ElemPtr p, ops, j, 16, 0
              LdInd64 f, p, 0
              LdIndRefB e, p, 8
              Mov w0, sum
              Mov w1, i
              CallFunc w0, f
              Mov sum, w0
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
              Ret1 sum
            }
            """)
        {
            Source = """
                fn f0(s: int, i: int) -> int => (s * 31 + i) % 1_000_003
                fn f1(s: int, i: int) -> int => (s + i * 7) % 1_000_003
                fn f2(s: int, i: int) -> int => (s * 17 + 5) % 1_000_003
                fn f3(s: int, i: int) -> int => (s + i) % 1_000_003
                public fn run() -> int {
                  let ops: (fn(int, int) -> int)[] = [f0, f1, f2, f3]
                  var sum = 1
                  for i in 0..1_000_000 { sum = ops[i % 4](sum, i) }
                  return sum
                }
                """,
        },
        // Closures: three that keep a number and one that changes a shared var, called from an array. The values
        // are made once; each call reads what it captured from its environment.
        new("closures", Closures,
            """
            local function adder(k) return function(x) return (x + k) % 1000003 end end
            function run()
              local calls = 0
              local ops = { adder(3), adder(7), function(x) calls = calls + 1; return (x * 3) % 1000003 end, adder(11) }
              local sum = 1
              for i = 0, 999999 do
                sum = ops[i % 4 + 1](sum + i)
              end
              return sum + calls
            end
            """,
            """
            struct Func {
              f: fn
              env: ref
            }
            array Funcs = Func
            class Adder {
              k: i32
            }
            class Box {
              value: i32
            }
            fn add(x: i32) -> (i32) {
              var e, t, k
              LdEnv e
              LdFld32 k, e, Adder.k
              Add32 t, x, k
              LoadK32 k, 1000003
              RemS32 t, t, k
              Ret1 t
            }
            fn count(x: i32) -> (i32) {
              var e, t, k
              LdEnv e
              LdFld32 t, e, Box.value
              AddK32 t, t, 1
              StFld32 t, e, Box.value
              MulK32 t, x, 3
              LoadK32 k, 1000003
              RemS32 t, t, k
              Ret1 t
            }
            fn adder(k: i32) -> (fn, ref) {
              strong e
              New e, Adder
              StFld32 k, e, Adder.k
              LoadFunc w0, add
              RefTake w1, e
              Ret w0, 2
            }
            public fn run() -> (i32) {
              strong ops, box, e
              var f, fe, p, n, i, j, k, sum
              New box, Box
              LoadK32 n, 4
              NewArray ops, n, Funcs
              LoadK32 i, 0
              ElemPtr p, ops, i, 16, 0
              LoadK32 w0, 3
              Call w0, adder
              StInd64 w0, p, 0
              RefMove e, w1
              StIndRef e, p, 8
              LoadK32 i, 1
              ElemPtr p, ops, i, 16, 0
              LoadK32 w0, 7
              Call w0, adder
              StInd64 w0, p, 0
              RefMove e, w1
              StIndRef e, p, 8
              LoadK32 i, 2
              ElemPtr p, ops, i, 16, 0
              LoadFunc f, count
              StInd64 f, p, 0
              StIndRef box, p, 8
              LoadK32 i, 3
              ElemPtr p, ops, i, 16, 0
              LoadK32 w0, 11
              Call w0, adder
              StInd64 w0, p, 0
              RefMove e, w1
              StIndRef e, p, 8
              LoadK32 sum, 1
              LoadK32 i, 0
              LoadK32 n, 1000000
            loop:
              LoadK32 k, 4
              RemS32 j, i, k
              ElemPtr p, ops, j, 16, 0
              LdInd64 f, p, 0
              LdIndRefB fe, p, 8
              Add32 w0, sum, i
              CallFunc w0, f
              Mov sum, w0
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
              LdFld32 k, box, Box.value
              Add32 sum, sum, k
              Ret1 sum
            }
            """)
        {
            Source = """
                fn adder(k: int) -> fn(int) -> int => x => (x + k) % 1_000_003
                public fn run() -> int {
                  var calls = 0
                  let ops: (fn(int) -> int)[] = [adder(3), adder(7), x => { calls += 1; return (x * 3) % 1_000_003 }, adder(11)]
                  var sum = 1
                  for i in 0..1_000_000 { sum = ops[i % 4](sum + i) }
                  return sum + calls
                }
                """,
        },
        // Subscribers: four that change a shared var, raised 250,000 times by the class that declares
        // the event. Each raise reads the array of subscribers and calls each one through its value.
        new("subscribers", Subscribers,
            """
            local function newTicker() return { subs = {} } end
            local function tick(t, n)
              local subs = t.subs
              for k = 1, #subs do subs[k](n) end
            end
            function run()
              local t = newTicker()
              local sum = 1
              local subs = t.subs
              subs[#subs + 1] = function(n) sum = (sum * 31 + n) % 1000003 end
              subs[#subs + 1] = function(n) sum = (sum + n * 7) % 1000003 end
              subs[#subs + 1] = function(n) sum = (sum * 17 + 5) % 1000003 end
              subs[#subs + 1] = function(n) sum = (sum + n) % 1000003 end
              for i = 0, 249999 do tick(t, i) end
              return sum
            end
            """,
            """
            struct Func {
              f: fn
              env: ref
            }
            array Funcs = Func
            class Box {
              value: i32
            }
            class Ticker {
              subs: ref
            }
            fn s0(n: i32) -> () {
              var e, t, k
              LdEnv e
              LdFld32 t, e, Box.value
              MulK32 t, t, 31
              Add32 t, t, n
              LoadK32 k, 1000003
              RemS32 t, t, k
              StFld32 t, e, Box.value
              Ret0
            }
            fn s1(n: i32) -> () {
              var e, t, k
              LdEnv e
              LdFld32 t, e, Box.value
              MulK32 k, n, 7
              Add32 t, t, k
              LoadK32 k, 1000003
              RemS32 t, t, k
              StFld32 t, e, Box.value
              Ret0
            }
            fn s2(n: i32) -> () {
              var e, t, k
              LdEnv e
              LdFld32 t, e, Box.value
              MulK32 t, t, 17
              AddK32 t, t, 5
              LoadK32 k, 1000003
              RemS32 t, t, k
              StFld32 t, e, Box.value
              Ret0
            }
            fn s3(n: i32) -> () {
              var e, t, k
              LdEnv e
              LdFld32 t, e, Box.value
              Add32 t, t, n
              LoadK32 k, 1000003
              RemS32 t, t, k
              StFld32 t, e, Box.value
              Ret0
            }
            fn tick(t: ref, n: i32) -> () {
              strong a
              var f, fe, p, i, len
              LdFldRef a, t, Ticker.subs
              JmpIfNull a, done
              ArrayLen len, a
              LoadK32 i, 0
              JmpLeS32 len, i, done
            loop:
              ElemPtr p, a, i, 16, 0
              LdInd64 f, p, 0
              LdIndRefB fe, p, 8
              Mov w0, n
              CallFunc w0, f
              AddK32 i, i, 1
              JmpLtS32 i, len, loop
            done:
              Ret0
            }
            public fn run() -> (i32) {
              strong t, box, subs
              var f, p, i, n
              New t, Ticker
              New box, Box
              LoadK32 i, 1
              StFld32 i, box, Box.value
              LoadK32 n, 4
              NewArray subs, n, Funcs
              LoadK32 i, 0
              ElemPtr p, subs, i, 16, 0
              LoadFunc f, s0
              StInd64 f, p, 0
              StIndRef box, p, 8
              LoadK32 i, 1
              ElemPtr p, subs, i, 16, 0
              LoadFunc f, s1
              StInd64 f, p, 0
              StIndRef box, p, 8
              LoadK32 i, 2
              ElemPtr p, subs, i, 16, 0
              LoadFunc f, s2
              StInd64 f, p, 0
              StIndRef box, p, 8
              LoadK32 i, 3
              ElemPtr p, subs, i, 16, 0
              LoadFunc f, s3
              StInd64 f, p, 0
              StIndRef box, p, 8
              StFldRef subs, t, Ticker.subs
              LoadK32 i, 0
              LoadK32 n, 250000
            loop:
              Mov w0, t
              Mov w1, i
              Call w0, tick
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
              LdFld32 i, box, Box.value
              Ret1 i
            }
            """)
        {
            Source = """
                class Ticker {
                  public event ticked(n: int)
                  fn tick(n: int) { ticked(n) }
                }
                public fn run() -> int {
                  let t = Ticker()
                  var sum = 1
                  t.ticked += n => { sum = (sum * 31 + n) % 1_000_003 }
                  t.ticked += n => { sum = (sum + n * 7) % 1_000_003 }
                  t.ticked += n => { sum = (sum * 17 + 5) % 1_000_003 }
                  t.ticked += n => { sum = (sum + n) % 1_000_003 }
                  for i in 0..250_000 { t.tick(i) }
                  return sum
                }
                """,
        },

        // A call inside a try 100,000 times, which throws a class of the script once in a hundred: the cost of the
        // protected code, which should be none, and of a throw caught one frame up, with its trace.
        new("exceptions", Exceptions,
            """
            local function check(i)
              if i % 100 == 0 then error({ code = i }) end
              return i
            end
            function run()
              local sum = 0
              for i = 0, 99999 do
                local ok, r = pcall(check, i)
                if ok then sum = (sum + r) % 1000003 else sum = (sum + r.code) % 1000003 end
              end
              return sum
            end
            """,
            """
            import type std.Exception
            class GameError : Exception {
              code: i32
            }
            fn check(i: i32) -> (i32) {
              strong e, text
              var k, r
              LoadK32 k, 100
              RemS32 r, i, k
              JmpNeK32 r, 0, ok
              New e, GameError
              StFld32 i, e, GameError.code
              LoadStr text, "bad"
              StFldRef text, e, Exception.message
              Throw e
            ok:
              Ret1 i
            }
            public fn run() -> (i32) {
              strong e
              var sum, i, n, k, c
              LoadK32 sum, 0
              LoadK32 i, 0
              LoadK32 n, 100000
              LoadK32 k, 1000003
            loop:
              Mov w0, i
            start:
              Call w0, check
            end:
              Add32 sum, sum, w0
              RemS32 sum, sum, k
            next:
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
              Ret1 sum
            handler:
              LdFld32 c, e, GameError.code
              Add32 sum, sum, c
              RemS32 sum, sum, k
              Jmp next
              try start..end catch GameError -> handler, e
            }
            """)
        {
            Source = """
                class GameError: Exception {
                  var code: int
                  constructor(code: int): super("bad") { this.code = code }
                }
                fn check(i: int) -> int {
                  if i % 100 == 0 { throw GameError(i) }
                  return i
                }
                public fn run() -> int {
                  var sum = 0
                  for i in 0..100_000 {
                    try { sum = (sum + check(i)) % 1_000_003 } catch e: GameError { sum = (sum + e.code) % 1_000_003 }
                  }
                  return sum
                }
                """,
        },

        // Integer arithmetic of a loop a million times inside checked: products, sums, a conversion to u8 and a sum of
        // 64 bits. Lua compares the results with the limits, as its integers have 64 bits.
        new("checked", CheckedMath,
            """
            function run()
              local gold, score = 0, 0
              for i = 0, 999999 do
                local hit = i % 200
                if hit > 255 or hit < 0 then error("overflow") end
                gold = gold * 3
                if gold > 2147483647 or gold < -2147483648 then error("overflow") end
                gold = gold + hit
                if gold > 2147483647 or gold < -2147483648 then error("overflow") end
                gold = gold % 1000003
                score = score + gold
                if score > 9007199254740991 then error("overflow") end
              end
              return score % 1000003
            end
            """,
            """
            public fn run() -> (i32) {
              var gold, score, i, n, k, hits, three, t
              LoadK32 gold, 0
              LoadK32 score, 0
              LoadK32 i, 0
              LoadK32 n, 1000000
              LoadK32 k, 1000003
              LoadK32 hits, 200
              LoadK32 three, 3
            loop:
              RemS32 t, i, hits
              Chk8U t, t
              MulChkS32 gold, gold, three
              AddChkS32 gold, gold, t
              RemS32 gold, gold, k
              ExtS32To64 t, gold
              AddChkS64 score, score, t
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
              RemS64 score, score, k
              Chk64ToS32 score, score
              Ret1 score
            }
            """)
        {
            Source = """
                public fn run() -> int {
                  var gold = 0
                  var score: i64 = 0
                  checked {
                    for i in 0..1_000_000 {
                      let hit = u8(i % 200)
                      gold = (gold * 3 + hit) % 1_000_003
                      score += gold
                    }
                    return int(score % 1_000_003)
                  }
                }
                """,
        },

        // A function 100,000 times that takes a resource with using and changes a field with defer: the cost of
        // cleanup that runs on every way out, also for an exception, when nothing is thrown.
        new("cleanup", Cleanup,
            """
            local Pool = {}
            Pool.__close = function(p) p.open = p.open - 1 end
            local Finish = {}
            Finish.__close = function(f) local p = f.p; p.total = (p.total * 3 + 1) % 1000003 end
            local function take(p, i)
              p.open = p.open + 1
              p.total = (p.total + i) % 1000003
              return p
            end
            local function step(p, fin, i)
              local lease <close> = take(p, i)
              local done <close> = fin
              return lease.open
            end
            function run()
              local p = setmetatable({ open = 0, total = 0 }, Pool)
              local fin = setmetatable({ p = p }, Finish)
              local sum = 0
              for i = 0, 99999 do sum = (sum + step(p, fin, i)) % 1000003 end
              return (sum + p.total + p.open) % 1000003
            end
            """,
            """
            class Pool {
              open: i32
              total: i32
            }
            fn take(p: ref, i: i32) -> (ref) {
              strong r
              var t, k
              LdFld32 t, p, Pool.open
              AddK32 t, t, 1
              StFld32 t, p, Pool.open
              LdFld32 t, p, Pool.total
              Add32 t, t, i
              LoadK32 k, 1000003
              RemS32 t, t, k
              StFld32 t, p, Pool.total
              RefCopy r, p
              RefTake w0, r
              Ret1 w0
            }
            fn close(p: ref) -> () {
              var t
              LdFld32 t, p, Pool.open
              AddK32 t, t, -1
              StFld32 t, p, Pool.open
              Ret0
            }
            fn finish(p: ref) -> () {
              var t, k
              LdFld32 t, p, Pool.total
              MulK32 t, t, 3
              AddK32 t, t, 1
              LoadK32 k, 1000003
              RemS32 t, t, k
              StFld32 t, p, Pool.total
              Ret0
            }
            fn step(p: ref, i: i32) -> (i32) {
              strong lease, e
              var n
              Mov w0, p
              Mov w1, i
              Call w0, take
              RefMove lease, w0
            start:
              LdFld32 n, lease, Pool.open
            end:
              Mov w0, p
              Call w0, finish
              Mov w0, lease
              Call w0, close
              Ret1 n
            handler:
              Mov w0, p
              Call w0, finish
              Mov w0, lease
              Call w0, close
              Rethrow e
              try start..end catch any -> handler, e
            }
            public fn run() -> (i32) {
              strong p
              var sum, i, n, k, t
              New p, Pool
              LoadK32 sum, 0
              LoadK32 i, 0
              LoadK32 n, 100000
              LoadK32 k, 1000003
            loop:
              Mov w0, p
              Mov w1, i
              Call w0, step
              Add32 sum, sum, w0
              RemS32 sum, sum, k
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
              LdFld32 t, p, Pool.total
              Add32 sum, sum, t
              LdFld32 t, p, Pool.open
              Add32 sum, sum, t
              RemS32 sum, sum, k
              Ret1 sum
            }
            """)
        {
            Source = """
                class Pool: Closeable {
                  var open: int = 0
                  var total: int = 0
                  fn take(i: int) -> Pool { open += 1; total = (total + i) % 1_000_003; return this }
                  fn close() { open -= 1 }
                }
                fn step(p: Pool, i: int) -> int {
                  using lease = p.take(i)
                  defer { p.total = (p.total * 3 + 1) % 1_000_003 }
                  return lease.open
                }
                public fn run() -> int {
                  let p = Pool()
                  var sum = 0
                  for i in 0..100_000 { sum = (sum + step(p, i)) % 1_000_003 }
                  return (sum + p.total + p.open) % 1_000_003
                }
                """,
        },

        // A thousand generators of a hundred values, gone through with for: what it costs to stop and go on, and to
        // make a coroutine and end it.
        new("generators", Generators,
            """
            local yield, create, resume = coroutine.yield, coroutine.create, coroutine.resume
            local function count(n, step)
              local x = step
              for i = 0, n - 1 do
                x = (x * 31 + i) % 65536
                yield(x)
              end
            end
            function run()
              local sum = 0
              for g = 0, 999 do
                local c = create(count)
                local _, x = resume(c, 100, g)
                while x do
                  sum = (sum + x) % 16777216
                  _, x = resume(c)
                end
              end
              return sum
            end
            """,
            """
            co fn count(n: i32, step: i32) -> () {
              var x, i, k
              window 1
              Mov x, step
              LoadK32 i, 0
              LoadK32 k, 65535
            loop:
              MulK32 x, x, 31
              Add32 x, x, i
              And32 x, x, k
              Mov w0, x
              Yield w0, 1, 0
              AddK32 i, i, 1
              JmpLtS32 i, n, loop
              Ret0
            }
            public fn run() -> (i32) {
              strong c
              var sum, g, n, k
              window 4
              LoadK32 sum, 0
              LoadK32 g, 0
              LoadK32 n, 1000
              LoadK32 k, 16777215
            next:
              LoadFunc w0, count
              LoadK32 w1, 0
              LoadK32 w2, 100
              Mov w3, g
              CoCreate c, w0, 2
              Jmp resume
            value:
              Add32 sum, sum, w1
              And32 sum, sum, k
            resume:
              CoResume w0, c, 0
              JmpIfNot w0, value
              AddK32 g, g, 1
              JmpLtS32 g, n, next
              Ret1 sum
            }
            """)
        {
            Source = """
                co fn count(n: int, step: int) yields int {
                  var x = step
                  for i in 0..n {
                    x = (x * 31 + i) & 0xFFFF
                    yield x
                  }
                }
                public fn run() -> int {
                  var sum = 0
                  for g in 0..1_000 {
                    for x in start count(100, g) { sum = (sum + x) & 0xFFFFFF }
                  }
                  return sum
                }
                """,
        },

        // A thousand coroutines that live for a hundred frames: what the scheduler adds to stop and go on.
        new("waits", Waits,
            """
            local yield, create, resume = coroutine.yield, coroutine.create, coroutine.resume
            local sum = 0
            local function walk(step)
              local x = step
              for i = 0, 99 do
                x = (x * 31 + i) % 65536
                sum = (sum + x) % 16777216
                yield()
              end
            end
            function run()
              sum = 0
              local all = {}
              for g = 0, 999 do
                local c = create(walk)
                resume(c, g)
                all[g + 1] = c
              end
              for frame = 1, 100 do
                for i = 1, 1000 do resume(all[i]) end
              end
              return sum
            end
            """,
            """
            global sum: i32
            co fn walk(step: i32) {
              var i, k, m, s
              window 1
              LoadK32 i, 0
              LoadK32 k, 65535
              LoadK32 m, 16777215
            loop:
              MulK32 step, step, 31
              Add32 step, step, i
              And32 step, step, k
              LdGlob32 s, sum
              Add32 s, s, step
              And32 s, s, m
              StGlob32 s, sum
              Yield w0, 0, 0
              AddK32 i, i, 1
              JmpLtSK32 i, 100, loop
              Ret0
            }
            public fn run() -> (i32) {
              strong c
              var g
              window 3
              LoadK32 g, 0
              StGlob32 g, sum
            next:
              LoadFunc w0, walk
              LoadK32 w1, 0
              Mov w2, g
              CoCreate c, w0, 1
              Mov w0, c
              CallIntrinsic w0, coroutine.start
              AddK32 g, g, 1
              JmpLtSK32 g, 1000, next
              Ret1 g
            }
            public fn total() -> (i32) {
              var s
              LdGlob32 s, sum
              Ret1 s
            }
            """)
        {
            Frames = 100,
            Source = """
                var sum: int = 0
                co fn walk(step: int) {
                  var x = step
                  for i in 0..100 {
                    x = (x * 31 + i) & 0xFFFF
                    sum = (sum + x) & 0xFFFFFF
                    waitFrame()
                  }
                }
                public fn run() -> int {
                  sum = 0
                  for g in 0..1_000 { start walk(g) }
                  return 0
                }
                public fn total() -> int => sum
                """,
        },
    ];

    /// <summary>The C# version keeps an iterator for each one and moves them all in each frame.</summary>
    private static long Waits()
    {
        s_sum = 0;
        var all = new IEnumerator<int>[1_000];
        for (int g = 0; g < all.Length; g++)
        {
            all[g] = Walk(g);
            all[g].MoveNext();
        }

        for (int frame = 0; frame < 100; frame++)
        {
            foreach (IEnumerator<int> walk in all)
            {
                walk.MoveNext();
            }
        }

        return s_sum;
    }

    private static int s_sum;

    private static IEnumerator<int> Walk(int step)
    {
        int x = step;
        for (int i = 0; i < 100; i++)
        {
            x = ((x * 31) + i) & 0xFFFF;
            s_sum = (s_sum + x) & 0xFFFFFF;
            yield return 0;
        }
    }

    /// <summary>The C# version uses an iterator, a state machine that the compiler writes.</summary>
    private static long Generators()
    {
        int sum = 0;
        for (int g = 0; g < 1_000; g++)
        {
            foreach (int x in CountUp(100, g))
            {
                sum = (sum + x) & 0xFFFFFF;
            }
        }

        return sum;
    }

    private static IEnumerable<int> CountUp(int n, int step)
    {
        int x = step;
        for (int i = 0; i < n; i++)
        {
            x = ((x * 31) + i) & 0xFFFF;
            yield return x;
        }
    }

    private sealed class Pool : IDisposable
    {
        public int Open;
        public int Total;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public Pool Take(int i)
        {
            Open++;
            Total = (Total + i) % 1_000_003;
            return this;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Dispose() => Open--;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Step(Pool p, int i)
    {
        using Pool lease = p.Take(i);
        try
        {
            return lease.Open;
        }
        finally
        {
            p.Total = ((p.Total * 3) + 1) % 1_000_003;
        }
    }

    /// <summary>The C# version uses its own checked.</summary>
    private static long CheckedMath()
    {
        int gold = 0;
        long score = 0;
        checked
        {
            for (int i = 0; i < 1_000_000; i++)
            {
                byte hit = (byte)(i % 200);
                gold = ((gold * 3) + hit) % 1_000_003;
                score += gold;
            }

            return (int)(score % 1_000_003);
        }
    }

    /// <summary>The C# version uses using and try/finally, the closest it has to defer.</summary>
    private static long Cleanup()
    {
        var p = new Pool();
        long sum = 0;
        for (int i = 0; i < 100_000; i++)
        {
            sum = (sum + Step(p, i)) % 1_000_003;
        }

        return (sum + p.Total + p.Open) % 1_000_003;
    }

    /// <summary>The C# version throws and catches .NET exceptions, which cost far more than a script's.</summary>
    private static long Exceptions()
    {
        long sum = 0;
        for (int i = 0; i < 100_000; i++)
        {
            try
            {
                sum = (sum + Check(i)) % 1_000_003;
            }
            catch (GameError e)
            {
                sum = (sum + e.Code) % 1_000_003;
            }
        }

        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Check(int i) => i % 100 == 0 ? throw new GameError(i) : i;

    private sealed class GameError(int code) : Exception("bad")
    {
        public int Code { get; } = code;
    }

    private static readonly Func<long, long, long>[] s_funcs =
    [
        (s, i) => ((s * 31) + i) % 1_000_003,
        (s, i) => (s + (i * 7)) % 1_000_003,
        (s, i) => ((s * 17) + 5) % 1_000_003,
        (s, i) => (s + i) % 1_000_003,
    ];

    /// <summary>The C# version calls delegates, as C# code that keeps functions in an array does.</summary>
    private static long Funcs()
    {
        Func<long, long, long>[] ops = s_funcs;
        long sum = 1;
        for (long i = 0; i < 1_000_000; i++)
        {
            sum = ops[i % 4](sum, i);
        }

        return sum;
    }

    /// <summary>The C# version calls delegates of lambdas that capture, as C# code that keeps them in an array does.</summary>
    private static long Closures()
    {
        static Func<long, long> Adder(long k) => x => (x + k) % 1_000_003;
        long calls = 0;
        Func<long, long>[] ops = [Adder(3), Adder(7), x => { calls++; return (x * 3) % 1_000_003; }, Adder(11)];
        long sum = 1;
        for (long i = 0; i < 1_000_000; i++)
        {
            sum = ops[i % 4](sum + i);
        }

        return sum + calls;
    }

    private sealed class Ticker
    {
        public event Action<long>? Ticked;

        public void Tick(long n) => Ticked?.Invoke(n);
    }

    /// <summary>The C# version raises a C# event, whose subscribers are lambdas that change a captured local.</summary>
    private static long Subscribers()
    {
        var t = new Ticker();
        long sum = 1;
        t.Ticked += n => sum = ((sum * 31) + n) % 1_000_003;
        t.Ticked += n => sum = (sum + (n * 7)) % 1_000_003;
        t.Ticked += n => sum = ((sum * 17) + 5) % 1_000_003;
        t.Ticked += n => sum = (sum + n) % 1_000_003;
        for (long i = 0; i < 250_000; i++)
        {
            t.Tick(i);
        }

        return sum;
    }

    private static readonly string[] s_keys = [.. Enumerable.Range(0, 100).Select(i => "item " + i)];
    private static readonly Dictionary<string, Item> s_items = s_keys.ToDictionary(k => k, _ => new Item());

    private static long Loop()
    {
        long sum = 1;
        for (long i = 0; i < 1_000_000; i++)
        {
            sum = ((sum * 31) + i) ^ (sum >>> 7);
        }

        return sum;
    }

    private static long States()
    {
        long score = 0;
        int state = 0;
        for (int i = 0; i < 1_000_000; i++)
        {
            switch (state)
            {
                case 0:
                    score += 1;
                    state = 1;
                    break;
                case 1:
                    score += 2;
                    state = (i & 1) == 0 ? 2 : 3;
                    break;
                case 2:
                    score += 3;
                    state = 3;
                    break;
                case 3:
                    score += i & 7;
                    state = 4;
                    break;
                default:
                    score -= 1;
                    state = 0;
                    break;
            }
        }

        return score;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Fib(int n) => n < 2 ? n : Fib(n - 1) + Fib(n - 2);

    private static long Events()
    {
        long sum = 0;
        for (int i = 0; i < 10_000; i++)
        {
            sum += OnDamage(Game.Target, i & 15);
        }

        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int OnDamage(Creature creature, int amount)
    {
        int hp = Game.GetHp(creature) - amount;
        if (hp <= 0)
        {
            hp = 100;
        }

        Game.SetHp(creature, hp);
        return hp;
    }

    private static long Host()
    {
        long sum = 0;
        for (int i = 0; i < 100_000; i++)
        {
            sum += Game.GetHp(Game.Target);
        }

        return sum;
    }

    private static long StringBuilding()
    {
        long total = 0;
        for (int i = 0; i < 10_000; i++)
        {
            string s = "item " + i + ":" + (i % 10);
            total += s.Length;
            if (s == "item 500:0")
            {
                total += 1_000_000;
            }
        }

        return total;
    }

    private static long Dictionary()
    {
        long total = 0;
        for (int i = 0; i < 100_000; i++)
        {
            Item item = s_items[s_keys[i * 7 % 100]];
            item.Count = i;
            total += item.Count;
        }

        return total;
    }

    private static long Sieve()
    {
        var composite = new bool[100_000];
        int count = 0;
        for (int i = 2; i < composite.Length; i++)
        {
            if (!composite[i])
            {
                count++;
                for (int j = i + i; j < composite.Length; j += i)
                {
                    composite[j] = true;
                }
            }
        }

        return count;
    }

    private static long Maps()
    {
        var counts = new Dictionary<int, int>();
        for (int i = 0; i < 100_000; i++)
        {
            int k = i * 7 % 1000;
            counts[k] = counts.GetValueOrDefault(k) + 1;
        }

        long total = 0;
        foreach ((int k, int v) in counts)
        {
            total += k * v;
        }

        for (int i = 0; i < 1000; i++)
        {
            if (i % 2 == 0)
            {
                counts.Remove(i);
            }
        }

        total += counts.Count;
        var seen = new HashSet<int>();
        for (int i = 0; i < 100_000; i++)
        {
            seen.Add(i * 13 % 4096);
        }

        return total + seen.Count;
    }

    private static long Spans()
    {
        var a = new int[10_000];
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = i * 7 % 1000;
        }

        long total = 0;
        for (int w = 0; w < 100; w++)
        {
            total += SumSpan(a.AsSpan(w * 50, 5000));
        }

        foreach (ref int x in a.AsSpan(0, 5000))
        {
            x += 1;
        }

        return total + SumSpan(a);
    }

    private static long StackStructs()
    {
        var a = new int[100_000];
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = i * 7 % 1000;
        }

        var r = new Reader(a);
        long total = 0;
        while (r.More())
        {
            total += r.Next() * r.Next();
        }

        return total;
    }

    private static long FixedArrays()
    {
        var inventory = default(Inventory);
        long total = 0;
        for (int i = 0; i < 100_000; i++)
        {
            inventory.Add(i % 8, i % 5);
            total += SumParams(i, i % 3, 7);
        }

        return total + inventory.Total();
    }

    private static long SumParams(params ReadOnlySpan<int> xs)
    {
        long t = 0;
        foreach (int x in xs)
        {
            t += x;
        }

        return t;
    }

    private static long SumSpan(Span<int> xs)
    {
        long t = 0;
        foreach (int x in xs)
        {
            t += x;
        }

        return t;
    }

    private static long Lists()
    {
        var l = new List<int>();
        for (int i = 0; i < 100_000; i++)
        {
            l.Add(i * 7 % 1000);
        }

        long total = 0;
        foreach (int x in l)
        {
            total += x;
        }

        for (int i = 0; i < l.Count; i++)
        {
            l[i] += 1;
        }

        while (l.Count > 0)
        {
            total += l[^1];
            l.RemoveAt(l.Count - 1);
        }

        return total;
    }

    private static Node Build(int depth) => depth == 0 ? new Node(null, null) : new Node(Build(depth - 1), Build(depth - 1));

    private static int Count(Node node) => node.Left is null ? 1 : Count(node.Left) + Count(node.Right!) + 1;

    private static long NBody()
    {
        Body[] bodies = [.. s_bodies.Select(b => new Body { X = b[0], Y = b[1], Z = b[2], Vx = b[3], Vy = b[4], Vz = b[5], Mass = b[6] })];
        for (int step = 0; step < 1000; step++)
        {
            for (int i = 0; i < bodies.Length; i++)
            {
                ref Body a = ref bodies[i];
                for (int j = i + 1; j < bodies.Length; j++)
                {
                    ref Body b = ref bodies[j];
                    double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
                    double square = (dx * dx) + (dy * dy) + (dz * dz);
                    double force = TimeStep / (square * Math.Sqrt(square));
                    double fa = b.Mass * force, fb = a.Mass * force;
                    a.Vx -= dx * fa;
                    a.Vy -= dy * fa;
                    a.Vz -= dz * fa;
                    b.Vx += dx * fb;
                    b.Vy += dy * fb;
                    b.Vz += dz * fb;
                }
            }

            foreach (ref Body b in bodies.AsSpan())
            {
                b.X += TimeStep * b.Vx;
                b.Y += TimeStep * b.Vy;
                b.Z += TimeStep * b.Vz;
            }
        }

        return BitConverter.DoubleToInt64Bits(bodies[0].X + bodies[1].Y);
    }

    private static string NBodyInLua()
    {
        string[] names = ["x", "y", "z", "vx", "vy", "vz", "mass"];
        IEnumerable<string> bodies = s_bodies.Select(b => "{ " + string.Join(", ", names.Select((n, i) => n + " = " + Text(b[i]))) + " }");
        return $$"""
            local sqrt = math.sqrt
            function run()
              local bodies = { {{string.Join(", ", bodies)}} }
              for step = 1, 1000 do
                for i = 1, 5 do
                  local a = bodies[i]
                  for j = i + 1, 5 do
                    local b = bodies[j]
                    local dx, dy, dz = a.x - b.x, a.y - b.y, a.z - b.z
                    local square = dx * dx + dy * dy + dz * dz
                    local force = 0.01 / (square * sqrt(square))
                    local fa, fb = b.mass * force, a.mass * force
                    a.vx = a.vx - dx * fa
                    a.vy = a.vy - dy * fa
                    a.vz = a.vz - dz * fa
                    b.vx = b.vx + dx * fb
                    b.vy = b.vy + dy * fb
                    b.vz = b.vz + dz * fb
                  end
                end
                for i = 1, 5 do
                  local b = bodies[i]
                  b.x = b.x + 0.01 * b.vx
                  b.y = b.y + 0.01 * b.vy
                  b.z = b.z + 0.01 * b.vz
                end
              end
              return bodies[1].x + bodies[2].y
            end
            """;
    }

    private static string NBodyInThrud()
    {
        var setup = new StringBuilder();
        for (int i = 0; i < s_bodies.Length; i++)
        {
            setup.AppendLine(CultureInfo.InvariantCulture, $"  LoadK32 i, {i}\n  ElemPtr a, bodies, i, 56");
            for (int field = 0; field < 7; field++)
            {
                setup.AppendLine(CultureInfo.InvariantCulture, $"  LoadK64 x, {Text(s_bodies[i][field])}\n  StInd64 x, a, {field * 8}");
            }
        }

        var forces = new StringBuilder();
        var moves = new StringBuilder();
        foreach (string axis in (string[])["x", "y", "z"])
        {
            forces.AppendLine(CultureInfo.InvariantCulture, $"""
                  LdInd64 x, a, Body.v{axis}
                  MulF64 y, d{axis}, fa
                  SubF64 x, x, y
                  StInd64 x, a, Body.v{axis}
                  LdInd64 x, b, Body.v{axis}
                  MulF64 y, d{axis}, fb
                  AddF64 x, x, y
                  StInd64 x, b, Body.v{axis}
                """);
            moves.AppendLine(CultureInfo.InvariantCulture, $"""
                  LdInd64 x, a, Body.{axis}
                  LdInd64 y, a, Body.v{axis}
                  MulF64 y, step, y
                  AddF64 x, x, y
                  StInd64 x, a, Body.{axis}
                """);
        }

        return $$"""
            struct Body {
              x: f64
              y: f64
              z: f64
              vx: f64
              vy: f64
              vz: f64
              mass: f64
            }
            array Bodies = Body
            public fn run() -> (f64) {
              strong bodies
              var a, b, i, j, n, steps, x, y, dx, dy, dz, square, fa, fb, step
              LoadK32 n, 5
              NewArray bodies, n, Bodies
              LoadK64 step, 0.01
            {{setup}}
              LoadK32 steps, 0
            again:
              LoadK32 i, 0
            outer:
              ElemPtr a, bodies, i, 56
              AddK32 j, i, 1
              JmpLeS32 n, j, last
            inner:
              ElemPtr b, bodies, j, 56
              LdInd64 x, a, Body.x
              LdInd64 y, b, Body.x
              SubF64 dx, x, y
              LdInd64 x, a, Body.y
              LdInd64 y, b, Body.y
              SubF64 dy, x, y
              LdInd64 x, a, Body.z
              LdInd64 y, b, Body.z
              SubF64 dz, x, y
              MulF64 square, dx, dx
              MulF64 x, dy, dy
              AddF64 square, square, x
              MulF64 x, dz, dz
              AddF64 square, square, x
              SqrtF64 x, square
              MulF64 x, square, x
              DivF64 x, step, x
              LdInd64 y, b, Body.mass
              MulF64 fa, y, x
              LdInd64 y, a, Body.mass
              MulF64 fb, y, x
            {{forces}}
              AddK32 j, j, 1
              JmpLtS32 j, n, inner
            last:
              AddK32 i, i, 1
              JmpLtS32 i, n, outer
              LoadK32 i, 0
            move:
              ElemPtr a, bodies, i, 56
            {{moves}}
              AddK32 i, i, 1
              JmpLtS32 i, n, move
              AddK32 steps, steps, 1
              JmpLtSK32 steps, 1000, again
              LoadK32 i, 0
              ElemPtr a, bodies, i, 56
              LdInd64 x, a, Body.x
              LoadK32 i, 1
              ElemPtr a, bodies, i, 56
              LdInd64 y, a, Body.y
              AddF64 x, x, y
              Ret1 x
            }
            """;
    }

    /// <summary>Always with a decimal point, because without one Lua and the assembler read an integer.</summary>
    /// <summary><see cref="NBody"/> in Thrud: the bodies in an array of structs, each pair changed through ref to its elements.</summary>
    private static string NBodySource()
    {
        string bodies = string.Join(",\n", s_bodies.Select(b => $"    Body({string.Join(", ", b.Select(Text))})"));
        return $$"""
            struct Body {
              var x: f64
              var y: f64
              var z: f64
              var vx: f64
              var vy: f64
              var vz: f64
              let mass: f64
            }

            fn pair(ref a: Body, ref b: Body) {
              let dx = a.x - b.x
              let dy = a.y - b.y
              let dz = a.z - b.z
              let square = dx * dx + dy * dy + dz * dz
              let force = 0.01 / (square * square.sqrt())
              let fa = b.mass * force
              let fb = a.mass * force
              a.vx -= dx * fa
              a.vy -= dy * fa
              a.vz -= dz * fa
              b.vx += dx * fb
              b.vy += dy * fb
              b.vz += dz * fb
            }

            fn advance(ref b: Body) {
              b.x += 0.01 * b.vx
              b.y += 0.01 * b.vy
              b.z += 0.01 * b.vz
            }

            public fn run() -> f64 {
              let bodies: Body[] = [
            {{bodies}}
              ]
              for step in 0..1000 {
                for i in 0..bodies.length {
                  for j in i + 1..bodies.length {
                    pair(ref bodies[i], ref bodies[j])
                  }
                }

                for i in 0..bodies.length {
                  advance(ref bodies[i])
                }
              }

              return bodies[0].x + bodies[1].y
            }
            """;
    }

    /// <summary>Each pair of bodies once, in the order of the loops of <see cref="NBody"/>.</summary>
    private static IEnumerable<(int A, int B)> Pairs() =>
        Enumerable.Range(0, 5).SelectMany(i => Enumerable.Range(i + 1, 4 - i).Select(j => (i, j)));

    private static string NBodyLocalSource()
    {
        var bodies = new StringBuilder();
        for (int i = 0; i < s_bodies.Length; i++)
        {
            bodies.AppendLine(CultureInfo.InvariantCulture, $"  var b{i} = Body({string.Join(", ", s_bodies[i].Select(Text))})");
        }

        string pairs = string.Concat(Pairs().Select(p => $"    pair(ref b{p.A}, ref b{p.B})\n"));
        string moves = string.Concat(Enumerable.Range(0, 5).Select(i => $"    advance(ref b{i})\n"));
        return $$"""
            struct Body {
              var x: f64
              var y: f64
              var z: f64
              var vx: f64
              var vy: f64
              var vz: f64
              let mass: f64
            }

            fn pair(ref a: Body, ref b: Body) {
              let dx = a.x - b.x
              let dy = a.y - b.y
              let dz = a.z - b.z
              let square = dx * dx + dy * dy + dz * dz
              let force = 0.01 / (square * square.sqrt())
              let fa = b.mass * force
              let fb = a.mass * force
              a.vx -= dx * fa
              a.vy -= dy * fa
              a.vz -= dz * fa
              b.vx += dx * fb
              b.vy += dy * fb
              b.vz += dz * fb
            }

            fn advance(ref b: Body) {
              b.x += 0.01 * b.vx
              b.y += 0.01 * b.vy
              b.z += 0.01 * b.vz
            }

            public fn run() -> f64 {
            {{bodies}}  for step in 0..1000 {
            {{pairs}}{{moves}}  }
              return b0.x + b1.y
            }
            """;
    }

    /// <summary>What a compiler without inlining makes of <see cref="NBodyLocalSource"/>: the bodies in the memory of the frame.</summary>
    private static string NBodyLocalBytecode()
    {
        var setup = new StringBuilder();
        for (int i = 0; i < s_bodies.Length; i++)
        {
            setup.AppendLine(CultureInfo.InvariantCulture, $"  FramePtr p, b{i}");
            for (int field = 0; field < 7; field++)
            {
                setup.AppendLine(CultureInfo.InvariantCulture, $"  LoadK64 x, {Text(s_bodies[i][field])}\n  StInd64 x, p, {field * 8}");
            }
        }

        var calls = new StringBuilder();
        foreach ((int a, int b) in Pairs())
        {
            calls.AppendLine(CultureInfo.InvariantCulture, $"  FramePtr w0, b{a}\n  FramePtr w1, b{b}\n  Call w0, pair");
        }

        for (int i = 0; i < s_bodies.Length; i++)
        {
            calls.AppendLine(CultureInfo.InvariantCulture, $"  FramePtr w0, b{i}\n  Call w0, advance");
        }

        var forces = new StringBuilder();
        var moves = new StringBuilder();
        foreach (string axis in (string[])["x", "y", "z"])
        {
            forces.AppendLine(CultureInfo.InvariantCulture, $"""
                  LdInd64 x, a, Body.v{axis}
                  MulF64 y, d{axis}, fa
                  SubF64 x, x, y
                  StInd64 x, a, Body.v{axis}
                """);
            forces.AppendLine(CultureInfo.InvariantCulture, $"""
                  LdInd64 x, b, Body.v{axis}
                  MulF64 y, d{axis}, fb
                  AddF64 x, x, y
                  StInd64 x, b, Body.v{axis}
                """);
            moves.AppendLine(CultureInfo.InvariantCulture, $"""
                  LdInd64 x, b, Body.v{axis}
                  MulF64 y, step, x
                  LdInd64 x, b, Body.{axis}
                  AddF64 x, x, y
                  StInd64 x, b, Body.{axis}
                """);
        }

        return $$"""
            struct Body {
              x: f64
              y: f64
              z: f64
              vx: f64
              vy: f64
              vz: f64
              mass: f64
            }
            fn pair(a: ptr, b: ptr) {
              var x, y, dx, dy, dz, square, force, fa, fb
              LdInd64 x, a, Body.x
              LdInd64 y, b, Body.x
              SubF64 dx, x, y
              LdInd64 x, a, Body.y
              LdInd64 y, b, Body.y
              SubF64 dy, x, y
              LdInd64 x, a, Body.z
              LdInd64 y, b, Body.z
              SubF64 dz, x, y
              MulF64 square, dx, dx
              MulF64 x, dy, dy
              AddF64 square, square, x
              MulF64 x, dz, dz
              AddF64 square, square, x
              SqrtF64 x, square
              MulF64 x, square, x
              LoadK64 y, 0.01
              DivF64 force, y, x
              LdInd64 x, b, Body.mass
              MulF64 fa, x, force
              LdInd64 x, a, Body.mass
              MulF64 fb, x, force
            {{forces}}  Ret0
            }
            fn advance(b: ptr) {
              var x, y, step
              LoadK64 step, 0.01
            {{moves}}  Ret0
            }
            public fn run() -> (f64) {
              var p, x, y, steps
              memory b0: Body, b1: Body, b2: Body, b3: Body, b4: Body
            {{setup}}  LoadK32 steps, 0
            again:
            {{calls}}  AddK32 steps, steps, 1
              JmpLtSK32 steps, 1000, again
              FramePtr p, b0
              LdInd64 x, p, Body.x
              FramePtr p, b1
              LdInd64 y, p, Body.y
              AddF64 x, x, y
              Ret1 x
            }
            """;
    }

    private static string Text(double value)
    {
        string text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('.', StringComparison.Ordinal) ? text : text + ".0";
    }

    private sealed class Item
    {
        public int Count { get; set; }
    }

    private sealed record Node(Node? Left, Node? Right);

    private ref struct Reader(Span<int> data)
    {
        private readonly Span<int> _data = data;
        private int _pos;

        public readonly bool More() => _pos < _data.Length;

        public int Next() => _data[_pos++];
    }

    [InlineArray(8)]
    private struct Counts
    {
        private int _element;
    }

    private struct Inventory
    {
        private Counts _counts;

        public void Add(int slot, int n) => _counts[slot] += n;

        public readonly long Total()
        {
            long t = 0;
            foreach (int c in _counts)
            {
                t += c;
            }

            return t;
        }
    }

    private struct Body
    {
        public double X, Y, Z, Vx, Vy, Vz, Mass;
    }
}

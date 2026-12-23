using System.Text;

namespace Thrud.Benchmarks.Compiler;

/// <summary>A long file that uses only what the compiler builds today: functions, locals, loops, globals and constants.</summary>
internal static class CompileSource
{
    public static string Generate(int lines)
    {
        var text = new StringBuilder("module generated\n\nconst SCALE = 3\nvar total: i64 = 0\n\n");
        for (int f = 0; CountLines(text) < lines; f++)
        {
            string previous = f > 0 ? $"step{f - 1}(a, b)" : "a";
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn step{f}(a: int, b: int) -> int {{\n")
                .Append("  var sum = 0\n")
                .Append("  for i in 0..b {\n")
                .Append("    if i % 2 == 0 && a > i {\n")
                .Append($"      sum += i * SCALE + {f % 100}\n")
                .Append("    } else {\n")
                .Append("      sum -= a >> 1\n")
                .Append("    }\n")
                .Append("  }\n")
                .Append("  var n = a\n")
                .Append("  while n > 0 {\n")
                .Append("    n = n / 2\n")
                .Append("    if n == 7 { break }\n")
                .Append("  }\n")
                .Append("  total += i64(sum)\n")
                .Append($"  return sum + n + {(f % 5 == 0 ? previous : "1")}\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>A long file of the values of phase 3: structs with methods, tuples, destructuring, ref and out, and if as an expression.</summary>
    public static string GenerateValues(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec {
              var x: f64
              var y: f64 = 0

              readonly fn dot(o: Vec) -> f64 => x * o.x + y * o.y
              fn add(o: Vec) { x += o.x; y += o.y }
            }

            struct Body {
              var position: Vec
              var velocity: Vec
              let mass: f64
            }

            var origin = Vec(0, 0)


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"fn step{f}(ref b: Body, dt: f64, out energy: f64) -> (f64, int) {{\n")
                .Append("  var v = b.velocity\n")
                .Append($"  v.add(Vec(dt * {f % 7}.0, -dt))\n")
                .Append("  let speed = v.dot(v)\n")
                .Append("  b.velocity = if speed > 100.0 { Vec(v.x / 2.0, v.y / 2.0) } else { v }\n")
                .Append("  b.position.add(Vec(b.velocity.x * dt, b.velocity.y * dt))\n")
                .Append("  let (near, far) = (b.position.x < 10.0, b.position.y > 50.0)\n")
                .Append("  energy = b.mass * speed / 2.0\n")
                .Append("  let moved = b with { mass: b.mass }\n")
                .Append("  var count = near ? 1 : 0\n")
                .Append("  if far { count += 2 }\n")
                .Append(f > 0 && f % 5 == 0 ? $"  let (inner, _) = step{f - 1}(ref b, dt, out let e)\n  count += int(inner + e)\n" : "")
                .Append("  return (moved.position.dot(origin) + speed, count)\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>A long file of the enums and patterns of phase 3: enums with and without data, match, guards, ranges and is.</summary>
    public static string GenerateMatch(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec { var x: int; var y: int }

            enum Rarity { Common, Rare, Epic, Legendary }

            [Flags]
            enum Layer: u8 { Ground, Water, Air }

            enum Effect {
              None
              Damage(amount: int, kind: Rarity = .Common)
              Heal(amount: int)
              Push(by: Vec)

              readonly fn isHarmful() -> bool => this is .Damage
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"fn apply{f}(e: Effect, hp: int, layers: Layer) -> (int, Rarity) {{\n")
                .Append("  var rarity: Rarity = .Common\n")
                .Append("  let next = match e {\n")
                .Append($"    case .Damage(a, .Legendary) if a > {f % 11} => hp - a * 2\n")
                .Append("    case .Damage(a, k) => { rarity = k; hp - a }\n")
                .Append("    case .Heal(a) | .Push({ x: a, y: _ }) => hp + a\n")
                .Append("    case .None => hp\n")
                .Append("  }\n")
                .Append("  match next {\n")
                .Append("    case < 0 => rarity = .Epic\n")
                .Append($"    case 0..={f % 50 + 10} => rarity = .Rare\n")
                .Append("    case 100 | 200 => rarity = .Legendary\n")
                .Append("    case _ => { }\n")
                .Append("  }\n")
                .Append("  if layers.has(.Water) && e is .Push(v) { return (next + v.y, rarity) }\n")
                .Append(f > 0 && f % 5 == 0 ? $"  let (inner, _) = apply{f - 1}(.Heal(1), next, .Ground | .Air)\n" : "  let inner = 0\n")
                .Append("  return (inner + (e.isHarmful() ? 1 : 0), rarity)\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// A file of classes and null safety: objects, fields of references, constructors, methods, <c>?.</c>,
    /// <c>??</c>, <c>let … else</c> and narrowing. Phase 4.
    /// </summary>
    public static string GenerateClasses(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec { var x: int; var y: int }

            class Node {
              var value: int
              var at = Vec(x: 0, y: 0)
              var next: Node? = null
              var child: Node? = null

              constructor(value: int) { this.value = value }
              constructor() : this(0);

              fn last() -> Node {
                var node = this
                while let n = node.next { node = n }
                return node
              }
            }

            var root: Node? = null


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"fn walk{f}(start: Node?, depth: int) -> int {{\n")
                .Append("  let first = start else { return -1 }\n")
                .Append($"  var total = first.value + {f % 7}\n")
                .Append("  var node = first.next\n")
                .Append("  while node != null {\n")
                .Append("    total += node.value + node.at.x\n")
                .Append("    if node.child != null && node.child!.value > depth { total -= 1 }\n")
                .Append("    node = node.next\n")
                .Append("  }\n")
                .Append($"  let extra = Node({f % 13})\n")
                .Append("  extra.next = first.child ?? Node()\n")
                .Append("  extra.at.y = total\n")
                .Append("  root ??= extra\n")
                .Append(f > 0 && f % 5 == 0 ? $"  total += walk{f - 1}(extra.next, depth - 1)\n" : "  total += extra.last().value\n")
                .Append("  return total + (first.child?.next == null ? 0 : 1) + (root === extra ? 1 : 0)\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// The second part of phase 4: a class for every few functions, deriving from an abstract one and
    /// implementing an interface, with overrides, super, is, as and calls through both.
    /// </summary>
    public static string GenerateInheritance(int lines)
    {
        var text = new StringBuilder("""
            module generated

            interface Scored {
              fn score() -> int
              fn bonus() -> int => score() / 2
            }

            abstract class Unit : Scored {
              var health: int
              var next: Unit? = null
              protected var armor = 1

              constructor(health: int) { this.health = health }

              abstract fn speed() -> int
              virtual fn attack() -> int => armor + 1
              fn score() -> int => speed() * 10 + attack()
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            if (f % 4 == 0)
            {
                text.Append(f % 8 == 0 ? "sealed " : "").Append($"class Kind{f} : Unit {{\n")
                    .Append($"  var rage = {f % 9}\n")
                    .Append($"  constructor(health: int) : super(health + {f % 5}) {{ }}\n")
                    .Append($"  override fn speed() -> int => rage + {f % 3}\n")
                    .Append("  override fn attack() -> int => super.attack() + rage * armor\n")
                    .Append("}\n\n");
            }

            int kind = f / 4 * 4;
            text.Append($"fn fight{f}(first: Unit?, other: Scored) -> int {{\n")
                .Append($"  var total = other.score() + {f % 7}\n")
                .Append("  var unit = first\n")
                .Append("  while unit != null {\n")
                .Append("    total += unit.score() + unit.health\n")
                .Append($"    if unit is Kind{kind} k {{ total += k.rage }}\n")
                .Append("    unit = unit.next\n")
                .Append("  }\n")
                .Append($"  let made: Unit = Kind{kind}({f % 13})\n")
                .Append("  made.next = first\n")
                .Append($"  let known = made as Kind{kind}\n")
                .Append("  if known != null { total += known.rage }\n")
                .Append("  let scored: Scored = made\n")
                .Append(f > 0 && f % 5 == 0 ? $"  total += fight{f - 1}(made.next, scored)\n" : "  total += scored.bonus()\n")
                .Append("  return total + (made is Scored ? 1 : 0)\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// The third part of phase 4: a class with automatic, computed and written properties, a virtual one, an
    /// indexer and a weak field for every few functions, which read, assign and increment them.
    /// </summary>
    /// <summary>
    /// Structs, tuples and enums with data that hold references, and references passed by ref, in and out:
    /// copies, stores into objects and globals, returns, methods that change this, and matches.
    /// </summary>
    public static string GenerateValueReferences(int lines)
    {
        var text = new StringBuilder("""
            module generated

            class Item {
              var power: int
              constructor(power: int) { this.power = power }
            }

            struct Slot {
              var item: Item
              var count: int
              readonly fn total() -> int => item.power * count
              fn swap(other: Item) -> Item { let old = item; item = other; return old }
            }

            enum Loot {
              Nothing
              One(item: Item)
              Many(item: Item, count: int)
            }

            class Bag {
              var slot: Slot
              var loot: Loot = .Nothing
              constructor(slot: Slot) { this.slot = slot }
            }

            var held = Slot(Item(0), 0)

            fn worth(loot: Loot) -> int => match loot {
              case .Nothing => 0
              case .One(item) => item.power
              case .Many(item, count) => item.power * count
            }

            fn replace(ref item: Item, power: int) { item = Item(power) }

            fn grow(ref slot: Slot) { slot.count += 1 }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"fn use{f}(bag: Bag, extra: Item) -> int {{\n")
                .Append($"  var slot = Slot(Item({f % 7}), {f % 5 + 1})\n")
                .Append("  let copy = slot\n")
                .Append("  let old = slot.swap(extra)\n")
                .Append($"  let pair = (copy, Item({f % 11}))\n")
                .Append("  bag.slot = pair.0\n")
                .Append($"  bag.loot = .Many(old, {f % 3})\n")
                .Append("  grow(ref bag.slot)\n")
                .Append($"  replace(ref slot.item, {f % 13})\n")
                .Append("  held = slot\n")
                .Append("  return slot.total() + bag.slot.total() + worth(bag.loot) + pair.1.power\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Nullable value types and the last of phase 4: <c>int?</c> and a struct <c>?</c> in locals, results, fields
    /// and globals, with <c>??</c>, <c>?.</c>, <c>!</c>, <c>==</c>, <c>if let</c> and narrowing; <c>??=</c> on a
    /// property; <c>super.p</c>; and overloaded indexers.
    /// </summary>
    /// <summary>Phase 5a: arrays of numbers, structs and objects, literals, fills, elements and for over them.</summary>
    public static string GenerateArrays(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec {
              var x: f64
              var y: f64
            }

            class Item {
              var power = 1
            }

            var table: int[] = [1, 2, 3, 4]

            fn total(xs: int[]) -> int {
              var sum = 0
              for x in xs { sum += x }
              return sum
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append($"  let counts = Array<int>(n + {f % 7})\n")
                .Append($"  let points: Vec[] = [Vec({f}.0, 1.0), Vec(2.0, {f % 5}.0)]\n")
                .Append($"  let items = Array(3, fill: Item())\n")
                .Append($"  let sparse: int[] = [0: {f}, 4: n]\n")
                .Append("  for i in 0..counts.length { counts[i] = i * 2 }\n")
                .Append("  points[1].x += points[0].y\n")
                .Append("  counts[n % counts.length]++\n")
                .Append($"  items[{f % 3}].power += n\n")
                .Append($"  table[{f % 4}] = counts[0]\n")
                .Append("  var sum = total(counts) + total(sparse)\n")
                .Append("  for p in points { sum += int(p.x) }\n")
                .Append("  return sum + items[0].power + points.length\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    public static string GenerateStrings(int lines)
    {
        var text = new StringBuilder("""
            module generated

            class Named {
              var name = "nobody"
            }

            var title = "Sir"

            fn vowels(s: string) -> int {
              var count = 0
              for c in s.chars() {
                if c == 'a' || c == 'e' || c == 'i' || c == 'o' || c == 'u' { count += 1 }
              }
              return count
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"fn use{f}(who: Named, n: int) -> int {{\n")
                .Append($"  let label = $\"{{title}} {{who.name}} #{{n}}: {f}\"\n")
                .Append($"  let path = \"maps/\" + who.name + \"/level{f % 9}.map\"\n")
                .Append("  var score = label.byteLength + path.charCount()\n")
                .Append($"  if label == \"Sir Grom #{f}: {f}\" || path < \"maps/m\" {{ score += 1 }}\n")
                .Append("  if path.startsWith(\"maps/\") && label.contains(\"Grom\") { score += vowels(label) }\n")
                .Append("  let tail = path.slice(5..)\n")
                .Append("  score += (tail.indexOf(\"/\") ?? 0) + (tail.endsWith(\".map\") ? 1 : 0)\n")
                .Append("  assert(score > 0, \"the score is positive\")\n")
                .Append("  return score\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    public static string GenerateLists(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec {
              var x: int
              var y: int
            }

            class Item {
              var power = 1
            }

            var table: List<int> = [1, 2, 3, 4]

            fn total(xs: List<int>) -> int {
              var sum = 0
              for x in xs { sum += x }
              return sum
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append("  let counts = List<int>()\n")
                .Append($"  for i in 0..n + {f % 7} {{ counts.add(i * 2) }}\n")
                .Append($"  let points = [Vec({f}, 1), Vec(2, {f % 5})]\n")
                .Append("  let items: List<Item> = [Item(), Item()]\n")
                .Append($"  points[1].x += points[0].y\n")
                .Append("  counts[n % counts.length]++\n")
                .Append($"  items[{f % 2}].power += n\n")
                .Append($"  table[{f % 4}] = counts.first ?? 0\n")
                .Append($"  counts.insert(0, {f})\n")
                .Append("  var sum = total(counts) + (counts.pop() ?? 0)\n")
                .Append("  for p in points { sum += p.x }\n")
                .Append("  items.removeSwap(0)\n")
                .Append("  return sum + items[0].power + points.length\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>Functions that take, slice and walk spans of arrays and lists, and change elements with for ref.</summary>
    public static string GenerateSpans(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec {
              var x: int
              var y: int
            }

            class Item {
              var power = 1
            }

            fn total(xs: Span<int>) -> int {
              var sum = 0
              for x in xs { sum += x }
              return sum
            }

            fn rest(xs: Span<int>) -> Span<int> => xs.isEmpty ? xs : xs[1..]


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append($"  let values = [{f}, n, {f % 7}, 4, 5, 6]\n")
                .Append("  let points: List<Vec> = [Vec(1, 2), Vec(n, 3)]\n")
                .Append("  let items = [Item(), Item()]\n")
                .Append($"  var sum = total(values[{f % 3}..]) + total(rest(values))\n")
                .Append("  for ref v in values[..n % 6] { v += 1 }\n")
                .Append("  for ref p in points { p.x += p.y }\n")
                .Append("  let view: Span<int> = values\n")
                .Append($"  sum += view[{f % 6}] + view.length\n")
                .Append("  for it in items[1..] { it.power += n }\n")
                .Append("  let copy = view[1..=2].toArray()\n")
                .Append("  return sum + copy[0] + points[1].x + items[1].power\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>Functions with fixed arrays in locals and structs, read and written by index, span literals and params.</summary>
    public static string GenerateFixed(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Inventory {
              var slots: int[8]
              var count: int = 0
              fn put(i: int, v: int) { slots[i] = v; count += 1 }
              readonly fn get(i: int) -> int => slots[i]
            }

            fn total(params xs: Span<int>) -> int {
              var sum = 0
              for x in xs { sum += x }
              return sum
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append($"  var cells: int[4] = [{f}, n, {f % 7}, 4]\n")
                .Append("  var grid: int[3][3]\n")
                .Append($"  cells[n % 4] += {f % 5}\n")
                .Append("  for ref c in cells { c *= 2 }\n")
                .Append($"  grid[{f % 3}][n % 3] = cells[{f % 4}]\n")
                .Append("  var inv = Inventory()\n")
                .Append($"  inv.put(n % 8, {f})\n")
                .Append($"  var sum = total(cells) + total(1, n, {f % 9}) + total([n, n])\n")
                .Append("  for row in grid { sum += total(row) }\n")
                .Append("  return sum + inv.get(n % 8) + cells.length + inv.count\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>The host module that <see cref="GenerateHostCalls"/> imports.</summary>
    public const string HostApi = """
        module game.api

        public struct Vec3 {
          var x: f32
          var y: f32
          var z: f32
        }

        public enum Team { Red, Blue }

        public const MaxBodies = 1000

        extern fn count() -> int
        extern fn position(i: int) -> Vec3
        extern fn setPosition(i: int, p: Vec3)
        extern fn teamOf(i: int) -> Team
        extern fn damage(i: int, amount: int = 1) -> bool
        extern fn nearest(at: Vec3, out found: int) -> bool
        extern fn total(xs: Span<int>) -> i64
        """;

    /// <summary>Functions that call the host: values and structs in and out, defaults, out, spans and imported constants.</summary>
    public static string GenerateHostCalls(int lines)
    {
        var text = new StringBuilder("""
            module generated

            import game.api.{Vec3, Team, MaxBodies, count, position, setPosition, teamOf, damage, nearest, total as sum}


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append("  var hits = 0\n")
                .Append($"  for i in 0..count() % MaxBodies {{\n")
                .Append("    let p = position(i)\n")
                .Append($"    setPosition(i, Vec3(p.x + {f % 5}, p.y, p.z * 2))\n")
                .Append($"    if teamOf(i) == Team.Blue && damage(i, {f % 4}) {{ hits += 1 }}\n")
                .Append("  }\n")
                .Append("  var other = 0\n")
                .Append("  if nearest(Vec3(1, 2, 3), out other) { hits += other }\n")
                .Append($"  return hits + int(sum([n, {f}, 3])) + (damage(n) ? 1 : 0)\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>Functions with stack structs that hold spans and other stack structs, read and advanced by their methods.</summary>
    public static string GenerateStackStructs(int lines)
    {
        var text = new StringBuilder("""
            module generated

            stack struct Reader {
              let data: Span<int>
              var pos: int = 0
              readonly fn more() -> bool => pos < data.length
              fn next() -> int { let x = data[pos]; pos += 1; return x }
              readonly fn rest() -> Span<int> => data[pos..]
            }

            stack struct Pair {
              var a: Reader
              var b: Reader
            }

            fn total(xs: Span<int>) -> int {
              var sum = 0
              for x in xs { sum += x }
              return sum
            }

            fn drain(r: Reader) -> int {
              var sum = 0
              var v = r
              while v.more() { sum += v.next() }
              return sum
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append($"  let values = [{f}, n, {f % 7}, 4, 5, 6]\n")
                .Append("  var r = Reader(values)\n")
                .Append("  var sum = r.next() + r.next() * n\n")
                .Append($"  let p = Pair(Reader(values[{f % 3}..]), r)\n")
                .Append("  sum += drain(p.a) + total(p.b.rest())\n")
                .Append("  var q = p\n")
                .Append("  q.b = Reader(values)\n")
                .Append("  while q.b.more() { sum += q.b.next() }\n")
                .Append("  return sum + q.a.pos + r.pos\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>Functions as values: in locals, parameters, fields, arrays and nullables, compared and called.</summary>
    public static string GenerateFunctionValues(int lines)
    {
        var text = new StringBuilder("""
            module generated

            fn twice(x: int) -> int => x * 2
            fn neg(x: int) -> int => -x
            fn add(a: int, b: int) -> int => a + b
            fn apply(f: fn(int) -> int, x: int) -> int => f(x)

            class Handler {
              var on: fn(int) -> int = twice
              var maybe: (fn(int) -> int)? = null
            }

            struct Rule {
              var weight: int
              var check: fn(int) -> int
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append("  let op: fn(int, int) -> int = add\n")
                .Append($"  var g = {(f % 2 == 0 ? "twice" : "neg")}\n")
                .Append("  var sum = op(n, g(n)) + apply(g, n)\n")
                .Append("  let h = Handler()\n")
                .Append($"  if n > {f % 5} {{ h.maybe = neg }}\n")
                .Append("  if let m = h.maybe { sum += m(n) }\n")
                .Append($"  let rules = [Rule({f % 7}, twice), Rule(2, neg)]\n")
                .Append("  for r in rules { sum += r.check(r.weight) }\n")
                .Append("  if g == twice { g = neg }\n")
                .Append("  return sum + h.on(g(n))\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>Lambdas and closures: no captures, copies, shared vars, this, nested lambdas, methods with their object and Array(n, f).</summary>
    public static string GenerateLambdas(int lines)
    {
        var text = new StringBuilder("""
            module generated

            fn apply(f: fn(int) -> int, x: int) -> int => f(x)
            fn each(n: int, f: fn(int)) { for i in 0..n { f(i) } }
            fn adder(k: int) -> fn(int) -> int => x => x + k

            class Unit {
              var hp: int = 10
              fn damage(x: int) -> int { hp -= x; return hp }
              fn healer() -> fn(int) -> int => x => { hp += x; return hp }
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append($"  let k = n + {f % 7}\n")
                .Append("  var total = 0\n")
                .Append("  each(n, i => { total += i * k })\n")
                .Append("  let u = Unit()\n")
                .Append("  let hit = u.damage\n")
                .Append($"  let sq = Array(n, i => i * {f % 5 + 1})\n")
                .Append("  let nested = (x: int) => apply(y => y + k + x, x)\n")
                .Append($"  total += apply(x => x * 2, n) + adder({f % 9})(n) + hit(1) + u.healer()(2) + nested(n)\n")
                .Append("  return total + sq.length\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>Callers and events: a class with an event, a caller and a method that raises it per function, which subscribes and leaves.</summary>
    public static string GenerateEvents(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Curve {
              var k: int
              readonly fn this(t: int) -> int => t * k
            }

            event step(n: int)
            var steps = 0
            fn count(n: int) { steps += n }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"class Ticker{f} {{\n")
                .Append("  var hits: int = 0\n")
                .Append("  public event ticked(n: int, by: int)\n")
                .Append($"  fn this(n: int) -> int => n + {f % 7}\n")
                .Append($"  fn tick(n: int) {{ hits += 1; ticked(n, {f % 3}) }}\n")
                .Append("}\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append($"  let t = Ticker{f}()\n")
                .Append($"  let c = Curve(k: {f % 5 + 1})\n")
                .Append("  var total = 0\n")
                .Append("  let add = (a: int, b: int) => { total += a * b }\n")
                .Append("  t.ticked += add\n")
                .Append("  t.ticked += (a, b) => { total -= a }\n")
                .Append("  step += count\n")
                .Append("  for i in 0..n { t.tick(i); step(i) }\n")
                .Append("  t.ticked -= add\n")
                .Append("  step -= count\n")
                .Append("  return total + t(n) + c(n) + t.hits\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Exceptions: a class of exception per function, thrown by a check, caught by class and by a condition, with a
    /// finally that a return and a break leave through, and a try?.
    /// </summary>
    public static string GenerateExceptions(int lines)
    {
        var text = new StringBuilder("""
            module generated

            class Log { var v: int = 0; fn add(x: int) { v = v * 10 + x } }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"class Error{f}: Exception {{\n")
                .Append("  var code: int\n")
                .Append($"  constructor(code: int): super(\"error {f}\") {{ this.code = code }}\n")
                .Append("}\n\n")
                .Append($"fn check{f}(n: int) -> int {{\n")
                .Append($"  if n % {f % 5 + 2} == 0 {{ throw Error{f}(n) }}\n")
                .Append("  return n\n")
                .Append("}\n\n")
                .Append($"fn use{f}(n: int, l: Log) -> int {{\n")
                .Append("  var total = 0\n")
                .Append("  for i in 0..n {\n")
                .Append("    try {\n")
                .Append($"      total += check{f}(i)\n")
                .Append("      if total > 1000 { break }\n")
                .Append($"    }} catch e: Error{f} if e.code > 3 {{\n")
                .Append("      total -= e.code\n")
                .Append("    } catch e {\n")
                .Append("      l.add(1)\n")
                .Append("    } finally {\n")
                .Append("      l.add(2)\n")
                .Append("    }\n")
                .Append("  }\n")
                .Append($"  let x = try? check{f}(n) ?? 0\n")
                .Append("  try {\n")
                .Append("    return total + x\n")
                .Append("  } finally {\n")
                .Append("    l.add(3)\n")
                .Append("  }\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Cleanup: a closeable class per function, taken with using, a defer that a call can throw past, one that
    /// nothing can, and a loop whose body defers and continues.
    /// </summary>
    public static string GenerateCleanup(int lines)
    {
        var text = new StringBuilder("""
            module generated

            class Log { var v: int = 0; fn add(x: int) { v = v * 10 + x } }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"class Lease{f}: Closeable {{\n")
                .Append("  let log: Log\n")
                .Append("  constructor(log: Log) { this.log = log }\n")
                .Append($"  fn close() {{ log.add({f % 9}) }}\n")
                .Append("}\n\n")
                .Append($"fn use{f}(n: int, l: Log) -> int {{\n")
                .Append($"  using lease = Lease{f}(l)\n")
                .Append("  var total = 0\n")
                .Append("  defer { l.add(total % 10) }\n")
                .Append("  for i in 0..n {\n")
                .Append("    var step = i\n")
                .Append("    defer { step = step * 2 + 1 }\n")
                .Append($"    if i % {f % 4 + 2} == 0 {{ continue }}\n")
                .Append("    l.add(step)\n")
                .Append("    total += step\n")
                .Append("  }\n")
                .Append("  if total > 100 { return total }\n")
                .Append("  return total + n\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Generators: per function of the file, a generator with a defer that calls the one before it, a class with one as
    /// a method, and a function that goes through both with for and next.
    /// </summary>
    public static string GenerateGenerators(int lines)
    {
        var text = new StringBuilder("""
            module generated

            class Log { var v: int = 0; fn add(x: int) { v = v * 10 + x } }

            co fn count0(n: int, l: Log) yields int { yield n }


            """);
        for (int f = 1; CountLines(text) < lines; f++)
        {
            text.Append($"co fn count{f}(n: int, l: Log) yields int {{\n")
                .Append($"  defer {{ l.add({f % 10}) }}\n")
                .Append("  for i in 0..n {\n")
                .Append($"    if i % {f % 4 + 2} == 0 {{ continue }}\n")
                .Append("    yield i * 2\n")
                .Append("  }\n")
                .Append($"  count{f - 1}(n - 1, l)\n")
                .Append("}\n\n")
                .Append($"class Walk{f} {{\n")
                .Append($"  var step = {f % 7 + 1}\n")
                .Append("  co fn names(n: int) yields string {\n")
                .Append("    var at = 0\n")
                .Append("    while at < n { yield $\"at {at}\"; at += step }\n")
                .Append("  }\n")
                .Append("}\n\n")
                .Append($"fn use{f}(n: int, l: Log) -> int {{\n")
                .Append("  var total = 0\n")
                .Append($"  for x in start count{f}(n, l) {{\n")
                .Append("    total += x\n")
                .Append("    if total > 1000 { break }\n")
                .Append("  }\n")
                .Append($"  let names = start Walk{f}().names(n)\n")
                .Append("  if let first = names.next() { total += first.byteLength }\n")
                .Append("  for name in names { total += name.byteLength }\n")
                .Append("  return total\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Waits: per function of the file, a class with events and a co fn that waits for them, one that gives a result
    /// after some time, and one that starts the others and waits for them in every way.
    /// </summary>
    public static string GenerateWaits(int lines)
    {
        var text = new StringBuilder("module generated\n\nvar total: int = 0\n\n");
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"class Gate{f} {{\n")
                .Append("  public event opened(by: string, times: int)\n")
                .Append("  public event closed()\n")
                .Append("  var count = 0\n")
                .Append("  public fn open(by: string) { count++; opened(by, count) }\n")
                .Append("  public co fn watch() {\n")
                .Append("    while true {\n")
                .Append("      let o = waitFor(opened)\n")
                .Append("      total += o.by.byteLength + o.times\n")
                .Append($"      if !waitFor(closed, timeout: {f % 5 + 1}) {{ return }}\n")
                .Append("    }\n")
                .Append("  }\n")
                .Append("}\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"co fn load{f}(n: int) -> int {{\n")
                .Append("  for i in 0..n { waitFrame() }\n")
                .Append($"  wait({f % 4}.5)\n")
                .Append($"  waitUntil(() => total > {f % 9})\n")
                .Append($"  return n * {f % 7 + 2}\n")
                .Append("}\n\n")
                .Append($"co fn boss{f}(gate: Gate{f}) {{\n")
                .Append("  start gate.watch()\n")
                .Append($"  let a = start load{f}({f % 6})\n")
                .Append($"  let b = start load{f}(3)\n")
                .Append("  if waitAny(a, b) == 0 { total += a.result ?? 0 }\n")
                .Append("  waitAll(a, b)\n")
                .Append($"  total += waitFor(start load{f}(1), timeout: 2.5) ?? waitFor(b)\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Values of coroutines and events: per function of the file, a class with an event and a method that is a co fn, a
    /// function that subscribes to an event it is given and a co fn that waits for one, and one that starts co lambdas
    /// and functions it is given, and cancels them.
    /// </summary>
    public static string GenerateCoroutineValues(int lines)
    {
        var text = new StringBuilder("module generated\n\nvar total: int = 0\n\n");
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"class Bell{f} {{\n")
                .Append("  public event rung(by: string, times: int)\n")
                .Append("  public fn ring(n: int) { rung(\"me\", n) }\n")
                .Append("  public co fn rest(n: int) -> int { waitFrames(n); return n }\n")
                .Append("}\n\n")
                .Append($"fn follow{f}(source: event(string, int), f: fn(string, int)) {{\n")
                .Append("  source += f\n")
                .Append("  let same = source\n")
                .Append("  same -= f\n")
                .Append("}\n\n")
                .Append($"co fn hear{f}(source: event(by: string, times: int)) -> int {{\n")
                .Append("  let r = waitFor(source)\n")
                .Append($"  return r.times * {f % 7 + 2}\n")
                .Append("}\n\n")
                .Append($"co fn run{f}(job: co fn(int) -> int, n: int) -> int {{\n")
                .Append("  let task = start job(n)\n")
                .Append($"  let other = start co () => {{ waitFrame(); total += n; return n * {f % 5} }}\n")
                .Append("  let first = job(n) + waitFor(other)\n")
                .Append("  task.cancel()\n")
                .Append("  return first\n")
                .Append("}\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn all{f}() {{\n")
                .Append($"  let bell = Bell{f}()\n")
                .Append($"  follow{f}(bell.rung, (by, times) => {{ total += times }})\n")
                .Append($"  let heard = start hear{f}(bell.rung)\n")
                .Append($"  start run{f}(bell.rest, {f % 9})\n")
                .Append($"  start run{f}(co (x: int) => x + {f % 6}, 2)\n")
                .Append("  bell.ring(3)\n")
                .Append("  heard.cancel()\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Modules that import each other: files of some hundred lines, each with constants, variables and functions, that
    /// use those of the one before, by its name, and of another, by imported names. Every fourth pair is a cycle.
    /// </summary>
    public static string[] GenerateModules(int lines)
    {
        var files = new List<string>();
        for (int m = 0, written = 0; written < lines; m++)
        {
            int before = Math.Max(m - 1, 0), other = m / 2;
            var text = new StringBuilder($"module game.part{m}\n\n");
            if (m > 1)
            {
                text.Append($"import game.part{before}\nimport game.part{other}.{{scale0 as by, total as shared, Step as Pace}}\n");
            }

            if (m % 8 == 2)
            {
                text.Append($"import game.part{m + 1} as next\n");
            }

            text.Append($"\nconst Step = {m % 9 + 1}\nvar total: int = {m}\nprivate let limit: float = {m}.5\n\n");
            for (int f = 0; f < 10; f++)
            {
                string part = m > 1 ? $"part{before}." : "";
                text.Append($"fn scale{f}(x: int, by: float = 1.5) -> int => int(float(x) * by) + Step\n\n")
                    .Append(f % 3 == 0 ? "public " : "").Append($"fn run{f}(n: int) -> int {{\n")
                    .Append("  var sum = 0\n")
                    .Append("  for i in 0..n {\n")
                    .Append($"    sum += {part}scale{(f + 1) % 10}(i) * {part}Step\n")
                    .Append(m > 1 ? $"    if sum > {f * 10} {{ sum -= by(i, 2.0) + Pace }}\n" : $"    if sum > {f * 10} {{ sum -= i }}\n")
                    .Append("  }\n")
                    .Append($"  {part}total += sum\n")
                    .Append(m > 1 ? "  return sum + shared" : "  return sum + total").Append(m % 8 == 2 ? $" + next.scale{f}(n)\n" : "\n")
                    .Append("}\n\n");
            }

            files.Add(text.ToString());
            written += CountLines(text);
        }

        if (files.Count % 8 == 3)
        {
            files.Add($"module game.part{files.Count}\nfn none() {{ }}\n");
        }

        return [.. files];
    }

    /// <summary>
    /// Modules that use the types of others: each declares a struct, an enum, an interface and a class that derives from
    /// the one of the module before, and its functions make them, keep them in collections, compare them and match them.
    /// Every fourth pair is a cycle.
    /// </summary>
    public static string[] GenerateModuleTypes(int lines)
    {
        var files = new List<string>();
        for (int m = 0, written = 0; written < lines || files.Count % 8 == 3; m++)
        {
            int before = Math.Max(m - 1, 0), other = m / 2;
            string part = m > 1 ? $"part{before}." : "", spot = m > 1 ? "Spot" : "Point", unit = m > 1 ? "Unit" : "Actor";
            var text = new StringBuilder($"module game.part{m}\n\n");
            if (m > 1)
            {
                text.Append($"import game.part{before}\nimport game.part{other}.{{Point as Spot, Actor as Unit}}\n");
            }

            if (m % 8 == 2)
            {
                text.Append($"import game.part{m + 1} as next\n");
            }

            text.Append("\nstruct Point {\n  var x: int\n  var y: int = 1\n\n  readonly fn sum() -> int => x + y\n}\n\n")
                .Append("enum Order { Stay, Go(to: Point), Say(text: string) }\n\n")
                .Append("interface Scored { fn score() -> int }\n\n")
                .Append(m % 6 > 1 ? $"class Actor: {part}Actor, Scored {{\n" : "class Actor: Scored {\n  var at: Point = Point(1)\n")
                .Append($"  var bonus{m % 6}: int = {m % 9}\n\n")
                .Append(m % 6 > 1 ? "  override fn score() -> int => super.score() + " : "  virtual fn score() -> int => at.x + ").Append($"bonus{m % 6}\n}}\n\n");
            for (int f = 0; f < 8; f++)
            {
                text.Append($"fn order{f}(n: int) -> {part}Order => n % 2 == 0 ? {part}Order.Stay : {part}Order.Go({part}Point(n))\n\n")
                    .Append($"fn run{f}(n: int, who: {unit}) -> int {{\n")
                    .Append($"  let made: {part}Scored = {part}Actor()\n")
                    .Append($"  let spots: List<{spot}> = [{spot}(n), {spot}({f}, 2)]\n")
                    .Append($"  var sum = made.score() + who.score()\n")
                    .Append("  for s in spots { sum += s.sum() }\n")
                    .Append($"  if spots[0] == {spot}(3) {{ sum += 1 }}\n")
                    .Append($"  let kept: any = {part}Point(sum)\n")
                    .Append($"  if kept is {part}Point p {{ sum += p.y }}\n")
                    .Append($"  return sum + match order{f}(n) {{ case .Stay => 0; case .Go(to) => to.x; case .Say(t) => t.byteLength }}").Append(m % 8 == 2 ? $" + next.Point({f}).sum()\n" : "\n")
                    .Append("}\n\n");
            }

            files.Add(text.ToString());
            written += CountLines(text);
        }

        return [.. files];
    }

    /// <summary>
    /// Modules that use the generic code of others: each declares a class with a static field, a struct, a function, an
    /// interface with a default method and an extension, and its functions use those of two others with several types.
    /// Every fourth pair is a cycle.
    /// </summary>
    public static string[] GenerateModuleGenerics(int lines)
    {
        var files = new List<string>();
        for (int m = 0, written = 0; written < lines || files.Count % 8 == 3; m++)
        {
            int before = Math.Max(m - 1, 0), other = m / 2;
            string part = m > 1 ? $"part{before}." : "", pick = m > 1 ? "choose" : "pick";
            var text = new StringBuilder($"module game.part{m}\n\n");
            if (m > 1)
            {
                text.Append($"import game.part{before}\nimport game.part{other}.{{pick as choose}}\n");
            }

            if (m % 8 == 2)
            {
                text.Append($"import game.part{m + 1} as next\n");
            }

            text.Append("\nclass Pool<T> {\n  static var made: int = 0\n  private let free: List<T> = []\n\n")
                .Append("  fn give(x: T) {\n    free.add(x)\n    made += 1\n  }\n\n")
                .Append("  virtual fn first(other: T) -> T => free.length > 0 ? free[0] : other\n}\n\n")
                .Append("struct Pair<A, B> {\n  let a: A\n  let b: B\n}\n\n")
                .Append("interface Sized {\n  readonly fn size() -> int\n  readonly fn twice() -> int => size() * 2\n}\n\n")
                .Append($"struct Block: {part}Sized {{\n  let n: int\n\n  readonly fn size() -> int => n\n}}\n\n")
                .Append("fn pick<T>(xs: List<T>, take: fn(T) -> bool, other: T) -> T {\n  for x in xs { if take(x) { return x } }\n  return other\n}\n\n")
                .Append("fn total<T: Sized>(x: T, n: int) -> int => x.twice() + n\n\n")
                .Append($"extend Block {{\n  readonly fn grown{m}(k: int) -> Block => Block(n + k)\n}}\n\n");
            for (int f = 0; f < 8; f++)
            {
                text.Append($"fn run{f}(n: int, name: string) -> int {{\n")
                    .Append($"  let pool = {part}Pool<int>()\n")
                    .Append($"  let names = {part}Pool<string>()\n")
                    .Append("  pool.give(n)\n  names.give(name)\n")
                    .Append($"  let pair = {part}Pair<int, string>(pool.first({f}), names.first(\"none\"))\n")
                    .Append($"  let found = {pick}([1, {f}, n], x => x > n, 0) + {pick}([name], x => x == pair.b, \"\").byteLength\n")
                    .Append($"  let block = {part}Block(n).grown{(m > 1 ? before : m)}({f})\n")
                    .Append($"  return found + pair.a + block.n + {part}Pool<int>.made{(m > 1 ? "" : " + total(Tile(n), 1)")}")
                    .Append(m % 8 == 2 ? " + next.Pool<int>.made\n" : "\n")
                    .Append("}\n\n");
            }

            text.Append(m > 1 ? $"fn sized(n: int) -> int => {part}total(Block(n), 1)\n" : "struct Tile: Sized {\n  let n: int\n\n  readonly fn size() -> int => n\n}\n");
            files.Add(text.ToString());
            written += CountLines(text);
        }

        return [.. files];
    }

    /// <summary>
    /// Modules that convert by variance objects of others: each declares classes, sources and sinks of them, and tests
    /// and calls those of the module before by what they convert to.
    /// </summary>
    public static string[] GenerateModuleVariance(int lines)
    {
        var files = new List<string>
        {
            "module game.base\n\ninterface Source<out T> {\n  fn get() -> T\n}\n\ninterface Sink<in T> {\n  fn put(x: T) -> int\n}\n\n"
            + "class Creature {\n  let life: int = 1\n}\n\nclass Beast: Creature { }\n",
        };
        for (int m = 0, written = 0; written < lines; m++)
        {
            var text = new StringBuilder($"module game.part{m}\n\nimport game.base.{{Source, Sink, Creature, Beast}}\n").Append(m > 0 ? $"import game.part{m - 1} as before\n\n" : "\n");
            for (int k = 0; k < 4; k++)
            {
                text.Append($"class Orc{k}: Beast {{ }}\n\nclass Nest{k}: Source<Orc{k}> {{\n  fn get() -> Orc{k} => Orc{k}()\n}}\n\n")
                    .Append($"class Cage{k}: Sink<Creature> {{\n  fn put(x: Creature) -> int => x.life + {k}\n}}\n\n")
                    .Append($"fn use{k}(x: any, y: any) -> int {{\n  var found = 0\n  if let s = x as Source<Creature> {{ found = s.get().life }}\n")
                    .Append($"  if let s = y as Sink<Beast> {{ return found + s.put(Orc{k}()) }}\n  return found\n}}\n\n")
                    .Append($"fn run{k}() -> int => use{k}({(m > 0 ? "before." : "")}Nest{k}(), {(m > 0 ? "before." : "")}Cage{k}())\n\n");
            }

            files.Add(text.ToString());
            written += CountLines(text);
        }

        return [.. files];
    }

    /// <summary>
    /// Many files with values given when loading, in groups of four that import each other: per block, a class with static
    /// fields and a static constructor, lists made through a function that takes another, and values that use some
    /// written after them and some of the next module.
    /// </summary>
    public static string[] GenerateInitialValues(int lines)
    {
        var files = new List<string>();
        for (int m = 0, written = 0; written < lines || files.Count % 4 != 0; m++)
        {
            int next = m % 4 == 3 ? m - 3 : m + 1;
            var text = new StringBuilder($"module game.part{m}\n\nimport game.part{next} as next\n\n")
                .Append("fn build(n: int, make: fn(int) -> int) -> List<int> {\n  let made = List<int>()\n  for i in 0..n { made.add(make(i)) }\n  return made\n}\n\n")
                .Append("fn base() -> int => 3\n\n");
            for (int b = 0; b < 10; b++)
            {
                text.Append($"class Table{b} {{\n  static let rows: List<int> = build({b} + 2, i => i * size{b})\n  static var used: int = 0\n")
                    .Append($"  let n: int\n\n  static constructor {{\n    for r in rows {{ used += weigh{b}(r) }}\n  }}\n\n")
                    .Append($"  constructor(n: int) {{\n    this.n = n + Table{b}.used\n  }}\n\n  fn row(i: int) -> int => rows[i % rows.length] + n\n}}\n\n")
                    .Append($"fn weigh{b}(r: int) -> int => r > size{b} ? r - size{b} : r\n\n")
                    .Append($"let table{b}: Table{b} = Table{b}(first{b})\n")
                    .Append($"let first{b}: int = pick{b}(1)\n")
                    .Append($"let size{b}: int = {(b > 0 ? $"size{b - 1}" : "base()")} + 1\n")
                    .Append($"let names{b}: List<string> = [\"a\", \"b\", $\"{{size{b}}}\"]\n")
                    .Append($"let far{b}: int = {(m % 4 == 3 ? $"table{b}.n" : $"next.table{b}.row({b})")} + names{b}.length\n\n")
                    .Append($"fn pick{b}(i: int) -> int => i < Table{b}.rows.length ? Table{b}.rows[i] : 0\n\n");
            }

            files.Add(text.ToString());
            written += CountLines(text);
        }

        return [.. files];
    }

    /// <summary>
    /// Checked arithmetic: per function, a block with a loop of compound assignments, increments and conversions
    /// between sizes, and an expression that is checked alone, inside a try.
    /// </summary>
    public static string GenerateChecked(int lines)
    {
        var text = new StringBuilder("module generated\n\n");
        string[] small = ["u8", "i8", "u16", "i16"];
        string[] wide = ["i32", "u32", "i64", "u64"];
        for (int f = 0; CountLines(text) < lines; f++)
        {
            string s = small[f % 4], w = wide[f / 4 % 4];
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn sum{f}(n: int, start: {w}) -> {w} {{\n")
                .Append("  var total = start\n")
                .Append($"  var steps: {s} = 0\n")
                .Append("  checked {\n")
                .Append("    for i in 0..n {\n")
                .Append($"      let part = {s}(i % 100)\n")
                .Append($"      total += {w}(part) * {f % 7 + 2}\n")
                .Append("      if part > 50 { steps++ }\n")
                .Append($"      total = total * total - {w}(i)\n")
                .Append("    }\n")
                .Append("  }\n")
                .Append($"  try {{ total = checked({w}(f64(total) * 1.5) + {w}(steps)) }}\n")
                .Append("  catch e: OverflowException { return start }\n")
                .Append("  return total\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Generic functions: for each three, one without constraints that is used with numbers, structs and classes, one
    /// with a constraint, a deduced result and a lambda, and a function that calls them.
    /// </summary>
    public static string GenerateGenerics(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec {
              var x: int
              var y: int
            }

            class Item {
              var power = 1
            }

            class Sword: Item {
              var edge = 2
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"fn last{f}<T>(xs: List<T>, other: T, same: bool) -> T {{\n")
                .Append("  var found = other\n")
                .Append("  for x in xs {\n")
                .Append("    if (x == other) == same { found = x }\n")
                .Append("  }\n")
                .Append("  return found\n")
                .Append("}\n\n")
                .Append($"fn best{f}<T, R>(a: T, b: T, f: fn(T) -> R) -> R where T: Item {{\n")
                .Append($"  if a.power > b.power + {f % 7} {{ return f(a) }}\n")
                .Append($"  if b is Sword s {{ return f(b) }}\n")
                .Append("  return f(a)\n")
                .Append("}\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append($"  let number = last{f}([n, 2, {f % 9}], 4, false)\n")
                .Append($"  let item = last{f}([Item(), Item()], Item(), true)\n")
                .Append($"  let sword = last{f}([Sword()], Sword(), false)\n")
                .Append($"  let half = last{f}<f64>([0.5, 1.5], 2.5, false)\n")
                .Append($"  let power = best{f}(item, item, x => x.power + number)\n")
                .Append($"  let edge = best{f}(sword, Sword(), x => x.edge)\n")
                .Append("  return power + edge + int(half)\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Generic types: for each part a class with a constraint, a child of it, a struct, an enum and an interface, and a
    /// function that uses them with numbers, structs and classes.
    /// </summary>
    public static string GenerateGenericTypes(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec {
              var x: int
              var y: int
            }

            class Item {
              var power = 1
            }

            class Sword: Item {
              var edge = 2
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"interface Source{f}<T> {{\n  fn next() -> T\n}}\n\n")
                .Append($"struct Pair{f}<A, B> {{\n  var first: A\n  var second: B\n}}\n\n")
                .Append($"enum Option{f}<T> {{\n  None, Some(value: T)\n")
                .Append("  readonly fn or(other: T) -> T => match this {\n    case .Some(v) => v\n    case .None => other\n  }\n}\n\n")
                .Append($"class Bag{f}<T>: Source{f}<T> {{\n")
                .Append("  let items: List<T> = []\n")
                .Append("  var last: T\n")
                .Append("  constructor(first: T) { last = first }\n")
                .Append("  virtual fn add(x: T) {\n    items.add(x)\n    last = x\n  }\n")
                .Append("  fn next() -> T => last\n")
                .Append($"  fn at(i: int) -> Option{f}<T> {{\n    if i < items.length {{ return .Some(items[i]) }}\n    return .None\n  }}\n")
                .Append("}\n\n")
                .Append($"class Pool{f}<T>: Bag{f}<T> where T: Item, constructor() {{\n")
                .Append("  var made = 0\n")
                .Append("  constructor(): super(T()) { }\n")
                .Append("  override fn add(x: T) {\n    if x.power > made { made += 1 }\n    super.add(x)\n  }\n")
                .Append("  fn make() -> T {\n    made += 1\n    return T()\n  }\n")
                .Append("}\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append($"  let numbers = Bag{f}(n)\n")
                .Append($"  numbers.add({f % 9})\n")
                .Append($"  let points = Bag{f}<Vec>(Vec(n, 1))\n")
                .Append($"  let items = Pool{f}<Item>()\n")
                .Append($"  let swords = Pool{f}<Sword>()\n")
                .Append("  items.add(items.make())\n")
                .Append("  swords.add(swords.make())\n")
                .Append($"  let source: Source{f}<int> = numbers\n")
                .Append($"  let pair = Pair{f}(swords.next(), numbers.at(0).or(3))\n")
                .Append("  return pair.first.edge + pair.second + source.next() + points.last.x + items.made\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Structs and enums that implement interfaces: for each part an interface with a default, a struct, an enum and a
    /// class that implement it, a generic function and a function that calls it with the three and boxes the struct.
    /// </summary>
    public static string GenerateContracts(int lines)
    {
        var text = new StringBuilder("module generated\n\n");
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"interface Target{f} {{\n  prop hp: int {{ get }}\n  fn damage(amount: int)\n  readonly fn isDead() -> bool => hp <= 0\n}}\n\n")
                .Append($"struct Barrel{f}: Target{f} {{\n  var hp: int = {f % 90 + 10}\n  fn damage(amount: int) {{ hp -= amount }}\n}}\n\n")
                .Append($"enum State{f}: Target{f} {{\n  Whole, Broken\n  prop hp: int => this == .Whole ? 1 : 0\n  fn damage(amount: int) {{ this = .Broken }}\n}}\n\n")
                .Append($"class Wall{f}: Target{f} {{\n  var hp = 50\n  fn damage(amount: int) {{ hp -= amount }}\n}}\n\n")
                .Append($"fn blast{f}<T: Target{f}>(ref target: T, amount: int) -> int {{\n  target.damage(amount)\n  if target.isDead() {{ return 0 }}\n  return target.hp\n}}\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append($"  var barrel = Barrel{f}()\n")
                .Append($"  var state = State{f}.Whole\n")
                .Append($"  var wall = Wall{f}()\n")
                .Append($"  let left = blast{f}(ref barrel, n) + blast{f}(ref state, n) + blast{f}(ref wall, n)\n")
                .Append($"  let any = barrel as! Target{f}\n")
                .Append("  any.damage(n)\n")
                .Append($"  if any is Barrel{f} b {{ return b.hp + left }}\n")
                .Append("  return left\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Variance: for each part an interface that gives values and one that receives them, a readonly struct, a class for
    /// each interface, and a function that uses them through other instances and tests for one.
    /// </summary>
    public static string GenerateVariance(int lines)
    {
        var text = new StringBuilder("""
            module generated

            class Item {
              var power = 1
            }

            class Sword: Item {
              var edge = 2
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"interface Source{f}<out T> {{\n  prop last: T {{ get }}\n  fn next() -> T\n  fn each(f: fn(T)) {{ f(next()) }}\n}}\n\n")
                .Append($"interface Sink{f}<in T> {{\n  fn put(item: T)\n}}\n\n")
                .Append($"readonly struct Slot{f}<out T> {{\n  let item: T\n  let count: int\n}}\n\n")
                .Append($"class Forge{f}: Source{f}<Sword> {{\n  var last: Sword = Sword()\n  fn next() -> Sword {{\n    last = Sword()\n    last.edge = {f % 9}\n    return last\n  }}\n}}\n\n")
                .Append($"class Chest{f}: Sink{f}<Item> {{\n  var total = 0\n  fn put(item: Item) {{ total += item.power }}\n}}\n\n")
                .Append($"fn move{f}<T>(from: Source{f}<T>, to: Sink{f}<T>) {{ to.put(from.next()) }}\n\n")
                .Append($"fn power{f}(from: Source{f}<Item>, slot: Slot{f}<Item>) -> int => from.next().power + slot.item.power * slot.count\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append($"  let forge = Forge{f}()\n")
                .Append($"  let chest = Chest{f}()\n")
                .Append($"  let swords: Sink{f}<Sword> = chest\n")
                .Append($"  move{f}(forge, swords)\n")
                .Append($"  let any: Source{f}<Item> = forge\n")
                .Append($"  let left = power{f}(any, Slot{f}(forge.last, n))\n")
                .Append($"  if any is Source{f}<Sword> s {{ return s.last.edge + left + chest.total }}\n")
                .Append("  return left\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Read-only types: for each part a class with a list, an array and a map, whose readonly methods and getters read
    /// them, and functions that take it, a list of them and one of its parts as <c>readonly</c>.
    /// </summary>
    public static string GenerateReadonly(int lines)
    {
        var text = new StringBuilder("""
            module generated

            class Item {
              var power = 1
              var next: Item? = null
              readonly fn total() -> int => power + (next?.power ?? 0)
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"class Bag{f} {{\n  var items: List<Item> = []\n  var costs: int[] = [{f % 9}, 2]\n  var byName: Map<string, Item> = [:]\n  var held = Item()\n")
                .Append("  prop best: Item => held\n  prop size: int => items.length\n")
                .Append("  readonly fn first() -> Item? => items.first\n")
                .Append("  readonly fn weight() -> int {\n    var sum = costs[0]\n    for i in items { sum += i.total() }\n    return sum\n  }\n")
                .Append("  readonly fn find(name: string) -> Item {\n    if let found = byName.get(name) { return found }\n    return held\n  }\n")
                .Append("  fn add(item: Item) { items.add(item) }\n}\n\n")
                .Append($"fn show{f}(b: readonly Bag{f}, extra: readonly Item?) -> int {{\n  let best = b.best\n  var sum = best.power + b.size + b.weight()\n")
                .Append("  if let e = extra { sum += e.total() }\n  for c in b.costs { sum += c }\n  return sum + (b.first() ?? best).power + b.find(\"a\").total()\n}\n\n")
                .Append($"fn all{f}(bags: readonly List<Bag{f}>, costs: readonly Span<int>) -> int {{\n  var sum = costs.length\n  for b in bags {{ sum += show{f}(b, b.held) }}\n  return sum\n}}\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n  let bag = Bag{f}()\n  bag.add(Item())\n  let seen: readonly Bag{f} = bag\n")
                .Append($"  return all{f}([bag], bag.costs) + show{f}(seen, null) + n\n}}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Constants: for each part a class with a list and an array, functions that take it, a list of them and an array as
    /// <c>const</c>, and one that makes constant collections.
    /// </summary>
    public static string GenerateConst(int lines)
    {
        var text = new StringBuilder("""
            module generated

            class Item {
              var power = 1
              readonly fn total() -> int => power
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"class Bag{f} {{\n  var items: List<Item> = []\n  var costs: int[] = [{f % 9}, 2]\n  var held = Item()\n")
                .Append("  prop size: int => items.length\n")
                .Append("  readonly fn weight() -> int {\n    var sum = costs[0]\n    for i in items { sum += i.total() }\n    return sum\n  }\n}\n\n")
                .Append($"fn show{f}(b: const Bag{f}, extra: const Item?) -> int {{\n  let best = b.held\n  var sum = best.power + b.size + b.weight()\n")
                .Append("  if let e = extra { sum += e.total() }\n  for c in b.costs { sum += c }\n  for i in b.items { sum += i.power }\n  return sum\n}\n\n")
                .Append($"fn all{f}(bags: const List<Bag{f}>, costs: const int[]) -> int {{\n  var sum = costs.length\n  for b in bags {{ sum += show{f}(b, b.held) }}\n  return sum\n}}\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n  let costs: const int[] = [{f % 9}, 2, 3]\n  let names: const Map<string, int> = [\"a\": 1, \"b\": {f % 7}]\n")
                .Append($"  let none: const List<Bag{f}> = []\n  return all{f}(none, costs) + names[\"b\"] + n\n}}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Values frozen after they are filled: for each part a class with a list, a function that fills one and freezes it,
    /// and others that take it through a parameter whose constraint is a constant.
    /// </summary>
    public static string GenerateFreeze(int lines)
    {
        var text = new StringBuilder("""
            module generated

            interface Weighed {
              readonly fn weight() -> int
            }

            class Item {
              var power = 1
            }

            fn same<T>(x: T) -> T => x


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"class Bag{f}: Weighed {{\n  public var items: List<Item> = []\n  public var cost = {f % 9}\n")
                .Append("  public readonly fn weight() -> int {\n    var sum = cost\n    for i in items { sum += i.power }\n    return sum\n  }\n}\n\n")
                .Append($"fn total{f}<T: const Weighed>(x: T, times: int) -> int {{\n  var sum = 0\n  for i in 0..times {{ sum += x.weight() }}\n  return sum\n}}\n\n")
                .Append($"fn fill{f}(n: int) -> const Bag{f} {{\n  let bag = Bag{f}()\n  for i in 0..n {{ bag.items.add(Item()) }}\n  return freeze(bag)\n}}\n\n")
                .Append($"fn copy{f}(bag: Bag{f}) -> const Bag{f} => freeze(bag)\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n  let bag = fill{f}(n)\n  return total{f}(bag, 2) + total{f}(copy{f}(Bag{f}()), 3)\n}}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Types that are only read: for each part a readonly class and a readonly enum with <c>out T</c>, a class that can
    /// change with it, and functions that take them, and a list, through instances of the parent class.
    /// </summary>
    public static string GenerateReadonlyTypes(int lines)
    {
        var text = new StringBuilder("""
            module generated

            class Item {
              var power = 1
            }

            class Sword: Item {
              var edge = 2
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"readonly class Card{f}<out T> {{\n  let item: T\n  let all: List<T>\n  constructor(item: T, all: List<T>) {{\n    this.item = item\n    this.all = all\n  }}\n  fn best() -> readonly T => item\n  fn count() -> int => all.length + {f % 7}\n}}\n\n")
                .Append($"readonly enum Found{f}<out T> {{\n  Some(item: T)\n  None\n}}\n\n")
                .Append($"class Bag{f}<out T> {{\n  var held: T\n  constructor(held: T) {{ this.held = held }}\n  readonly fn get() -> T => held\n  fn put(item: T) {{ held = item }}\n}}\n\n")
                .Append($"fn power{f}(card: Card{f}<Item>, found: Found{f}<Item>) -> int {{\n  let more = match found {{\n    case .Some(i) => i.power\n    case .None => 0\n  }}\n  return card.best().power + card.item.power + card.count() + more\n}}\n\n")
                .Append($"fn weigh{f}(bag: readonly Bag{f}<Item>, items: readonly List<Item>) -> int {{\n  var sum = bag.get().power + bag.held.power\n  for i in items {{ sum += i.power }}\n  return bag is Bag{f}<Sword> s ? sum + s.held.edge : sum\n}}\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n  let swords: List<Sword> = [Sword()]\n  let bag = Bag{f}(swords[0])\n  bag.put(Sword())\n")
                .Append($"  return power{f}(Card{f}(swords[0], swords), Found{f}<Sword>.Some(swords[0])) + weigh{f}(bag, swords) + n\n}}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Operators of types, or with <paramref name="asFunctions"/> the same file with calls of static functions instead:
    /// for each part a struct with operators, a step and conversions, and functions that use them.
    /// </summary>
    public static string GenerateOperators(int lines, bool asFunctions = false)
    {
        var text = new StringBuilder("module generated\n\n");
        for (int f = 0; CountLines(text) < lines; f++)
        {
            string v = $"Vec{f}", a = $"Angle{f}";
            text.Append($"struct {v} {{\n  let x: float\n  let y: float\n")
                .Append($"  {Name("+", "add")}(a: {v}, b: {v}) -> {v} => {v}(a.x + b.x, a.y + b.y)\n")
                .Append($"  {Name("-", "sub")}(a: {v}, b: {v}) -> {v} => {v}(a.x - b.x, a.y - b.y)\n")
                .Append($"  {Name("*", "scale")}(a: {v}, k: float) -> {v} => {v}(a.x * k, a.y * k)\n")
                .Append($"  {Name("-", "negate")}(a: {v}) -> {v} => {v}(-a.x, -a.y)\n")
                .Append($"  {Name("++", "next")}(a: {v}) -> {v} => {v}(a.x + 1.0, a.y)\n}}\n\n")
                .Append($"struct {a} {{\n  let radians: float\n")
                .Append(asFunctions ? $"  static fn toFloat(a: {a}) -> float => a.radians\n  static fn toVec(a: {a}) -> {v} => {v}(a.radians, 0.0)\n}}\n\n"
                    : $"  implicit operator float(a: {a}) => a.radians\n  operator {v}(a: {a}) => {v}(a.radians, 0.0)\n}}\n\n")
                .Append($"fn half{f}(x: float) -> float => x / 2.0\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n  let step = {v}({f % 9}.0, 2.0)\n  let turn = {a}({f % 5}.0)\n  var at = {v}(0.0, 0.0)\n")
                .Append(asFunctions
                    ? $"  for i in 0..n {{\n    at = {v}.add(at, {v}.scale(step, 0.5))\n    at = {v}.next(at)\n    at = {v}.sub(at, {a}.toVec(turn))\n  }}\n"
                    : $"  for i in 0..n {{\n    at += step * 0.5\n    at++\n    at -= {v}(turn)\n  }}\n")
                .Append(asFunctions
                    ? $"  let back = {v}.negate({v}.add(at, step))\n  return int(back.x + half{f}({a}.toFloat(turn)))\n}}\n\n"
                    : $"  let back = -(at + step)\n  return int(back.x + half{f}(turn))\n}}\n\n");
        }

        return text.ToString();

        string Name(string op, string function) => asFunctions ? "static fn " + function : "operator " + op;
    }

    /// <summary>
    /// Equality: for each part a struct, an enum with data and a class with its own <c>equals</c>, and functions that
    /// compare them, hash them and use them as keys.
    /// </summary>
    public static string GenerateEquality(int lines)
    {
        var text = new StringBuilder("module generated\n\n");
        for (int f = 0; CountLines(text) < lines; f++)
        {
            string cell = $"Cell{f}", order = $"Order{f}", item = $"Item{f}";
            text.Append($"struct {cell} {{\n  let x: int\n  let y: int\n}}\n\n")
                .Append($"enum {order} {{\n  Wait\n  Go(to: {cell})\n  Say(text: string, times: int)\n}}\n\n")
                .Append($"class {item} {{\n  let id: int\n  let at: {cell}\n\n  constructor(id: int, at: {cell}) {{\n    this.id = id\n    this.at = at\n  }}\n\n")
                .Append($"  override fn equals(other: {item}) -> bool => id == other.id && at == other.at\n  override fn hash() -> int => id * 31 + at.hash()\n}}\n\n")
                .Append($"fn same{f}(a: {order}, b: {order}, c: {item}?, d: {item}?) -> bool {{\n  if a == b {{\n    return true\n  }}\n\n  return c != d\n}}\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n  let seen: Map<{cell}, int> = Map()\n  let items: Set<{item}> = Set()\n")
                .Append($"  for i in 0..n {{\n    let at = {cell}(i % {f % 7 + 2}, i % 3)\n    seen[at] = (seen.get(at) ?? 0) + 1\n    items.add({item}(i % 5, at))\n  }}\n\n")
                .Append($"  let last = {cell}(1, 2)\n  if same{f}(.Go(last), .Go({cell}(n, 2)), null, {item}(n, last)) {{\n    return seen.length\n  }}\n\n  return items.length + (n, last).hash()\n}}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Text and order: for each part a struct, an enum with data and classes with and without their own
    /// <c>toString()</c>, all interpolated, and a type with an order that generic code sorts.
    /// </summary>
    public static string GenerateText(int lines)
    {
        var text = new StringBuilder("""
            module generated

            fn largest<T: Comparable<T>>(items: List<T>) -> T {
              var best = items[0]
              for item in items {
                if item > best { best = item }
              }

              return best
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            string cell = $"Cell{f}", order = $"Order{f}", item = $"Item{f}";
            text.Append($"struct {cell}: Comparable<{cell}> {{\n  let x: int\n  let y: float\n\n  fn compareTo(other: {cell}) -> int => x - other.x\n}}\n\n")
                .Append($"enum {order} {{\n  Wait\n  Go(to: {cell})\n  Say(text: string, times: int)\n}}\n\n")
                .Append($"class {item} {{\n  let id: int\n\n  constructor(id: int) {{\n    this.id = id\n  }}\n}}\n\n")
                .Append($"class Named{f}: {item} {{\n  constructor(id: int): super(id) {{ }}\n\n  override fn toString() -> string => $\"#{{id}}\"\n}}\n\n")
                .Append($"fn use{f}(n: int, item: {item}?) -> int {{\n  let cells = [{cell}(n, 1.5), {cell}({f % 7}, 2.5)]\n")
                .Append($"  let best = largest(cells)\n  let go: {order} = .Go(best)\n  var text = $\"{{best}} {{go}} {{item}}\"\n")
                .Append($"  if cells[0] < cells[1] || n.compareTo({f % 5}) > 0 {{\n    text += Named{f}(n).toString()\n  }}\n\n")
                .Append("  return text.byteLength + largest([n, 2, 3])\n}\n\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Extensions: for each part a struct, a class and a generic class, with methods, properties, an indexer, a
    /// static function and a conversion that extensions add, or that the types have themselves.
    /// </summary>
    public static string GenerateExtensions(int lines, bool asMembers = false)
    {
        var text = new StringBuilder("module generated\n\n");
        for (int f = 0; CountLines(text) < lines; f++)
        {
            string vec = $"Vec{f}", unit = $"Unit{f}", bag = $"Bag{f}";
            text.Append($"struct {vec} {{\n  public var x: int\n  public var y: int\n")
                .Append(Added(vec, $"  readonly fn sum() -> int => x + y * {f % 7}\n  fn move(by: int) {{\n    x += by\n    y -= by\n  }}\n  prop this[i: int]: int {{\n    get => i == 0 ? x : y\n    set {{ if i == 0 {{ x = value }} else {{ y = value }} }}\n  }}\n  operator int(v: {vec}) => v.x\n"))
                .Append($"class {unit} {{\n  public var hp: int\n  public let max: int\n\n  public constructor(hp: int, max: int) {{\n    this.hp = hp\n    this.max = max\n  }}\n")
                .Append(Added(unit, $"  prop isHurt: bool => hp < max / 2\n  prop half: int {{\n    get => hp / 2\n    set => hp = value * 2\n  }}\n  fn heal(n: int) -> int {{\n    hp += n\n    return hp\n  }}\n  static fn full(n: int) -> {unit} => {unit}(n, n)\n"))
                .Append($"class {bag}<T> {{\n  public var items: List<T> = []\n\n  public fn put(x: T) {{ items.add(x) }}\n")
                .Append(Added($"{bag}<T>", "  prop size: int => items.length\n  fn putTwice(x: T) {\n    put(x)\n    this.put(x)\n  }\n"))
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n  var v = {vec}(n, {f % 5})\n  v.move(3)\n  v[1] += v.sum()\n  let u = {unit}.full(n)\n  u.half -= 2\n")
                .Append($"  let bag = {bag}<int>()\n  bag.putTwice(int(v))\n  return u.isHurt ? u.heal(v[0]) : bag.size\n}}\n\n");
        }

        return text.ToString();

        string Added(string type, string members) => asMembers ? $"\n{members}}}\n\n" : $"}}\n\nextend {type} {{\n{members}}}\n\n";
    }

    /// <summary>
    /// Attributes: for each part a class, an enum and two functions with some of the language and some of the program, or
    /// the same without them. With <paramref name="reflects"/>, another function finds the attributes of the fields.
    /// </summary>
    public static string GenerateAttributes(int lines, bool without = false, bool reflects = false)
    {
        var text = new StringBuilder("""
            module generated

            enum Mode { Slow, Fast }

            [Usage(.Field | .Property)]
            class Range: Attribute { constructor(min: float, max: float = 1.0) { } }

            [Usage(.Type, many: true)]
            class Author: Attribute { constructor(name: string, tags: List<string>) { } }

            class Tuned: Attribute { constructor(level: int, mode: Mode = .Slow) { } }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"{Put($"Serializable, Author(\"dev{f % 40}\", [\"core\", \"units\"])")}\nclass Unit{f} {{\n  {Put($"Range(0, {f % 90 + 10})")} public var hp: float = 5\n  {Put($"FormerlyNamed(\"power{f}\")")} public var strength: int = {f % 9}\n")
                .Append($"  {Put("NonSerialized")} var cache: int = 0\n\n  {Put($"Tuned({f % 30}, .Fast)")}\n  fn hit(n: int) -> int {{\n    strength -= n\n    return strength\n  }}\n}}\n\n")
                .Append($"{Put("Serializable")}\nenum Kind{f} {{ {Put("FormerlyNamed(\"First\")")} One, Two }}\n\n")
                .Append($"{Put("MustUse")}\nfn next{f}(n: int) -> int => n * {f % 7}\n\n{Put("Obsolete(\"use the other\")")}\npublic fn old{f}(n: int) -> int => n\n\n")
                .Append($"{Put("Test")}\nfn use{f}(n: int) -> int {{\n  let u = Unit{f}()\n  let kind = n > 3 ? Kind{f}.One : Kind{f}.Two\n  return kind == .One ? u.hit(n) + next{f}(n) : u.strength\n}}\n\n");
            if (reflects)
            {
                text.Append($"fn look{f}(u: Unit{f}) -> int {{\n  var found = 0\n  for f in typeof(u).fields {{\n    if f.attribute<Range>() != null {{ found += 1 }}\n  }}\n  return found\n}}\n\n");
            }
        }

        return text.ToString();

        string Put(string attributes) => without ? "" : $"[{attributes}]";
    }

    /// <summary>
    /// The type <c>any</c>: values of many types stored in it, found again with <c>is</c>, <c>as</c> and <c>match</c>, and
    /// compared, also with an <c>equals(other: any)</c> of a struct.
    /// </summary>
    public static string GenerateAny(int lines)
    {
        var text = new StringBuilder("module generated\n\n");
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"struct Meters{f} {{\n  public var v: int\n\n  public fn equals(other: any) -> bool {{\n    if other is int n {{ return n == v }}\n    return other is Meters{f} m && m.v == v\n  }}\n\n  public fn hash() -> int => v\n}}\n\n")
                .Append($"class Unit{f} {{\n  public var tag: any = {f} as! any\n  public var extra: any? = null\n}}\n\n")
                .Append($"fn kind{f}(x: any) -> int => match x {{\n  case is int n => n\n  case is string s => s.byteLength\n  case is Meters{f} m => m.v\n  case is Unit{f} => {f % 9}\n  case _ => -1\n}}\n\n")
                .Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n  let u = Unit{f}()\n  u.extra = u\n  u.tag = Meters{f}(n) as! any\n")
                .Append($"  var sum = kind{f}(n as! any) + kind{f}(\"k{f % 11}\") + kind{f}(u.tag) + kind{f}(u)\n")
                .Append($"  if u.tag == n {{ sum += 1 }}\n  if Meters{f}(n) == {f % 5} {{ sum += 2 }}\n  if let m = u.tag as Meters{f} {{ sum += m.v }}\n")
                .Append("  return sum + (u.extra == u ? 1 : 0)\n}\n\n");
        }

        return text.ToString();
    }

    public static string GenerateMaps(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec {
              var x: int
              var y: int
            }

            class Item {
              var power = 1
            }

            var table: Map<string, int> = ["a": 1, "b": 2]

            fn total(m: Map<int, int>) -> int {
              var sum = 0
              for (k, v) in m { sum += k * v }
              return sum
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append(f % 3 == 0 ? "public " : "").Append($"fn use{f}(n: int) -> int {{\n")
                .Append("  let counts = Map<int, int>()\n")
                .Append($"  for i in 0..n + {f % 7} {{ counts[i % 5] = (counts.get(i % 5) ?? 0) + 1 }}\n")
                .Append($"  let points = [{f + 3}: Vec({f}, 1), 2: Vec(2, {f % 5})]\n")
                .Append("  let items: Map<string, Item> = [\"x\": Item(), \"y\": Item()]\n")
                .Append($"  points[2].x += points[{f + 3}].y\n")
                .Append("  counts[n % 5] += 1\n")
                .Append($"  items[\"{(f % 2 == 0 ? "x" : "y")}\"].power += n\n")
                .Append($"  table[\"a\"] = counts.get(0) ?? 0\n")
                .Append($"  let seen: Set<int> = [{f}, n]\n")
                .Append("  var sum = total(counts) + (counts.remove(1) ?? 0) + seen.length\n")
                .Append("  for (_, p) in points { sum += p.x }\n")
                .Append("  if items.containsKey(\"y\") { items.remove(\"y\") }\n")
                .Append("  return sum + items[\"x\"].power + points.length\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    public static string GenerateNullables(int lines)
    {
        var text = new StringBuilder("""
            module generated

            struct Vec {
              var x: int
              var y: int
            }

            enum Side { Left, Right }

            class Base {
              var raw = 1
              var best: int? = null
              var at: Vec? = null
              virtual prop power: int { get => raw * 2 set { raw = value } }
              prop cached: int? { get => best set { best = value } }
              prop this[i: int]: int { get => raw + i set { raw = value - i } }
              prop this[s: Side]: int { get => s == .Left ? raw : -raw set { raw = value } }
            }

            class Hero : Base {
              override prop power: int { get => super.power + 1 set { super.power = value } }
            }

            var record: int? = null

            fn find(n: int) -> int? => n % 3 == 0 ? null : n
            fn place(n: int) -> Vec? => n % 2 == 0 ? Vec(n, n + 1) : null


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            text.Append($"fn use{f}(hero: Hero, n: int) -> int {{\n")
                .Append($"  let a = find(n + {f % 7})\n")
                .Append("  var total = a ?? 0\n")
                .Append("  if a != null { total += a }\n")
                .Append($"  if let v = place(n + {f % 5}) {{ total += v.x * v.y }}\n")
                .Append("  hero.at = place(n)\n")
                .Append("  total += hero.at?.y ?? 1\n")
                .Append($"  hero.cached ??= {f % 11}\n")
                .Append("  total += hero.cached!\n")
                .Append($"  if a == {f % 4} {{ total -= 1 }}\n")
                .Append("  hero[1] = total\n")
                .Append("  hero[Side.Right] = hero[0] + hero.power\n")
                .Append("  record = record == null ? total : null\n")
                .Append("  return total + (record ?? 0)\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    public static string GenerateProperties(int lines)
    {
        var text = new StringBuilder("""
            module generated

            interface Named {
              prop id: int { get }
            }

            class Part : Named {
              var raw = 0
              weak var owner: Part? = null
              public prop id: int { get; private set } = 0
              prop hp: int {
                get => field
                set { field = value < 0 ? 0 : value }
              } = 100
              prop isDead: bool => hp == 0
              virtual prop power: int { get => raw * 2 set { raw = value } }
              prop this[i: int]: int {
                get => i == 0 ? raw : hp
                set { if i == 0 { raw = value } else { hp = value } }
              }
              static prop made: int { get; set } = 0
              static constructor { made = 1 }
              constructor(id: int) { this.id = id; Part.made += 1 }
            }


            """);
        for (int f = 0; CountLines(text) < lines; f++)
        {
            if (f % 4 == 0)
            {
                text.Append($"class Kind{f} : Part {{\n")
                    .Append($"  prop rage: int {{ get; set }} = {f % 9}\n")
                    .Append($"  constructor(id: int) : super(id + {f % 5}) {{ }}\n")
                    .Append($"  override prop power: int => rage + {f % 3}\n")
                    .Append("}\n\n");
            }

            int kind = f / 4 * 4;
            text.Append($"fn use{f}(part: Part, named: Named) -> int {{\n")
                .Append($"  var total = named.id + {f % 7}\n")
                .Append("  part.hp -= total\n")
                .Append("  part.hp++\n")
                .Append($"  part[0] = part[1] + {f % 11}\n")
                .Append("  part[1] += 2\n")
                .Append("  part.power = part.power + total\n")
                .Append($"  let made = Kind{kind}({f % 13})\n")
                .Append("  made.rage += part.id\n")
                .Append("  made.owner = part\n")
                .Append("  if let o = made.owner { total += o.hp }\n")
                .Append("  if part.isDead { total += 1 }\n")
                .Append("  return total + made.power + Part.made\n")
                .Append("}\n\n");
        }

        return text.ToString();
    }

    private static int CountLines(StringBuilder text)
    {
        int lines = 0;
        foreach (ReadOnlyMemory<char> chunk in text.GetChunks())
        {
            lines += chunk.Span.Count('\n');
        }

        return lines;
    }
}

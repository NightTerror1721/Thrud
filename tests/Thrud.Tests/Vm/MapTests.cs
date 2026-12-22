using Thrud.Runtime;
using Xunit;

namespace Thrud.Tests.Vm;

/// <summary>Maps that wrong bytecode has written: the functions must see it, and never leave the arrays.</summary>
public sealed class MapTests
{
    private const string Source = """
        class Map {
          entries: ref
          buckets: ref
          count: i32
          used: i32
          version: i32
        }
        class Other {
          entries: ref
        }
        array Ints = i32
        struct I32 {
          next: i32
          hash: i32
          key: i32
        }
        array I32s = I32
        struct I64 {
          next: i32
          hash: i32
          key: i64
        }
        array I64s = I64
        struct TEXT {
          next: i32
          hash: i32
          key: ref
        }
        array TEXTs = TEXT
        public fn find_i32(link: i32, bucket: i32, used: i32, places: i32, key: i32) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, I32s
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, I32.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.find
          Ret1 w0
        }
        public fn at_i32(link: i32, bucket: i32, used: i32, places: i32, key: i32) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, I32s
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, I32.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.at
          Ret1 w0
        }
        public fn insert_i32(link: i32, bucket: i32, used: i32, places: i32, key: i32) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, I32s
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, I32.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.insert
          Ret1 w0
        }
        public fn add_i32(link: i32, bucket: i32, used: i32, places: i32, key: i32) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, I32s
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, I32.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.add
          Ret1 w0
        }
        public fn find_i64(link: i32, bucket: i32, used: i32, places: i32, key: i64) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, I64s
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, I64.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.find
          Ret1 w0
        }
        public fn at_i64(link: i32, bucket: i32, used: i32, places: i32, key: i64) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, I64s
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, I64.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.at
          Ret1 w0
        }
        public fn insert_i64(link: i32, bucket: i32, used: i32, places: i32, key: i64) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, I64s
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, I64.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.insert
          Ret1 w0
        }
        public fn add_i64(link: i32, bucket: i32, used: i32, places: i32, key: i64) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, I64s
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, I64.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.add
          Ret1 w0
        }
        public fn find_text(link: i32, bucket: i32, used: i32, places: i32, key: ref) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, TEXTs
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, TEXT.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.find_ref
          Ret1 w0
        }
        public fn at_text(link: i32, bucket: i32, used: i32, places: i32, key: ref) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, TEXTs
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, TEXT.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.at_ref
          Ret1 w0
        }
        public fn insert_text(link: i32, bucket: i32, used: i32, places: i32, key: ref) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, TEXTs
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, TEXT.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.insert_ref
          Ret1 w0
        }
        public fn add_text(link: i32, bucket: i32, used: i32, places: i32, key: ref) -> (i32) {
          strong m, a, b
          var i, n, e
          New m, Map
          LoadK32 n, 4
          NewArray a, n, TEXTs
          StFldRef a, m, Map.entries
          NewArray b, places, Ints
          LoadK32 i, 0
          JmpLeS32 places, i, linked
        fill:
          StElem32 bucket, b, i
          AddK32 i, i, 1
          JmpLtS32 i, places, fill
        linked:
          StFldRef b, m, Map.buckets
          StFld32 used, m, Map.used
          StFld32 used, m, Map.count
          LoadK32 i, 0
          ElemPtr e, a, i, 16
          StInd32 link, e, TEXT.next
          Mov w0, m
          Mov w1, key
          CallIntrinsic w0, map.add_ref
          Ret1 w0
        }
        public fn wrong(isNull: bool) -> (i32) {
          strong o
          JmpIf isNull, call
          New o, Other
        call:
          Mov w0, o
          LoadK32 w1, 1
          CallIntrinsic w0, map.find
          Ret1 w0
        }
        public fn empty() -> (i32) {
          strong m
          New m, Map
          Mov w0, m
          LoadK32 w1, 1
          CallIntrinsic w0, map.find
          Ret1 w0
        }
        """;

    public static TheoryData<string, string> Functions
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (string key in (string[])["i32", "i64", "text"])
            {
                foreach (string function in (string[])["find", "at", "insert", "add"])
                {
                    data.Add(function, key);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Functions))]
    public void WrongChainsFail(string function, string key)
    {
        using var script = new Script(Source);
        ulong value = key == "text" ? script.Instance.CreateString("a key") : 5;
        string name = $"{function}_{key}";

        // The entry leads to itself, to a place that is not used, and out of the array. Then, the bucket does.
        script.Fails("IndexOutOfRangeException", name, 1, 1, 1, 4, value);
        script.Fails("IndexOutOfRangeException", name, 2, 1, 1, 4, value);
        script.Fails("IndexOutOfRangeException", name, int.MaxValue, 1, 1, 4, value);
        script.Fails("IndexOutOfRangeException", name, 0, 2, 1, 4, value);
        script.Fails("IndexOutOfRangeException", name, 0, 1, 5, 4, value);
        script.Fails("IndexOutOfRangeException", name, 0, 1, uint.MaxValue, 4, value);
        script.Fails("InvalidCastException", name, 0, 1, 1, 3, value);
        script.Fails("InvalidCastException", name, 0, 1, 1, 0, value);
        foreach (ulong end in (ulong[])[0, uint.MaxValue, 0x8000_0000, unchecked((uint)-5)])
        {
            // A negative link ends the chain, whatever it is.
            if (function == "at")
            {
                script.Fails("KeyNotFoundException", name, end, 1, 1, 4, value);
            }
            else
            {
                Assert.Equal(function == "find" ? uint.MaxValue : 1u, (uint)script.Call(name, end, 1, 1, 4, value));
            }
        }

        if (key == "text")
        {
            script.Instance.Release(value);
        }
    }

    [Fact]
    public void WrongObjectsFail()
    {
        using var script = new Script(Source);
        script.Fails("InvalidCastException", "wrong", 0);
        script.Fails("NullReferenceException", "wrong", 1);
        script.Fails("NullReferenceException", "empty");
    }
}

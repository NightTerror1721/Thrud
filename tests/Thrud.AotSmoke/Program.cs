using System.Runtime.CompilerServices;
using Thrud.Compiler.Assembly;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;

if (RuntimeFeature.IsDynamicCodeSupported)
{
    Console.Error.WriteLine("This program must be published with NativeAOT.");
    return 2;
}

// Goes through the assembler, the verifier, the linker, calls, the heap, strings, exceptions and the host.
const string Script = """
    module smoke
    import host game.add(i32, i32) -> (i32)
    class Node {
      next: ref
      name: ref
    }
    public fn run(n: i32) -> (i32) {
      strong head, node, name, e
      var i, total
      LoadK32 i, 0
    build:
      Mov w0, i
      CallIntrinsic w0, string.from_i32
      RefMove name, w0
      New node, Node
      StFldRef name, node, Node.name
      StFldRef head, node, Node.next
      RefMove head, node
      AddK32 i, i, 1
      JmpLtS32 i, n, build
      LoadK32 total, 0
    walk:
      LdFldRefB w0, head, Node.name
      ArrayLen w0, w0
      Mov w1, total
      CallHost w0, add
      Mov total, w0
      LdFldRef head, head, Node.next
      JmpIfNotNull head, walk
    start:
      LoadK32 i, 0
      DivS32 i, total, i
    end:
      Ret1 i
    handler:
      Ret1 total
      try start..end catch any -> handler, e
    }
    """;

unsafe
{
    var runtime = new ThrudRuntime();
    runtime.Register("game", "add", "(i32, i32) -> (i32)", &Add);
    using Instance instance = runtime.CreateInstance();
    using ThrudModule module = Assembler.Assemble(Script);
    Status status = instance.Load(module);
    Span<ulong> results = stackalloc ulong[1];
    if (status == Status.Ok)
    {
        status = instance.Invoke(instance.GetFunction("smoke", "run"), [1000], results);
    }

    // Digits of the numbers from 0 to 999.
    Console.WriteLine($"NativeAOT: {status}, {results[0]}");
    return status == Status.Ok && results[0] == 2890 ? 0 : 1;

    static Status Add(HostContext* context, ulong* window)
    {
        window[0] = (uint)((int)window[0] + (int)window[1]);
        return Status.Ok;
    }
}

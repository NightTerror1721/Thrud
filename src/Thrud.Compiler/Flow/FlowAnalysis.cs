using System.Buffers;
using Thrud.Compiler.Binding;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Lowering;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Text;

namespace Thrud.Compiler.Flow;

/// <summary>
/// Checks a lowered function on its control-flow graph: locals and <c>out</c> parameters are read only after
/// they have a value on every path, a <c>let</c> gets its value once, every path of a function with a result
/// returns, <c>out</c> parameters and the fields of a constructor have values when it returns, and code that
/// can never run is reported. A struct or a tuple has one bit per register, so its fields are tracked apart.
/// </summary>
public sealed class FlowAnalysis
{
    private readonly ControlFlowGraph _graph;
    private readonly DiagnosticBag _diagnostics;
    private readonly SourceText _source;
    private readonly FunctionSymbol? _function;
    private readonly List<LocalSymbol> _locals = [];
    private readonly List<ParameterSymbol> _outs = [];

    /// <summary>The <c>this</c> of a class constructor, whose fields are tracked like the parts of a struct.</summary>
    private readonly ParameterSymbol? _self;
    private HashSet<object>? _reported;
    private int _bits;
    private int _words;
    private bool _report;

    private FlowAnalysis(ControlFlowGraph graph, DiagnosticBag diagnostics, SourceText source, FunctionSymbol? function)
    {
        _graph = graph;
        _diagnostics = diagnostics;
        _source = source;
        _function = function;
        _self = function is { IsClassConstructor: true } ? function.This : null;
    }

    /// <summary>
    /// The state at one point, as two bit sets over the locals: which surely have a value, and which may have
    /// one. Both live in one span, assigned first.
    /// </summary>
    private readonly ref struct State(Span<ulong> bits, int words)
    {
        public readonly Span<ulong> Assigned = bits[..words];
        public readonly Span<ulong> Maybe = bits.Slice(words, words);

        public bool IsAssigned(int index) => (Assigned[index >> 6] & (1UL << index)) != 0;

        public bool IsMaybe(int index) => (Maybe[index >> 6] & (1UL << index)) != 0;

        /// <summary>The first bit of the range that may have no value, or -1 if all have one.</summary>
        public int FirstUnassigned(int start, int count)
        {
            for (int i = start; i < start + count; i++)
            {
                if (!IsAssigned(i))
                {
                    return i;
                }
            }

            return -1;
        }

        public bool AnyMaybe(int start, int count)
        {
            for (int i = start; i < start + count; i++)
            {
                if (IsMaybe(i))
                {
                    return true;
                }
            }

            return false;
        }

        public void SetRange(int start, int count, bool value)
        {
            for (int i = start; i < start + count; i++)
            {
                Set(i, value);
            }
        }

        public void Set(int index, bool value)
        {
            ulong bit = 1UL << index;
            if (value)
            {
                Assigned[index >> 6] |= bit;
                Maybe[index >> 6] |= bit;
            }
            else
            {
                Assigned[index >> 6] &= ~bit;
                Maybe[index >> 6] &= ~bit;
            }
        }
    }

    /// <summary>
    /// Checks the function, and gives it without the code that cannot run, such as the copy of a cleanup for the
    /// end of a block that always returns: the same function when it has none.
    /// </summary>
    public static LoweredFunction Analyze(LoweredFunction function, DiagnosticBag diagnostics, SourceText source)
    {
        ControlFlowGraph graph = ControlFlowGraph.Build(function.Statements);
        var analysis = new FlowAnalysis(graph, diagnostics, source, function.Function);
        analysis.CollectLocals();
        analysis.Run();
        analysis.ReportUnreachable();
        if (function.Function is { ReturnType.IsVoid: false, ReturnType.IsError: false } symbol && FallsOffEnd(graph))
        {
            diagnostics.Add(Codes.MissingReturn, source, symbol.Location, symbol.Name);
        }

        return WithoutUnreachable(function, graph);
    }

    /// <summary>
    /// The function without the statements of the blocks that cannot be reached. The marks of regions stay, since
    /// they open and close in pairs, and so do the labels where handlers start, which the regions name. What keeps
    /// the array of a span also stays: a block that ends with a return has it after it, and the array needs its
    /// register up to that place.
    /// </summary>
    private static LoweredFunction WithoutUnreachable(LoweredFunction function, ControlFlowGraph graph)
    {
        IReadOnlyList<BoundStatement> statements = function.Statements;
        List<BoundStatement>? kept = null;
        HashSet<LabelSymbol>? handlers = null;
        foreach (BasicBlock block in graph.Blocks)
        {
            if (block.IsReachable)
            {
                if (kept is not null)
                {
                    for (int i = block.Start; i < block.End; i++)
                    {
                        kept.Add(statements[i]);
                    }
                }

                continue;
            }

            for (int i = block.Start; i < block.End; i++)
            {
                if (statements[i] is BoundRegionStart or BoundRegionEnd or BoundKeepAlive
                    || (statements[i] is BoundLabelStatement { Label: var label } && (handlers ??= HandlerLabels(statements)).Contains(label)))
                {
                    kept?.Add(statements[i]);
                }
                else if (kept is null)
                {
                    kept = new List<BoundStatement>(statements.Count);
                    for (int j = 0; j < i; j++)
                    {
                        kept.Add(statements[j]);
                    }
                }
            }
        }

        return kept is null ? function : new LoweredFunction(function.Function, kept);
    }

    private static HashSet<LabelSymbol> HandlerLabels(IReadOnlyList<BoundStatement> statements)
    {
        var labels = new HashSet<LabelSymbol>();
        foreach (BoundStatement statement in statements)
        {
            if (statement is BoundRegionStart start)
            {
                foreach (ExceptionHandler handler in start.Region.Handlers)
                {
                    labels.Add(handler.Target);
                }
            }
        }

        return labels;
    }

    private static bool FallsOffEnd(ControlFlowGraph graph)
    {
        foreach (BasicBlock block in graph.Blocks)
        {
            if (block.IsReachable && block.FallsOffEnd)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The bits a variable takes: one per register. A value without registers is not tracked.</summary>
    private int Width(VariableSymbol variable) => TypeOf(variable).Slots;

    /// <summary>The type whose parts the bits of a variable follow: the fields of the object for this in a class constructor.</summary>
    private TypeSymbol TypeOf(VariableSymbol variable) => variable == _self ? _self.Type.Class!.Body : variable.Type;

    private void CollectLocals()
    {
        if (_self is not null && Width(_self) > 0)
        {
            _self.Index = _bits;
            _bits += Width(_self);
        }

        if (_function is not null)
        {
            for (int p = 0; p < _function.Parameters.Count; p++)
            {
                ParameterSymbol parameter = _function.Parameters[p];
                if (parameter.RefKind == RefKind.Out && Width(parameter) > 0)
                {
                    parameter.Index = _bits;
                    _bits += Width(parameter);
                    _outs.Add(parameter);
                }
            }
        }

        foreach (BoundStatement statement in _graph.Statements)
        {
            LocalSymbol? local = statement switch
            {
                BoundLocalDeclaration declaration => declaration.Local,
                BoundCatchEntry entry => entry.Exception,
                _ => null,
            };
            if (local is not null && local.Index < 0 && Width(local) > 0)
            {
                local.Index = _bits;
                _bits += Width(local);
                _locals.Add(local);
            }
        }

        _words = Math.Max(1, (_bits + 63) >> 6);
    }

    /// <summary>The first bit of a tracked variable, or -1.</summary>
    private static int IndexOf(VariableSymbol variable) => variable switch
    {
        LocalSymbol local => local.Index,
        ParameterSymbol parameter => parameter.Index,
        _ => -1,
    };

    /// <summary>
    /// Forward dataflow to the fixed point, then a reporting pass over the final states. The states of every
    /// block live in one array, rented for the function; a function with only a few locals needs one word per set.
    /// </summary>
    private void Run()
    {
        IReadOnlyList<BasicBlock> blocks = _graph.Blocks;
        int stride = 2 * _words;
        ulong[] output = ArrayPool<ulong>.Shared.Rent(blocks.Count * stride);
        try
        {
            for (int i = 0; i < blocks.Count; i++)
            {
                Span<ulong> row = output.AsSpan(i * stride, stride);
                row[.._words].Fill(ulong.MaxValue);
                row[_words..].Clear();
            }

            Span<ulong> current = stride <= 64 ? stackalloc ulong[stride] : new ulong[stride];
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (BasicBlock block in blocks)
                {
                    if (!block.IsReachable)
                    {
                        continue;
                    }

                    var state = new State(current, _words);
                    Input(block, output, state);
                    Transfer(block, state);
                    Span<ulong> previous = output.AsSpan(block.Index * stride, stride);
                    if (!current.SequenceEqual(previous))
                    {
                        current.CopyTo(previous);
                        changed = true;
                    }
                }
            }

            _report = true;
            foreach (BasicBlock block in blocks)
            {
                if (block.IsReachable)
                {
                    var state = new State(current, _words);
                    Input(block, output, state);
                    Transfer(block, state);
                }
            }
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(output);
            foreach (LocalSymbol local in _locals)
            {
                local.Index = -1;
            }

            foreach (ParameterSymbol parameter in _outs)
            {
                parameter.Index = -1;
            }
        }
    }

    private void Input(BasicBlock block, ulong[] output, State state)
    {
        state.Maybe.Clear();
        if (block.Index == 0)
        {
            state.Assigned.Clear();
            return;
        }

        state.Assigned.Fill(ulong.MaxValue);
        int stride = 2 * _words;
        foreach (BasicBlock predecessor in block.Predecessors)
        {
            if (predecessor.IsReachable)
            {
                ReadOnlySpan<ulong> row = output.AsSpan(predecessor.Index * stride, stride);
                for (int w = 0; w < _words; w++)
                {
                    state.Assigned[w] &= row[w];
                    state.Maybe[w] |= row[_words + w];
                }
            }
        }

        // A handler: what the region had where it opened, and what any part of it may have given since.
        if (block.Catches is { } sources)
        {
            foreach ((BasicBlock source, bool opensRegion) in sources)
            {
                if (source.IsReachable)
                {
                    ReadOnlySpan<ulong> row = output.AsSpan(source.Index * stride, stride);
                    for (int w = 0; w < _words; w++)
                    {
                        if (opensRegion)
                        {
                            state.Assigned[w] &= row[w];
                        }

                        state.Maybe[w] |= row[_words + w];
                    }
                }
            }
        }
    }

    private void Transfer(BasicBlock block, State state)
    {
        for (int i = block.Start; i < block.End; i++)
        {
            switch (_graph.Statements[i])
            {
                case BoundLocalDeclaration declaration:
                    if (declaration.Local.Index >= 0)
                    {
                        state.SetRange(declaration.Local.Index, Width(declaration.Local), false);
                    }

                    if (declaration.Initializer is { } value)
                    {
                        Visit(value, state);
                        if (declaration.Local.Index >= 0)
                        {
                            state.SetRange(declaration.Local.Index, Width(declaration.Local), true);
                        }
                    }

                    break;
                case BoundExpressionStatement expression:
                    Visit(expression.Expression, state);
                    break;
                case BoundConditionalGoto conditional:
                    Visit(conditional.Condition, state);
                    break;
                case BoundSwitch table:
                    Visit(table.Index, state);
                    break;
                case BoundReturn returnStatement:
                    Return(returnStatement, state);
                    break;
                case BoundThrow throwStatement:
                    Visit(throwStatement.Exception, state);
                    break;
                case BoundYield { Value: { } yielded }:
                    Visit(yielded, state);
                    break;
                case BoundCatchEntry { Exception.Index: >= 0 } entry:
                    state.SetRange(entry.Exception.Index, Width(entry.Exception), true);
                    break;
            }
        }
    }

    private void Visit(BoundExpression expression, State state)
    {
        // The commonest nodes first: a switch on types tests them in order.
        switch (expression)
        {
            case BoundLiteral:
                break;
            case BoundVariableExpression { Variable: var variable }:
                // Reads only matter in the pass that reports.
                int index = _report ? IndexOf(variable) : -1;
                if (index >= 0 && (Width(variable) > 1 || !state.IsAssigned(index)))
                {
                    Read(expression, variable, index, Width(variable), state);
                }

                break;
            case BoundFieldAccess access:
                if (Root(access, out int start, out int count) is { } root)
                {
                    if (_report)
                    {
                        Read(access, root, start, count, state);
                    }
                }
                else
                {
                    Visit(access.Receiver, state);
                }

                break;
            case BoundUnary unary:
                Visit(unary.Operand, state);
                break;
            case BoundTypeTest test:
                Visit(test.Operand, state);
                break;
            case BoundBinary { Operator: BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr } logical:
                Visit(logical.Left, state);
                Span<ulong> skipped = _words <= 32 ? stackalloc ulong[2 * _words] : new ulong[2 * _words];
                state.Assigned.CopyTo(skipped);
                state.Maybe.CopyTo(skipped[_words..]);
                Visit(logical.Right, state);

                // The right side may not run: what it assigns is only maybe assigned.
                for (int w = 0; w < _words; w++)
                {
                    state.Assigned[w] &= skipped[w];
                    state.Maybe[w] |= skipped[_words + w];
                }

                break;
            case BoundBinary binary:
                Visit(binary.Left, state);
                Visit(binary.Right, state);
                break;
            case BoundConversion conversion:
                Visit(conversion.Operand, state);
                break;
            case BoundAssignment assignment:
                Visit(assignment.Value, state);
                if (assignment.Variable is { } whole)
                {
                    AssignVariable(whole, assignment.IsInitialization, assignment.Syntax.Span, state);
                }
                else
                {
                    AssignPlace(assignment.Target, assignment.IsInitialization, assignment.Syntax.Span, state);
                }
                break;
            case BoundCall call:
                bool delegates = _self is { Index: >= 0 } && call.Function.IsClassConstructor && call.Receiver is BoundVariableExpression { Variable: var target } && target == _self;
                if (call.Receiver is { } receiver && !delegates)
                {
                    Visit(receiver, state);
                }

                IReadOnlyList<BoundExpression> arguments = call.Arguments;
                for (int i = 0; i < arguments.Count; i++)
                {
                    BoundExpression argument = arguments[i];
                    if (argument is BoundReference { Kind: RefKind.Out })
                    {
                        continue;
                    }

                    Visit(argument is BoundReference reference ? reference.Place ?? reference.Value! : argument, state);
                }

                // this(…) in the header: the other constructor gives every field its value; super(…), those of the parent.
                if (delegates)
                {
                    StructSymbol built = call.Function.Owner!;
                    state.SetRange(_self!.Index, built == _self.Type.Class ? Width(_self) : built.Body.Slots, true);
                }

                // What the call writes: its out arguments, and its receiver, which is already a place with a value.
                for (int i = 0; i < arguments.Count; i++)
                {
                    if (arguments[i] is BoundReference { Kind: RefKind.Out or RefKind.Ref, Place: { } place })
                    {
                        AssignPlace(place, isInitialization: false, arguments[i].Syntax.Span, state);
                    }
                }

                break;
            case BoundSequence sequence:
                foreach (BoundExpression effect in sequence.SideEffects)
                {
                    Visit(effect, state);
                }

                Visit(sequence.Value, state);
                break;
            case BoundAggregate aggregate:
                foreach (BoundExpression part in aggregate.Parts)
                {
                    Visit(part, state);
                }

                break;
            case BoundReference reference:
                Visit(reference.Place ?? reference.Value!, state);
                break;
            case BoundDeconstruction deconstruction:
                Visit(deconstruction.Value, state);
                AssignTargets(deconstruction.Target, deconstruction.IsInitialization, state);
                break;
            case BoundElementAccess { IndexFirst: true } item:
                Visit(item.Index, state);
                Visit(item.Array, state);
                break;
            case BoundElementAccess element:
                Visit(element.Array, state);
                Visit(element.Index, state);
                break;
            case BoundArrayLength length:
                Visit(length.Array, state);
                break;
            case BoundCheckedIndex check:
                Visit(check.Index, state);
                Visit(check.Count, state);
                break;
            case BoundNewArray array:
                Visit(array.Length, state);
                break;
            case BoundNextChar next:
                Visit(next.Text, state);
                break;
            case BoundYielded { Address: { } address }:
                Visit(address, state);
                break;
            case BoundStart created:
                Visit(created.Call, state);
                break;
            case BoundResume resume:
                Visit(resume.Generator, state);
                break;
        }
    }

    /// <summary>
    /// The tracked variable at the root of a place, with the range of its bits that the place covers; null
    /// when the root is not a tracked variable.
    /// </summary>
    private VariableSymbol? Root(BoundExpression place, out int start, out int count)
    {
        start = count = 0;
        int slot = 0;
        BoundExpression root = place;
        while (root is BoundFieldAccess access)
        {
            slot += access.Member.Slot;
            root = access.Receiver;
            if (root.Type.IsClass && !(root is BoundVariableExpression { Variable: var self } && self == _self))
            {
                // A field of an object: only those of the object being built are tracked.
                return null;
            }
        }

        if (root is not BoundVariableExpression { Variable: var variable } || IndexOf(variable) < 0)
        {
            return null;
        }

        start = IndexOf(variable) + slot;
        count = place.Type.Slots;
        return variable;
    }

    private void Read(BoundExpression place, VariableSymbol variable, int start, int count, State state)
    {
        int missing = state.FirstUnassigned(start, count);
        if (missing >= 0 && _report && (_reported ??= []).Add(variable))
        {
            _diagnostics.Add(Codes.ReadBeforeAssigned, _source, place.Syntax.Span, variable.Name + PathOf(TypeOf(variable), missing - IndexOf(variable)));
        }
    }

    /// <summary>The path to a register of a value, for messages: <c>.position.x</c>; empty for a scalar.</summary>
    private static string PathOf(TypeSymbol type, int slot)
    {
        string path = "";
        while (type.IsAggregate)
        {
            IReadOnlyList<Member> members = type.Members;
            int i = members.Count - 1;
            while (i > 0 && members[i].Slot > slot)
            {
                i--;
            }

            string name = type.PartName(i);
            path += "." + name;
            slot -= members[i].Slot;
            type = members[i].Type;
        }

        return path;
    }

    private void AssignPlace(BoundExpression place, bool isInitialization, TextSpan span, State state)
    {
        if (Root(place, out int start, out int count) is not { } variable)
        {
            if (place is BoundFieldAccess access)
            {
                // A part of something that is not tracked: its receiver is only read.
                Visit(access.Receiver, state);
            }
            else if (place is BoundElementAccess element)
            {
                // An element: the array and the index are read.
                Visit(element, state);
            }

            return;
        }

        if (_report && !isInitialization && state.AnyMaybe(start, count))
        {
            if (place is BoundVariableExpression && !variable.IsMutable)
            {
                _diagnostics.Add(Codes.LetAssignedTwice, _source, span, variable.Name);
            }
            else if (place is BoundFieldAccess { Field: { IsMutable: false } field })
            {
                _diagnostics.Add(Codes.LetAssignedTwice, _source, span, $"{variable.Name}.{field.Name}");
            }
        }

        state.SetRange(start, count, true);
    }

    private void AssignVariable(VariableSymbol variable, bool isInitialization, TextSpan span, State state)
    {
        int start = IndexOf(variable);
        if (start < 0)
        {
            return;
        }

        int count = Width(variable);
        if (_report && !isInitialization && !variable.IsMutable && state.AnyMaybe(start, count))
        {
            _diagnostics.Add(Codes.LetAssignedTwice, _source, span, variable.Name);
        }

        state.SetRange(start, count, true);
    }

    private void AssignTargets(BoundTupleTarget target, bool isInitialization, State state)
    {
        foreach (BoundExpression? element in target.Elements)
        {
            switch (element)
            {
                case BoundTupleTarget nested:
                    AssignTargets(nested, isInitialization, state);
                    break;
                case { } place:
                    AssignPlace(place, isInitialization, place.Syntax.Span, state);
                    break;
            }
        }
    }

    /// <summary>A return: its value is read, every out parameter needs a value, and a constructor every field.</summary>
    private void Return(BoundReturn statement, State state)
    {
        if (_self is { Index: >= 0 } built && statement.Value is null)
        {
            int missing = state.FirstUnassigned(built.Index, Width(built));
            if (missing >= 0 && _report && (_reported ??= []).Add(statement))
            {
                _diagnostics.Add(Codes.FieldNotAssigned, _source, _function!.Location, built.Type.Name, PathOf(TypeOf(built), missing - built.Index)[1..]);
            }
        }
        else if (statement.Value is BoundVariableExpression { Variable: LocalSymbol self } && self == _function?.ConstructorThis)
        {
            int missing = state.FirstUnassigned(self.Index, Width(self));
            if (missing >= 0 && _report && (_reported ??= []).Add(statement))
            {
                string field = PathOf(self.Type, missing - self.Index)[1..];
                _diagnostics.Add(Codes.FieldNotAssigned, _source, _function.Location, self.Type.Name, field);
            }
        }
        else if (statement.Value is { } value)
        {
            Visit(value, state);
        }

        foreach (ParameterSymbol parameter in _outs)
        {
            if (state.FirstUnassigned(parameter.Index, Width(parameter)) >= 0 && _report && (_reported ??= []).Add(parameter))
            {
                _diagnostics.Add(Codes.OutNotAssigned, _source, statement.Syntax.Span, parameter.Name, _function!.Name);
            }
        }
    }

    /// <summary>The first statement of each unreachable run, in source order; the statements after it are not repeated.</summary>
    private void ReportUnreachable()
    {
        bool previousReachable = true;
        foreach (BasicBlock block in _graph.Blocks)
        {
            for (int i = block.Start; i < block.End; i++)
            {
                if (_graph.Statements[i] is BoundStatementStart { IsCopy: false } start)
                {
                    if (!block.IsReachable && previousReachable)
                    {
                        _diagnostics.Add(Codes.UnreachableCode, _source, start.Syntax.Span);
                    }

                    previousReachable = block.IsReachable;
                }
            }
        }
    }
}

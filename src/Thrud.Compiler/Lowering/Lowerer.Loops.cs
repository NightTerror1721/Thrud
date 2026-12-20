using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Lowering;

/// <summary>
/// Values that a loop would compute in every iteration and that cannot change, computed once before it: the
/// length of an array in a <c>let</c> or a parameter, the constants that stores into memory need in a register,
/// and string literals.
/// </summary>
public sealed partial class Lowerer
{
    /// <summary>At most this many constants are kept in registers for the loops of a function, so they never crowd out its variables.</summary>
    private const int MaxHoistedConstants = 4;

    /// <summary>The loops being lowered, outermost first.</summary>
    private List<LoopFrame>? _loops;

    private sealed class LoopFrame(int insert)
    {
        /// <summary>Where in the output the loop starts: the hoisted values go there.</summary>
        public int Insert { get; } = insert;

        public List<BoundStatement> Hoisted { get; } = [];

        public Dictionary<VariableSymbol, LocalSymbol>? Lengths { get; set; }

        public List<(TypeSymbol Type, ulong Bits, LocalSymbol Local)>? Constants { get; set; }

        public List<(string Text, LocalSymbol Local)>? Strings { get; set; }
    }

    private void EnterLoop()
    {
        _loops ??= [];
        _loops.Add(new LoopFrame(_output.Count));
    }

    private void ExitLoop()
    {
        LoopFrame frame = _loops![^1];
        _loops.RemoveAt(_loops.Count - 1);
        if (frame.Hoisted.Count > 0)
        {
            _output.InsertRange(frame.Insert, frame.Hoisted);
        }
    }

    private void NoteDeclaration(LocalSymbol local) => local.LoopDepth = (byte)Math.Min((_loops?.Count ?? 0) + 1, byte.MaxValue);

    /// <summary>
    /// <c>a.length</c> in a loop, for an array that the loop cannot replace: a <c>let</c> declared outside it or a
    /// parameter. The length of an array never changes, so it is read once, before the outermost such loop.
    /// </summary>
    private BoundExpression? HoistedLength(BoundArrayLength length)
    {
        if (_loops is not { Count: > 0 } || length.Array is not BoundVariableExpression { Variable: var variable } read || variable.IsMutable || variable.IsWeak)
        {
            return null;
        }

        int depth = variable switch
        {
            ParameterSymbol { IsByReference: false, Ordinal: >= 0 } => 0,
            LocalSymbol { LoopDepth: > 0 and < byte.MaxValue } local => local.LoopDepth - 1,
            _ => int.MaxValue,
        };

        if (depth >= _loops.Count)
        {
            return null;
        }

        LoopFrame frame = _loops[depth];
        frame.Lengths ??= [];
        if (!frame.Lengths.TryGetValue(variable, out LocalSymbol? held))
        {
            SyntaxNode syntax = length.Syntax;
            held = new LocalSymbol("<length>", syntax.FirstToken!.Source, syntax.Span, TypeSymbol.I32, isMutable: false);
            frame.Lengths[variable] = held;
            frame.Hoisted.Add(new BoundLocalDeclaration(syntax, held, null));
            frame.Hoisted.Add(new BoundExpressionStatement(syntax, new BoundAssignment(syntax, held, new BoundArrayLength(syntax, read), isInitialization: true)));
        }

        return new BoundVariableExpression(length.Syntax, held);
    }

    /// <summary>
    /// The value of a store into memory, an element or a field of an object, in a loop: a constant is loaded into
    /// a register once, before the outermost loop, in place of in every iteration.
    /// </summary>
    private BoundExpression HoistedConstant(BoundExpression target, BoundExpression value)
    {
        if (_loops is not { Count: > 0 } || value is not BoundLiteral { Constant: { } constant } literal
            || literal.Type.IsAggregate || literal.Type.IsReference || !StoresFromRegister(target))
        {
            return value;
        }

        LoopFrame frame = _loops[0];
        frame.Constants ??= [];
        foreach ((TypeSymbol type, ulong bits, LocalSymbol local) in frame.Constants)
        {
            if (type == literal.Type && bits == constant.Bits)
            {
                return new BoundVariableExpression(value.Syntax, local);
            }
        }

        if (frame.Constants.Count >= MaxHoistedConstants)
        {
            return value;
        }

        SyntaxNode syntax = value.Syntax;
        var held = new LocalSymbol("<constant>", syntax.FirstToken!.Source, syntax.Span, literal.Type, isMutable: false);
        frame.Constants.Add((literal.Type, constant.Bits, held));
        frame.Hoisted.Add(new BoundLocalDeclaration(syntax, held, null));
        frame.Hoisted.Add(new BoundExpressionStatement(syntax, new BoundAssignment(syntax, held, literal, isInitialization: true)));
        return new BoundVariableExpression(syntax, held);
    }

    /// <summary>
    /// A string literal in a loop: loaded once, before the outermost loop, into a register that keeps its count,
    /// in place of a <c>LoadStr</c>, which counts and releases, in every iteration. At most four for each outermost loop.
    /// </summary>
    private BoundExpression HoistedString(BoundStringLiteral literal)
    {
        LoopFrame frame = _loops![0];
        frame.Strings ??= [];
        foreach ((string text, LocalSymbol local) in frame.Strings)
        {
            if (text == literal.Value)
            {
                return new BoundVariableExpression(literal.Syntax, local);
            }
        }

        if (frame.Strings.Count >= MaxHoistedConstants)
        {
            return literal;
        }

        SyntaxNode syntax = literal.Syntax;
        var held = new LocalSymbol("<string>", syntax.FirstToken!.Source, syntax.Span, TypeSymbol.String, isMutable: false);
        frame.Strings.Add((literal.Value, held));
        frame.Hoisted.Add(new BoundLocalDeclaration(syntax, held, literal));
        return new BoundVariableExpression(syntax, held);
    }

    /// <summary>Whether a store to the place takes its value from a register: an element, a field of an object, or a global.</summary>
    private static bool StoresFromRegister(BoundExpression target) => target switch
    {
        BoundElementAccess => true,
        BoundFieldAccess access => access.Receiver.Type.IsReference || StoresFromRegister(access.Receiver),
        BoundVariableExpression { Variable: GlobalSymbol } => true,
        _ => false,
    };
}

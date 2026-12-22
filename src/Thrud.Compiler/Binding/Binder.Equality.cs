using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// <c>equals</c>, <c>==</c> and <c>hash()</c> of any type. Small values are compared in place, part by part; larger
/// ones by a function of the compiler for their type (<see cref="ModuleBinder.SynthesizedFunction"/>), and the
/// types that say themselves when two values are equal by their method.
/// </summary>
internal sealed partial class Binder
{
    /// <summary>Values of up to this many registers are compared where they are; larger ones by a function.</summary>
    private const int MaxComparedInPlace = 8;

    /// <summary>What a hash is multiplied by before the one of the next part is added: 2^32 divided by the golden ratio.</summary>
    private const uint HashFactor = 0x9E37_79B1;

    // Equality.

    /// <summary><c>==</c> and <c>!=</c> on values that are compared with <c>equals</c>, both of the same type.</summary>
    private BoundExpression BindEquality(SyntaxNode syntax, BinaryOperator op, BoundExpression left, BoundExpression right)
    {
        if (_owner.IsChecking)
        {
            // In a definition only its type matters: each instance has the comparison of its types.
            NoteMethods(syntax, left.Type, SynthesizedKind.Equals);
            return new BoundBinary(syntax, op, left, right, TypeSymbol.Bool, null);
        }

        BoundExpression equal = EqualsOf(syntax, left, right);
        return op == BinaryOperator.Equal ? equal : new BoundUnary(syntax, UnaryOperator.LogicalNot, equal, null);
    }

    /// <summary>
    /// Notes in a definition the methods that comparing, hashing or writing a value will call, for the types made with its
    /// parameters: one that needs the actual types makes the definition need them too.
    /// </summary>
    private void NoteMethods(SyntaxNode syntax, TypeSymbol type, SynthesizedKind kind)
    {
        type = type.NonNull;
        if (type.IsFunctionValue || !type.HasParameter())
        {
            return;
        }

        if ((type.Struct ?? type.Class) is { } structure)
        {
            if ((kind == SynthesizedKind.Hash ? structure.Hashing : kind == SynthesizedKind.Text ? structure.Texting : ClassEquality(structure) ?? structure.Equality) is { } own)
            {
                _owner.Use(own, syntax, noHandles: true, isDispatched: own.NeedsDispatch);
                return;
            }

            if (structure.IsClass)
            {
                return;
            }
        }

        IEnumerable<TypeSymbol> parts = type.IsFixedArray ? [type.ElementType!]
            : type.IsTuple ? type.Elements
            : type.Struct is not { } holder ? []
            : holder.IsEnum ? holder.EnumParts.Select(p => p.Type)
            : holder.Fields.Select(f => f.Type);
        foreach (TypeSymbol part in parts)
        {
            NoteMethods(syntax, part, kind);
        }
    }

    /// <summary>
    /// <c>==</c> and <c>!=</c> on values of which neither converts to the type of the other without a new object: as
    /// <c>a.equals(b)</c> with the <c>equals(other: any)</c> of the left one. Null where it is a mistake, such as for two
    /// types of numbers.
    /// </summary>
    private BoundExpression? BindUnlikeEquality(SyntaxNode syntax, BinaryOperator op, BoundExpression left, BoundExpression right) =>
        UnlikeEqual(syntax, left, right) is not { } equal ? null
            : op == BinaryOperator.Equal ? equal
            : new BoundUnary(syntax, UnaryOperator.LogicalNot, equal, null);

    private BoundExpression? UnlikeEqual(SyntaxNode syntax, BoundExpression left, BoundExpression right)
    {
        TypeSymbol l = left.Type.NonNull, r = right.Type.NonNull;
        if (!l.HasValue || !r.HasValue || l.Special == SpecialType.Null || r.Special == SpecialType.Null || HoldsSpan(l) || HoldsSpan(r))
        {
            return null;
        }

        if (l.Parameter is not null || r.Parameter is not null)
        {
            // A T with any: what it is, only each instance knows.
            return !l.IsAny && !r.IsAny ? null : BindEquality(syntax, BinaryOperator.Equal, AsAny(left), AsAny(right));

            BoundExpression AsAny(BoundExpression value) => Convert(value, TypeSymbol.Any.Nullable.As(value.Type.View), value.Syntax, isExplicit: false);
        }

        FunctionSymbol? own = (l.Struct ?? l.Class)?.AnyEquality;

        // An object of a class that is not known here, which may say itself what it is equal to.
        bool mayHaveOwn = _owner.HasAnyEquality && l.Class is { IsSealed: false, ListElement: null, MapKey: null };
        BoundExpression? never = null;
        if (own is null && !mayHaveOwn && !(r.IsHeldInBox && Holds(l, r)) && !(l.IsHeldInBox && Holds(r, l)) && !MayBeSame(l, r))
        {
            if (Conversions.IsExplicit(l, r) || Conversions.IsExplicit(r, l) || (l.IsNumeric && r.IsNumeric)
                || ((DeclaredOwner(l) is null || DeclaredOwner(r) is null) && Equals(ModuleBinder.RootOf(l), ModuleBinder.RootOf(r))))
            {
                return null;
            }

            _owner.Diagnostics.Add(Codes.NeverEqual, Source, syntax.Span, l.Writable.Name, r.Writable.Name, left.Type.IsNullable && right.Type.IsNullable ? ", unless both are null" : "");
            never = False(syntax);
        }

        if (_owner.IsChecking)
        {
            NoteMethods(syntax, l, SynthesizedKind.Equals);
            NoteMethods(syntax, r, SynthesizedKind.Equals);
            NeedsTypeOf(l);
            NeedsTypeOf(r);
            return new BoundBinary(syntax, BinaryOperator.Equal, left, right, TypeSymbol.Bool, null);
        }

        (BoundExpression a, BoundExpression? leftStore) = IsStable(left) && !right.HasSideEffects ? (left, null) : Once(left);
        (BoundExpression b, BoundExpression? rightStore) = IsStable(right) ? (right, null) : Once(right);
        BoundExpression x = left.Type.IsNullable ? Narrow(a) : a, y = right.Type.IsNullable ? Narrow(b) : b;
        BoundExpression equal = never
            ?? (own is not null ? EqualsCall(syntax, own, x, y)
            : mayHaveOwn ? CompilerCall(syntax, _owner.ObjectFunction(SynthesizedKind.Equals), x, Convert(y, TypeSymbol.Any.As(y.Type.View), y.Syntax, isExplicit: false))
            : r.IsHeldInBox ? HeldEqual(syntax, x, y, valueFirst: false)
            : l.IsHeldInBox ? HeldEqual(syntax, y, x, valueFirst: true)
            : CompilerCall(syntax, _owner.ObjectFunction(SynthesizedKind.Equals), x, y));
        if (left.Type.IsNullable && right.Type.IsNullable)
        {
            equal = And(syntax, Same(syntax, NotNull(syntax, a), NotNull(syntax, b)), Or(syntax, IsNull(syntax, a), equal));
        }
        else if (never is null && (left.Type.IsNullable || right.Type.IsNullable))
        {
            equal = And(syntax, NotNull(syntax, left.Type.IsNullable ? a : b), equal);
        }

        BoundExpression[] stores = [.. new[] { leftStore, rightStore }.OfType<BoundExpression>()];
        return stores.Length == 0 ? equal : new BoundSequence(syntax, stores, equal);

        static bool Holds(TypeSymbol holder, TypeSymbol value) => holder.IsAny || (holder.Class is { IsInterface: true } contract && value.Struct?.IsSubtypeOf(contract) == true);

        // A class that does not implement an interface may have one below that does.
        static bool MayBeSame(TypeSymbol a, TypeSymbol b) =>
            a.Class is { ListElement: null, MapKey: null } first && b.Class is { ListElement: null, MapKey: null } second
            && ((first.IsInterface && (second.IsInterface || !second.IsSealed)) || (second.IsInterface && !first.IsSealed));
    }

    /// <summary><c>held is T t &amp;&amp; t == value</c>: the object is not made that <c>equals(other: any)</c> would get.</summary>
    private BoundExpression HeldEqual(SyntaxNode syntax, BoundExpression held, BoundExpression value, bool valueFirst)
    {
        TypeSymbol box = _owner.Module.BoxFor(value.Type).Type;
        BoundExpression content = Unboxed(syntax, new BoundConversion(syntax, held, box.As(held.Type.View), isExplicit: false, null));
        return And(syntax, new BoundTypeTest(syntax, held, box), valueFirst ? Equal(syntax, value, content) : Equal(syntax, content, value));
    }

    /// <summary>Whether two values are equal, as <c>a.equals(b)</c>; each one runs once, the left one first.</summary>
    private BoundExpression EqualsOf(SyntaxNode syntax, BoundExpression left, BoundExpression right)
    {
        if (!left.Type.IsFloat && !ComparesInPlace(left.Type))
        {
            return Equal(syntax, left, right);
        }

        (BoundExpression a, BoundExpression? leftStore) = IsStable(left) && !right.HasSideEffects ? (left, null) : Once(left);
        (BoundExpression b, BoundExpression? rightStore) = IsStable(right) ? (right, null) : Once(right);
        BoundExpression equal = Equal(syntax, a, b);
        BoundExpression[] stores = [.. new[] { leftStore, rightStore }.OfType<BoundExpression>()];
        return stores.Length == 0 ? equal : new BoundSequence(syntax, stores, equal);
    }

    /// <summary>Whether the parts of its values are compared one by one where the comparison is written.</summary>
    private static bool ComparesInPlace(TypeSymbol type) =>
        type.IsAggregate && !type.IsFunctionValue && type.Leaves.Count <= MaxComparedInPlace && OwnEquality(type) is null;

    /// <summary>
    /// The method that compares two values of a class: its <c>equals(other: T)</c>, or its <c>equals(other: any)</c> when
    /// it only has that one, so that the result does not depend on whether the types are known. Null for a struct.
    /// </summary>
    private static FunctionSymbol? ClassEquality(StructSymbol type) => type.IsClass ? type.Equality ?? type.AnyEquality : null;

    /// <summary>The method that says when two values of a struct or an enum are equal; null when it is the automatic one.</summary>
    private static FunctionSymbol? OwnEquality(TypeSymbol type) => type.IsValueNullable ? null : type.Struct?.Equality;

    /// <summary>The comparison of two values that can be read more than once, where one that is compared in place is.</summary>
    private BoundExpression Equal(SyntaxNode syntax, BoundExpression a, BoundExpression b)
    {
        TypeSymbol type = a.Type;
        if (IsString(type))
        {
            return CallOf(syntax, IntrinsicFunctions.StringEquals, a, b);
        }

        if (type.IsFloat)
        {
            // NaN equals NaN: the only number that is not equal to itself with ==.
            return Or(syntax, Same(syntax, a, b), And(syntax, Different(syntax, a, a), Different(syntax, b, b)));
        }

        if (type.IsReference)
        {
            return ReferencesEqual(syntax, a, b);
        }

        if (OwnEquality(type) is { } own)
        {
            return EqualsCall(syntax, own, a, b);
        }

        return !type.IsAggregate || type.IsFunctionValue ? Same(syntax, a, b)
            : ComparesInPlace(type) ? PartsEqual(syntax, a, b)
            : CompilerCall(syntax, _owner.SynthesizedFunction(type, SynthesizedKind.Equals, syntax), a, b);
    }

    private static BoundExpression Same(SyntaxNode syntax, BoundExpression a, BoundExpression b) =>
        new BoundBinary(syntax, BinaryOperator.Equal, a, b, TypeSymbol.Bool, null);

    private static BoundExpression Different(SyntaxNode syntax, BoundExpression a, BoundExpression b) =>
        new BoundBinary(syntax, BinaryOperator.NotEqual, a, b, TypeSymbol.Bool, null);

    private static BoundExpression And(SyntaxNode syntax, BoundExpression? a, BoundExpression b) =>
        a is null ? b : new BoundBinary(syntax, BinaryOperator.LogicalAnd, a, b, TypeSymbol.Bool, null);

    private static BoundExpression Or(SyntaxNode syntax, BoundExpression a, BoundExpression b) =>
        new BoundBinary(syntax, BinaryOperator.LogicalOr, a, b, TypeSymbol.Bool, null);

    private static BoundLiteral True(SyntaxNode syntax) => new(syntax, ConstantValue.Boolean(true));

    private static BoundLiteral False(SyntaxNode syntax) => new(syntax, ConstantValue.Boolean(false));

    /// <summary>A part of a value: a field, an element, or the tag or the data of an enum.</summary>
    private static BoundExpression PartOf(SyntaxNode syntax, BoundExpression value, int index)
    {
        TypeSymbol type = value.Type;
        FieldSymbol? field = type.Special == SpecialType.Struct ? type.Struct!.Fields[index] : null;
        return new BoundFieldAccess(syntax, value, type.Members[index], field, type.PartName(index));
    }

    /// <summary>Two values part by part, up to the first that differs.</summary>
    private BoundExpression PartsEqual(SyntaxNode syntax, BoundExpression a, BoundExpression b)
    {
        TypeSymbol type = a.Type;
        if (type.IsValueNullable)
        {
            return And(syntax, Same(syntax, NotNull(syntax, a), NotNull(syntax, b)), Or(syntax, IsNull(syntax, a), Equal(syntax, Narrow(a), Narrow(b))));
        }

        if (type.Special == SpecialType.DataEnum)
        {
            // The data of the other cases are zeros in both.
            BoundExpression equal = Same(syntax, PartOf(syntax, a, 0), PartOf(syntax, b, 0));
            foreach (EnumCaseSymbol enumCase in type.Struct!.Cases)
            {
                if (FieldsEqual(syntax, enumCase, a, b) is { } fields)
                {
                    bool runsCode = enumCase.Fields.Exists(f => MayRunCode(f.Type));
                    equal = And(syntax, equal, runsCode ? Or(syntax, Different(syntax, PartOf(syntax, a, 0), IntLiteral(syntax, enumCase.Ordinal)), fields) : fields);
                }
            }

            return equal;
        }

        BoundExpression? all = null;
        for (int i = 0; i < type.Members.Count; i++)
        {
            if (type.Members[i].Type.Slots > 0)
            {
                all = And(syntax, all, Equal(syntax, PartOf(syntax, a, i), PartOf(syntax, b, i)));
            }
        }

        return all ?? True(syntax);
    }

    private BoundExpression? FieldsEqual(SyntaxNode syntax, EnumCaseSymbol enumCase, BoundExpression a, BoundExpression b)
    {
        BoundExpression? all = null;
        foreach ((_, TypeSymbol type, int part) in enumCase.Fields)
        {
            if (type.Slots > 0)
            {
                all = And(syntax, all, Equal(syntax, PartOf(syntax, a, part), PartOf(syntax, b, part)));
            }
        }

        return all;
    }

    /// <summary>Whether comparing two of its values may call a method of the program, which must not get the zeros of a case that is not there.</summary>
    private static bool MayRunCode(TypeSymbol type) =>
        type.IsReference ? !IsString(type) : type.IsAggregate ? !type.IsFunctionValue : OwnEquality(type) is not null;

    private static BoundExpression IsNull(SyntaxNode syntax, BoundExpression value) =>
        Same(syntax, value, new BoundLiteral(syntax, new ConstantValue(value.Type, 0)));

    /// <summary>Two references other than strings: by the method of their class, when it or one that derives from it has one, else by identity.</summary>
    private BoundExpression ReferencesEqual(SyntaxNode syntax, BoundExpression a, BoundExpression b)
    {
        if (a.Constant is not null || b.Constant is not null || a.Type.NonNull.IsArray)
        {
            // Null is the only constant.
            return Same(syntax, a, b);
        }

        if (a.Type.NonNull is { Parameter: null, Class: { IsInterface: false } type })
        {
            if (ClassEquality(type) is { } own)
            {
                return a.Type.IsNullable || b.Type.IsNullable
                    ? CompilerCall(syntax, _owner.SynthesizedFunction(type.Type.Nullable, SynthesizedKind.Equals, syntax), a, b)
                    : EqualsCall(syntax, own, a, b);
            }

            if (!type.Definition.HasEqualityBelow)
            {
                return Same(syntax, a, b);
            }
        }

        return CompilerCall(syntax, _owner.ObjectFunction(SynthesizedKind.Equals), a, b);
    }

    /// <summary><c>a.equals(b)</c> of a type that has its own, neither of them null.</summary>
    private BoundExpression EqualsCall(SyntaxNode syntax, FunctionSymbol equals, BoundExpression a, BoundExpression b)
    {
        ParameterSymbol other = equals.Parameters[0];
        BoundExpression argument = Convert(b, other.Type, syntax, isExplicit: false);
        return MethodCall(syntax, equals, a, other.RefKind == RefKind.In ? [MakeInReference(argument, other)] : [argument]);
    }

    private BoundCall MethodCall(SyntaxNode syntax, FunctionSymbol method, BoundExpression self, BoundExpression[] arguments)
    {
        _codeCalls++;
        _owner.Use(method, syntax, noHandles: true, isDispatched: method.NeedsDispatch);
        return BoundCall.Create(syntax, method, arguments, [], self);
    }

    /// <summary>A call of a function of the compiler, which runs code of the program only when some type declares what it uses.</summary>
    private BoundCall CompilerCall(SyntaxNode syntax, FunctionSymbol function, params BoundExpression[] arguments)
    {
        if ((_owner.HasEquality || _owner.HasText) && function.FunctionKind != FunctionKind.Intrinsic)
        {
            _codeCalls++;
        }

        return CallOf(syntax, function, arguments);
    }

    // Hashes.

    /// <summary>The hash of a value, which two equal ones have in common.</summary>
    private BoundExpression HashOf(SyntaxNode syntax, BoundExpression value)
    {
        TypeSymbol type = value.Type;
        if (IsString(type) || type.NonNull.IsArray)
        {
            return CallOf(syntax, IntrinsicFunctions.ObjectHash, value);
        }

        if (type.IsReference)
        {
            return ReferenceHash(syntax, value);
        }

        if (!type.IsValueNullable && type.Struct?.Hashing is { } own)
        {
            return MethodCall(syntax, own, value, []);
        }

        if (type.IsFunctionValue)
        {
            (BoundExpression read, BoundExpression? store) = IsStable(value) ? (value, null) : Once(value);
            var hash = new BoundBinary(syntax, BinaryOperator.Xor,
                CallOf(syntax, IntrinsicFunctions.HashFunction, PartOf(syntax, read, 0)),
                CallOf(syntax, IntrinsicFunctions.ObjectHash, PartOf(syntax, read, 1)), TypeSymbol.I32, null);
            return store is null ? hash : new BoundSequence(syntax, [store], hash);
        }

        if (type.IsAggregate)
        {
            return CompilerCall(syntax, _owner.SynthesizedFunction(type, SynthesizedKind.Hash, syntax), value);
        }

        if (type.IsFloat)
        {
            return CallOf(syntax, type == TypeSymbol.F32 ? IntrinsicFunctions.HashF32 : IntrinsicFunctions.HashF64, value);
        }

        if (type == TypeSymbol.Bool)
        {
            MarkValueBranches();
            return new BoundConditional(syntax, value, IntLiteral(syntax, 1), IntLiteral(syntax, 0), TypeSymbol.I32);
        }

        // Inside checked too: a hash takes bits, and none is out of range.
        bool wasChecked = _checked;
        _checked = false;
        BoundExpression bits = NumberHash(syntax, type.IsSimpleEnum ? AsScalar(value) : value);
        _checked = wasChecked;
        return bits;
    }

    /// <summary>The hash of an integer or a <c>char</c>: itself, or its two halves as one.</summary>
    private BoundExpression NumberHash(SyntaxNode syntax, BoundExpression value)
    {
        TypeSymbol type = value.Type;
        if (!type.Is64)
        {
            return Convert(value, TypeSymbol.I32, syntax, isExplicit: true);
        }

        (BoundExpression number, BoundExpression? kept) = IsStable(value) ? (value, null) : Once(value);
        var high = new BoundBinary(syntax, BinaryOperator.ShiftRight, number, IntLiteral(syntax, 32), type, null);
        var both = new BoundBinary(syntax, BinaryOperator.Xor, Convert(number, TypeSymbol.I32, syntax, isExplicit: true), Convert(high, TypeSymbol.I32, syntax, isExplicit: true), TypeSymbol.I32, null);
        return kept is null ? both : new BoundSequence(syntax, [kept], both);
    }

    /// <summary>The hash of an object other than a string, or 0 for null.</summary>
    private BoundExpression ReferenceHash(SyntaxNode syntax, BoundExpression value)
    {
        if (value.Type.NonNull is { Parameter: null, Class: { IsInterface: false } type })
        {
            if (type.Hashing is { } own)
            {
                return value.Type.IsNullable
                    ? CompilerCall(syntax, _owner.SynthesizedFunction(type.Type.Nullable, SynthesizedKind.Hash, syntax), value)
                    : MethodCall(syntax, own, value, []);
            }

            if (!type.Definition.HasEqualityBelow)
            {
                return CallOf(syntax, IntrinsicFunctions.ObjectHash, value);
            }
        }

        return CompilerCall(syntax, _owner.ObjectFunction(SynthesizedKind.Hash), value);
    }

    /// <summary>
    /// The hash that a map keeps for a key: that of the runtime for the keys that it can compare, and for others
    /// one with its bits mixed, since the map takes the low ones.
    /// </summary>
    private BoundExpression KeyHash(SyntaxNode syntax, BoundExpression key)
    {
        TypeSymbol type = key.Type.NonNull;
        return key.Type.IsReference && !(type.Class is { IsInterface: false, Hashing: not null } && type.Parameter is null)
            ? type.IsString || type.IsArray || ModuleBinder.IsPlainClass(type)
                ? CallOf(syntax, IntrinsicFunctions.ObjectHash, key)
                : CompilerCall(syntax, _owner.ObjectFunction(SynthesizedKind.KeyHash), key)
            : Mixed(syntax, HashOf(syntax, key));
    }

    /// <summary><c>{ let h = hash * C; h ^ h &gt;&gt; 16 }</c>.</summary>
    private BoundExpression Mixed(SyntaxNode syntax, BoundExpression hash)
    {
        var statements = new List<BoundStatement>();
        BoundExpression product = Held(statements, new BoundBinary(syntax, BinaryOperator.Multiply, hash, IntLiteral(syntax, unchecked((int)HashFactor)), TypeSymbol.I32, null), "<hash>");
        return Block(syntax, statements, new BoundBinary(syntax, BinaryOperator.Xor, product,
            new BoundBinary(syntax, BinaryOperator.ShiftRight, product, IntLiteral(syntax, 16), TypeSymbol.I32, null), TypeSymbol.I32, null));
    }

    // Calls written in the program.

    /// <summary>
    /// <c>a.equals(b)</c>, and <c>a.hash()</c>, <c>a.toString()</c> and <c>a.compareTo(b)</c> on a type that does not declare them; null for any other call.
    /// </summary>
    private BoundExpression? BindAutomaticMember(InvocationSyntax syntax, string name, BoundExpression receiver, IReadOnlyList<ArgumentSyntax> arguments)
    {
        TypeSymbol type = receiver.Type;
        if (name == "compareTo")
        {
            return IsOrdered(type) && PlainArguments(arguments, 1) ? BindOrder(syntax, receiver, (ExpressionSyntax)arguments[0].Value) : null;
        }

        if (name == "equals")
        {
            return type.IsSet || !PlainArguments(arguments, 1) || !type.HasValue || HoldsSpan(type) ? null : BindEqualsCall(syntax, receiver, (ExpressionSyntax)arguments[0].Value);
        }

        if (arguments.Count != 0 || !type.HasValue || HoldsSpan(type) || Declares((type.Struct ?? type.Class)?.Lookup(name)))
        {
            return null;
        }

        if (name == "toString")
        {
            return TextOf(syntax, receiver);
        }

        if (!_owner.IsChecking)
        {
            return HashOf(syntax, receiver);
        }

        NoteMethods(syntax, type, SynthesizedKind.Hash);
        return CallOf(syntax, IntrinsicFunctions.ObjectHash, receiver);
    }

    /// <summary>
    /// <c>a.equals(b)</c>: the version for the type of <c>b</c> when it is one that <c>a</c> declares or that of <c>a</c>
    /// without a new object, and otherwise the one that takes <c>any</c>. Null when the type has another <c>equals</c>, of
    /// its own.
    /// </summary>
    private BoundExpression? BindEqualsCall(InvocationSyntax syntax, BoundExpression receiver, ExpressionSyntax argument)
    {
        TypeSymbol type = receiver.Type;
        IReadOnlyList<Symbol> declared = (type.Struct ?? type.Class)?.Lookup("equals") ?? [];
        for (int i = 0; i < declared.Count; i++)
        {
            if (declared[i] is not FunctionSymbol { IsEquality: true })
            {
                return null;
            }
        }

        BoundExpression other = BindValue(argument, type);
        if (other.Type.IsError)
        {
            return other;
        }

        FunctionSymbol? typed = null;
        for (int i = 0; i < declared.Count; i++)
        {
            var equals = (FunctionSymbol)declared[i];
            if (!equals.TakesAny && ConvertsImplicitly(other, equals.Parameters[0].Type)
                && (typed is null || Conversions.IsUpcast(equals.Parameters[0].Type, typed.Parameters[0].Type)))
            {
                typed = equals;
            }
        }

        if (typed is not null)
        {
            return EqualsCall(syntax, typed, receiver, other);
        }

        TypeSymbol same = type.As(other.Type.View);
        if (!other.Type.IsNullable && other.Type.Special != SpecialType.Null && (!ConvertsImplicitly(other, same) || Conversions.IsBoxing(other.Type, same))
            && UnlikeEqual(syntax, receiver, other) is { } unlike)
        {
            return unlike;
        }

        other = Convert(other, same, argument, isExplicit: false);
        return other.Type.IsError ? other : BindEquality(syntax, BinaryOperator.Equal, receiver, other);
    }

    /// <summary>Whether some member of the name may take no arguments, so that the automatic one is not meant.</summary>
    private static bool Declares(IReadOnlyList<Symbol>? members)
    {
        for (int i = 0; i < (members?.Count ?? 0); i++)
        {
            if (members![i] is not FunctionSymbol function || function.Parameters.All(p => p.HasDefault || p.IsParams))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether it is a span or a <c>stack struct</c>, which have no equality.</summary>
    private static bool HoldsSpan(TypeSymbol type) => type.NonNull.IsStackOnly;

    // The functions of the compiler.

    /// <summary>The body of <c>&lt;equals T&gt;(a, b)</c>.</summary>
    internal BoundBlock BindEqualsBody(SyntaxNode syntax, FunctionSymbol function)
    {
        BoundExpression a = new BoundVariableExpression(syntax, function.Parameters[0]), b = new BoundVariableExpression(syntax, function.Parameters[1]);
        TypeSymbol type = a.Type;
        var statements = new List<BoundStatement>();
        if (type.IsReference)
        {
            // Of a class with its own: null only equals null.
            BoundExpression bothNull = And(syntax, IsNull(syntax, a), IsNull(syntax, b));
            BoundExpression noneNull = And(syntax, NotNull(syntax, a), NotNull(syntax, b));
            BoundExpression call = EqualsCall(syntax, ClassEquality(type.NonNull.Class!)!, Narrow(a), Narrow(b));
            return Body(Or(syntax, bothNull, And(syntax, noneNull, call)));
        }

        if (type.IsValueNullable)
        {
            statements.Add(If(Different(syntax, NotNull(syntax, a), NotNull(syntax, b)), False(syntax)));
            statements.Add(If(IsNull(syntax, a), True(syntax)));
            return Body(Equal(syntax, Narrow(a), Narrow(b)));
        }

        if (type.Special == SpecialType.DataEnum)
        {
            statements.Add(If(Different(syntax, PartOf(syntax, a, 0), PartOf(syntax, b, 0)), False(syntax)));
            foreach (EnumCaseSymbol enumCase in type.Struct!.Cases)
            {
                if (FieldsEqual(syntax, enumCase, a, b) is { } fields)
                {
                    statements.Add(If(Same(syntax, PartOf(syntax, a, 0), IntLiteral(syntax, enumCase.Ordinal)), fields));
                }
            }

            return Body(True(syntax));
        }

        if (type.IsFixedArray)
        {
            BoundExpression first = ElementsOf(syntax, statements, a), second = ElementsOf(syntax, statements, b);
            statements.Add(EachIndex(syntax, type.FixedLength, i => If(new BoundUnary(syntax, UnaryOperator.LogicalNot,
                EqualsOf(syntax, new BoundElementAccess(syntax, first, i), new BoundElementAccess(syntax, second, i)), null), False(syntax))));
            return Body(True(syntax));
        }

        return Body(PartsEqual(syntax, a, b));

        BoundBlock Body(BoundExpression result) => new(syntax, [.. statements, new BoundReturn(syntax, result)]);
        BoundIf If(BoundExpression condition, BoundExpression result) => new(syntax, condition, new BoundReturn(syntax, result), null);
    }

    // contentEquals.

    private static bool IsCollection(TypeSymbol type) =>
        type.IsArray || type.IsList || type.IsFixedArray || type.IsSpan || type.IsMap || type.IsSet;

    /// <summary>
    /// <c>a.contentEquals(b)</c>: whether two arrays, lists, fixed arrays or spans, in any combination, have equal
    /// elements in the same order, or two maps or sets the same keys with equal values, in any order.
    /// </summary>
    private BoundExpression BindContentEquals(InvocationSyntax syntax, BoundExpression left, IReadOnlyList<ArgumentSyntax> arguments)
    {
        TypeSymbol type = left.Type;
        bool isTable = type.IsMap || type.IsSet;
        TypeSymbol span = isTable ? type : type.IsSpan ? type.Writable : (type.ElementType ?? type.ListElement)!.SpanOf;
        if (!PlainArguments(arguments, 1))
        {
            BindArgumentsForErrors(syntax.Arguments);
            Error(Codes.ArgumentCount, syntax, "contentEquals", 1, arguments.Count);
            return new BoundErrorExpression(syntax);
        }

        var argument = (ExpressionSyntax)arguments[0].Value;
        BoundExpression right = BindValue(argument, type.IsSpan || type.IsFixedArray ? span : type.Writable);
        if (right.Type.IsError)
        {
            return right;
        }

        if (_owner.IsChecking)
        {
            foreach (TypeSymbol? part in new[] { isTable ? type.MapKey : span.ElementType, type.MapValue })
            {
                if (part is not null)
                {
                    NoteMethods(syntax, part, SynthesizedKind.Equals);
                }
            }

            if (isTable)
            {
                NoteMethods(syntax, type.MapKey!, SynthesizedKind.Hash);
            }
        }

        if (isTable)
        {
            right = Convert(right, type.As(right.Type.View), argument, isExplicit: false);
            return right.Type.IsError ? right : Compared(type);
        }

        TypeSymbol element = span.ElementType!;
        if ((type.IsArray || type.IsList) && (right.Type.IsArray || right.Type.IsList) && (right.Type.ElementType ?? right.Type.ListElement)!.IsSameAs(element)
            && (element.IsInteger || element == TypeSymbol.Bool || element == TypeSymbol.Char || element.IsSimpleEnum))
        {
            // Equal values have the same bytes.
            var statements = new List<BoundStatement>();
            left = Held(statements, left, "<a>");
            right = Held(statements, right, "<b>");
            (BoundExpression a, BoundExpression countA) = Parts(left, "<a>");
            (BoundExpression b, BoundExpression countB) = Parts(right, "<b>");
            return Block(syntax, statements, And(syntax, Same(syntax, countA, countB), CallOf(syntax, IntrinsicFunctions.ArrayEquals, a, b, countA)));

            (BoundExpression Items, BoundExpression Count) Parts(BoundExpression value, string name)
            {
                return value.Type.IsList
                    ? (Held(statements, ItemsOf(syntax, value), name), Held(statements, CountOf(syntax, value), "<count>"))
                    : (value, Held(statements, new BoundArrayLength(syntax, value), "<count>"));
            }
        }

        var before = new List<BoundStatement>();
        if (left.Type.IsList && right.HasSideEffects)
        {
            // The argument may change the list, and with it the array that a span of it points into.
            left = Held(before, left, "<a>");
            right = right.Type.IsSpan ? HeldSpan(before, right) : Held(before, right, "<b>");
        }

        left = AsSpan(left);
        right = AsSpan(right);
        return right.Type.IsError ? right : Block(syntax, before, Compared(span));

        // A generic definition is only checked: its instances have the functions.
        BoundExpression Compared(TypeSymbol compared) => _owner.IsChecking
            ? CallOf(syntax, IntrinsicFunctions.ObjectEquals, left, right)
            : CompilerCall(syntax, _owner.SynthesizedFunction(compared, SynthesizedKind.Contents, syntax), left, right);

        // Nothing changes through it.
        BoundExpression AsSpan(BoundExpression value) => Convert(value, span.As(ViewKind.Readonly), value.Syntax, isExplicit: false);
    }

    /// <summary>The body of <c>&lt;contents T&gt;(a, b)</c>, of two spans, two maps or two sets.</summary>
    internal BoundBlock BindContentsBody(SyntaxNode syntax, FunctionSymbol function)
    {
        BoundExpression a = new BoundVariableExpression(syntax, function.Parameters[0]), b = new BoundVariableExpression(syntax, function.Parameters[1]);
        var statements = new List<BoundStatement>();
        var each = new List<BoundStatement>();
        var index = new LocalSymbol("<i>", Source, syntax.Span, TypeSymbol.I32, isMutable: false);
        BoundExpression position = new BoundVariableExpression(syntax, index), end;
        if (a.Type.IsSpan)
        {
            end = SpanLength(syntax, a);
            statements.Add(Unless(Same(syntax, end, SpanLength(syntax, b))));
            if (a.Type.ElementType!.Slots == 0)
            {
                // A type with a single value: the lengths say it all.
                statements.Add(new BoundReturn(syntax, True(syntax)));
                return new BoundBlock(syntax, statements);
            }

            each.Add(Unless(EqualsOf(syntax, new BoundElementAccess(syntax, a, position), new BoundElementAccess(syntax, b, position))));
        }
        else
        {
            StructSymbol owner = a.Type.Class!;
            end = MapField(syntax, a, owner.MapUsed);
            statements.Add(Unless(Same(syntax, MapField(syntax, a, owner.MapCount), MapField(syntax, b, owner.MapCount))));
            var found = new List<BoundStatement>();
            BoundExpression key = Held(found, EntryPart(syntax, a, position, owner.MapEntry.EntryKey), "<key>");
            BoundExpression other = Held(found, KeyCall(syntax, SynthesizedKind.KeyFind, b, key), "<other>");
            found.Add(Unless(Found(syntax, other)));
            if (!owner.IsSet && a.Type.MapValue!.Slots > 0)
            {
                found.Add(Unless(EqualsOf(syntax, EntryPart(syntax, a, position, owner.MapEntry.EntryValue), EntryPart(syntax, b, other, owner.MapEntry.EntryValue))));
            }

            // A removed entry stays in its place.
            each.Add(new BoundIf(syntax, Found(syntax, EntryPart(syntax, a, position, owner.MapEntry.EntryNext)), new BoundBlock(syntax, found), null));
        }

        statements.Add(new BoundForRange(syntax, index, IntLiteral(syntax, 0), end, isInclusive: false, new BoundBlock(syntax, each), new LabelSymbol("break", 0), new LabelSymbol("continue", 0)));
        statements.Add(new BoundReturn(syntax, True(syntax)));
        return new BoundBlock(syntax, statements);

        BoundIf Unless(BoundExpression condition) => new(syntax, new BoundUnary(syntax, UnaryOperator.LogicalNot, condition, null), new BoundReturn(syntax, False(syntax)), null);
    }

    /// <summary>A span of the elements of a fixed array, in a copy of the parameter in the memory of the frame.</summary>
    private BoundExpression ElementsOf(SyntaxNode syntax, List<BoundStatement> statements, BoundExpression parameter) =>
        Held(statements, FixedView(Held(statements, parameter, "<copy>"), syntax), "<elements>");

    private BoundForRange EachIndex(SyntaxNode syntax, int length, Func<BoundExpression, BoundStatement> body)
    {
        var index = new LocalSymbol("<i>", Source, syntax.Span, TypeSymbol.I32, isMutable: false);
        return new BoundForRange(syntax, index, IntLiteral(syntax, 0), IntLiteral(syntax, length), isInclusive: false, body(new BoundVariableExpression(syntax, index)), new LabelSymbol("break", 0), new LabelSymbol("continue", 0));
    }

    /// <summary>The body of <c>&lt;hash T&gt;(a)</c>: <c>h = h * C + hash(part)</c> for each part, those of the case for an enum.</summary>
    internal BoundBlock BindHashBody(SyntaxNode syntax, FunctionSymbol function)
    {
        BoundExpression a = new BoundVariableExpression(syntax, function.Parameters[0]);
        TypeSymbol type = a.Type;
        var statements = new List<BoundStatement>();
        if (type.IsNullable)
        {
            statements.Add(new BoundIf(syntax, IsNull(syntax, a), new BoundReturn(syntax, IntLiteral(syntax, 0)), null));
            statements.Add(new BoundReturn(syntax, HashOf(syntax, Narrow(a))));
            return new BoundBlock(syntax, statements);
        }

        var local = new LocalSymbol("<hash>", Source, syntax.Span, TypeSymbol.I32, isMutable: true);
        BoundExpression hash = new BoundVariableExpression(syntax, local);
        BoundStatement Combine(BoundExpression part) => Statement(new BoundAssignment(syntax, local,
            new BoundBinary(syntax, BinaryOperator.Add, new BoundBinary(syntax, BinaryOperator.Multiply, hash, IntLiteral(syntax, unchecked((int)HashFactor)), TypeSymbol.I32, null), HashOf(syntax, part), TypeSymbol.I32, null)));

        if (type.Special == SpecialType.DataEnum)
        {
            statements.Add(new BoundLocalDeclaration(syntax, local, PartOf(syntax, a, 0)));
            foreach (EnumCaseSymbol enumCase in type.Struct!.Cases)
            {
                BoundStatement[] parts = [.. enumCase.Fields.Where(f => f.Type.Slots > 0).Select(f => Combine(PartOf(syntax, a, f.Part)))];
                if (parts.Length > 0)
                {
                    statements.Add(new BoundIf(syntax, Same(syntax, PartOf(syntax, a, 0), IntLiteral(syntax, enumCase.Ordinal)), new BoundBlock(syntax, [.. parts, new BoundReturn(syntax, hash)]), null));
                }
            }
        }
        else if (type.IsFixedArray && type.Leaves.Count > MaxComparedInPlace)
        {
            BoundExpression elements = ElementsOf(syntax, statements, a);
            statements.Add(new BoundLocalDeclaration(syntax, local, IntLiteral(syntax, 0)));
            statements.Add(EachIndex(syntax, type.FixedLength, i => Combine(new BoundElementAccess(syntax, elements, i))));
        }
        else
        {
            statements.Add(new BoundLocalDeclaration(syntax, local, IntLiteral(syntax, 0)));
            for (int i = 0; i < type.Members.Count; i++)
            {
                if (type.Members[i].Type.Slots > 0)
                {
                    statements.Add(Combine(PartOf(syntax, a, i)));
                }
            }
        }

        statements.Add(new BoundReturn(syntax, hash));
        return new BoundBlock(syntax, statements);
    }

    /// <summary>
    /// The body of a function that works on a reference whose class is not known: when its class says itself when two
    /// objects are equal, it has the interface of the compiler; otherwise the runtime does it.
    /// </summary>
    internal BoundBlock BindObjectBody(SyntaxNode syntax, FunctionSymbol function, SynthesizedKind kind, StructSymbol contract, FunctionSymbol method, FunctionSymbol otherwise)
    {
        BoundExpression[] parameters = [.. function.Parameters.Select(p => new BoundVariableExpression(syntax, p))];
        var known = new BoundConversion(syntax, parameters[0], contract.Type, isExplicit: false, null);
        BoundExpression result = BoundCall.Create(syntax, method, parameters[1..], [], known);
        return new BoundBlock(syntax,
        [
            new BoundIf(syntax, new BoundTypeTest(syntax, parameters[0], contract.Type), new BoundReturn(syntax, kind == SynthesizedKind.KeyHash ? Mixed(syntax, result) : result), null),
            new BoundReturn(syntax, CallOf(syntax, otherwise, parameters)),
        ]);
    }

    /// <summary>The body of the methods that give a class, or a box, the interface of the compiler.</summary>
    internal BoundBlock BindContractBody(SyntaxNode syntax, FunctionSymbol method)
    {
        BoundExpression self = new BoundVariableExpression(syntax, method.This!);
        StructSymbol type = method.Owner!;
        if (method.Name != "equals")
        {
            BoundExpression held = type.Boxed is null ? self : Unboxed(syntax, self);
            return new BoundBlock(syntax, [new BoundReturn(syntax, method.Name == "hash" ? HashOf(syntax, held) : TextOf(syntax, held))]);
        }

        BoundExpression other = new BoundVariableExpression(syntax, method.Parameters[0]);
        if ((type.Boxed is { } value ? value.Struct : type)?.AnyEquality is { } any)
        {
            // It never gets null.
            BoundExpression call = EqualsCall(syntax, any, type.Boxed is null ? self : Unboxed(syntax, self), new BoundConversion(syntax, other, TypeSymbol.Any, isExplicit: false, null));
            return new BoundBlock(syntax,
            [
                new BoundIf(syntax, IsNull(syntax, other), new BoundReturn(syntax, False(syntax)), null),
                new BoundReturn(syntax, call),
            ]);
        }

        TypeSymbol taken = type.Boxed is not null ? type.Type : type.Equality is { } own ? own.Parameters[0].Type.Writable : null!;
        if (taken is null)
        {
            // It replaces only its hash.
            return new BoundBlock(syntax, [new BoundReturn(syntax, Same(syntax, self, other))]);
        }

        BoundExpression known = new BoundConversion(syntax, other, taken, isExplicit: false, null);
        BoundExpression equal = type.Boxed is null ? EqualsCall(syntax, type.Equality!, self, known) : EqualsOf(syntax, Unboxed(syntax, self), Unboxed(syntax, known));
        return new BoundBlock(syntax,
        [
            new BoundIf(syntax, new BoundTypeTest(syntax, other, taken), new BoundReturn(syntax, equal), null),
            new BoundReturn(syntax, False(syntax)),
        ]);
    }

    // Keys of maps and sets.

    /// <summary>
    /// The function that works on a key: an intrinsic for those that the runtime compares, and for others one of the
    /// compiler, for the type of the map.
    /// </summary>
    private FunctionSymbol KeyFunction(SyntaxNode syntax, SynthesizedKind kind, TypeSymbol map)
    {
        TypeSymbol key = map.Class!.MapKey!;
        if (_owner.IsChecking || ModuleBinder.IsPlainKey(key))
        {
            if (_owner.IsChecking)
            {
                NoteMethods(syntax, key, SynthesizedKind.Equals);
                NoteMethods(syntax, key, SynthesizedKind.Hash);
            }

            return ModuleBinder.PlainKeyFunction(kind, key);
        }

        return _owner.SynthesizedFunction(map, kind, syntax);
    }

    /// <summary>The entry of a key, or <c>KeyNotFoundException</c>; as the target of <c>=</c>, lowering makes it an insertion.</summary>
    private BoundCall KeyAt(SyntaxNode syntax, BoundExpression map, BoundExpression key, bool isPlace)
    {
        BoundCall at = KeyCall(syntax, SynthesizedKind.KeyAt, map, key);
        if (isPlace)
        {
            at.Function.MapInsertion ??= KeyFunction(syntax, SynthesizedKind.KeyInsert, map.Type);
        }

        return at;
    }

    /// <summary>A call of a function of a map, with the map and the key.</summary>
    private BoundCall KeyCall(SyntaxNode syntax, SynthesizedKind kind, BoundExpression map, BoundExpression key) =>
        CompilerCall(syntax, KeyFunction(syntax, kind, map.Type), map, key);

    /// <summary>
    /// The body of a function of a map whose keys the script compares:
    /// <c>let h = hash(key); for (var i = first(map, h); i != -1; i = next(map, i)) if entries[i].key == key …</c>.
    /// </summary>
    internal BoundBlock BindKeyBody(SyntaxNode syntax, FunctionSymbol function, SynthesizedKind kind)
    {
        BoundExpression map = new BoundVariableExpression(syntax, function.Parameters[0]), key = new BoundVariableExpression(syntax, function.Parameters[1]);
        StructSymbol owner = map.Type.Class!;
        var statements = new List<BoundStatement>();
        if (kind is SynthesizedKind.KeyAt or SynthesizedKind.KeyRemove)
        {
            BoundExpression found = Held(statements, KeyCall(syntax, SynthesizedKind.KeyFind, map, key), "<i>");
            BoundExpression missing = new BoundBinary(syntax, BinaryOperator.Equal, found, IntLiteral(syntax, -1), TypeSymbol.Bool, null);
            if (kind == SynthesizedKind.KeyAt)
            {
                statements.Add(new BoundIf(syntax, missing, Statement(CallOf(syntax, IntrinsicFunctions.KeyNotFound)), null));
                statements.Add(new BoundReturn(syntax, found));
                return new BoundBlock(syntax, statements);
            }

            statements.Add(new BoundIf(syntax, missing, new BoundReturn(syntax, False(syntax)), null));
            statements.Add(Statement(CallOf(syntax, IntrinsicFunctions.MapRemoveAt, map, found)));
            statements.Add(new BoundReturn(syntax, True(syntax)));
            return new BoundBlock(syntax, statements);
        }

        BoundExpression hash = Held(statements, KeyHash(syntax, key), "<hash>");
        var place = new LocalSymbol("<i>", Source, syntax.Span, TypeSymbol.I32, isMutable: true);
        BoundExpression index = new BoundVariableExpression(syntax, place);
        statements.Add(new BoundLocalDeclaration(syntax, place, CallOf(syntax, IntrinsicFunctions.MapFirst, map, hash)));
        if (key.Type.Slots == 0)
        {
            // A type with a single value: any entry has it.
            statements.Add(new BoundIf(syntax, Found(syntax, index), new BoundReturn(syntax, kind == SynthesizedKind.KeyAdd ? IntLiteral(syntax, -1) : index), null));
            AddMissing(statements);
            return new BoundBlock(syntax, statements);
        }

        var each = new List<BoundStatement>();
        BoundExpression kept = Held(each, EntryPart(syntax, map, index, owner.MapEntry.EntryKey), "<key>");
        each.Add(new BoundIf(syntax, EqualsOf(syntax, key, kept), new BoundReturn(syntax, kind == SynthesizedKind.KeyAdd ? IntLiteral(syntax, -1) : index), null));
        each.Add(Statement(new BoundAssignment(syntax, place, CallOf(syntax, IntrinsicFunctions.MapNext, map, index))));
        statements.Add(new BoundWhile(syntax, Found(syntax, index), new BoundBlock(syntax, each), new LabelSymbol("break", 0), new LabelSymbol("continue", 0)));
        AddMissing(statements);
        return new BoundBlock(syntax, statements);

        void AddMissing(List<BoundStatement> statements)
        {
            if (kind == SynthesizedKind.KeyFind)
            {
                statements.Add(new BoundReturn(syntax, IntLiteral(syntax, -1)));
                return;
            }

            statements.Add(Statement(new BoundAssignment(syntax, place, CallOf(syntax, IntrinsicFunctions.MapAppend, map, hash))));
            if (key.Type.Slots > 0)
            {
                statements.Add(Statement(new BoundAssignment(syntax, EntryPart(syntax, map, index, owner.MapEntry.EntryKey), key)));
            }

            statements.Add(new BoundReturn(syntax, index));
        }
    }
}

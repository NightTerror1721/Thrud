using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>
/// <c>Map&lt;K, V&gt;</c> and <c>Set&lt;T&gt;</c>, classes of the compiler over a hash table of the runtime
/// (<see cref="StructSymbol.MapKey"/>). Finding, adding and removing a key are intrinsics, which give the index of
/// its entry; the value is then read or written in the array of entries, as an element of an array is, and
/// <c>for</c> walks that array in the order the keys were added.
/// </summary>
internal sealed partial class Binder
{
    private static readonly HashSet<string> s_laterMapMembers = ["getOrAdd", "keys", "values", "contentEquals"];

    private static readonly HashSet<string> s_laterSetMembers =
    [
        "union", "intersect", "except", "isSubsetOf", "first", "last", "indexOf", "find", "findIndex", "filter", "map",
        "any", "all", "count", "sum", "min", "max", "minBy", "maxBy", "reduce", "sort", "sortBy", "sorted",
        "reversed", "distinct", "indexed", "join", "equals", "contentEquals",
    ];

    private static BoundFieldAccess MapField(SyntaxNode syntax, BoundExpression map, FieldSymbol field) =>
        new(syntax, map, field.Member, field, field.Name);

    /// <summary>A part of the entry at an index: <c>map.entries[index].part</c>.</summary>
    private static BoundFieldAccess EntryPart(SyntaxNode syntax, BoundExpression map, BoundExpression index, FieldSymbol part) =>
        new(syntax, new BoundElementAccess(syntax, MapField(syntax, map, map.Type.Class!.MapEntries), index), part.Member, part, part.Name);

    private static BoundExpression Found(SyntaxNode syntax, BoundExpression index) =>
        new BoundBinary(syntax, BinaryOperator.NotEqual, index, IntLiteral(syntax, -1), TypeSymbol.Bool, null);

    /// <summary>
    /// Keys of this part: numbers, <c>bool</c>, <c>char</c>, enums without data and references, which the runtime
    /// compares by their bits, strings by their contents. Others wait for <c>equals</c> and <c>hash()</c> (phase 9).
    /// </summary>
    private bool CheckKey(SyntaxNode syntax, TypeSymbol key)
    {
        if (key.IsError)
        {
            return false;
        }

        if (key.Special is >= SpecialType.Bool and <= SpecialType.F64 or SpecialType.Enum or SpecialType.String or SpecialType.Class or SpecialType.Array)
        {
            return true;
        }

        Error(Codes.NotSupportedYet, syntax, $"keys of type {key.Name}");
        return false;
    }

    /// <summary><c>Map&lt;K, V&gt;</c> or <c>Set&lt;T&gt;</c> written as a type.</summary>
    private TypeSymbol? BindMapType(NamedTypeSyntax syntax)
    {
        if (syntax is not { Path.Names: [{ ValueText: "Map" or "Set" } name], TypeArguments.Arguments.Items: var arguments } || Lookup(name.ValueText) is not null)
        {
            return null;
        }

        bool isMap = name.ValueText == "Map";
        if (arguments.Count != (isMap ? 2 : 1))
        {
            return null;
        }

        if (arguments[0] is not TypeSyntax keySyntax || (isMap && arguments[1] is not TypeSyntax))
        {
            return TypeSymbol.Error;
        }

        TypeSymbol key = BindValueType(keySyntax);
        TypeSymbol? value = isMap ? BindValueType((TypeSyntax)arguments[1]) : null;
        if (!CheckKey(keySyntax, key) || value is { IsError: true })
        {
            return TypeSymbol.Error;
        }

        return value is null ? key.SetOf : key.MapOf(value);
    }

    // Making maps.

    /// <summary><c>Map&lt;K, V&gt;()</c>, <c>Set&lt;T&gt;()</c>, or <c>Map()</c> and <c>Set()</c> where the type is known: empty.</summary>
    private BoundExpression BindMapCreation(InvocationSyntax syntax, bool isMap, IReadOnlyList<SyntaxNode>? written, TypeSymbol? target)
    {
        TypeSymbol? type = null;
        if (written is not null)
        {
            if (written.Any(t => t is not TypeSyntax))
            {
                return new BoundErrorExpression(syntax);
            }

            TypeSyntax[] types = [.. written.Cast<TypeSyntax>()];
            if (types.Length != (isMap ? 2 : 1))
            {
                Error(Codes.NotSupportedYet, syntax.Target, isMap ? "Map with other than two type arguments" : "Set with other than one type argument");
                return new BoundErrorExpression(syntax);
            }

            TypeSymbol key = BindValueType(types[0]);
            TypeSymbol? value = isMap ? BindValueType(types[1]) : null;
            if (!CheckKey(types[0], key) || value is { IsError: true })
            {
                return new BoundErrorExpression(syntax);
            }

            type = value is null ? key.SetOf : key.MapOf(value);
        }
        else if (target?.NonNull is { } expected && (isMap ? expected.IsMap : expected.IsSet))
        {
            type = expected;
        }

        if (syntax.Arguments.Arguments.Items.Count > 0)
        {
            foreach (ArgumentSyntax argument in syntax.Arguments.Arguments.Items)
            {
                if (argument.Value is ExpressionSyntax value)
                {
                    BindValue(value, null);
                }
            }

            Error(Codes.NoMatchingOverload, syntax, isMap ? "Map" : "Set", "()");
            return new BoundErrorExpression(syntax);
        }

        if (type is null)
        {
            Error(isMap ? Codes.MapTypes : Codes.ListElementType, syntax.Target);
            return new BoundErrorExpression(syntax);
        }

        var statements = new List<BoundStatement>();
        BoundExpression map = NewMap(syntax, type, statements, 0);
        return Block(syntax, statements, map);
    }

    /// <summary>
    /// A new map or set with room for <paramref name="capacity"/> entries, added to <paramref name="statements"/>:
    /// <c>let &lt;map&gt; = Map(); &lt;map&gt;.entries = NewArray(capacity)</c>. Gives the read of <c>&lt;map&gt;</c>.
    /// </summary>
    private BoundExpression NewMap(SyntaxNode syntax, TypeSymbol type, List<BoundStatement> statements, int capacity)
    {
        BoundExpression map = Held(statements, new BoundCall(syntax, type.Class!.ListConstructor!, [], []), "<map>");
        TypeSymbol entries = type.Class.MapEntries.Type;
        statements.Add(Statement(new BoundAssignment(syntax, MapField(syntax, map, type.Class.MapEntries), new BoundNewArray(syntax, entries, IntLiteral(syntax, capacity)))));
        return map;
    }

    /// <summary><c>[k: v]</c> where a map is expected, <c>[a, b]</c> where a set is: each entry added in its turn.</summary>
    private BoundExpression BindMapLiteral(ExpressionSyntax syntax, TypeSymbol type)
    {
        StructSymbol owner = type.Class!;
        bool isMap = !owner.IsSet;
        if (isMap ? syntax is not MapExpressionSyntax : syntax is not CollectionExpressionSyntax)
        {
            Error(Codes.LiteralShape, syntax, type.Name, isMap ? "write [k: v], or [:] when it is empty" : "write [a, b], or [] when it is empty");
            BindElementsForErrors(syntax);
            return new BoundErrorExpression(syntax);
        }

        var keys = new List<BoundExpression>();
        var values = new List<BoundExpression>();
        if (!BindEntries(syntax, owner.MapKey!, owner.MapValue, keys, values))
        {
            return new BoundErrorExpression(syntax);
        }

        return FillMap(syntax, type, keys, values);
    }

    /// <summary>The keys, and values, of a literal, converted; false after an error.</summary>
    private bool BindEntries(ExpressionSyntax syntax, TypeSymbol? key, TypeSymbol? value, List<BoundExpression> keys, List<BoundExpression> values)
    {
        bool failed = false;
        IEnumerable<SyntaxNode> items = syntax is MapExpressionSyntax map ? map.Entries.Items : ((CollectionExpressionSyntax)syntax).Elements.Items;
        var constants = new HashSet<(TypeSymbol, ulong)>();
        var texts = new HashSet<string>(StringComparer.Ordinal);
        foreach (SyntaxNode item in items)
        {
            if (item is SpreadElementSyntax spread)
            {
                Error(Codes.NotSupportedYet, spread, "spreads");
                BindValue(spread.Value, null);
                failed = true;
                continue;
            }

            ExpressionSyntax keySyntax = item is MapEntrySyntax entry ? entry.Key : (ExpressionSyntax)item;
            BoundExpression bound = key is null ? BindValue(keySyntax, null) : BindConverted(keySyntax, key);
            failed |= bound.Type.IsError;
            keys.Add(bound);
            if (item is MapEntrySyntax pair)
            {
                BoundExpression boundValue = value is null ? BindValue(pair.Value, null) : BindConverted(pair.Value, value);
                failed |= boundValue.Type.IsError;
                values.Add(boundValue);

                // A repeated constant key is an error in a map; a set keeps one.
                bool repeated = bound switch
                {
                    BoundStringLiteral text => !texts.Add(text.Value),
                    { Constant: { } constant } => !constants.Add((bound.Type, constant.Bits)),
                    _ => false,
                };
                if (repeated && !bound.Type.IsError)
                {
                    Error(Codes.RepeatedKey, pair.Key, TextOf(pair.Key));
                    failed = true;
                }
            }
        }

        return !failed;
    }

    /// <summary><c>[k: v]</c> where nothing is expected: a map of the closest common types of its keys and its values.</summary>
    private BoundExpression BindInferredMap(MapExpressionSyntax syntax)
    {
        var keys = new List<BoundExpression>();
        var values = new List<BoundExpression>();
        if (!BindEntries(syntax, null, null, keys, values))
        {
            return new BoundErrorExpression(syntax);
        }

        if (keys.Count == 0)
        {
            Error(Codes.MapTypes, syntax);
            return new BoundErrorExpression(syntax);
        }

        if (Common(keys, "keys") is not { } key || Common(values, "values") is not { } value || !CheckKey(syntax, key))
        {
            return new BoundErrorExpression(syntax);
        }

        for (int i = 0; i < keys.Count; i++)
        {
            keys[i] = Convert(keys[i], key, keys[i].Syntax, isExplicit: false);
            values[i] = Convert(values[i], value, values[i].Syntax, isExplicit: false);
        }

        return FillMap(syntax, key.MapOf(value), keys, values);

        TypeSymbol? Common(List<BoundExpression> parts, string what)
        {
            BoundExpression probe = parts[0];
            TypeSymbol common = probe.Type;
            for (int i = 1; i < parts.Count; i++)
            {
                BoundExpression other = parts[i];
                if (CommonType(ref probe, ref other) is not { } shared)
                {
                    Error(Codes.MapEntryTypes, parts[i].Syntax, what, common.Name, parts[i].Type.Name);
                    return null;
                }

                common = shared;
            }

            if (!common.HasValue || common.Special == SpecialType.Null)
            {
                Error(Codes.MapTypes, syntax);
                return null;
            }

            return RejectStackOnly(common, syntax) ? null : common;
        }
    }

    /// <summary>A new map or set with room for its entries, then each one added: <c>&lt;map&gt;[k] = v</c>, or <c>add(&lt;set&gt;, x)</c>.</summary>
    private BoundExpression FillMap(SyntaxNode syntax, TypeSymbol type, List<BoundExpression> keys, List<BoundExpression> values)
    {
        StructSymbol owner = type.Class!;
        var statements = new List<BoundStatement>();
        BoundExpression map = NewMap(syntax, type, statements, keys.Count);
        for (int i = 0; i < keys.Count; i++)
        {
            SyntaxNode at = keys[i].Syntax;
            statements.Add(Statement(owner.IsSet
                ? CallOf(at, IntrinsicFunctions.MapAdd(owner.MapKey!), map, keys[i])
                : new BoundAssignment(at, EntryPart(at, map, CallOf(at, IntrinsicFunctions.MapAt(owner.MapKey!), map, keys[i]), owner.MapEntry.EntryValue), values[i])));
        }

        return Block(syntax, statements, map);
    }

    // Values.

    /// <summary>
    /// <c>map[k]</c>: <c>map.entries[at(map, k)].value</c>, where <c>at</c> throws <c>KeyNotFoundException</c>. As
    /// the target of <c>=</c>, lowering makes it an insertion, after the value. A map that is not in a variable or
    /// a field is held.
    /// </summary>
    private BoundExpression BindMapElement(ElementAccessSyntax syntax, BoundExpression map)
    {
        IReadOnlyList<ExpressionSyntax> indexes = syntax.Indexes.Items;
        StructSymbol owner = map.Type.Class!;
        if (indexes.Count != 1)
        {
            Error(Codes.IndexCount, syntax, map.Type.Name, 1, indexes.Count);
            foreach (ExpressionSyntax extra in indexes)
            {
                BindValue(extra, null);
            }

            return new BoundErrorExpression(syntax);
        }

        BoundExpression key = syntax == _placeSyntax ? BindConverted(indexes[0], owner.MapKey!) : BindSoughtKey(indexes[0], owner.MapKey!);
        if (key.Type.IsError)
        {
            return key;
        }

        if (syntax == _placeSyntax)
        {
            // Assigning may add the key.
            _codeCalls++;
        }

        var statements = new List<BoundStatement>();
        if (!Rereadable(map))
        {
            if (syntax == _placeSyntax)
            {
                Error(Codes.NotSupportedYet, syntax.Target, "assigning a value of a map that is not in a variable or a field");
                return new BoundErrorExpression(syntax);
            }

            map = Held(statements, map, "<map>");
        }

        BoundExpression value = EntryPart(syntax, map, CallOf(syntax, IntrinsicFunctions.MapAt(owner.MapKey!), map, key), owner.MapEntry.EntryValue);
        return Block(syntax, statements, value);
    }

    private BoundExpression BindMapProperty(MemberAccessSyntax syntax, BoundExpression map, string name, SyntaxToken nameToken)
    {
        if (name == "length")
        {
            if (syntax == _placeSyntax)
            {
                Error(Codes.NotAssignable, syntax);
                return new BoundErrorExpression(syntax);
            }

            return MapField(syntax, map, map.Type.Class!.MapCount);
        }

        return MapMemberError(syntax, nameToken, map.Type, name);
    }

    private BoundExpression MapMemberError(SyntaxNode syntax, SyntaxElement name, TypeSymbol type, string member)
    {
        if ((type.IsSet ? s_laterSetMembers : s_laterMapMembers).Contains(member))
        {
            Error(Codes.NotSupportedYet, syntax, $"{(type.IsSet ? "Set" : "Map")}.{member}");
        }
        else
        {
            Error(Codes.NoMember, name, type.Name, member);
        }

        return new BoundErrorExpression(syntax);
    }

    /// <summary>A key only to look for, which is not kept: a read-only view of one is enough.</summary>
    private BoundExpression BindSoughtKey(ExpressionSyntax syntax, TypeSymbol key)
    {
        BoundExpression sought = BindValue(syntax, key);
        return Convert(sought, key.As(sought.Type.View), syntax, isExplicit: false);
    }

    /// <summary>The methods of maps and sets.</summary>
    private BoundExpression BindMapCall(InvocationSyntax syntax, BoundExpression map, MemberAccessSyntax member, IReadOnlyList<ArgumentSyntax> arguments)
    {
        string name = member.Name.ValueText;
        StructSymbol owner = map.Type.Class!;
        TypeSymbol key = owner.MapKey!;
        bool isSet = owner.IsSet;
        string kind = isSet ? "Set" : "Map";
        if (name is "add" or "remove" or "clear" && !CanChangeThrough(map, syntax, $"'{name}' changes it"))
        {
            BindArgumentsForErrors(syntax.Arguments);
            return new BoundErrorExpression(syntax);
        }

        switch (name)
        {
            case "containsKey" when !isSet && PlainArguments(arguments, 1):
            case "contains" when isSet && PlainArguments(arguments, 1):
            {
                BoundExpression probe = BindSoughtKey((ExpressionSyntax)arguments[0].Value, key);
                return probe.Type.IsError ? probe : Found(syntax, CallOf(syntax, IntrinsicFunctions.MapFind(key), map, probe));
            }

            case "get" when !isSet && PlainArguments(arguments, 1):
                return BindMapGet(syntax, map, BindSoughtKey((ExpressionSyntax)arguments[0].Value, key));
            case "add" when isSet && PlainArguments(arguments, 1):
            {
                _codeCalls++;
                BoundExpression item = BindConverted((ExpressionSyntax)arguments[0].Value, key);
                return item.Type.IsError ? item : Found(syntax, CallOf(syntax, IntrinsicFunctions.MapAdd(key), map, item));
            }

            case "add" when !isSet && PlainArguments(arguments, 2):
                _codeCalls++;
                return BindMapAdd(syntax, map, BindConverted((ExpressionSyntax)arguments[0].Value, key), BindConverted((ExpressionSyntax)arguments[1].Value, owner.MapValue!));
            case "remove" when PlainArguments(arguments, 1):
            {
                _codeCalls++;
                BoundExpression probe = BindSoughtKey((ExpressionSyntax)arguments[0].Value, key);
                if (probe.Type.IsError)
                {
                    return probe;
                }

                return isSet ? CallOf(syntax, IntrinsicFunctions.MapRemove(key), map, probe) : BindMapRemove(syntax, map, probe);
            }

            case "clear" when arguments.Count == 0:
                _codeCalls++;
                return CallOf(syntax, IntrinsicFunctions.MapClear, map);
            default:
                foreach (ArgumentSyntax argument in arguments)
                {
                    if (argument.Value is ExpressionSyntax value)
                    {
                        BindValue(value, null);
                    }
                }

                string? signature = (name, isSet) switch
                {
                    ("containsKey" or "get", false) or ("contains", true) or ("remove", _) or ("add", true) => $"({key.Name})",
                    ("add", false) => $"({key.Name}, {owner.MapValue!.Name})",
                    ("clear", _) => "()",
                    _ => null,
                };
                if (signature is not null)
                {
                    Error(Codes.NoMatchingOverload, syntax, $"{kind}.{name}", signature);
                    return new BoundErrorExpression(syntax);
                }

                return MapMemberError(syntax, member.Name, map.Type, name);
        }
    }

    /// <summary><c>map.get(k)</c>: <c>{ let &lt;i&gt; = find(map, k); &lt;i&gt; != -1 ? map.entries[&lt;i&gt;].value : null }</c>.</summary>
    private BoundExpression BindMapGet(SyntaxNode syntax, BoundExpression map, BoundExpression key)
    {
        if (key.Type.IsError)
        {
            return key;
        }

        StructSymbol owner = map.Type.Class!;
        var statements = new List<BoundStatement>();
        BoundExpression target = Rereadable(map) ? map : Held(statements, map, "<map>");
        BoundExpression index = Held(statements, CallOf(syntax, IntrinsicFunctions.MapFind(owner.MapKey!), target, key), "<i>");
        TypeSymbol result = map.Type.MapValue!.Nullable;
        MarkValueBranches();
        // The null last, so that a ?? after it can take its place.
        var value = new BoundConditional(syntax, Found(syntax, index),
            Convert(EntryPart(syntax, target, index, owner.MapEntry.EntryValue), result, syntax, isExplicit: false),
            Convert(new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Null, 0)), result, syntax, isExplicit: false), result);
        return Block(syntax, statements, value);
    }

    /// <summary>
    /// <c>map.add(k, v)</c>: <c>{ let &lt;i&gt; = add(map, k); if &lt;i&gt; != -1 { map.entries[&lt;i&gt;].value = v } &lt;i&gt; != -1 }</c>,
    /// with <c>v</c> evaluated before the key is added.
    /// </summary>
    private BoundExpression BindMapAdd(SyntaxNode syntax, BoundExpression map, BoundExpression key, BoundExpression value)
    {
        if (key.Type.IsError || value.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        StructSymbol owner = map.Type.Class!;
        var statements = new List<BoundStatement>();
        BoundExpression target = HeldList(statements, map, key);
        BoundExpression probe = Steady(key) ? key : Held(statements, key, "<key>");
        BoundExpression item = Steady(value) ? value : Held(statements, value, "<value>");
        BoundExpression index = Held(statements, CallOf(syntax, IntrinsicFunctions.MapAdd(owner.MapKey!), target, probe), "<i>");
        statements.Add(new BoundIf(syntax, Found(syntax, index), Statement(new BoundAssignment(syntax, EntryPart(syntax, target, index, owner.MapEntry.EntryValue), item)), null));
        return Block(syntax, statements, Found(syntax, index));
    }

    /// <summary>
    /// <c>map.remove(k)</c>: <c>{ let &lt;i&gt; = find(map, k); &lt;i&gt; != -1 ? { let &lt;v&gt; = map.entries[&lt;i&gt;].value;
    /// remove_at(map, &lt;i&gt;); &lt;v&gt; } : null }</c>. The value is copied out before its place is released.
    /// </summary>
    private BoundExpression BindMapRemove(SyntaxNode syntax, BoundExpression map, BoundExpression key)
    {
        StructSymbol owner = map.Type.Class!;
        var statements = new List<BoundStatement>();
        BoundExpression target = Rereadable(map) ? map : Held(statements, map, "<map>");
        BoundExpression index = Held(statements, CallOf(syntax, IntrinsicFunctions.MapFind(owner.MapKey!), target, key), "<i>");
        TypeSymbol result = map.Type.MapValue!.Nullable;
        var taken = new List<BoundStatement>();
        BoundExpression old = Held(taken, EntryPart(syntax, target, index, owner.MapEntry.EntryValue), "<value>");
        taken.Add(Statement(CallOf(syntax, IntrinsicFunctions.MapRemoveAt, target, index)));
        MarkValueBranches();
        var value = new BoundConditional(syntax, Found(syntax, index),
            new BoundBlockExpression(syntax, taken, Convert(old, result, syntax, isExplicit: false)),
            Convert(new BoundLiteral(syntax, new ConstantValue(TypeSymbol.Null, 0)), result, syntax, isExplicit: false), result);
        return Block(syntax, statements, value);
    }

    // For.

    /// <summary>
    /// <c>for (k, v) in map</c> and <c>for x in set</c>: a counter over the places used of the array of entries,
    /// which skips removed ones, so keys come in the order they were added. When the body calls nothing that could
    /// change the map, the array and the number of places are read once; otherwise each turn checks the version,
    /// and throws <c>InvalidOperationException</c> if a key came or went, before it reads the entry.
    /// </summary>
    private BoundStatement BindForMap(ForStatementSyntax syntax, BoundExpression map)
    {
        SyntaxNode at = syntax.Collection;
        StructSymbol owner = map.Type.Class!;
        StructSymbol entry = owner.MapEntry;
        var before = new List<BoundStatement>();
        BoundExpression held = Steady(map) ? map : Held(before, map, "<map>");
        var index = new LocalSymbol("<i>", Source, at.Span, TypeSymbol.I32, isMutable: false);

        Scope? saved = _scope;
        _scope = new Scope(_scope);
        LocalSymbol? keyVariable = null, valueVariable = null, pairVariable = null;
        TypeSymbol key = map.Type.MapKey!;
        TypeSymbol? value = map.Type.MapValue;
        switch (syntax.Binding)
        {
            case NameBindingSyntax name:
            {
                TypeSymbol type = value is null ? key : _owner.Module.TupleType([key, value], [null, null]);
                var variable = new LocalSymbol(name.Name.ValueText, Source, name.Name.Span, type, isMutable: false);
                if (!name.Name.IsMissing)
                {
                    Declare(variable, name.Name);
                }

                if (value is null)
                {
                    keyVariable = variable;
                }
                else
                {
                    pairVariable = variable;
                }

                break;
            }

            case TupleBindingSyntax { Elements.Items: [var first, var second] } when value is not null:
                keyVariable = ForPart(first, key);
                valueVariable = ForPart(second, value);
                break;
            case DiscardBindingSyntax:
                break;
            default:
                Error(Codes.NotSupportedYet, syntax.Binding, "this destructuring");
                break;
        }

        ForgetAssignedIn(syntax);
        int calls = _codeCalls;
        LoopContext loop = EnterLoop(syntax.Label);
        BoundStatement body = BindEmbedded(syntax.Body);
        LeaveLoop();
        _scope = saved;
        bool mayChange = _codeCalls != calls;

        if (syntax.RefKeyword is { } refKeyword)
        {
            Error(Codes.ForRefCollection, refKeyword, map.Type.Name);
        }

        var position = new BoundVariableExpression(syntax.Binding, index);
        var each = new List<BoundStatement>();
        if (mayChange)
        {
            // Every key added or removed changes the version: while it is the same, so are the array and the
            // places used, read once.
            BoundExpression version = Held(before, MapField(at, held, owner.MapVersion), "<version>");
            var changed = new BoundBinary(at, BinaryOperator.NotEqual, MapField(at, held, owner.MapVersion), version, TypeSymbol.Bool, null);
            each.Add(new BoundIf(at, changed, Statement(CallOf(at, IntrinsicFunctions.CollectionModified)), null));
        }

        BoundExpression source = Held(before, MapField(at, held, owner.MapEntries), "<entries>");
        BoundExpression used = Held(before, MapField(at, held, owner.MapUsed), "<used>");

        BoundExpression Part(FieldSymbol field) =>
            new BoundFieldAccess(syntax.Binding, new BoundElementAccess(syntax.Binding, source, position), field.Member, field, field.Name);

        var visible = new List<BoundStatement>();
        if (keyVariable is not null)
        {
            keyVariable.IsElementOfFor = !mayChange;
            visible.Add(new BoundLocalDeclaration(syntax.Binding, keyVariable, Part(entry.EntryKey)));
        }

        if (valueVariable is not null)
        {
            valueVariable.IsElementOfFor = !mayChange;
            visible.Add(new BoundLocalDeclaration(syntax.Binding, valueVariable, Part(entry.EntryValue)));
        }

        if (pairVariable is not null)
        {
            visible.Add(new BoundLocalDeclaration(syntax.Binding, pairVariable, new BoundAggregate(syntax.Binding, pairVariable.Type, [Part(entry.EntryKey), Part(entry.EntryValue)], [])));
        }

        visible.Add(body);
        var live = new BoundBinary(at, BinaryOperator.NotEqual, Part(entry.EntryNext), IntLiteral(at, -1), TypeSymbol.Bool, null);
        each.Add(new BoundIf(at, live, new BoundBlock(syntax.Body, visible), null));
        before.Add(new BoundForRange(syntax, index, IntLiteral(at, 0), used, isInclusive: false, new BoundBlock(syntax.Body, each), loop.Break, loop.Continue));
        return new BoundBlock(syntax, before);

        LocalSymbol? ForPart(BindingSyntax binding, TypeSymbol type)
        {
            switch (binding)
            {
                case NameBindingSyntax name:
                    var local = new LocalSymbol(name.Name.ValueText, Source, name.Name.Span, type, isMutable: false);
                    if (!name.Name.IsMissing)
                    {
                        Declare(local, name.Name);
                    }

                    return local;
                case DiscardBindingSyntax:
                    return null;
                default:
                    Error(Codes.NotSupportedYet, binding, "this destructuring");
                    return null;
            }
        }
    }
}

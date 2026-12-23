using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>Patterns, <c>match</c> as a statement and as an expression, and <c>is</c>.</summary>
internal sealed partial class Binder
{
    /// <summary>
    /// The names a pattern gives. The alternatives of <c>a | b</c> after the first reuse the locals of the first,
    /// so that every alternative writes the same ones.
    /// </summary>
    private sealed class PatternNames
    {
        public Dictionary<string, LocalSymbol> Bound { get; } = new(StringComparer.Ordinal);

        /// <summary>In an alternative after the first: the names the first one gave.</summary>
        public Dictionary<string, LocalSymbol>? Expected { get; init; }
    }

    private BoundPattern BindPattern(PatternSyntax syntax, TypeSymbol type, PatternNames names)
    {
        switch (syntax)
        {
            case DiscardPatternSyntax:
                return new BoundDiscardPattern(syntax, type);
            case BindingPatternSyntax binding:
                return BindBindingPattern(binding, binding.Name, type, names);
            case LiteralPatternSyntax literal:
                return BindLiteralPattern(literal, type);
            case RangePatternSyntax range:
                return BindRangePattern(range, type);
            case RelationalPatternSyntax relational:
                return BindRelationalPattern(relational, type);
            case CasePatternSyntax casePattern:
                return BindCasePattern(casePattern, casePattern.Type, casePattern.Name, casePattern.Fields, type, names);
            case TypePatternSyntax { Name: null, Type: NamedTypeSyntax { TypeArguments: null, Path.Names: { Count: >= 2 } path } }
                when StaticEnumCase(path) is { } named:
                // x is Rarity.Epic: the parser cannot tell a case from a type in a module.
                return BindCasePattern(syntax, null, path[^1], null, type, names, named.Owner);

            case TuplePatternSyntax tuple:
                return BindTuplePattern(tuple, type, names);
            case StructPatternSyntax structure:
                return BindStructPattern(structure, type, names);
            case OrPatternSyntax or:
                return BindOrPattern(or, type, names);
            case TypePatternSyntax typePattern:
                return BindTypePattern(typePattern, type, names);
            default:
                Error(Codes.NotSupportedYet, syntax, Describe(syntax.Kind));
                return new BoundDiscardPattern(syntax, type);
        }
    }

    /// <summary>
    /// <c>is Enemy</c> and <c>is Enemy e</c> on a reference: whether the object is of that class, or derives
    /// from it, or implements it. Never null.
    /// </summary>
    private BoundPattern BindTypePattern(TypePatternSyntax syntax, TypeSymbol type, PatternNames names)
    {
        TypeSymbol tested = BindValueType(syntax.Type);
        if (tested.IsError || type.IsError)
        {
            return new BoundDiscardPattern(syntax, type);
        }

        if (CastTarget(type, tested, syntax.Type, "is") is not { } target)
        {
            return new BoundDiscardPattern(syntax, type);
        }

        // A value is tested by its box, and the name holds what is in it.
        BoundBindingPattern? binding = null;
        if (syntax.Name is { } name && BindBindingPattern(syntax, name, target.Class is { Boxed: not null } || tested.IsNullable ? tested.As(target.View) : target, names) is BoundBindingPattern named)
        {
            binding = named;
        }

        return new BoundTypePattern(syntax, type, target, binding);
    }

    /// <summary>
    /// The class a test or a cast of a reference names, after reporting a value that is not a reference, a type
    /// that is not a class or an interface, and a test that can never succeed. For a struct or an enum that
    /// implements interfaces, and for any value type out of <c>any</c>, the class of its boxes.
    /// </summary>
    private TypeSymbol? CastTarget(TypeSymbol from, TypeSymbol to, SyntaxNode at, string what)
    {
        bool isAny = from.NonNull.IsAny;
        if (to.View == ViewKind.Const && !from.CanLendTo(to))
        {
            // The object does not say it.
            Error(Codes.CastToConst, at, to.Name);
            return null;
        }

        if (isAny && to.Parameter is { IsObject: false })
        {
            // What it is, each instance knows: an array or a collection has no class of its own in code that references share.
            if (GenericAround is { IsGenericDefinition: true } definition)
            {
                definition.Generic!.Shared.IsExact = true;
            }

            return to.As(from.View);
        }

        if (isAny && IsInstance)
        {
            // A T that is nullable: what an any holds is never null.
            to = to.NonNull;
        }

        if (from.NonNull.Parameter is { IsObject: false } || to.NonNull.Parameter is { IsObject: false })
        {
            Error(Codes.NotSupportedYet, at, "tests and casts of a type parameter that may be a value: give it a class constraint");
            return null;
        }

        if (!Conversions.IsObject(from))
        {
            Error(Codes.CastNeedsReference, at, what, from.Name);
            return null;
        }

        if (to.Struct is { Interfaces.Count: > 0 } || (isAny && to.IsHeldInBox))
        {
            NeedsTypeOf(to);
            if (!IsInstance && Conversions.ClassOf(from) is { } holds && !(isAny || to.Struct!.IsSubtypeOf(holds)))
            {
                Error(Codes.CastNeverSucceeds, at, holds.Name, to.Name);
                return null;
            }

            return _owner.Module.BoxFor(to).Type.As(from.View);
        }

        if (isAny && (to.IsString || to.IsArray || to.IsList || to.IsMap || to.IsSet || to.IsGenerator || to.IsCoroutine))
        {
            if (!HasOwnClass(to))
            {
                Error(Codes.NotSupportedYet, at, $"finding out whether an object is a {to.Name}: at run time, arrays and collections of references do not know of what");
                return null;
            }

            NeedsTypeOf(to);
            return to.As(from.View);
        }

        if (to.IsNullable || !Conversions.IsObject(to))
        {
            Error(Codes.CastNeedsReference, at, what, to.Name);
            return null;
        }

        // What is read-only stays so.
        NeedsTypeOf(to);
        to = to.As(from.View);
        if (Conversions.ClassOf(from) is not { } source || to.Class is not { } target || IsInstance)
        {
            // A type parameter can be any class, also one with which the test of an instance never succeeds.
            return to;
        }

        // A subclass may implement an interface that its parent does not: only a sealed class rules it out.
        bool possible = source.IsSubtypeOf(target) || target.IsSubtypeOf(source) || VariantTypes.SeenConverts(from.NonNull, to) || VariantTypes.SeenConverts(to, from.NonNull)
            || (source.IsInterface && !target.IsSealed) || (target.IsInterface && !source.IsSealed);
        if (!possible)
        {
            Error(Codes.CastNeverSucceeds, at, source.Name, target.Name);
            return null;
        }

        return to;
    }

    /// <summary>
    /// Whether every object of an array or a collection type has the class of that type. One of references may come
    /// from code that they share, where its class is that of any reference.
    /// </summary>
    private static bool HasOwnClass(TypeSymbol type)
    {
        return type.IsGenerator || type.IsCoroutine ? false
            : type.IsArray || type.IsList ? !IsShared((type.ElementType ?? type.ListElement)!)
            : (!type.IsMap && !type.IsSet) || !(IsShared(type.MapKey!) || (type.MapValue is { } value && IsShared(value)));

        static bool IsShared(TypeSymbol part) =>
            part.IsReference
            || (part.IsNullable && IsShared(part.Underlying!))
            || (part.IsFixedArray && IsShared(part.ElementType!))
            || part.Elements.Any(IsShared)
            || (part.Signature is { } signature && (signature.Parameters.Any(IsShared) || (signature.Result.HasValue && IsShared(signature.Result))))
            || part.Struct?.Generic?.Arguments.Any(IsShared) == true;
    }

    /// <summary>The case that <c>Enum.Case</c> or <c>items.Enum.Case</c> names.</summary>
    private EnumCaseSymbol? StaticEnumCase(SeparatedList<SyntaxToken> path)
    {
        StructSymbol? enumeration = path.Count == 2 ? Lookup(path[0].ValueText) as StructSymbol
            : ModuleNamed(path, path.Count - 2) is { } module && MembersOf(module, path[^2].ValueText, out _) is [StructSymbol inside] ? inside
            : null;
        return enumeration is { IsEnum: true } && enumeration.Lookup(path[^1].ValueText) is [EnumCaseSymbol enumCase] ? enumCase : null;
    }

    private BoundPattern BindBindingPattern(SyntaxNode syntax, SyntaxToken name, TypeSymbol type, PatternNames names)
    {
        if (name.IsMissing)
        {
            return new BoundDiscardPattern(syntax, type);
        }

        string text = name.ValueText;
        type = type.ForLocal;
        if (names.Bound.ContainsKey(text))
        {
            Error(Codes.PatternNameTwice, name, text);
            return new BoundDiscardPattern(syntax, type);
        }

        if (names.Expected is { } expected)
        {
            if (!expected.TryGetValue(text, out LocalSymbol? shared) || (!shared.Type.IsSameAs(type) && !shared.Type.IsError && !type.IsError))
            {
                Error(Codes.OrPatternNames, name, text);
                return new BoundDiscardPattern(syntax, type);
            }

            names.Bound.Add(text, shared);
            return new BoundBindingPattern(syntax, shared);
        }

        var local = new LocalSymbol(text, Source, name.Span, type, isMutable: false);
        Declare(local, name);
        names.Bound.Add(text, local);
        return new BoundBindingPattern(syntax, local);
    }

    /// <summary>Whether values of the type can be compared with a literal: numbers, char, bool and enums without data.</summary>
    private static bool IsComparable(TypeSymbol type) => type.IsNumeric || type == TypeSymbol.Char || type == TypeSymbol.Bool || type.IsSimpleEnum;

    private BoundPattern BindLiteralPattern(LiteralPatternSyntax syntax, TypeSymbol type)
    {
        if (type.IsError)
        {
            return new BoundDiscardPattern(syntax, type);
        }

        if (!IsComparable(type) || type.IsSimpleEnum)
        {
            BoundExpression value = BindValue(syntax.Value, null);
            if (!value.Type.IsError)
            {
                Error(Codes.PatternType, syntax, type.Name);
            }

            return new BoundDiscardPattern(syntax, type);
        }

        return BindConstantValue(syntax.Value, type) is { } constant
            ? new BoundConstantPattern(syntax, type, constant)
            : new BoundDiscardPattern(syntax, type);
    }

    private BoundPattern BindRangePattern(RangePatternSyntax syntax, TypeSymbol type)
    {
        if (type.IsError)
        {
            return new BoundDiscardPattern(syntax, type);
        }

        if (!(type.IsNumeric || type == TypeSymbol.Char))
        {
            Error(Codes.PatternType, syntax, type.Name);
            return new BoundDiscardPattern(syntax, type);
        }

        ConstantValue? low = syntax.Low is { } lowSyntax ? BindConstantValue(lowSyntax, type) : null;
        ConstantValue? high = BindConstantValue(syntax.High, type);
        if ((syntax.Low is not null && low is null) || high is not { } end)
        {
            return new BoundDiscardPattern(syntax, type);
        }

        return new BoundRangePattern(syntax, type, low, end, syntax.Operator.Kind == SyntaxKind.DotDotEquals);
    }

    private BoundPattern BindRelationalPattern(RelationalPatternSyntax syntax, TypeSymbol type)
    {
        BinaryOperator op = syntax.Operator.Kind switch
        {
            SyntaxKind.Less => BinaryOperator.Less,
            SyntaxKind.LessEquals => BinaryOperator.LessOrEqual,
            SyntaxKind.Greater => BinaryOperator.Greater,
            SyntaxKind.GreaterEquals => BinaryOperator.GreaterOrEqual,
            SyntaxKind.BangEquals => BinaryOperator.NotEqual,
            _ => BinaryOperator.Equal,
        };
        if (type.IsError)
        {
            BindValue(syntax.Value, null);
            return new BoundDiscardPattern(syntax, type);
        }

        bool accepted = op is BinaryOperator.Equal or BinaryOperator.NotEqual ? IsComparable(type) : type.IsNumeric || type == TypeSymbol.Char;
        if (!accepted)
        {
            BindValue(syntax.Value, null);
            Error(Codes.PatternType, syntax, type.Name);
            return new BoundDiscardPattern(syntax, type);
        }

        BoundExpression value = BindConverted(syntax.Value, type);
        if (value.Type.IsError)
        {
            return new BoundDiscardPattern(syntax, type);
        }

        // == of a constant is that value, which the checks of a match understand.
        if (op == BinaryOperator.Equal && value.Constant is { } constant && !value.HasSideEffects)
        {
            return new BoundConstantPattern(syntax, type, constant);
        }

        if (value.HasBranches)
        {
            MarkValueBranches();
        }

        return new BoundRelationalPattern(syntax, type, op, value);
    }

    /// <param name="written">The enum written before the case, when it is known without a type.</param>
    private BoundPattern BindCasePattern(
        SyntaxNode syntax, TypeSyntax? typeSyntax, SyntaxToken name, SeparatedList<SubPatternSyntax>? fields, TypeSymbol type, PatternNames names, StructSymbol? written = null)
    {
        if (type.IsError || name.IsMissing)
        {
            return new BoundDiscardPattern(syntax, type);
        }

        if (written is null && typeSyntax is NamedTypeSyntax { TypeArguments: null, Path.Names: [{ } alone] } && Lookup(alone.ValueText) is StructSymbol { IsGenericDefinition: true } definition)
        {
            written = definition;
        }

        if (written is not null)
        {
            // Option.Some(x): the arguments are those of the value.
            if (type.Struct?.Definition != written)
            {
                Error(Codes.PatternType, syntax, type.Name);
                return new BoundDiscardPattern(syntax, type);
            }
        }
        else if (typeSyntax is not null)
        {
            TypeSymbol asked = BindType(typeSyntax);
            if (asked.IsError)
            {
                return new BoundDiscardPattern(syntax, type);
            }

            if (!asked.Writable.IsSameAs(type.Writable))
            {
                Error(Codes.PatternType, syntax, type.Name);
                return new BoundDiscardPattern(syntax, type);
            }
        }

        if (type.Struct is not { IsEnum: true } enumeration)
        {
            Error(Codes.PatternType, syntax, type.Name);
            return new BoundDiscardPattern(syntax, type);
        }

        if (enumeration.Lookup(name.ValueText) is not [EnumCaseSymbol enumCase])
        {
            Error(Codes.UnknownCase, name, enumeration.Name, name.ValueText);
            return new BoundDiscardPattern(syntax, type);
        }

        if (!enumCase.HasData)
        {
            if (fields is { } given)
            {
                Error(Codes.CaseHasNoData, syntax, enumCase.Name);
                _ = given;
            }

            return enumeration.HasData
                ? new BoundCasePattern(syntax, type, enumCase, [])
                : new BoundConstantPattern(syntax, type, enumCase.Value);
        }

        var parts = new BoundPattern?[enumCase.Fields.Count];
        if (fields is not { } list)
        {
            return new BoundCasePattern(syntax, type, enumCase, parts);
        }

        int position = 0;
        bool named = false;
        foreach (SubPatternSyntax field in list.Items)
        {
            int index;
            if (field.Name is { } fieldName)
            {
                named = true;
                index = enumCase.Fields.FindIndex(f => f.Name == fieldName.ValueText);
                if (index < 0)
                {
                    if (!fieldName.IsMissing)
                    {
                        Error(Codes.NoMember, fieldName, $"{enumeration.Name}.{enumCase.Name}", fieldName.ValueText);
                    }

                    continue;
                }
            }
            else if (named)
            {
                Error(Codes.PositionalAfterNamed, field);
                continue;
            }
            else
            {
                index = position++;
                if (index >= parts.Length)
                {
                    Error(Codes.CaseDataCount, syntax, enumCase.Name, enumCase.Fields.Count, list.Count);
                    break;
                }
            }

            if (parts[index] is not null)
            {
                Error(Codes.ArgumentGivenTwice, field, enumCase.Fields[index].Name);
                continue;
            }

            parts[index] = BindPattern(field.Pattern, enumCase.Fields[index].Type.As(type.View), names);
        }

        return new BoundCasePattern(syntax, type, enumCase, parts);
    }

    private BoundPattern BindTuplePattern(TuplePatternSyntax syntax, TypeSymbol type, PatternNames names)
    {
        IReadOnlyList<SubPatternSyntax> elements = syntax.Elements.Items;
        if (elements.Count == 1 && elements[0].Name is null && !(type.IsTuple && type.Elements.Count == 1))
        {
            // (p): a pattern in parentheses.
            return BindPattern(elements[0].Pattern, type, names);
        }

        if (type.IsError)
        {
            return new BoundDiscardPattern(syntax, type);
        }

        if (!type.IsTuple)
        {
            Error(Codes.PatternType, syntax, type.Name);
            return new BoundDiscardPattern(syntax, type);
        }

        if (type.Elements.Count != elements.Count)
        {
            Error(Codes.TupleLength, syntax, elements.Count, type.Elements.Count);
            return new BoundDiscardPattern(syntax, type);
        }

        var parts = new BoundPattern?[elements.Count];
        for (int i = 0; i < elements.Count; i++)
        {
            SubPatternSyntax element = elements[i];
            if (element.Name is { } elementName && !elementName.IsMissing && type.ElementNames[i] != elementName.ValueText)
            {
                Error(Codes.NoMember, elementName, type.Name, elementName.ValueText);
            }

            parts[i] = BindPattern(element.Pattern, type.Elements[i], names);
        }

        return new BoundPartsPattern(syntax, type, parts);
    }

    /// <summary><c>{ hp: 0, name }</c>: fields of a struct, or elements of a tuple with names; a bare name binds the field.</summary>
    private BoundPattern BindStructPattern(StructPatternSyntax syntax, TypeSymbol type, PatternNames names)
    {
        if (type.IsError)
        {
            return new BoundDiscardPattern(syntax, type);
        }

        bool isStruct = type.Struct is { IsEnum: false };
        if (!isStruct && !type.IsTuple)
        {
            Error(Codes.PatternType, syntax, type.Name);
            return new BoundDiscardPattern(syntax, type);
        }

        var parts = new BoundPattern?[type.Members.Count];
        foreach (SubPatternSyntax field in syntax.Fields.Items)
        {
            SyntaxToken? nameToken = field.Name ?? (field.Pattern as BindingPatternSyntax)?.Name;
            if (nameToken is null)
            {
                Error(Codes.ExpectedMember, field, Describe(field.Pattern.Kind));
                continue;
            }

            if (nameToken.IsMissing)
            {
                continue;
            }

            string name = nameToken.ValueText;
            int index = -1;
            if (isStruct)
            {
                if (type.Struct!.Lookup(name) is [FieldSymbol fieldSymbol])
                {
                    if (!CanSee(fieldSymbol, type.Struct, fieldSymbol.IsPrivate, isProtected: false, nameToken))
                    {
                        continue;
                    }

                    index = fieldSymbol.Ordinal;
                }
            }
            else
            {
                index = IndexOf(type.ElementNames, name);
            }

            if (index < 0)
            {
                Error(Codes.NoMember, nameToken, type.Name, name);
                continue;
            }

            if (parts[index] is not null)
            {
                Error(Codes.ArgumentGivenTwice, field, name);
                continue;
            }

            parts[index] = BindPattern(field.Pattern, type.Members[index].Type.As(type.View), names);
        }

        return new BoundPartsPattern(syntax, type, parts);
    }

    private BoundPattern BindOrPattern(OrPatternSyntax syntax, TypeSymbol type, PatternNames names)
    {
        IReadOnlyList<PatternSyntax> alternatives = syntax.Alternatives.Items;
        var before = new HashSet<string>(names.Bound.Keys, StringComparer.Ordinal);
        var bound = new BoundPattern[alternatives.Count];
        bound[0] = BindPattern(alternatives[0], type, names);
        Dictionary<string, LocalSymbol> first = names.Bound.Where(n => !before.Contains(n.Key)).ToDictionary(n => n.Key, n => n.Value, StringComparer.Ordinal);
        for (int i = 1; i < alternatives.Count; i++)
        {
            var inner = new PatternNames { Expected = first };
            foreach (string name in before)
            {
                inner.Bound.Add(name, names.Bound[name]);
            }

            bound[i] = BindPattern(alternatives[i], type, inner);
            foreach (string name in first.Keys)
            {
                if (!inner.Bound.ContainsKey(name))
                {
                    Error(Codes.OrPatternNames, alternatives[i], name);
                }
            }
        }

        return new BoundOrPattern(syntax, type, bound);
    }

    // is.

    private BoundExpression BindIs(IsExpressionSyntax syntax)
    {
        BoundExpression value = BindValue(syntax.Value, null);

        // In the value of a global or a field there is no scope yet for the names.
        _scope ??= new Scope(null);
        BoundPattern pattern = BindPattern(syntax.Pattern, value.Type, new PatternNames());
        if (value.Type.IsError)
        {
            return new BoundErrorExpression(syntax);
        }

        var result = new BoundIsPattern(syntax, value, pattern);
        if (result.HasBranches)
        {
            MarkValueBranches();
        }

        return result;
    }

    // match.

    private BoundStatement BindMatchStatement(MatchStatementSyntax syntax)
    {
        if (syntax.ConstKeyword is { } constKeyword)
        {
            Error(Codes.NotSupportedYet, constKeyword, "const match");
        }

        BoundExpression subject = BindValue(syntax.Subject, null);
        int errors = _owner.Diagnostics.Count;
        var cases = new List<BoundMatchCase>();
        foreach (SyntaxElement item in syntax.Cases.Items)
        {
            if (item is not MatchCaseSyntax matchCase)
            {
                continue;
            }

            Scope? saved = _scope;
            _scope = new Scope(_scope);
            (BoundPattern pattern, BoundExpression? guard) = BindCaseHead(matchCase, subject.Type);
            BoundStatement body = matchCase.Body switch
            {
                BlockSyntax block => BindBlock(block, newScope: false),
                StatementSyntax statement => BindStatement(statement),
                _ => new BoundBlock(matchCase.Body, []),
            };
            _scope = saved;
            cases.Add(new BoundMatchCase(matchCase, pattern, guard, body));
        }

        CheckCases(syntax, subject.Type, cases, errors);
        return new BoundMatchStatement(syntax, subject, cases);
    }

    private BoundExpression BindMatchExpression(MatchExpressionSyntax syntax, TypeSymbol? target)
    {
        BoundExpression subject = BindValue(syntax.Subject, null);
        int errors = _owner.Diagnostics.Count;
        var cases = new List<(MatchCaseSyntax Syntax, BoundPattern Pattern, BoundExpression? Guard, BoundExpression Body)>();
        foreach (SyntaxElement item in syntax.Cases.Items)
        {
            if (item is not MatchCaseSyntax matchCase)
            {
                continue;
            }

            Scope? saved = _scope;
            _scope = new Scope(_scope);
            (BoundPattern pattern, BoundExpression? guard) = BindCaseHead(matchCase, subject.Type);
            BoundExpression body = matchCase.Body switch
            {
                BlockSyntax block => BindValueBody(block, target),
                ExpressionSyntax expression => BindValue(expression, target),
                _ => new BoundErrorExpression(matchCase.Body),
            };
            _scope = saved;
            cases.Add((matchCase, pattern, guard, body));
        }

        if (cases.Count == 0)
        {
            Error(Codes.MatchNotExhaustive, syntax, "any value");
            return new BoundErrorExpression(syntax);
        }

        // The type of the result: the common type of the bodies, two at a time, as for an if expression.
        TypeSymbol? type = null;
        BoundExpression? representative = null;
        bool failed = subject.Type.IsError;
        foreach (var matchCase in cases)
        {
            BoundExpression body = matchCase.Body;
            if (body.Type.IsError)
            {
                failed = true;
                continue;
            }

            if (representative is null)
            {
                representative = body;
                type = body.Type;
                continue;
            }

            BoundExpression a = representative, b = body;
            if (CommonType(ref a, ref b) is { } common)
            {
                representative = a;
                type = common;
            }
            else
            {
                Error(Codes.BranchTypes, body.Syntax, type!.Name, body.Type.Name);
                failed = true;
            }
        }

        var bound = new List<BoundMatchCase>(cases.Count);
        foreach (var matchCase in cases)
        {
            BoundExpression body = matchCase.Body;
            if (type is not null && !body.Type.IsError && !failed)
            {
                body = Convert(body, type, body.Syntax, isExplicit: false);
            }

            bound.Add(new BoundMatchCase(matchCase.Syntax, matchCase.Pattern, matchCase.Guard, body));
        }

        CheckCases(syntax, subject.Type, bound, errors);
        if (failed || type is null)
        {
            return new BoundErrorExpression(syntax);
        }

        MarkValueBranches();
        return new BoundMatchExpression(syntax, subject, bound, type);
    }

    private (BoundPattern Pattern, BoundExpression? Guard) BindCaseHead(MatchCaseSyntax syntax, TypeSymbol type)
    {
        BoundPattern pattern = BindPattern(syntax.Pattern, type, new PatternNames());
        BoundExpression? guard = syntax.Guard is { } condition ? BindCondition(condition) : null;
        return (pattern, guard);
    }

    /// <summary>
    /// Every value must reach a case, and every case must be reachable by some value. Checked only when the
    /// patterns have no errors, so that a wrong pattern does not cause more messages.
    /// </summary>
    private void CheckCases(SyntaxNode syntax, TypeSymbol type, IReadOnlyList<BoundMatchCase> cases, int errorsBefore)
    {
        if (type.IsError || _owner.Diagnostics.Count != errorsBefore)
        {
            return;
        }

        var checker = new Exhaustiveness();
        for (int i = 0; i < cases.Count; i++)
        {
            BoundMatchCase matchCase = cases[i];
            if (!checker.AddRow(matchCase.Pattern, matchCase.Guard is not null))
            {
                Error(Codes.UnreachableCase, ((MatchCaseSyntax)matchCase.Syntax).Pattern);
            }
        }

        if (checker.Missing(type) is { } missing)
        {
            SyntaxElement where = syntax switch
            {
                MatchStatementSyntax statement => statement.MatchKeyword,
                MatchExpressionSyntax expression => expression.MatchKeyword,
                _ => syntax,
            };
            if (missing == "_")
            {
                Error(Codes.MatchNeedsWildcard, where, type.Name);
            }
            else
            {
                Error(Codes.MatchNotExhaustive, where, missing);
            }
        }
    }
}

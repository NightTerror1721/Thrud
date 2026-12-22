using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Binding;

/// <summary>Where a type uses the parameters it declares <c>in T</c> or <c>out T</c>.</summary>
internal sealed partial class ModuleBinder
{
    /// <summary>What happens with the values of a type where it is written.</summary>
    private enum Position
    {
        /// <summary>They go out: a result.</summary>
        Out,

        /// <summary>They go in: a parameter.</summary>
        In,

        /// <summary>Both, as in a place passed by reference: only the exact type fits.</summary>
        Both,
    }

    private static Position Reversed(Position position) => position switch
    {
        Position.Out => Position.In,
        Position.In => Position.Out,
        _ => Position.Both,
    };

    /// <summary>
    /// Checks that a definition only gives the values of its <c>out T</c> and only receives those of its
    /// <c>in T</c>: in every member of an interface, and in those of another type that a read-only view of it has.
    /// </summary>
    private void CheckVariance(StructSymbol structure)
    {
        if (!structure.IsGenericDefinition || !structure.Generic!.HasVariance)
        {
            return;
        }

        if (structure.Declaration is TypeDeclarationSyntax { Bases: { } bases })
        {
            CheckBases(structure, bases);
        }
        else if (structure.Declaration is EnumDeclarationSyntax { Bases: { } contracts })
        {
            CheckBases(structure, contracts);
        }

        // A read-only view gives what it holds as read-only too. A readonly type has no views: its results are as written.
        bool isSeen = !structure.IsInterface && !structure.IsReadonly;
        foreach (EnumCaseSymbol enumCase in structure.IsEnum ? structure.Cases : [])
        {
            foreach ((_, TypeSymbol type, _) in enumCase.Fields)
            {
                CheckPosition(structure, type, Position.Out, enumCase.Declaration!.Name, readOnly: isSeen);
            }
        }

        foreach (FieldSymbol field in structure.Fields)
        {
            if (field.Declaration is { } declaration)
            {
                CheckPosition(structure, field.Type, Position.Out, declaration, readOnly: isSeen);
            }
        }

        foreach (Symbol member in structure.Members)
        {
            switch (member)
            {
                case FunctionSymbol { FunctionKind: FunctionKind.Method, Property: null, Event: null, Declaration: FunctionDeclarationSyntax syntax } function
                    when structure.IsInterface || function.IsReadonly:
                    CheckParameters(structure, function.Parameters, syntax.Parameters.Parameters.Items);
                    CheckPosition(structure, function.ReturnType, Position.Out, syntax.ReturnType ?? (SyntaxElement)syntax.Name, isSeen);
                    if (function.YieldType is { } yielded)
                    {
                        CheckPosition(structure, yielded, Position.Out, syntax.Yields!.Type, isSeen);
                    }

                    foreach (TypeParameterSymbol own in function.Generic!.Shared.Parameters.Skip(function.Generic.OwnStart))
                    {
                        // What a caller gives must meet them.
                        foreach (StructSymbol constraint in own.Base is { } parent ? own.Interfaces.Prepend(parent) : own.Interfaces)
                        {
                            CheckPosition(structure, constraint.Type, Position.In, syntax.Name);
                        }
                    }

                    break;
                case PropertySymbol { IsStatic: false } property:
                    PropertyDeclarationSyntax written = property.Declaration;
                    if (written.Parameters is { } indexes)
                    {
                        CheckParameters(structure, (property.Getter ?? property.Setter)!.Parameters, indexes.Items);
                    }

                    if (property.Getter is not null && !CheckPosition(structure, property.Type, Position.Out, written.Type, isSeen))
                    {
                        break;
                    }

                    if (property.Setter is not null && structure.IsInterface)
                    {
                        CheckPosition(structure, property.Type, Position.In, written.Type);
                    }

                    break;
                case EventSymbol { IsStatic: false } raised when structure.IsInterface:
                    // It receives the subscribers, which receive its data.
                    CheckPosition(structure, raised.Handler, Position.In, raised.Declaration.Parameters);
                    break;
            }
        }
    }

    private void CheckBases(StructSymbol structure, BaseListSyntax syntax)
    {
        foreach (StructSymbol type in structure.Parent is { } parent ? structure.Interfaces.Prepend(parent) : structure.Interfaces)
        {
            CheckPosition(structure, type.Type, Position.Out, syntax, readOnly: true);
        }
    }

    private void CheckParameters(StructSymbol structure, IReadOnlyList<ParameterSymbol> parameters, IReadOnlyList<ParameterSyntax> syntax)
    {
        for (int i = 0; i < syntax.Count && i < parameters.Count; i++)
        {
            Position position = parameters[i].RefKind is RefKind.Ref or RefKind.Out ? Position.Both : Position.In;
            CheckPosition(structure, parameters[i].Type, position, syntax[i].Type ?? (SyntaxElement)syntax[i]);
        }
    }

    private bool CheckPosition(StructSymbol structure, TypeSymbol type, Position position, SyntaxElement at, bool readOnly = false)
    {
        if (Misused(type, position, readOnly) is not var (parameter, found))
        {
            return true;
        }

        bool isOut = parameter.Variance == Variance.Out;
        Error(
            Codes.VariancePosition, at, parameter.Name, isOut ? "out" : "in", structure.Name, isOut ? "go out" : "go in",
            found == Position.Both ? "can do both" : isOut ? "go in" : "go out");
        return false;
    }

    /// <summary>The first parameter in a type whose variance does not allow its position; null when there is none.</summary>
    /// <param name="readOnly">Seen through a read-only view, which makes collections and classes covariant.</param>
    private static (TypeParameterSymbol Parameter, Position Position)? Misused(TypeSymbol type, Position position, bool readOnly)
    {
        if (!type.HasParameter())
        {
            return null;
        }

        readOnly |= type.IsView;

        if (type.Declared() is { } declared)
        {
            StructSymbol structure = (type.Struct ?? type.Class)!;
            bool converts = structure.IsInterface || structure.IsReadonly || readOnly;
            for (int i = 0; i < declared.Arguments.Length; i++)
            {
                Position inside = !converts ? Position.Both : declared.Parameters[i].Variance switch
                {
                    Variance.Out => position,
                    Variance.In => Reversed(position),
                    _ => Position.Both,
                };
                // As it is written: its members can give it to a function, which gets it as such.
                if (Misused(declared.Arguments[i], inside, readOnly: false) is { } wrong)
                {
                    return wrong;
                }
            }

            return null;
        }

        Position element = readOnly ? position : Position.Both;
        switch (type.Special)
        {
            case SpecialType.TypeParameter:
                return type.Parameter!.Variance switch
                {
                    Variance.Out when position != Position.Out => (type.Parameter, position),
                    Variance.In when position != Position.In => (type.Parameter, position),
                    _ => null,
                };
            case SpecialType.Nullable:
                return Misused(type.Underlying!, position, readOnly);
            case SpecialType.FixedArray:
                return Misused(type.ElementType!, position, readOnly);
            case SpecialType.Array or SpecialType.Span:
                return Misused(type.ElementType!, element, readOnly);
            case SpecialType.Class when type.ListElement is { } item:
                return Misused(item, element, readOnly);
            case SpecialType.Class when type.IsSet:
                return Misused(type.MapKey!, element, readOnly);
            case SpecialType.Class when type.IsGenerator:
                return Misused(type.GeneratorElement!, position, readOnly: false);
            case SpecialType.Class when type.IsCoroutine:
                return Misused(type.CoroutineResult!, position, readOnly: false);
            case SpecialType.Class:
                return Misused(type.MapKey!, Position.Both, readOnly) ?? Misused(type.Class!.MapValue!, element, readOnly);
            case SpecialType.Tuple:
                foreach (TypeSymbol part in type.Elements)
                {
                    if (Misused(part, position, readOnly) is { } wrong)
                    {
                        return wrong;
                    }
                }

                return null;
            case SpecialType.Function:
                FunctionSignature signature = type.Signature!;
                for (int i = 0; i < signature.Parameters.Count; i++)
                {
                    Position inside = type.IsEvent ? position : signature.Kinds[i] is RefKind.Ref or RefKind.Out ? Position.Both : Reversed(position);
                    if (Misused(signature.Parameters[i], inside, readOnly: false) is { } wrong)
                    {
                        return wrong;
                    }
                }

                return Misused(signature.Result, position, readOnly: false);
            default:
                return null;
        }
    }

    /// <summary>
    /// A type cannot have two instances of an interface of which one converts to the other: a call through the
    /// second would not say which one runs.
    /// </summary>
    private void CheckInstances(StructSymbol structure)
    {
        IReadOnlyList<StructSymbol> all = structure.AllInterfaces;
        for (int i = 1; i < all.Count; i++)
        {
            if (all[i].Generic is not { HasVariance: true })
            {
                continue;
            }

            for (int j = 0; j < i; j++)
            {
                if (VariantTypes.Converts(all[i], all[j]) || VariantTypes.Converts(all[j], all[i]))
                {
                    Error(Codes.TwoInstances, NameOf(structure), structure.Name, all[j].Name, all[i].Name);
                    return;
                }
            }
        }
    }
}

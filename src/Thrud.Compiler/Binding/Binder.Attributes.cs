using System.Text;
using Thrud.Compiler.Diagnostics;
using Thrud.Compiler.Emit.Bytecode;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Binding;

internal sealed partial class Binder
{
    /// <summary>The type that an attribute names; null after an error.</summary>
    internal StructSymbol? BindAttributeClass(AttributeSyntax syntax)
    {
        SeparatedList<SyntaxToken> path = syntax.Name.Names;
        if (path.Items.Any(n => n.IsMissing))
        {
            return null;
        }

        SyntaxToken name = path[^1];
        object? found;
        if (path.Count == 1)
        {
            found = Lookup(name.ValueText);
            if (found is null)
            {
                Error(Codes.UndefinedName, name, name.ValueText);
                return null;
            }
        }
        else if (ModuleNamed(path, path.Count - 1) is { } module)
        {
            found = FindIn(module, name);
            if (found is null)
            {
                return null;
            }
        }
        else
        {
            found = null;
        }

        if (found is StructSymbol type)
        {
            return type;
        }

        Error(Codes.NotAnAttribute, syntax.Name, TextOf(syntax.Name));
        return null;
    }

    /// <summary>
    /// The arguments of an attribute, bound as those of a call of a constructor of its class, whose parameters they are
    /// given by; null after an error.
    /// </summary>
    internal (string Name, object? Value)[]? BindAttribute(AttributeSyntax syntax, StructSymbol type, out BoundCall? made)
    {
        made = null;
        if (BindConstruction(syntax, type, Inputs(syntax.Arguments?.Arguments.Items ?? [])) is not BoundCall { IsConstruction: true } call)
        {
            return null;
        }

        made = call;
        FunctionSymbol constructor = call.Function;
        var arguments = new (string, object?)[call.Arguments.Count];
        for (int i = 0; i < arguments.Length; i++)
        {
            ParameterSymbol parameter = constructor.Parameters[i];
            if (parameter.IsParams)
            {
                Error(Codes.NotSupportedYet, syntax, "params in the constructor of an attribute");
                return null;
            }

            if (!TryDataOf(call.Arguments[i], 0, out object? value))
            {
                return null;
            }

            arguments[i] = (parameter.Name, value);
        }

        return arguments;
    }

    /// <summary>The value of an argument, as <see cref="AttributeDefinition"/> keeps it.</summary>
    private bool TryDataOf(BoundExpression expression, int depth, out object? value)
    {
        value = null;
        if (expression.Constant is { } constant)
        {
            return DataOf(constant, out value) || Fail();
        }

        switch (expression)
        {
            case BoundErrorExpression:
                return false;
            case BoundStringLiteral text:
                value = text.Value;
                return true;
            case BoundConversion conversion:
                return TryDataOf(conversion.Operand, depth, out value);
            case BoundAggregate { Type.IsValueNullable: true, Parts: [BoundLiteral { Constant.Bits: 1 }, var part] }:
                return TryDataOf(part, depth, out value);
            case BoundConditional when TypeIn(expression) is { } type:
                value = new AttributeTypeValue(type);
                return true;
        }

        if (expression.Syntax is not CollectionExpressionSyntax written || depth >= AttributeDefinition.MaxDepth
            || expression.Type.NonNull is not ({ IsList: true } or { IsArray: true }))
        {
            return Fail();
        }

        // Element by element: the list itself is code that makes it.
        TypeSymbol list = expression.Type.NonNull;
        TypeSymbol element = list.IsList ? list.ListElement! : list.ElementType!;
        var items = new object?[written.Elements.Items.Count];
        for (int i = 0; i < items.Length; i++)
        {
            if (written.Elements.Items[i] is not ExpressionSyntax item)
            {
                return Fail();
            }

            if (!TryDataOf(BindConverted(item, element), depth + 1, out items[i]))
            {
                return false;
            }
        }

        value = items;
        return true;

        bool Fail()
        {
            if (!expression.Type.IsError)
            {
                Error(Codes.AttributeArgument, expression.Syntax);
            }

            return false;
        }
    }

    private static bool DataOf(ConstantValue constant, out object? value)
    {
        TypeSymbol type = constant.Type;
        if (type.IsNullable || type.Special == SpecialType.Null)
        {
            // The only constant of a type with '?' is null.
            value = null;
            return constant.Bits == 0;
        }

        if (type.IsSimpleEnum)
        {
            StructSymbol enumeration = type.Struct!;
            value = new AttributeEnumValue(SharedNames.Of(type), enumeration.Cases.Find(c => c.Value.Bits == constant.Bits)?.Name ?? "", constant.AsInt64);
            return true;
        }

        value = type.Special switch
        {
            SpecialType.Bool => constant.AsBool,
            SpecialType.Char => new Rune(constant.Low32),
            SpecialType.I8 => (sbyte)constant.Bits,
            SpecialType.I16 => (short)constant.Bits,
            SpecialType.I32 => (int)constant.Bits,
            SpecialType.I64 => (long)constant.Bits,
            SpecialType.U8 => (byte)constant.Bits,
            SpecialType.U16 => (ushort)constant.Bits,
            SpecialType.U32 => (uint)constant.Bits,
            SpecialType.U64 => constant.Bits,
            SpecialType.F32 => constant.AsSingle,
            SpecialType.F64 => constant.AsDouble,
            _ => null,
        };
        return value is not null;
    }

    /// <summary>The same of a function that is called, and of a result that <c>[MustUse]</c> and nothing takes.</summary>
    private void NoteCall(FunctionSymbol function, SyntaxNode syntax)
    {
        NoteUse(function, syntax);
        if (syntax == _statement && !IsInstance && !function.ReturnType.IsVoid && _owner.NoteOf(function).MustUse)
        {
            Error(Codes.MustUse, syntax, function.Name);
        }
    }

    /// <summary>Warns of the use of something <c>[Obsolete]</c>. Code of an instance was warned with its definition.</summary>
    private void NoteUse(Symbol symbol, SyntaxElement at)
    {
        if (_owner.HasNotes && !IsInstance && _owner.NoteOf(symbol).Obsolete is { } text)
        {
            string name = symbol switch
            {
                StructSymbol { Generic: { } generic } => generic.Definition.Name,
                FunctionSymbol { FunctionKind: FunctionKind.Constructor, Owner: { } type } => type.Name + ".constructor",
                FunctionSymbol { Property: { } property } => property.Name,
                _ => symbol.Name,
            };
            Error(Codes.Obsolete, at, name, text);
        }
    }
}

using Thrud.Compiler.Symbols;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

/// <summary>
/// The <see cref="VariantShape"/>s of a module: what each type that converts by variance is, with its arguments, their
/// parents and their interfaces, so that the linker can compare it with those of modules that this one does not know.
/// The rules are those of <see cref="VariantTypes"/> and <c>Binder.KeepsRepresentation</c>.
/// </summary>
internal sealed class TypeShapes
{
    private readonly Dictionary<string, int> _indexes = new(StringComparer.Ordinal);
    private readonly List<VariantShape> _shapes = [];

    public IReadOnlyList<VariantShape> All => _shapes;

    /// <summary>The index of the shape of a type, which ends: a type cannot use itself with ever larger types (TH2157).</summary>
    public int Of(TypeSymbol type)
    {
        string name = SharedNames.WithView(type);
        if (_indexes.TryGetValue(name, out int index))
        {
            return index;
        }

        // First, because a type can be an argument of its own interfaces.
        index = _shapes.Count;
        _indexes.Add(name, index);
        _shapes.Add(null!);
        ShapeFlags flags = type.IsReference ? ShapeFlags.Reference : type.IsFunction ? ShapeFlags.None : ShapeFlags.Value;
        string head = name;
        ShapeArgument[] arguments = [];
        int[] bases = [];
        if (type.Signature is { } signature)
        {
            head = $"{signature.Sort}({string.Join(',', signature.Kinds)})";
            ArgumentRule given = signature.Sort == FunctionSort.Event ? ArgumentRule.Out : ArgumentRule.In;
            arguments = [.. signature.Parameters.Select((p, i) => Argument(p, signature.Kinds[i] is RefKind.Ref or RefKind.Out ? ArgumentRule.Same : given)), Argument(signature.Result, ArgumentRule.Out)];
            flags |= ShapeFlags.Always;
        }
        else if (type.IsArray)
        {
            head = "[]";
            arguments = [Argument(type.ElementType!, ArgumentRule.Out)];
        }
        else if ((type.Class ?? type.Struct) is { } structure)
        {
            if (structure.IsAny)
            {
                flags |= ShapeFlags.Any;
            }
            else if (structure.ListElement is { } element)
            {
                (head, arguments) = ("List", [Argument(element, ArgumentRule.Out)]);
            }
            else if (structure.MapKey is { } key)
            {
                head = structure.MapValue is null ? "Set" : "Map";
                arguments = structure.MapValue is { } value ? [Argument(key, ArgumentRule.Same), Argument(value, ArgumentRule.Out)] : [Argument(key, ArgumentRule.Out)];
            }
            else if ((structure.GeneratorElement ?? structure.CoroutineResult) is { } made)
            {
                (head, arguments) = (structure.GeneratorElement is null ? "Coroutine" : "Generator", [Argument(made, ArgumentRule.Out)]);
                flags |= ShapeFlags.Always;
            }
            else if (structure.Generic is { HasVariance: true } generic)
            {
                head = SharedNames.OfDefinition(structure);
                arguments = [.. generic.Arguments.Select((a, i) => Argument(a, generic.Parameters[i].Variance switch { Variance.Out => ArgumentRule.Out, Variance.In => ArgumentRule.In, _ => ArgumentRule.Same }))];
                if (structure.IsInterface || structure.IsReadonly)
                {
                    flags |= ShapeFlags.Always;
                }
            }

            // Those of a value need a box, which is another object.
            if (structure.IsClass)
            {
                bases = [.. (structure.Parent is { } parent ? [parent] : (StructSymbol[])[]).Concat(structure.Interfaces).Select(b => Of(b.Type))];
            }
        }

        _shapes[index] = new VariantShape(name, head, flags, arguments, bases);
        return index;

        ShapeArgument Argument(TypeSymbol argument, ArgumentRule rule)
        {
            bool isNullable = argument.IsNullable;
            TypeSymbol plain = argument.NonNull;
            return new ShapeArgument(Of(plain.Writable), rule, isNullable, plain.IsView && !plain.CanLendTo(plain.Writable), plain.View == ViewKind.Const);
        }
    }
}

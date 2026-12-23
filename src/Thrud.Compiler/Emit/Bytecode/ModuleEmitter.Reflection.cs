using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Emit.Bytecode;

internal static partial class ModuleEmitter
{
    /// <summary>
    /// Writes what the file says to reflection: the members of the types of its module, and the names, the parents and
    /// the interfaces of all those that they or its code mention. The instance puts together those of its modules.
    /// </summary>
    private sealed class ReflectionWriter(Output output, Func<Symbol, StructSymbol, ReflectedVisibility> levelOf)
    {
        private static readonly ReflectedMembers s_none = new([], [], [], [], []);

        private readonly List<ReflectedType> _types = [];
        private readonly Dictionary<string, int> _byKey = new(StringComparer.Ordinal);
        private readonly Dictionary<(Symbol? On, string Parameter), List<KeptAttribute>> _attributes = [];

        public ReflectionData Write()
        {
            ModuleSymbol module = output.Module;
            foreach (KeptAttribute attribute in module.Attributes.OrderBy(a => a.Position))
            {
                if (attribute.Factory is not null)
                {
                    if (!_attributes.TryGetValue((attribute.On, attribute.Parameter), out List<KeptAttribute>? known))
                    {
                        _attributes.Add((attribute.On, attribute.Parameter), known = []);
                    }

                    known.Add(attribute);
                }
            }

            foreach (StructSymbol structure in module.Structs)
            {
                if (structure.IsGenericDefinition && structure is { IsOfLibrary: false, IsExtension: false })
                {
                    Describe(IndexOf(structure), structure);
                }
            }

            foreach (TypeSymbol type in module.Reflected)
            {
                if ((type.Struct ?? type.Class) is { IsExtension: false } structure)
                {
                    Describe(IndexOf(type), structure);
                }
            }

            foreach (TypeSymbol type in module.Named)
            {
                IndexOf(type);
            }

            // So that an object says what it is. By now the file has all the types that it makes objects of.
            foreach ((TypeSymbol type, int index) in output.Types.Defined)
            {
                if (type.Struct is { Boxed: { } held })
                {
                    int boxed = IndexOf(held);
                    _types[boxed] = _types[boxed] with { Box = index };
                }
                else if (type.IsString || type.IsArray || type.IsGenerator || type.IsCoroutine || type.IsNullable || type.HasParameter())
                {
                    // The instance knows what they are.
                }
                else if (type.Struct is not { } structure ? type.IsTuple || type.IsFixedArray || type.IsFunction
                    : structure is { IsOfModule: false, EntryOf: null, IsExtension: false } && (structure.Module is not null || structure.Generic is not null || structure.IsOfLanguage || structure.StandardName is not null))
                {
                    int known = IndexOf(type.Struct?.Type ?? type);
                    _types[known] = _types[known] with { Type = index };
                }
            }

            return new ReflectionData(output.Package, _types);
        }

        /// <summary>The index of a type, with its names, its parent and its interfaces.</summary>
        private int IndexOf(TypeSymbol type)
        {
            type = type.WithoutViews;
            string key = SharedNames.Of(type);
            StructSymbol? structure = type.Struct ?? type.Class;
            return IndexOf(key, type.Name, structure, isDefinition: false);
        }

        private int IndexOf(StructSymbol definition) => IndexOf(SharedNames.OfDefinition(definition), definition.Name, definition, isDefinition: true);

        private int IndexOf(string key, string name, StructSymbol? structure, bool isDefinition)
        {
            if (_byKey.TryGetValue(key, out int index))
            {
                return index;
            }

            index = _types.Count;
            _byKey.Add(key, index);
            bool isDeclared = structure is { Definition: { IsOfLibrary: false, Module: not null } };
            string module = isDeclared ? structure!.Definition.Module!.Name : structure is { IsOfLibrary: true } or { StandardName: not null, IsOfLanguage: false } ? Thrud.Runtime.StandardTypes.ModuleName : "";
            _types.Add(new ReflectedType(key, name, module, isDeclared ? null : s_none, -1, -1, -1, -1, []));
            if (structure is null)
            {
                return index;
            }

            // Of a parent of the definition, its definition too: what is protected does not look at the arguments.
            int parent = structure.Parent is not { } above ? -1 : isDefinition ? IndexOfDefinition(above) : IndexOf(above.Type);
            int definition = isDefinition || structure.Generic is null ? -1 : IndexOf(structure.Definition);
            int[] interfaces = isDefinition ? [] : [.. structure.AllInterfaces.Where(IsWritten).Select(i => IndexOf(i.Type))];
            _types[index] = _types[index] with { Parent = parent, Definition = definition, Interfaces = interfaces };
            return index;
        }

        private int IndexOfDefinition(StructSymbol type) => type.Generic is null ? IndexOf(type.Type) : IndexOf(type.Definition);

        /// <summary>Not one that the compiler gives to compare, or to write as text.</summary>
        private static bool IsWritten(StructSymbol contract) => contract.Name[0] != '<';

        private void Describe(int index, StructSymbol type)
        {
            if (_types[index].Members is not null)
            {
                return;
            }

            _types[index] = _types[index] with { Members = s_none };
            var members = new ReflectedMembers(
                AttributesOf(type),
                FieldsOf(type),
                [.. Declared(type).OfType<PropertySymbol>().Where(p => !p.IsIndexer).Select(p => new ReflectedMember(p.Name, IndexOf(p.Type), levelOf(p, type),
                    (p.IsStatic ? ReflectedFlags.Static : 0) | (p.Setter is null ? ReflectedFlags.Readonly : 0) | ((p.Getter ?? p.Setter) is { IsOverride: true } ? ReflectedFlags.Overrides : 0), -1, 0, -1, [], AttributesOf(p)))],
                [.. Declared(type).OfType<FunctionSymbol>().Where(IsMethod).Select(f => new ReflectedMember(f.Name, f.ReturnType.IsVoid ? -1 : IndexOf(f.ReturnType), levelOf(f, type),
                    (f.FunctionKind == FunctionKind.Method ? 0 : ReflectedFlags.Static) | (f.IsOverride ? ReflectedFlags.Overrides : 0), -1, 0, -1,
                    [.. f.Parameters.Select(p => new ReflectedMember(p.Name, IndexOf(p.Type), ReflectedVisibility.Public, 0, -1, 0, -1, [], AttributesOf(f, p.Name)))], AttributesOf(f)))],
                [.. type.Cases.Select(c => new ReflectedMember(c.Name, -1, ReflectedVisibility.Public, 0, type.Type.IsSimpleEnum ? c.Value.AsInt64 : c.Ordinal, 0, -1,
                    [.. c.Fields.Select(f => new ReflectedMember(f.Name, IndexOf(f.Type), ReflectedVisibility.Public, 0, -1, 0, -1, [], []))], AttributesOf(c)))])
            {
                IsInterface = type.IsInterface,
            };
            _types[index] = _types[index] with { Members = members };
        }

        private static IEnumerable<Symbol> Declared(StructSymbol type) => type.Members;

        private static bool IsMethod(FunctionSymbol function) =>
            function.FunctionKind is FunctionKind.Method or FunctionKind.Static && function.Property is null && function.Event is null && function.Declaration is FunctionDeclarationSyntax && !function.IsLambda;

        private ReflectedMember[] FieldsOf(StructSymbol type)
        {
            if (type.IsEnum)
            {
                return [];
            }

            var fields = new List<(int Position, ReflectedMember Field)>();
            foreach (FieldSymbol field in type.Fields)
            {
                if (ModuleBinder.IsReflected(field))
                {
                    long offset = type.IsGenericDefinition ? 0 : field.Member.Offset;
                    fields.Add((field.Location.Start, Field(field, field.Type, field.IsWeak, (field.IsMutable ? 0 : ReflectedFlags.Readonly), offset)));
                }
            }

            foreach (GlobalSymbol global in Declared(type).OfType<GlobalSymbol>())
            {
                if (global.Property is null && global.Event is null)
                {
                    int index = output.Module.Globals.FindIndex(g => g == global || (g.Original is { } original && original == global));
                    fields.Add((global.Location.Start, Field(global, global.Type, global.IsWeak, ReflectedFlags.Static | (global.IsMutable ? 0 : ReflectedFlags.Readonly), index)));
                }
            }

            return [.. fields.OrderBy(f => f.Position).Select(f => f.Field)];

            ReflectedMember Field(Symbol symbol, TypeSymbol fieldType, bool isWeak, ReflectedFlags flags, long value)
            {
                TypeSymbol plain = fieldType.WithoutViews, held = plain.NonNull;
                int valueOffset = 0, box = -1;
                if (isWeak || plain.IsReference)
                {
                    flags |= isWeak ? ReflectedFlags.Weak : ReflectedFlags.Reference;
                }
                else if (held.IsHeldInBox && !type.IsGenericDefinition && output.Module.BoxFor(held) is { HasBoxes: true } made)
                {
                    box = output.Types.IndexOf(made.Body);
                    if (plain.IsValueNullable)
                    {
                        flags |= ReflectedFlags.Nullable;
                        value += plain.Members[0].Offset;
                        valueOffset = plain.Members[1].Offset - plain.Members[0].Offset;
                    }
                    else if (plain.IsNullableFunction)
                    {
                        flags |= ReflectedFlags.NullIsZero;
                    }
                }

                return new ReflectedMember(symbol.Name, IndexOf(fieldType), levelOf(symbol, type), flags, value, valueOffset, box, [], AttributesOf(symbol));
            }
        }

        private ReflectedAttribute[] AttributesOf(Symbol on, string parameter = "") =>
            _attributes.TryGetValue((on, parameter), out List<KeptAttribute>? known) ? [.. known.Select(a => new ReflectedAttribute(IndexOf(a.Class!.Type), output.IndexOf(a.Factory!)))] : [];
    }
}

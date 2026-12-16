using System.Globalization;
using System.Text;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Assembly;

/// <summary>An error in assembly text, with its line.</summary>
public sealed class AssemblyException(int line, string message) : Exception($"Line {line}: {message}")
{
    public int Line { get; } = line;
}

/// <summary>
/// Turns text into a module, one instruction per line. It exists to write tests and benchmarks for the VM;
/// docs/assembly.md describes the syntax.
/// </summary>
public sealed partial class Assembler
{
    private readonly ModuleBuilder _module;
    private readonly List<Line> _lines;
    private readonly ThrudModule[] _references;
    private readonly Dictionary<string, TypeSymbol> _types = [];
    private readonly Dictionary<string, FunctionSymbol> _functions = [];
    private readonly Dictionary<string, (int Index, Signature Signature)> _hostFunctions = [];
    private readonly Dictionary<string, int> _globalImports = [];
    private readonly Dictionary<string, int> _globals = [];
    private readonly Dictionary<string, (int Index, int Count)> _constants = [];
    private string? _initializer;
    private int _position;

    private Assembler(string text, ThrudModule[] references)
    {
        _references = references;
        _lines = Tokenize(text);
        Line first = Next();
        if (!first.TryTake("module"))
        {
            throw first.Error("The text must start with 'module' and its name.");
        }

        _module = new ModuleBuilder(first.TakeName());
        first.End();
    }

    /// <summary>Assembles and loads a module.</summary>
    /// <param name="references">Modules whose types the text uses by field or method name.</param>
    /// <exception cref="AssemblyException">The text is not valid.</exception>
    public static ThrudModule Assemble(string text, params ThrudModule[] references) =>
        ThrudModule.Load(AssembleToFile(text, references));

    /// <summary>Like <see cref="Assemble"/>, but returns the module file.</summary>
    public static byte[] AssembleToFile(string text, params ThrudModule[] references)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new Assembler(text, references).Run();
    }

    private byte[] Run()
    {
        // Symbols can be used before their declaration, so the bodies wait until all of them are known.
        var bodies = new List<FunctionSymbol>();
        var types = new List<(TypeSymbol Type, List<Line> Body, Line Header)>();
        while (_position < _lines.Count)
        {
            Line line = Next();
            bool isPublic = line.TryTake("public");
            bool isCoroutine = line.TryTake("co");
            bool isAbstract = line.TryTake("abstract");
            string keyword = line.TakeName();
            switch (keyword)
            {
                case "import":
                    ParseImport(line);
                    break;
                case "const":
                    ParseConstant(line);
                    break;
                case "global":
                    ParseGlobal(line, isPublic);
                    break;
                case "init":
                    _initializer = line.TakeName();
                    line.End();
                    break;
                case "struct" or "class" or "interface" or "boxed" or "array":
                    types.Add(DeclareType(line, keyword, isPublic, isAbstract));
                    break;
                case "fn":
                    bodies.Add(DeclareFunction(line, isPublic, isCoroutine));
                    break;
                default:
                    throw line.Error($"Unknown declaration '{keyword}'.");
            }
        }

        // Functions get their indexes in order, so they can be numbered before creating them.
        for (int i = 0; i < bodies.Count; i++)
        {
            bodies[i].Index = i;
        }

        foreach ((TypeSymbol type, List<Line> body, Line header) in types)
        {
            type.Complete = () => CompleteType(type, body, header);
        }

        foreach ((TypeSymbol type, _, _) in types)
        {
            type.EnsureComplete();
        }

        foreach (Action define in _pendingGlobals)
        {
            define();
        }

        foreach (FunctionSymbol function in bodies)
        {
            new BodyAssembler(this, function).Assemble();
        }

        if (_initializer is not null)
        {
            _module.Initializer = FindFunction(_initializer, _lines[^1]).Index;
        }

        try
        {
            return _module.Build();
        }
        catch (InvalidOperationException e)
        {
            throw new AssemblyException(_lines[^1].Number, e.Message);
        }
    }

    private readonly List<Action> _pendingGlobals = [];

    private Line Next() => _position < _lines.Count
        ? _lines[_position++]
        : throw new AssemblyException(_lines.Count == 0 ? 1 : _lines[^1].Number, "The text ends too soon.");

    /// <summary>Takes the lines up to the closing brace.</summary>
    private List<Line> TakeBlock()
    {
        var block = new List<Line>();
        while (true)
        {
            Line line = Next();
            if (line.TryTake("}"))
            {
                line.End();
                return block;
            }

            block.Add(line);
        }
    }

    // ---- Declarations ----

    private void ParseImport(Line line)
    {
        string kind = line.TakeName();
        string path = line.TakeName();
        int dot = path.LastIndexOf('.');
        if (dot <= 0)
        {
            throw line.Error("An import needs a module and a name.");
        }

        (string module, string name) = (path[..dot], path[(dot + 1)..]);
        switch (kind)
        {
            case "host":
            {
                Signature signature = ParseSignature(line);
                _hostFunctions.Add(Alias(), (_module.ImportHostFunction(module, name, signature), signature));
                break;
            }

            case "fn":
            {
                Signature signature = ParseSignature(line);
                string alias = Alias();
                _functions.Add(alias, new FunctionSymbol(alias, signature) { Index = _module.ImportFunction(module, name, signature) });
                break;
            }

            case "type":
                _types.Add(Alias(), ImportType(module, name));
                break;
            case "global":
                line.Expect(":");
                FieldKind field = FindKind(line.TakeName()) ?? throw line.Error("Unknown kind.");
                _globalImports.Add(Alias(), _module.ImportGlobal(module, name, field));
                break;
            default:
                throw line.Error("Import 'host', 'fn', 'type' or 'global'.");
        }

        line.End();

        string Alias() => line.TryTake("as") ? line.TakeName() : name;
    }

    private TypeSymbol ImportType(string module, string name)
    {
        IReadOnlyList<TypeDefinition> definitions = module == StandardTypes.ModuleName
            ? StandardTypes.Definitions
            : _references.FirstOrDefault(r => r.Name == module)?.Types ?? [];
        TypeDefinition? definition = definitions.FirstOrDefault(d => d.Name == name);
        var symbol = new TypeSymbol(name, _module.ImportType(module, name, definition?.LayoutHash ?? 0)) { Definition = definition };
        for (TypeDefinition? d = definition; d is not null; d = (uint)d.Parent < (uint)definitions.Count ? definitions[d.Parent] : null)
        {
            foreach (FieldDefinition field in d.Fields)
            {
                symbol.Fields.TryAdd(field.Name, field.Offset);
            }

            for (int i = 0; i < d.Methods.Length; i++)
            {
                symbol.Slots.TryAdd(d.Methods[i].Name, i);
            }
        }

        return symbol;
    }

    private void ParseConstant(Line line)
    {
        string name = line.TakeName();
        line.Expect("=");
        string kind = line.TakeName();
        var values = new List<ulong>();
        do
        {
            values.Add(ParseValue(line, kind));
        }
        while (line.TryTake(","));
        line.End();
        _constants.Add(name, (_module.AddConstant(values.ToArray()), values.Count));
    }

    private void ParseGlobal(Line line, bool isPublic)
    {
        string name = line.TakeName();
        line.Expect(":");
        string type = line.TakeName();
        FieldKind? kind = FindKind(type);
        byte[] value = [];
        if (line.TryTake("="))
        {
            value = BitConverter.GetBytes(ParseValue(line, type))[..FieldKinds.SizeOf(kind ?? throw line.Error("A struct cannot have an initial value."))];
        }

        line.End();
        _pendingGlobals.Add(() => _globals.Add(name, kind is { } known
            ? _module.DefineGlobal(name, known, -1, isPublic, value)
            : _module.DefineGlobal(name, FieldKind.Struct, FindType(type, line).Index, isPublic)));
    }

    private FunctionSymbol DeclareFunction(Line line, bool isPublic, bool isCoroutine)
    {
        string name = line.TakeName();
        var parameters = new List<string>();
        Signature signature = ParseSignature(line, parameters);
        line.Expect("{");
        line.End();
        var symbol = new FunctionSymbol(name, signature)
        {
            Parameters = parameters,
            Body = TakeBlock(),
            Header = line,
            Flags = (isPublic ? FunctionFlags.Public : 0) | (isCoroutine ? FunctionFlags.Coroutine : 0),
        };
        return _functions.TryAdd(name, symbol) ? symbol : throw line.Error($"'{name}' is already declared.");
    }

    private (TypeSymbol Type, List<Line> Body, Line Header) DeclareType(Line line, string keyword, bool isPublic, bool isAbstract)
    {
        var symbol = new TypeSymbol(line.TakeName(), _module.DeclareType())
        {
            Keyword = keyword,
            Flags = (isPublic ? TypeFlags.Public : 0) | (isAbstract ? TypeFlags.Abstract : 0),
        };
        if (!_types.TryAdd(symbol.Name, symbol))
        {
            throw line.Error($"'{symbol.Name}' is already declared.");
        }

        return (symbol, keyword == "array" ? [] : TakeBlock(), line);
    }

    private void CompleteType(TypeSymbol symbol, List<Line> body, Line header)
    {
        TypeKind kind = symbol.Keyword switch
        {
            "struct" => TypeKind.Struct,
            "interface" => TypeKind.Interface,
            "boxed" => TypeKind.Boxed,
            "array" => TypeKind.Array,
            _ => TypeKind.Class,
        };
        if (kind == TypeKind.Array)
        {
            header.Expect("=");
            string element = header.TakeName();
            FieldKind elementKind = FindKind(element) ?? FieldKind.Struct;
            int elementType = elementKind == FieldKind.Struct ? FindType(element, header).Index
                : elementKind == FieldKind.Ref && !header.IsAtEnd ? FindType(header.TakeName(), header).Index : -1;
            header.End();
            Define(new TypeDefinition { Name = symbol.Name, Kind = kind, Flags = symbol.Flags, ElementKind = elementKind, ElementType = elementType });
            return;
        }

        TypeSymbol? parent = null;
        var fields = new List<FieldDefinition>();
        if (kind == TypeKind.Boxed)
        {
            header.Expect("=");
            string value = header.TakeName();
            fields.Add(FindKind(value) is { } known
                ? new FieldDefinition("value", known, -1, 0)
                : new FieldDefinition("value", FieldKind.Struct, FindType(value, header).Index, 0));
        }
        else if (header.TryTake(":"))
        {
            parent = FindType(header.TakeName(), header);
            foreach ((string name, int offset) in parent.Fields)
            {
                symbol.Fields.Add(name, offset);
            }

            foreach ((string name, int slot) in parent.Slots)
            {
                symbol.Slots.Add(name, slot);
            }
        }

        header.Expect("{");
        header.End();
        var virtuals = new List<VirtualMethod>();
        var interfaces = new List<InterfaceImplementation>();
        var methods = new List<InterfaceMethodDefinition>();
        int slots = parent?.Definition?.VTableLength ?? 0;
        foreach (Line line in body)
        {
            string name = line.TakeName();
            if (kind == TypeKind.Interface)
            {
                symbol.Slots.Add(name, methods.Count);
                methods.Add(new InterfaceMethodDefinition(name, ParseSignature(line)));
            }
            else if (name is "virtual" or "override" && !line.IsNext(":"))
            {
                string method = line.Take();
                if (name == "virtual")
                {
                    symbol.Slots.Add(method, slots++);
                }

                if (line.TryTake("="))
                {
                    virtuals.Add(new VirtualMethod(symbol.Slot(method, line), FindFunction(line.TakeName(), line).Index));
                }
            }
            else if (name == "impl" && !line.IsNext(":"))
            {
                interfaces.Add(ParseImplementation(symbol, line));
            }
            else
            {
                line.Expect(":");
                string type = line.TakeName();
                fields.Add(FindKind(type) is { } known
                    ? new FieldDefinition(name, known, -1, 0)
                    : new FieldDefinition(name, FieldKind.Struct, FindType(type, line).Index, 0));
            }

            line.End();
        }

        (FieldDefinition[] placed, int size, int alignment) =
            _module.Layout(fields, parent?.Definition?.Size ?? 0, parent?.Definition?.Alignment ?? 1);
        foreach (FieldDefinition field in placed)
        {
            symbol.Fields[field.Name] = field.Offset;
            if (field.Kind == FieldKind.Struct)
            {
                // Nested fields can be named directly: Mover.velocity.y.
                foreach ((string name, int offset) in _types.Values.First(t => t.Index == field.TypeIndex).Fields)
                {
                    symbol.Fields[$"{field.Name}.{name}"] = field.Offset + offset;
                }
            }
        }

        Define(new TypeDefinition
        {
            Name = symbol.Name, Kind = kind, Flags = symbol.Flags, Parent = parent?.Index ?? -1, Size = size, Alignment = alignment,
            Fields = placed, VTableLength = slots, VirtualMethods = [.. virtuals], Interfaces = [.. interfaces], Methods = [.. methods],
        });

        void Define(TypeDefinition definition)
        {
            symbol.Definition = definition;
            _module.SetType(symbol.Index, definition);
        }
    }

    /// <summary><c>impl Interface = function, virtual method</c>.</summary>
    private InterfaceImplementation ParseImplementation(TypeSymbol symbol, Line line)
    {
        TypeSymbol target = FindType(line.TakeName(), line);
        var methods = new List<int>();
        if (line.TryTake("="))
        {
            do
            {
                methods.Add(line.TryTake("virtual")
                    ? ~symbol.Slot(line.TakeName(), line)
                    : FindFunction(line.TakeName(), line).Index);
            }
            while (line.TryTake(","));
        }

        return new InterfaceImplementation(target.Index, [.. methods]);
    }

    private static Signature ParseSignature(Line line, List<string>? names = null)
    {
        var text = new StringBuilder("(");
        line.Expect("(");
        while (!line.TryTake(")"))
        {
            string type = line.TakeName();
            if (names is not null)
            {
                names.Add(type);
                line.Expect(":");
                type = line.TakeName();
            }

            text.Append(type);
            if (!line.IsNext(")"))
            {
                line.Expect(",");
                text.Append(',');
            }
        }

        text.Append(")->(");
        if (line.TryTake("->"))
        {
            line.Expect("(");
            while (!line.TryTake(")"))
            {
                text.Append(line.TakeName());
                if (!line.IsNext(")"))
                {
                    line.Expect(",");
                    text.Append(',');
                }
            }
        }

        try
        {
            return Signature.Parse(text.Append(')').ToString());
        }
        catch (FormatException e)
        {
            throw line.Error(e.Message);
        }
    }

    // ---- Lookup ----

    private TypeSymbol FindType(string name, Line line)
    {
        TypeSymbol type = _types.GetValueOrDefault(name) ?? throw line.Error($"Unknown type '{name}'.");
        type.EnsureComplete();
        return type;
    }

    private FunctionSymbol FindFunction(string name, Line line) =>
        _functions.GetValueOrDefault(name) ?? throw line.Error($"Unknown function '{name}'.");

    private static FieldKind? FindKind(string name) => name switch
    {
        "fn" => FieldKind.Function,
        "struct" => null,
        _ => name.Length > 0 && char.IsAsciiLetterLower(name[0]) && Enum.TryParse(name, ignoreCase: true, out FieldKind kind) ? kind : null,
    };

    /// <summary>Reads a literal as the register contents of a type.</summary>
    private static ulong ParseValue(Line line, string type)
    {
        string token = line.Take();
        try
        {
            return type switch
            {
                "f32" => BitConverter.SingleToUInt32Bits(ParseFloat32(token)),
                "f64" => BitConverter.DoubleToUInt64Bits(ParseFloat64(token)),
                "bool" => token switch { "true" => 1, "false" => 0, _ => throw new FormatException() },
                "i64" or "u64" or "handle" => (ulong)ParseInteger(token),
                "char" or "i8" or "u8" or "i16" or "u16" or "i32" or "u32" => (uint)ParseInteger(token),
                _ => throw new FormatException(),
            };
        }
        catch (Exception e) when (e is FormatException or OverflowException)
        {
            throw line.Error($"'{token}' is not a valid {type}.");
        }
    }

    private static float ParseFloat32(string token) =>
        float.Parse(token.TrimEnd('f'), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static double ParseFloat64(string token) =>
        double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>Decimal, hexadecimal or a character between quotes. Values above i64 wrap, to allow u64.</summary>
    private static long ParseInteger(string token)
    {
        if (token is "true" or "false")
        {
            return token == "true" ? 1 : 0;
        }

        if (token[0] == '\'')
        {
            return Unescape(token).EnumerateRunes().Single().Value;
        }

        bool isNegative = token[0] == '-';
        string digits = isNegative ? token[1..] : token;
        ulong value = digits.StartsWith("0x", StringComparison.Ordinal)
            ? ulong.Parse(digits.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
            : ulong.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
        return isNegative ? -(long)value : (long)value;
    }

    /// <summary>Contents of a quoted token.</summary>
    private static string Unescape(string token)
    {
        var text = new StringBuilder();
        for (int i = 1; i < token.Length - 1; i++)
        {
            text.Append(token[i] != '\\' ? token[i] : token[++i] switch
            {
                'n' => '\n',
                't' => '\t',
                '0' => '\0',
                char other => other,
            });
        }

        return text.ToString();
    }

    private sealed class TypeSymbol(string name, int index)
    {
        private bool _isCompleting;

        public string Name { get; } = name;

        public int Index { get; } = index;

        public string Keyword { get; init; } = "";

        public TypeFlags Flags { get; init; }

        public TypeDefinition? Definition { get; set; }

        /// <summary>Offsets of the fields, inherited and nested ones included.</summary>
        public Dictionary<string, int> Fields { get; } = [];

        /// <summary>Vtable slots, or positions in the interface.</summary>
        public Dictionary<string, int> Slots { get; } = [];

        public Action? Complete { get; set; }

        /// <summary>Completes the type the first time it is needed: its size must be known to contain it.</summary>
        public void EnsureComplete()
        {
            if (Complete is not null && !_isCompleting)
            {
                _isCompleting = true;
                Complete();
                Complete = null;
            }
        }

        /// <summary>Finds a slot by name or number. Modules do not store the names of virtual methods.</summary>
        public int Slot(string method, Line line) => Slots.TryGetValue(method, out int slot) || int.TryParse(method, NumberStyles.None, CultureInfo.InvariantCulture, out slot)
            ? slot
            : throw line.Error($"'{Name}' has no virtual method '{method}'.");
    }

    private sealed class FunctionSymbol(string name, Signature signature)
    {
        public string Name { get; } = name;

        public Signature Signature { get; } = signature;

        public int Index { get; set; }

        public List<string> Parameters { get; init; } = [];

        public List<Line> Body { get; init; } = [];

        public Line? Header { get; init; }

        public FunctionFlags Flags { get; init; }
    }
}

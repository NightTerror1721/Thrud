using System.Globalization;
using System.Text.RegularExpressions;
using Thrud.Runtime;
using Thrud.Runtime.Bytecode;

namespace Thrud.Compiler.Assembly;

public sealed partial class Assembler
{
    [GeneratedRegex("""\G\s*(?:;.*|("(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)+'|->|\.\.|-?\d[\w.]*(?:(?<=[eE])[+-]\d+)?|-?inf|[A-Za-z_][\w:]*(?:\.[A-Za-z_]\w*|\[\])*|[(){}=,:]))""")]
    private static partial Regex TokenPattern { get; }

    private static List<Line> Tokenize(string text)
    {
        var result = new List<Line>();
        int number = 0;
        foreach (string raw in text.Split('\n'))
        {
            number++;
            string line = raw.TrimEnd();
            var tokens = new List<string>();
            int position = 0;
            while (position < line.Length)
            {
                Match match = TokenPattern.Match(line, position);
                if (!match.Success)
                {
                    throw new AssemblyException(number, $"Unexpected text: '{line[position..].Trim()}'.");
                }

                if (match.Groups[1].Success)
                {
                    tokens.AddRange(SplitColon(match.Groups[1].Value));
                }

                position = match.Index + match.Length;
            }

            if (tokens.Count > 0)
            {
                result.Add(new Line(number, tokens));
            }
        }

        return result;

        // A colon belongs to the name in ref:Node, but not in "x: i32" or in a label.
        static IEnumerable<string> SplitColon(string token) =>
            token.Length > 1 && token[^1] == ':' && token[0] != '"' && token[0] != '\'' ? [token[..^1], ":"] : [token];
    }

    /// <summary>The tokens of a line, with a position.</summary>
    private sealed class Line(int number, List<string> tokens)
    {
        private int _position;

        public int Number { get; } = number;

        public IReadOnlyList<string> Tokens { get; } = tokens;

        public bool IsAtEnd => _position == Tokens.Count;

        public bool IsNext(string token) => !IsAtEnd && Tokens[_position] == token;

        public bool TryTake(string token)
        {
            if (!IsNext(token))
            {
                return false;
            }

            _position++;
            return true;
        }

        public string Take() => IsAtEnd ? throw Error("Something is missing at the end.") : Tokens[_position++];

        public string TakeName()
        {
            string token = Take();
            return char.IsAsciiLetter(token[0]) || token[0] == '_' ? token : throw Error($"Expected a name, not '{token}'.");
        }

        public void Expect(string token)
        {
            if (!TryTake(token))
            {
                throw Error($"Expected '{token}'.");
            }
        }

        public void End()
        {
            if (!IsAtEnd)
            {
                throw Error($"Unexpected '{Tokens[_position]}'.");
            }
        }

        public AssemblyException Error(string message) => new(Number, message);
    }

    /// <summary>Assembles the body of one function.</summary>
    private sealed class BodyAssembler(Assembler owner, FunctionSymbol function)
    {
        private readonly Dictionary<string, int> _registers = [];
        private readonly Dictionary<string, Label> _labels = [];
        private readonly HashSet<string> _placedLabels = [];
        private readonly Dictionary<string, int> _memory = [];
        private FunctionBuilder _code = null!;
        private int _firstWindow;

        public void Assemble()
        {
            List<string> strong = [], weak = [], locals = [];
            var memory = new List<FieldDefinition>();
            var instructions = new List<Line>();
            int window = 0;
            foreach (Line line in function.Body)
            {
                if (line.TryTake("strong"))
                {
                    TakeNames(line, strong);
                }
                else if (line.TryTake("weak"))
                {
                    TakeNames(line, weak);
                }
                else if (line.TryTake("var"))
                {
                    TakeNames(line, locals);
                }
                else if (line.TryTake("window"))
                {
                    window = Math.Max(window, (int)ParseInteger(line.Take()));
                    line.End();
                }
                else if (line.TryTake("memory"))
                {
                    TakeMemory(line, memory);
                }
                else
                {
                    window = Math.Max(window, WindowUsedBy(line));
                    instructions.Add(line);
                }
            }

            (FieldDefinition[] placed, int memoryBytes, _) = owner._module.Layout(memory);
            int shared = Math.Max(function.Signature.Parameters.Length, function.Signature.Results.Length);
            var frame = new FrameLayout(shared, strong.Count, weak.Count, memoryBytes, locals.Count, window);
            _firstWindow = frame.FirstWindow;
            AddRegisters(function.Parameters, 0);
            AddRegisters(strong, frame.FirstOwned);
            AddRegisters(weak, frame.FirstWeak);
            AddRegisters(locals, frame.FirstLocal);
            _code = owner._module.DefineFunction(function.Name, function.Signature, frame, function.Flags);
            foreach (FieldDefinition field in placed)
            {
                _memory.Add(field.Name, field.Offset);
            }

            _code.MemoryRefs = [.. OffsetsOf(FieldKind.Ref, placed)];
            _code.MemoryWeakRefs = [.. OffsetsOf(FieldKind.Weak, placed)];
            foreach (Line line in instructions)
            {
                AssembleLine(line);
            }

            if (_labels.Keys.FirstOrDefault(l => !_placedLabels.Contains(l)) is { } missing)
            {
                throw function.Header!.Error($"The label '{missing}' of '{function.Name}' does not exist.");
            }
        }

        /// <summary>Offsets of the fields of a kind, with those inside structs.</summary>
        private IEnumerable<int> OffsetsOf(FieldKind kind, IEnumerable<FieldDefinition> fields) => fields.SelectMany(f =>
            f.Kind == kind ? [f.Offset]
            : f.Kind != FieldKind.Struct ? []
            : OffsetsOf(kind, owner._types.Values.First(t => t.Index == f.TypeIndex).Definition!.Fields).Select(o => f.Offset + o));

        private static void TakeNames(Line line, List<string> names)
        {
            do
            {
                names.Add(line.TakeName());
            }
            while (line.TryTake(","));
            line.End();
        }

        private void TakeMemory(Line line, List<FieldDefinition> fields)
        {
            do
            {
                string name = line.TakeName();
                line.Expect(":");
                string type = line.TakeName();
                fields.Add(FindKind(type) is { } kind
                    ? new FieldDefinition(name, kind, -1, 0)
                    : new FieldDefinition(name, FieldKind.Struct, owner.FindType(type, line).Index, 0));
            }
            while (line.TryTake(","));
            line.End();
        }

        private void AddRegisters(List<string> names, int first)
        {
            foreach (string name in names)
            {
                if (!_registers.TryAdd(name, first++))
                {
                    throw function.Header!.Error($"The register '{name}' is declared twice.");
                }
            }
        }

        /// <summary>Size that the call window needs for a line, where it can be known.</summary>
        private int WindowUsedBy(Line line)
        {
            int size = 0;
            foreach (string token in line.Tokens)
            {
                size = Math.Max(size, WindowIndex(token) + 1);
            }

            if (line.Tokens.Count >= 4 && WindowIndex(line.Tokens[1]) is >= 0 and int first)
            {
                string target = line.Tokens[3];
                Signature? signature = line.Tokens[0] switch
                {
                    "Call" => owner._functions.GetValueOrDefault(target)?.Signature,
                    "CallHost" => owner._hostFunctions.GetValueOrDefault(target).Signature,
                    "CallIntrinsic" when Intrinsics.Find(target) is >= 0 and int id => Intrinsics.SignatureOf(id),
                    _ => null,
                };
                if (signature is not null)
                {
                    size = Math.Max(size, first + Math.Max(signature.Parameters.Length, signature.Results.Length));
                }
            }

            return size;
        }

        /// <summary>The number in <c>w0</c>, <c>w1</c>…, or -1.</summary>
        private static int WindowIndex(string token) =>
            token.Length > 1 && token[0] == 'w' && int.TryParse(token.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                ? index : -1;

        private void AssembleLine(Line line)
        {
            if (line.Tokens.Count == 2 && line.Tokens[1] == ":")
            {
                if (!_placedLabels.Add(line.Tokens[0]))
                {
                    throw line.Error($"The label '{line.Tokens[0]}' appears twice.");
                }

                _code.Mark(Label(line.Tokens[0]));
                return;
            }

            if (line.TryTake("try"))
            {
                AssembleHandler(line);
                return;
            }

            string name = line.TakeName();
            if (!Enum.TryParse(name, out OpCode op) || !Enum.IsDefined(op))
            {
                throw line.Error($"Unknown instruction '{name}'.");
            }

            _code.SetLine(line.Number);
            try
            {
                AssembleInstruction(op, line);
            }
            catch (Exception e) when (e is FormatException or OverflowException or ArgumentException)
            {
                throw line.Error(e.Message);
            }

            line.End();
        }

        /// <summary><c>try start..end catch Type -> target, register</c>; the type can be <c>any</c>.</summary>
        private void AssembleHandler(Line line)
        {
            Label start = Label(line.TakeName());
            line.Expect("..");
            Label end = Label(line.TakeName());
            line.Expect("catch");
            string type = line.TakeName();
            line.Expect("->");
            Label target = Label(line.TakeName());
            line.Expect(",");
            int register = Register(line.TakeName(), line);
            line.End();
            _code.AddHandler(start, end, target, type == "any" ? -1 : owner.FindType(type, line).Index, register);
        }

        private void AssembleInstruction(OpCode op, Line line)
        {
            OpCodeInfo info = OpCodeInfo.Get(op);
            if (op == OpCode.Switch)
            {
                // Switch r, [default, case 0, case 1…] without brackets.
                int index = Register(line.TakeName(), line);
                var targets = new List<Label>();
                while (line.TryTake(","))
                {
                    targets.Add(Label(line.TakeName()));
                }

                _code.EmitSwitch(index, targets.ToArray().AsSpan(1), targets[0]);
                return;
            }

            if (op == OpCode.LoadConstN)
            {
                int target = Register(line.TakeName(), line);
                line.Expect(",");
                string name = line.TakeName();
                (int constant, int count) = owner._constants.TryGetValue(name, out (int, int) found)
                    ? found : throw line.Error($"Unknown constant '{name}'.");
                _code.Emit(op, target, constant, count);
                return;
            }

            bool isFirst = true;
            Label? jump = null;
            int a = Operand(info.A), b = Operand(info.B), c = Operand(info.C);
            if (jump is { } label)
            {
                _code.EmitJump(op, label, a, b);
            }
            else if (info.Format == InstructionFormat.AW)
            {
                line.Expect(",");
                string value = line.Take();
                bool isFloat = value.Contains('.', StringComparison.Ordinal) || value.Contains("inf", StringComparison.Ordinal) || value == "nan";
                _code.EmitExtended(op, isFloat ? BitConverter.DoubleToUInt64Bits(ParseFloat64(value)) : (ulong)ParseInteger(value), a);
            }
            else if (info.Format == InstructionFormat.ABCW)
            {
                line.Expect(",");
                uint stride = (uint)ParseInteger(line.Take());
                uint offset = line.TryTake(",") ? (uint)ParseInteger(line.Take()) : 0;
                _code.EmitExtended(op, ((ulong)offset << 32) | stride, a, b, c);
            }
            else if (info.IsWide)
            {
                _code.EmitWide(op, a, b);
            }
            else
            {
                _code.Emit(op, a, b, c);
            }

            int Operand(Operand operand)
            {
                if (operand == Runtime.Bytecode.Operand.None)
                {
                    return 0;
                }

                if (!isFirst)
                {
                    line.Expect(",");
                }

                isFirst = false;
                if (operand == Runtime.Bytecode.Operand.Jump)
                {
                    jump = Label(line.TakeName());
                    return 0;
                }

                return ParseOperand(operand, line);
            }
        }

        private int ParseOperand(Operand operand, Line line)
        {
            string token = line.Take();
            switch (operand)
            {
                case Operand.Function:
                    return owner.FindFunction(token, line).Index;
                case Operand.HostImport:
                    return owner._hostFunctions.TryGetValue(token, out (int Index, Signature) host)
                        ? host.Index : throw line.Error($"Unknown host function '{token}'.");
                case Operand.GlobalImport:
                    return owner._globalImports.TryGetValue(token, out int import)
                        ? import : throw line.Error($"Unknown imported global '{token}'.");
                case Operand.Intrinsic:
                    return Intrinsics.Find(token) is >= 0 and int id ? id : throw line.Error($"Unknown intrinsic '{token}'.");
                case Operand.Type:
                    return owner.FindType(token, line).Index;
                case Operand.Literal:
                    return owner._module.AddLiteral(Unescape(token));
                case Operand.Message:
                    return token == "none" ? -1 : owner._module.AddLiteral(Unescape(token));
                case Operand.Bits32 when token.Contains('.', StringComparison.Ordinal) || token is "inf" or "-inf" or "nan":
                    return BitConverter.SingleToInt32Bits(ParseFloat32(token));
                case Operand.Imm or Operand.Shift or Operand.Bits32 or Operand.Int32 or Operand.Count:
                    return unchecked((int)ParseInteger(token));
                case Operand.GlobalOffset when owner._globals.TryGetValue(token, out int global):
                    return global;
                case Operand.FrameOffset when _memory.TryGetValue(token, out int local):
                    return local;
                case Operand.FieldOffset or Operand.PointerOffset or Operand.GlobalOffset or Operand.FrameOffset or Operand.Slot:
                    return char.IsAsciiLetter(token[0]) ? Member(token, operand == Operand.Slot, line) : (int)ParseInteger(token);
                default:
                    return Register(token, line);
            }
        }

        /// <summary><c>Type.field</c> or <c>Type.method</c>.</summary>
        private int Member(string token, bool isMethod, Line line)
        {
            int dot = token.IndexOf('.', StringComparison.Ordinal);
            if (dot < 0)
            {
                throw line.Error($"Expected a member such as Type.name, not '{token}'.");
            }

            TypeSymbol type = owner.FindType(token[..dot], line);
            string member = token[(dot + 1)..];
            return isMethod ? type.Slot(member, line)
                : type.Fields.TryGetValue(member, out int offset) ? offset
                : throw line.Error($"'{type.Name}' has no field '{member}'.");
        }

        private int Register(string name, Line line) =>
            _registers.TryGetValue(name, out int register) ? register
            : WindowIndex(name) is >= 0 and int index ? _firstWindow + index
            : throw line.Error($"Unknown register '{name}'.");

        private Label Label(string name)
        {
            if (!_labels.TryGetValue(name, out Label label))
            {
                label = _code.DefineLabel();
                _labels.Add(name, label);
            }

            return label;
        }
    }
}

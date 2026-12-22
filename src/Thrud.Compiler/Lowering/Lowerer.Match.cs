using Thrud.Compiler.Binding;
using Thrud.Compiler.Symbols;
using Thrud.Compiler.Syntax;

namespace Thrud.Compiler.Lowering;

/// <summary>
/// <c>match</c> and <c>is</c> as jumps. The value is read once: a variable is tested in place, anything else
/// first goes to a temporary. Cases are tested in order, each falling to the next when a test fails; with
/// enough distinct numbers or enum cases close together, a <c>Switch</c> jumps straight to the cases that
/// can match. The last case that has no condition is not tested at all, because the match covers every
/// value; only its names are assigned.
/// </summary>
public sealed partial class Lowerer
{
    /// <summary>An <c>if</c> expression or a <c>match</c> expression: each branch writes the result.</summary>
    private static bool IsValueBranch(BoundExpression expression) => expression is BoundConditional or BoundMatchExpression;

    private BoundExpression? LowerValueBranch(BoundExpression expression, BoundExpression? target, bool isInitialization, bool used = false, bool discard = false) =>
        expression is BoundMatchExpression match
            ? LowerMatchExpression(match, target, isInitialization, used, discard)
            : LowerConditional((BoundConditional)expression, target, isInitialization, used, discard);

    /// <summary>
    /// Jumps to <paramref name="label"/> when the condition is <paramref name="jumpIfTrue"/>. A condition with
    /// statements in it is taken apart along <c>&amp;&amp;</c>, <c>||</c> and <c>!</c>, so that the names a
    /// pattern gives have their values on the path where it matched.
    /// </summary>
    private void LowerBranch(SyntaxNode syntax, BoundExpression condition, LabelSymbol label, bool jumpIfTrue)
    {
        if (!Branches(condition))
        {
            _output.Add(new BoundConditionalGoto(syntax, LowerExpression(condition, used: true), label, jumpIfTrue));
            return;
        }

        switch (condition)
        {
            case BoundUnary { Operator: UnaryOperator.LogicalNot } not:
                LowerBranch(syntax, not.Operand, label, !jumpIfTrue);
                return;
            case BoundBinary { Operator: BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr } logical:
            {
                // a && b jumps when true only if both are; when false, if either is. || is the mirror.
                bool isAnd = logical.Operator == BinaryOperator.LogicalAnd;
                if (isAnd != jumpIfTrue)
                {
                    LowerBranch(syntax, logical.Left, label, jumpIfTrue);
                    LowerBranch(syntax, logical.Right, label, jumpIfTrue);
                }
                else
                {
                    LabelSymbol skip = NewLabel("skip");
                    LowerBranch(syntax, logical.Left, skip, !jumpIfTrue);
                    LowerBranch(syntax, logical.Right, label, jumpIfTrue);
                    _output.Add(new BoundLabelStatement(syntax, skip));
                }

                return;
            }

            case BoundIsPattern isPattern:
            {
                BoundExpression value = Subject(isPattern.Value, isPattern.Pattern, guards: false);
                if (!jumpIfTrue)
                {
                    Test(isPattern.Pattern, value, label, assume: false);
                }
                else
                {
                    LabelSymbol fail = NewLabel("nomatch");
                    Test(isPattern.Pattern, value, fail, assume: false);
                    _output.Add(new BoundGoto(syntax, label));
                    _output.Add(new BoundLabelStatement(syntax, fail));
                }

                return;
            }

            default:
                _output.Add(new BoundConditionalGoto(syntax, LowerExpression(condition, used: true), label, jumpIfTrue));
                return;
        }
    }

    /// <summary>A condition as a value, through its jumps: a bool written true on one path and false on the other.</summary>
    private BoundExpression LowerBoolean(BoundExpression condition)
    {
        SyntaxNode syntax = condition.Syntax;
        var result = new LocalSymbol("<bool>", syntax.FirstToken!.Source, syntax.Span, TypeSymbol.Bool, isMutable: false);
        LabelSymbol fail = NewLabel("false"), end = NewLabel("endbool");
        LowerBranch(syntax, condition, fail, jumpIfTrue: false);
        Assign(syntax, result, new BoundLiteral(syntax, ConstantValue.True));
        _output.Add(new BoundGoto(syntax, end));
        _output.Add(new BoundLabelStatement(syntax, fail));
        Assign(syntax, result, new BoundLiteral(syntax, ConstantValue.False));
        _output.Add(new BoundLabelStatement(syntax, end));
        return new BoundVariableExpression(syntax, result);
    }

    /// <summary><c>x is p</c> as a value: a condition when it gives no names, otherwise a bool written on each path.</summary>
    private BoundExpression LowerIs(BoundIsPattern isPattern)
    {
        SyntaxNode syntax = isPattern.Syntax;
        if (!Branches(isPattern))
        {
            return Condition(isPattern.Pattern, LowerExpression(isPattern.Value, used: true)) ?? new BoundLiteral(syntax, ConstantValue.True);
        }

        BoundExpression value = Subject(isPattern.Value, isPattern.Pattern, guards: false);
        var result = new LocalSymbol("<is>", syntax.FirstToken!.Source, syntax.Span, TypeSymbol.Bool, isMutable: false);
        LabelSymbol fail = NewLabel("nomatch"), end = NewLabel("endis");
        Test(isPattern.Pattern, value, fail, assume: false);
        Assign(syntax, result, new BoundLiteral(syntax, ConstantValue.True));
        _output.Add(new BoundGoto(syntax, end));
        _output.Add(new BoundLabelStatement(syntax, fail));
        Assign(syntax, result, new BoundLiteral(syntax, ConstantValue.False));
        _output.Add(new BoundLabelStatement(syntax, end));
        return new BoundVariableExpression(syntax, result);
    }

    /// <summary>
    /// The value a pattern tests, read as often as the tests need: a variable or a part of one stays as it is,
    /// unless something run between the tests could change it; anything else goes to a temporary.
    /// </summary>
    private BoundExpression Subject(BoundExpression subject, BoundPattern? pattern, bool guards, IReadOnlyList<BoundMatchCase>? cases = null)
    {
        BoundExpression value = LowerExpression(subject, used: true);
        if (!BoundIsPattern.IsStable(value) || value is BoundLiteral)
        {
            return value is BoundLiteral ? value : Spill(value);
        }

        bool writes = pattern is not null && PatternMayWrite(pattern);
        if (cases is not null)
        {
            foreach (BoundMatchCase matchCase in cases)
            {
                writes |= (guards && matchCase.Guard is { } guard && MayWrite(guard)) || PatternMayWrite(matchCase.Pattern);
            }
        }

        return writes && !IsImmutable(value) ? Spill(value) : value;
    }

    /// <summary>
    /// Whether no code can change it: a part of a let local or of a parameter by value. Not of an <c>in</c>
    /// parameter, whose place another reference may change.
    /// </summary>
    private static bool IsImmutable(BoundExpression value) => value switch
    {
        BoundVariableExpression { Variable: ParameterSymbol { IsByReference: true } } => false,
        BoundVariableExpression { Variable: LocalSymbol or ParameterSymbol } variable => !variable.Variable.IsMutable,
        BoundFieldAccess access => IsImmutable(access.Receiver),
        _ => false,
    };

    /// <summary>Whether testing it runs code that may assign a variable: a comparison with a call.</summary>
    private static bool PatternMayWrite(BoundPattern pattern) => pattern switch
    {
        BoundRelationalPattern relational => MayWrite(relational.Value),
        BoundCasePattern casePattern => casePattern.Fields.Any(f => f is not null && PatternMayWrite(f)),
        BoundPartsPattern parts => parts.Parts.Any(p => p is not null && PatternMayWrite(p)),
        BoundOrPattern either => either.Alternatives.Any(PatternMayWrite),
        _ => false,
    };

    // The tests of a pattern.

    /// <summary>A part of a stable value: a field, an element, or the tag or the data of an enum.</summary>
    private static BoundFieldAccess Part(BoundExpression value, int index) =>
        new(value.Syntax, value, value.Type.Members[index], null, value.Type.Struct?.PartName(index) ?? index.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The integer of an enum without data, which the compares of the VM read.</summary>
    private static BoundExpression Scalar(BoundExpression value) => value.Type.IsSimpleEnum
        ? new BoundConversion(value.Syntax, value, value.Type.Scalar, isExplicit: true, value.Constant?.Scalar)
        : value;

    private static BoundExpression Compare(SyntaxNode syntax, BinaryOperator op, BoundExpression value, BoundExpression other) =>
        Comparison(syntax, op, Scalar(value), Scalar(other));

    private static BoundExpression? And(BoundExpression? left, BoundExpression? right) =>
        left is null ? right : right is null ? left : new BoundBinary(left.Syntax, BinaryOperator.LogicalAnd, left, right, TypeSymbol.Bool, null);

    /// <summary>
    /// The condition under which a pattern that gives no names matches <paramref name="value"/>, as one
    /// expression the emitter turns into fused compares; null when it matches anything.
    /// </summary>
    private BoundExpression? Condition(BoundPattern pattern, BoundExpression value)
    {
        SyntaxNode syntax = pattern.Syntax;
        switch (pattern)
        {
            case BoundConstantPattern constant when constant.Type == TypeSymbol.Bool:
                return constant.Value.AsBool ? value : new BoundUnary(syntax, UnaryOperator.LogicalNot, value, null);
            case BoundConstantPattern constant:
                return Compare(syntax, BinaryOperator.Equal, value, new BoundLiteral(syntax, constant.Value));
            case BoundRangePattern range:
            {
                BoundExpression? low = range.Low is { } start ? Compare(syntax, BinaryOperator.GreaterOrEqual, value, new BoundLiteral(syntax, start)) : null;
                BoundExpression high = Compare(syntax, range.IsInclusive ? BinaryOperator.LessOrEqual : BinaryOperator.Less, value, new BoundLiteral(syntax, range.High));
                return And(low, high);
            }

            case BoundRelationalPattern relational:
                return Compare(syntax, relational.Operator, value, LowerExpression(relational.Value, used: true));
            case BoundTypePattern typePattern:
                return IsOf(syntax, value, typePattern.Tested);
            case BoundCasePattern casePattern:
            {
                BoundExpression? condition = Compare(syntax, BinaryOperator.Equal, Part(value, 0), Tag(syntax, casePattern.Case));
                for (int i = 0; i < casePattern.Fields.Count; i++)
                {
                    if (casePattern.Fields[i] is { } field)
                    {
                        condition = And(condition, Condition(field, Part(value, casePattern.Case.Fields[i].Part)));
                    }
                }

                return condition;
            }

            case BoundPartsPattern parts:
            {
                BoundExpression? condition = null;
                for (int i = 0; i < parts.Parts.Count; i++)
                {
                    if (parts.Parts[i] is { } part)
                    {
                        condition = And(condition, Condition(part, Part(value, i)));
                    }
                }

                return condition;
            }

            case BoundOrPattern either:
            {
                BoundExpression? condition = null;
                foreach (BoundPattern alternative in either.Alternatives)
                {
                    if (Condition(alternative, value) is not { } test)
                    {
                        return null;
                    }

                    condition = condition is null ? test : new BoundBinary(syntax, BinaryOperator.LogicalOr, condition, test, TypeSymbol.Bool, null);
                }

                return condition;
            }

            default:
                return null;
        }
    }

    /// <summary>Whether an object is of a type: of <c>any</c>, each one is.</summary>
    private static BoundExpression IsOf(SyntaxNode syntax, BoundExpression value, TypeSymbol tested) =>
        tested.IsAny ? new BoundBinary(syntax, BinaryOperator.NotEqual, value, new BoundLiteral(syntax, new ConstantValue(value.Type, 0)), TypeSymbol.Bool, null)
            : new BoundTypeTest(syntax, value, tested);

    private static BoundLiteral Tag(SyntaxNode syntax, EnumCaseSymbol enumCase) => new(syntax, new ConstantValue(TypeSymbol.I32, (uint)enumCase.Ordinal));

    /// <summary>
    /// The tests of a pattern on a stable value, jumping to <paramref name="fail"/> when one fails, and the
    /// values of its names. With <paramref name="assume"/>, the pattern is known to match: only an
    /// alternative of <c>|</c> that gives names is still tested, to know which one gives them. A name for a
    /// part of a value that cannot change is no copy: its reads read the part.
    /// </summary>
    private void Test(BoundPattern pattern, BoundExpression value, LabelSymbol fail, bool assume, bool alias = true)
    {
        SyntaxNode syntax = pattern.Syntax;
        switch (pattern)
        {
            case BoundDiscardPattern:
                return;
            case BoundBindingPattern binding:
                if (alias && !binding.Local.IsAddressTaken && IsImmutable(value))
                {
                    (_aliases ??= [])[binding.Local] = value;
                }
                else
                {
                    _output.Add(new BoundLocalDeclaration(syntax, binding.Local, value));
                }

                return;
            case BoundTypePattern typePattern:
                if (!assume)
                {
                    _output.Add(new BoundConditionalGoto(syntax, IsOf(syntax, value, typePattern.Tested), fail, jumpIfTrue: false));
                }

                if (typePattern.Binding is { } name)
                {
                    // The object is known to be of the class: the name holds the same reference as one, or what the box holds.
                    var known = new BoundConversion(syntax, value, typePattern.Tested, isExplicit: false, null);
                    BoundExpression found = typePattern.Tested.Class is { Boxed: not null } ? Binder.Unboxed(syntax, known) : known;
                    if (name.Type.IsValueNullable)
                    {
                        // The T of a generic function, which is nullable in this instance.
                        found = new BoundAggregate(syntax, name.Type, [new BoundLiteral(syntax, ConstantValue.True), found], []);
                    }

                    Test(name, found, fail, assume, alias);
                }

                return;
            case BoundCasePattern casePattern:
                if (!assume)
                {
                    _output.Add(new BoundConditionalGoto(syntax, Compare(syntax, BinaryOperator.Equal, Part(value, 0), Tag(syntax, casePattern.Case)), fail, jumpIfTrue: false));
                }

                for (int i = 0; i < casePattern.Fields.Count; i++)
                {
                    if (casePattern.Fields[i] is { } field)
                    {
                        Test(field, Part(value, casePattern.Case.Fields[i].Part), fail, assume, alias);
                    }
                }

                return;
            case BoundPartsPattern parts:
                for (int i = 0; i < parts.Parts.Count; i++)
                {
                    if (parts.Parts[i] is { } part)
                    {
                        Test(part, Part(value, i), fail, assume, alias);
                    }
                }

                return;
            case BoundOrPattern either when either.HasBindings:
            {
                // Each alternative gives the names other parts: they are copies.
                LabelSymbol matched = NewLabel("matched");
                for (int i = 0; i < either.Alternatives.Count - 1; i++)
                {
                    LabelSymbol next = NewLabel("alternative");
                    Test(either.Alternatives[i], value, next, assume: false, alias: false);
                    _output.Add(new BoundGoto(syntax, matched));
                    _output.Add(new BoundLabelStatement(syntax, next));
                }

                Test(either.Alternatives[^1], value, fail, assume, alias: false);
                _output.Add(new BoundLabelStatement(syntax, matched));
                return;
            }

            default:
                if (!assume && Condition(pattern, value) is { } condition)
                {
                    _output.Add(new BoundConditionalGoto(syntax, condition, fail, jumpIfTrue: false));
                }

                return;
        }
    }

    // match.

    private void LowerMatchStatement(BoundMatchStatement match) =>
        LowerMatch(match.Syntax, match.Subject, match.Cases, needsEnd: true, matchCase => LowerStatement((BoundStatement)matchCase.Body));

    /// <summary>A match as a value: each body writes the target or a temporary, or, at a return, returns its value.</summary>
    private BoundExpression? LowerMatchExpression(BoundMatchExpression match, BoundExpression? target, bool isInitialization, bool used, bool discard)
    {
        SyntaxNode syntax = match.Syntax;
        bool returns = target is null && !used && !discard;
        if (target is null && used)
        {
            var temporary = new LocalSymbol("<match>", syntax.FirstToken!.Source, syntax.Span, match.Type, isMutable: false);
            target = new BoundVariableExpression(syntax, temporary);
            isInitialization = true;
        }

        LowerMatch(syntax, match.Subject, match.Cases, needsEnd: !returns, matchCase =>
        {
            var value = (BoundExpression)matchCase.Body;
            if (returns)
            {
                LowerStatement(new BoundReturn(value.Syntax, value));
            }
            else if (discard)
            {
                LowerExpressionStatement(new BoundExpressionStatement(value.Syntax, value));
            }
            else if (IsValueBranch(value))
            {
                LowerValueBranch(value, target, isInitialization);
            }
            else
            {
                _output.Add(new BoundExpressionStatement(value.Syntax, new BoundAssignment(value.Syntax, target!, LowerExpression(value, true), isInitialization)));
            }
        });
        return target;
    }

    /// <summary>The labels and the bodies of the match being lowered, and which of its ends are used.</summary>
    private sealed class MatchContext(IReadOnlyList<BoundMatchCase> cases, Action<BoundMatchCase> body, bool needsEnd, LabelSymbol end, LabelSymbol unmatched)
    {
        public IReadOnlyList<BoundMatchCase> Cases { get; } = cases;

        public Action<BoundMatchCase> Body { get; } = body;

        /// <summary>Whether a body that ends must jump past the others; not when each returns.</summary>
        public bool NeedsEnd { get; } = needsEnd;

        public LabelSymbol End { get; } = end;

        public LabelSymbol Unmatched { get; } = unmatched;

        public bool EndUsed { get; set; }

        public bool UnmatchedUsed { get; set; }
    }

    private void LowerMatch(SyntaxNode syntax, BoundExpression subject, IReadOnlyList<BoundMatchCase> cases, bool needsEnd, Action<BoundMatchCase> body)
    {
        BoundExpression value = Subject(subject, null, guards: true, cases);
        var match = new MatchContext(cases, body, needsEnd, NewLabel("endmatch"), NewLabel("unmatched"));
        if (SwitchPlan.Make(value.Type, cases) is { } plan)
        {
            LowerSwitched(syntax, value, plan, match);
        }
        else
        {
            LowerSequential(syntax, value, match);
        }

        if (match.UnmatchedUsed)
        {
            // Every value matches a case: this end is never reached.
            GotoEnd(syntax, match);
            _output.Add(new BoundLabelStatement(syntax, match.Unmatched));
            _output.Add(new BoundUnreachable(syntax));
        }

        if (match.EndUsed)
        {
            _output.Add(new BoundLabelStatement(syntax, match.End));
        }
    }

    private void GotoEnd(SyntaxNode syntax, MatchContext match)
    {
        if (match.NeedsEnd)
        {
            _output.Add(new BoundGoto(syntax, match.End));
            match.EndUsed = true;
        }
    }

    /// <summary>
    /// One case in place: its tests, its condition and its body, falling to <paramref name="next"/> when it does
    /// not match. The last case of a group that has no condition is not tested.
    /// </summary>
    private void LowerCase(SyntaxNode syntax, BoundMatchCase matchCase, BoundPattern pattern, BoundExpression value, LabelSymbol next, bool last, MatchContext match, LabelSymbol? sharedBody)
    {
        Test(pattern, value, next, assume: last && matchCase.Guard is null);
        if (matchCase.Guard is { } guard)
        {
            LowerBranch(guard.Syntax, guard, next, jumpIfTrue: false);
            match.UnmatchedUsed |= last;
        }

        if (sharedBody is not null)
        {
            _output.Add(new BoundGoto(syntax, sharedBody));
        }
        else
        {
            match.Body(matchCase);
        }
    }

    /// <summary>Each case in turn.</summary>
    private void LowerSequential(SyntaxNode syntax, BoundExpression value, MatchContext match)
    {
        IReadOnlyList<BoundMatchCase> cases = match.Cases;
        for (int i = 0; i < cases.Count; i++)
        {
            BoundMatchCase matchCase = cases[i];
            bool last = i == cases.Count - 1;
            LabelSymbol next = last ? match.Unmatched : NewLabel("case");
            _output.Add(new BoundStatementStart(matchCase.Syntax));
            LowerCase(syntax, matchCase, matchCase.Pattern, value, next, last, match, sharedBody: null);
            if (!last)
            {
                GotoEnd(syntax, match);
                _output.Add(new BoundLabelStatement(syntax, next));
            }
        }
    }

    /// <summary>
    /// A <c>Switch</c> on the number or the tag: one group of tests per number the cases name, holding the
    /// cases that can match it, and one for the other numbers. A body that only one group reaches is in that
    /// group; the others come after the groups, each once.
    /// </summary>
    private void LowerSwitched(SyntaxNode syntax, BoundExpression value, SwitchPlan plan, MatchContext match)
    {
        IReadOnlyList<BoundMatchCase> cases = match.Cases;
        List<long> keys = [.. plan.Keys.Order()];
        var groups = new List<List<(int Index, BoundPattern Pattern)>>(keys.Count + 1);
        foreach (long key in keys)
        {
            groups.Add(Rows(key));
        }

        if (plan.HasOthers)
        {
            groups.Add(Rows(null));
        }

        // How many groups reach each body.
        var reached = new int[cases.Count];
        foreach (List<(int Index, BoundPattern Pattern)> group in groups)
        {
            foreach ((int row, _) in group)
            {
                reached[row]++;
            }
        }

        var labels = new LabelSymbol[groups.Count];
        for (int g = 0; g < labels.Length; g++)
        {
            labels[g] = NewLabel(g < keys.Count ? "key" : "others");
        }

        // Without other values, a number no case names cannot occur in an enum: its entries go to any group.
        LabelSymbol others;
        if (plan.HasOthers)
        {
            others = labels[^1];
        }
        else if (plan.Type.Struct is { IsEnum: true, IsFlags: false })
        {
            others = labels[^1];
        }
        else
        {
            others = match.Unmatched;
            match.UnmatchedUsed = true;
        }

        var targets = new LabelSymbol[plan.Count];
        int next = 0;
        for (int i = 0; i < targets.Length; i++)
        {
            targets[i] = next < keys.Count && keys[next] == plan.Min + i ? labels[next++] : others;
        }

        // The index of the table: the number minus the smallest, as 32 bits; any value outside goes past its end.
        BoundExpression key32 = plan.Key(value);
        BoundExpression index = plan.Min == 0
            ? key32
            : Arithmetic(syntax, BinaryOperator.Subtract, key32, new BoundLiteral(syntax, ConstantValue.Integer(key32.Type, unchecked((ulong)plan.Min))));
        _output.Add(new BoundSwitch(syntax, index, targets, others));

        var shared = new LabelSymbol?[cases.Count];
        for (int g = 0; g < groups.Count; g++)
        {
            if (g > 0)
            {
                GotoEnd(syntax, match);
            }

            _output.Add(new BoundLabelStatement(syntax, labels[g]));
            List<(int Index, BoundPattern Pattern)> rows = groups[g];
            if (rows.Count == 0)
            {
                _output.Add(new BoundGoto(syntax, match.Unmatched));
                match.UnmatchedUsed = true;
            }

            for (int r = 0; r < rows.Count; r++)
            {
                (int i, BoundPattern pattern) = rows[r];
                bool last = r == rows.Count - 1;
                LabelSymbol fail = last ? match.Unmatched : NewLabel("case");
                LabelSymbol? body = reached[i] > 1 ? shared[i] ??= NewLabel("body") : null;
                LowerCase(syntax, cases[i], pattern, value, fail, last, match, body);
                if (!last)
                {
                    if (body is null)
                    {
                        GotoEnd(syntax, match);
                    }

                    _output.Add(new BoundLabelStatement(syntax, fail));
                }
            }
        }

        for (int i = 0; i < cases.Count; i++)
        {
            if (shared[i] is { } label)
            {
                GotoEnd(syntax, match);
                _output.Add(new BoundLabelStatement(syntax, label));
                match.Body(cases[i]);
            }
        }

        // The cases that can match values with this key, or with none of the keys.
        List<(int Index, BoundPattern Pattern)> Rows(long? key)
        {
            var rows = new List<(int Index, BoundPattern Pattern)>();
            for (int i = 0; i < cases.Count; i++)
            {
                if (plan.Residual(cases[i].Pattern, key) is { } residual)
                {
                    rows.Add((i, residual));
                }
            }

            return rows;
        }
    }

    /// <summary>When and how a match uses a <c>Switch</c>.</summary>
    private sealed class SwitchPlan
    {
        /// <summary>At least this many distinct numbers, so that the table beats a chain of compares.</summary>
        private const int MinimumKeys = 3;

        /// <summary>The largest table, in entries.</summary>
        private const int MaximumSpan = 1024;

        private SwitchPlan(TypeSymbol type, HashSet<long> keys, long min, int count, bool hasOthers)
        {
            Type = type;
            Keys = keys;
            Min = min;
            Count = count;
            HasOthers = hasOthers;
        }

        public TypeSymbol Type { get; }

        public HashSet<long> Keys { get; }

        public long Min { get; }

        /// <summary>The entries of the table, from <see cref="Min"/>.</summary>
        public int Count { get; }

        /// <summary>Whether some case can match a value that is none of the keys.</summary>
        public bool HasOthers { get; }

        /// <summary>
        /// A plan when the subject is an enum, a char or an integer of at most 32 bits, and the cases name at
        /// least <see cref="MinimumKeys"/> values that fill at least a third of the range between them.
        /// </summary>
        public static SwitchPlan? Make(TypeSymbol type, IReadOnlyList<BoundMatchCase> cases)
        {
            TypeSymbol scalar = type.IsDataEnum ? TypeSymbol.I32 : type.Scalar;
            if (!(type.IsDataEnum || scalar.IsInteger || scalar == TypeSymbol.Char) || scalar.Is64)
            {
                return null;
            }

            var keys = new HashSet<long>();
            bool hasOthers = false;
            foreach (BoundMatchCase matchCase in cases)
            {
                hasOthers |= Collect(matchCase.Pattern, keys);
            }

            if (keys.Count < MinimumKeys)
            {
                return null;
            }

            long min = keys.Min(), max = keys.Max();
            long span = max - min + 1;
            if (span > MaximumSpan || span > 3L * keys.Count)
            {
                return null;
            }

            // The numbers of the table that no case names go to the other values, or nowhere when no case can match them.
            return new SwitchPlan(type, keys, min, (int)span, hasOthers);
        }

        /// <summary>Adds the numbers a pattern names at the top; true if it can also match other numbers.</summary>
        private static bool Collect(BoundPattern pattern, HashSet<long> keys)
        {
            switch (pattern)
            {
                case BoundConstantPattern constant:
                    keys.Add(KeyOf(constant.Value));
                    return false;
                case BoundCasePattern casePattern:
                    keys.Add(casePattern.Case.Ordinal);
                    return false;
                case BoundOrPattern either:
                {
                    bool others = false;
                    foreach (BoundPattern alternative in either.Alternatives)
                    {
                        others |= Collect(alternative, keys);
                    }

                    return others;
                }

                default:
                    return true;
            }
        }

        private static long KeyOf(ConstantValue value)
        {
            ConstantValue scalar = value.Scalar;
            return scalar.Type.IsSigned ? scalar.AsInt64 : (long)scalar.AsExtended;
        }

        /// <summary>The 32-bit number the table is indexed by: the integer of the enum, the tag, or the number.</summary>
        public BoundExpression Key(BoundExpression value)
        {
            if (Type.IsDataEnum)
            {
                return Part(value, 0);
            }

            BoundExpression scalar = Scalar(value);
            TypeSymbol to = scalar.Type == TypeSymbol.Char || scalar.Type == TypeSymbol.U32 ? TypeSymbol.U32 : TypeSymbol.I32;
            return scalar.Type == to ? scalar : new BoundConversion(value.Syntax, scalar, to, isExplicit: true, null);
        }

        /// <summary>
        /// What is left to test of a pattern once the number is known to be <paramref name="key"/>, or to be none
        /// of the keys when it is null; null when the pattern cannot match.
        /// </summary>
        public BoundPattern? Residual(BoundPattern pattern, long? key)
        {
            SyntaxNode syntax = pattern.Syntax;
            switch (pattern)
            {
                case BoundConstantPattern constant:
                    return key == KeyOf(constant.Value) ? new BoundDiscardPattern(syntax, pattern.Type) : null;
                case BoundCasePattern casePattern:
                {
                    if (key != casePattern.Case.Ordinal)
                    {
                        return null;
                    }

                    // The tag is known: only the data are left, as parts of the enum.
                    var parts = new BoundPattern?[pattern.Type.Members.Count];
                    for (int i = 0; i < casePattern.Fields.Count; i++)
                    {
                        parts[casePattern.Case.Fields[i].Part] = casePattern.Fields[i];
                    }

                    return new BoundPartsPattern(syntax, pattern.Type, parts);
                }

                case BoundOrPattern either:
                {
                    var left = new List<BoundPattern>(either.Alternatives.Count);
                    foreach (BoundPattern alternative in either.Alternatives)
                    {
                        if (Residual(alternative, key) is { } residual)
                        {
                            left.Add(residual);
                        }
                    }

                    return left.Count switch
                    {
                        0 => null,
                        1 => left[0],
                        _ => new BoundOrPattern(syntax, pattern.Type, left),
                    };
                }

                case BoundRangePattern range when key is { } known:
                {
                    ConstantValue k = ConstantValue.Integer(range.Type, unchecked((ulong)known));
                    bool inside = (range.Low is not { } low || Holds(BinaryOperator.GreaterOrEqual, k, low))
                        && Holds(range.IsInclusive ? BinaryOperator.LessOrEqual : BinaryOperator.Less, k, range.High);
                    return inside ? new BoundDiscardPattern(syntax, pattern.Type) : null;
                }

                case BoundRelationalPattern { Value.Constant: { } limit } relational when key is { } known && !relational.Value.HasSideEffects:
                {
                    ConstantValue k = ConstantValue.Integer(relational.Type.Scalar, unchecked((ulong)known));
                    return Holds(relational.Operator, k, limit.Scalar) ? new BoundDiscardPattern(syntax, pattern.Type) : null;
                }

                default:
                    return pattern;
            }
        }

        private static bool Holds(BinaryOperator op, ConstantValue left, ConstantValue right) =>
            ConstantFolding.Binary(op, TypeSymbol.Bool, left, right, out _) is { } result && result.AsBool;
    }
}

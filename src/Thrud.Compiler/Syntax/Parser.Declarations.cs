using Thrud.Compiler.Diagnostics;

namespace Thrud.Compiler.Syntax;

internal sealed partial class Parser
{
    /// <summary>Where a list of items is: each place accepts different items.</summary>
    private enum ItemContext
    {
        File,
        Block,
        Members,
        EnumMembers,
    }

    private CompilationUnitSyntax ParseCompilationUnit()
    {
        var items = new List<SyntaxElement>();
        bool seenDeclaration = false;
        bool seenAny = false;
        while (Kind != SyntaxKind.EndOfFile)
        {
            if (Kind == SyntaxKind.CloseBrace)
            {
                ErrorExpected("a declaration");
                Skip();
                continue;
            }

            int before = _pos;
            SyntaxElement? item = ParseItem(ItemContext.File);
            if (item != null)
            {
                switch (item)
                {
                    case ModuleDeclarationSyntax when seenAny:
                        Error(Codes.ModuleNotFirst, item.Span);
                        break;
                    case ImportDeclarationSyntax when seenDeclaration:
                        Error(Codes.ImportAfterDeclaration, item.Span);
                        break;
                    case ModuleAttributesSyntax when seenDeclaration:
                        Error(Codes.ModuleAttributePlace, item.Span);
                        break;
                    case ImportDeclarationSyntax or ModuleDeclarationSyntax or ModuleAttributesSyntax:
                        break;
                    default:
                        seenDeclaration = true;
                        break;
                }

                seenAny = true;
                items.Add(item);
                EndOfItem(items);
            }
            else if (Kind == SyntaxKind.Semicolon)
            {
                items.Add(Take());
            }

            if (_pos == before && Kind != SyntaxKind.EndOfFile)
            {
                Skip();
            }
        }

        WarnDocComment(Current);
        return new CompilationUnitSyntax(List(items), Take()) { HasLambdas = _lambdas > 0 };
    }

    /// <summary>Reads the items of a block, a type or a conditional, up to '}'.</summary>
    private SyntaxList<SyntaxElement> ParseItems(ItemContext context)
    {
        var items = new List<SyntaxElement>();
        while (Kind is not (SyntaxKind.CloseBrace or SyntaxKind.EndOfFile))
        {
            if (Kind == SyntaxKind.Semicolon)
            {
                items.Add(Take());
                continue;
            }

            int before = _pos;
            SyntaxElement? item = ParseItem(context);
            if (item != null)
            {
                items.Add(item);
                if (item is EnumCaseSyntax { Comma: not null })
                {
                    continue;
                }

                EndOfItem(items);
            }

            if (_pos == before)
            {
                Skip();
            }
        }

        WarnDocComment(Current);
        return List(items);
    }

    private void WarnDocComment(SyntaxToken token)
    {
        if ((token.Flags & TokenFlags.DocComment) != 0)
        {
            Warning(Codes.DocCommentWithoutDeclaration, token.Span);
        }
    }

    /// <summary>Reads one item: a declaration, an import, an enum case or a statement.</summary>
    private SyntaxElement? ParseItem(ItemContext context)
    {
        if (!Enter())
        {
            Leave();
            return null;
        }

        try
        {
            SyntaxToken first = Current;
            SyntaxElement? item = ParseItemCore(context);
            if (item is not (DeclarationSyntax or EnumCaseSyntax or ImportDeclarationSyntax or ModuleDeclarationSyntax or ModuleAttributesSyntax) && item != null)
            {
                WarnDocComment(first);
            }

            return item;
        }
        finally
        {
            Leave();
        }
    }

    private SyntaxElement? ParseItemCore(ItemContext context)
    {
        State start = Save();
        // Attributes, unless the '[' starts an expression such as a collection literal.
        SyntaxList<AttributeListSyntax> attributes = EmptyList<AttributeListSyntax>();
        if (context == ItemContext.File && IsModuleAttributeList())
        {
            SyntaxList<AttributeListSyntax> ofModule = ParseAttributeLists(ofModule: true);
            if (!IsWord("module"))
            {
                return new ModuleAttributesSyntax(ofModule);
            }

            attributes = ofModule;
        }
        else if (Kind == SyntaxKind.OpenBracket && !(PeekKind(1) == SyntaxKind.WeakKeyword))
        {
            State state = Save();
            SyntaxList<AttributeListSyntax> parsed = ParseAttributeLists();
            bool isDeclaration = !HasErrorsSince(state)
                && (IsDeclarationStart(0) || IsWord("module") || Kind == SyntaxKind.ImportKeyword
                    || (context == ItemContext.EnumMembers && Kind == SyntaxKind.Identifier));
            if (isDeclaration || context is ItemContext.Members or ItemContext.EnumMembers)
            {
                attributes = parsed;
            }
            else
            {
                Restore(state);
            }
        }

        if (IsWord("module") && PeekKind(1) == SyntaxKind.Identifier && !NewlineBeforeAt(1) && context == ItemContext.File)
        {
            SyntaxToken keyword = Take();
            return new ModuleDeclarationSyntax(attributes, keyword, ParsePath());
        }

        if ((Kind == SyntaxKind.ImportKeyword || (Kind == SyntaxKind.PublicKeyword && PeekKind(1) == SyntaxKind.ImportKeyword))
            && attributes.Count == 0)
        {
            return ParseImport();
        }

        if (context == ItemContext.EnumMembers && !IsDeclarationStart(0) && Kind is SyntaxKind.Identifier or SyntaxKind.Underscore)
        {
            return ParseEnumCase(attributes);
        }

        SyntaxList<SyntaxToken> modifiers = ParseModifiers();
        DeclarationSyntax? declaration = ParseDeclarationAfterModifiers(attributes, modifiers, context);
        if (declaration != null)
        {
            return declaration;
        }

        if (attributes.Count > 0 || modifiers.Count > 0)
        {
            // Keep every token in the tree: go back and skip the whole item.
            SyntaxToken found = Current;
            Restore(start);
            Error(Codes.ExpectedDeclaration, found.Span, SyntaxFacts.Describe(found.Kind));
            SkipToEndOfStatement();
            return null;
        }

        if (context is ItemContext.Members or ItemContext.EnumMembers)
        {
            Error(Codes.ExpectedMember, Current.Span, SyntaxFacts.Describe(Kind));
            SkipToEndOfStatement();
            return null;
        }

        return ParseStatement();
    }

    // Modifiers and the start of declarations.

    private static bool IsModifierKeyword(SyntaxKind kind) => kind is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword
        or SyntaxKind.ProtectedKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.StaticKeyword or SyntaxKind.AbstractKeyword
        or SyntaxKind.VirtualKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.SealedKeyword or SyntaxKind.WeakKeyword
        or SyntaxKind.ReadonlyKeyword or SyntaxKind.CoKeyword;

    private bool IsContextualModifierAt(int offset) =>
        ((IsWordAt(offset, "extern") || IsWordAt(offset, "stack") || IsWordAt(offset, "constonly")) && IsDeclarationStart(offset + 1))
        || (IsWordAt(offset, "implicit") && PeekKind(offset + 1) == SyntaxKind.OperatorKeyword)
        || (PeekKind(offset) == SyntaxKind.RefKeyword && PeekKind(offset + 1) is SyntaxKind.LetKeyword or SyntaxKind.VarKeyword);

    /// <summary>Whether a modifier or a declaration keyword is at <paramref name="offset"/>.</summary>
    private bool IsDeclarationStart(int offset)
    {
        SyntaxKind kind = PeekKind(offset);
        switch (kind)
        {
            case SyntaxKind.FnKeyword or SyntaxKind.LetKeyword or SyntaxKind.VarKeyword or SyntaxKind.PropKeyword
                or SyntaxKind.StructKeyword or SyntaxKind.ClassKeyword or SyntaxKind.InterfaceKeyword or SyntaxKind.EnumKeyword
                or SyntaxKind.ExtendKeyword or SyntaxKind.EventKeyword or SyntaxKind.OperatorKeyword:
                return true;
            case SyntaxKind.ConstKeyword:
                return true;
            case SyntaxKind.CoKeyword:
                return PeekKind(offset + 1) is SyntaxKind.FnKeyword || IsWordAt(offset + 1, "on") || IsModifierKeyword(PeekKind(offset + 1));
            case SyntaxKind.WeakKeyword:
                return PeekKind(offset + 1) is SyntaxKind.LetKeyword or SyntaxKind.VarKeyword || IsModifierKeyword(PeekKind(offset + 1));
            case SyntaxKind.ReadonlyKeyword:
                return IsDeclarationStart(offset + 1);
            case SyntaxKind.RefKeyword:
                return IsContextualModifierAt(offset);
            case SyntaxKind.Identifier:
                return IsContextualModifierAt(offset) || IsContextualDeclarationAt(offset);
            default:
                return IsModifierKeyword(kind);
        }
    }

    /// <summary><c>type Name =</c>, <c>on event(</c> or <c>constructor</c>.</summary>
    private bool IsContextualDeclarationAt(int offset)
    {
        if (IsWordAt(offset, "type"))
        {
            return PeekKind(offset + 1) == SyntaxKind.Identifier && PeekKind(offset + 2) is SyntaxKind.Equals or SyntaxKind.Less;
        }

        if (IsWordAt(offset, "on"))
        {
            // on path(…)
            int i = offset + 1;
            if (PeekKind(i) != SyntaxKind.Identifier)
            {
                return false;
            }

            while (PeekKind(i + 1) == SyntaxKind.Dot && PeekKind(i + 2) == SyntaxKind.Identifier)
            {
                i += 2;
            }

            return PeekKind(i + 1) == SyntaxKind.OpenParen;
        }

        if (IsWordAt(offset, "constructor"))
        {
            SyntaxToken next = Peek(offset + 1);
            return next.Kind is SyntaxKind.OpenParen or SyntaxKind.OpenBracket or SyntaxKind.Colon or SyntaxKind.OpenBrace
                or SyntaxKind.Semicolon or SyntaxKind.FatArrow or SyntaxKind.EndOfFile or SyntaxKind.CloseBrace || next.HasNewlineBefore;
        }

        return false;
    }

    private SyntaxList<SyntaxToken> ParseModifiers()
    {
        var modifiers = new List<SyntaxToken>();
        while (true)
        {
            SyntaxKind kind = Kind;
            if (kind == SyntaxKind.ConstKeyword)
            {
                // const is a modifier only before another declaration keyword: const fn, const struct…
                SyntaxKind next = PeekKind(1);
                bool modifier = next is SyntaxKind.FnKeyword or SyntaxKind.StructKeyword or SyntaxKind.ClassKeyword
                    or SyntaxKind.EnumKeyword or SyntaxKind.InterfaceKeyword or SyntaxKind.PropKeyword or SyntaxKind.OperatorKeyword
                    || IsModifierKeyword(next) || IsWordAt(1, "constructor");
                if (!modifier)
                {
                    break;
                }

                modifiers.Add(Take());
                continue;
            }

            if (kind == SyntaxKind.CoKeyword && !(PeekKind(1) is SyntaxKind.FnKeyword || IsWordAt(1, "on") || IsModifierKeyword(PeekKind(1))))
            {
                break;
            }

            if (kind == SyntaxKind.WeakKeyword && PeekKind(1) is not (SyntaxKind.LetKeyword or SyntaxKind.VarKeyword) && !IsModifierKeyword(PeekKind(1)))
            {
                break;
            }

            if (kind == SyntaxKind.ReadonlyKeyword && !IsDeclarationStart(1))
            {
                break;
            }

            if (IsModifierKeyword(kind) || IsContextualModifierAt(0))
            {
                modifiers.Add(Take());
                continue;
            }

            break;
        }

        return List(modifiers);
    }

    private DeclarationSyntax? ParseDeclarationAfterModifiers(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, ItemContext context)
    {
        switch (Kind)
        {
            case SyntaxKind.FnKeyword:
                return ParseFunction(attributes, modifiers);
            case SyntaxKind.LetKeyword or SyntaxKind.VarKeyword:
                return ParseVariable(attributes, modifiers);
            case SyntaxKind.ConstKeyword:
                return ParseConstLed(attributes, modifiers, context);
            case SyntaxKind.PropKeyword:
                return ParseProperty(attributes, modifiers);
            case SyntaxKind.StructKeyword:
                return ParseTypeDeclaration(SyntaxKind.StructDeclaration, attributes, modifiers);
            case SyntaxKind.ClassKeyword:
                return ParseTypeDeclaration(SyntaxKind.ClassDeclaration, attributes, modifiers);
            case SyntaxKind.InterfaceKeyword:
                return ParseTypeDeclaration(SyntaxKind.InterfaceDeclaration, attributes, modifiers);
            case SyntaxKind.EnumKeyword:
                return ParseEnum(attributes, modifiers);
            case SyntaxKind.ExtendKeyword:
                return ParseExtension(attributes, modifiers);
            case SyntaxKind.EventKeyword when PeekKind(1) == SyntaxKind.Identifier:
                return ParseEvent(attributes, modifiers);
            case SyntaxKind.OperatorKeyword:
                return ParseOperator(attributes, modifiers);
            case SyntaxKind.Identifier when IsContextualDeclarationAt(0):
                if (IsWord("type"))
                {
                    return ParseTypeAlias(attributes, modifiers);
                }

                if (IsWord("on"))
                {
                    return ParseAnswer(attributes, modifiers);
                }

                return ParseConstructor(attributes, modifiers);
            default:
                return null;
        }
    }

    // File level.

    private PathSyntax ParsePath()
    {
        var elements = new List<SyntaxElement> { ExpectName() };
        while (Kind == SyntaxKind.Dot && PeekKind(1) == SyntaxKind.Identifier)
        {
            elements.Add(Take());
            elements.Add(Take());
        }

        return new PathSyntax(new SeparatedList<SyntaxToken>([.. elements]));
    }

    private ImportDeclarationSyntax ParseImport()
    {
        SyntaxToken? publicKeyword = TakeIf(SyntaxKind.PublicKeyword);
        SyntaxToken importKeyword = Expect(SyntaxKind.ImportKeyword);
        PathSyntax path = ParsePath();
        SyntaxToken? asKeyword = null;
        SyntaxToken? alias = null;
        ImportNameListSyntax? names = null;
        if (Kind == SyntaxKind.AsKeyword)
        {
            asKeyword = Take();
            alias = ExpectName();
        }
        else if (Kind == SyntaxKind.Dot && PeekKind(1) == SyntaxKind.OpenBrace)
        {
            SyntaxToken dot = Take();
            SyntaxToken open = Take();
            SeparatedList<ImportNameSyntax> list = Group(true, () => ParseSeparated(ParseImportName, SyntaxKind.CloseBrace));
            names = new ImportNameListSyntax(dot, open, list, Expect(SyntaxKind.CloseBrace));
        }

        return new ImportDeclarationSyntax(publicKeyword, importKeyword, path, asKeyword, alias, names);
    }

    private ImportNameSyntax ParseImportName()
    {
        SyntaxToken name = ExpectName();
        if (Kind == SyntaxKind.AsKeyword)
        {
            SyntaxToken asKeyword = Take();
            return new ImportNameSyntax(name, asKeyword, ExpectName());
        }

        return new ImportNameSyntax(name, null, null);
    }

    private bool IsModuleAttributeList() => Kind == SyntaxKind.OpenBracket && IsWordAt(1, "module") && PeekKind(2) == SyntaxKind.Colon;

    /// <param name="ofModule">Only those that say <c>module:</c>.</param>
    private SyntaxList<AttributeListSyntax> ParseAttributeLists(bool ofModule = false)
    {
        var lists = new List<AttributeListSyntax>();
        while (ofModule ? IsModuleAttributeList() : Kind == SyntaxKind.OpenBracket)
        {
            SyntaxToken open = Take();
            SyntaxToken? target = null;
            SyntaxToken? colon = null;
            if (IsWord("module") && PeekKind(1) == SyntaxKind.Colon)
            {
                target = Take();
                colon = Take();
            }

            SeparatedList<AttributeSyntax> attributes = Group(true, () => ParseSeparated(ParseAttribute, SyntaxKind.CloseBracket, allowEmpty: false));
            lists.Add(new AttributeListSyntax(open, target, colon, attributes, Expect(SyntaxKind.CloseBracket)));
        }

        return List(lists);
    }

    private AttributeSyntax ParseAttribute()
    {
        PathSyntax name = ParsePath();
        ArgumentListSyntax? arguments = Kind == SyntaxKind.OpenParen ? ParseArgumentList() : null;
        return new AttributeSyntax(name, arguments);
    }

    // Parts of declarations.

    private ParameterListSyntax ParseParameterList()
    {
        SyntaxToken open = Expect(SyntaxKind.OpenParen);
        SeparatedList<ParameterSyntax> parameters = Group(true, () => ParseSeparated(ParseParameter, SyntaxKind.CloseParen));
        return new ParameterListSyntax(open, parameters, Expect(SyntaxKind.CloseParen));
    }

    private ParameterSyntax ParseParameter()
    {
        SyntaxList<AttributeListSyntax> attributes = Kind == SyntaxKind.OpenBracket ? ParseAttributeLists() : EmptyList<AttributeListSyntax>();
        SyntaxToken? modifier = null;
        if (Kind is SyntaxKind.ConstKeyword or SyntaxKind.RefKeyword or SyntaxKind.InKeyword or SyntaxKind.OutKeyword
            || (IsWord("params") && PeekKind(1) == SyntaxKind.Identifier))
        {
            modifier = Take();
        }

        SyntaxToken name = ExpectName();
        TypeAnnotationSyntax? type = ParseTypeAnnotation(required: true);
        EqualsValueSyntax? defaultValue = ParseEqualsValue();
        return new ParameterSyntax(attributes, modifier, name, type, defaultValue);
    }

    private TypeAnnotationSyntax? ParseTypeAnnotation(bool required)
    {
        if (Kind == SyntaxKind.Colon)
        {
            SyntaxToken colon = Take();
            return new TypeAnnotationSyntax(colon, ParseType());
        }

        if (required)
        {
            return new TypeAnnotationSyntax(Expect(SyntaxKind.Colon), ParseType());
        }

        return null;
    }

    private EqualsValueSyntax? ParseEqualsValue()
    {
        if (Kind != SyntaxKind.Equals)
        {
            return null;
        }

        SyntaxToken equals = Take();
        return new EqualsValueSyntax(equals, ParseExpression());
    }

    private TypeParameterListSyntax? ParseTypeParameterList()
    {
        if (Kind != SyntaxKind.Less)
        {
            return null;
        }

        SyntaxToken open = Take();
        SeparatedList<TypeParameterSyntax> parameters = Group(true, () => ParseSeparated(ParseTypeParameter, SyntaxKind.Greater, allowEmpty: false));
        return new TypeParameterListSyntax(open, parameters, Expect(SyntaxKind.Greater));
    }

    private TypeParameterSyntax ParseTypeParameter()
    {
        if (Kind == SyntaxKind.ConstKeyword)
        {
            SyntaxToken constKeyword = Take();
            SyntaxToken constName = ExpectName();
            SyntaxToken constColon = Expect(SyntaxKind.Colon);
            return new TypeParameterSyntax(constKeyword, constName, constColon, null, ParseType());
        }

        SyntaxToken? variance = Kind is SyntaxKind.InKeyword or SyntaxKind.OutKeyword ? Take() : null;
        SyntaxToken name = ExpectName();
        if (Kind == SyntaxKind.Colon)
        {
            SyntaxToken colon = Take();
            return new TypeParameterSyntax(variance, name, colon, ParseConstraint(), null);
        }

        return new TypeParameterSyntax(variance, name, null, null, null);
    }

    private ConstraintSyntax ParseConstraint()
    {
        if (Kind is SyntaxKind.ClassKeyword or SyntaxKind.StructKeyword or SyntaxKind.EnumKeyword)
        {
            return new ConstraintSyntax(null, null, null, Take(), null, null);
        }

        if (IsWord("constructor") && PeekKind(1) == SyntaxKind.OpenParen)
        {
            SyntaxToken keyword = Take();
            SyntaxToken open = Take();
            return new ConstraintSyntax(null, null, null, keyword, open, Expect(SyntaxKind.CloseParen));
        }

        SyntaxToken? constKeyword = TakeIf(SyntaxKind.ConstKeyword);
        SyntaxToken? fnKeyword = constKeyword != null ? TakeIf(SyntaxKind.FnKeyword) : null;
        return new ConstraintSyntax(constKeyword, fnKeyword, ParseType(), null, null, null);
    }

    private SyntaxList<WhereClauseSyntax> ParseWhereClauses()
    {
        var clauses = new List<WhereClauseSyntax>();
        while (IsWord("where"))
        {
            SyntaxToken where = Take();
            if (Kind == SyntaxKind.Identifier && PeekKind(1) == SyntaxKind.Colon)
            {
                SyntaxToken name = Take();
                SyntaxToken colon = Take();
                SeparatedList<ConstraintSyntax> constraints = ParseConstraintList();
                clauses.Add(new WhereClauseSyntax(where, name, colon, constraints, null));
            }
            else
            {
                ExpressionSyntax condition = Condition(ParseExpression);
                clauses.Add(new WhereClauseSyntax(where, null, null, null, condition));
            }
        }

        return List(clauses);
    }

    private SeparatedList<ConstraintSyntax> ParseConstraintList()
    {
        var elements = new List<SyntaxElement> { ParseConstraint() };
        while (Kind == SyntaxKind.Comma)
        {
            elements.Add(Take());
            elements.Add(ParseConstraint());
        }

        return new SeparatedList<ConstraintSyntax>([.. elements]);
    }

    private BaseListSyntax? ParseBaseList()
    {
        if (Kind != SyntaxKind.Colon)
        {
            return null;
        }

        SyntaxToken colon = Take();
        var elements = new List<SyntaxElement> { ParseType() };
        while (Kind == SyntaxKind.Comma)
        {
            elements.Add(Take());
            elements.Add(ParseType());
        }

        return new BaseListSyntax(colon, new SeparatedList<TypeSyntax>([.. elements]));
    }

    /// <summary>A block, an arrow body, or nothing for members without a body.</summary>
    private SyntaxNode? ParseFunctionBody()
    {
        if (Kind == SyntaxKind.OpenBrace)
        {
            return ParseBlock();
        }

        if (Kind == SyntaxKind.FatArrow)
        {
            SyntaxToken arrow = Take();
            return new ArrowBodySyntax(arrow, ParseExpression());
        }

        return null;
    }

    // Declarations.

    private FunctionDeclarationSyntax ParseFunction(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers)
    {
        SyntaxToken fn = Take();
        SyntaxToken name = Kind == SyntaxKind.ThisKeyword ? Take() : ExpectName();
        TypeParameterListSyntax? typeParameters = ParseTypeParameterList();
        ParameterListSyntax parameters = ParseParameterList();
        YieldsClauseSyntax? yields = null;
        if (IsWord("yields"))
        {
            SyntaxToken word = Take();
            yields = new YieldsClauseSyntax(word, ParseType());
        }

        ReturnClauseSyntax? returnType = ParseReturnClause();
        SyntaxList<WhereClauseSyntax> where = ParseWhereClauses();
        SyntaxNode? body = ParseFunctionBody();
        return new FunctionDeclarationSyntax(attributes, modifiers, fn, name, typeParameters, parameters, yields, returnType, where, body);
    }

    private ReturnClauseSyntax? ParseReturnClause()
    {
        if (Kind != SyntaxKind.ThinArrow)
        {
            return null;
        }

        SyntaxToken arrow = Take();
        return new ReturnClauseSyntax(arrow, ParseType());
    }

    private VariableDeclarationSyntax ParseVariable(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers)
    {
        SyntaxToken keyword = Take();
        BindingSyntax binding = ParseBinding();
        TypeAnnotationSyntax? type = ParseTypeAnnotation(required: false);
        EqualsValueSyntax? initializer = ParseEqualsValue();
        SyntaxToken? elseKeyword = null;
        StatementSyntax? elseBody = null;
        if (initializer != null && Kind == SyntaxKind.ElseKeyword)
        {
            elseKeyword = Take();
            elseBody = ParseBody();
        }

        return new VariableDeclarationSyntax(attributes, modifiers, keyword, binding, type, initializer, elseKeyword, elseBody);
    }

    /// <summary>Everything that starts with <c>const</c> after the modifiers.</summary>
    private DeclarationSyntax? ParseConstLed(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, ItemContext context)
    {
        SyntaxKind next = PeekKind(1);
        bool declarationContext = context is ItemContext.File or ItemContext.Members or ItemContext.EnumMembers;
        if (next == SyntaxKind.ForKeyword)
        {
            return null;
        }

        if (next == SyntaxKind.IfKeyword || next == SyntaxKind.MatchKeyword)
        {
            // A conditional takes no attributes or modifiers: its declarations do.
            if (!declarationContext || attributes.Count > 0 || modifiers.Count > 0)
            {
                return null;
            }

            return next == SyntaxKind.IfKeyword ? ParseConditionalDeclaration(context) : ParseConditionalMatch(context);
        }

        SyntaxToken constKeyword = Take();
        if (IsWord("assert") && PeekKind(1) == SyntaxKind.OpenParen)
        {
            SyntaxToken assert = Take();
            return new ConstAssertSyntax(attributes, modifiers, constKeyword, assert, ParseArgumentList());
        }

        BindingSyntax binding = ParseBinding();
        TypeAnnotationSyntax? type = ParseTypeAnnotation(required: false);
        return new ConstantDeclarationSyntax(attributes, modifiers, constKeyword, binding, type, ParseEqualsValue());
    }

    private ConditionalDeclarationSyntax ParseConditionalDeclaration(ItemContext context)
    {
        SyntaxToken constKeyword = Take();
        SyntaxToken ifKeyword = Take();
        ExpressionSyntax condition = Condition(ParseExpression);
        SyntaxToken? arrow = null;
        SyntaxNode body;
        if (Kind == SyntaxKind.FatArrow)
        {
            arrow = Take();
            body = ParseSingleDeclaration(context);
        }
        else
        {
            body = ParseDeclarationBlock(context);
        }

        ConditionalElseSyntax? elseClause = null;
        if (Kind == SyntaxKind.ElseKeyword)
        {
            SyntaxToken elseKeyword = Take();
            SyntaxNode elseBody = (Kind == SyntaxKind.ConstKeyword && PeekKind(1) == SyntaxKind.IfKeyword)
                ? ParseConditionalDeclaration(context)
                : ParseDeclarationBlock(context);
            elseClause = new ConditionalElseSyntax(elseKeyword, elseBody);
        }

        return new ConditionalDeclarationSyntax(constKeyword, ifKeyword, condition, arrow, body, elseClause);
    }

    private SyntaxNode ParseSingleDeclaration(ItemContext context)
    {
        SyntaxElement? item = ParseItem(context);
        if (item is SyntaxNode node)
        {
            return node;
        }

        ErrorExpected("a declaration");
        return new DeclarationBlockSyntax(Missing(SyntaxKind.OpenBrace), EmptyList<SyntaxElement>(), Missing(SyntaxKind.CloseBrace));
    }

    private DeclarationBlockSyntax ParseDeclarationBlock(ItemContext context)
    {
        SyntaxToken open = Expect(SyntaxKind.OpenBrace);
        SyntaxList<SyntaxElement> items = Group(false, () => ParseItems(context));
        return new DeclarationBlockSyntax(open, items, Expect(SyntaxKind.CloseBrace));
    }

    private ConditionalMatchDeclarationSyntax ParseConditionalMatch(ItemContext context)
    {
        SyntaxToken constKeyword = Take();
        SyntaxToken matchKeyword = Expect(SyntaxKind.MatchKeyword);
        ExpressionSyntax subject = Condition(ParseExpression);
        SyntaxToken open = Expect(SyntaxKind.OpenBrace);
        var cases = new List<SyntaxElement>();
        Group(false, () =>
        {
            while (Kind is not (SyntaxKind.CloseBrace or SyntaxKind.EndOfFile))
            {
                if (Kind == SyntaxKind.Semicolon)
                {
                    cases.Add(Take());
                    continue;
                }

                if (Kind != SyntaxKind.CaseKeyword)
                {
                    ErrorExpected("'case'");
                    SkipToEndOfStatement();
                    continue;
                }

                SyntaxToken caseKeyword = Take();
                PatternSyntax pattern = ParsePattern();
                SyntaxToken arrow = Expect(SyntaxKind.FatArrow);
                SyntaxNode body = Kind == SyntaxKind.OpenBrace ? ParseDeclarationBlock(context) : ParseSingleDeclaration(context);
                cases.Add(new ConditionalMatchCaseSyntax(caseKeyword, pattern, arrow, body));
                EndOfItem(cases);
            }

            return 0;
        });
        return new ConditionalMatchDeclarationSyntax(constKeyword, matchKeyword, subject, open, List(cases), Expect(SyntaxKind.CloseBrace));
    }

    private PropertyDeclarationSyntax ParseProperty(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers)
    {
        SyntaxToken prop = Take();
        SyntaxToken name;
        SyntaxToken? openBracket = null;
        SeparatedList<ParameterSyntax>? parameters = null;
        SyntaxToken? closeBracket = null;
        if (Kind == SyntaxKind.ThisKeyword)
        {
            name = Take();
            openBracket = Expect(SyntaxKind.OpenBracket);
            parameters = Group(true, () => ParseSeparated(ParseParameter, SyntaxKind.CloseBracket, allowEmpty: false));
            closeBracket = Expect(SyntaxKind.CloseBracket);
        }
        else
        {
            name = ExpectName();
        }

        TypeAnnotationSyntax type = ParseTypeAnnotation(required: true)!;
        AccessorListSyntax? accessors = null;
        EqualsValueSyntax? initializer = null;
        ArrowBodySyntax? arrowBody = null;
        if (Kind == SyntaxKind.FatArrow)
        {
            SyntaxToken arrow = Take();
            arrowBody = new ArrowBodySyntax(arrow, ParseExpression());
        }
        else
        {
            accessors = ParseAccessorList();
            initializer = ParseEqualsValue();
        }

        return new PropertyDeclarationSyntax(attributes, modifiers, prop, name, openBracket, parameters, closeBracket, type, accessors, initializer, arrowBody);
    }

    private AccessorListSyntax ParseAccessorList()
    {
        SyntaxToken open = Expect(SyntaxKind.OpenBrace);
        var items = new List<SyntaxElement>();
        Group(false, () =>
        {
            while (Kind is not (SyntaxKind.CloseBrace or SyntaxKind.EndOfFile))
            {
                if (Kind == SyntaxKind.Semicolon)
                {
                    items.Add(Take());
                    continue;
                }

                int before = _pos;
                State start = Save();
                SyntaxList<AttributeListSyntax> attributes = Kind == SyntaxKind.OpenBracket ? ParseAttributeLists() : EmptyList<AttributeListSyntax>();
                SyntaxList<SyntaxToken> modifiers = ParseModifiers();
                if (!IsWord("get") && !IsWord("set"))
                {
                    SyntaxToken found = Current;
                    Restore(start);
                    Error(Codes.ExpectedFound, found.Span, "'get' or 'set'", SyntaxFacts.Describe(found.Kind));
                    SkipToEndOfStatement();
                    if (_pos == before)
                    {
                        Skip();
                    }

                    continue;
                }

                SyntaxToken keyword = Take();
                SyntaxNode? body = Kind is SyntaxKind.OpenBrace or SyntaxKind.FatArrow ? ParseFunctionBody() : null;
                items.Add(new AccessorSyntax(attributes, modifiers, keyword, body));
                if (Kind == SyntaxKind.Semicolon)
                {
                    items.Add(Take());
                }
            }

            return 0;
        });
        return new AccessorListSyntax(open, List(items), Expect(SyntaxKind.CloseBrace));
    }

    private TypeAliasSyntax ParseTypeAlias(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers)
    {
        SyntaxToken word = Take();
        SyntaxToken name = ExpectName();
        TypeParameterListSyntax? typeParameters = ParseTypeParameterList();
        SyntaxToken equals = Expect(SyntaxKind.Equals);
        return new TypeAliasSyntax(attributes, modifiers, word, name, typeParameters, equals, ParseType());
    }

    private TypeDeclarationSyntax ParseTypeDeclaration(SyntaxKind kind, SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers)
    {
        SyntaxToken keyword = Take();
        SyntaxToken name = ExpectName();
        TypeParameterListSyntax? typeParameters = ParseTypeParameterList();
        BaseListSyntax? bases = ParseBaseList();
        SyntaxList<WhereClauseSyntax> where = ParseWhereClauses();
        SyntaxToken open = Expect(SyntaxKind.OpenBrace);
        SyntaxList<SyntaxElement> members = Group(false, () => ParseItems(ItemContext.Members));
        return new TypeDeclarationSyntax(kind, attributes, modifiers, keyword, name, typeParameters, bases, where, open, members, Expect(SyntaxKind.CloseBrace));
    }

    private EnumDeclarationSyntax ParseEnum(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers)
    {
        SyntaxToken keyword = Take();
        SyntaxToken name = ExpectName();
        TypeParameterListSyntax? typeParameters = ParseTypeParameterList();
        BaseListSyntax? bases = ParseBaseList();
        SyntaxToken open = Expect(SyntaxKind.OpenBrace);
        SyntaxList<SyntaxElement> members = Group(false, () => ParseItems(ItemContext.EnumMembers));
        return new EnumDeclarationSyntax(attributes, modifiers, keyword, name, typeParameters, bases, open, members, Expect(SyntaxKind.CloseBrace));
    }

    private EnumCaseSyntax ParseEnumCase(SyntaxList<AttributeListSyntax> attributes)
    {
        SyntaxToken name = ExpectName();
        ParameterListSyntax? fields = Kind == SyntaxKind.OpenParen ? ParseParameterList() : null;
        EqualsValueSyntax? value = ParseEqualsValue();
        SyntaxToken? comma = TakeIf(SyntaxKind.Comma);
        return new EnumCaseSyntax(attributes, name, fields, value, comma);
    }

    private ExtensionDeclarationSyntax ParseExtension(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers)
    {
        SyntaxToken keyword = Take();
        TypeSyntax type = ParseType();
        SyntaxToken open = Expect(SyntaxKind.OpenBrace);
        SyntaxList<SyntaxElement> members = Group(false, () => ParseItems(ItemContext.Members));
        return new ExtensionDeclarationSyntax(attributes, modifiers, keyword, type, open, members, Expect(SyntaxKind.CloseBrace));
    }

    private EventDeclarationSyntax ParseEvent(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers)
    {
        SyntaxToken keyword = Take();
        SyntaxToken name = ExpectName();
        return new EventDeclarationSyntax(attributes, modifiers, keyword, name, ParseParameterList());
    }

    private AnswerDeclarationSyntax ParseAnswer(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers)
    {
        SyntaxToken on = Take();
        PathSyntax eventName = ParsePath();
        SyntaxToken open = Expect(SyntaxKind.OpenParen);
        SeparatedList<AnswerParameterSyntax> parameters = Group(true, () => ParseSeparated(() =>
        {
            SyntaxToken name = ExpectName();
            return new AnswerParameterSyntax(name, ParseTypeAnnotation(required: false));
        }, SyntaxKind.CloseParen));
        var list = new AnswerParameterListSyntax(open, parameters, Expect(SyntaxKind.CloseParen));
        SyntaxNode? body = ParseFunctionBody();
        if (body == null)
        {
            ErrorExpected("'{' or '=>'");
            body = new BlockSyntax(Missing(SyntaxKind.OpenBrace), EmptyList<SyntaxElement>(), Missing(SyntaxKind.CloseBrace));
        }

        return new AnswerDeclarationSyntax(attributes, modifiers, on, eventName, list, body);
    }

    private ConstructorDeclarationSyntax ParseConstructor(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers)
    {
        SyntaxToken keyword = Take();
        SyntaxToken? openBracket = null;
        SyntaxToken? bracketColon = null;
        SyntaxToken? closeBracket = null;
        if (Kind == SyntaxKind.OpenBracket)
        {
            openBracket = Take();
            bracketColon = TakeIf(SyntaxKind.Colon);
            closeBracket = Expect(SyntaxKind.CloseBracket);
        }

        ParameterListSyntax? parameters = Kind == SyntaxKind.OpenParen ? ParseParameterList() : null;
        SyntaxToken? colon = null;
        SeparatedList<ConstructorInitializerSyntax>? initializers = null;
        if (Kind == SyntaxKind.Colon)
        {
            colon = Take();
            var elements = new List<SyntaxElement> { ParseConstructorInitializer() };
            while (Kind == SyntaxKind.Comma)
            {
                elements.Add(Take());
                elements.Add(ParseConstructorInitializer());
            }

            initializers = new SeparatedList<ConstructorInitializerSyntax>([.. elements]);
        }

        SyntaxNode? body = ParseFunctionBody();
        return new ConstructorDeclarationSyntax(attributes, modifiers, keyword, openBracket, bracketColon, closeBracket, parameters, colon, initializers, body);
    }

    private ConstructorInitializerSyntax ParseConstructorInitializer()
    {
        if (Kind is SyntaxKind.SuperKeyword or SyntaxKind.ThisKeyword)
        {
            SyntaxToken target = Take();
            return new ConstructorInitializerSyntax(target, ParseArgumentList(), null, null);
        }

        SyntaxToken name = ExpectName();
        SyntaxToken equals = Expect(SyntaxKind.Equals);
        return new ConstructorInitializerSyntax(name, null, equals, ParseExpression());
    }

    private static bool IsOverloadableOperator(SyntaxKind kind) => kind is SyntaxKind.Plus or SyntaxKind.Minus or SyntaxKind.Star
        or SyntaxKind.Slash or SyntaxKind.Percent or SyntaxKind.Amp or SyntaxKind.Bar or SyntaxKind.Caret or SyntaxKind.Tilde
        or SyntaxKind.Bang or SyntaxKind.LessLess or SyntaxKind.Less or SyntaxKind.LessEquals or SyntaxKind.Greater
        or SyntaxKind.PlusPlus or SyntaxKind.MinusMinus or SyntaxKind.DotDot or SyntaxKind.DotDotEquals or SyntaxKind.EqualsEquals
        or SyntaxKind.BangEquals;

    private OperatorDeclarationSyntax ParseOperator(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers)
    {
        SyntaxToken keyword = Take();
        SyntaxToken? fixity = null;
        SyntaxToken? op = null;
        TypeSyntax? conversionType = null;
        ReturnClauseSyntax? returnType = null;
        if ((IsWord("prefix") || IsWord("postfix")) && IsOverloadableOperator(PeekKind(1)))
        {
            fixity = Take();
        }

        if (IsOverloadableOperator(Kind))
        {
            op = TakeOperatorToken();
        }
        else
        {
            conversionType = ParseType();
        }

        ParameterListSyntax parameters = ParseParameterList();
        if (op != null)
        {
            returnType = ParseReturnClause();
        }

        SyntaxNode? body = ParseFunctionBody();
        return new OperatorDeclarationSyntax(attributes, modifiers, keyword, fixity, op, conversionType, parameters, returnType, body);
    }

    /// <summary>An operator token, joining '&gt;' '&gt;' into '&gt;&gt;' and '&gt;' '=' into '&gt;='.</summary>
    private SyntaxToken TakeOperatorToken()
    {
        if (Kind == SyntaxKind.Greater && PeekKind(1) == SyntaxKind.Greater && Adjacent(1))
        {
            return TakeJoined(SyntaxKind.GreaterGreater, 2);
        }

        if (Kind == SyntaxKind.Greater && PeekKind(1) == SyntaxKind.Equals && Adjacent(1))
        {
            return TakeJoined(SyntaxKind.GreaterEquals, 2);
        }

        return Take();
    }
}

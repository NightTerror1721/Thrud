namespace Thrud.Compiler.Syntax;

// The nodes of the syntax tree. Each one passes its children to its base in the order of the text, so the
// tree can be walked and its text rebuilt without knowing the kind of each node. Optional children are null.

public abstract class ExpressionSyntax(SyntaxKind kind, params SyntaxElement?[] slots) : SyntaxNode(kind, slots);

public abstract class StatementSyntax(SyntaxKind kind, params SyntaxElement?[] slots) : SyntaxNode(kind, slots);

public abstract class TypeSyntax(SyntaxKind kind, params SyntaxElement?[] slots) : SyntaxNode(kind, slots);

public abstract class PatternSyntax(SyntaxKind kind, params SyntaxElement?[] slots) : SyntaxNode(kind, slots);

public abstract class BindingSyntax(SyntaxKind kind, params SyntaxElement?[] slots) : SyntaxNode(kind, slots);

/// <summary>A declaration. Declarations can also appear where statements do; the binder reports the ones that
/// are not allowed there.</summary>
public abstract class DeclarationSyntax(
    SyntaxKind kind, SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, params SyntaxElement?[] rest)
    : StatementSyntax(kind, [attributes, modifiers, .. rest])
{
    public SyntaxList<AttributeListSyntax> Attributes { get; } = attributes;

    public SyntaxList<SyntaxToken> Modifiers { get; } = modifiers;
}

// File level.

/// <summary>A whole file. Its items are imports, declarations, and statements the binder will reject.</summary>
public sealed class CompilationUnitSyntax(SyntaxList<SyntaxElement> items, SyntaxToken endOfFile)
    : SyntaxNode(SyntaxKind.CompilationUnit, items, endOfFile)
{
    /// <summary>Imports, declarations and stray ';' tokens, in order.</summary>
    public SyntaxList<SyntaxElement> Items { get; } = items;

    public SyntaxToken EndOfFile { get; } = endOfFile;

    /// <summary>Whether the file has a lambda: only then does the binder look for the variables they capture.</summary>
    internal bool HasLambdas { get; init; }
}

/// <summary>Names separated by dots: <c>shop.items</c>.</summary>
public sealed class PathSyntax(SeparatedList<SyntaxToken> names) : SyntaxNode(SyntaxKind.Path, names)
{
    public SeparatedList<SyntaxToken> Names { get; } = names;
}

/// <summary><c>module shop.items</c>, with the module attributes before it.</summary>
public sealed class ModuleDeclarationSyntax(SyntaxList<AttributeListSyntax> attributes, SyntaxToken moduleKeyword, PathSyntax path)
    : SyntaxNode(SyntaxKind.ModuleDeclaration, attributes, moduleKeyword, path)
{
    public SyntaxList<AttributeListSyntax> Attributes { get; } = attributes;

    public SyntaxToken ModuleKeyword { get; } = moduleKeyword;

    public PathSyntax Path { get; } = path;
}

/// <summary><c>[module: A]</c> in a file without a <c>module</c> line after it.</summary>
public sealed class ModuleAttributesSyntax(SyntaxList<AttributeListSyntax> attributes) : SyntaxNode(SyntaxKind.ModuleAttributes, attributes)
{
    public SyntaxList<AttributeListSyntax> Attributes { get; } = attributes;
}

/// <summary><c>[public] import a.b [as c | .{X, Y as Z}]</c>.</summary>
public sealed class ImportDeclarationSyntax(
    SyntaxToken? publicKeyword, SyntaxToken importKeyword, PathSyntax path, SyntaxToken? asKeyword, SyntaxToken? alias, ImportNameListSyntax? names)
    : SyntaxNode(SyntaxKind.ImportDeclaration, publicKeyword, importKeyword, path, asKeyword, alias, names)
{
    public SyntaxToken? PublicKeyword { get; } = publicKeyword;

    public SyntaxToken ImportKeyword { get; } = importKeyword;

    public PathSyntax Path { get; } = path;

    public SyntaxToken? AsKeyword { get; } = asKeyword;

    public SyntaxToken? Alias { get; } = alias;

    public ImportNameListSyntax? Names { get; } = names;
}

/// <summary><c>.{Sword, Rarity as R}</c>.</summary>
public sealed class ImportNameListSyntax(SyntaxToken dot, SyntaxToken open, SeparatedList<ImportNameSyntax> names, SyntaxToken close)
    : SyntaxNode(SyntaxKind.ImportNameList, dot, open, names, close)
{
    public SyntaxToken Dot { get; } = dot;

    public SyntaxToken OpenBrace { get; } = open;

    public SeparatedList<ImportNameSyntax> Names { get; } = names;

    public SyntaxToken CloseBrace { get; } = close;
}

public sealed class ImportNameSyntax(SyntaxToken name, SyntaxToken? asKeyword, SyntaxToken? alias)
    : SyntaxNode(SyntaxKind.ImportName, name, asKeyword, alias)
{
    public SyntaxToken Name { get; } = name;

    public SyntaxToken? AsKeyword { get; } = asKeyword;

    public SyntaxToken? Alias { get; } = alias;
}

/// <summary><c>[A, B(1)]</c> or <c>[module: A]</c>.</summary>
public sealed class AttributeListSyntax(SyntaxToken open, SyntaxToken? target, SyntaxToken? colon, SeparatedList<AttributeSyntax> attributes, SyntaxToken close)
    : SyntaxNode(SyntaxKind.AttributeList, open, target, colon, attributes, close)
{
    public SyntaxToken OpenBracket { get; } = open;

    /// <summary>The word <c>module</c>, for attributes of the module.</summary>
    public SyntaxToken? Target { get; } = target;

    public SyntaxToken? Colon { get; } = colon;

    public SeparatedList<AttributeSyntax> Attributes { get; } = attributes;

    public SyntaxToken CloseBracket { get; } = close;
}

public sealed class AttributeSyntax(PathSyntax name, ArgumentListSyntax? arguments)
    : SyntaxNode(SyntaxKind.Attribute, name, arguments)
{
    public PathSyntax Name { get; } = name;

    public ArgumentListSyntax? Arguments { get; } = arguments;
}

// Parts of declarations.

/// <summary><c>(a: int, b: string = "")</c>.</summary>
public sealed class ParameterListSyntax(SyntaxToken open, SeparatedList<ParameterSyntax> parameters, SyntaxToken close)
    : SyntaxNode(SyntaxKind.ParameterList, open, parameters, close)
{
    public SyntaxToken OpenParen { get; } = open;

    public SeparatedList<ParameterSyntax> Parameters { get; } = parameters;

    public SyntaxToken CloseParen { get; } = close;
}

/// <summary><c>[attributes] [const|ref|in|out|params] name: type [= default]</c>.</summary>
public sealed class ParameterSyntax(
    SyntaxList<AttributeListSyntax> attributes, SyntaxToken? modifier, SyntaxToken name, TypeAnnotationSyntax? type, EqualsValueSyntax? defaultValue)
    : SyntaxNode(SyntaxKind.Parameter, attributes, modifier, name, type, defaultValue)
{
    public SyntaxList<AttributeListSyntax> Attributes { get; } = attributes;

    public SyntaxToken? Modifier { get; } = modifier;

    public SyntaxToken Name { get; } = name;

    public TypeAnnotationSyntax? Type { get; } = type;

    public EqualsValueSyntax? Default { get; } = defaultValue;
}

/// <summary><c>: type</c>.</summary>
public sealed class TypeAnnotationSyntax(SyntaxToken colon, TypeSyntax type) : SyntaxNode(SyntaxKind.TypeAnnotation, colon, type)
{
    public SyntaxToken Colon { get; } = colon;

    public TypeSyntax Type { get; } = type;
}

/// <summary><c>= expression</c>.</summary>
public sealed class EqualsValueSyntax(SyntaxToken equals, ExpressionSyntax value) : SyntaxNode(SyntaxKind.EqualsValue, equals, value)
{
    public SyntaxToken EqualsToken { get; } = equals;

    public ExpressionSyntax Value { get; } = value;
}

/// <summary><c>&lt;in T, out U: Base, const N: int&gt;</c>.</summary>
public sealed class TypeParameterListSyntax(SyntaxToken open, SeparatedList<TypeParameterSyntax> parameters, SyntaxToken close)
    : SyntaxNode(SyntaxKind.TypeParameterList, open, parameters, close)
{
    public SyntaxToken Less { get; } = open;

    public SeparatedList<TypeParameterSyntax> Parameters { get; } = parameters;

    public SyntaxToken Greater { get; } = close;
}

/// <summary><c>[in|out|const] T [: constraint]</c>. For a constant parameter the annotation is its type.</summary>
public sealed class TypeParameterSyntax(SyntaxToken? modifier, SyntaxToken name, SyntaxToken? colon, ConstraintSyntax? constraint, TypeSyntax? constantType)
    : SyntaxNode(SyntaxKind.TypeParameter, modifier, name, colon, constraint, constantType)
{
    public SyntaxToken? Modifier { get; } = modifier;

    public SyntaxToken Name { get; } = name;

    public SyntaxToken? Colon { get; } = colon;

    public ConstraintSyntax? Constraint { get; } = constraint;

    /// <summary>The type of a <c>const N: int</c> parameter.</summary>
    public TypeSyntax? ConstantType { get; } = constantType;
}

/// <summary><c>[const [fn]] Type</c>, or one of <c>class</c>, <c>struct</c>, <c>enum</c>, <c>constructor()</c>.</summary>
public sealed class ConstraintSyntax(SyntaxToken? constKeyword, SyntaxToken? fnKeyword, TypeSyntax? type, SyntaxToken? keyword, SyntaxToken? open, SyntaxToken? close)
    : SyntaxNode(SyntaxKind.Constraint, constKeyword, fnKeyword, type, keyword, open, close)
{
    public SyntaxToken? ConstKeyword { get; } = constKeyword;

    public SyntaxToken? FnKeyword { get; } = fnKeyword;

    public TypeSyntax? Type { get; } = type;

    /// <summary><c>class</c>, <c>struct</c>, <c>enum</c> or <c>constructor</c>.</summary>
    public SyntaxToken? Keyword { get; } = keyword;

    public SyntaxToken? OpenParen { get; } = open;

    public SyntaxToken? CloseParen { get; } = close;
}

/// <summary><c>where T: A, B</c>, or <c>where expression</c> for a condition on constants.</summary>
public sealed class WhereClauseSyntax(SyntaxToken whereKeyword, SyntaxToken? name, SyntaxToken? colon, SeparatedList<ConstraintSyntax>? constraints, ExpressionSyntax? condition)
    : SyntaxNode(SyntaxKind.WhereClause, whereKeyword, name, colon, constraints, condition)
{
    public SyntaxToken WhereKeyword { get; } = whereKeyword;

    public SyntaxToken? Name { get; } = name;

    public SyntaxToken? Colon { get; } = colon;

    public SeparatedList<ConstraintSyntax>? Constraints { get; } = constraints;

    public ExpressionSyntax? Condition { get; } = condition;
}

/// <summary><c>: Base, Interface</c>.</summary>
public sealed class BaseListSyntax(SyntaxToken colon, SeparatedList<TypeSyntax> types) : SyntaxNode(SyntaxKind.BaseList, colon, types)
{
    public SyntaxToken Colon { get; } = colon;

    public SeparatedList<TypeSyntax> Types { get; } = types;
}

public sealed class YieldsClauseSyntax(SyntaxToken yieldsKeyword, TypeSyntax type) : SyntaxNode(SyntaxKind.YieldsClause, yieldsKeyword, type)
{
    public SyntaxToken YieldsKeyword { get; } = yieldsKeyword;

    public TypeSyntax Type { get; } = type;
}

/// <summary><c>-&gt; type</c>.</summary>
public sealed class ReturnClauseSyntax(SyntaxToken arrow, TypeSyntax type) : SyntaxNode(SyntaxKind.ReturnClause, arrow, type)
{
    public SyntaxToken Arrow { get; } = arrow;

    public TypeSyntax Type { get; } = type;
}

/// <summary><c>=&gt; expression</c> as the body of a function, property or accessor.</summary>
public sealed class ArrowBodySyntax(SyntaxToken arrow, ExpressionSyntax expression) : SyntaxNode(SyntaxKind.ArrowBody, arrow, expression)
{
    public SyntaxToken Arrow { get; } = arrow;

    public ExpressionSyntax Expression { get; } = expression;
}

// Declarations.

/// <summary><c>fn name&lt;T&gt;(params) [yields T] [-&gt; R] [where …] [body]</c>. The name is <c>this</c> for a caller.</summary>
public sealed class FunctionDeclarationSyntax(
    SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken fnKeyword, SyntaxToken name,
    TypeParameterListSyntax? typeParameters, ParameterListSyntax parameters, YieldsClauseSyntax? yields, ReturnClauseSyntax? returnType,
    SyntaxList<WhereClauseSyntax> whereClauses, SyntaxNode? body)
    : DeclarationSyntax(SyntaxKind.FunctionDeclaration, attributes, modifiers, fnKeyword, name, typeParameters, parameters, yields, returnType, whereClauses, body)
{
    public SyntaxToken FnKeyword { get; } = fnKeyword;

    public SyntaxToken Name { get; } = name;

    public TypeParameterListSyntax? TypeParameters { get; } = typeParameters;

    public ParameterListSyntax Parameters { get; } = parameters;

    public YieldsClauseSyntax? Yields { get; } = yields;

    public ReturnClauseSyntax? ReturnType { get; } = returnType;

    public SyntaxList<WhereClauseSyntax> WhereClauses { get; } = whereClauses;

    /// <summary>A <see cref="BlockSyntax"/>, an <see cref="ArrowBodySyntax"/>, or null.</summary>
    public SyntaxNode? Body { get; } = body;
}

/// <summary><c>let|var binding [: type] [= value [else body]]</c>, as a global, a field or a local.</summary>
public sealed class VariableDeclarationSyntax(
    SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken keyword, BindingSyntax binding,
    TypeAnnotationSyntax? type, EqualsValueSyntax? initializer, SyntaxToken? elseKeyword, StatementSyntax? elseBody)
    : DeclarationSyntax(SyntaxKind.VariableDeclaration, attributes, modifiers, keyword, binding, type, initializer, elseKeyword, elseBody)
{
    /// <summary><c>let</c> or <c>var</c>.</summary>
    public SyntaxToken Keyword { get; } = keyword;

    public BindingSyntax Binding { get; } = binding;

    public TypeAnnotationSyntax? Type { get; } = type;

    public EqualsValueSyntax? Initializer { get; } = initializer;

    public SyntaxToken? ElseKeyword { get; } = elseKeyword;

    /// <summary>The body of <c>let … else</c>: a block, or an arrow statement.</summary>
    public StatementSyntax? ElseBody { get; } = elseBody;
}

/// <summary><c>const binding [: type] [= value]</c>. The const keyword is the declaration's own keyword, not a modifier.</summary>
public sealed class ConstantDeclarationSyntax(
    SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken constKeyword, BindingSyntax binding,
    TypeAnnotationSyntax? type, EqualsValueSyntax? value)
    : DeclarationSyntax(SyntaxKind.ConstantDeclaration, attributes, modifiers, constKeyword, binding, type, value)
{
    public SyntaxToken ConstKeyword { get; } = constKeyword;

    public BindingSyntax Binding { get; } = binding;

    public TypeAnnotationSyntax? Type { get; } = type;

    public EqualsValueSyntax? Value { get; } = value;
}

/// <summary><c>const assert(condition, message)</c>.</summary>
public sealed class ConstAssertSyntax(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken constKeyword, SyntaxToken assertWord, ArgumentListSyntax arguments)
    : DeclarationSyntax(SyntaxKind.ConstAssert, attributes, modifiers, constKeyword, assertWord, arguments)
{
    public SyntaxToken ConstKeyword { get; } = constKeyword;

    public SyntaxToken AssertWord { get; } = assertWord;

    public ArgumentListSyntax Arguments { get; } = arguments;
}

/// <summary><c>prop name: T { get set } [= value]</c>, <c>prop name: T =&gt; expression</c>, or an indexer <c>prop this[i: int]: T { … }</c>.</summary>
public sealed class PropertyDeclarationSyntax(
    SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken propKeyword, SyntaxToken name,
    SyntaxToken? openBracket, SeparatedList<ParameterSyntax>? parameters, SyntaxToken? closeBracket, TypeAnnotationSyntax type,
    AccessorListSyntax? accessors, EqualsValueSyntax? initializer, ArrowBodySyntax? arrowBody)
    : DeclarationSyntax(SyntaxKind.PropertyDeclaration, attributes, modifiers, propKeyword, name, openBracket, parameters, closeBracket, type, accessors, initializer, arrowBody)
{
    public SyntaxToken PropKeyword { get; } = propKeyword;

    /// <summary>The name, or <c>this</c> for an indexer.</summary>
    public SyntaxToken Name { get; } = name;

    public SyntaxToken? OpenBracket { get; } = openBracket;

    public SeparatedList<ParameterSyntax>? Parameters { get; } = parameters;

    public SyntaxToken? CloseBracket { get; } = closeBracket;

    public TypeAnnotationSyntax Type { get; } = type;

    public AccessorListSyntax? Accessors { get; } = accessors;

    public EqualsValueSyntax? Initializer { get; } = initializer;

    public ArrowBodySyntax? ArrowBody { get; } = arrowBody;
}

public sealed class AccessorListSyntax(SyntaxToken open, SyntaxList<SyntaxElement> accessors, SyntaxToken close)
    : SyntaxNode(SyntaxKind.AccessorList, open, accessors, close)
{
    public SyntaxToken OpenBrace { get; } = open;

    /// <summary>Accessors, and the ';' tokens between them.</summary>
    public SyntaxList<SyntaxElement> Elements { get; } = accessors;

    public IEnumerable<AccessorSyntax> Accessors => Elements.Items.OfType<AccessorSyntax>();

    public SyntaxToken CloseBrace { get; } = close;
}

/// <summary><c>[modifiers] get|set [body]</c>.</summary>
public sealed class AccessorSyntax(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken keyword, SyntaxNode? body)
    : SyntaxNode(SyntaxKind.Accessor, attributes, modifiers, keyword, body)
{
    public SyntaxList<AttributeListSyntax> Attributes { get; } = attributes;

    public SyntaxList<SyntaxToken> Modifiers { get; } = modifiers;

    /// <summary><c>get</c> or <c>set</c>.</summary>
    public SyntaxToken Keyword { get; } = keyword;

    /// <summary>A block, an arrow body, or null.</summary>
    public SyntaxNode? Body { get; } = body;
}

/// <summary><c>type Name&lt;T&gt; = Type</c>.</summary>
public sealed class TypeAliasSyntax(
    SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken typeWord, SyntaxToken name,
    TypeParameterListSyntax? typeParameters, SyntaxToken equals, TypeSyntax type)
    : DeclarationSyntax(SyntaxKind.TypeAlias, attributes, modifiers, typeWord, name, typeParameters, equals, type)
{
    public SyntaxToken TypeWord { get; } = typeWord;

    public SyntaxToken Name { get; } = name;

    public TypeParameterListSyntax? TypeParameters { get; } = typeParameters;

    public SyntaxToken EqualsToken { get; } = equals;

    public TypeSyntax Type { get; } = type;
}

/// <summary>A struct, class or interface: its kind says which.</summary>
public sealed class TypeDeclarationSyntax(
    SyntaxKind kind, SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken keyword, SyntaxToken name,
    TypeParameterListSyntax? typeParameters, BaseListSyntax? bases, SyntaxList<WhereClauseSyntax> whereClauses,
    SyntaxToken open, SyntaxList<SyntaxElement> members, SyntaxToken close)
    : DeclarationSyntax(kind, attributes, modifiers, keyword, name, typeParameters, bases, whereClauses, open, members, close)
{
    public SyntaxToken Keyword { get; } = keyword;

    public SyntaxToken Name { get; } = name;

    public TypeParameterListSyntax? TypeParameters { get; } = typeParameters;

    public BaseListSyntax? Bases { get; } = bases;

    public SyntaxList<WhereClauseSyntax> WhereClauses { get; } = whereClauses;

    public SyntaxToken OpenBrace { get; } = open;

    /// <summary>Members, and stray ';' tokens.</summary>
    public SyntaxList<SyntaxElement> Members { get; } = members;

    public SyntaxToken CloseBrace { get; } = close;
}

/// <summary><c>enum Name: Base { cases members }</c>.</summary>
public sealed class EnumDeclarationSyntax(
    SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken keyword, SyntaxToken name,
    TypeParameterListSyntax? typeParameters, BaseListSyntax? bases, SyntaxToken open, SyntaxList<SyntaxElement> members, SyntaxToken close)
    : DeclarationSyntax(SyntaxKind.EnumDeclaration, attributes, modifiers, keyword, name, typeParameters, bases, open, members, close)
{
    public SyntaxToken EnumKeyword { get; } = keyword;

    public SyntaxToken Name { get; } = name;

    public TypeParameterListSyntax? TypeParameters { get; } = typeParameters;

    public BaseListSyntax? Bases { get; } = bases;

    public SyntaxToken OpenBrace { get; } = open;

    /// <summary>Cases first, then members, and stray ';' tokens.</summary>
    public SyntaxList<SyntaxElement> Members { get; } = members;

    public IEnumerable<EnumCaseSyntax> Cases => Members.Items.OfType<EnumCaseSyntax>();

    public SyntaxToken CloseBrace { get; } = close;
}

/// <summary><c>[attributes] Name [(fields)] [= value] [,]</c>.</summary>
public sealed class EnumCaseSyntax(SyntaxList<AttributeListSyntax> attributes, SyntaxToken name, ParameterListSyntax? fields, EqualsValueSyntax? value, SyntaxToken? comma)
    : SyntaxNode(SyntaxKind.EnumCase, attributes, name, fields, value, comma)
{
    public SyntaxList<AttributeListSyntax> Attributes { get; } = attributes;

    public SyntaxToken Name { get; } = name;

    public ParameterListSyntax? Fields { get; } = fields;

    public EqualsValueSyntax? Value { get; } = value;

    public SyntaxToken? Comma { get; } = comma;
}

/// <summary><c>extend Type { members }</c>.</summary>
public sealed class ExtensionDeclarationSyntax(
    SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken keyword, TypeSyntax type,
    SyntaxToken open, SyntaxList<SyntaxElement> members, SyntaxToken close)
    : DeclarationSyntax(SyntaxKind.ExtensionDeclaration, attributes, modifiers, keyword, type, open, members, close)
{
    public SyntaxToken ExtendKeyword { get; } = keyword;

    public TypeSyntax Type { get; } = type;

    public SyntaxToken OpenBrace { get; } = open;

    public SyntaxList<SyntaxElement> Members { get; } = members;

    public SyntaxToken CloseBrace { get; } = close;
}

/// <summary><c>event name(parameters)</c>.</summary>
public sealed class EventDeclarationSyntax(SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken keyword, SyntaxToken name, ParameterListSyntax parameters)
    : DeclarationSyntax(SyntaxKind.EventDeclaration, attributes, modifiers, keyword, name, parameters)
{
    public SyntaxToken EventKeyword { get; } = keyword;

    public SyntaxToken Name { get; } = name;

    public ParameterListSyntax Parameters { get; } = parameters;
}

/// <summary><c>[co] on path(who, amount: int) body</c>: answers an event of the host.</summary>
public sealed class AnswerDeclarationSyntax(
    SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken onWord, PathSyntax eventName,
    AnswerParameterListSyntax parameters, SyntaxNode body)
    : DeclarationSyntax(SyntaxKind.AnswerDeclaration, attributes, modifiers, onWord, eventName, parameters, body)
{
    public SyntaxToken OnWord { get; } = onWord;

    public PathSyntax EventName { get; } = eventName;

    public AnswerParameterListSyntax Parameters { get; } = parameters;

    /// <summary>A block or an arrow body.</summary>
    public SyntaxNode Body { get; } = body;
}

public sealed class AnswerParameterListSyntax(SyntaxToken open, SeparatedList<AnswerParameterSyntax> parameters, SyntaxToken close)
    : SyntaxNode(SyntaxKind.AnswerParameterList, open, parameters, close)
{
    public SyntaxToken OpenParen { get; } = open;

    public SeparatedList<AnswerParameterSyntax> Parameters { get; } = parameters;

    public SyntaxToken CloseParen { get; } = close;
}

public sealed class AnswerParameterSyntax(SyntaxToken name, TypeAnnotationSyntax? type) : SyntaxNode(SyntaxKind.AnswerParameter, name, type)
{
    public SyntaxToken Name { get; } = name;

    public TypeAnnotationSyntax? Type { get; } = type;
}

/// <summary><c>constructor[[:]] (parameters) [: initializers] body</c>.</summary>
public sealed class ConstructorDeclarationSyntax(
    SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken keyword, SyntaxToken? openBracket,
    SyntaxToken? bracketColon, SyntaxToken? closeBracket, ParameterListSyntax? parameters, SyntaxToken? colon,
    SeparatedList<ConstructorInitializerSyntax>? initializers, SyntaxNode? body)
    : DeclarationSyntax(SyntaxKind.ConstructorDeclaration, attributes, modifiers, keyword, openBracket, bracketColon, closeBracket, parameters, colon, initializers, body)
{
    public SyntaxToken ConstructorWord { get; } = keyword;

    /// <summary>The <c>[</c> of a constructor from a collection literal, <c>constructor[]</c> or <c>constructor[:]</c>.</summary>
    public SyntaxToken? OpenBracket { get; } = openBracket;

    public SyntaxToken? BracketColon { get; } = bracketColon;

    public SyntaxToken? CloseBracket { get; } = closeBracket;

    public ParameterListSyntax? Parameters { get; } = parameters;

    public SyntaxToken? Colon { get; } = colon;

    public SeparatedList<ConstructorInitializerSyntax>? Initializers { get; } = initializers;

    /// <summary>A block, an arrow body, or null when it ends with ';'.</summary>
    public SyntaxNode? Body { get; } = body;
}

/// <summary><c>super(args)</c>, <c>this(args)</c> or <c>field = value</c> in a constructor's header.</summary>
public sealed class ConstructorInitializerSyntax(SyntaxToken target, ArgumentListSyntax? arguments, SyntaxToken? equals, ExpressionSyntax? value)
    : SyntaxNode(SyntaxKind.ConstructorInitializer, target, arguments, equals, value)
{
    /// <summary><c>super</c>, <c>this</c> or a field name.</summary>
    public SyntaxToken Target { get; } = target;

    public ArgumentListSyntax? Arguments { get; } = arguments;

    public SyntaxToken? EqualsToken { get; } = equals;

    public ExpressionSyntax? Value { get; } = value;
}

/// <summary>
/// <c>operator [prefix|postfix] op (params) -&gt; T body</c>, or a conversion <c>[implicit] operator T(params) body</c>.
/// </summary>
public sealed class OperatorDeclarationSyntax(
    SyntaxList<AttributeListSyntax> attributes, SyntaxList<SyntaxToken> modifiers, SyntaxToken keyword, SyntaxToken? fixity,
    SyntaxToken? operatorToken, TypeSyntax? conversionType, ParameterListSyntax parameters, ReturnClauseSyntax? returnType, SyntaxNode? body)
    : DeclarationSyntax(SyntaxKind.OperatorDeclaration, attributes, modifiers, keyword, fixity, operatorToken, conversionType, parameters, returnType, body)
{
    public SyntaxToken OperatorKeyword { get; } = keyword;

    /// <summary><c>prefix</c> or <c>postfix</c>.</summary>
    public SyntaxToken? Fixity { get; } = fixity;

    public SyntaxToken? OperatorToken { get; } = operatorToken;

    /// <summary>A conversion that needs no <c>T(x)</c>.</summary>
    public bool IsImplicit => OperatorToken is null && Modifiers.Items.Any(m => m.Kind == SyntaxKind.Identifier && m.ValueText == "implicit");

    /// <summary>The target type of a conversion.</summary>
    public TypeSyntax? ConversionType { get; } = conversionType;

    public ParameterListSyntax Parameters { get; } = parameters;

    public ReturnClauseSyntax? ReturnType { get; } = returnType;

    public SyntaxNode? Body { get; } = body;
}

/// <summary><c>{ declarations }</c> inside conditional compilation.</summary>
public sealed class DeclarationBlockSyntax(SyntaxToken open, SyntaxList<SyntaxElement> items, SyntaxToken close)
    : SyntaxNode(SyntaxKind.DeclarationBlock, open, items, close)
{
    public SyntaxToken OpenBrace { get; } = open;

    public SyntaxList<SyntaxElement> Items { get; } = items;

    public SyntaxToken CloseBrace { get; } = close;
}

/// <summary><c>const if condition { declarations } [else …]</c> outside functions; the body can also be <c>=&gt; declaration</c>.</summary>
public sealed class ConditionalDeclarationSyntax(SyntaxToken constKeyword, SyntaxToken ifKeyword, ExpressionSyntax condition, SyntaxToken? arrow, SyntaxNode body, ConditionalElseSyntax? elseClause)
    : DeclarationSyntax(SyntaxKind.ConditionalDeclaration, Empty.Attributes, Empty.Modifiers, constKeyword, ifKeyword, condition, arrow, body, elseClause)
{
    public SyntaxToken ConstKeyword { get; } = constKeyword;

    public SyntaxToken IfKeyword { get; } = ifKeyword;

    public ExpressionSyntax Condition { get; } = condition;

    public SyntaxToken? Arrow { get; } = arrow;

    /// <summary>A <see cref="DeclarationBlockSyntax"/>, or one declaration after =&gt;.</summary>
    public SyntaxNode Body { get; } = body;

    public ConditionalElseSyntax? Else { get; } = elseClause;
}

public sealed class ConditionalElseSyntax(SyntaxToken elseKeyword, SyntaxNode body) : SyntaxNode(SyntaxKind.ConditionalElse, elseKeyword, body)
{
    public SyntaxToken ElseKeyword { get; } = elseKeyword;

    /// <summary>Another <see cref="ConditionalDeclarationSyntax"/>, or a <see cref="DeclarationBlockSyntax"/>.</summary>
    public SyntaxNode Body { get; } = body;
}

/// <summary><c>const match expression { case pattern =&gt; declarations }</c> outside functions.</summary>
public sealed class ConditionalMatchDeclarationSyntax(SyntaxToken constKeyword, SyntaxToken matchKeyword, ExpressionSyntax subject, SyntaxToken open, SyntaxList<SyntaxElement> cases, SyntaxToken close)
    : DeclarationSyntax(SyntaxKind.ConditionalMatchDeclaration, Empty.Attributes, Empty.Modifiers, constKeyword, matchKeyword, subject, open, cases, close)
{
    public SyntaxToken ConstKeyword { get; } = constKeyword;

    public SyntaxToken MatchKeyword { get; } = matchKeyword;

    public ExpressionSyntax Subject { get; } = subject;

    public SyntaxToken OpenBrace { get; } = open;

    public SyntaxList<SyntaxElement> Cases { get; } = cases;

    public SyntaxToken CloseBrace { get; } = close;
}

public sealed class ConditionalMatchCaseSyntax(SyntaxToken caseKeyword, PatternSyntax pattern, SyntaxToken arrow, SyntaxNode body)
    : SyntaxNode(SyntaxKind.ConditionalMatchCase, caseKeyword, pattern, arrow, body)
{
    public SyntaxToken CaseKeyword { get; } = caseKeyword;

    public PatternSyntax Pattern { get; } = pattern;

    public SyntaxToken Arrow { get; } = arrow;

    /// <summary>One declaration, or a <see cref="DeclarationBlockSyntax"/>.</summary>
    public SyntaxNode Body { get; } = body;
}

internal static class Empty
{
    public static SyntaxList<AttributeListSyntax> Attributes => new([]);

    public static SyntaxList<SyntaxToken> Modifiers => new([]);
}

// Types.

/// <summary><c>a.b.Name&lt;Args&gt;</c>.</summary>
public sealed class NamedTypeSyntax(PathSyntax path, TypeArgumentListSyntax? typeArguments) : TypeSyntax(SyntaxKind.NamedType, path, typeArguments)
{
    public PathSyntax Path { get; } = path;

    public TypeArgumentListSyntax? TypeArguments { get; } = typeArguments;
}

/// <summary><c>&lt;T, 3&gt;</c>: each argument is a <see cref="TypeSyntax"/> or, for a constant, an <see cref="ExpressionSyntax"/>.</summary>
public sealed class TypeArgumentListSyntax(SyntaxToken open, SeparatedList<SyntaxNode> arguments, SyntaxToken close)
    : SyntaxNode(SyntaxKind.TypeArgumentList, open, arguments, close)
{
    public SyntaxToken Less { get; } = open;

    public SeparatedList<SyntaxNode> Arguments { get; } = arguments;

    public SyntaxToken Greater { get; } = close;
}

/// <summary><c>(int, name: string)</c>.</summary>
public sealed class TupleTypeSyntax(SyntaxToken open, SeparatedList<TupleTypeElementSyntax> elements, SyntaxToken close)
    : TypeSyntax(SyntaxKind.TupleType, open, elements, close)
{
    public SyntaxToken OpenParen { get; } = open;

    public SeparatedList<TupleTypeElementSyntax> Elements { get; } = elements;

    public SyntaxToken CloseParen { get; } = close;
}

public sealed class TupleTypeElementSyntax(SyntaxToken? name, SyntaxToken? colon, TypeSyntax type)
    : SyntaxNode(SyntaxKind.TupleTypeElement, name, colon, type)
{
    public SyntaxToken? Name { get; } = name;

    public SyntaxToken? Colon { get; } = colon;

    public TypeSyntax Type { get; } = type;
}

/// <summary>
/// <c>[co] fn(int, string) [-&gt; bool]</c>. A parameter may have a name, <c>fn(amount: int)</c>, and be
/// passed by reference, <c>fn(ref int, out bool)</c>: <c>ref</c>, <c>in</c> or <c>out</c> before its type.
/// </summary>
public sealed class FunctionTypeSyntax(SyntaxToken? coKeyword, SyntaxToken fnKeyword, SyntaxToken open, SeparatedList<TupleTypeElementSyntax> parameters, SyntaxToken close, ReturnClauseSyntax? returnType)
    : TypeSyntax(SyntaxKind.FunctionType, coKeyword, fnKeyword, open, parameters, close, returnType)
{
    public SyntaxToken? CoKeyword { get; } = coKeyword;

    public SyntaxToken FnKeyword { get; } = fnKeyword;

    public SyntaxToken OpenParen { get; } = open;

    public SeparatedList<TupleTypeElementSyntax> Parameters { get; } = parameters;

    public SyntaxToken CloseParen { get; } = close;

    public ReturnClauseSyntax? ReturnType { get; } = returnType;
}

/// <summary><c>event(who: Creature)</c>.</summary>
public sealed class EventTypeSyntax(SyntaxToken eventKeyword, SyntaxToken open, SeparatedList<TupleTypeElementSyntax> parameters, SyntaxToken close)
    : TypeSyntax(SyntaxKind.EventType, eventKeyword, open, parameters, close)
{
    public SyntaxToken EventKeyword { get; } = eventKeyword;

    public SyntaxToken OpenParen { get; } = open;

    public SeparatedList<TupleTypeElementSyntax> Parameters { get; } = parameters;

    public SyntaxToken CloseParen { get; } = close;
}

public sealed class ParenthesizedTypeSyntax(SyntaxToken open, TypeSyntax type, SyntaxToken close)
    : TypeSyntax(SyntaxKind.ParenthesizedType, open, type, close)
{
    public SyntaxToken OpenParen { get; } = open;

    public TypeSyntax Type { get; } = type;

    public SyntaxToken CloseParen { get; } = close;
}

/// <summary><c>T?</c>.</summary>
public sealed class NullableTypeSyntax(TypeSyntax type, SyntaxToken question) : TypeSyntax(SyntaxKind.NullableType, type, question)
{
    public TypeSyntax Type { get; } = type;

    public SyntaxToken Question { get; } = question;
}

/// <summary><c>T[]</c>, or a fixed array <c>T[4]</c>.</summary>
public sealed class ArrayTypeSyntax(TypeSyntax elementType, SyntaxToken open, ExpressionSyntax? length, SyntaxToken close)
    : TypeSyntax(SyntaxKind.ArrayType, elementType, open, length, close)
{
    public TypeSyntax ElementType { get; } = elementType;

    public SyntaxToken OpenBracket { get; } = open;

    public ExpressionSyntax? Length { get; } = length;

    public SyntaxToken CloseBracket { get; } = close;
}

/// <summary><c>readonly T</c> or <c>const T</c>.</summary>
public sealed class ModifiedTypeSyntax(SyntaxToken modifier, TypeSyntax type) : TypeSyntax(SyntaxKind.ModifiedType, modifier, type)
{
    public SyntaxToken Modifier { get; } = modifier;

    public TypeSyntax Type { get; } = type;
}

// Statements.

/// <summary><c>{ statements }</c>.</summary>
public sealed class BlockSyntax(SyntaxToken open, SyntaxList<SyntaxElement> items, SyntaxToken close) : StatementSyntax(SyntaxKind.Block, open, items, close)
{
    public SyntaxToken OpenBrace { get; } = open;

    /// <summary>Statements and stray ';' tokens.</summary>
    public SyntaxList<SyntaxElement> Items { get; } = items;

    public IEnumerable<StatementSyntax> Statements => Items.Items.OfType<StatementSyntax>();

    public SyntaxToken CloseBrace { get; } = close;
}

public sealed class ExpressionStatementSyntax(ExpressionSyntax expression) : StatementSyntax(SyntaxKind.ExpressionStatement, expression)
{
    public ExpressionSyntax Expression { get; } = expression;
}

/// <summary><c>=&gt; statement</c>, the short body of an <c>if</c>, loop, <c>catch</c> or <c>defer</c>.</summary>
public sealed class ArrowStatementSyntax(SyntaxToken arrow, StatementSyntax statement) : StatementSyntax(SyntaxKind.ArrowStatement, arrow, statement)
{
    public SyntaxToken Arrow { get; } = arrow;

    public StatementSyntax Statement { get; } = statement;
}

/// <summary><c>let binding = value</c>, as a part of a condition.</summary>
public sealed class LetConditionSyntax(SyntaxToken letKeyword, BindingSyntax binding, SyntaxToken equals, ExpressionSyntax value)
    : ExpressionSyntax(SyntaxKind.LetCondition, letKeyword, binding, equals, value)
{
    public SyntaxToken LetKeyword { get; } = letKeyword;

    public BindingSyntax Binding { get; } = binding;

    public SyntaxToken EqualsToken { get; } = equals;

    public ExpressionSyntax Value { get; } = value;
}

/// <summary><c>[const] if condition body [else …]</c>. The condition's parts are expressions and <see cref="LetConditionSyntax"/>, joined by &amp;&amp;.</summary>
public sealed class IfStatementSyntax(SyntaxToken? constKeyword, SyntaxToken ifKeyword, SeparatedList<ExpressionSyntax> condition, StatementSyntax body, ElseClauseSyntax? elseClause)
    : StatementSyntax(SyntaxKind.IfStatement, constKeyword, ifKeyword, condition, body, elseClause)
{
    public SyntaxToken? ConstKeyword { get; } = constKeyword;

    public SyntaxToken IfKeyword { get; } = ifKeyword;

    public SeparatedList<ExpressionSyntax> Condition { get; } = condition;

    /// <summary>A block or an arrow statement.</summary>
    public StatementSyntax Body { get; } = body;

    public ElseClauseSyntax? Else { get; } = elseClause;
}

public sealed class ElseClauseSyntax(SyntaxToken elseKeyword, SyntaxNode body) : SyntaxNode(SyntaxKind.ElseClause, elseKeyword, body)
{
    public SyntaxToken ElseKeyword { get; } = elseKeyword;

    /// <summary>Another <c>if</c>, a block or an arrow body.</summary>
    public SyntaxNode Body { get; } = body;
}

/// <summary><c>name:</c> before a loop.</summary>
public sealed class LabelSyntax(SyntaxToken name, SyntaxToken colon) : SyntaxNode(SyntaxKind.Label, name, colon)
{
    public SyntaxToken Name { get; } = name;

    public SyntaxToken Colon { get; } = colon;
}

public sealed class WhileStatementSyntax(LabelSyntax? label, SyntaxToken whileKeyword, SeparatedList<ExpressionSyntax> condition, StatementSyntax body)
    : StatementSyntax(SyntaxKind.WhileStatement, label, whileKeyword, condition, body)
{
    public LabelSyntax? Label { get; } = label;

    public SyntaxToken WhileKeyword { get; } = whileKeyword;

    public SeparatedList<ExpressionSyntax> Condition { get; } = condition;

    public StatementSyntax Body { get; } = body;
}

public sealed class DoWhileStatementSyntax(LabelSyntax? label, SyntaxToken doKeyword, BlockSyntax body, SyntaxToken whileKeyword, ExpressionSyntax condition)
    : StatementSyntax(SyntaxKind.DoWhileStatement, label, doKeyword, body, whileKeyword, condition)
{
    public LabelSyntax? Label { get; } = label;

    public SyntaxToken DoKeyword { get; } = doKeyword;

    public BlockSyntax Body { get; } = body;

    public SyntaxToken WhileKeyword { get; } = whileKeyword;

    public ExpressionSyntax Condition { get; } = condition;
}

/// <summary><c>[label:] [const] for [ref] binding in expression body</c>.</summary>
public sealed class ForStatementSyntax(
    LabelSyntax? label, SyntaxToken? constKeyword, SyntaxToken forKeyword, SyntaxToken? refKeyword, BindingSyntax binding,
    SyntaxToken inKeyword, ExpressionSyntax collection, StatementSyntax body)
    : StatementSyntax(SyntaxKind.ForStatement, label, constKeyword, forKeyword, refKeyword, binding, inKeyword, collection, body)
{
    public LabelSyntax? Label { get; } = label;

    public SyntaxToken? ConstKeyword { get; } = constKeyword;

    public SyntaxToken ForKeyword { get; } = forKeyword;

    public SyntaxToken? RefKeyword { get; } = refKeyword;

    public BindingSyntax Binding { get; } = binding;

    public SyntaxToken InKeyword { get; } = inKeyword;

    public ExpressionSyntax Collection { get; } = collection;

    public StatementSyntax Body { get; } = body;
}

/// <summary><c>[const] match subject { cases }</c> as a statement.</summary>
public sealed class MatchStatementSyntax(SyntaxToken? constKeyword, SyntaxToken matchKeyword, ExpressionSyntax subject, SyntaxToken open, SyntaxList<SyntaxElement> cases, SyntaxToken close)
    : StatementSyntax(SyntaxKind.MatchStatement, constKeyword, matchKeyword, subject, open, cases, close)
{
    public SyntaxToken? ConstKeyword { get; } = constKeyword;

    public SyntaxToken MatchKeyword { get; } = matchKeyword;

    public ExpressionSyntax Subject { get; } = subject;

    public SyntaxToken OpenBrace { get; } = open;

    /// <summary>Cases and stray ';' tokens.</summary>
    public SyntaxList<SyntaxElement> Cases { get; } = cases;

    public SyntaxToken CloseBrace { get; } = close;
}

/// <summary><c>case pattern [if guard] =&gt; body</c>. In a statement the body is a statement; in an expression it is an expression or a block.</summary>
public sealed class MatchCaseSyntax(SyntaxToken caseKeyword, PatternSyntax pattern, SyntaxToken? ifKeyword, ExpressionSyntax? guard, SyntaxToken arrow, SyntaxNode body)
    : SyntaxNode(SyntaxKind.MatchCase, caseKeyword, pattern, ifKeyword, guard, arrow, body)
{
    public SyntaxToken CaseKeyword { get; } = caseKeyword;

    public PatternSyntax Pattern { get; } = pattern;

    public SyntaxToken? IfKeyword { get; } = ifKeyword;

    public ExpressionSyntax? Guard { get; } = guard;

    public SyntaxToken Arrow { get; } = arrow;

    public SyntaxNode Body { get; } = body;
}

public sealed class TryStatementSyntax(SyntaxToken tryKeyword, StatementSyntax body, SyntaxList<CatchClauseSyntax> catches, FinallyClauseSyntax? finallyClause)
    : StatementSyntax(SyntaxKind.TryStatement, tryKeyword, body, catches, finallyClause)
{
    public SyntaxToken TryKeyword { get; } = tryKeyword;

    public StatementSyntax Body { get; } = body;

    public SyntaxList<CatchClauseSyntax> Catches { get; } = catches;

    public FinallyClauseSyntax? Finally { get; } = finallyClause;
}

/// <summary><c>catch [name [: Type]] [if condition] body</c>.</summary>
public sealed class CatchClauseSyntax(SyntaxToken catchKeyword, SyntaxToken? name, TypeAnnotationSyntax? type, SyntaxToken? ifKeyword, ExpressionSyntax? filter, StatementSyntax body)
    : SyntaxNode(SyntaxKind.CatchClause, catchKeyword, name, type, ifKeyword, filter, body)
{
    public SyntaxToken CatchKeyword { get; } = catchKeyword;

    public SyntaxToken? Name { get; } = name;

    public TypeAnnotationSyntax? Type { get; } = type;

    public SyntaxToken? IfKeyword { get; } = ifKeyword;

    public ExpressionSyntax? Filter { get; } = filter;

    public StatementSyntax Body { get; } = body;
}

public sealed class FinallyClauseSyntax(SyntaxToken finallyKeyword, StatementSyntax body) : SyntaxNode(SyntaxKind.FinallyClause, finallyKeyword, body)
{
    public SyntaxToken FinallyKeyword { get; } = finallyKeyword;

    public StatementSyntax Body { get; } = body;
}

public sealed class DeferStatementSyntax(SyntaxToken deferKeyword, StatementSyntax body) : StatementSyntax(SyntaxKind.DeferStatement, deferKeyword, body)
{
    public SyntaxToken DeferKeyword { get; } = deferKeyword;

    public StatementSyntax Body { get; } = body;
}

/// <summary><c>checked { … }</c>.</summary>
public sealed class CheckedStatementSyntax(SyntaxToken checkedWord, BlockSyntax body) : StatementSyntax(SyntaxKind.CheckedStatement, checkedWord, body)
{
    public SyntaxToken CheckedWord { get; } = checkedWord;

    public BlockSyntax Body { get; } = body;
}

/// <summary><c>using binding [: Type] = value</c>.</summary>
public sealed class UsingStatementSyntax(SyntaxToken usingKeyword, BindingSyntax binding, TypeAnnotationSyntax? type, EqualsValueSyntax value)
    : StatementSyntax(SyntaxKind.UsingStatement, usingKeyword, binding, type, value)
{
    public SyntaxToken UsingKeyword { get; } = usingKeyword;

    public BindingSyntax Binding { get; } = binding;

    public TypeAnnotationSyntax? Type { get; } = type;

    public EqualsValueSyntax Value { get; } = value;
}

/// <summary><c>return</c>, <c>throw</c> or <c>yield</c> with an optional value; its kind says which.</summary>
public sealed class JumpStatementSyntax(SyntaxKind kind, SyntaxToken keyword, ExpressionSyntax? value) : StatementSyntax(kind, keyword, value)
{
    public SyntaxToken Keyword { get; } = keyword;

    public ExpressionSyntax? Value { get; } = value;
}

/// <summary><c>break [label]</c> or <c>continue [label]</c>.</summary>
public sealed class LoopJumpStatementSyntax(SyntaxKind kind, SyntaxToken keyword, SyntaxToken? label) : StatementSyntax(kind, keyword, label)
{
    public SyntaxToken Keyword { get; } = keyword;

    public SyntaxToken? Label { get; } = label;
}

// Bindings.

public sealed class NameBindingSyntax(SyntaxToken name) : BindingSyntax(SyntaxKind.NameBinding, name)
{
    public SyntaxToken Name { get; } = name;
}

public sealed class DiscardBindingSyntax(SyntaxToken underscore) : BindingSyntax(SyntaxKind.DiscardBinding, underscore)
{
    public SyntaxToken Underscore { get; } = underscore;
}

/// <summary><c>(a, (b, _))</c>.</summary>
public sealed class TupleBindingSyntax(SyntaxToken open, SeparatedList<BindingSyntax> elements, SyntaxToken close)
    : BindingSyntax(SyntaxKind.TupleBinding, open, elements, close)
{
    public SyntaxToken OpenParen { get; } = open;

    public SeparatedList<BindingSyntax> Elements { get; } = elements;

    public SyntaxToken CloseParen { get; } = close;
}

// Patterns.

public sealed class DiscardPatternSyntax(SyntaxToken underscore) : PatternSyntax(SyntaxKind.DiscardPattern, underscore)
{
    public SyntaxToken Underscore { get; } = underscore;
}

/// <summary>A name that takes the matched value.</summary>
public sealed class BindingPatternSyntax(SyntaxToken name) : PatternSyntax(SyntaxKind.BindingPattern, name)
{
    public SyntaxToken Name { get; } = name;
}

/// <summary>A literal, possibly negative: <c>-1</c>, <c>"text"</c>, <c>null</c>.</summary>
public sealed class LiteralPatternSyntax(ExpressionSyntax value) : PatternSyntax(SyntaxKind.LiteralPattern, value)
{
    public ExpressionSyntax Value { get; } = value;
}

/// <summary><c>1..10</c> or <c>'a'..='z'</c>.</summary>
public sealed class RangePatternSyntax(ExpressionSyntax? low, SyntaxToken op, ExpressionSyntax high) : PatternSyntax(SyntaxKind.RangePattern, low, op, high)
{
    /// <summary>Null in <c>..high</c>: no lower limit.</summary>
    public ExpressionSyntax? Low { get; } = low;

    public SyntaxToken Operator { get; } = op;

    public ExpressionSyntax High { get; } = high;
}

/// <summary><c>&lt; 10</c>, <c>== Max</c>.</summary>
public sealed class RelationalPatternSyntax(SyntaxToken op, ExpressionSyntax value) : PatternSyntax(SyntaxKind.RelationalPattern, op, value)
{
    public SyntaxToken Operator { get; } = op;

    public ExpressionSyntax Value { get; } = value;
}

/// <summary><c>is Type [name]</c>; in an <c>is</c> expression the keyword belongs to the expression and is null here.</summary>
public sealed class TypePatternSyntax(SyntaxToken? isKeyword, TypeSyntax type, SyntaxToken? name) : PatternSyntax(SyntaxKind.TypePattern, isKeyword, type, name)
{
    public SyntaxToken? IsKeyword { get; } = isKeyword;

    public TypeSyntax Type { get; } = type;

    public SyntaxToken? Name { get; } = name;
}

/// <summary><c>[Type].Case[(sub, patterns)]</c>.</summary>
public sealed class CasePatternSyntax(TypeSyntax? type, SyntaxToken dot, SyntaxToken name, SyntaxToken? open, SeparatedList<SubPatternSyntax>? fields, SyntaxToken? close)
    : PatternSyntax(SyntaxKind.CasePattern, type, dot, name, open, fields, close)
{
    public TypeSyntax? Type { get; } = type;

    public SyntaxToken Dot { get; } = dot;

    public SyntaxToken Name { get; } = name;

    public SyntaxToken? OpenParen { get; } = open;

    public SeparatedList<SubPatternSyntax>? Fields { get; } = fields;

    public SyntaxToken? CloseParen { get; } = close;
}

/// <summary><c>(p, q)</c>.</summary>
public sealed class TuplePatternSyntax(SyntaxToken open, SeparatedList<SubPatternSyntax> elements, SyntaxToken close)
    : PatternSyntax(SyntaxKind.TuplePattern, open, elements, close)
{
    public SyntaxToken OpenParen { get; } = open;

    public SeparatedList<SubPatternSyntax> Elements { get; } = elements;

    public SyntaxToken CloseParen { get; } = close;
}

/// <summary><c>{ hp: &lt; 10, name }</c>.</summary>
public sealed class StructPatternSyntax(SyntaxToken open, SeparatedList<SubPatternSyntax> fields, SyntaxToken close)
    : PatternSyntax(SyntaxKind.StructPattern, open, fields, close)
{
    public SyntaxToken OpenBrace { get; } = open;

    public SeparatedList<SubPatternSyntax> Fields { get; } = fields;

    public SyntaxToken CloseBrace { get; } = close;
}

/// <summary><c>[name:] pattern</c>.</summary>
public sealed class SubPatternSyntax(SyntaxToken? name, SyntaxToken? colon, PatternSyntax pattern) : SyntaxNode(SyntaxKind.SubPattern, name, colon, pattern)
{
    public SyntaxToken? Name { get; } = name;

    public SyntaxToken? Colon { get; } = colon;

    public PatternSyntax Pattern { get; } = pattern;
}

/// <summary><c>p | q</c>.</summary>
public sealed class OrPatternSyntax(SeparatedList<PatternSyntax> alternatives) : PatternSyntax(SyntaxKind.OrPattern, alternatives)
{
    public SeparatedList<PatternSyntax> Alternatives { get; } = alternatives;
}

// Expressions.

public sealed class LiteralExpressionSyntax(SyntaxToken token) : ExpressionSyntax(SyntaxKind.LiteralExpression, token)
{
    public SyntaxToken Token { get; } = token;
}

/// <summary><c>$"text {value:format} text"</c>: its contents are text tokens and <see cref="InterpolationSyntax"/> nodes.</summary>
public sealed class InterpolatedStringSyntax(SyntaxToken start, SyntaxList<SyntaxElement> contents, SyntaxToken end)
    : ExpressionSyntax(SyntaxKind.InterpolatedString, start, contents, end)
{
    public SyntaxToken Start { get; } = start;

    public SyntaxList<SyntaxElement> Contents { get; } = contents;

    public SyntaxToken End { get; } = end;
}

public sealed class InterpolationSyntax(SyntaxToken open, ExpressionSyntax expression, SyntaxToken? format, SyntaxToken close)
    : SyntaxNode(SyntaxKind.Interpolation, open, expression, format, close)
{
    public SyntaxToken OpenBrace { get; } = open;

    public ExpressionSyntax Expression { get; } = expression;

    /// <summary>The format after ':', such as <c>.1</c>.</summary>
    public SyntaxToken? Format { get; } = format;

    public SyntaxToken CloseBrace { get; } = close;
}

public sealed class NameExpressionSyntax(SyntaxToken name) : ExpressionSyntax(SyntaxKind.NameExpression, name)
{
    public SyntaxToken Name { get; } = name;
}

/// <summary><c>Name&lt;Args&gt;</c> in an expression.</summary>
public sealed class GenericNameExpressionSyntax(SyntaxToken name, TypeArgumentListSyntax typeArguments)
    : ExpressionSyntax(SyntaxKind.GenericNameExpression, name, typeArguments)
{
    public SyntaxToken Name { get; } = name;

    public TypeArgumentListSyntax TypeArguments { get; } = typeArguments;
}

/// <summary><c>this</c> or <c>super</c>; its kind says which.</summary>
public sealed class KeywordExpressionSyntax(SyntaxKind kind, SyntaxToken keyword) : ExpressionSyntax(kind, keyword)
{
    public SyntaxToken Keyword { get; } = keyword;
}

/// <summary><c>.Name</c>, looked up in the expected type.</summary>
public sealed class ImplicitMemberExpressionSyntax(SyntaxToken dot, SyntaxToken name) : ExpressionSyntax(SyntaxKind.ImplicitMemberExpression, dot, name)
{
    public SyntaxToken Dot { get; } = dot;

    public SyntaxToken Name { get; } = name;
}

public sealed class ParenthesizedExpressionSyntax(SyntaxToken open, ExpressionSyntax expression, SyntaxToken close)
    : ExpressionSyntax(SyntaxKind.ParenthesizedExpression, open, expression, close)
{
    public SyntaxToken OpenParen { get; } = open;

    public ExpressionSyntax Expression { get; } = expression;

    public SyntaxToken CloseParen { get; } = close;
}

/// <summary><c>(a, b)</c> or <c>(x: 1, y: 2)</c>.</summary>
public sealed class TupleExpressionSyntax(SyntaxToken open, SeparatedList<TupleElementSyntax> elements, SyntaxToken close)
    : ExpressionSyntax(SyntaxKind.TupleExpression, open, elements, close)
{
    public SyntaxToken OpenParen { get; } = open;

    public SeparatedList<TupleElementSyntax> Elements { get; } = elements;

    public SyntaxToken CloseParen { get; } = close;
}

public sealed class TupleElementSyntax(SyntaxToken? name, SyntaxToken? colon, ExpressionSyntax value) : SyntaxNode(SyntaxKind.TupleElement, name, colon, value)
{
    public SyntaxToken? Name { get; } = name;

    public SyntaxToken? Colon { get; } = colon;

    public ExpressionSyntax Value { get; } = value;
}

/// <summary><c>[1, 2, ..rest]</c>: elements are expressions and <see cref="SpreadElementSyntax"/>.</summary>
public sealed class CollectionExpressionSyntax(SyntaxToken open, SeparatedList<SyntaxNode> elements, SyntaxToken close)
    : ExpressionSyntax(SyntaxKind.CollectionExpression, open, elements, close)
{
    public SyntaxToken OpenBracket { get; } = open;

    public SeparatedList<SyntaxNode> Elements { get; } = elements;

    public SyntaxToken CloseBracket { get; } = close;
}

/// <summary><c>..collection</c> inside a collection literal.</summary>
public sealed class SpreadElementSyntax(SyntaxToken dotDot, ExpressionSyntax value) : SyntaxNode(SyntaxKind.SpreadElement, dotDot, value)
{
    public SyntaxToken DotDot { get; } = dotDot;

    public ExpressionSyntax Value { get; } = value;
}

/// <summary><c>["a": 1, ..other]</c>, or the empty map <c>[:]</c>, whose colon is <see cref="EmptyColon"/>.</summary>
public sealed class MapExpressionSyntax(SyntaxToken open, SyntaxToken? emptyColon, SeparatedList<SyntaxNode> entries, SyntaxToken close)
    : ExpressionSyntax(SyntaxKind.MapExpression, open, emptyColon, entries, close)
{
    public SyntaxToken OpenBracket { get; } = open;

    public SyntaxToken? EmptyColon { get; } = emptyColon;

    /// <summary><see cref="MapEntrySyntax"/> and <see cref="SpreadElementSyntax"/>.</summary>
    public SeparatedList<SyntaxNode> Entries { get; } = entries;

    public SyntaxToken CloseBracket { get; } = close;
}

public sealed class MapEntrySyntax(ExpressionSyntax key, SyntaxToken colon, ExpressionSyntax value) : SyntaxNode(SyntaxKind.MapEntry, key, colon, value)
{
    public ExpressionSyntax Key { get; } = key;

    public SyntaxToken Colon { get; } = colon;

    public ExpressionSyntax Value { get; } = value;
}

/// <summary><c>{ hp: 80, name: "Orc" }</c>, whose type comes from the context.</summary>
public sealed class StructLiteralSyntax(SyntaxToken open, SeparatedList<FieldInitializerSyntax> fields, SyntaxToken close)
    : ExpressionSyntax(SyntaxKind.StructLiteral, open, fields, close)
{
    public SyntaxToken OpenBrace { get; } = open;

    public SeparatedList<FieldInitializerSyntax> Fields { get; } = fields;

    public SyntaxToken CloseBrace { get; } = close;
}

public sealed class FieldInitializerSyntax(SyntaxToken name, SyntaxToken colon, ExpressionSyntax value) : SyntaxNode(SyntaxKind.FieldInitializer, name, colon, value)
{
    public SyntaxToken Name { get; } = name;

    public SyntaxToken Colon { get; } = colon;

    public ExpressionSyntax Value { get; } = value;
}

/// <summary><c>checked(…)</c>, <c>const(…)</c>, <c>sizeof(T)</c>, <c>alignof(T)</c>, <c>typeof(…)</c> or <c>nameof(…)</c>; its kind says which.
/// The operand is a type, an expression or a path.</summary>
public sealed class OperatorCallSyntax(SyntaxKind kind, SyntaxToken keyword, SyntaxToken open, SyntaxToken? typeWord, SyntaxNode operand, SyntaxToken close)
    : ExpressionSyntax(kind, keyword, open, typeWord, operand, close)
{
    public SyntaxToken Keyword { get; } = keyword;

    public SyntaxToken OpenParen { get; } = open;

    /// <summary>The word <c>type</c> in <c>typeof(type T)</c>.</summary>
    public SyntaxToken? TypeWord { get; } = typeWord;

    public SyntaxNode Operand { get; } = operand;

    public SyntaxToken CloseParen { get; } = close;
}

/// <summary><c>a.b</c>, <c>a?.b</c>, <c>t.0</c> or <c>a.f&lt;T&gt;</c>.</summary>
public sealed class MemberAccessSyntax(ExpressionSyntax target, SyntaxToken dot, SyntaxToken name, TypeArgumentListSyntax? typeArguments)
    : ExpressionSyntax(SyntaxKind.MemberAccess, target, dot, name, typeArguments)
{
    public ExpressionSyntax Target { get; } = target;

    /// <summary><c>.</c> or <c>?.</c>.</summary>
    public SyntaxToken Dot { get; } = dot;

    /// <summary>A name, or an integer for a tuple element.</summary>
    public SyntaxToken Name { get; } = name;

    public TypeArgumentListSyntax? TypeArguments { get; } = typeArguments;
}

/// <summary><c>a.(member)</c>: a member found by compile-time reflection.</summary>
public sealed class ReflectionMemberAccessSyntax(ExpressionSyntax target, SyntaxToken dot, SyntaxToken open, ExpressionSyntax member, SyntaxToken close)
    : ExpressionSyntax(SyntaxKind.ReflectionMemberAccess, target, dot, open, member, close)
{
    public ExpressionSyntax Target { get; } = target;

    public SyntaxToken Dot { get; } = dot;

    public SyntaxToken OpenParen { get; } = open;

    public ExpressionSyntax Member { get; } = member;

    public SyntaxToken CloseParen { get; } = close;
}

/// <summary><c>a[i, j]</c> or <c>a?[i]</c>.</summary>
public sealed class ElementAccessSyntax(ExpressionSyntax target, SyntaxToken open, SeparatedList<ExpressionSyntax> indexes, SyntaxToken close)
    : ExpressionSyntax(SyntaxKind.ElementAccess, target, open, indexes, close)
{
    public ExpressionSyntax Target { get; } = target;

    /// <summary><c>[</c> or <c>?[</c>.</summary>
    public SyntaxToken OpenBracket { get; } = open;

    public SeparatedList<ExpressionSyntax> Indexes { get; } = indexes;

    public SyntaxToken CloseBracket { get; } = close;
}

public sealed class InvocationSyntax(ExpressionSyntax target, ArgumentListSyntax arguments) : ExpressionSyntax(SyntaxKind.Invocation, target, arguments)
{
    public ExpressionSyntax Target { get; } = target;

    public ArgumentListSyntax Arguments { get; } = arguments;
}

public sealed class ArgumentListSyntax(SyntaxToken open, SeparatedList<ArgumentSyntax> arguments, SyntaxToken close)
    : SyntaxNode(SyntaxKind.ArgumentList, open, arguments, close)
{
    public SyntaxToken OpenParen { get; } = open;

    public SeparatedList<ArgumentSyntax> Arguments { get; } = arguments;

    public SyntaxToken CloseParen { get; } = close;
}

/// <summary><c>[name:] [ref|in|out] value</c>. After <c>out</c> the value can be an <see cref="OutDeclarationSyntax"/> or a discard.</summary>
public sealed class ArgumentSyntax(SyntaxToken? name, SyntaxToken? colon, SyntaxToken? modifier, SyntaxNode value)
    : SyntaxNode(SyntaxKind.Argument, name, colon, modifier, value)
{
    public SyntaxToken? Name { get; } = name;

    public SyntaxToken? Colon { get; } = colon;

    public SyntaxToken? Modifier { get; } = modifier;

    /// <summary>An expression, an <see cref="OutDeclarationSyntax"/>, or a <see cref="DiscardBindingSyntax"/>.</summary>
    public SyntaxNode Value { get; } = value;
}

/// <summary><c>let name</c> after <c>out</c>.</summary>
public sealed class OutDeclarationSyntax(SyntaxToken letKeyword, SyntaxToken name) : SyntaxNode(SyntaxKind.OutDeclaration, letKeyword, name)
{
    public SyntaxToken LetKeyword { get; } = letKeyword;

    public SyntaxToken Name { get; } = name;
}

/// <summary><c>a!</c>, <c>a++</c>, <c>a--</c>.</summary>
public sealed class PostfixUnarySyntax(ExpressionSyntax operand, SyntaxToken op) : ExpressionSyntax(SyntaxKind.PostfixUnary, operand, op)
{
    public ExpressionSyntax Operand { get; } = operand;

    public SyntaxToken Operator { get; } = op;
}

/// <summary><c>-a</c>, <c>!a</c>, <c>~a</c>, <c>++a</c>, <c>--a</c>, <c>start f()</c>, <c>try? f()</c>.</summary>
public sealed class PrefixUnarySyntax(SyntaxToken op, ExpressionSyntax operand) : ExpressionSyntax(SyntaxKind.PrefixUnary, op, operand)
{
    public SyntaxToken Operator { get; } = op;

    public ExpressionSyntax Operand { get; } = operand;
}

/// <summary><c>a as T</c> or <c>a as! T</c>.</summary>
public sealed class CastExpressionSyntax(ExpressionSyntax value, SyntaxToken op, TypeSyntax type) : ExpressionSyntax(SyntaxKind.CastExpression, value, op, type)
{
    public ExpressionSyntax Value { get; } = value;

    public SyntaxToken Operator { get; } = op;

    public TypeSyntax Type { get; } = type;
}

/// <summary><c>a with { f: x }</c>.</summary>
public sealed class WithExpressionSyntax(ExpressionSyntax value, SyntaxToken withWord, StructLiteralSyntax changes)
    : ExpressionSyntax(SyntaxKind.WithExpression, value, withWord, changes)
{
    public ExpressionSyntax Value { get; } = value;

    public SyntaxToken WithWord { get; } = withWord;

    public StructLiteralSyntax Changes { get; } = changes;
}

public sealed class BinaryExpressionSyntax(ExpressionSyntax left, SyntaxToken op, ExpressionSyntax right) : ExpressionSyntax(SyntaxKind.BinaryExpression, left, op, right)
{
    public ExpressionSyntax Left { get; } = left;

    public SyntaxToken Operator { get; } = op;

    public ExpressionSyntax Right { get; } = right;
}

/// <summary><c>a is Type [name]</c> or <c>a is pattern</c>.</summary>
public sealed class IsExpressionSyntax(ExpressionSyntax value, SyntaxToken isKeyword, PatternSyntax pattern) : ExpressionSyntax(SyntaxKind.IsExpression, value, isKeyword, pattern)
{
    public ExpressionSyntax Value { get; } = value;

    public SyntaxToken IsKeyword { get; } = isKeyword;

    public PatternSyntax Pattern { get; } = pattern;
}

/// <summary><c>a..b</c>, <c>a..=b</c>, and in an index also <c>..b</c>, <c>a..</c> and <c>..</c>.</summary>
public sealed class RangeExpressionSyntax(ExpressionSyntax? start, SyntaxToken op, ExpressionSyntax? end) : ExpressionSyntax(SyntaxKind.RangeExpression, start, op, end)
{
    public ExpressionSyntax? Start { get; } = start;

    public SyntaxToken Operator { get; } = op;

    public ExpressionSyntax? End { get; } = end;
}

/// <summary><c>c ? a : b</c>.</summary>
public sealed class ConditionalExpressionSyntax(ExpressionSyntax condition, SyntaxToken question, ExpressionSyntax whenTrue, SyntaxToken colon, ExpressionSyntax whenFalse)
    : ExpressionSyntax(SyntaxKind.ConditionalExpression, condition, question, whenTrue, colon, whenFalse)
{
    public ExpressionSyntax Condition { get; } = condition;

    public SyntaxToken Question { get; } = question;

    public ExpressionSyntax WhenTrue { get; } = whenTrue;

    public SyntaxToken Colon { get; } = colon;

    public ExpressionSyntax WhenFalse { get; } = whenFalse;
}

public sealed class AssignmentExpressionSyntax(ExpressionSyntax target, SyntaxToken op, ExpressionSyntax value)
    : ExpressionSyntax(SyntaxKind.AssignmentExpression, target, op, value)
{
    public ExpressionSyntax Target { get; } = target;

    public SyntaxToken Operator { get; } = op;

    public ExpressionSyntax Value { get; } = value;
}

/// <summary><c>[[weak captures]] [co] parameters =&gt; body</c>.</summary>
public sealed class LambdaExpressionSyntax(LambdaCaptureListSyntax? captures, SyntaxToken? coKeyword, SyntaxNode parameters, SyntaxToken arrow, SyntaxNode body)
    : ExpressionSyntax(SyntaxKind.LambdaExpression, captures, coKeyword, parameters, arrow, body)
{
    public LambdaCaptureListSyntax? Captures { get; } = captures;

    public SyntaxToken? CoKeyword { get; } = coKeyword;

    /// <summary>A <see cref="LambdaParameterSyntax"/> for a single name, or a <see cref="LambdaParameterListSyntax"/>.</summary>
    public SyntaxNode Parameters { get; } = parameters;

    public SyntaxToken Arrow { get; } = arrow;

    /// <summary>A block, or a statement: an <see cref="ExpressionStatementSyntax"/> for a value.</summary>
    public SyntaxNode Body { get; } = body;
}

/// <summary><c>[weak this, weak target]</c>.</summary>
public sealed class LambdaCaptureListSyntax(SyntaxToken open, SeparatedList<LambdaCaptureSyntax> captures, SyntaxToken close)
    : SyntaxNode(SyntaxKind.LambdaCaptureList, open, captures, close)
{
    public SyntaxToken OpenBracket { get; } = open;

    public SeparatedList<LambdaCaptureSyntax> Captures { get; } = captures;

    public SyntaxToken CloseBracket { get; } = close;
}

public sealed class LambdaCaptureSyntax(SyntaxToken weakKeyword, SyntaxToken name) : SyntaxNode(SyntaxKind.LambdaCapture, weakKeyword, name)
{
    public SyntaxToken WeakKeyword { get; } = weakKeyword;

    /// <summary>A name or <c>this</c>.</summary>
    public SyntaxToken Name { get; } = name;
}

public sealed class LambdaParameterListSyntax(SyntaxToken open, SeparatedList<LambdaParameterSyntax> parameters, SyntaxToken close)
    : SyntaxNode(SyntaxKind.LambdaParameterList, open, parameters, close)
{
    public SyntaxToken OpenParen { get; } = open;

    public SeparatedList<LambdaParameterSyntax> Parameters { get; } = parameters;

    public SyntaxToken CloseParen { get; } = close;
}

/// <summary><c>[ref|in|out] name [: Type]</c>.</summary>
public sealed class LambdaParameterSyntax(SyntaxToken? modifier, SyntaxToken name, TypeAnnotationSyntax? type)
    : SyntaxNode(SyntaxKind.LambdaParameter, modifier, name, type)
{
    public SyntaxToken? Modifier { get; } = modifier;

    public SyntaxToken Name { get; } = name;

    public TypeAnnotationSyntax? Type { get; } = type;
}

/// <summary><c>if condition (block | =&gt; value) else …</c> that gives a value.</summary>
public sealed class IfExpressionSyntax(SyntaxToken ifKeyword, SeparatedList<ExpressionSyntax> condition, SyntaxNode body, SyntaxToken elseKeyword, SyntaxNode elseBody)
    : ExpressionSyntax(SyntaxKind.IfExpression, ifKeyword, condition, body, elseKeyword, elseBody)
{
    public SyntaxToken IfKeyword { get; } = ifKeyword;

    public SeparatedList<ExpressionSyntax> Condition { get; } = condition;

    /// <summary>A block or an <see cref="ArrowExpressionSyntax"/>.</summary>
    public SyntaxNode Body { get; } = body;

    public SyntaxToken ElseKeyword { get; } = elseKeyword;

    /// <summary>Another <see cref="IfExpressionSyntax"/>, a block or an <see cref="ArrowExpressionSyntax"/>.</summary>
    public SyntaxNode ElseBody { get; } = elseBody;
}

/// <summary><c>=&gt; value</c> as a branch of an <c>if</c> expression.</summary>
public sealed class ArrowExpressionSyntax(SyntaxToken arrow, ExpressionSyntax value) : SyntaxNode(SyntaxKind.ArrowExpression, arrow, value)
{
    public SyntaxToken Arrow { get; } = arrow;

    public ExpressionSyntax Value { get; } = value;
}

/// <summary><c>match subject { cases }</c> that gives a value.</summary>
public sealed class MatchExpressionSyntax(SyntaxToken matchKeyword, ExpressionSyntax subject, SyntaxToken open, SyntaxList<SyntaxElement> cases, SyntaxToken close)
    : ExpressionSyntax(SyntaxKind.MatchExpression, matchKeyword, subject, open, cases, close)
{
    public SyntaxToken MatchKeyword { get; } = matchKeyword;

    public ExpressionSyntax Subject { get; } = subject;

    public SyntaxToken OpenBrace { get; } = open;

    public SyntaxList<SyntaxElement> Cases { get; } = cases;

    public SyntaxToken CloseBrace { get; } = close;
}

public sealed class ThrowExpressionSyntax(SyntaxToken throwKeyword, ExpressionSyntax value) : ExpressionSyntax(SyntaxKind.ThrowExpression, throwKeyword, value)
{
    public SyntaxToken ThrowKeyword { get; } = throwKeyword;

    public ExpressionSyntax Value { get; } = value;
}

/// <summary>Where an expression was expected and none was found. Its token is missing.</summary>
public sealed class MissingExpressionSyntax(SyntaxToken token) : ExpressionSyntax(SyntaxKind.MissingExpression, token)
{
    public SyntaxToken Token { get; } = token;
}

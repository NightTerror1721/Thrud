using Thrud.Compiler.Syntax;
using Xunit;

namespace Thrud.Tests.Syntax;

/// <summary>The trees of the constructs that need care to read, shown as kinds and tokens.</summary>
public sealed class ParserTests
{
    [Theory]
    [InlineData("let x = a < b",
        "(VariableDeclaration let (NameBinding x) (EqualsValue = (BinaryExpression (NameExpression a) < (NameExpression b))))")]
    [InlineData("let x = f<int>(1)",
        "(VariableDeclaration let (NameBinding x) (EqualsValue = (Invocation (GenericNameExpression f (TypeArgumentList < (NamedType (Path int)) >)) (ArgumentList ( (Argument (LiteralExpression 1)) )))))")]
    [InlineData("let y = a < b > (c)",
        "(VariableDeclaration let (NameBinding y) (EqualsValue = (Invocation (GenericNameExpression a (TypeArgumentList < (NamedType (Path b)) >)) (ArgumentList ( (Argument (NameExpression c)) )))))")]
    [InlineData("x = a >> 2 >= b",
        "(ExpressionStatement (AssignmentExpression (NameExpression x) = (BinaryExpression (BinaryExpression (NameExpression a) >> (LiteralExpression 2)) >= (NameExpression b))))")]
    [InlineData("if x is Boss ? a : b {}",
        "(IfStatement if (ConditionalExpression (IsExpression (NameExpression x) is (TypePattern (NamedType (Path Boss)))) ? (NameExpression a) : (NameExpression b)) (Block { }))")]
    [InlineData("let z = c ? d : e",
        "(VariableDeclaration let (NameBinding z) (EqualsValue = (ConditionalExpression (NameExpression c) ? (NameExpression d) : (NameExpression e))))")]
    [InlineData("if p == q { }",
        "(IfStatement if (BinaryExpression (NameExpression p) == (NameExpression q)) (Block { }))")]
    [InlineData("let p: Point = { x: 1, y: 2 }",
        "(VariableDeclaration let (NameBinding p) (TypeAnnotation : (NamedType (Path Point))) (EqualsValue = (StructLiteral { (FieldInitializer x : (LiteralExpression 1)) , (FieldInitializer y : (LiteralExpression 2)) })))")]
    [InlineData("let f = (a, b) => a + b",
        "(VariableDeclaration let (NameBinding f) (EqualsValue = (LambdaExpression (LambdaParameterList ( (LambdaParameter a) , (LambdaParameter b) )) => (ExpressionStatement (BinaryExpression (NameExpression a) + (NameExpression b))))))")]
    [InlineData("let g = x => x * 2",
        "(VariableDeclaration let (NameBinding g) (EqualsValue = (LambdaExpression (LambdaParameter x) => (ExpressionStatement (BinaryExpression (NameExpression x) * (LiteralExpression 2))))))")]
    [InlineData("match s { case .Circle(r) => draw(r)\n  case Shape.Square(_) if big => 1 }",
        "(MatchStatement match (NameExpression s) { (MatchCase case (CasePattern . Circle ( (SubPattern (BindingPattern r)) )) => (ExpressionStatement (Invocation (NameExpression draw) (ArgumentList ( (Argument (NameExpression r)) ))))) (MatchCase case (CasePattern (NamedType (Path Shape)) . Square ( (SubPattern (DiscardPattern _)) )) if (NameExpression big) => (ExpressionStatement (LiteralExpression 1))) })")]
    [InlineData("if let v = opt && v > 0 { }",
        "(IfStatement if (LetCondition let (NameBinding v) = (NameExpression opt)) && (BinaryExpression (NameExpression v) > (LiteralExpression 0)) (Block { }))")]
    [InlineData("let total = base +\n    bonus",
        "(VariableDeclaration let (NameBinding total) (EqualsValue = (BinaryExpression (NameExpression base) + (NameExpression bonus))))")]
    [InlineData("let names = party\n    .filter(m => m.alive)",
        "(VariableDeclaration let (NameBinding names) (EqualsValue = (Invocation (MemberAccess (NameExpression party) . filter) (ArgumentList ( (Argument (LambdaExpression (LambdaParameter m) => (ExpressionStatement (MemberAccess (NameExpression m) . alive)))) )))))")]
    [InlineData("a < b < c",
        "(ExpressionStatement (BinaryExpression (BinaryExpression (NameExpression a) < (NameExpression b)) < (NameExpression c)))")]
    [InlineData("let v = try? load()",
        "(VariableDeclaration let (NameBinding v) (EqualsValue = (PrefixUnary try? (Invocation (NameExpression load) (ArgumentList ( ))))))")]
    [InlineData("let c = x as! Boss",
        "(VariableDeclaration let (NameBinding c) (EqualsValue = (CastExpression (NameExpression x) as! (NamedType (Path Boss)))))")]
    [InlineData("let s = $\"hp {hp:0.0} of {max}\"",
        "(VariableDeclaration let (NameBinding s) (EqualsValue = (InterpolatedString $\" hp  (Interpolation { (NameExpression hp) :0.0 })  of  (Interpolation { (NameExpression max) }) \")))")]
    [InlineData("let m = [:]",
        "(VariableDeclaration let (NameBinding m) (EqualsValue = (MapExpression [ : ])))")]
    [InlineData("let m2 = [\"a\": 1]",
        "(VariableDeclaration let (NameBinding m2) (EqualsValue = (MapExpression [ (MapEntry (LiteralExpression \"a\") : (LiteralExpression 1)) ])))")]
    [InlineData("let r = xs[1..]",
        "(VariableDeclaration let (NameBinding r) (EqualsValue = (ElementAccess (NameExpression xs) [ (RangeExpression (LiteralExpression 1) ..) ])))")]
    [InlineData("fn f<T: Comparable>(x: T) -> T where T: class => x",
        "(FunctionDeclaration fn f (TypeParameterList < (TypeParameter T : (Constraint (NamedType (Path Comparable)))) >) (ParameterList ( (Parameter x (TypeAnnotation : (NamedType (Path T)))) )) (ReturnClause -> (NamedType (Path T))) (WhereClause where T : (Constraint class)) (ArrowBody => (NameExpression x)))")]
    [InlineData("const if DEBUG { fn log() {} } else { }",
        "(ConditionalDeclaration const if (NameExpression DEBUG) (DeclarationBlock { (FunctionDeclaration fn log (ParameterList ( )) (Block { })) }) (ConditionalElse else (DeclarationBlock { })))")]
    [InlineData("let n = a ?? throw E()",
        "(VariableDeclaration let (NameBinding n) (EqualsValue = (BinaryExpression (NameExpression a) ?? (ThrowExpression throw (Invocation (NameExpression E) (ArgumentList ( )))))))")]
    public void ParsesAs(string source, string expected)
    {
        SyntaxTree tree = SyntaxTree.Parse(source);
        SyntaxHelpers.AssertCoversText(tree);
        Assert.Equal($"(CompilationUnit {expected} )", SyntaxHelpers.Dump(tree.Root));
    }

    [Fact]
    public void ArgumentsInsideParenthesesIgnoreNewLines()
    {
        SyntaxTree tree = SyntaxTree.Parse("let x = f(\n    1,\n    2\n)\nlet y = 3");
        Assert.Empty(tree.Diagnostics);
        Assert.Equal(2, tree.Root.Items.Count);
    }

    [Fact]
    public void LeadingOperatorStartsANewStatement()
    {
        SyntaxTree tree = SyntaxTree.Parse("let wrong = base\n    + bonus");
        Assert.StartsWith("(CompilationUnit (VariableDeclaration let (NameBinding wrong) (EqualsValue = (NameExpression base)))", SyntaxHelpers.Dump(tree.Root), StringComparison.Ordinal);
        Assert.NotEmpty(tree.Diagnostics);
    }

    // Inputs where an earlier version lost tokens, most found by fuzzing.
    [Theory]
    [InlineData("struct S {\n    private ref ? x\n    let y: int\n}\n} } fn g() {}")]
    [InlineData("public const if")]
    [InlineData("[Inline] import a.b")]
    [InlineData("struct S { public prop p: int { public 1 } }")]
    [InlineData("let n = 1e")]
    public void SkippedTokensStayInTheTree(string source)
    {
        SyntaxTree tree = SyntaxTree.Parse(source);
        SyntaxHelpers.AssertCoversText(tree);
        Assert.NotEmpty(tree.Diagnostics);
    }
}

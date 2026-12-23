namespace Thrud.Compiler.Diagnostics;

/// <summary>
/// Every diagnostic the compiler can give. Codes are grouped by phase: 0xxx lexer, 1xxx parser, 2xxx names and
/// types, 3xxx flow, 4xxx constants, 5xxx host interoperability, 9xxx warnings. docs/diagnostics.md is generated
/// from this list, and a test checks that it is up to date. A code is never reused for another meaning.
/// </summary>
public static class Codes
{
    private static DiagnosticDescriptor E(int number, string message) => new(number, DiagnosticSeverity.Error, message);

    /// <param name="name">For <c>[Suppress("name")]</c>.</param>
    private static DiagnosticDescriptor W(int number, string name, string message) => new(number, DiagnosticSeverity.Warning, message, name);

    // Lexer.
    public static readonly DiagnosticDescriptor InvalidCharacter = E(1, "The character '{0}' cannot appear here.");
    public static readonly DiagnosticDescriptor UnterminatedComment = E(2, "This block comment is never closed with */.");
    public static readonly DiagnosticDescriptor UnterminatedString = E(3, "This string is never closed: it needs a \" before the end of the line.");
    public static readonly DiagnosticDescriptor UnterminatedCharacter = E(4, "This character literal is never closed with '.");
    public static readonly DiagnosticDescriptor InvalidEscape = E(5, "'\\{0}' is not an escape. The escapes are \\n \\r \\t \\0 \\\\ \\\" \\', \\x with two hexadecimal digits and \\u{{…}}.");
    public static readonly DiagnosticDescriptor HexEscapeTooLarge = E(6, "\\x only reaches \\x7F here, so that it is always a whole character. Use \\u{{{0}}} for this character.");
    public static readonly DiagnosticDescriptor InvalidUnicodeEscape = E(7, "\\u{{…}} needs 1 to 6 hexadecimal digits that name a Unicode scalar value.");
    public static readonly DiagnosticDescriptor CharacterLiteralLength = E(8, "A character literal holds exactly one character.");
    public static readonly DiagnosticDescriptor NonAsciiInByteLiteral = E(9, "Byte literals only accept ASCII characters and escapes.");
    public static readonly DiagnosticDescriptor LeadingZero = E(10, "A number cannot start with 0 followed by a digit. Write {0}, or {1} for octal.");
    public static readonly DiagnosticDescriptor MisplacedSeparator = E(11, "'_' separates digits: it goes only between two digits, or once before a suffix.");
    public static readonly DiagnosticDescriptor InvalidDigit = E(12, "'{0}' is not a digit of a {1} number.");
    public static readonly DiagnosticDescriptor MissingDigits = E(13, "This number has no digits after its prefix.");
    public static readonly DiagnosticDescriptor UnknownSuffix = E(14, "'{0}' is not a suffix of a number. The suffixes are i8, i16, i32, i64, u8, u16, u32, u64, f32 and f64.");
    public static readonly DiagnosticDescriptor CStyleSuffix = E(15, "'{0}' is not a suffix in Thrud. {1}");
    public static readonly DiagnosticDescriptor IntegerSuffixOnFloat = E(16, "A number with a point or an exponent cannot have the integer suffix '{0}'.");
    public static readonly DiagnosticDescriptor NumberTooLarge = E(17, "This number does not fit in {0}.");
    public static readonly DiagnosticDescriptor UppercasePrefix = E(18, "Number prefixes are lowercase: write '{0}'.");
    public static readonly DiagnosticDescriptor MissingExponent = E(19, "The exponent of this number has no digits.");
    public static readonly DiagnosticDescriptor UnterminatedRawString = E(20, "This text is never closed with \"\"\".");
    public static readonly DiagnosticDescriptor RawStringStart = E(21, "The text of a \"\"\" literal starts on the line after the opening quotes.");
    public static readonly DiagnosticDescriptor RawStringIndentation = E(22, "This line has less indentation than the closing \"\"\".");
    public static readonly DiagnosticDescriptor UnterminatedEscapedName = E(23, "A name between backticks needs a closing ` on the same line, and at least one character.");
    public static readonly DiagnosticDescriptor UnterminatedInterpolation = E(24, "This {{ of an interpolated string is never closed with }}.");
    public static readonly DiagnosticDescriptor LoneClosingBrace = E(25, "A }} in an interpolated string is written }}}}.");
    public static readonly DiagnosticDescriptor FloatTooLarge = E(26, "This number is too large for {0}.");
    public static readonly DiagnosticDescriptor InvalidEscapedName = E(27, "'{0}' cannot be a name, even between backticks.");

    // Parser.
    public static readonly DiagnosticDescriptor ExpectedFound = E(1001, "Expected {0}, found {1}.");
    public static readonly DiagnosticDescriptor ExpectedEndOfStatement = E(1002, "Expected the end of the statement: a new line or ';' before {0}.");
    public static readonly DiagnosticDescriptor ExpectedExpression = E(1003, "Expected an expression, found {0}.");
    public static readonly DiagnosticDescriptor ExpectedType = E(1004, "Expected a type, found {0}.");
    public static readonly DiagnosticDescriptor ExpectedDeclaration = E(1005, "Expected a declaration, found {0}.");
    public static readonly DiagnosticDescriptor ChainedComparison = E(1006, "Comparisons cannot be chained. Write 'a < b && b < c'.");
    public static readonly DiagnosticDescriptor AssignmentAsCondition = E(1007, "An assignment used as a condition needs parentheses, so that it is not mistaken for ==.");
    public static readonly DiagnosticDescriptor NestingTooDeep = E(1008, "The code is nested too deeply.");
    public static readonly DiagnosticDescriptor ExpectedPattern = E(1009, "Expected a pattern, found {0}.");
    public static readonly DiagnosticDescriptor IfExpressionNeedsElse = E(1010, "An if that gives a value needs an else.");
    public static readonly DiagnosticDescriptor ArrowBodyOnNextLine = E(1011, "The statement after => must start on the same line.");
    public static readonly DiagnosticDescriptor ExpectedMember = E(1012, "Expected a member, found {0}.");
    public static readonly DiagnosticDescriptor ModuleNotFirst = E(1013, "The module line goes before the imports and declarations.");
    public static readonly DiagnosticDescriptor ImportAfterDeclaration = E(1014, "Imports go before the declarations.");
    public static readonly DiagnosticDescriptor UnderscoreAsName = E(1015, "'_' alone is not a name.");
    public static readonly DiagnosticDescriptor ModuleAttributePlace = E(1016, "The attributes of the module are written [module: …], before its declarations.");

    // Names and types.
    public static readonly DiagnosticDescriptor NotSupportedYet = E(2001, "{0} is not supported by the compiler yet.");
    public static readonly DiagnosticDescriptor LooseStatement = E(2002, "A file holds only declarations: statements go inside functions.");
    public static readonly DiagnosticDescriptor UndefinedName = E(2003, "'{0}' does not exist here.");
    public static readonly DiagnosticDescriptor DuplicateDeclaration = E(2004, "'{0}' is already declared in this module.");
    public static readonly DiagnosticDescriptor DuplicateOverload = E(2005, "'{0}' already has an overload with these parameter types.");
    public static readonly DiagnosticDescriptor LocalHidesLocal = E(2006, "'{0}' is already a local or a parameter here, and a local cannot hide another.");
    public static readonly DiagnosticDescriptor NotAType = E(2007, "'{0}' is not a type.");
    public static readonly DiagnosticDescriptor CannotConvert = E(2008, "A value of type {0} cannot be used as {1}.");
    public static readonly DiagnosticDescriptor NoExplicitConversion = E(2009, "There is no conversion from {0} to {1}.");
    public static readonly DiagnosticDescriptor BinaryOperatorTypes = E(2010, "'{0}' cannot be applied to {1} and {2}.");
    public static readonly DiagnosticDescriptor MixedIntegerTypes = E(2011, "'{0}' cannot mix {1} and {2}: convert one of them, as in {3}(x).");
    public static readonly DiagnosticDescriptor UnaryOperatorType = E(2012, "'{0}' cannot be applied to {1}.");
    public static readonly DiagnosticDescriptor ConditionNotBool = E(2013, "A condition is a bool, not {0}.");
    public static readonly DiagnosticDescriptor NumberDoesNotFit = E(2014, "{0} does not fit in {1}.");
    public static readonly DiagnosticDescriptor NotAssignable = E(2015, "This expression cannot be assigned: only variables, fields and tuples of them can.");
    public static readonly DiagnosticDescriptor AssignToConstant = E(2016, "'{0}' is a constant and cannot be assigned.");
    public static readonly DiagnosticDescriptor AssignToParameter = E(2017, "'{0}' is a parameter, and parameters cannot be assigned.");
    public static readonly DiagnosticDescriptor AssignToLetGlobal = E(2018, "'{0}' is a let global: only its declaration gives it a value.");
    public static readonly DiagnosticDescriptor NotAFunction = E(2019, "'{0}' is not a function.");
    public static readonly DiagnosticDescriptor ArgumentCount = E(2020, "'{0}' takes {1} arguments, not {2}.");
    public static readonly DiagnosticDescriptor NoMatchingOverload = E(2021, "No overload of '{0}' takes ({1}).");
    public static readonly DiagnosticDescriptor AmbiguousCall = E(2022, "The call is ambiguous between {0} and {1}.");
    public static readonly DiagnosticDescriptor UnknownNamedArgument = E(2023, "'{0}' has no parameter named '{1}'.");
    public static readonly DiagnosticDescriptor ArgumentGivenTwice = E(2024, "The parameter '{0}' is given twice.");
    public static readonly DiagnosticDescriptor MissingArgument = E(2025, "No value is given for the parameter '{0}' of '{1}'.");
    public static readonly DiagnosticDescriptor PositionalAfterNamed = E(2026, "Positional arguments go before the named ones.");
    public static readonly DiagnosticDescriptor ReturnValueInVoid = E(2027, "'{0}' returns nothing, so this return cannot have a value.");
    public static readonly DiagnosticDescriptor ReturnNeedsValue = E(2028, "'{0}' returns {1}, so this return needs a value.");
    public static readonly DiagnosticDescriptor JumpOutsideLoop = E(2029, "'{0}' is only valid inside a loop.");
    public static readonly DiagnosticDescriptor UnknownLoopLabel = E(2030, "No loop around this one is labeled '{0}'.");
    public static readonly DiagnosticDescriptor DuplicateLoopLabel = E(2031, "A loop around this one is already labeled '{0}'.");
    public static readonly DiagnosticDescriptor GlobalNeedsType = E(2032, "The type of a global can only be left out when its value is a literal: write ': type'.");
    public static readonly DiagnosticDescriptor VariableNeedsTypeOrValue = E(2033, "'{0}' needs a type or an initial value.");
    public static readonly DiagnosticDescriptor ExpressionHasNoValue = E(2034, "This expression gives no value.");
    public static readonly DiagnosticDescriptor ModifierNotValid = E(2035, "'{0}' cannot be used on this declaration.");
    public static readonly DiagnosticDescriptor FunctionNeedsBody = E(2036, "'{0}' needs a body.");
    public static readonly DiagnosticDescriptor DuplicateParameter = E(2037, "There is already a parameter named '{0}'.");
    public static readonly DiagnosticDescriptor RangeEndsType = E(2038, "The ends of a range are integers, not {0}.");
    public static readonly DiagnosticDescriptor TypeNotValid = E(2039, "{0} cannot be the type of a value.");
    public static readonly DiagnosticDescriptor IncrementLet = E(2040, "'{0}' is a let, so it cannot be incremented or decremented.");
    public static readonly DiagnosticDescriptor StructContainsItself = E(2041, "'{0}' contains itself through '{1}', so its size would have no end.");
    public static readonly DiagnosticDescriptor NoMember = E(2042, "{0} has no member named '{1}'.");
    public static readonly DiagnosticDescriptor PrivateMember = E(2043, "'{0}' is private to '{1}'.");
    public static readonly DiagnosticDescriptor AssignToLetField = E(2044, "'{0}' is a let field: only a constructor of '{1}' gives it a value.");
    public static readonly DiagnosticDescriptor ChangeReadonlyValue = E(2045, "This value cannot change: it is a let, a parameter, a temporary or read-only, so {0}.");
    public static readonly DiagnosticDescriptor PrivateFieldNeedsConstructor = E(2046, "'{0}' is private and has no initial value, so '{1}' needs a written constructor.");
    public static readonly DiagnosticDescriptor TupleLength = E(2047, "This tuple has {0} elements, and {1} are expected.");
    public static readonly DiagnosticDescriptor ArgumentModifier = E(2048, "The parameter '{0}' is {1}, so its argument is written {2}.");
    public static readonly DiagnosticDescriptor NotAPlace = E(2049, "A {0} argument is a variable or a field that can change.");
    public static readonly DiagnosticDescriptor ThisOutsideMember = E(2050, "'this' only exists inside the methods and constructors of a struct.");
    public static readonly DiagnosticDescriptor WithNeedsStruct = E(2051, "'with' copies a struct or a tuple with names, not {0}.");
    public static readonly DiagnosticDescriptor WithLetField = E(2052, "'{0}' is a let field and '{1}' has a written constructor, so 'with' cannot change it.");
    public static readonly DiagnosticDescriptor StaticThroughValue = E(2053, "'{0}' is static: reach it through the type, as in {1}.{0}.");
    public static readonly DiagnosticDescriptor InstanceThroughType = E(2054, "'{0}' belongs to a value of '{1}', not to the type.");
    public static readonly DiagnosticDescriptor BranchTypes = E(2055, "The branches give {0} and {1}, which have no common type.");
    public static readonly DiagnosticDescriptor BranchNeedsValue = E(2056, "This branch needs a value: end its block with an expression.");
    public static readonly DiagnosticDescriptor DuplicateMember = E(2057, "'{0}' already has a member named '{1}'.");
    public static readonly DiagnosticDescriptor NotDestructurable = E(2058, "Only a tuple can be destructured, not {0}.");
    public static readonly DiagnosticDescriptor MatchNotExhaustive = E(2059, "The match does not cover {0}.");
    public static readonly DiagnosticDescriptor MatchNeedsWildcard = E(2060, "The match on {0} does not cover every value: end it with 'case _'.");
    public static readonly DiagnosticDescriptor UnreachableCase = E(2061, "This case can never be reached: the cases before it cover all its values.");
    public static readonly DiagnosticDescriptor PatternType = E(2062, "This pattern cannot match a value of type {0}.");
    public static readonly DiagnosticDescriptor UnknownCase = E(2063, "'{0}' has no case named '{1}'.");
    public static readonly DiagnosticDescriptor CaseDataCount = E(2064, "The case '{0}' has {1} values, but the pattern gives {2}.");
    public static readonly DiagnosticDescriptor CaseHasNoData = E(2065, "The case '{0}' has no data.");
    public static readonly DiagnosticDescriptor OrPatternNames = E(2066, "Both sides of '|' must give the same names with the same types, and '{0}' is not on every side or has another type.");
    public static readonly DiagnosticDescriptor PatternNameTwice = E(2067, "The name '{0}' is given twice in this pattern.");
    public static readonly DiagnosticDescriptor DuplicateEnumValue = E(2068, "The case '{0}' has the number {1}, like '{2}'.");
    public static readonly DiagnosticDescriptor EnumValueRange = E(2069, "'{0}' has no number written, and the one after the case before it does not fit in {1}, the type of the enum.");
    public static readonly DiagnosticDescriptor EnumBaseType = E(2070, "The type of an enum is an integer type, not {0}.");
    public static readonly DiagnosticDescriptor EnumDataNumbers = E(2071, "An enum with data has no numbers and no integer type.");
    public static readonly DiagnosticDescriptor EnumMember = E(2072, "An enum cannot have {0}.");
    public static readonly DiagnosticDescriptor CaseNeedsData = E(2073, "The case '{0}' has data: give its values, as in {0}(…).");
    public static readonly DiagnosticDescriptor FlagsOnly = E(2074, "'{0}' combines the cases of an enum marked [Flags], and {1} is not.");
    public static readonly DiagnosticDescriptor ImplicitMemberNeedsType = E(2075, "'.{0}' takes its type from where it is used, and here there is none: write the type, as in Type.{0}.");
    public static readonly DiagnosticDescriptor FlagsWithData = E(2076, "A [Flags] enum cannot have data.");
    public static readonly DiagnosticDescriptor NullableOfNullable = E(2077, "{0} is already nullable.");
    public static readonly DiagnosticDescriptor NullNeedsType = E(2078, "null alone does not give '{0}' a type: write it, as in '{0}: Type? = null'.");
    public static readonly DiagnosticDescriptor MaybeNull = E(2079, "This {0} can be null here: check it first, or use ?., ?? or !.");
    public static readonly DiagnosticDescriptor ClassNeedsConstructor = E(2080, "'{0}' has no constructor, and its field '{1}' has no initial value.");
    public static readonly DiagnosticDescriptor IdentityOfValues = E(2081, "'{0}' compares the identity of objects, and {1} is not a reference.");
    public static readonly DiagnosticDescriptor LetElseMustLeave = E(2082, "The block of let … else must leave: with return, break, continue, throw or panic().");
    public static readonly DiagnosticDescriptor NeverNull = E(2083, "{0} is never null, so '{1}' has nothing to check.");
    public static readonly DiagnosticDescriptor InvalidBase = E(2084, "'{0}' cannot be a base of '{1}': {2}.");
    public static readonly DiagnosticDescriptor InheritanceCycle = E(2085, "'{0}' derives from itself.");
    public static readonly DiagnosticDescriptor NothingToOverride = E(2086, "'{0}' overrides nothing: no parent of '{1}' has a virtual method with these parameters.");
    public static readonly DiagnosticDescriptor OverrideSealed = E(2087, "'{0}' is sealed in '{1}', so it cannot be overridden.");
    public static readonly DiagnosticDescriptor HidesParentMethod = E(2088, "'{0}' has the parameters of a method of '{1}': {2}.");
    public static readonly DiagnosticDescriptor AbstractInConcreteClass = E(2089, "'{0}' is abstract, so '{1}' must be an abstract class.");
    public static readonly DiagnosticDescriptor AbstractNotImplemented = E(2090, "'{0}' must override '{1}', which is abstract.");
    public static readonly DiagnosticDescriptor CannotConstruct = E(2091, "'{0}' is {1}, so code cannot make one.");
    public static readonly DiagnosticDescriptor InterfaceNotImplemented = E(2092, "'{0}' does not implement '{1}' of '{2}'.");
    public static readonly DiagnosticDescriptor InterfaceMember = E(2093, "An interface cannot have {0}.");
    public static readonly DiagnosticDescriptor SuperOutsideClass = E(2094, "'super' needs a class with a parent.");
    public static readonly DiagnosticDescriptor SuperFirst = E(2095, "super(…) goes first in the header, because the constructor of '{0}' is closed.");
    public static readonly DiagnosticDescriptor ParentOpen = E(2096, "The constructor of '{0}' is open ({1}): give '{2}' its value in the header, before super(…).");
    public static readonly DiagnosticDescriptor ParentNeedsArguments = E(2097, "'{0}' has no constructor without parameters: call super(…) in the header.");
    public static readonly DiagnosticDescriptor CastNeverSucceeds = E(2098, "A {0} is never a {1}.");
    public static readonly DiagnosticDescriptor SuperAbstract = E(2099, "'{0}' is abstract in '{1}', so super.{0} has nothing to reach.");
    public static readonly DiagnosticDescriptor OverrideReturnType = E(2100, "'{0}' returns {1} in '{2}', and an override must return the same.");
    public static readonly DiagnosticDescriptor CastNeedsReference = E(2101, "'{0}' works on references to objects, and {1} is not one.");
    public static readonly DiagnosticDescriptor DuplicateSuper = E(2102, "super(…) appears once in the header.");
    public static readonly DiagnosticDescriptor ProtectedMember = E(2103, "'{0}' is protected: only '{1}' and the classes that derive from it can use it.");
    public static readonly DiagnosticDescriptor WeakNeedsNullableClass = E(2104, "A weak '{0}' must be of a nullable class or interface type, such as 'Node?', since it becomes null when its object is gone: {1} is not one.");
    public static readonly DiagnosticDescriptor PropertyWithoutGet = E(2105, "'{0}' has no get, so it cannot be read.");
    public static readonly DiagnosticDescriptor PropertyWithoutSet = E(2106, "'{0}' has no set, so it cannot be assigned.");
    public static readonly DiagnosticDescriptor IndexerNeedsBodies = E(2107, "An indexer has no storage of its own, so its get and set need bodies and cannot use 'field'.");
    public static readonly DiagnosticDescriptor PropertyValueNeedsStorage = E(2108, "'{0}' has nowhere to keep an initial value: only an automatic property, or one whose accessors use 'field', has storage.");
    public static readonly DiagnosticDescriptor NoIndexer = E(2109, "{0} has no indexer.");
    public static readonly DiagnosticDescriptor IndexCount = E(2110, "The indexer of {0} takes {1} index(es), not {2}.");
    public static readonly DiagnosticDescriptor StaticConstructorTwice = E(2111, "'{0}' already has a static constructor.");
    public static readonly DiagnosticDescriptor StaticConstructorShape = E(2112, "A static constructor runs when the module is loaded, with nothing to receive: it cannot have {0}.");
    public static readonly DiagnosticDescriptor NullInTuple = E(2113, "null alone gives no type to an element of a tuple: give the tuple its type, as in 'let t: (Node?, int) = (null, 1)'.");
    public static readonly DiagnosticDescriptor WeakByReference = E(2114, "'{0}' is weak: a pointer to it would read and store strong references, so it cannot be passed as {1}.");
    public static readonly DiagnosticDescriptor SuperAlone = E(2115, "'super' reaches a member of the parent, as in 'super.name': it is not a value of its own.");
    public static readonly DiagnosticDescriptor ArrayNeedsZero = E(2116, "{0} has no zero value to start an array of it with: give every element, or 'fill:'.");
    public static readonly DiagnosticDescriptor BadArrayPosition = E(2117, "{0} is not a position of an array: positions are constants from 0, each once.");
    public static readonly DiagnosticDescriptor ArrayElementType = E(2118, "The type of the elements is unknown here: write it, as in Array<int>(n), or give the type of the array.");
    public static readonly DiagnosticDescriptor ListElementType = E(2119, "The type of the items is unknown here: write it, as in List<int>(), or give the type of the list.");
    public static readonly DiagnosticDescriptor ListElementTypes = E(2120, "The items give {0} and {1}, which have no common type: give the type of the list.");
    public static readonly DiagnosticDescriptor MapTypes = E(2121, "The types of the keys and values are unknown here: write them, as in Map<string, int>(), or give the type of the map.");
    public static readonly DiagnosticDescriptor MapEntryTypes = E(2122, "The {0} give {1} and {2}, which have no common type: give the type of the map.");
    public static readonly DiagnosticDescriptor RepeatedKey = E(2123, "The key {0} is already in this literal.");
    public static readonly DiagnosticDescriptor LiteralShape = E(2124, "{0} is not written with this literal: {1}.");
    public static readonly DiagnosticDescriptor StackOnlyPlace = E(2125, "{0} can only be the type of a local, a parameter or a result.");
    public static readonly DiagnosticDescriptor SpanEscapes = E(2126, "This value cannot be assigned to '{0}': the memory its spans point to lives less than the variable.");
    public static readonly DiagnosticDescriptor SpanReturn = E(2127, "A function can only return a span, or a stack struct with spans, made from its stack-only parameters.");
    public static readonly DiagnosticDescriptor ForRefCollection = E(2128, "for ref needs an array, a list, a fixed array or a span, not {0}.");
    public static readonly DiagnosticDescriptor FixedArrayLength = E(2129, "The length of a fixed array must be a constant integer of at least 1.");
    public static readonly DiagnosticDescriptor FixedArrayTooLarge = E(2130, "{0} is too large: a fixed array can take at most {1} registers, and this one takes {2}.");
    public static readonly DiagnosticDescriptor FixedIndexOutOfRange = E(2131, "{0} is not an index of {1}, whose indexes go from 0 to {2}.");
    public static readonly DiagnosticDescriptor FixedLiteralCount = E(2132, "{0} needs exactly {1} elements, and this literal has {2}.");
    public static readonly DiagnosticDescriptor ParamsParameter = E(2133, "A params parameter must be the last one, of type Span<T>, without a default value.");
    public static readonly DiagnosticDescriptor ExternOutsideHost = E(2134, "'extern' is only valid in a host module, one that the host registers.");
    public static readonly DiagnosticDescriptor ExternWithBody = E(2135, "'{0}' is extern: the host implements it, so it has no body.");
    public static readonly DiagnosticDescriptor UnknownModule = E(2136, "There is no module '{0}' to import.");
    public static readonly DiagnosticDescriptor NotImportable = E(2137, "Module '{0}' has no '{1}' that another module can use.");
    public static readonly DiagnosticDescriptor ImportedTwice = E(2138, "'{0}' is imported twice.");
    public static readonly DiagnosticDescriptor DuplicateModule = E(2139, "Two modules are named '{0}'.");

    public static readonly DiagnosticDescriptor OverloadNeedsType = E(2140, "'{0}' has several overloads and {1}: the function type expected where it is used chooses one.");
    public static readonly DiagnosticDescriptor LambdaParameterCount = E(2141, "The lambda takes {0} parameters, but {1} takes {2}.");
    public static readonly DiagnosticDescriptor LambdaNeedsTypes = E(2142, "The type of '{0}' is not known: write it, as in '({0}: int) => …', or use the lambda where a function type is expected.");
    public static readonly DiagnosticDescriptor CannotCapture = E(2143, "A lambda cannot capture '{0}': {1}.");
    public static readonly DiagnosticDescriptor AssignCaptured = E(2144, "'{0}' is a let that the lambda captured, a copy taken when the lambda was made, so it cannot be assigned here.");
    public static readonly DiagnosticDescriptor EventInStruct = E(2145, "The event '{0}' of the struct {1} must be static: a copy of a struct would copy its subscribers.");
    public static readonly DiagnosticDescriptor EventParameter = E(2146, "The parameters of the event '{0}' cannot be ref, in or out, or have default values.");
    public static readonly DiagnosticDescriptor RaiseOutside = E(2147, "Only {0} can raise the event '{1}'; elsewhere it allows only '+=' and '-='.");
    public static readonly DiagnosticDescriptor CatchUnreachable = E(2148, "This catch is never reached: an earlier one of the same try catches every {0}.");
    public static readonly DiagnosticDescriptor RethrowOutsideCatch = E(2149, "'throw' without a value rethrows the exception being caught, so it can only be inside a catch.");
    public static readonly DiagnosticDescriptor LeaveCleanup = E(2150, "A {0} block cannot be left with '{1}': it runs while leaving, and must end where it ends.");
    public static readonly DiagnosticDescriptor NotCloseable = E(2151, "'using' needs a value whose type implements Closeable, and {0} does not.");
    public static readonly DiagnosticDescriptor ConstraintNotMet = E(2152, "{0} cannot be the {1} of '{2}', which needs {3}.");
    public static readonly DiagnosticDescriptor CannotDeduce = E(2153, "The type of {0} cannot be deduced from the arguments of '{1}': write the type arguments, as in '{1}<…>(…)'.");
    public static readonly DiagnosticDescriptor DeducedTypes = E(2154, "The arguments of '{1}' give {0} two types, {2} and {3}: convert one, or write the type arguments.");
    public static readonly DiagnosticDescriptor TypeArgumentCount = E(2155, "'{0}' takes {1} type arguments, not {2}.");
    public static readonly DiagnosticDescriptor NotGeneric = E(2156, "'{0}' is not generic, so it takes no type arguments.");
    public static readonly DiagnosticDescriptor EndlessGeneric = E(2157, "This makes '{0}' use itself with ever larger types, without end.");
    public static readonly DiagnosticDescriptor GenericVirtual = E(2158, "'{0}' cannot be generic: a method that is virtual, or of an interface, would need versions that no one has compiled.");
    public static readonly DiagnosticDescriptor InstanceError = E(2159, "'{0}' cannot be used with these types. {1}");
    public static readonly DiagnosticDescriptor UnknownTypeParameter = E(2160, "'{0}' is not a type parameter of '{1}'.");
    public static readonly DiagnosticDescriptor ConstraintInvalid = E(2161, "{0} cannot be a constraint of '{1}': {2}.");
    public static readonly DiagnosticDescriptor NoConstructorConstraint = E(2162, "'{0}()' needs the constraint '{0}: constructor()'.");
    public static readonly DiagnosticDescriptor NotReadonly = E(2163, "'{0}' must be a readonly fn, as it is in '{1}'.");
    public static readonly DiagnosticDescriptor TwoDefaults = E(2164, "'{0}' must write its own '{1}': both '{2}' and '{3}' bring one.");
    public static readonly DiagnosticDescriptor VariancePosition = E(2165, "'{0}' is '{1} {0}' in '{2}', so its values can only {3}, and here they {4}.");
    public static readonly DiagnosticDescriptor TwoInstances = E(2166, "'{0}' has both '{1}' and '{2}', and one converts to the other.");
    public static readonly DiagnosticDescriptor InvalidOperator = E(2167, "The operator '{0}' of '{1}' {2}.");
    public static readonly DiagnosticDescriptor InvalidConversion = E(2168, "The conversion from {0} to {1} cannot be declared: {2}.");
    public static readonly DiagnosticDescriptor InvalidEquality = E(2169, "The '{0}' of '{1}' must {2}.");
    public static readonly DiagnosticDescriptor EqualsWithoutHash = E(2170, "'{0}' has its own 'equals' and needs its own 'hash() -> int': two equal values must have the same hash, or maps and sets do not find them.");
    public static readonly DiagnosticDescriptor CannotExtend = E(2171, "'{0}' cannot be extended: {1}.");
    public static readonly DiagnosticDescriptor ExtensionMember = E(2172, "An extension cannot have {0}: it adds methods, computed properties, static functions and explicit conversions.");

    // Coroutines.
    public static readonly DiagnosticDescriptor CoroutineShape = E(2173, "'{0}' is a co fn, which cannot {1}.");
    public static readonly DiagnosticDescriptor YieldsWithoutCo = E(2174, "Only a co fn yields values: write 'co fn {0}'.");
    public static readonly DiagnosticDescriptor CoroutineMatch = E(2175, "'{0}' must be a {1}, as it is in '{2}'.");
    public static readonly DiagnosticDescriptor CoroutineCalled = E(2176, "'{0}' is a co fn, and only another co fn can call it: write 'start {0}(…)' to run it on its own.");
    public static readonly DiagnosticDescriptor GeneratorCall = E(2177, "'{0}' cannot be called here: {1}.");
    public static readonly DiagnosticDescriptor YieldOutsideGenerator = E(2178, "'yield' belongs in a generator, a co fn that says what it 'yields'.");
    public static readonly DiagnosticDescriptor WaitInCleanup = E(2179, "A {0} block cannot wait, so it cannot {1}.");
    public static readonly DiagnosticDescriptor StartNeedsCall = E(2180, "'start' runs a call of a co fn on its own, and this is not one.");
    public static readonly DiagnosticDescriptor StackOnlyAcrossWait = E(2181, "'{0}' is still used after this point, where the co fn stops and its caller goes on: a {1} cannot stay alive meanwhile.");
    public static readonly DiagnosticDescriptor WaitOutsideCoroutine = E(2182, "'{0}' waits, and only a co fn can: write 'co fn', and run it with 'start'.");
    public static readonly DiagnosticDescriptor CannotWaitFor = E(2183, "A value of type {0} is nothing to wait for: 'waitFor' takes an event or a coroutine, and 'waitAll' and 'waitAny', coroutines.");
    public static readonly DiagnosticDescriptor WaitArguments = E(2184, "'{0}' takes {1}.");
    public static readonly DiagnosticDescriptor PrivateToModule = E(2185, "'{1}' is private in module '{0}'.");
    public static readonly DiagnosticDescriptor ImportsItself = E(2186, "A module cannot import itself. 'module.' gives the names that a local hides.");
    public static readonly DiagnosticDescriptor ModuleNamesDifferInCase = E(2187, "Modules '{0}' and '{1}' differ only in upper and lower case, which some systems do not tell apart.");
    public static readonly DiagnosticDescriptor InvalidModuleName = E(2188, "'{0}' cannot be the name of a module: each folder and file name must be a valid name. Rename it, or write a 'module' line.");
    public static readonly DiagnosticDescriptor ModuleAsValue = E(2189, "'{0}' is a module, not a value.");
    public static readonly DiagnosticDescriptor MentionsHidden = E(2190, "'{0}' is {1} and mentions '{2}', which is {3}: whoever sees one must see the other.");
    public static readonly DiagnosticDescriptor OverrideVisibility = E(2191, "'{0}' must be {1}, as it is in '{2}'; without a word it already is.");
    public static readonly DiagnosticDescriptor ReferenceOutOfDate = E(2192, "The module '{0}' was compiled with other versions of those it imports: {1} Compile it again.");
    public static readonly DiagnosticDescriptor InternalToPackage = E(2194, "'{1}' is internal to the package of '{0}'.");
    public static readonly DiagnosticDescriptor CycleWithReference = E(2193, "'{0}' and the module '{1}', compiled before, import each other: compile them together.");
    public static readonly DiagnosticDescriptor NotAnAttribute = E(2195, "'{0}' is not an attribute: attributes are classes that implement Attribute, neither abstract nor generic.");
    public static readonly DiagnosticDescriptor AttributeNotHere = E(2196, "[{0}] cannot go on {1}: it goes on {2}.");
    public static readonly DiagnosticDescriptor AttributeTwice = E(2197, "[{0}] is here twice, and it is not one that can repeat.");
    public static readonly DiagnosticDescriptor AttributeArgument = E(2198, "The arguments of an attribute are kept as data: write a constant, a string, a case of an enum, a type, or a list of them.");
    public static readonly DiagnosticDescriptor AttributeArguments = E(2199, "[{0}] takes {1}.");
    public static readonly DiagnosticDescriptor UnknownWarning = E(2200, "There is no warning named '{0}'.");
    public static readonly DiagnosticDescriptor UnknownTarget = E(2201, "'{0}' is not something that an attribute can go on: {1}.");
    public static readonly DiagnosticDescriptor HostImportsScript = E(2202, "A host module can only import other host modules, and '{0}' is not one.");
    public static readonly DiagnosticDescriptor CastToConst = E(2203, "An object does not say whether others can change it, so a cast or a test cannot give {0}.");
    public static readonly DiagnosticDescriptor CannotFreeze = E(2204, "A {0} cannot be frozen: it only makes sense while it can change.");

    // Flow.
    public static readonly DiagnosticDescriptor ReadBeforeAssigned = E(3001, "'{0}' is read before it has a value on some path.");
    public static readonly DiagnosticDescriptor LetAssignedTwice = E(3002, "'{0}' is a let and may already have a value here.");
    public static readonly DiagnosticDescriptor MissingReturn = E(3003, "Not every path of '{0}' returns a value.");
    public static readonly DiagnosticDescriptor OutNotAssigned = E(3004, "The out parameter '{0}' may have no value where '{1}' returns.");
    public static readonly DiagnosticDescriptor FieldNotAssigned = E(3005, "A constructor of '{0}' may end without a value for '{1}'.");

    // Constants.
    public static readonly DiagnosticDescriptor NotConstant = E(4001, "The value of a constant must be known while compiling.");
    public static readonly DiagnosticDescriptor ConstantCycle = E(4002, "The value of '{0}' depends on itself.");
    public static readonly DiagnosticDescriptor ConstantDivisionByZero = E(4003, "This division by zero would throw when it runs.");
    public static readonly DiagnosticDescriptor ConstantOverflow = E(4004, "This operation overflows {0}, and would throw when it runs.");
    public static readonly DiagnosticDescriptor InitialValueCycle = E(4005, "An initial value depends on itself: {0}.");

    // Warnings.
    public static readonly DiagnosticDescriptor DocCommentWithoutDeclaration = W(9001, "doc-comment", "This /// comment is not followed by a declaration.");
    public static readonly DiagnosticDescriptor UnreachableCode = W(9002, "unreachable-code", "This code is never reached.");
    public static readonly DiagnosticDescriptor ValueNotUsed = W(9003, "unused-value", "The value of this expression is not used.");
    public static readonly DiagnosticDescriptor WeakOfNew = W(9005, "weak-of-new", "Nothing else refers to the new object stored in weak '{0}', so it is freed at once and '{0}' becomes null.");
    public static readonly DiagnosticDescriptor ClosureCycle = W(9006, "closure-cycle", "The lambda keeps 'this' alive and is stored in it, so the object is never freed: capture it with [weak this].");
    public static readonly DiagnosticDescriptor ImplicitThrows = W(9008, "implicit-throws", "An implicit conversion should not fail, since nothing in the code that uses it shows it: make it explicit, 'operator {0}'.");
    public static readonly DiagnosticDescriptor ImplicitCreates = W(9009, "implicit-creates", "This implicit conversion creates a {0}, a cost that nothing shows where it is used.");
    public static readonly DiagnosticDescriptor EqualityOverload = W(9010, "equality-overload", "This 'equals' of '{0}' is another overload, which '==' between two values of type '{1}' does not use: override 'equals(other: {1})' and check the class of 'other' in it.");
    public static readonly DiagnosticDescriptor ExtensionHidden = W(9011, "hidden-extension", "'{0}' has its own member '{1}', which is used instead of this one.");
    public static readonly DiagnosticDescriptor ValueBoxed = W(9007, "boxing", "This copies a {0} to a new object, since {1} is a reference. A generic function takes it without one; 'as! {1}' says that the copy is meant.");
    public static readonly DiagnosticDescriptor NeverEqual = W(9012, "never-equal", "A value of type {0} is never equal to one of type {1}{2}.");
    public static readonly DiagnosticDescriptor UnusedImport = W(9013, "unused-import", "'{0}' is imported but not used.");
    public static readonly DiagnosticDescriptor LetOfNarrowable = W(9004, "needless-let", "'{0}' is a local or a parameter, which a check narrows by itself: write '{0} != null' instead of a new name.");
    public static readonly DiagnosticDescriptor Obsolete = W(9014, "obsolete", "'{0}' is obsolete{1}");
    public static readonly DiagnosticDescriptor MustUse = W(9015, "must-use", "The result of '{0}' must be used.");

    /// <summary>Every descriptor, ordered by code.</summary>
    public static IReadOnlyList<DiagnosticDescriptor> All { get; } =
    [
        InvalidCharacter, UnterminatedComment, UnterminatedString, UnterminatedCharacter, InvalidEscape,
        HexEscapeTooLarge, InvalidUnicodeEscape, CharacterLiteralLength, NonAsciiInByteLiteral, LeadingZero,
        MisplacedSeparator, InvalidDigit, MissingDigits, UnknownSuffix, CStyleSuffix, IntegerSuffixOnFloat,
        NumberTooLarge, UppercasePrefix, MissingExponent, UnterminatedRawString, RawStringStart,
        RawStringIndentation, UnterminatedEscapedName, UnterminatedInterpolation, LoneClosingBrace, FloatTooLarge,
        InvalidEscapedName,
        ExpectedFound, ExpectedEndOfStatement, ExpectedExpression, ExpectedType, ExpectedDeclaration,
        ChainedComparison, AssignmentAsCondition, NestingTooDeep, ExpectedPattern, IfExpressionNeedsElse,
        ArrowBodyOnNextLine, ExpectedMember, ModuleNotFirst, ImportAfterDeclaration, UnderscoreAsName, ModuleAttributePlace,
        NotSupportedYet, LooseStatement, UndefinedName, DuplicateDeclaration, DuplicateOverload, LocalHidesLocal,
        NotAType, CannotConvert, NoExplicitConversion, BinaryOperatorTypes, MixedIntegerTypes, UnaryOperatorType,
        ConditionNotBool, NumberDoesNotFit, NotAssignable, AssignToConstant, AssignToParameter, AssignToLetGlobal,
        NotAFunction, ArgumentCount, NoMatchingOverload, AmbiguousCall, UnknownNamedArgument, ArgumentGivenTwice,
        MissingArgument, PositionalAfterNamed, ReturnValueInVoid, ReturnNeedsValue, JumpOutsideLoop,
        UnknownLoopLabel, DuplicateLoopLabel, GlobalNeedsType, VariableNeedsTypeOrValue, ExpressionHasNoValue,
        ModifierNotValid, FunctionNeedsBody, DuplicateParameter, RangeEndsType, TypeNotValid,
        IncrementLet, StructContainsItself, NoMember, PrivateMember, AssignToLetField, ChangeReadonlyValue,
        PrivateFieldNeedsConstructor, TupleLength, ArgumentModifier, NotAPlace, ThisOutsideMember, WithNeedsStruct,
        WithLetField, StaticThroughValue, InstanceThroughType, BranchTypes, BranchNeedsValue,
        DuplicateMember, NotDestructurable, MatchNotExhaustive, MatchNeedsWildcard, UnreachableCase, PatternType,
        UnknownCase, CaseDataCount, CaseHasNoData, OrPatternNames, PatternNameTwice, DuplicateEnumValue,
        EnumValueRange, EnumBaseType, EnumDataNumbers, EnumMember, CaseNeedsData, FlagsOnly,
        ImplicitMemberNeedsType, FlagsWithData,
        NullableOfNullable, NullNeedsType, MaybeNull, ClassNeedsConstructor, IdentityOfValues, LetElseMustLeave, NeverNull,
        InvalidBase, InheritanceCycle, NothingToOverride, OverrideSealed, HidesParentMethod, AbstractInConcreteClass,
        AbstractNotImplemented, CannotConstruct, InterfaceNotImplemented, InterfaceMember, SuperOutsideClass, SuperFirst,
        ParentOpen, ParentNeedsArguments, CastNeverSucceeds, SuperAbstract, OverrideReturnType, CastNeedsReference, DuplicateSuper,
        ProtectedMember, WeakNeedsNullableClass, PropertyWithoutGet, PropertyWithoutSet, IndexerNeedsBodies,
        PropertyValueNeedsStorage, NoIndexer, IndexCount, StaticConstructorTwice, StaticConstructorShape, NullInTuple, WeakByReference, SuperAlone, ArrayNeedsZero, BadArrayPosition, ArrayElementType, ListElementType, ListElementTypes, MapTypes, MapEntryTypes, RepeatedKey, LiteralShape, StackOnlyPlace, SpanEscapes, SpanReturn, ForRefCollection, FixedArrayLength, FixedArrayTooLarge, FixedIndexOutOfRange, FixedLiteralCount, ParamsParameter, ExternOutsideHost, ExternWithBody, UnknownModule, NotImportable, ImportedTwice, DuplicateModule, OverloadNeedsType,
        LambdaParameterCount, LambdaNeedsTypes, CannotCapture, AssignCaptured, EventInStruct, EventParameter, RaiseOutside, CatchUnreachable, RethrowOutsideCatch, LeaveCleanup, NotCloseable,
        ConstraintNotMet, CannotDeduce, DeducedTypes, TypeArgumentCount, NotGeneric, EndlessGeneric, GenericVirtual, InstanceError, UnknownTypeParameter, ConstraintInvalid, NoConstructorConstraint, NotReadonly, TwoDefaults, VariancePosition, TwoInstances, InvalidOperator, InvalidConversion, InvalidEquality, EqualsWithoutHash, CannotExtend, ExtensionMember,
        CoroutineShape, YieldsWithoutCo, CoroutineMatch, CoroutineCalled, GeneratorCall, YieldOutsideGenerator, WaitInCleanup, StartNeedsCall, StackOnlyAcrossWait, WaitOutsideCoroutine, CannotWaitFor, WaitArguments,
        PrivateToModule, ImportsItself, ModuleNamesDifferInCase, InvalidModuleName, ModuleAsValue, MentionsHidden, OverrideVisibility, ReferenceOutOfDate, CycleWithReference, InternalToPackage,
        NotAnAttribute, AttributeNotHere, AttributeTwice, AttributeArgument, AttributeArguments, UnknownWarning, UnknownTarget, HostImportsScript, CastToConst, CannotFreeze,
        ReadBeforeAssigned, LetAssignedTwice, MissingReturn, OutNotAssigned, FieldNotAssigned,
        NotConstant, ConstantCycle, ConstantDivisionByZero, ConstantOverflow, InitialValueCycle,
        DocCommentWithoutDeclaration, UnreachableCode, ValueNotUsed, LetOfNarrowable, WeakOfNew, ClosureCycle, ValueBoxed, ImplicitThrows, ImplicitCreates, EqualityOverload, ExtensionHidden, NeverEqual, UnusedImport, Obsolete, MustUse,
    ];
}

# Diagnostics

Every error and warning of the compiler, by code. This file is generated from `Codes.All` in `src/Thrud.Compiler/Diagnostics/Codes.cs`, and a test checks that it is up to date: change the list, then run the tests with `THRUD_WRITE_DOCS=1`. A code is never reused for another meaning.

`{0}` and `{1}` in a message are filled in with the details of each case. The name of a warning is what `[Suppress]` takes.

## Lexer

| Code | Severity | Message |
|---|---|---|
| TH0001 | error | The character '{0}' cannot appear here. |
| TH0002 | error | This block comment is never closed with */. |
| TH0003 | error | This string is never closed: it needs a " before the end of the line. |
| TH0004 | error | This character literal is never closed with '. |
| TH0005 | error | '\\{0}' is not an escape. The escapes are \\n \\r \\t \\0 \\\\ \\" \\', \\x with two hexadecimal digits and \\u{…}. |
| TH0006 | error | \\x only reaches \\x7F here, so that it is always a whole character. Use \\u{{0}} for this character. |
| TH0007 | error | \\u{…} needs 1 to 6 hexadecimal digits that name a Unicode scalar value. |
| TH0008 | error | A character literal holds exactly one character. |
| TH0009 | error | Byte literals only accept ASCII characters and escapes. |
| TH0010 | error | A number cannot start with 0 followed by a digit. Write {0}, or {1} for octal. |
| TH0011 | error | '_' separates digits: it goes only between two digits, or once before a suffix. |
| TH0012 | error | '{0}' is not a digit of a {1} number. |
| TH0013 | error | This number has no digits after its prefix. |
| TH0014 | error | '{0}' is not a suffix of a number. The suffixes are i8, i16, i32, i64, u8, u16, u32, u64, f32 and f64. |
| TH0015 | error | '{0}' is not a suffix in Thrud. {1} |
| TH0016 | error | A number with a point or an exponent cannot have the integer suffix '{0}'. |
| TH0017 | error | This number does not fit in {0}. |
| TH0018 | error | Number prefixes are lowercase: write '{0}'. |
| TH0019 | error | The exponent of this number has no digits. |
| TH0020 | error | This text is never closed with """. |
| TH0021 | error | The text of a """ literal starts on the line after the opening quotes. |
| TH0022 | error | This line has less indentation than the closing """. |
| TH0023 | error | A name between backticks needs a closing ` on the same line, and at least one character. |
| TH0024 | error | This { of an interpolated string is never closed with }. |
| TH0025 | error | A } in an interpolated string is written }}. |
| TH0026 | error | This number is too large for {0}. |
| TH0027 | error | '{0}' cannot be a name, even between backticks. |

## Parser

| Code | Severity | Message |
|---|---|---|
| TH1001 | error | Expected {0}, found {1}. |
| TH1002 | error | Expected the end of the statement: a new line or ';' before {0}. |
| TH1003 | error | Expected an expression, found {0}. |
| TH1004 | error | Expected a type, found {0}. |
| TH1005 | error | Expected a declaration, found {0}. |
| TH1006 | error | Comparisons cannot be chained. Write 'a < b && b < c'. |
| TH1007 | error | An assignment used as a condition needs parentheses, so that it is not mistaken for ==. |
| TH1008 | error | The code is nested too deeply. |
| TH1009 | error | Expected a pattern, found {0}. |
| TH1010 | error | An if that gives a value needs an else. |
| TH1011 | error | The statement after => must start on the same line. |
| TH1012 | error | Expected a member, found {0}. |
| TH1013 | error | The module line goes before the imports and declarations. |
| TH1014 | error | Imports go before the declarations. |
| TH1015 | error | '_' alone is not a name. |
| TH1016 | error | The attributes of the module are written [module: …], before its declarations. |

## Names and types

| Code | Severity | Message |
|---|---|---|
| TH2001 | error | {0} is not supported by the compiler yet. |
| TH2002 | error | A file holds only declarations: statements go inside functions. |
| TH2003 | error | '{0}' does not exist here. |
| TH2004 | error | '{0}' is already declared in this module. |
| TH2005 | error | '{0}' already has an overload with these parameter types. |
| TH2006 | error | '{0}' is already a local or a parameter here, and a local cannot hide another. |
| TH2007 | error | '{0}' is not a type. |
| TH2008 | error | A value of type {0} cannot be used as {1}. |
| TH2009 | error | There is no conversion from {0} to {1}. |
| TH2010 | error | '{0}' cannot be applied to {1} and {2}. |
| TH2011 | error | '{0}' cannot mix {1} and {2}: convert one of them, as in {3}(x). |
| TH2012 | error | '{0}' cannot be applied to {1}. |
| TH2013 | error | A condition is a bool, not {0}. |
| TH2014 | error | {0} does not fit in {1}. |
| TH2015 | error | This expression cannot be assigned: only variables, fields and tuples of them can. |
| TH2016 | error | '{0}' is a constant and cannot be assigned. |
| TH2017 | error | '{0}' is a parameter, and parameters cannot be assigned. |
| TH2018 | error | '{0}' is a let global: only its declaration gives it a value. |
| TH2019 | error | '{0}' is not a function. |
| TH2020 | error | '{0}' takes {1} arguments, not {2}. |
| TH2021 | error | No overload of '{0}' takes ({1}). |
| TH2022 | error | The call is ambiguous between {0} and {1}. |
| TH2023 | error | '{0}' has no parameter named '{1}'. |
| TH2024 | error | The parameter '{0}' is given twice. |
| TH2025 | error | No value is given for the parameter '{0}' of '{1}'. |
| TH2026 | error | Positional arguments go before the named ones. |
| TH2027 | error | '{0}' returns nothing, so this return cannot have a value. |
| TH2028 | error | '{0}' returns {1}, so this return needs a value. |
| TH2029 | error | '{0}' is only valid inside a loop. |
| TH2030 | error | No loop around this one is labeled '{0}'. |
| TH2031 | error | A loop around this one is already labeled '{0}'. |
| TH2032 | error | The type of a global can only be left out when its value is a literal: write ': type'. |
| TH2033 | error | '{0}' needs a type or an initial value. |
| TH2034 | error | This expression gives no value. |
| TH2035 | error | '{0}' cannot be used on this declaration. |
| TH2036 | error | '{0}' needs a body. |
| TH2037 | error | There is already a parameter named '{0}'. |
| TH2038 | error | The ends of a range are integers, not {0}. |
| TH2039 | error | {0} cannot be the type of a value. |
| TH2040 | error | '{0}' is a let, so it cannot be incremented or decremented. |
| TH2041 | error | '{0}' contains itself through '{1}', so its size would have no end. |
| TH2042 | error | {0} has no member named '{1}'. |
| TH2043 | error | '{0}' is private to '{1}'. |
| TH2044 | error | '{0}' is a let field: only a constructor of '{1}' gives it a value. |
| TH2045 | error | This value cannot change: it is a let, a parameter, a temporary or read-only, so {0}. |
| TH2046 | error | '{0}' is private and has no initial value, so '{1}' needs a written constructor. |
| TH2047 | error | This tuple has {0} elements, and {1} are expected. |
| TH2048 | error | The parameter '{0}' is {1}, so its argument is written {2}. |
| TH2049 | error | A {0} argument is a variable or a field that can change. |
| TH2050 | error | 'this' only exists inside the methods and constructors of a struct. |
| TH2051 | error | 'with' copies a struct or a tuple with names, not {0}. |
| TH2052 | error | '{0}' is a let field and '{1}' has a written constructor, so 'with' cannot change it. |
| TH2053 | error | '{0}' is static: reach it through the type, as in {1}.{0}. |
| TH2054 | error | '{0}' belongs to a value of '{1}', not to the type. |
| TH2055 | error | The branches give {0} and {1}, which have no common type. |
| TH2056 | error | This branch needs a value: end its block with an expression. |
| TH2057 | error | '{0}' already has a member named '{1}'. |
| TH2058 | error | Only a tuple can be destructured, not {0}. |
| TH2059 | error | The match does not cover {0}. |
| TH2060 | error | The match on {0} does not cover every value: end it with 'case _'. |
| TH2061 | error | This case can never be reached: the cases before it cover all its values. |
| TH2062 | error | This pattern cannot match a value of type {0}. |
| TH2063 | error | '{0}' has no case named '{1}'. |
| TH2064 | error | The case '{0}' has {1} values, but the pattern gives {2}. |
| TH2065 | error | The case '{0}' has no data. |
| TH2066 | error | Both sides of '\|' must give the same names with the same types, and '{0}' is not on every side or has another type. |
| TH2067 | error | The name '{0}' is given twice in this pattern. |
| TH2068 | error | The case '{0}' has the number {1}, like '{2}'. |
| TH2069 | error | '{0}' has no number written, and the one after the case before it does not fit in {1}, the type of the enum. |
| TH2070 | error | The type of an enum is an integer type, not {0}. |
| TH2071 | error | An enum with data has no numbers and no integer type. |
| TH2072 | error | An enum cannot have {0}. |
| TH2073 | error | The case '{0}' has data: give its values, as in {0}(…). |
| TH2074 | error | '{0}' combines the cases of an enum marked [Flags], and {1} is not. |
| TH2075 | error | '.{0}' takes its type from where it is used, and here there is none: write the type, as in Type.{0}. |
| TH2076 | error | A [Flags] enum cannot have data. |
| TH2077 | error | {0} is already nullable. |
| TH2078 | error | null alone does not give '{0}' a type: write it, as in '{0}: Type? = null'. |
| TH2079 | error | This {0} can be null here: check it first, or use ?., ?? or !. |
| TH2080 | error | '{0}' has no constructor, and its field '{1}' has no initial value. |
| TH2081 | error | '{0}' compares the identity of objects, and {1} is not a reference. |
| TH2082 | error | The block of let … else must leave: with return, break, continue, throw or panic(). |
| TH2083 | error | {0} is never null, so '{1}' has nothing to check. |
| TH2084 | error | '{0}' cannot be a base of '{1}': {2}. |
| TH2085 | error | '{0}' derives from itself. |
| TH2086 | error | '{0}' overrides nothing: no parent of '{1}' has a virtual method with these parameters. |
| TH2087 | error | '{0}' is sealed in '{1}', so it cannot be overridden. |
| TH2088 | error | '{0}' has the parameters of a method of '{1}': {2}. |
| TH2089 | error | '{0}' is abstract, so '{1}' must be an abstract class. |
| TH2090 | error | '{0}' must override '{1}', which is abstract. |
| TH2091 | error | '{0}' is {1}, so code cannot make one. |
| TH2092 | error | '{0}' does not implement '{1}' of '{2}'. |
| TH2093 | error | An interface cannot have {0}. |
| TH2094 | error | 'super' needs a class with a parent. |
| TH2095 | error | super(…) goes first in the header, because the constructor of '{0}' is closed. |
| TH2096 | error | The constructor of '{0}' is open ({1}): give '{2}' its value in the header, before super(…). |
| TH2097 | error | '{0}' has no constructor without parameters: call super(…) in the header. |
| TH2098 | error | A {0} is never a {1}. |
| TH2099 | error | '{0}' is abstract in '{1}', so super.{0} has nothing to reach. |
| TH2100 | error | '{0}' returns {1} in '{2}', and an override must return the same. |
| TH2101 | error | '{0}' works on references to objects, and {1} is not one. |
| TH2102 | error | super(…) appears once in the header. |
| TH2103 | error | '{0}' is protected: only '{1}' and the classes that derive from it can use it. |
| TH2104 | error | A weak '{0}' must be of a nullable class or interface type, such as 'Node?', since it becomes null when its object is gone: {1} is not one. |
| TH2105 | error | '{0}' has no get, so it cannot be read. |
| TH2106 | error | '{0}' has no set, so it cannot be assigned. |
| TH2107 | error | An indexer has no storage of its own, so its get and set need bodies and cannot use 'field'. |
| TH2108 | error | '{0}' has nowhere to keep an initial value: only an automatic property, or one whose accessors use 'field', has storage. |
| TH2109 | error | {0} has no indexer. |
| TH2110 | error | The indexer of {0} takes {1} index(es), not {2}. |
| TH2111 | error | '{0}' already has a static constructor. |
| TH2112 | error | A static constructor runs when the module is loaded, with nothing to receive: it cannot have {0}. |
| TH2113 | error | null alone gives no type to an element of a tuple: give the tuple its type, as in 'let t: (Node?, int) = (null, 1)'. |
| TH2114 | error | '{0}' is weak: a pointer to it would read and store strong references, so it cannot be passed as {1}. |
| TH2115 | error | 'super' reaches a member of the parent, as in 'super.name': it is not a value of its own. |
| TH2116 | error | {0} has no zero value to start an array of it with: give every element, or 'fill:'. |
| TH2117 | error | {0} is not a position of an array: positions are constants from 0, each once. |
| TH2118 | error | The type of the elements is unknown here: write it, as in Array<int>(n), or give the type of the array. |
| TH2119 | error | The type of the items is unknown here: write it, as in List<int>(), or give the type of the list. |
| TH2120 | error | The items give {0} and {1}, which have no common type: give the type of the list. |
| TH2121 | error | The types of the keys and values are unknown here: write them, as in Map<string, int>(), or give the type of the map. |
| TH2122 | error | The {0} give {1} and {2}, which have no common type: give the type of the map. |
| TH2123 | error | The key {0} is already in this literal. |
| TH2124 | error | {0} is not written with this literal: {1}. |
| TH2125 | error | {0} can only be the type of a local, a parameter or a result. |
| TH2126 | error | This value cannot be assigned to '{0}': the memory its spans point to lives less than the variable. |
| TH2127 | error | A function can only return a span, or a stack struct with spans, made from its stack-only parameters. |
| TH2128 | error | for ref needs an array, a list, a fixed array or a span, not {0}. |
| TH2129 | error | The length of a fixed array must be a constant integer of at least 1. |
| TH2130 | error | {0} is too large: a fixed array can take at most {1} registers, and this one takes {2}. |
| TH2131 | error | {0} is not an index of {1}, whose indexes go from 0 to {2}. |
| TH2132 | error | {0} needs exactly {1} elements, and this literal has {2}. |
| TH2133 | error | A params parameter must be the last one, of type Span<T>, without a default value. |
| TH2134 | error | 'extern' is only valid in a host module, one that the host registers. |
| TH2135 | error | '{0}' is extern: the host implements it, so it has no body. |
| TH2136 | error | There is no module '{0}' to import. |
| TH2137 | error | Module '{0}' has no '{1}' that another module can use. |
| TH2138 | error | '{0}' is imported twice. |
| TH2139 | error | Two modules are named '{0}'. |
| TH2140 | error | '{0}' has several overloads and {1}: the function type expected where it is used chooses one. |
| TH2141 | error | The lambda takes {0} parameters, but {1} takes {2}. |
| TH2142 | error | The type of '{0}' is not known: write it, as in '({0}: int) => …', or use the lambda where a function type is expected. |
| TH2143 | error | A lambda cannot capture '{0}': {1}. |
| TH2144 | error | '{0}' is a let that the lambda captured, a copy taken when the lambda was made, so it cannot be assigned here. |
| TH2145 | error | The event '{0}' of the struct {1} must be static: a copy of a struct would copy its subscribers. |
| TH2146 | error | The parameters of the event '{0}' cannot be ref, in or out, or have default values. |
| TH2147 | error | Only {0} can raise the event '{1}'; elsewhere it allows only '+=' and '-='. |
| TH2148 | error | This catch is never reached: an earlier one of the same try catches every {0}. |
| TH2149 | error | 'throw' without a value rethrows the exception being caught, so it can only be inside a catch. |
| TH2150 | error | A {0} block cannot be left with '{1}': it runs while leaving, and must end where it ends. |
| TH2151 | error | 'using' needs a value whose type implements Closeable, and {0} does not. |
| TH2152 | error | {0} cannot be the {1} of '{2}', which needs {3}. |
| TH2153 | error | The type of {0} cannot be deduced from the arguments of '{1}': write the type arguments, as in '{1}<…>(…)'. |
| TH2154 | error | The arguments of '{1}' give {0} two types, {2} and {3}: convert one, or write the type arguments. |
| TH2155 | error | '{0}' takes {1} type arguments, not {2}. |
| TH2156 | error | '{0}' is not generic, so it takes no type arguments. |
| TH2157 | error | This makes '{0}' use itself with ever larger types, without end. |
| TH2158 | error | '{0}' cannot be generic: a method that is virtual, or of an interface, would need versions that no one has compiled. |
| TH2159 | error | '{0}' cannot be used with these types. {1} |
| TH2160 | error | '{0}' is not a type parameter of '{1}'. |
| TH2161 | error | {0} cannot be a constraint of '{1}': {2}. |
| TH2162 | error | '{0}()' needs the constraint '{0}: constructor()'. |
| TH2163 | error | '{0}' must be a readonly fn, as it is in '{1}'. |
| TH2164 | error | '{0}' must write its own '{1}': both '{2}' and '{3}' bring one. |
| TH2165 | error | '{0}' is '{1} {0}' in '{2}', so its values can only {3}, and here they {4}. |
| TH2166 | error | '{0}' has both '{1}' and '{2}', and one converts to the other. |
| TH2167 | error | The operator '{0}' of '{1}' {2}. |
| TH2168 | error | The conversion from {0} to {1} cannot be declared: {2}. |
| TH2169 | error | The '{0}' of '{1}' must {2}. |
| TH2170 | error | '{0}' has its own 'equals' and needs its own 'hash() -> int': two equal values must have the same hash, or maps and sets do not find them. |
| TH2171 | error | '{0}' cannot be extended: {1}. |
| TH2172 | error | An extension cannot have {0}: it adds methods, computed properties, static functions and explicit conversions. |
| TH2173 | error | '{0}' is a co fn, which cannot {1}. |
| TH2174 | error | Only a co fn yields values: write 'co fn {0}'. |
| TH2175 | error | '{0}' must be a {1}, as it is in '{2}'. |
| TH2176 | error | '{0}' is a co fn, and only another co fn can call it: write 'start {0}(…)' to run it on its own. |
| TH2177 | error | '{0}' cannot be called here: {1}. |
| TH2178 | error | 'yield' belongs in a generator, a co fn that says what it 'yields'. |
| TH2179 | error | A {0} block cannot wait, so it cannot {1}. |
| TH2180 | error | 'start' runs a call of a co fn on its own, and this is not one. |
| TH2181 | error | '{0}' is still used after this point, where the co fn stops and its caller goes on: a {1} cannot stay alive meanwhile. |
| TH2182 | error | '{0}' waits, and only a co fn can: write 'co fn', and run it with 'start'. |
| TH2183 | error | A value of type {0} is nothing to wait for: 'waitFor' takes an event or a coroutine, and 'waitAll' and 'waitAny', coroutines. |
| TH2184 | error | '{0}' takes {1}. |
| TH2185 | error | '{1}' is private in module '{0}'. |
| TH2186 | error | A module cannot import itself. 'module.' gives the names that a local hides. |
| TH2187 | error | Modules '{0}' and '{1}' differ only in upper and lower case, which some systems do not tell apart. |
| TH2188 | error | '{0}' cannot be the name of a module: each folder and file name must be a valid name. Rename it, or write a 'module' line. |
| TH2189 | error | '{0}' is a module, not a value. |
| TH2190 | error | '{0}' is {1} and mentions '{2}', which is {3}: whoever sees one must see the other. |
| TH2191 | error | '{0}' must be {1}, as it is in '{2}'; without a word it already is. |
| TH2192 | error | The module '{0}' was compiled with other versions of those it imports: {1} Compile it again. |
| TH2193 | error | '{0}' and the module '{1}', compiled before, import each other: compile them together. |
| TH2194 | error | '{1}' is internal to the package of '{0}'. |
| TH2195 | error | '{0}' is not an attribute: attributes are classes that implement Attribute, neither abstract nor generic. |
| TH2196 | error | [{0}] cannot go on {1}: it goes on {2}. |
| TH2197 | error | [{0}] is here twice, and it is not one that can repeat. |
| TH2198 | error | The arguments of an attribute are kept as data: write a constant, a string, a case of an enum, a type, or a list of them. |
| TH2199 | error | [{0}] takes {1}. |
| TH2200 | error | There is no warning named '{0}'. |
| TH2201 | error | '{0}' is not something that an attribute can go on: {1}. |
| TH2202 | error | A host module can only import other host modules, and '{0}' is not one. |
| TH2203 | error | An object does not say whether others can change it, so a cast or a test cannot give {0}. |
| TH2204 | error | A {0} cannot be frozen: it only makes sense while it can change. |

## Flow

| Code | Severity | Message |
|---|---|---|
| TH3001 | error | '{0}' is read before it has a value on some path. |
| TH3002 | error | '{0}' is a let and may already have a value here. |
| TH3003 | error | Not every path of '{0}' returns a value. |
| TH3004 | error | The out parameter '{0}' may have no value where '{1}' returns. |
| TH3005 | error | A constructor of '{0}' may end without a value for '{1}'. |

## Constants

| Code | Severity | Message |
|---|---|---|
| TH4001 | error | The value of a constant must be known while compiling. |
| TH4002 | error | The value of '{0}' depends on itself. |
| TH4003 | error | This division by zero would throw when it runs. |
| TH4004 | error | This operation overflows {0}, and would throw when it runs. |
| TH4005 | error | An initial value depends on itself: {0}. |

## Warnings

| Code | Name | Message |
|---|---|---|
| TH9001 | `doc-comment` | This /// comment is not followed by a declaration. |
| TH9002 | `unreachable-code` | This code is never reached. |
| TH9003 | `unused-value` | The value of this expression is not used. |
| TH9004 | `needless-let` | '{0}' is a local or a parameter, which a check narrows by itself: write '{0} != null' instead of a new name. |
| TH9005 | `weak-of-new` | Nothing else refers to the new object stored in weak '{0}', so it is freed at once and '{0}' becomes null. |
| TH9006 | `closure-cycle` | The lambda keeps 'this' alive and is stored in it, so the object is never freed: capture it with [weak this]. |
| TH9007 | `boxing` | This copies a {0} to a new object, since {1} is a reference. A generic function takes it without one; 'as! {1}' says that the copy is meant. |
| TH9008 | `implicit-throws` | An implicit conversion should not fail, since nothing in the code that uses it shows it: make it explicit, 'operator {0}'. |
| TH9009 | `implicit-creates` | This implicit conversion creates a {0}, a cost that nothing shows where it is used. |
| TH9010 | `equality-overload` | This 'equals' of '{0}' is another overload, which '==' between two values of type '{1}' does not use: override 'equals(other: {1})' and check the class of 'other' in it. |
| TH9011 | `hidden-extension` | '{0}' has its own member '{1}', which is used instead of this one. |
| TH9012 | `never-equal` | A value of type {0} is never equal to one of type {1}{2}. |
| TH9013 | `unused-import` | '{0}' is imported but not used. |
| TH9014 | `obsolete` | '{0}' is obsolete{1} |
| TH9015 | `must-use` | The result of '{0}' must be used. |

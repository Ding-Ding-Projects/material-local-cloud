using System.Text;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

/// <summary>Tokenizer and recursive-descent parser for condition, filter, key condition, projection and update expressions.</summary>
internal sealed class ExpressionParser
{
    private enum Kind { Ident, Hash, Colon, Number, Symbol, End }
    private readonly record struct Token(Kind Kind, string Text, int Position);

    public const int MaxLength = 4096;
    private const int MaxOperators = 300;
    private const int MaxDepth = 60;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "ABORT","ABSOLUTE","ACTION","ADD","AFTER","AGENT","AGGREGATE","ALL","ALLOCATE","ALTER","ANALYZE","AND","ANY","ARCHIVE","ARE","ARRAY","AS","ASC","ASCII","ASENSITIVE","ASSERTION","ASYMMETRIC","AT","ATOMIC","ATTACH","ATTRIBUTE","AUTH","AUTHORIZATION","AUTHORIZE","AUTO","AVG","BACK","BACKUP","BASE","BATCH","BEFORE","BEGIN","BETWEEN","BIGINT","BINARY","BIT","BLOB","BLOCK","BOOLEAN","BOTH","BREADTH","BUCKET","BULK","BY","BYTE","CALL","CALLED","CALLING","CAPACITY","CASCADE","CASCADED","CASE","CAST","CATALOG","CHAR","CHARACTER","CHECK","CLASS","CLOB","CLOSE","CLUSTER","CLUSTERED","CLUSTERING","CLUSTERS","COALESCE","COLLATE","COLLATION","COLLECTION","COLUMN","COLUMNS","COMBINE","COMMENT","COMMIT","COMPACT","COMPILE","COMPRESS","CONDITION","CONFLICT","CONNECT","CONNECTION","CONSISTENCY","CONSISTENT","CONSTRAINT","CONSTRAINTS","CONSTRUCTOR","CONSUMED","CONTINUE","CONVERT","COPY","CORRESPONDING","COUNT","COUNTER","CREATE","CROSS","CUBE","CURRENT","CURSOR","CYCLE","DATA","DATABASE","DATE","DATETIME","DAY","DEALLOCATE","DEC","DECIMAL","DECLARE","DEFAULT","DEFERRABLE","DEFERRED","DEFINE","DEFINED","DEFINITION","DELETE","DELIMITED","DEPTH","DEREF","DESC","DESCRIBE","DESCRIPTOR","DETACH","DETERMINISTIC","DIAGNOSTICS","DIRECTORIES","DISABLE","DISCONNECT","DISTINCT","DISTRIBUTE","DO","DOMAIN","DOUBLE","DROP","DUMP","DURATION","DYNAMIC","EACH","ELEMENT","ELSE","ELSEIF","EMPTY","ENABLE","END","EQUAL","EQUALS","ERROR","ESCAPE","ESCAPED","EVAL","EVALUATE","EXCEEDED","EXCEPT","EXCEPTION","EXCEPTIONS","EXCLUSIVE","EXEC","EXECUTE","EXISTS","EXIT","EXPLAIN","EXPLODE","EXPORT","EXPRESSION","EXTENDED","EXTERNAL","EXTRACT","FAIL","FALSE","FAMILY","FETCH","FIELDS","FILE","FILTER","FILTERING","FINAL","FINISH","FIRST","FIXED","FLATTERN","FLOAT","FOR","FORCE","FOREIGN","FORMAT","FORWARD","FOUND","FREE","FROM","FULL","FUNCTION","FUNCTIONS","GENERAL","GENERATE","GET","GLOB","GLOBAL","GO","GOTO","GRANT","GREATER","GROUP","GROUPING","HANDLER","HASH","HAVE","HAVING","HEAP","HIDDEN","HOLD","HOUR","IDENTIFIED","IDENTITY","IF","IGNORE","IMMEDIATE","IMPORT","IN","INCLUDING","INCLUSIVE","INCREMENT","INCREMENTAL","INDEX","INDEXED","INDEXES","INDICATOR","INFINITE","INITIALLY","INLINE","INNER","INNTER","INOUT","INPUT","INSENSITIVE","INSERT","INSTEAD","INT","INTEGER","INTERSECT","INTERVAL","INTO","INVALIDATE","IS","ISOLATION","ITEM","ITEMS","ITERATE","JOIN","KEY","KEYS","LAG","LANGUAGE","LARGE","LAST","LATERAL","LEAD","LEADING","LEAVE","LEFT","LENGTH","LESS","LEVEL","LIKE","LIMIT","LIMITED","LINES","LIST","LOAD","LOCAL","LOCALTIME","LOCALTIMESTAMP","LOCATION","LOCATOR","LOCK","LOCKS","LOG","LOGED","LONG","LOOP","LOWER","MAP","MATCH","MATERIALIZED","MAX","MAXLEN","MEMBER","MERGE","METHOD","METRICS","MIN","MINUS","MINUTE","MISSING","MOD","MODE","MODIFIES","MODIFY","MODULE","MONTH","MULTI","MULTISET","NAME","NAMES","NATIONAL","NATURAL","NCHAR","NCLOB","NEW","NEXT","NO","NONE","NOT","NULL","NULLIF","NUMBER","NUMERIC","OBJECT","OF","OFFLINE","OFFSET","OLD","ON","ONLINE","ONLY","OPAQUE","OPEN","OPERATOR","OPTION","OR","ORDER","ORDINALITY","OTHER","OTHERS","OUT","OUTER","OUTPUT","OVER","OVERLAPS","OVERRIDE","OWNER","PAD","PARALLEL","PARAMETER","PARAMETERS","PARTIAL","PARTITION","PARTITIONED","PARTITIONS","PATH","PERCENT","PERCENTILE","PERMISSION","PERMISSIONS","PIPE","PIPELINED","PLAN","POOL","POSITION","PRECISION","PREPARE","PRESERVE","PRIMARY","PRIOR","PRIVATE","PRIVILEGES","PROCEDURE","PROCESSED","PROJECT","PROJECTION","PROPERTY","PROVISIONING","PUBLIC","PUT","QUERY","QUIT","QUORUM","RAISE","RANDOM","RANGE","RANK","RAW","READ","READS","REAL","REBUILD","RECORD","RECURSIVE","REDUCE","REF","REFERENCE","REFERENCES","REFERENCING","REGEXP","REGION","REINDEX","RELATIVE","RELEASE","REMAINDER","RENAME","REPEAT","REPLACE","REQUEST","RESET","RESIGNAL","RESOURCE","RESPONSE","RESTORE","RESTRICT","RESULT","RETURN","RETURNING","RETURNS","REVERSE","REVOKE","RIGHT","ROLE","ROLES","ROLLBACK","ROLLUP","ROUTINE","ROW","ROWS","RULE","RULES","SAMPLE","SATISFIES","SAVE","SAVEPOINT","SCAN","SCHEMA","SCOPE","SCROLL","SEARCH","SECOND","SECTION","SEGMENT","SEGMENTS","SELECT","SELF","SEMI","SENSITIVE","SEPARATE","SEQUENCE","SERIALIZABLE","SESSION","SET","SETS","SHARD","SHARE","SHARED","SHORT","SHOW","SIGNAL","SIMILAR","SIZE","SKEWED","SMALLINT","SNAPSHOT","SOME","SOURCE","SPACE","SPACES","SPARSE","SPECIFIC","SPECIFICTYPE","SPLIT","SQL","SQLCODE","SQLERROR","SQLEXCEPTION","SQLSTATE","SQLWARNING","START","STATE","STATIC","STATUS","STORAGE","STORE","STORED","STREAM","STRING","STRUCT","STYLE","SUB","SUBMULTISET","SUBPARTITION","SUBSTRING","SUBTYPE","SUM","SUPER","SYMMETRIC","SYNONYM","SYSTEM","TABLE","TABLESAMPLE","TEMP","TEMPORARY","TERMINATED","TEXT","THAN","THEN","THROUGHPUT","TIME","TIMESTAMP","TIMEZONE","TINYINT","TO","TOKEN","TOTAL","TOUCH","TRAILING","TRANSACTION","TRANSFORM","TRANSLATE","TRANSLATION","TREAT","TRIGGER","TRIM","TRUE","TRUNCATE","TTL","TUPLE","TYPE","UNDER","UNDO","UNION","UNIQUE","UNIT","UNKNOWN","UNLOGGED","UNNEST","UNPROCESSED","UNSIGNED","UNTIL","UPDATE","UPPER","URL","USAGE","USE","USER","USERS","USING","UUID","VACUUM","VALUE","VALUED","VALUES","VARCHAR","VARIABLE","VARIANCE","VARINT","VARYING","VIEW","VIEWS","VIRTUAL","VOID","WAIT","WAITING","WAKE","WARNING","WHEN","WHENEVER","WHERE","WHILE","WINDOW","WITH","WITHIN","WITHOUT","WORK","WRAPPED","WRITE","YEAR","ZONE",
    };

    public static bool IsReserved(string word) => Reserved.Contains(word);

    private static readonly HashSet<string> BooleanFunctions = new(StringComparer.Ordinal) { "attribute_exists", "attribute_not_exists", "attribute_type", "begins_with", "contains" };
    private static readonly Dictionary<string, int> Arity = new(StringComparer.Ordinal)
    {
        ["attribute_exists"] = 1, ["attribute_not_exists"] = 1, ["attribute_type"] = 2, ["begins_with"] = 2, ["contains"] = 2, ["size"] = 1, ["if_not_exists"] = 2, ["list_append"] = 2,
    };

    private readonly List<Token> _tokens;
    private readonly string _text;
    private readonly string _what;
    private readonly ExprContext _context;
    private readonly bool _forUpdate;
    private int _index;
    private int _depth;
    private int _operators;

    private ExpressionParser(string text, ExprContext context, string what, bool forUpdate)
    {
        if (text.Length == 0) throw AwsException.Invalid($"Invalid {what}: The expression can not be empty;");
        if (Encoding.UTF8.GetByteCount(text) > MaxLength) throw AwsException.Invalid($"Invalid {what}: Expression size has exceeded the maximum allowed size; expression size: {Encoding.UTF8.GetByteCount(text)}");
        _text = text;
        _what = what;
        _context = context;
        _forUpdate = forUpdate;
        context.MarkUsed();
        _tokens = Tokenize(text, what);
    }

    public static Node Condition(string text, ExprContext context, string what)
    {
        var p = new ExpressionParser(text, context, what, false);
        var node = p.ParseOr();
        p.ExpectEnd();
        return node;
    }

    public static List<PathNode> Projection(string text, ExprContext context)
    {
        var p = new ExpressionParser(text, context, "ProjectionExpression", false);
        var paths = new List<PathNode> { p.ParsePath() };
        while (p.Accept(",")) paths.Add(p.ParsePath());
        p.ExpectEnd();
        for (var a = 0; a < paths.Count; a++)
            for (var b = a + 1; b < paths.Count; b++)
                if (UpdateEngine.Overlap(paths[a], paths[b]) is { } problem)
                    throw AwsException.Invalid($"Invalid ProjectionExpression: Two document paths {(problem == "overlap" ? "overlap with each other; must remove or rewrite one of these paths" : "conflict with each other; must remove or rewrite one of these paths")}; path one: [{paths[a]}], path two: [{paths[b]}]");
        return paths;
    }

    public static UpdateExpr Update(string text, ExprContext context)
    {
        var p = new ExpressionParser(text, context, "UpdateExpression", true);
        var actions = new List<UpdateAction>();
        var seen = new HashSet<UpdateKind>();
        while (p.Peek.Kind != Kind.End)
        {
            var word = p.Peek.Kind == Kind.Ident ? p.Peek.Text.ToUpperInvariant() : "";
            var kind = word switch { "SET" => UpdateKind.Set, "REMOVE" => UpdateKind.Remove, "ADD" => UpdateKind.Add, "DELETE" => UpdateKind.Delete, _ => throw p.Syntax(p.Peek) };
            if (!seen.Add(kind)) throw AwsException.Invalid($"Invalid UpdateExpression: The \"{word}\" section can only be used once in an update expression;");
            p._index++;
            do
            {
                var path = p.ParsePath();
                switch (kind)
                {
                    case UpdateKind.Set:
                        p.Expect("=");
                        actions.Add(new UpdateAction(kind, path, p.ParseSetValue()));
                        break;
                    case UpdateKind.Remove:
                        actions.Add(new UpdateAction(kind, path, null));
                        break;
                    default:
                        actions.Add(new UpdateAction(kind, path, p.ParseOperand()));
                        break;
                }
            } while (p.Accept(","));
        }
        if (actions.Count == 0) throw AwsException.Invalid("Invalid UpdateExpression: The expression can not be empty;");
        for (var a = 0; a < actions.Count; a++)
            for (var b = a + 1; b < actions.Count; b++)
                if (UpdateEngine.Overlap(actions[a].Path, actions[b].Path) is { } problem)
                    throw AwsException.Invalid($"Invalid UpdateExpression: Two document paths {(problem == "overlap" ? "overlap with each other; must remove or rewrite one of these paths" : "conflict with each other; must remove or rewrite one of these paths")}; path one: [{actions[a].Path}], path two: [{actions[b].Path}]");
        return new UpdateExpr(actions);
    }

    private static List<Token> Tokenize(string text, string what)
    {
        var tokens = new List<Token>();
        var i = 0;
        static bool Word(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
        while (i < text.Length)
        {
            var c = text[i];
            if (c is ' ' or '\t' or '\r' or '\n') { i++; continue; }
            var start = i;
            if (char.IsAsciiLetter(c) || c == '_')
            {
                while (i < text.Length && Word(text[i])) i++;
                tokens.Add(new Token(Kind.Ident, text[start..i], start));
            }
            else if (c is '#' or ':')
            {
                i++;
                while (i < text.Length && Word(text[i])) i++;
                if (i - start < 2) throw Error(what, text, start);
                tokens.Add(new Token(c == '#' ? Kind.Hash : Kind.Colon, text[start..i], start));
            }
            else if (char.IsAsciiDigit(c))
            {
                while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
                tokens.Add(new Token(Kind.Number, text[start..i], start));
            }
            else if (c is '<' && i + 1 < text.Length && text[i + 1] is '>' or '=') { i += 2; tokens.Add(new Token(Kind.Symbol, text[start..i], start)); }
            else if (c is '>' && i + 1 < text.Length && text[i + 1] == '=') { i += 2; tokens.Add(new Token(Kind.Symbol, ">=", start)); }
            else if (c is '=' or '<' or '>' or '(' or ')' or ',' or '.' or '[' or ']' or '+' or '-') { i++; tokens.Add(new Token(Kind.Symbol, c.ToString(), start)); }
            else throw Error(what, text, start);
        }
        tokens.Add(new Token(Kind.End, "", text.Length));
        return tokens;
    }

    private static AwsException Error(string what, string text, int position)
    {
        var token = position < text.Length ? text[position].ToString() : "<EOF>";
        return AwsException.Invalid($"Invalid {what}: Syntax error; token: \"{token}\", near: \"{text.Substring(position, Math.Min(20, text.Length - position))}\"");
    }

    private Token Peek => _tokens[_index];
    private AwsException Syntax(Token token) => token.Kind == Kind.End
        ? AwsException.Invalid($"Invalid {_what}: Syntax error; token: \"<EOF>\", near: \"{_text[Math.Max(0, _text.Length - 20)..]}\"")
        : Error(_what, _text, token.Position);

    private bool Accept(string symbol)
    {
        if (Peek.Kind == Kind.Symbol && Peek.Text == symbol) { _index++; return true; }
        return false;
    }

    private bool AcceptWord(string word)
    {
        if (Peek.Kind == Kind.Ident && string.Equals(Peek.Text, word, StringComparison.OrdinalIgnoreCase)) { _index++; return true; }
        return false;
    }

    private void Expect(string symbol)
    {
        if (!Accept(symbol)) throw Syntax(Peek);
    }

    private void ExpectEnd()
    {
        if (Peek.Kind != Kind.End) throw Syntax(Peek);
    }

    private void Operator()
    {
        if (++_operators > MaxOperators) throw AwsException.Invalid($"Invalid {_what}: Expression has too many operators; operator count: {_operators}");
    }

    private void Enter()
    {
        if (++_depth > MaxDepth) throw AwsException.Invalid($"Invalid {_what}: Expression is nested too deeply");
    }

    private Node ParseOr()
    {
        Enter();
        var left = ParseAnd();
        while (AcceptWord("OR")) { Operator(); left = new LogicNode(false, left, ParseAnd()); }
        _depth--;
        return left;
    }

    private Node ParseAnd()
    {
        var left = ParseNot();
        while (AcceptWord("AND")) { Operator(); left = new LogicNode(true, left, ParseNot()); }
        return left;
    }

    private Node ParseNot()
    {
        if (AcceptWord("NOT")) { Operator(); Enter(); var inner = ParseNot(); _depth--; return new NotNode(inner); }
        if (Accept("(")) { var inner = ParseOr(); Expect(")"); return inner; }
        return ParsePredicate();
    }

    private Node ParsePredicate()
    {
        var left = ParseOperand();
        if (Peek.Kind == Kind.Symbol && Peek.Text is "=" or "<>" or "<" or "<=" or ">" or ">=")
        {
            var op = Peek.Text;
            _index++;
            Operator();
            return new CmpNode(op, left, ParseOperand());
        }
        if (AcceptWord("BETWEEN"))
        {
            Operator();
            var low = ParseOperand();
            if (!AcceptWord("AND")) throw Syntax(Peek);
            return new BetweenNode(left, low, ParseOperand());
        }
        if (AcceptWord("IN"))
        {
            Operator();
            Expect("(");
            var options = new List<Node> { ParseOperand() };
            while (Accept(",")) options.Add(ParseOperand());
            Expect(")");
            if (options.Count > 100) throw AwsException.Invalid($"Invalid {_what}: The IN list has too many operands; operand count: {options.Count}");
            return new InNode(left, options);
        }
        if (left is FuncNode f && BooleanFunctions.Contains(f.Name)) return left;
        if (left is FuncNode size && size.Name == "size") throw AwsException.Invalid($"Invalid {_what}: The function is not allowed to be used this way in an expression; function: size");
        throw AwsException.Invalid($"Invalid {_what}: Syntax error; token: \"{(Peek.Kind == Kind.End ? "<EOF>" : Peek.Text)}\", near: \"{_text[Math.Min(Peek.Position, _text.Length)..]}\"");
    }

    private Node ParseSetValue()
    {
        var left = ParseOperand();
        if (Peek.Kind == Kind.Symbol && Peek.Text is "+" or "-")
        {
            var subtract = Peek.Text == "-";
            _index++;
            Operator();
            return new ArithNode(subtract, left, ParseOperand());
        }
        return left;
    }

    private Node ParseOperand()
    {
        var token = Peek;
        switch (token.Kind)
        {
            case Kind.Colon:
                _index++;
                return new ValueNode(_context.Value(token.Text, _what), token.Text);
            case Kind.Hash:
                return ParsePath();
            case Kind.Ident:
                if (_tokens[_index + 1] is { Kind: Kind.Symbol, Text: "(" }) return ParseFunction();
                return ParsePath();
            default:
                throw Syntax(token);
        }
    }

    private Node ParseFunction()
    {
        var name = Peek.Text;
        var token = Peek;
        _index += 2;
        var allowed = _forUpdate ? name is "if_not_exists" or "list_append" : name is not ("if_not_exists" or "list_append");
        if (!Arity.ContainsKey(name) || !allowed) throw AwsException.Invalid($"Invalid {_what}: Invalid function name; function: {name}");
        Operator();
        Enter();
        var args = new List<Node>();
        if (!Accept(")"))
        {
            do { args.Add(ParseOperand()); } while (Accept(","));
            Expect(")");
        }
        _depth--;
        if (args.Count != Arity[name]) throw AwsException.Invalid($"Invalid {_what}: Incorrect number of operands for operator or function; operator or function: {name}, number of operands: {args.Count}");
        var pathArg = name is "attribute_exists" or "attribute_not_exists" or "attribute_type" or "size" or "if_not_exists" or "contains";
        if (pathArg && args[0] is not PathNode)
            throw AwsException.Invalid($"Invalid {_what}: Operand type is not allowed for this function; function: {name}");
        if (name == "attribute_type")
        {
            if (args[1] is not ValueNode { Value.Type: DT.S } type || type.Value.Str is not ("S" or "SS" or "N" or "NS" or "B" or "BS" or "BOOL" or "NULL" or "L" or "M"))
                throw AwsException.Invalid("One or more parameter values were invalid: Invalid attribute type name found: " + (args[1] is ValueNode { Value.Type: DT.S } v ? v.Value.Str : "?"));
        }
        _ = token;
        return new FuncNode(name, args);
    }

    private PathNode ParsePath()
    {
        var parts = new List<PathPart>();
        parts.Add(new PathPart(ParseElement(), 0));
        while (true)
        {
            if (Accept("."))
            {
                parts.Add(new PathPart(ParseElement(), 0));
            }
            else if (Accept("["))
            {
                var number = Peek;
                if (number.Kind != Kind.Number || number.Text.Length > 9) throw Syntax(number);
                _index++;
                Expect("]");
                parts.Add(new PathPart(null, int.Parse(number.Text)));
            }
            else break;
            if (parts.Count > DValue.MaxNesting) throw AwsException.Invalid($"Invalid {_what}: Document path has too many nesting levels");
        }
        return new PathNode(parts);
    }

    private string ParseElement()
    {
        var token = Peek;
        switch (token.Kind)
        {
            case Kind.Hash:
                _index++;
                return _context.Name(token.Text, _what);
            case Kind.Ident:
                if (Reserved.Contains(token.Text)) throw AwsException.Invalid($"Invalid {_what}: Attribute name is a reserved keyword; reserved keyword: {token.Text}");
                _index++;
                return token.Text;
            default:
                throw Syntax(token);
        }
    }
}

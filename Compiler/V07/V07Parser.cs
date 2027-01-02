using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.V07;

/// <summary>
/// Deterministic recursive-descent parser for NopenScript.
/// Supports multi-word Turkish identifiers, apostrophe-separated roles, named and ordinal
/// parameters, prefix function calls, inner verbs, flexible tut, and explicit destroy (sil).
/// </summary>
public sealed class V07Parser
{
    private const int MaxDepth = 192;
    private readonly SourceText source;
    private readonly ImmutableArray<V07Token> tokens;
    private int index;
    private int depth;
    private int subscriptDepth;
    private readonly HashSet<string> objectTypes = new(StringComparer.Ordinal)
        { "nesne", "pencere", "tablo", "düğme", "konsol", "fiil", "tam", "tam sayı", "sayı",
          "ondalıklı sayı", "yazı", "liste", "byte", "karakter" };
    private int maxTypeWords = 2;

    private static bool IsOperator(V07TokenKind kind) => kind is >= V07TokenKind.KwOlustur and <= V07TokenKind.KwOzel;

    private bool IsFiil => Current.Kind == V07TokenKind.Identifier && Current.Canonical == "fiil";
    private static bool IsName(V07TokenKind kind) => kind is V07TokenKind.Identifier or V07TokenKind.MacroName;

    private V07Parser(SourceText source, ImmutableArray<V07Token> tokens)
    {
        this.source = source;
        this.tokens = tokens;
    }

    public static V07Program Parse(SourceText source, NstTable? table = null)
    {
        var tokens = V07Lexer.Lex(source, table);
        return Parse(source, tokens);
    }

    public static V07Program Parse(SourceText source, ImmutableArray<V07Token> tokens) => Parse(source, tokens, []);

    internal static V07Program Parse(SourceText source, ImmutableArray<V07Token> tokens, IEnumerable<string> templateNames)
    {
        var parser = new V07Parser(source, tokens);
        foreach (var name in templateNames)
            parser.RegisterType(name);
        return parser.ParseProgram();
    }

    private V07Token Current => tokens[index];
    private V07Token Peek(int offset) => index + offset < tokens.Length ? tokens[index + offset] : tokens[^1];
    private bool AtEnd => Current.Kind == V07TokenKind.EndOfFile;

    private V07Token Advance()
    {
        var tok = Current;
        if (index < tokens.Length - 1)
            index++;
        return tok;
    }

    private V07Token Expect(V07TokenKind kind, string message)
    {
        if (Current.Kind == kind)
            return Advance();
        throw Error("E_PARSE", message, Current.Span);
    }

    private string Raw(SourceSpan span) => source.GetText(span);

    private SourceException Error(string code, string message, SourceSpan span) =>
        new(new(code, message, source.Name, span));

    private bool SameLine(V07Token left, V07Token right) =>
        left.Span.End.Line == right.Span.Start.Line;

    private static bool IsOzelWord(V07Token token) =>
        token is { Kind: V07TokenKind.KwOzel, Canonical: "özel" };

    // Existing compound names such as "özel oturum" remain valid.
    private bool StartsWithOzelWord => IsOzelWord(Current) &&
        Peek(1).Kind == V07TokenKind.Identifier && SameLine(Current, Peek(1));

    private V07Program ParseProgram()
    {
        var start = Current.Span.Start;
        var stmts = ImmutableArray.CreateBuilder<V07Stmt>();
        while (!AtEnd)
            stmts.Add(ParseStatement());
        var end = stmts.Count > 0 ? stmts[^1].Span.End : start;
        return new(source, stmts.ToImmutable(), new(start, end));
    }

    private ImmutableArray<V07Stmt> ParseBlockBody(out SourceSpan blockSpan, bool objectBody = false)
    {
        var open = Expect(V07TokenKind.LeftBrace, "Blok başlangıcı '{' bekleniyor.");
        EnterDepth(open.Span);
        try
        {
            var stmts = ImmutableArray.CreateBuilder<V07Stmt>();
            while (!AtEnd && Current.Kind != V07TokenKind.RightBrace)
                stmts.Add(ParseStatement(objectBody));
            var close = Expect(V07TokenKind.RightBrace, "Blok sonu '}' bekleniyor.");
            blockSpan = new(open.Span.Start, close.Span.End);
            return stmts.ToImmutable();
        }
        finally
        {
            depth--;
        }
    }

    private void EnterDepth(SourceSpan span)
    {
        if (++depth > MaxDepth)
            throw Error("E_RESOURCE", "Sözdizimi iç içe geçme sınırı aşıldı.", span);
    }

    private V07Stmt ParseStatement(bool objectMember = false)
    {
        EnterDepth(Current.Span);
        try
        {
            if (IsOperator(Current.Kind) && Peek(1).Kind == V07TokenKind.Colon)
                return ParseExpressionOrCommandStmt();

            if (Current.Kind == V07TokenKind.KwOzel && (objectMember || !StartsWithOzelWord))
            {
                var modifier = Advance();
                if (!objectMember || !SameLine(modifier, Current))
                    throw Error("E_OZEL", "'özel', bir nesne üyesinin başında aynı satırda kullanılır.", modifier.Span);
                var member = ParseStatement();
                if (member is not (V07ObjectDeclStmt or V07CallableDeclStmt or V07BindStmt or V07RoleCommandStmt or V07ExprStmt))
                    throw Error("E_OZEL", "'özel' bir alanı, fiili, ayarı veya çocuk nesneyi niteler.", modifier.Span);
                return member with { IsLocal = true };
            }

            if (IsFiil && Peek(1).Kind == V07TokenKind.KwOlustur)
                return ParseCallableDecl();

            if (Current.Kind == V07TokenKind.KwKat && Peek(1).Kind == V07TokenKind.TextLiteral)
                return ParseLibraryImport();

            if (Current.Kind == V07TokenKind.Identifier || StartsWithOzelWord)
            {
                int typeEnd = FindTypeOperator();
                if (typeEnd >= 0)
                    return ParseTypedDecl(typeEnd);
                CheckMissingCreate();
            }

            return Current.Kind switch
            {
                V07TokenKind.KwOlustur => ParseOlusturDecl(),
                V07TokenKind.KwTekrarla => ParseRepeatStmt(),
                V07TokenKind.LeftBrace => ParseBlockStmt(),
                _ => ParseExpressionOrCommandStmt()
            };
        }
        finally
        {
            depth--;
        }
    }

    private V07LibraryImportStmt ParseLibraryImport()
    {
        var keyword = Advance();
        if (depth != 1)
            throw Error("E_PARSE", "Tırnaklı 'kat' deyimi dosya kapsamında yazılır.", keyword.Span);
        var name = Advance();
        var dot = Expect(V07TokenKind.Dot, "'kat' deyimi '.' ile bitmelidir.");
        return new(name.Literal!.Value.DecodedText!, name.Span, new(keyword.Span.Start, dot.Span.End));
    }

    private V07Stmt ParseRepeatStmt()
    {
        var kw = Advance();
        var dot = Expect(V07TokenKind.Dot, "'tekrarla' deyimi '.' ile bitmelidir.");
        return new V07RepeatStmt(new(kw.Span.Start, dot.Span.End));
    }

    private V07Stmt ParseBlockStmt()
    {
        var stmts = ParseBlockBody(out var span);
        return new V07BlockStmt(stmts, span);
    }

    private V07Stmt ParseCallableDecl()
    {
        var fiil = Advance();
        Expect(V07TokenKind.KwOlustur, "'Fiil' türünden sonra 'oluştur' bekleniyor.");
        var (rawName, canonName, nameSpan) = ParseDeclarationName();
        Expect(V07TokenKind.Colon, "Fiil bildiriminde ':' bekleniyor.");

        var parameters = ImmutableArray<V07ParamDecl>.Empty;
        if (Current.Kind == V07TokenKind.LeftParen && Peek(1).Kind == V07TokenKind.RightParen)
        {
            Advance();
            Advance();
        }
        else if (Current.Kind != V07TokenKind.LeftBrace)
        {
            parameters = ParseParameterList();
        }

        var body = ParseBlockBody(out var bodySpan);
        return new V07CallableDeclStmt(rawName, canonName, nameSpan, parameters, body, false,
            new(fiil.Span.Start, bodySpan.End));
    }

    private const string CallParenMessage =
        "Parantezli çağrı yasaktır; 'arg1, arg2 >> Fiil' veya 'arg1, arg2 ile Fiil' kullanın.";

    private int FindTypeOperator()
    {
        var first = Current;
        for (var p = index + 1; p < tokens.Length && SameLine(first, tokens[p]); p++)
        {
            var kind = tokens[p].Kind;
            if (kind == V07TokenKind.KwOlustur)
                return p + 1 < tokens.Length && (IsName(tokens[p + 1].Kind) || IsOperator(tokens[p + 1].Kind)) ? p : -1;
            if (kind is not (V07TokenKind.Identifier or V07TokenKind.MacroName or V07TokenKind.Comma or
                V07TokenKind.KwIle or V07TokenKind.Plus) && !IsOzelWord(tokens[p]))
                break;
        }
        return -1;
    }

    private void CheckMissingCreate()
    {
        int end = index + 1;
        while (IsName(tokens[end].Kind) && SameLine(Current, tokens[end])) end++;
        if (tokens[end].Kind != V07TokenKind.Colon || end <= index + 1) return;

        int minTypeWords = Current.Canonical is "tam" or "ondalıklı" && Peek(1).Canonical == "sayı" ? 2 : 1;
        int limit = Math.Min(maxTypeWords, end - index - 1);
        for (int length = minTypeWords; length <= limit; length++)
        {
            var span = new SourceSpan(Current.Span.Start, tokens[index + length - 1].Span.End);
            if (objectTypes.Contains(Unicode15.Canonicalize(NameKey(Raw(span)))))
                throw Error("E_TUR_OLUSTUR", "Tür veya şablon adından sonra 'oluştur' yazın.", span);
        }
    }

    private void RegisterType(string name)
    {
        if (objectTypes.Add(Unicode15.Canonicalize(name)))
            maxTypeWords = Math.Max(maxTypeWords, 1 + name.Count(character => character == ' '));
    }

    private V07Stmt ParseTypedDecl(int typeEnd)
    {
        var first = Current;
        while (index < typeEnd)
        {
            if (Current.Kind is V07TokenKind.Comma or V07TokenKind.KwIle or V07TokenKind.Plus)
                throw Error("E_COKLU_MIRAS", "Bir nesne tek şablondan miras alabilir.", Current.Span);
            Advance();
        }
        var span = new SourceSpan(first.Span.Start, tokens[typeEnd - 1].Span.End);
        var raw = Raw(span);
        var type = new V07TypeRef(raw, Unicode15.Canonicalize(NameKey(raw)), span);
        var decl = (V07ObjectDeclStmt)ParseOlusturDecl(type);
        return decl with { Span = new(span.Start, decl.Span.End) };
    }

    private (string RawName, string CanonicalName, SourceSpan Span) ParseDeclarationName()
    {
        if (Current.Kind == V07TokenKind.MacroName)
            return ExtractMacro(Advance());

        var first = Current;
        var startIndex = index;
        var last = first;
        while (Current.Kind is not (V07TokenKind.Dot or V07TokenKind.Colon) &&
               SameLine(first, Current) && (Current.Kind == V07TokenKind.Identifier ||
                   IsOperator(Current.Kind)))
            last = Advance();
        if (index == startIndex)
            throw Error("E_PARSE", "Bildirim adı bekleniyor.", first.Span);
        var span = new SourceSpan(first.Span.Start, last.Span.End);
        var raw = Raw(span);
        return (raw, NameKey(raw), span);
    }

    private V07Stmt ParseOlusturDecl(V07TypeRef? declared = null)
    {
        var createKw = Expect(V07TokenKind.KwOlustur, "'oluştur' bekleniyor.");
        bool isNesne = declared?.CanonicalName == "nesne";
        var (rawName, canonName, nameSpan) = ParseDeclarationName();

        if (Current.Kind == V07TokenKind.Dot)
        {
            var dot = Advance();
            return new V07ObjectDeclStmt(rawName, canonName, nameSpan, null, null,
                new(createKw.Span.Start, dot.Span.End), declared);
        }

        Expect(V07TokenKind.Colon, "Bildirimde '.' veya ':' bekleniyor.");

        // 1. Nesne: oluştur |Ekran|: { ... }
        if (Current.Kind == V07TokenKind.LeftBrace)
        {
            RegisterType(canonName);
            var body = ParseBlockBody(out var bodySpan, objectBody: true);
            return new V07ObjectDeclStmt(rawName, canonName, nameSpan, body, null,
                new(createKw.Span.Start, bodySpan.End), declared);
        }

        // 2. Zero-parameter Fiil (legacy spelling): oluştur |F|: () { ... }
        if (Current.Kind == V07TokenKind.LeftParen && Peek(1).Kind == V07TokenKind.RightParen &&
            Peek(2).Kind == V07TokenKind.LeftBrace)
        {
            if (declared is not null)
                throw Error("E_TYPE", $"'{declared.RawName}' türü bir fiil bildirimiyle uyuşmaz; 'Fiil oluştur' kullanın.", Current.Span);
            Advance();
            Advance();
            var body = ParseBlockBody(out var bodySpan);
            return new V07CallableDeclStmt(rawName, canonName, nameSpan, ImmutableArray<V07ParamDecl>.Empty,
                body, false, new(createKw.Span.Start, bodySpan.End));
        }

        // 3. Parametreli blok => otomatik Fiil; aksi halde tek değerli veri.
        if (LooksLikeCallableHeader())
        {
            if (declared is not null)
                throw Error("E_TYPE", $"'{declared.RawName}' türü parametreli blok ile uyuşmaz; parametreli bloklar otomatik olarak Fiil olur ('Fiil oluştur' kullanın).", Current.Span);
            var parameters = ParseParameterList();
            var body = ParseBlockBody(out var bodySpan);
            return new V07CallableDeclStmt(rawName, canonName, nameSpan, parameters, body, false,
                new(createKw.Span.Start, bodySpan.End));
        }

        if (isNesne)
            throw Error("E_TYPE", "Nesne bir blok ('{ ... }') ile oluşturulur; değer atanamaz.", Current.Span);

        var initial = ParsePipeExpression();
        var endDot = Expect(V07TokenKind.Dot, "Tek değerli canlı nesne başlangıç ataması '.' ile bitmelidir.");
        return new V07ObjectDeclStmt(rawName, canonName, nameSpan, null, initial,
            new(createKw.Span.Start, endDot.Span.End), declared);
    }

    private bool LooksLikeCallableHeader()
    {
        int p = index;
        int paren = 0, bracket = 0;
        while (p < tokens.Length)
        {
            var k = tokens[p].Kind;
            if (k == V07TokenKind.EndOfFile) return false;
            if (k == V07TokenKind.LeftParen) paren++;
            else if (k == V07TokenKind.RightParen) { if (paren > 0) paren--; }
            else if (k == V07TokenKind.LeftBracket) bracket++;
            else if (k == V07TokenKind.RightBracket) { if (bracket > 0) bracket--; }
            else if (paren == 0 && bracket == 0)
            {
                if (k == V07TokenKind.LeftBrace) return true;
                if (k == V07TokenKind.Dot) return false;
            }
            p++;
        }
        return false;
    }

    private ImmutableArray<V07ParamDecl> ParseParameterList()
    {
        var list = ImmutableArray.CreateBuilder<V07ParamDecl>();
        while (true)
        {
            var pStart = Current.Span.Start;
            var typeRef = ParseTypeRef();
            string? paramRaw = null;
            string? paramCanon = null;
            var pEnd = typeRef.Span.End;

            if (Current.Kind == V07TokenKind.Apostrophe)
                throw Error("E_PARSE", "Parametre adında kesme işareti (') yasaktır.", Current.Span);

            if (Current.Kind == V07TokenKind.Identifier)
            {
                var (raw, canon, nameSpan) = ParseMultiWordName();
                if (Current.Kind == V07TokenKind.Apostrophe)
                    throw Error("E_PARSE", "Parametre adında kesme işareti (') yasaktır.", Current.Span);
                paramRaw = raw;
                paramCanon = canon;
                pEnd = nameSpan.End;
            }

            list.Add(new(typeRef, paramRaw, paramCanon, new(pStart, pEnd)));
            if (Current.Kind == V07TokenKind.Comma)
            {
                Advance();
                continue;
            }
            break;
        }
        return list.ToImmutable();
    }

    private V07TypeRef ParseTypeRef()
    {
        if (Current.Kind == V07TokenKind.MacroName)
        {
            var m = Advance();
            var (raw, canon, _) = ExtractMacro(m);
            return new(raw, canon, m.Span, IsMacroNominal: true);
        }

        if (Current.Kind != V07TokenKind.Identifier)
            throw Error("E_PARSE", "Parametre türü bekleniyor.", Current.Span);

        var first = Advance();
        var c0 = first.Canonical!;
        // Two-word built-in types: Tam Sayı, Ondalıklı Sayı, Macro Name
        if ((c0 == "tam" || c0 == "ondalıklı") && Current.Kind == V07TokenKind.Identifier &&
            SameLine(first, Current) && Current.Canonical == "sayı")
        {
            var second = Advance();
            var span = new SourceSpan(first.Span.Start, second.Span.End);
            return new(Raw(span), $"{c0} sayı", span);
        }
        if (c0 == "macro" && Current.Kind == V07TokenKind.Identifier &&
            SameLine(first, Current) && Current.Canonical == "name")
        {
            var second = Advance();
            var span = new SourceSpan(first.Span.Start, second.Span.End);
            return new(Raw(span), "macro name", span);
        }

        return new(Raw(first.Span), c0, first.Span);
    }

    private V07Stmt ParseExpressionOrCommandStmt()
    {
        var start = Current.Span.Start;
        var expr = ParsePipeExpression();

        // 1. Bind statement: <target>: <value>.
        if (Current.Kind == V07TokenKind.Colon)
        {
            var colon = Advance();
            var target = ValidateBindTarget(expr);

            // Type change to Fiil: `Ekran: Fiil [params] { ... }` (block-terminated, trailing '.' optional).
            if (IsFiil)
            {
                if (target.Owner is not null || target.StartsFromSelf || !target.EnterPath.IsEmpty)
                    throw Error("E_PARSE", "Fiil'e dönüşüm yalnızca düz bir ad üzerinde yapılabilir.", target.Span);
                var fiilKw = Advance();
                var fparams = ImmutableArray<V07ParamDecl>.Empty;
                if (Current.Kind == V07TokenKind.LeftParen && Peek(1).Kind == V07TokenKind.RightParen)
                {
                    Advance();
                    Advance();
                }
                else if (Current.Kind != V07TokenKind.LeftBrace)
                    fparams = ParseParameterList();
                var fbody = ParseBlockBody(out var fbodySpan);
                var fspan = new SourceSpan(fiilKw.Span.Start, fbodySpan.End);
                var decl = new V07CallableDeclStmt(target.TargetName, target.CanonicalName, target.Span,
                    fparams, fbody, false, fspan);
                var end = fbodySpan.End;
                if (Current.Kind == V07TokenKind.Dot)
                    end = Advance().Span.End;
                return new V07BindStmt(target, new V07FiilLiteralExpr(decl, fspan), colon.Span, new(start, end));
            }

            var value = ParseBindValue();
            var endSpan = Current.Kind == V07TokenKind.RightBrace
                ? value.Span : Expect(V07TokenKind.Dot, "Atama deyimi '.' ile bitmelidir.").Span;
            return new V07BindStmt(target, value, colon.Span, new(start, endSpan.End));
        }

        // 2. Conditional: <expr> ise [:] <stmt>
        if (Current.Kind == V07TokenKind.KwIse)
        {
            var kw = Advance();
            if (Current.Kind == V07TokenKind.Colon)
                Advance();
            var thenBranch = ParseStatement();
            return new V07ConditionalStmt(expr, thenBranch, kw.Span, new(start, thenBranch.Span.End));
        }

        // 3. Emit: <expr> tut. or <expr>'yi tut.
        if (Current.Kind == V07TokenKind.KwTut)
        {
            var kw = Advance();
            var dot = Expect(V07TokenKind.Dot, "'tut' deyimi '.' ile bitmelidir.");
            if (expr is V07RoleExpr { Role: V07RoleKind.Configure } cfg)
                return new V07EmitStmt(cfg.Operand, true, cfg.RoleSpan, kw.Span, new(start, dot.Span.End));
            return new V07EmitStmt(expr, false, null, kw.Span, new(start, dot.Span.End));
        }

        // 4. Role command, Destroy, or UseBase: <target>'i sil. / <target>'yu kat. / <target>'a <arg> yazdır.
        if (expr is V07RoleExpr roleExpr &&
            roleExpr.Role is V07RoleKind.Configure or V07RoleKind.Transfer or V07RoleKind.Inner &&
            Current.Kind != V07TokenKind.Dot)
        {
            if (roleExpr.Role == V07RoleKind.Configure && Current.Kind == V07TokenKind.KwSil)
            {
                Advance(); // sil
                var dot = Expect(V07TokenKind.Dot, "'sil' deyimi '.' ile bitmelidir.");
                return new V07DestroyStmt(roleExpr.Operand, roleExpr.RoleSpan, new(start, dot.Span.End));
            }
            if (roleExpr.Role == V07RoleKind.Configure && Current.Kind == V07TokenKind.KwKat)
            {
                var kw = Advance(); // kat
                var dot = Expect(V07TokenKind.Dot, "'kat' deyimi '.' ile bitmelidir.");
                return new V07UseBaseStmt(roleExpr.Operand, roleExpr.RoleSpan, kw.Span, new(start, dot.Span.End));
            }

            var (dest, destRoleSpan, args, tailWords) = ParseRoleCommandTail(roleExpr.Role, V07TokenKind.Dot);
            var endDot = Expect(V07TokenKind.Dot, "Komut deyimi '.' ile bitmelidir.");
            return new V07RoleCommandStmt(roleExpr.Operand, roleExpr.Role, roleExpr.RoleSpan,
                dest, destRoleSpan, args, tailWords, new(start, endDot.Span.End));
        }

        if (Current.Kind == V07TokenKind.KwKat)
        {
            var op = Advance();
            var dot = Expect(V07TokenKind.Dot, "'kat' deyimi '.' ile bitmelidir.");
            return new V07UseBaseStmt(expr, expr.Span, op.Span, new(start, dot.Span.End));
        }

        // 5. Bare statement expression (e.g. Topla(1, 2). or Yardim.)
        var term = Expect(V07TokenKind.Dot, "Deyim '.' ile bitmelidir.");
        return new V07ExprStmt(expr, new(start, term.Span.End));
    }

    private static readonly HashSet<string> BuiltinTypeWords =
        new(StringComparer.Ordinal) { "tam", "ondalıklı", "byte", "karakter", "yazı", "liste" };

    /// <summary>Bind value: optional explicit type conversion (`Yazı "abc"`), otherwise a pipe expression.</summary>
    private V07Expr ParseBindValue()
    {
        if (Current.Kind == V07TokenKind.Identifier && BuiltinTypeWords.Contains(Current.Canonical!))
        {
            int after = index + 1;
            if (Current.Canonical is "tam" or "ondalıklı")
            {
                if (Peek(1).Kind == V07TokenKind.Identifier && Peek(1).Canonical == "sayı" && SameLine(Current, Peek(1)))
                    after = index + 2;
                else
                    after = -1;
            }
            if (after > 0 && after < tokens.Length && tokens[after].Kind is
                V07TokenKind.IntegerLiteral or V07TokenKind.DecimalLiteral or V07TokenKind.ByteLiteral or
                V07TokenKind.CharacterLiteral or V07TokenKind.TextLiteral or V07TokenKind.LeftBracket or
                V07TokenKind.LeftParen or V07TokenKind.KwDogru or V07TokenKind.KwYanlis or V07TokenKind.Minus)
            {
                var typeRef = ParseTypeRef();
                var inner = ParsePipeExpression();
                return new V07TypedValueExpr(typeRef, inner, new(typeRef.Span.Start, inner.Span.End));
            }
        }
        return ParsePipeExpression();
    }

    /// <summary>
    /// Call operator layer: <c>[args {, args}] (&gt;&gt; | ile) Callee {&gt;&gt; Callee}</c>.
    /// A leading <c>&gt;&gt; Callee</c> is a zero-argument pipe. Without an operator a single
    /// expression is returned unchanged; comma lists require the call operator.
    /// </summary>
    private V07Expr ParsePipeExpression()
    {
        var start = Current.Span.Start;
        var args = new List<V07Expr>();
        if (Current.Kind is not (V07TokenKind.ShiftRight or V07TokenKind.KwIle) ||
            Peek(1).Kind == V07TokenKind.Colon)
        {
            args.Add(ParseExpression());
            while (Current.Kind == V07TokenKind.Comma)
            {
                Advance();
                args.Add(ParseExpression());
            }
        }

        V07Expr? node = null;
        if (args.Count > 0)
        {
            // `args ile Callee`: ParseGrouping folded the trailing callee into a grouped result.
            if (args[^1] is V07GroupedResultExpr grouped && grouped.Items[^1] is V07NameExpr or V07EnterExpr or V07FiilRefExpr)
            {
                var callArgs = ImmutableArray.CreateBuilder<V07Expr>();
                for (int i = 0; i < args.Count - 1; i++)
                    callArgs.Add(args[i]);
                for (int i = 0; i < grouped.Items.Length - 1; i++)
                    callArgs.Add(grouped.Items[i]);
                var callee = grouped.Items[^1];
                node = new V07PipeExpr(callArgs.ToImmutable(), callee, true,
                    args.Count == 1 ? grouped : null, grouped.Span, new(start, callee.Span.End));
            }
            else if (Current.Kind is V07TokenKind.ShiftRight or V07TokenKind.KwIle)
            {
                // fall through to the '>>' chain below
            }
            else if (args.Count == 1)
                return args[0];
            else
                throw Error("E_PARSE", "Virgülle ayrılmış argümanlar için çağrı operatörü gerekir: 'arg1, arg2 >> Fiil' veya 'arg1, arg2 ile Fiil'.",
                    new(args[0].Span.Start, args[^1].Span.End));
        }

        while (Current.Kind is V07TokenKind.ShiftRight or V07TokenKind.KwIle)
        {
            var op = Advance();
            if (Current.Kind is not (V07TokenKind.Identifier or V07TokenKind.MacroName or V07TokenKind.KwBu) && !StartsWithOzelWord)
                throw Error("E_PARSE", "'>>' operatöründen sonra çağrılacak fiil adı bekleniyor.", Current.Span);
            var callee = ParsePostfix();
            var callArgs = node is not null
                ? ImmutableArray.Create(node)
                : args.ToImmutableArray();
            node = new V07PipeExpr(callArgs, callee, op.Kind == V07TokenKind.KwIle, null, op.Span, new(start, callee.Span.End));
            args.Clear();
        }

        return node ?? args[0];
    }

    private (V07Expr? Dest, SourceSpan? DestRoleSpan, ImmutableArray<V07Expr> Args, ImmutableArray<V07Token> TailWords)
        ParseRoleCommandTail(V07RoleKind leadRole, V07TokenKind terminator)
    {
        V07Expr? dest = null;
        SourceSpan? destRoleSpan = null;
        var args = ImmutableArray.CreateBuilder<V07Expr>();
        var tail = ImmutableArray.CreateBuilder<V07Token>();

        // Optional destination after Inner ('dan) role: Ekran'dan Konsol'a ...
        if (leadRole == V07RoleKind.Inner && Current.Kind != terminator && !IsOnlyIdentifierTail(terminator))
        {
            var saved = index;
            var candidate = ParseExpression();
            if (candidate is V07RoleExpr { Role: V07RoleKind.Transfer } destRole && Current.Kind != terminator)
            {
                dest = destRole.Operand;
                destRoleSpan = destRole.RoleSpan;
            }
            else
            {
                index = saved;
            }
        }

        // Parenthesised verb calls (Ekran'ı Yenile(10)) are forbidden.
        if (LooksLikeVerbCallBefore(terminator))
            throw Error("E_CALL_SYNTAX", CallParenMessage, Current.Span);

        // Parse optional arguments until only trailing identifier verb word(s) remain before terminator.
        while (!AtEnd && Current.Kind != terminator)
        {
            if (IsOnlyIdentifierTail(terminator))
            {
                while (Current.Kind == V07TokenKind.Identifier)
                    tail.Add(Advance());
                break;
            }

            var arg = ParseExpression();
            args.Add(arg);
            if (Current.Kind == V07TokenKind.Comma)
                Advance();
        }

        // Handle unparenthesized `Konsol'a Hesap'taki Sonuc yazdır.` where Enter absorbed the trailing verb word.
        if (tail.Count == 0 && args.Count > 0 && args[^1] is V07EnterExpr enterArg)
        {
            var parts = SplitMultiWord(enterArg.ChildRawName);
            if (parts.Length >= 2)
            {
                // Split last word as verb candidate.
                var lastWord = parts[^1];
                var prefixRaw = string.Join(' ', parts[..^1]);
                var prefixCanon = CanonicalMultiWord(prefixRaw);
                args[^1] = enterArg with { ChildRawName = prefixRaw, ChildCanonicalName = prefixCanon };
                tail.Add(new V07Token(V07TokenKind.Identifier, enterArg.ChildSpan, Unicode15.Canonicalize(lastWord)));
            }
        }

        if (tail.Count == 0)
            throw Error("E_PARSE", "Rol komutunun sonunda fiil adı bekleniyor.", Current.Span);

        return (dest, destRoleSpan, args.ToImmutable(), tail.ToImmutable());
    }

    private bool IsOnlyIdentifierTail(V07TokenKind terminator)
    {
        if (Current.Kind != V07TokenKind.Identifier)
            return false;
        int p = index;
        while (p < tokens.Length && tokens[p].Kind == V07TokenKind.Identifier)
        {
            if (p > index && !SameLine(tokens[p - 1], tokens[p]))
                return false;
            p++;
        }
        return p < tokens.Length && tokens[p].Kind == terminator;
    }

    private bool LooksLikeVerbCallBefore(V07TokenKind terminator)
    {
        if (Current.Kind != V07TokenKind.Identifier)
            return false;
        int p = index;
        while (p < tokens.Length && tokens[p].Kind == V07TokenKind.Identifier)
        {
            if (p > index && !SameLine(tokens[p - 1], tokens[p]))
                return false;
            p++;
        }
        if (p >= tokens.Length || tokens[p].Kind != V07TokenKind.LeftParen)
            return false;
        int depthParen = 0;
        while (p < tokens.Length)
        {
            if (tokens[p].Kind == V07TokenKind.LeftParen) depthParen++;
            else if (tokens[p].Kind == V07TokenKind.RightParen)
            {
                depthParen--;
                if (depthParen == 0)
                    return p + 1 < tokens.Length && tokens[p + 1].Kind == terminator;
            }
            else if (tokens[p].Kind == V07TokenKind.EndOfFile) return false;
            p++;
        }
        return false;
    }

    private V07BindTarget ValidateBindTarget(V07Expr expr)
    {
        if (expr is V07NameExpr name)
            return new(null, ImmutableArray<string>.Empty, name.RawName, name.CanonicalName, name.Span, false);

        if (expr is V07EnterExpr enter)
        {
            var chain = new List<string>();
            V07Expr cur = enter.Owner;
            while (cur is V07EnterExpr parentEnter)
            {
                chain.Add(parentEnter.ChildCanonicalName);
                cur = parentEnter.Owner;
            }
            chain.Reverse();
            if (cur is V07SelfExpr)
                return new(null, chain.ToImmutableArray(), enter.ChildRawName, enter.ChildCanonicalName, enter.Span, StartsFromSelf: true);
            if (cur is V07NameExpr rootName)
                return new(rootName, chain.ToImmutableArray(), enter.ChildRawName, enter.ChildCanonicalName, enter.Span, StartsFromSelf: false);
        }

        if (expr is V07RoleExpr or V07FiilRefExpr)
            throw Error("E_PARSE", "Atama hedefinde (değişken adında) kesme işareti (') veya yetki rolü kullanılamaz.", expr.Span);

        throw Error("E_PARSE", "Geçerli bir atama hedefi bekleniyor.", expr.Span);
    }

    // Expressions: equality -> grouping -> sum -> product -> unary -> postfix -> primary
    private V07Expr ParseExpression() => ParseEquality();

    private V07Expr ParseEquality()
    {
        var left = ParseGrouping();
        if (Current.Kind == V07TokenKind.Equals)
        {
            var op = Advance();
            var right = ParseGrouping();
            left = new V07BinaryExpr("EQ", left, right, op.Span, new(left.Span.Start, right.Span.End));
        }
        if (Current.Kind == V07TokenKind.KwDegil)
        {
            var kw = Advance();
            left = new V07UnaryExpr("NOT", left, kw.Span, new(left.Span.Start, kw.Span.End));
        }
        return left;
    }

    private V07Expr ParseGrouping()
    {
        var first = ParseSum();
        if (Current.Kind != V07TokenKind.KwIle)
            return first;
        var items = ImmutableArray.CreateBuilder<V07Expr>();
        items.Add(first);
        while (Current.Kind == V07TokenKind.KwIle)
        {
            Advance();
            items.Add(ParseSum());
        }
        return new V07GroupedResultExpr(items.ToImmutable(), new(first.Span.Start, items[^1].Span.End));
    }

    private V07Expr ParseSum()
    {
        var left = ParseProduct();
        while (Current.Kind is V07TokenKind.Plus or V07TokenKind.Minus)
        {
            var op = Advance();
            var right = ParseProduct();
            left = new V07BinaryExpr(op.Kind == V07TokenKind.Plus ? "PLUS" : "MINUS",
                left, right, op.Span, new(left.Span.Start, right.Span.End));
        }
        return left;
    }

    private V07Expr ParseProduct()
    {
        var left = ParseUnary();
        while (Current.Kind is V07TokenKind.Star or V07TokenKind.Slash)
        {
            var op = Advance();
            var right = ParseUnary();
            left = new V07BinaryExpr(op.Kind == V07TokenKind.Star ? "STAR" : "SLASH",
                left, right, op.Span, new(left.Span.Start, right.Span.End));
        }
        return left;
    }

    private V07Expr ParseUnary()
    {
        if (Current.Kind == V07TokenKind.Minus)
        {
            var op = Advance();
            var operand = ParseUnary();
            return new V07UnaryExpr("MINUS", operand, op.Span, new(op.Span.Start, operand.Span.End));
        }
        if (Current.Kind == V07TokenKind.KwDegil)
        {
            var op = Advance();
            var operand = ParseUnary();
            return new V07UnaryExpr("NOT", operand, op.Span, new(op.Span.Start, operand.Span.End));
        }
        return ParsePostfix();
    }

    private V07Expr ParsePostfix()
    {
        var expr = ParsePrimary();
        while (true)
        {
            // `Topla(a, b)` / `Selamla()` is forbidden: parentheses only group expressions.
            if (Current.Kind == V07TokenKind.LeftParen && expr is V07NameExpr or V07EnterExpr or V07FiilRefExpr)
                throw Error("E_CALL_SYNTAX", CallParenMessage, Current.Span);
            if (expr is V07NameExpr or V07EnterExpr &&
                Current.Kind == V07TokenKind.Minus && Current.AdjacentToPrevious &&
                Peek(1) is { Kind: V07TokenKind.Identifier, Canonical: "mak" or "mek", AdjacentToPrevious: true })
            {
                Advance();
                var suffix = Advance();
                expr = new V07FiilRefExpr(expr, suffix.Canonical!, new(expr.Span.Start, suffix.Span.End));
                continue;
            }
            if (expr is V07ListExpr left && Current.Kind == V07TokenKind.LeftBracket && Current.AdjacentToPrevious)
            {
                var right = (V07ListExpr)ParseListLiteral();
                if (left.Items.IsEmpty && right.Items.IsEmpty)
                    expr = new V07ListExpr([right], new(left.Span.Start, right.Span.End));
                else
                    throw Error("E_PARSE", "İç içe dolu listelerde '[ [ … ] ]' kullanın.", right.Span);
                continue;
            }

            // Subscript selector: _i, j_
            if (Current.Kind == V07TokenKind.Underscore &&
                (subscriptDepth == 0 || LooksLikeNestedSubscript()))
            {
                var open = Advance();
                subscriptDepth++;
                try
                {
                    var coords = ImmutableArray.CreateBuilder<V07Expr>();
                    while (true)
                    {
                        coords.Add(ParseExpression());
                        if (Current.Kind == V07TokenKind.Comma) { Advance(); continue; }
                        break;
                    }
                    var close = Expect(V07TokenKind.Underscore, "Alt indis seçicisi '_' ile kapanmalıdır.");
                    var selSpan = new SourceSpan(open.Span.Start, close.Span.End);
                    expr = new V07SelectExpr(expr, coords.ToImmutable(), selSpan, new(expr.Span.Start, close.Span.End));
                }
                finally
                {
                    subscriptDepth--;
                }
                continue;
            }

            // Unicode subscript digits: ₁, ₂
            if (Current.Kind == V07TokenKind.SubscriptDigits)
            {
                var sub = Advance();
                long value = ParseSubscriptDigits(Raw(sub.Span), sub.Span);
                var lit = new V07LiteralExpr(LiteralKind.Integer, value.ToString(CultureInfo.InvariantCulture), null, sub.Span);
                expr = new V07SelectExpr(expr, [lit], sub.Span, new(expr.Span.Start, sub.Span.End));
                continue;
            }

            // Attached apostrophe role suffix
            if (Current.Kind == V07TokenKind.Apostrophe)
            {
                expr = ParseAttachedRole(expr);
                continue;
            }

            break;
        }
        return expr;
    }

    private bool LooksLikeNestedSubscript()
    {
        var next = Peek(1).Kind;
        if (next is not (V07TokenKind.Identifier or V07TokenKind.IntegerLiteral or V07TokenKind.DecimalLiteral or
            V07TokenKind.ByteLiteral or V07TokenKind.CharacterLiteral or V07TokenKind.TextLiteral or
            V07TokenKind.LeftParen or V07TokenKind.LeftBracket or V07TokenKind.Minus or
            V07TokenKind.KwBu or V07TokenKind.KwDogru or V07TokenKind.KwYanlis or V07TokenKind.KwDegil))
            return false;

        int p = index + 1;
        int paren = 0, bracket = 0, underscores = 0;
        while (p < tokens.Length)
        {
            var k = tokens[p].Kind;
            if (k == V07TokenKind.LeftParen) paren++;
            else if (k == V07TokenKind.RightParen) { if (paren == 0) break; paren--; }
            else if (k == V07TokenKind.LeftBracket) bracket++;
            else if (k == V07TokenKind.RightBracket) { if (bracket == 0) break; bracket--; }
            else if (paren == 0 && bracket == 0)
            {
                if (k == V07TokenKind.Underscore)
                {
                    underscores++;
                    if (underscores >= 2) return true;
                }
                else if (k is V07TokenKind.Dot or V07TokenKind.Colon or V07TokenKind.RightBrace or
                         V07TokenKind.KwTut or V07TokenKind.KwIse or V07TokenKind.EndOfFile)
                {
                    break;
                }
            }
            p++;
        }
        return false;
    }

    private V07Expr ParseAttachedRole(V07Expr operand)
    {
        var apos = Advance(); // '
        if (Current.Kind != V07TokenKind.Identifier || !Current.AdjacentToPrevious)
            throw Error("E_PARSE", "Kesme işaretinden (') sonra boşluksuz geçerli bir rol eki gelmelidir.", apos.Span);

        var suffix = Advance();
        var w = suffix.Canonical!;
        var roleSpan = new SourceSpan(apos.Span.Start, suffix.Span.End);

        if (w is "mak" or "mek" && operand is V07NameExpr or V07EnterExpr)
            return new V07FiilRefExpr(operand, w, new(operand.Span.Start, suffix.Span.End));

        // 1. Enter: 'daki / 'deki / 'taki / 'teki / 'ndaki / 'ndeki
        if (w is "daki" or "deki" or "taki" or "teki" or "ndaki" or "ndeki")
        {
            var (childRaw, childCanon, childSpan) = Current.Kind is V07TokenKind.KwOlustur or V07TokenKind.KwSil
                ? ParseQualifiedKeyword()
                : ParseMultiWordName();
            return new V07EnterExpr(operand, childRaw, childCanon, roleSpan, childSpan,
                new(operand.Span.Start, childSpan.End));
        }

        // 2. Read: 'ın/'in/'un/'ün/'nın/'nin/'nun/'nün + değeri
        if (w is "ın" or "in" or "un" or "ün" or "nın" or "nin" or "nun" or "nün")
        {
            if (Current.Kind == V07TokenKind.Identifier && Current.Canonical == "değeri")
            {
                var degeri = Advance();
                var fullRoleSpan = new SourceSpan(apos.Span.Start, degeri.Span.End);
                return new V07RoleExpr(operand, V07RoleKind.Read, fullRoleSpan,
                    new(operand.Span.Start, degeri.Span.End));
            }
            throw Error("E_PARSE",
                $"Geçersiz rol eki ''{w}': okuma rolü ''{w} değeri' biçiminde yazılmalıdır; değişken adlarında kesme işareti (') yasaktır.",
                roleSpan);
        }

        // 3. Transfer: 'a / 'e / 'ya / 'ye
        if (w is "a" or "e" or "ya" or "ye")
            return new V07RoleExpr(operand, V07RoleKind.Transfer, roleSpan, new(operand.Span.Start, suffix.Span.End));

        // 4. Configure: 'ı / 'i / 'u / 'ü / 'yı / 'yi / 'yu / 'yü / 'nı / 'ni / 'nu / 'nü
        if (w is "ı" or "i" or "u" or "ü" or "yı" or "yi" or "yu" or "yü" or "nı" or "ni" or "nu" or "nü")
            return new V07RoleExpr(operand, V07RoleKind.Configure, roleSpan, new(operand.Span.Start, suffix.Span.End));

        // 5. Inner: 'dan / 'den / 'tan / 'ten / 'ndan / 'nden
        if (w is "dan" or "den" or "tan" or "ten" or "ndan" or "nden")
            return new V07RoleExpr(operand, V07RoleKind.Inner, roleSpan, new(operand.Span.Start, suffix.Span.End));

        throw Error("E_PARSE",
            $"Değişken veya nesne adında kesme işareti (') yasaktır (tanımsız ek: ''{w}').",
            roleSpan);
    }

    private V07Expr ParsePrimary()
    {
        var tok = Current;
        if (IsOperator(tok.Kind) && Peek(1).Kind == V07TokenKind.Colon)
        {
            Advance();
            var name = Raw(tok.Span);
            return new V07NameExpr(name, NameKey(name), tok.Span);
        }
        switch (tok.Kind)
        {
            case V07TokenKind.IntegerLiteral:
                // Check backward-compatible ordinal parameter: `1. Parametre` / `1. Parametrenin` / `1. Parametreye`
                if (Peek(1).Kind == V07TokenKind.Dot && Peek(1).AdjacentToPrevious &&
                    Peek(2).Kind == V07TokenKind.Identifier &&
                    Peek(2).Canonical!.StartsWith("parametre", StringComparison.Ordinal))
                    return ParseOrdinalParam();
                Advance();
                return new V07LiteralExpr(LiteralKind.Integer, Raw(tok.Span), null, tok.Span);

            case V07TokenKind.DecimalLiteral:
                Advance();
                return new V07LiteralExpr(LiteralKind.Decimal, Raw(tok.Span), null, tok.Span);

            case V07TokenKind.ByteLiteral:
                Advance();
                return new V07LiteralExpr(LiteralKind.Byte, Raw(tok.Span), null, tok.Span);

            case V07TokenKind.CharacterLiteral:
                Advance();
                return new V07LiteralExpr(LiteralKind.Character, Raw(tok.Span), tok.Literal!.Value.DecodedText, tok.Span);

            case V07TokenKind.TextLiteral:
                Advance();
                return new V07LiteralExpr(LiteralKind.Text, Raw(tok.Span), tok.Literal!.Value.DecodedText, tok.Span);

            case V07TokenKind.KwDogru:
                Advance();
                return new V07BoolExpr(true, tok.Span);

            case V07TokenKind.KwYanlis:
                Advance();
                return new V07BoolExpr(false, tok.Span);

            case V07TokenKind.KwBu:
                Advance();
                return new V07SelfExpr(tok.Span);

            case V07TokenKind.LeftBracket:
                return ParseListLiteral();

            case V07TokenKind.LeftParen:
                return ParseParenExpr();

            case V07TokenKind.MacroName:
                var (macroText, key, macroSpan) = ExtractMacro(Advance());
                return new V07NameExpr(macroText, key, macroSpan);

            case V07TokenKind.Identifier:
            case V07TokenKind.KwOzel when StartsWithOzelWord:
            {
                var (raw, canon, span) = ParseMultiWordName();
                return new V07NameExpr(raw, canon, span);
            }

            default:
                throw Error("E_PARSE", $"Beklenmeyen ifade başlangıcı: '{Raw(tok.Span)}'.", tok.Span);
        }
    }

    private V07Expr ParseOrdinalParam()
    {
        var numTok = Advance();
        Advance(); // .
        var paramTok = Advance();
        var rawNum = Raw(numTok.Span);
        if (!int.TryParse(rawNum, NumberStyles.None, CultureInfo.InvariantCulture, out int ordinal) || ordinal <= 0)
            throw Error("E_RANGE", "Parametre sırası 1 veya büyük bir tam sayı olmalıdır.", numTok.Span);

        var suffix = paramTok.Canonical!["parametre".Length..];
        V07RoleKind? role = suffix switch
        {
            "" => null,
            "nin" or "nın" or "nun" or "nün" => V07RoleKind.Read,
            "ye" or "ya" => V07RoleKind.Transfer,
            "yi" or "yı" or "yu" or "yü" => V07RoleKind.Configure,
            _ => throw Error("E_PARSE", $"Geçersiz parametre eki: '{Raw(paramTok.Span)}'.", paramTok.Span)
        };
        return new V07ParamExpr(ordinal, role, role is null ? null : paramTok.Span,
            new(numTok.Span.Start, paramTok.Span.End));
    }

    private V07Expr ParseListLiteral()
    {
        var open = Advance();
        var items = ImmutableArray.CreateBuilder<V07Expr>();
        if (Current.Kind != V07TokenKind.RightBracket)
        {
            while (true)
            {
                items.Add(ParseExpression());
                if (Current.Kind == V07TokenKind.Comma) { Advance(); continue; }
                break;
            }
        }
        var close = Expect(V07TokenKind.RightBracket, "Liste ']' ile kapanmalıdır.");
        return new V07ListExpr(items.ToImmutable(), new(open.Span.Start, close.Span.End));
    }

    private V07Expr ParseParenExpr()
    {
        var open = Advance();
        EnterDepth(open.Span);
        try
        {
            var inner = ParsePipeExpression();
            // Allow parenthesized role call expression: (Ekran'ı Yenile(2)) or (Ekran'dan (2) Yenile)
            if (inner is V07RoleExpr roleExpr &&
                roleExpr.Role is V07RoleKind.Configure or V07RoleKind.Transfer or V07RoleKind.Inner &&
                Current.Kind != V07TokenKind.RightParen)
            {
                var (dest, destRoleSpan, args, tailWords) = ParseRoleCommandTail(roleExpr.Role, V07TokenKind.RightParen);
                var closeCall = Expect(V07TokenKind.RightParen, "')' bekleniyor.");
                return new V07RoleCallExpr(roleExpr.Operand, roleExpr.Role, roleExpr.RoleSpan,
                    dest, destRoleSpan, args, tailWords, new(open.Span.Start, closeCall.Span.End));
            }

            var close = Expect(V07TokenKind.RightParen, "Parantez ')' ile kapanmalıdır.");
            return new V07GroupExpr(inner, new(open.Span.Start, close.Span.End));
        }
        finally
        {
            depth--;
        }
    }

    private (string RawName, string CanonicalName, SourceSpan Span) ParseQualifiedKeyword()
    {
        var token = Advance();
        return (Raw(token.Span), token.Canonical!, token.Span);
    }

    private (string RawName, string CanonicalName, SourceSpan Span) ParseMultiWordName()
    {
        var first = StartsWithOzelWord ? Advance() : Expect(V07TokenKind.Identifier, "Tanımlayıcı bekleniyor.");
        var last = first;

        while ((Current.Kind == V07TokenKind.Identifier || IsOzelWord(Current) ||
                (Current.Kind is V07TokenKind.KwOlustur or V07TokenKind.KwSil &&
                 Peek(1).Kind != V07TokenKind.MacroName)) &&
               SameLine(last, Current))
        {
            last = Advance();
        }
        var span = new SourceSpan(first.Span.Start, last.Span.End);
        return (Raw(span), NameKey(Raw(span)), span);
    }

    private (string RawName, string CanonicalName, SourceSpan InnerSpan) ExtractMacro(V07Token macro)
    {
        var innerSpan = new SourceSpan(
            macro.Span.Start with { ByteOffset = macro.Span.Start.ByteOffset + 1, Column = macro.Span.Start.Column + 1 },
            macro.Span.End with { ByteOffset = macro.Span.End.ByteOffset - 1, Column = macro.Span.End.Column - 1 });
        return (Raw(innerSpan), NameKey(Raw(innerSpan)), innerSpan);
    }

    private static string[] SplitMultiWord(string raw) =>
        raw.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

    internal static string NameKey(string raw) =>
        string.Join(' ', SplitMultiWord(raw)).Normalize(NormalizationForm.FormC);

    private static string CanonicalMultiWord(string raw) => NameKey(raw);

    private long ParseSubscriptDigits(string raw, SourceSpan span)
    {
        long value = 0;
        foreach (var ch in raw)
        {
            int d = ch - 0x2080;
            if (value > (long.MaxValue - d) / 10)
                throw Error("E_RANGE", "Alt indis taşması.", span);
            value = value * 10 + d;
        }
        if (value <= 0)
            throw Error("E_INDEX", "Alt indis 1 veya büyük olmalıdır.", span);
        return value;
    }
}

using System.Collections.Immutable;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.V07;

public enum V07TokenKind
{
    EndOfFile,
    Identifier,
    MacroName,
    KwOlustur,
    KwSil,
    KwKat,
    KwIse,
    KwDegil,
    KwTekrarla,
    KwTut,
    KwIle,
    KwBu,
    KwDogru,
    KwYanlis,
    KwOzel,
    IntegerLiteral,
    DecimalLiteral,
    ByteLiteral,
    CharacterLiteral,
    TextLiteral,
    Apostrophe,
    SubscriptDigits,
    Underscore,
    Dot,
    Comma,
    Colon,
    LeftBracket,
    RightBracket,
    LeftBrace,
    RightBrace,
    LeftParen,
    RightParen,
    Plus,
    Minus,
    Star,
    Slash,
    Equals,
    ShiftRight,
    ShiftLeft
}

public readonly record struct V07Token(
    V07TokenKind Kind,
    SourceSpan Span,
    string? Canonical = null,
    LiteralLexeme? Literal = null,
    bool AdjacentToPrevious = false);

public enum V07RoleKind
{
    Read,
    Enter,
    Transfer,
    Configure,
    Inner
}

public enum V07DiagnosticSeverity
{
    Error,
    Warning
}

public sealed record V07Diagnostic(
    string Stage,
    string Code,
    string Message,
    SourceSpan? Span,
    string SourceName,
    V07DiagnosticSeverity Severity = V07DiagnosticSeverity.Error);

public sealed record V07TypeRef(string RawName, string CanonicalName, SourceSpan Span, bool IsMacroNominal = false);

public sealed record V07ParamDecl(V07TypeRef Type, string? Name, string? CanonicalName, SourceSpan Span);

public abstract record V07Stmt(SourceSpan Span)
{
    public bool IsLocal { get; init; }
}

public sealed record V07Program(SourceText Source, ImmutableArray<V07Stmt> Statements, SourceSpan Span);

public sealed record V07ObjectDeclStmt(
    string RawName,
    string CanonicalName,
    SourceSpan NameSpan,
    ImmutableArray<V07Stmt>? Body,
    V07Expr? InitialValue,
    SourceSpan Span,
    V07TypeRef? DeclaredType = null,
    V07Expr? PrototypeDefault = null) : V07Stmt(Span);

public sealed record V07CallableDeclStmt(
    string RawName,
    string CanonicalName,
    SourceSpan NameSpan,
    ImmutableArray<V07ParamDecl> Parameters,
    ImmutableArray<V07Stmt> Body,
    bool IsInnerVerb,
    SourceSpan Span) : V07Stmt(Span);

public sealed record V07BindTarget(
    V07Expr? Owner,
    ImmutableArray<string> EnterPath,
    string TargetName,
    string CanonicalName,
    SourceSpan Span,
    bool StartsFromSelf = false);

public sealed record V07BindStmt(V07BindTarget Target, V07Expr Value, SourceSpan OperatorSpan, SourceSpan Span) : V07Stmt(Span);

public sealed record V07ConditionalStmt(V07Expr Condition, V07Stmt ThenBranch, SourceSpan KeywordSpan, SourceSpan Span) : V07Stmt(Span);

public sealed record V07RepeatStmt(SourceSpan Span) : V07Stmt(Span);

public sealed record V07BlockStmt(ImmutableArray<V07Stmt> Statements, SourceSpan Span) : V07Stmt(Span);

public sealed record V07EmitStmt(V07Expr Value, bool HadConfigureSuffix, SourceSpan? RoleSpan, SourceSpan KeepSpan, SourceSpan Span) : V07Stmt(Span);

public sealed record V07DestroyStmt(V07Expr Target, SourceSpan RoleSpan, SourceSpan Span) : V07Stmt(Span);

public sealed record V07UseBaseStmt(V07Expr Target, SourceSpan RoleSpan, SourceSpan KeywordSpan, SourceSpan Span) : V07Stmt(Span);

public sealed record V07LibraryImportStmt(string Module, SourceSpan NameSpan, SourceSpan Span) : V07Stmt(Span);

public sealed record V07RoleCommandStmt(
    V07Expr Target,
    V07RoleKind TargetRole,
    SourceSpan TargetRoleSpan,
    V07Expr? Destination,
    SourceSpan? DestinationRoleSpan,
    ImmutableArray<V07Expr> ExplicitArgs,
    ImmutableArray<V07Token> TailWords,
    SourceSpan Span) : V07Stmt(Span);

public sealed record V07ExprStmt(V07Expr Expression, SourceSpan Span) : V07Stmt(Span);

public abstract record V07Expr(SourceSpan Span);

public sealed record V07LiteralExpr(LiteralKind Kind, string RawText, string? DecodedText, SourceSpan Span) : V07Expr(Span);

public sealed record V07BoolExpr(bool Value, SourceSpan Span) : V07Expr(Span);

public sealed record V07ListExpr(ImmutableArray<V07Expr> Items, SourceSpan Span) : V07Expr(Span);

public sealed record V07SelfExpr(SourceSpan Span) : V07Expr(Span);

public sealed record V07NameExpr(string RawName, string CanonicalName, SourceSpan Span) : V07Expr(Span);

public sealed record V07FiilRefExpr(V07Expr Target, string Suffix, SourceSpan Span) : V07Expr(Span);

public sealed record V07ParamExpr(int Ordinal, V07RoleKind? Role, SourceSpan? RoleSpan, SourceSpan Span) : V07Expr(Span);

public sealed record V07GroupExpr(V07Expr Inner, SourceSpan Span) : V07Expr(Span);

public sealed record V07GroupedResultExpr(ImmutableArray<V07Expr> Items, SourceSpan Span) : V07Expr(Span);

public sealed record V07UnaryExpr(string Operator, V07Expr Operand, SourceSpan OperatorSpan, SourceSpan Span) : V07Expr(Span);

public sealed record V07BinaryExpr(string Operator, V07Expr Left, V07Expr Right, SourceSpan OperatorSpan, SourceSpan Span) : V07Expr(Span);

/// <summary>
/// Call operator: <c>a, b &gt;&gt; Fiil</c> and <c>a, b ile Fiil</c> lower to the very same node.
/// <paramref name="Fallback"/> is the plain <c>ile</c> grouping (<c>a ile b</c>) used when the
/// right-hand name turns out not to be a Fiil (no commas were written).
/// </summary>
public sealed record V07PipeExpr(
    ImmutableArray<V07Expr> Args,
    V07Expr Callee,
    bool ViaIle,
    V07Expr? Fallback,
    SourceSpan OperatorSpan,
    SourceSpan Span) : V07Expr(Span);

/// <summary><c>Fiil [params] { ... }</c> used as a bind value (type change to Fiil).</summary>
public sealed record V07FiilLiteralExpr(V07CallableDeclStmt Decl, SourceSpan Span) : V07Expr(Span);

/// <summary>Explicit type conversion on assignment: <c>Sayac: Yazı "abc".</c></summary>
public sealed record V07TypedValueExpr(V07TypeRef Type, V07Expr Inner, SourceSpan Span) : V07Expr(Span);

public sealed record V07RoleCallExpr(
    V07Expr Target,
    V07RoleKind TargetRole,
    SourceSpan TargetRoleSpan,
    V07Expr? Destination,
    SourceSpan? DestinationRoleSpan,
    ImmutableArray<V07Expr> ExplicitArgs,
    ImmutableArray<V07Token> TailWords,
    SourceSpan Span) : V07Expr(Span);

public sealed record V07EnterExpr(V07Expr Owner, string ChildRawName, string ChildCanonicalName, SourceSpan RoleSpan, SourceSpan ChildSpan, SourceSpan Span) : V07Expr(Span);

public sealed record V07RoleExpr(V07Expr Operand, V07RoleKind Role, SourceSpan RoleSpan, SourceSpan Span) : V07Expr(Span);

public sealed record V07SelectExpr(V07Expr Target, ImmutableArray<V07Expr> Coordinates, SourceSpan SelectorSpan, SourceSpan Span) : V07Expr(Span);

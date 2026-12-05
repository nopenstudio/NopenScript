using System.Collections.Immutable;

namespace Nopen.Compiler.Syntax;

public sealed record ProgramSyntax(
    SourceText Source, ImmutableArray<DeclarationSyntax> Declarations,
    ImmutableArray<SyntaxNode> Statements, SourceSpan Extent) : SyntaxNode(Extent);

public sealed record BlockSyntax(
    ImmutableArray<DeclarationSyntax> Declarations, ImmutableArray<SyntaxNode> Statements,
    SourceSpan Extent) : SyntaxNode(Extent);

public sealed record DeclarationSyntax(
    SyntaxToken Name, SignatureSyntax? Signature, BlockSyntax? Body, SourceSpan Extent) : SyntaxNode(Extent);

public sealed record SignatureSyntax(ImmutableArray<SyntaxNode> Types, SourceSpan Extent) : SyntaxNode(Extent);

public enum SuffixRole { Read, Transfer, Configure, Inner, Enter, Explicit }

public readonly record struct SuffixCandidate(
    SuffixRole Role, SourceSpan Base, SourceSpan? Apostrophe, SourceSpan Suffix);

/// <summary>A name surface retains its full spelling and every syntactically possible role split.</summary>
public sealed record NameSyntax(
    ImmutableArray<SyntaxToken> Tokens, ImmutableArray<SuffixCandidate> Candidates,
    SourceSpan Extent) : SyntaxNode(Extent);

public sealed record SelfSyntax(SyntaxToken Token) : SyntaxNode(Token.Span);

public sealed record ParameterSyntax(
    SyntaxToken Ordinal, SyntaxToken Dot, NameSyntax Parameter, SourceSpan Extent) : SyntaxNode(Extent);

public sealed record UnarySyntax(SyntaxToken Operator, SyntaxNode Operand, SourceSpan Extent) : SyntaxNode(Extent);
public sealed record BinarySyntax(
    SyntaxNode Left, SyntaxToken Operator, SyntaxNode Right, SourceSpan Extent) : SyntaxNode(Extent);
public sealed record GroupSyntax(SyntaxNode Value, SourceSpan Extent) : SyntaxNode(Extent);
public sealed record ListSyntax(ImmutableArray<SyntaxNode> Items, SourceSpan Extent) : SyntaxNode(Extent);
public sealed record WithSyntax(
    ImmutableArray<SyntaxNode> Operands, ImmutableArray<SyntaxToken> Separators, SourceSpan Extent) : SyntaxNode(Extent);
public sealed record SelectorSyntax(
    SyntaxNode Base, ImmutableArray<SyntaxNode> Coordinates, SyntaxToken? Subscripts,
    SourceSpan Extent) : SyntaxNode(Extent);

public sealed record QualifiedNameSyntax(
    ImmutableArray<NameSyntax> Segments, ImmutableArray<SyntaxToken> Dots, SourceSpan Extent) : SyntaxNode(Extent);

public sealed record RoleSyntax(SyntaxNode Value, SyntaxToken Suffix, SuffixRole Role, SourceSpan Extent) : SyntaxNode(Extent);

/// <summary>
/// Unbound call surface. Word sequences retain name and suffix alternatives, and commas retain
/// operand boundaries. Selection of names, callable, imposition of roles, and arity belong to binding.
/// </summary>
public sealed record InvocationSyntax(
    ImmutableArray<SyntaxNode> Parts, ImmutableArray<SyntaxToken> Commas, SourceSpan Extent) : SyntaxNode(Extent)
{
    public NameSyntax? Destination { get; init; }
    public ImmutableArray<OperandCallableSplit> TerminalSplits { get; init; } = [];
}

public readonly record struct OperandCallableSplit(SourceSpan Operand, SourceSpan Callable);

public sealed record PipelineSyntax(
    SyntaxNode Argument, SyntaxToken Direction, SyntaxNode Target, SourceSpan Extent) : SyntaxNode(Extent);
public sealed record ExpressionStatementSyntax(SyntaxNode Value, SourceSpan Extent) : SyntaxNode(Extent);
public sealed record BindSyntax(NameSyntax Target, SyntaxToken Colon, SyntaxNode Value, SourceSpan Extent) : SyntaxNode(Extent);
public sealed record EmitSyntax(SyntaxNode Value, SyntaxToken Keep, SourceSpan Extent) : SyntaxNode(Extent);
public sealed record ConditionalSyntax(
    SyntaxNode Condition, SyntaxToken If, SyntaxNode Body, SourceSpan Extent) : SyntaxNode(Extent);
public sealed record RepeatSyntax(SyntaxToken Keyword, SourceSpan Extent) : SyntaxNode(Extent);

/// <summary>Distinct complete syntax derivations over the same statement span.</summary>
public sealed record SyntaxAlternatives(
    ImmutableArray<SyntaxNode> Options, SourceSpan Extent) : SyntaxNode(Extent);

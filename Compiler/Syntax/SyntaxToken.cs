namespace Nopen.Compiler.Syntax;

public enum LiteralKind { Integer, Decimal, Byte, Character, Text }

/// <summary>Numeric spelling stays in the token span. Quoted scalars are decoded without using a terminator.</summary>
public readonly record struct LiteralLexeme(LiteralKind Kind, string? DecodedText);

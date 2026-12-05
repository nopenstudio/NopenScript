namespace Nopen.Compiler.Syntax;

internal static class V6Grammar
{
    // BNF expansion of frozen v6 EBNF. Repetition is left-recursive.
    // Indexed is the selected-operand subset of grouped and uses one syntax node.
    // Role terminals distinguish source-side prefix, joined and spaced contexts.
    public const string Productions = """
@0
@0 @0 declaration
@1
@1 @1 statement
program @0 @1
@3 body
@3 signature body
@2 DOT
@2 COLON @3
declaration CREATE MACRO @2
@4 COMMA type_ref
@5
@5 @5 @4
signature LP RP
signature type_ref @5
type_ref MACRO
type_ref NAME
body LB program RB
statement bind
statement conditional
statement repetition
statement emit
statement command
statement body
statement expression DOT
bind TARGET COLON expression DOT
@6
@6 COLON
@7 body
@7 statement
conditional expression IF @6 @7
repetition REPEAT DOT
@9
@9 joined_role
@8 expression @9
@8 named_postfix spaced_role
@8 prefixed_named
emit @8 KEEP DOT
command invoke DOT
command BARE DOT
command pipeline DOT
pipeline expression RIGHT VERB
pipeline VERB LEFT expression
invoke inner
invoke external
invoke combined
invoke grouped
@10
@10 @10 ENTER
@11
@11 destination
@12
@12 arguments
inner @10 INNER @11 @12 VERB
destination TRANSFER
@14
@14 @14 ENTER
@15 TRANSFER
@15 CONFIGURE
@13 @14 @15
@13 parameter_access
@16
@16 arguments
external @13 @16 VERB
combined NAME WITH operand VERB
@17 postfix joined_role
@17 named_postfix spaced_role
@17 prefixed_named
grouped @17 VERB
@18 COMMA operand
@19
@19 @19 @18
arguments operand @19
@20
@20 joined_role
operand parameter_transfer
operand postfix @20
operand named_postfix spaced_role
operand prefixed_named
@21 ENTER
@21 @21 ENTER
@22
@22 @22 selector
prefixed_named prefix_role named_postfix
prefixed_named @21 prefix_role NAME @22
@24
@24 @24 ENTER
@23 @24 NAME
@23 SELF
@25
@25 @25 selector
named_postfix @23 @25
parameter_access parameter_transfer
parameter_access parameter_value
parameter_transfer ORD PARAM_TRANSFER
@26 PARAM_READ
@26 PARAM_CONFIGURE
parameter_value ORD @26
joined_role JOINED_TRANSFER
joined_role JOINED_CONFIGURE
joined_role JOINED_READ
spaced_role SPACED_TRANSFER
spaced_role SPACED_CONFIGURE
spaced_role SPACED_READ
prefix_role PREFIX_TRANSFER
prefix_role PREFIX_CONFIGURE
prefix_role PREFIX_READ
@27
@27 NOT
expression equality @27
@28 EQ grouping
@29
@29 @28
equality grouping @29
@30 WITH sum
@31
@31 @31 @30
grouping sum @31
@33 PLUS
@33 MINUS
@32 @33 product
@34
@34 @34 @32
sum product @34
@36 STAR
@36 SLASH
@35 @36 unary
@37
@37 @37 @35
product unary @37
unary MINUS unary
unary postfix
@38
@38 @38 selector
postfix primary @38
@39 COMMA expression
@40
@40 @40 @39
selector SUB expression @40 SUB
selector SUBDIGITS
primary literal
primary list_value
primary NAME
primary SELF
primary reference
primary read
primary parameter_value
primary EXPLICIT
primary group
@41 expression
@41 invoke
@41 body
group LP @41 RP
literal INT
literal DEC
literal BYTE
literal CHAR
literal TEXT
@43 COMMA expression
@44
@44 @44 @43
@42 expression @44
@45
@45 @42
list_value LS @45 RS
@46 ENTER
@46 @46 ENTER
reference @46 NAME
@47
@47 @47 ENTER
read @47 READ
""";
}

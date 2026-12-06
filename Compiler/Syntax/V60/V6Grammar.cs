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
bind SELF COLON expression DOT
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
@23
@23 @23 selector
@22 NAME @23
@22 qualified_selection
prefixed_named prefix_role named_postfix
prefixed_named @21 prefix_role @22
@25
@25 @25 ENTER
@24 @25 NAME
@24 SELF
@26
@26 @26 selector
@27
@27 @27 ENTER
named_postfix @24 @26
named_postfix @27 qualified_selection
parameter_access parameter_transfer
parameter_access parameter_value
parameter_transfer ORD PARAM_TRANSFER
@28 PARAM_READ
@28 PARAM_CONFIGURE
parameter_value ORD @28
joined_role JOINED_TRANSFER
joined_role JOINED_CONFIGURE
joined_role JOINED_READ
spaced_role SPACED_TRANSFER
spaced_role SPACED_CONFIGURE
spaced_role SPACED_READ
prefix_role PREFIX_TRANSFER
prefix_role PREFIX_CONFIGURE
prefix_role PREFIX_READ
@29
@29 NOT
expression equality @29
@30 EQ grouping
@31
@31 @30
equality grouping @31
@32 WITH sum
@33
@33 @33 @32
grouping sum @33
@35 PLUS
@35 MINUS
@34 @35 product
@36
@36 @36 @34
sum product @36
@38 STAR
@38 SLASH
@37 @38 unary
@39
@39 @39 @37
product unary @39
unary MINUS unary
unary postfix
@40
@40 @40 selector
@41
@41 @41 ENTER
postfix primary @40
postfix @41 qualified_selection
@42 selector
@42 @42 selector
qualified_selection QUALIFIED_NAME @42
@43 COMMA expression
@44
@44 @44 @43
selector SUB expression @44 SUB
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
@45 expression
@45 invoke
@45 body
group LP @45 RP
literal INT
literal DEC
literal BYTE
literal CHAR
literal TEXT
@47 COMMA expression
@48
@48 @48 @47
@46 expression @48
@49
@49 @46
list_value LS @49 RS
@50 ENTER
@50 @50 ENTER
reference @50 NAME
@51
@51 @51 ENTER
read @51 READ
""";
}

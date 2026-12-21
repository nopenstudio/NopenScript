import assert from 'node:assert/strict';
import { readFileSync, writeFileSync } from 'node:fs';

const base = new URL('../', import.meta.url);
const source = new URL('Specifications/v6.0/grammar.ebnf', base);
const target = new URL('Compiler/Syntax/V60/V6Grammar.cs', base);
const catalogue = JSON.parse(readFileSync(new URL('Specifications/v6.0/operators.json', base), 'utf8'));
const scanner = readFileSync(new URL('Compiler/Syntax/V60/SourceCategories.cs', base), 'utf8');
const scannerRoles = Object.fromEntries([...scanner.matchAll(/\(SuffixRole\.([A-Za-z]+), \[([^\]]+)\]\)/g)]
  .map(([, role, array]) => [role, JSON.parse('[' + array + ']')]));
assert.deepEqual(scannerRoles, Object.fromEntries(Object.entries(catalogue.families)
  .map(([role, record]) => [role, record.spellings])));
let grammar = readFileSync(source, 'utf8');

function refine(before, after) {
  assert(grammar.includes(before), 'Frozen grammar no longer matches frontend refinement');
  grammar = grammar.replace(before, after);
}

// Indexed syntax is a selected-postfix subset of grouped syntax. Represent it
// once. The selector and role children still distinguish the operand shape.
refine(' | indexed\n', '\n');
const indexed = grammar.split('\n').find(line => line.startsWith('indexed: '));
assert(indexed);
refine(indexed + '\n', '');

// Specialize each lexical transfer of a role. The generic joined forms can
// follow any valid postfix, while separate roles require a named postfix.
refine('expression role? | prefixed_named',
  'expression joined_role? | named_postfix spaced_role | prefixed_named');
refine('postfix role | prefixed_named',
  'postfix joined_role | named_postfix spaced_role | prefixed_named');
refine('postfix role? | prefixed_named',
  'postfix joined_role? | named_postfix spaced_role | prefixed_named');
refine('prefixed_named: role named_postfix | "ENTER"+ role',
  'prefixed_named: prefix_role named_postfix | "ENTER"+ prefix_role');
refine('prefix_role "NAME" selector*', 'prefix_role ("NAME" selector* | qualified_selection)');
refine('named_postfix: ("ENTER"* "NAME" | "SELF") selector*',
  'named_postfix: ("ENTER"* "NAME" | "SELF") selector* | "ENTER"* qualified_selection');
refine('postfix: primary selector*',
  'postfix: primary selector* | "ENTER"* qualified_selection\nqualified_selection: "QUALIFIED_NAME" selector+');
refine('role: "R_TRANSFER" | "R_CONFIGURE" | "R_READ"',
  ['joined', 'spaced', 'prefix'].map(mode => mode + '_role: ' +
    ['TRANSFER', 'CONFIGURE', 'READ'].map(role => '"' + mode.toUpperCase() + '_' + role + '"').join(' | ')
  ).join('\n'));

const rules = [];
let generated = 0;
const allocate = () => '@' + generated++;
for (const line of grammar.trim().split('\n')) {
  const [head, body] = line.split(': ');
  assert(head && body);
  const tokens = body.match(/"[A-Z_]+"|[a-z_]+|[?*+|()]/g);
  assert.equal(tokens.join(''), body.replaceAll(/\s+/g, ''));
  let cursor = 0;

  function expression() {
    const choices = [[]];
    while (cursor < tokens.length && tokens[cursor] !== ')') {
      if (tokens[cursor] === '|') {
        cursor++;
        choices.push([]);
        continue;
      }

      let symbol = tokens[cursor++].replaceAll('"', '');
      if (symbol === '(') {
        symbol = allocate();
        for (const branch of expression())
          rules.push([symbol, ...branch]);
        assert.equal(tokens[cursor++], ')');
      }

      if (['?', '*', '+'].includes(tokens[cursor])) {
        const quantifier = tokens[cursor++];
        const repetition = allocate();
        rules.push(quantifier === '+' ? [repetition, symbol] : [repetition]);
        rules.push(quantifier === '?' ? [repetition, symbol] : [repetition, repetition, symbol]);
        symbol = repetition;
      }
      choices.at(-1).push(symbol);
    }
    return choices;
  }

  for (const choice of expression())
    rules.push([head, ...choice]);
  assert.equal(cursor, tokens.length);
}

const generatedSource = `namespace Nopen.Compiler.Syntax;

internal static class V6Grammar
{
    // BNF expansion of frozen v6 EBNF. Repetition is left-recursive.
    // Indexed is the selected-operand subset of grouped and uses one syntax node.
    // Role terminals distinguish source-side prefix, joined and spaced contexts.
    public const string Productions = """
${rules.map(r => r.join(' ')).join('\n')}
""";
}
`;
if (process.argv.includes('--check')) assert.equal(readFileSync(target, 'utf8'), generatedSource);
else writeFileSync(target, generatedSource);

"""Bounded NS-003 source conformance probe, separate from Compiler and Runtime."""
from copy import deepcopy
from dataclasses import dataclass
from hashlib import sha256
from itertools import product
from pathlib import Path
import ast
import json
import re
import unicodedata

from lark import Lark, Tree, UnexpectedInput

ROOT = Path(__file__).resolve().parents[3]
SPEC = ROOT / "Specifications/NS-003-SOZ-DIZIMI-v0.3.md"
GRAMMAR = SPEC.read_text().split("~~~ebnf\n", 1)[1].split("\n~~~", 1)[0]
PARSER = Lark(GRAMMAR, start="program", parser="earley", lexer="basic",
              ambiguity="explicit", keep_all_tokens=True, propagate_positions=True)
WORDS = dict(zip("oluştur fiil nesne bu ise değil tekrarla tut dön".split(),
                 "CREATE CALLABLE TYPE SELF IF NOT REPEAT KEEP RETURN".split()))
MARKS = dict(zip("{ } ( ) ; . : , ~ = >> << + - * /".split(),
                 "LB RB LP RP SEMI DOT COLON COMMA TILDE EQ RIGHT LEFT PLUS MINUS STAR SLASH".split()))
SUFFIXES = {
    "READ": "ın in un ün nın nin nun nün", "TRANSFER": "a e ya ye",
    "MANAGE": "ı i u ü yı yi yu yü nı ni nu nü", "INNER": "dan den tan ten ndan nden",
    "SCOPE": "daki deki taki teki ndaki ndeki", "EXPLICIT": "mek mak",
}
SUFFIXES = {tag: set(forms.split()) for tag, forms in SUFFIXES.items()}
ARITH = {"PLUS": "Add", "MINUS": "Subtract", "STAR": "Multiply", "SLASH": "Divide", "EQ": "Equal"}
LIMIT = 16384


def key(s):
    return unicodedata.normalize("NFC", " ".join(s.split())).translate(str.maketrans("Iİ", "ıi")).lower()


@dataclass(frozen=True)
class Token:
    tag: str
    value: object
    start: int
    end: int


class Rejected(Exception):
    def __init__(self, code, offset):
        self.code = code
        self.offset = offset


class Deferred(Exception):
    pass


def letter(c):
    return unicodedata.category(c).startswith("L")


def continuation(c):
    return c == "_" or unicodedata.category(c)[0] in "LM" or unicodedata.category(c) == "Nd"


def lex(source):
    i = int(source.startswith("\ufeff"))
    word_end = -1
    while i < len(source):
        c = source[i]
        if c in " \t\r\n":
            i += 1
            continue
        if source.startswith("//", i):
            end = source.find("\n", i)
            i = len(source) if end == -1 else end
            continue
        start = i
        if c == "|":
            i = source.find("|", i + 1)
            if i < 0:
                raise Rejected("E_TAG", start)
            value = source[start + 1:i]
            if (value != value.strip() or "\n" in value or "\r" in value or not value or
                any(not letter(w[0]) or not all(map(continuation, w[1:])) for w in value.split())):
                raise Rejected("E_TAG", start)
            i += 1
            yield Token("MACRO", " ".join(value.split()), start, i)
        elif letter(c):
            i += 1
            while i < len(source) and continuation(source[i]):
                i += 1
            while i + 1 < len(source) and source[i] == "." and letter(source[i + 1]):
                i += 2
                while i < len(source) and continuation(source[i]):
                    i += 1
            if i < len(source) and source[i] in "'’":
                offset = i
                i += 1
                while i < len(source) and letter(source[i]):
                    i += 1
                if i == offset + 1 or key(source[offset + 1:i]) not in set().union(*SUFFIXES.values()):
                    raise Rejected("E_TAG", offset)
            word_end = i
            yield Token("WORD", source[start:i], start, i)
        elif c == '"' or (c == "'" and start != word_end):
            quote = c
            i += 1
            while i < len(source) and source[i] not in (quote, "\n", "\r"):
                if source[i] == "\\":
                    i += 1
                    if i >= len(source) or source[i] not in "\\\"'nrt":
                        raise Rejected("E_LITERAL", i)
                i += 1
            if i >= len(source) or source[i] != quote:
                raise Rejected("E_LITERAL", start)
            try:
                value = ast.literal_eval(source[start:i + 1])
            except (ValueError, SyntaxError):
                raise Rejected("E_LITERAL", start) from None
            if quote == "'" and len(value) != 1:
                raise Rejected("E_LITERAL", start)
            i += 1
            yield Token("CHAR" if quote == "'" else "TEXT", value, start, i)
        elif c in "0123456789":
            regex = r"0x[0-9a-fA-F]{2}(?![0-9A-Za-z])|[0-9]+\.[0-9]+|[0-9]+"
            number = re.match(regex, source[i:])[0]
            i += len(number)
            tag = "BYTE" if number.startswith("0x") else "DEC" if "." in number else "INT"
            if i < len(source) and continuation(source[i]):
                raise Rejected("E_TAG", i)
            value = int(number, 16) if tag == "BYTE" else float(number) if tag == "DEC" else int(number)
            yield Token(tag, value, start, i)
        else:
            raw = source[i:i + 2] if source[i:i + 2] in (">>", "<<") else c
            if raw not in MARKS:
                raise Rejected("E_TAG", i)
            i += len(raw)
            if raw == "." and i < len(source) and source[i] not in " \t\r\n}" and not source.startswith("//", i):
                raise Rejected("E_TAG", start)
            yield Token(MARKS[raw], raw, start, i)


def projections(tokens, names, aliases):
    """Enumerate lexically possible tag paths, with no longest-name preference."""
    def choices(i):
        current = tokens[i]
        following = tokens[i + 1:i + 2]
        if current.tag == "INT" and following and following[0].tag == "DOT" and current.end == following[0].start:
            yield i + 2, Token("ORD", current.value, current.start, following[0].end)
        word = key(str(current.value))
        if current.tag == "WORD" and word == "bu" and following and following[0].tag == "COLON":
            yield i + 1, Token("TARGET", "bu", current.start, current.end)
            return
        if current.tag != "WORD":
            yield i + 1, current
        elif word in WORDS or word in aliases:
            yield i + 1, Token(WORDS.get(word) or MARKS[aliases[word]], word, current.start, current.end)
        elif "." in word:
            yield i + 1, Token("QNAME", word, current.start, current.end)
        else:
            parts = []
            for j in range(i, len(tokens)):
                t = tokens[j]
                if t.tag != "WORD" or key(t.value) in WORDS or key(t.value) in aliases:
                    break
                parts.append(t.value)
                name = key(" ".join(parts))
                nxt = tokens[j + 1].tag if j + 1 < len(tokens) else ""
                if not any(a in name for a in "'’") and (j == i or name in names):
                    tag = "TARGET" if nxt == "COLON" else "NAME"
                    if i and tokens[i - 1].tag == "WORD" and key(tokens[i - 1].value) == "tut":
                        tag = "TARGET"
                    yield j + 1, Token(tag, name, current.start, t.end)
                    if tag == "NAME":
                        yield j + 1, Token("VERB", name, current.start, t.end)
                bare = name.replace("’", "'")
                for role, endings in SUFFIXES.items():
                    if "'" in bare:
                        base, form = bare.rsplit("'", 1)
                        if form in endings:
                            yield j + 1, Token(role, base, current.start, t.end)
                    else:
                        for form in sorted(endings):
                            if bare.endswith(form):
                                base = bare[:-len(form)]
                                if base and (base in names or (role == "MANAGE" and base == "satırı")):
                                    yield j + 1, Token(role, base, current.start, t.end)
                if bare in {"satırını", "satırı'nı"}:
                    yield j + 1, Token("ROW", "satırı", current.start, t.end)
                if any(a in bare for a in "'’"):
                    break

    def walk(i, path):
        if i == len(tokens):
            yield path
        else:
            for j, t in choices(i):
                yield from walk(j, path + [t])
    yield from walk(0, [])


def expand(tree):
    if not isinstance(tree, Tree):
        yield tree
    elif tree.data == "_ambig":
        for child in tree.children:
            yield from expand(child)
    else:
        for children in product(*(expand(child) for child in tree.children)):
            yield Tree(tree.data, list(children), tree.meta)


def position(source, offset):
    return [source.count("\n", 0, offset) + 1, offset - source.rfind("\n", 0, offset)]


def publish_tree(tree, path, source):
    mapping = {}
    offset = 0
    for token in path:
        mapping[offset] = token
        offset += len(token.tag) + 1

    def visit(node):
        if not isinstance(node, Tree):
            t = mapping[node.start_pos]
            return [t.tag, t.value, position(source, t.start), position(source, t.end)]
        return [str(node.data), *map(visit, node.children)]
    return visit(tree)


def environment(data, name):
    found = data[name]
    result = environment(data, found["extends"]) if "extends" in found else {}
    for k, value in found.items():
        if k != "extends":
            result[k] = (result.get(k, {}) | value) if isinstance(value, dict) else deepcopy(value)
    return result


def tags(node, tag):
    return [child for child in node[1:] if child[0] == tag]


class Binder:
    def __init__(self, env, source):
        self.env, self.source = env, source
        self.names = {key(n): n for n in env.get("roots", {}) | env.get("values", {}) | env.get("local", {})}
        self.links = {n: n for n in self.names}
        self.values = {key(n): deepcopy(v) for n, v in env.get("values", {}).items()}
        self.types = {key(n): t for n, t in env.get("roots", {}).items()}
        self.children = {key(n): v for n, v in env.get("children", {}).items()}
        self.names.update({key(n): n.rsplit("/", 1)[-1] for n in env.get("children", {})})
        self.types.update({key(n): v for n, v in env.get("children", {}).items() if isinstance(v, str)})
        self.local = {key(n): v for n, v in env.get("local", {}).items()}
        self.grants = {key(n): set(roles) for n, roles in env.get("grants", {}).items()}
        self.limits = deepcopy(self.grants)
        self.entity_grants = deepcopy(self.grants)
        self.external = {}
        for ident, arity in env.get("external", {}).items():
            role, family, *name = ident.split(":")
            self.external[role, key(family), key(":".join(name))] = arity
        self.symbolic = env.get("symbolic", False)
        self.families = env.get("families", {})
        self.scopes = []
        self.receiver = None
        self.frame = False
        self.static_depth = 0
        self.observations = []
        self.source_callables = {}
        self.next_id = 0

    def fail(self, code, token):
        row, col = token[2]
        lines = self.source.splitlines(keepends=True)
        raise Rejected(code, sum(map(len, lines[:row - 1])) + col - 1)

    def require(self, path, role, token, entity=None):
        if role not in self.grants.get(path, set()) or (
            entity is not None and role not in self.entity_grants.get(entity, set())
        ):
            self.fail("E_PERMISSION", token)

    def lookup(self, token, scope=None):
        name = token[1]
        if scope is not None:
            path = f"{scope}/{name}"
            if path not in self.children:
                self.fail("E_NOT_FOUND", token)
            return path, path
        for names in reversed(self.scopes):
            if name in names:
                return names[name], self.links[names[name]]
        if name == "bu" and self.receiver:
            return self.receiver
        if name not in self.links:
            self.fail("E_NOT_FOUND", token)
        return name, self.links[name]

    def name(self, identity):
        return self.names.get(identity, identity.rsplit("/", 1)[-1])

    def flatten(self, tree):
        """Build an observable semantic AST without executing callable bodies."""
        kind = tree[0]
        nodes = tree[1:]
        if kind in {"statement", "expression", "equality", "sum", "product", "unary", "primary", "literal"}:
            content = [n for n in nodes if n[0] not in {"LP", "RP", "DOT", "SEMI"}]
            if kind == "statement" and nodes[-1][0] == "DOT":
                term = content[0]
                while term[0] in {"expression", "equality", "sum", "product", "unary", "primary"} and len(term) == 2:
                    term = term[1]
                if term[0] == "NAME":
                    return self.local_call(term)
            if len(content) == 1:
                return self.flatten(content[0])
            if content[0][0] == "MINUS":
                return ["Negate", self.flatten(content[1])]
            left = self.flatten(content[0])
            rest = content[1:]
            while rest:
                if rest[0][0] == "NOT":
                    left = ["Not", left]
                    break
                left = [ARITH[rest[0][0]], left, self.flatten(rest[1])]
                rest = rest[2:]
            return left
        if kind == "program":
            return ["Program", *self.program(nodes)]
        if kind == "list_value":
            return ["List", [self.flatten(n) for n in nodes if n[0] == "expression"]]
        if kind in {"INT", "TEXT", "CHAR", "BYTE", "DEC"}:
            return [kind, nodes[0]] if kind not in {"INT", "TEXT"} else nodes[0]
        if kind == "NAME":
            path, identity = self.lookup(tree)
            self.require(path, "Access", tree, identity)
            return ["Access", path, identity]
        if kind == "SELF":
            if not self.receiver:
                self.fail("E_CONTEXT", tree)
            return ["Access", *self.receiver]
        if kind in {"read", "invoke"}:
            return self.selection(tree)
        if kind == "assignment":
            target, expression = nodes[0], nodes[2]
            if target[1] == "bu" and not self.receiver:
                self.fail("E_CONTEXT", target)
            path, prior = self.lookup(target)
            self.require(path, "Bind", target, prior if target[1] == "bu" else None)
            value = self.flatten(expression)
            if not self.frame and not self.static_depth:
                identity = value[2] if isinstance(value, list) and value[0] == "Access" else self.fresh(value)
                source_path = value[1] if isinstance(value, list) and value[0] == "Access" else None
                allowed = self.limits.get(path, set())
                delegated = self.entity_grants.get(identity, set())
                if source_path is not None:
                    delegated = delegated & self.grants.get(source_path, set())
                # Bind belongs to the slot; other roles are bounded by both paths and entity.
                self.grants[path] = (allowed & {"Bind"}) | ((allowed - {"Bind"}) & delegated)
                self.links[path] = identity
                self.observations.append(["Bind", path, prior, identity, prior in self.links.values()])
            return ["Bind", path, value]
        if kind in {"repeat", "result"}:
            if not self.frame:
                self.fail("E_CONTEXT", nodes[0])
            return ["Repeat"] if kind == "repeat" else ["Return", *map(self.flatten, tags(tree, "expression"))]
        if kind == "conditional":
            value = self.flatten(nodes[0])
            self.static_depth += 1
            try:
                branch = self.flatten(nodes[-1])
            finally:
                self.static_depth -= 1
            return ["If", value, branch]
        if kind == "body":
            return ["Body", self.flatten(nodes[1])]
        if kind == "retention":
            self.fail("E_DEFERRED", nodes[1])
        if kind == "pipeline":
            verb = tags(tree, "verb_ref")[0][1]
            args = [self.flatten(tags(tree, "expression")[0])]
            sig = self.external.get(("Pipeline", verb[1], ""))
            if sig is None:
                self.fail("E_NOT_FOUND", verb)
            self.require(verb[1], "Pipeline", verb)
            self.signature(sig, args, verb)
            return ["Pipeline", verb[1], list(map(self.arg, args))]
        raise Deferred(f"AST_{kind}")

    def fresh(self, value):
        self.next_id += 1
        identity = f"@{self.next_id}"
        self.values[identity] = self.value(value)
        self.entity_grants[identity] = {"Access", "Read"}
        return identity

    def program(self, nodes):
        declarations = [n for n in nodes if n[0] == "declaration"]
        current = dict(self.scopes[-1]) if self.frame and self.scopes and self.env.get("_params") else {}
        self.env["_params"] = False
        existing = set(current)
        prior_prefix = self.env.get("_prefix", "")
        for n in declarations:
            token = tags(n, "MACRO")[0]
            k = key(token[1])
            if k in existing:
                self.fail("E_DUPLICATE", token)
            existing.add(k)
            npath = f"{prior_prefix}/{k}" if prior_prefix else k
            current[k] = npath
            self.names[npath] = token[1]
            self.links[npath] = npath
            self.values[npath] = []
            self.grants[npath] = {"Access", "Bind", "Read", "Enter", "Inner", "Call"}
            self.limits[npath] = set(self.grants[npath])
            self.entity_grants[npath] = set(self.grants[npath])
            if tags(n, "CALLABLE"):
                params = tags(n, "params")
                self.local[npath] = {"args": ["*"] * len(tags(params[0], "MACRO")) if params else []}
            if prior_prefix:
                self.children[npath] = self.local.get(npath, "NESNE")
        self.scopes.append(current)
        output = []
        for n in declarations:
            name = tags(n, "MACRO")[0]
            npath = current[key(name[1])]
            params = tags(tags(n, "params")[0], "MACRO") if tags(n, "params") else []
            parameter_map = {}
            for tag in params:
                k = key(tag[1])
                if k in parameter_map:
                    self.fail("E_DUPLICATE", tag)
                parameter_map[k] = f"{npath}/@{k}"
                self.links[parameter_map[k]] = parameter_map[k]
                self.grants[parameter_map[k]] = {"Access", "Read"}
                self.entity_grants[parameter_map[k]] = {"Access", "Read"}
            if tags(n, "TYPE"):
                record = self.families.get(key(name[1]))
                if record:
                    signature = record["role"], key(record["type"]), key(name[1])
                    if len(params) != len(record["args"]):
                        self.fail("E_ARITY", name)
                    if signature in self.external:
                        self.fail("E_DUPLICATE", name)
                    self.external[signature] = record["args"]
                    self.source_callables[signature] = [p[1] for p in params]
            prior_frame, self.frame = self.frame, bool(tags(n, "CALLABLE")) or self.frame
            prior_receiver = self.receiver
            if tags(n, "TYPE"):
                self.receiver = ("@bu", "@bu")
                self.grants["@bu"] = {"Access", "Read"}
                self.entity_grants["@bu"] = {"Access", "Read"}
            self.env["_prefix"] = npath
            self.scopes.append(parameter_map)
            self.env["_params"] = True
            bodies = tags(n, "body")
            body = self.flatten(bodies[0]) if bodies else ["Body", ["Program"]]
            self.scopes.pop()
            self.env["_params"] = False
            self.env["_prefix"] = prior_prefix
            self.frame, self.receiver = prior_frame, prior_receiver
            output.append(["Fiil" if tags(n, "CALLABLE") else "Declaration",
                           name[1], [p[1] for p in params], bool(tags(n, "TYPE")), body])
        output.extend(self.flatten(n) for n in nodes if n[0] != "declaration")
        self.scopes.pop()
        return output

    def local_call(self, token):
        path, entity = self.lookup(token)
        if entity not in self.local:
            self.fail("E_NOT_CALLABLE", token)
        self.require(path, "Inner", token, entity)
        self.signature(self.local[entity]["args"], [], token)
        return ["CallLocal", self.name(entity), []]

    def selection(self, tree):
        hops = []
        scope = None
        for token in tags(tree, "SCOPE"):
            path, entity = self.lookup(token, scope)
            self.require(path, "Enter", token, entity)
            hops.append(["Enter", self.name(path)])
            scope = entity
        role = tree[-1]
        if role[0] == "EXPLICIT":
            return self.local_call(role)
        if tree[0] == "read":
            path, entity = self.lookup(role, scope)
            self.require(path, "Read", role, entity)
            return ["Read", hops, self.name(path)]
        kind, token, *tail = role
        verb = role[-1]
        path, entity = self.lookup(token, scope)
        args = [self.flatten(n) for n in tags(tags(role, "args")[0], "expression")] if tags(role, "args") else []
        if kind == "inner":
            self.require(path, "Inner", token, entity)
            callee_path = f"{entity}/{verb[1]}"
            callee = self.children.get(callee_path)
            if callee is None:
                self.fail("E_NOT_FOUND", verb)
            if not isinstance(callee, dict):
                self.fail("E_NOT_CALLABLE", verb)
            self.require(callee_path, "Call", verb, callee_path)
            self.signature(callee["args"], args, verb)
            destination = None
            for receiver in tags(role, "TRANSFER"):
                dest_path, dest_id = self.lookup(receiver)
                self.require(dest_path, "Transfer", receiver, dest_id)
                if self.types.get(dest_id) != callee.get("destination"):
                    self.fail("E_TYPE", receiver)
                destination = self.name(dest_path)
            if callee.get("destination") and destination is None:
                self.fail("E_ARITY", verb)
            return ["CallInner", hops, self.name(path), self.verb_name(verb), list(map(self.arg, args)), destination]
        mode = kind.capitalize()
        target = [mode, hops, self.name(path), self.verb_name(verb), list(map(self.arg, args))]
        family = self.types.get(entity, "")
        if token[0] == "READ":
            self.require(path, "Read", token, entity)
            ordinal = tail[0]
            index = ordinal[1]
            self.require(path, f"RowConfigure:{index}", ordinal, entity)
            family = "Satır"
            values = self.values.get(entity, [])
            if not 1 <= index <= len(values):
                self.fail("E_INDEX", ordinal)
            if values[index - 1] is None:
                self.fail("E_NULL_SLOT", ordinal)
            target = [mode, ["Row", ["Read", hops, self.name(path)], index], self.verb_name(verb), []]
        else:
            self.require(path, mode, token, entity)
        identity = (mode, key(family), verb[1])
        if identity not in self.external:
            conflict = any((f, n) == identity[1:] for _, f, n in self.external)
            self.fail("E_PERMISSION" if conflict else "E_NOT_FOUND", token if conflict else verb)
        self.signature(self.external[identity], args, verb)
        if identity in self.source_callables:
            self.observations.append({"receiver": entity,
                                      "parameters": dict(zip(self.source_callables[identity], args))})
        effect = self.env.get("effects", {}).get(":".join(identity))
        if token[0] == "READ" and self.symbolic and not self.frame and not self.static_depth and effect == "clear-slot":
            values[index - 1] = None
            self.observations.append({"length": len(values), "index": index, "slot": values[index - 1]})
        if mode == "Transfer" and self.symbolic and not self.frame and not self.static_depth and effect == "append":
            store = self.values.setdefault(entity, [])
            for argument in args:
                value = self.value(argument)
                store.extend(value if isinstance(value, list) else [value])
            self.observations.append({"transfer_target": entity, "value": deepcopy(store)})
        return target

    def verb_name(self, tok):
        return self.env.get("spellings", {}).get(tok[1], tok[1])

    def arg(self, expr):
        if not isinstance(expr, list):
            return expr
        return expr

    def signature(self, types, args, token):
        if len(types) != len(args):
            self.fail("E_ARITY", token)
        for kind, arg in zip(types, args):
            if kind == "*":
                continue
            actual = self.value(arg)
            if isinstance(actual, list):
                actual = actual[0] if len(actual) == 1 else actual
            name = "Tam Sayı" if type(actual) is int else "Yazı" if isinstance(actual, str) else None
            if name not in kind.split("|"):
                self.fail("E_TYPE", token)

    def value(self, expr):
        if not isinstance(expr, list):
            return expr
        if expr[0] == "Access":
            path, entity = expr[1:]
            if "Read" not in self.grants.get(path, set()) or "Read" not in self.entity_grants.get(entity, set()):
                raise Rejected("E_PERMISSION", 0)
            return deepcopy(self.values.get(entity, []))
        if expr[0] == "List":
            return list(map(self.value, expr[1]))
        if expr[0] in {"DEC", "CHAR", "BYTE"}:
            return expr[1]
        if expr[0] == "Negate":
            value = self.value(expr[1])
            value = value if isinstance(value, list) else [value]
            offset = next((token.start for token in lex(self.source) if token.tag == "MINUS"), 0)
            if len(value) != 1 or type(value[0]) not in (int, float):
                raise Rejected("E_TYPE", offset)
            if type(value[0]) is int and not -(2**63) <= -value[0] < 2**63:
                raise Rejected("E_RANGE", offset)
            return [-value[0]]
        if expr[0] in ARITH.values():
            a, b = map(self.value, expr[1:])
            a = a if isinstance(a, list) else [a]
            b = b if isinstance(b, list) else [b]
            op = expr[0]
            symbol = {v: k for k, v in ARITH.items()}[op]
            offset = next((token.start for token in lex(self.source) if token.tag == symbol), 0)
            if op == "Add" and (not a or not b):
                raise Rejected("E_EMPTY", offset)
            if op == "Add" and max(len(a), len(b)) > 1:
                return a + b
            if len(a) != 1 or len(b) != 1:
                raise Rejected("E_TYPE", offset)
            a, b = a[0], b[0]
            if op == "Divide" and b == 0:
                raise Rejected("E_DIV_ZERO", offset)
            if op == "Equal":
                return [int(type(a) is type(b) and a == b)]
            if op == "Add" and isinstance(a, str) and isinstance(b, str):
                return [a + b]
            if type(a) not in (int, float) or type(b) not in (int, float):
                raise Rejected("E_TYPE", offset)
            result = {"Add": lambda: a+b, "Subtract": lambda: a-b, "Multiply": lambda: a*b,
                      "Divide": lambda: ((abs(a)//abs(b)) * (-1 if (a < 0) != (b < 0) else 1))
                      if type(a) is type(b) is int else a/b}[op]()
            if type(result) is int and not -(2**63) <= result < 2**63:
                raise Rejected("E_RANGE", offset)
            return [result]
        raise Deferred(f"VALUE_{expr[0]}")


def parse_source(source, env):
    tokens = list(lex(source))
    aliases = {key(n): v for n, v in env.get("aliases", {}).items()}
    names = {key(n.rsplit("/", 1)[-1]) for category in ("roots", "values", "children", "local")
             for n in env.get(category, {})}
    names |= {key(n.rsplit(":", 1)[-1]) for n in env.get("external", {})}
    names |= {key(str(t.value)) for t in tokens if t.tag == "MACRO"}
    for alias, target in aliases.items():
        if alias in WORDS or target not in MARKS or any(alias in n.split() for n in names):
            raise Rejected("E_ALIAS", next((t.start for t in tokens if key(str(t.value)) == alias), 0))
    for t in tokens:
        if t.tag == "MACRO" and (set(key(t.value).split()) & (WORDS.keys() | aliases.keys())):
            raise Rejected("E_TAG", t.start)
    best_parse = Rejected("E_PARSE", 0)
    failures, deferred = [], []
    accepted = {}
    for attempt, path in enumerate(projections(tokens, names, aliases)):
        if attempt >= LIMIT:
            raise Deferred("CANDIDATE_LIMIT")
        try:
            result = PARSER.parse(" ".join(t.tag for t in path))
        except UnexpectedInput as error:
            idx = error.pos_in_stream
            if idx is None or idx < 0:
                failure = len(source)
            else:
                offset = 0
                failure = len(source)
                for t in path:
                    if offset >= idx:
                        failure = t.start
                        break
                    offset += len(t.tag) + 1
            if failure > best_parse.offset:
                best_parse = Rejected("E_PARSE", failure)
            continue
        for tree in expand(result):
            syntax = publish_tree(tree, path, source)
            binder = Binder(deepcopy(env), source)
            try:
                bound = binder.flatten(syntax)
            except Rejected as error:
                failures.append(error)
            except Deferred as error:
                deferred.append(error)
            else:
                accepted.setdefault(json.dumps(bound, ensure_ascii=False, sort_keys=True),
                                    (bound, syntax, binder, path))
    if len(accepted) > 1:
        paths = [entry[3] for entry in accepted.values()]
        for columns in zip(*paths):
            if len(set(columns)) > 1:
                raise Rejected("E_AMBIG", min(t.start for t in columns))
        raise Rejected("E_AMBIG", paths[0][0].start)
    if deferred:
        raise deferred[0]
    if accepted:
        bound, syntax, binder, _ = next(iter(accepted.values()))
        return bound, syntax, binder
    if failures:
        precedence = {"E_PERMISSION": 0, "E_DUPLICATE": 0, "E_ARITY": 1, "E_TYPE": 2,
                      "E_NOT_CALLABLE": 3, "E_NOT_FOUND": 4}
        raise min(failures, key=lambda e: (precedence.get(e.code, 0), e.offset, e.code))
    raise best_parse


def source_tokens(node):
    if len(node) == 4 and isinstance(node[2], list) and len(node[2]) == 2 and all(type(i) is int for i in node[2]):
        yield node
    else:
        for child in node[1:]:
            yield from source_tokens(child)


def evidence(source, result, syntax):
    serialized = json.dumps(syntax, ensure_ascii=False, separators=(",", ":"))
    return {"ast": result, "span": [[1, 1], position(source, len(source))],
            "syntax_sha256": sha256(serialized.encode()).hexdigest()}

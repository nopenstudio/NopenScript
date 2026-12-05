"""Bounded, test-only source and contract probe. No bytecode or callable execution."""
from copy import deepcopy
from dataclasses import dataclass
from itertools import islice
import ast
import json
import math
from pathlib import Path
import re
import unicodedata

from lark import Lark, UnexpectedInput

from prototype import Token, Deferred, Rejected, expand, publish_tree, key, position

SPEC = Path(__file__).resolve().parents[3] / "Specifications/NS-003-SOZ-DIZIMI-v0.4.md"
GRAMMAR = SPEC.read_text().split("~~~ebnf\n", 1)[1].split("\n~~~", 1)[0]
PARSER = Lark(GRAMMAR, start="program", parser="earley", lexer="basic",
              ambiguity="explicit", keep_all_tokens=True, propagate_positions=True)
STOPS = dict(zip("{ } [ ] ( ) _ . : , = >> << + - * /".split(),
                 "LB RB LS RS LP RP SUB DOT COLON COMMA EQ RIGHT LEFT PLUS MINUS STAR SLASH".split()))
WORDS = dict(zip("oluştur ise değil tekrarla tut ile bu".split(),
                 "CREATE IF NOT REPEAT KEEP WITH SELF".split()))
ENDINGS = {
    "READ": "ın in un ün nın nin nun nün", "TRANSFER": "a e ya ye",
    "CONFIGURE": "ı i u ü yı yi yu yü nı ni nu nü", "INNER": "dan den tan ten ndan nden",
    "ENTER": "daki deki taki teki ndaki ndeki",
}
ENDINGS = {role: forms.split() for role, forms in ENDINGS.items()}
SUBS = "₀₁₂₃₄₅₆₇₈₉"
MARK = SUBS + "_"
VALUE_TAGS = {"INT", "DEC", "BYTE", "CHAR", "TEXT"}
OPERATORS = {"PLUS": "+", "MINUS": "-", "STAR": "*", "SLASH": "/", "EQ": "="}
LIMIT = 16384


def fail(code, offset):
    raise Rejected(code, offset)


def name_end(s, i):
    while i < len(s) and s[i] not in MARK and (
        unicodedata.category(s[i])[0] in "LM" or unicodedata.category(s[i]) == "Nd"
    ):
        i += 1
    return i


def lex(s):
    i = int(s.startswith("\ufeff"))
    while i < len(s):
        start = i
        c = s[i]
        if c in " \t\r\n":
            i += 1
            continue
        if s.startswith("//", i):
            end = s.find("\n", i)
            i = len(s) if end < 0 else end
            continue
        if c == "|":
            end = s.find("|", i + 1)
            name = s[i + 1:end]
            if (end < 0 or name != name.strip() or "\n" in name or not name or
                any(not w[0].isalpha() or name_end(w, 0) != len(w) for w in name.split())):
                fail("E_TAG", i)
            i = end + 1
            yield Token("MACRO", key(name), start, i)
        elif c.isalpha():
            i = name_end(s, i + 1)
            while i + 1 < len(s) and s[i] == "." and s[i + 1].isalpha():
                i = name_end(s, i + 2)
            if i < len(s) and s[i] in "'’":
                apostrophe = i
                i = name_end(s, i + 1)
                if key(s[apostrophe + 1:i]) not in {x for forms in ENDINGS.values() for x in forms}:
                    fail("E_TAG", apostrophe)
            yield Token("WORD", key(s[start:i]).replace("’", "'"), start, i)
        elif c in "\"'":
            i += 1
            while i < len(s) and s[i] not in (c, "\r", "\n"):
                if s[i] == "\\":
                    i += 1
                    if i >= len(s) or s[i] not in "\\\"'nrt":
                        fail("E_LITERAL", min(i, len(s)))
                i += 1
            if i >= len(s) or s[i] != c:
                fail("E_LITERAL", start)
            value = ast.literal_eval(s[start:i + 1])
            if c == "'" and len(value) != 1:
                fail("E_LITERAL", start)
            i += 1
            yield Token("CHAR" if c == "'" else "TEXT", value, start, i)
        elif c in SUBS:
            while i < len(s) and s[i] in SUBS:
                i += 1
            yield Token("SUBDIGITS", int(s[start:i].translate(str.maketrans(SUBS, "0123456789"))), start, i)
        elif c in "0123456789":
            n = re.match(r"0x[0-9a-fA-F]{2}(?![0-9a-zA-Z])|[0-9]+\.[0-9]+|[0-9]+", s[i:])[0]
            i += len(n)
            tag = "BYTE" if n.startswith("0x") else "DEC" if "." in n else "INT"
            yield Token(tag, float(n) if tag == "DEC" else int(n, 16 if tag == "BYTE" else 10), start, i)
        else:
            raw = s[i:i + 2] if s[i:i + 2] in ("<<", ">>") else c
            if raw not in STOPS:
                fail("E_TAG", i)
            i += len(raw)
            if raw == "." and i < len(s) and s[i] not in " \t\r\n})]" and not s.startswith("//", i):
                fail("E_TAG", start)
            yield Token(STOPS[raw], raw, start, i)


def candidates(tokens, names, aliases):
    def options(i):
        t = tokens[i]
        prior = tokens[i - 1] if i else None
        nxt = tokens[i + 1] if i + 1 < len(tokens) else None
        if t.tag == "INT" and nxt and nxt.tag == "DOT" and t.end == nxt.start and i + 2 < len(tokens):
            following = tokens[i + 2]
            if following.tag == "WORD" and following.value.startswith("parametre"):
                yield i + 2, Token("ORD", t.value, t.start, nxt.end)
        if t.tag != "WORD":
            yield i + 1, t
            return
        word = t.value
        if word in aliases:
            yield i + 1, Token(STOPS[aliases[word]], aliases[word], t.start, t.end)
            return
        if word in WORDS:
            kind = "TARGET" if word == "bu" and nxt and nxt.tag == "COLON" else WORDS[word]
            yield i + 1, Token(kind, word, t.start, t.end)
            return
        if prior and prior.end == t.start and prior.tag in (VALUE_TAGS | {"RP", "RS", "SUB", "SUBDIGITS"}):
            for role in ("READ", "TRANSFER", "CONFIGURE"):
                if word in ENDINGS[role]:
                    yield i + 1, Token("R_" + role, role, t.start, t.end)
            if prior.tag != "SUB":
                return
        for j in range(i, len(tokens)):
            last = tokens[j]
            if last.tag != "WORD" or last.value in WORDS:
                break
            text = " ".join(tok.value for tok in tokens[i:j + 1])
            after = tokens[j + 1].tag if j + 1 < len(tokens) else ""
            if "'" not in text and (j == i or text in names):
                tag = "TARGET" if after == "COLON" else "NAME"
                if "." not in text:
                    yield j + 1, Token(tag, text, t.start, last.end)
                if after == "DOT" and tag == "NAME" and "." not in text:
                    yield j + 1, Token("BARE", text, t.start, last.end)
                if after in {"DOT", "RP", "LEFT"}:
                    yield j + 1, Token("VERB", text, t.start, last.end)
            for role, forms in ENDINGS.items():
                for form in forms:
                    if not text.endswith(form):
                        continue
                    base = text[:-len(form)].removesuffix("'")
                    explicit = text.endswith("'" + form)
                    if (explicit and "'" not in base) or ("'" not in text and base in names):
                        yield j + 1, Token(role, base, t.start, last.end)
                    if base == "parametre" and role in {"READ", "TRANSFER", "CONFIGURE"}:
                        yield j + 1, Token("PARAM_ROLE", role, t.start, last.end)
            if "'" in text:
                break

    def walk(i, path):
        if i == len(tokens):
            yield path
        else:
            for j, token in options(i):
                yield from walk(j, path + [token])
    yield from walk(0, [])


@dataclass(frozen=True)
class Value:
    tag: str
    data: object

    def json(self):
        return [self.tag, [v.json() for v in self.data] if self.tag in {"List", "Result"} else self.data]


@dataclass(frozen=True)
class Access:
    path: str
    identity: str


def tagged(tag, value):
    return Value(tag, value)


def atom(value):
    if value.tag == "Result":
        return value.data[0] if len(value.data) == 1 else Value("List", value.data)
    return value


def collection(value):
    return value.data if value.tag in {"List", "Result"} else (value,)


def initial(value):
    if isinstance(value, list):
        return Value("List", tuple(initial(v) for v in value))
    if value is None:
        return Value("NULL", None)
    return Value({int: "INT", float: "DEC", str: "TEXT"}[type(value)], value)


def children(node, kind):
    return [n for n in node[1:] if n[0] == kind]


class Contract:
    def __init__(self, source, env):
        self.source = source
        self.links = {key(p): key(p) for p in env.get("objects", {})}
        self.values = {key(p): initial(x.get("value", [])) for p, x in env.get("objects", {}).items()}
        self.families = {key(p): x.get("type", "nesne") for p, x in env.get("objects", {}).items()}
        self.grants = {key(p): set(bits) for p, bits in env.get("grants", {}).items()}
        self.delegated = deepcopy(self.grants)
        self.bounds = {key(p): set(bits) for p, bits in env.get("entity_roles", env.get("grants", {})).items()}
        self.signatures = {key(k): v for k, v in env.get("verbs", {}).items()}
        self.inner = {key(k): v for k, v in env.get("inner", {}).items()}
        self.dead = set()
        self.types = {"konsol", "yazı", "tam sayı", "byte", "karakter", "liste", "ondalıklı sayı"}
        self.scopes = [""]
        self.frames = ["Runtime", "root"]
        self.events = []
        self.results = {}
        self.param_roles = None
        self.receiver = None
        self.serial = 0

    def err(self, code, token):
        start = token[2]
        idx = sum(len(line) for line in self.source.splitlines(keepends=True)[:start[0] - 1]) + start[1] - 1
        fail(code, idx)

    def gate(self, ref, role, tok):
        if ref.identity in self.dead:
            self.err("E_NULL", tok)
        if role not in self.delegated.get(ref.path, set()) or role not in self.bounds.get(ref.identity, set()):
            self.err("E_PERMISSION", tok)

    def reference(self, tok, root=None):
        name = tok[1]
        if root is not None:
            edge = f"{root.identity}/{name}"
            path = f"{root.path}/{name}"
            identity = self.links.get(path, self.links.get(edge))
            if identity is None:
                self.err("E_NOT_FOUND", tok)
            return Access(path, identity)
        if name == "bu":
            if self.receiver is None:
                self.err("E_CONTEXT", tok)
            return self.receiver
        for prefix in reversed(self.scopes):
            path = f"{prefix}/{name}" if prefix else name
            if path in self.links:
                return Access(path, self.links[path])
        self.err("E_NOT_FOUND", tok)

    def receiver_path(self, nodes):
        root = None
        hops = []
        for token in nodes:
            root = self.reference(token, root)
            self.gate(root, "Enter", token)
            hops.append(["Enter", root.path, root.identity])
        return root, hops

    def read(self, ref, token, role="Read"):
        self.gate(ref, role, token)
        return self.values.get(ref.identity, Value("List", ()))

    def show(self, value):
        if isinstance(value, Access):
            return ["Access", value.path, value.identity]
        return value.json() if isinstance(value, Value) else value

    def consumed(self, value, tok):
        return self.read(value, tok) if isinstance(value, Access) else value

    def scalar(self, value, tok):
        value = self.consumed(value, tok)
        seq = collection(value)
        if len(seq) != 1:
            self.err("E_TYPE", tok)
        item = seq[0]
        if item.tag == "NULL":
            self.err("E_NULL", tok)
        return item

    def binary(self, base, op, rhs):
        left = self.consumed(base, op)
        right = self.consumed(rhs, op)
        a, b = collection(left), collection(right)
        sym = op[1]
        if sym == "=":
            if contains_null(left) or contains_null(right):
                self.err("E_NULL", op)
            return tagged("Result", (tagged("INT", int(a == b)),))
        if sym == "+" and (not a or not b):
            self.err("E_EMPTY", op)
        if sym == "+" and max(len(a), len(b)) > 1:
            return tagged("Result", a + b)
        x, y = self.scalar(left, op), self.scalar(right, op)
        if sym == "+" and x.tag == y.tag == "TEXT":
            return tagged("Result", (tagged("TEXT", x.data + y.data),))
        if x.tag not in {"INT", "DEC", "BYTE"} or y.tag not in {"INT", "DEC", "BYTE"}:
            self.err("E_TYPE", op)
        if sym == "/" and not y.data:
            self.err("E_DIV_ZERO", op)
        tag = "DEC" if "DEC" in (x.tag, y.tag) else "INT"
        a, b = x.data, y.data
        result = {"+": lambda: a + b, "-": lambda: a - b, "*": lambda: a * b,
                  "/": lambda: a / b if tag == "DEC" else (abs(a) // abs(b)) * (1 if (a < 0) == (b < 0) else -1)}[sym]()
        self.range(tag, result, op)
        return tagged("Result", (tagged(tag, result),))

    def range(self, tag, val, tok):
        if (tag == "INT" and not -2**63 <= val < 2**63) or (tag == "DEC" and not math.isfinite(val)):
            self.err("E_RANGE", tok)

    def index(self, value, selectors):
        for sel in selectors:
            coords = children(sel, "expression")
            for coord in coords or [sel[1]]:
                token = first_token(coord)
                index = (tagged("INT", token[1]) if token[0] == "SUBDIGITS" else self.scalar(self.expr(coord), token))
                if index.tag != "INT":
                    self.err("E_TYPE", token)
                value = self.consumed(value, token)
                if value.tag not in {"List", "Result"}:
                    self.err("E_TYPE", token)
                if not 1 <= index.data <= len(value.data):
                    self.err("E_INDEX", token)
                value = value.data[index.data - 1]
                if value.tag == "NULL":
                    self.err("E_NULL", token)
        return value

    def expr(self, node):
        kind, *parts = node
        if kind in VALUE_TAGS:
            self.range(kind, parts[0], node)
            return tagged(kind, parts[0])
        if kind in {"NAME", "SELF"}:
            return self.reference(node)
        if kind == "read":
            scope, hops = self.receiver_path(parts[:-1])
            ref = self.reference(parts[-1], scope)
            value = self.read(ref, parts[-1])
            self.events.append(["Read", hops, ref.path, ref.identity])
            return tagged("Result", collection(value))
        if kind == "list_value":
            return tagged("List", tuple(atom(self.consumed(self.expr(e), first_token(e)))
                                        for e in children(node, "expression")))
        if kind == "invoke":
            result = self.call(parts[0])
            if result is None:
                raise Deferred("CALL_RESULT_REQUIRES_RUNTIME")
            return result
        if kind == "postfix":
            return self.index(self.expr(parts[0]), parts[1:])
        if kind == "primary":
            return self.expr(parts[1] if parts[0][0] == "LP" else parts[0])
        if kind == "unary" and parts[0][0] == "MINUS":
            tok = parts[0]
            if first_token(parts[1])[0] == "INT" and first_token(parts[1])[1] == 2**63:
                return tagged("Result", (tagged("INT", -2**63),))
            x = self.scalar(self.expr(parts[1]), tok)
            if x.tag not in {"INT", "DEC", "BYTE"}:
                self.err("E_TYPE", tok)
            tag = "DEC" if x.tag == "DEC" else "INT"
            self.range(tag, -x.data, tok)
            return tagged("Result", (tagged(tag, -x.data),))
        if kind == "grouping" and len(parts) > 1:
            return tagged("Result", tuple(atom(self.consumed(self.expr(p), first_token(p))) for p in parts[::2]))
        if kind == "expression" and len(parts) > 1:
            x = self.scalar(self.expr(parts[0]), parts[-1])
            if x.tag != "INT" or x.data not in (0, 1):
                self.err("E_TYPE", parts[-1])
            return tagged("Result", (tagged("INT", 1 - x.data),))
        if kind in {"sum", "product", "equality"}:
            value = self.expr(parts[0])
            for op, rhs in zip(parts[1::2], parts[2::2]):
                value = self.binary(value, op, self.expr(rhs))
            return value
        if len(parts) == 1:
            return self.expr(parts[0])
        raise Deferred("EXPRESSION_" + kind)

    def operand(self, node):
        part = node[1]
        if part[0] == "param_access":
            ordinal, role = part[1:]
            if self.param_roles is None:
                self.err("E_CONTEXT", ordinal)
            if not 1 <= ordinal[1] <= len(self.param_roles):
                self.err("E_INDEX", ordinal)
            requested = role[1].title()
            self.param_roles[ordinal[1] - 1].add(requested)
            return ["Parameter", ordinal[1], requested], {requested}
        return self.expr(part), {node[2][1][1].title()} if len(node) > 2 else set()

    def verify_roles(self, ref, requested, token):
        for role in sorted(requested):
            self.gate(ref, role, token)

    def approve_signature(self, signature, args, verb):
        expected = signature.get("params", [])
        if len(expected) != len(args):
            self.err("E_ARITY", verb)
        for (value, roles), meta in zip(args, expected):
            missing = set(meta.get("roles", [])) - roles
            if missing:
                self.err("E_PERMISSION", verb)
            if isinstance(value, Access):
                required_tag = meta.get("tag")
                if not roles and required_tag in VALUE_TAGS:
                    tag = self.scalar(value, verb).tag
                else:
                    tag = self.families.get(value.identity, "nesne")
            else:
                tag = atom(value).tag if isinstance(value, Value) else None
            if tag is not None and meta.get("tag", tag) != tag:
                self.err("E_TYPE", verb)
        return signature

    def call(self, node, static=False):
        kind, *parts = node
        verb = parts[-1]
        verbname = verb[1]
        if kind == "pipeline":
            verb = next(n for n in parts if n[0] == "VERB")
            args = [(self.expr(next(n for n in parts if n[0] == "expression")), set())]
            sig = self.signatures.get(verb[1])
            if sig is None:
                self.err("E_NOT_FOUND", verb)
            self.approve_signature(sig, args, verb)
            self.events.append(["Pipeline", verb[1], [self.show(v) for v, _ in args]])
            return None
        hops, ref, coordinates = [], None, None
        args = []
        if kind == "inner":
            scope, hops = self.receiver_path(children(node, "ENTER"))
            target = children(node, "INNER")[0]
            ref = self.reference(target, scope)
            self.gate(ref, "Inner", target)
            child = self.reference(verb, ref)
            self.gate(child, "Call", verb)
            sig = self.inner.get(child.identity)
            if sig is None:
                self.err("E_NOT_CALLABLE", verb)
            destination = children(node, "TRANSFER")
            dest = None
            if destination:
                dest = self.reference(destination[0])
                self.gate(dest, "Transfer", destination[0])
            expected = sig.get("destination")
            if bool(expected) != bool(dest):
                self.err("E_ARITY", verb)
            if dest and self.families.get(dest.identity) != expected:
                self.err("E_TYPE", destination[0])
            if children(node, "operand"):
                args = [self.operand(children(node, "operand")[0])]
            self.approve_signature(sig, args, verb)
            self.events.append(["CallInner", hops, self.show(ref), child.path, child.identity, self.show(dest)])
            return None
        if kind == "external":
            scope, hops = self.receiver_path(children(node, "ENTER"))
            target = next(n for n in parts if n[0] in {"TRANSFER", "CONFIGURE", "param_access"})
            if target[0] == "param_access":
                args = [self.operand(["operand", target])]
                target = first_token(target)
            else:
                role = target[0].title()
                ref = self.reference(target, scope)
                args = [(ref, {role})]
            for group in children(node, "arguments"):
                args.extend(self.operand(n) for n in children(group, "operand"))
        elif kind == "combined":
            target = parts[0]
            ref = self.reference(target)
            args = [(ref, {"Transfer", "Configure"}), self.operand(parts[2])]
        elif kind in {"grouped", "indexed"}:
            target = first_token(parts[0])
            role = children(node, "role")[0][1][1].title()
            postfix = children(node, "postfix")
            selector_parts = children(postfix[0], "selector") if postfix else children(node, "selector")
            if selector_parts:
                scope, hops = self.receiver_path(children(node, "ENTER"))
                base = first_token(postfix[0]) if postfix else children(node, "NAME")[0]
                ref = self.reference(base, scope)
                coordinates = []
                for selector in selector_parts:
                    for coord in children(selector, "expression") or [selector[1]]:
                        t = first_token(coord)
                        i = tagged("INT", t[1]) if t[0] == "SUBDIGITS" else self.scalar(self.expr(coord), t)
                        if i.tag != "INT":
                            self.err("E_TYPE", t)
                        coordinates.append(i.data)
                self.gate(ref, "Read", base)
                self.gate(ref, f"{role}:{','.join(map(str, coordinates))}", base)
                self.index(ref, selector_parts)
                args = [(ref, {role})]
            else:
                group = parts[0]
                expr = grouped_expression(group)
                if (expr and expr[0] == "grouping" and len(expr) > 2
                    and len(self.signatures.get(verbname, {}).get("params", [])) > 1):
                    args = [(self.expr(n), {role}) for n in expr[1::2]]
                else:
                    args = [(self.expr(group), {role})]
        else:
            raise Deferred("CALL_" + kind)
        for value, roles in args:
            if isinstance(value, Access) and coordinates is None:
                self.verify_roles(value, roles, target)
        signature = self.signatures.get(verbname)
        if signature is None:
            self.err("E_NOT_FOUND", verb)
        self.approve_signature(signature, args, verb)
        self.events.append(["Call", verbname, hops, [[self.show(v), sorted(r)] for v, r in args], coordinates])
        effect = signature.get("effect")
        if effect == "destroy" and isinstance(args[0][0], Access):
            target_ref = args[0][0]
            if "Configure" not in args[0][1]:
                self.err("E_PERMISSION", target)
            if static:
                return None
            if coordinates is None:
                self.dead.add(target_ref.identity)
                self.events.append(["Destroy", target_ref.identity])
            else:
                self.values[target_ref.identity] = null_slot(self.values[target_ref.identity], coordinates)
                self.events.append(["NullSlot", target_ref.identity, coordinates])
        if effect == "sum":
            total = sum(self.scalar(v, verb).data for v, _ in args) if len(args) > 1 else sum(
                val.data for val in collection(self.consumed(args[0][0], verb)))
            self.range("INT", total, verb)
            return tagged("Result", (tagged("INT", total),))
        return None

    def declare(self, declarations):
        info = []
        for n in declarations:
            token = children(n, "MACRO")[0]
            name = token[1]
            if set(name.split()) & WORDS.keys():
                self.err("E_TAG", token)
            parent = self.scopes[-1]
            path = f"{parent}/{name}" if parent else name
            if path in self.links:
                self.err("E_DUPLICATE", token)
            self.links[path] = path
            self.values[path] = tagged("List", ())
            self.families[path] = "nesne"
            self.grants[path] = {"Read", "Access", "Bind", "Enter", "Inner", "Call"}
            self.delegated[path] = set(self.grants[path])
            self.bounds[path] = set(self.grants[path])
            sig = children(n, "signature")
            bodies = children(n, "body")
            info.append((path, name, sig[0] if sig else None, bodies[0] if bodies else None, token))
        output = []
        for path, name, sig, body, token in info:
            if body is None:
                output.append(["Object", path, []])
                continue
            self.scopes.append(path)
            if sig is None:
                output.append(["Object", path, self.program(body[2])])
            else:
                tags = []
                for typ in children(sig, "type_ref"):
                    k, text, *_ = typ[1]
                    if k == "MACRO":
                        if text in self.types:
                            self.err("E_DUPLICATE", typ[1])
                        self.types.add(text)
                    elif text not in self.types:
                        self.err("E_NOT_FOUND", typ[1])
                    tags.append(text)
                original_roles, self.param_roles = self.param_roles, [set() for _ in tags]
                original_receiver = self.receiver
                previous_events = self.events
                previous_results = self.results
                self.events, self.results = [], {}
                if "/" in path:
                    owner = path.rsplit("/", 1)[0]
                    self.receiver = Access(owner, self.links[owner])
                else:
                    receiver = f"{path}/@bu"
                    self.receiver = Access(receiver, receiver)
                    self.families[receiver] = tags[0]
                    self.grants[receiver] = {"Access"}
                    self.delegated[receiver] = {"Access"}
                    self.bounds[receiver] = {"Access"}
                self.frames.append("fiil:" + path)
                statements = self.program(body[2], static=True)
                self.frames.pop()
                params = [{"tag": {"yazı": "TEXT", "tam sayı": "INT", "karakter": "CHAR",
                                    "ondalıklı sayı": "DEC", "byte": "BYTE", "liste": "List"}.get(t, t),
                           "roles": sorted(r)} for t, r in zip(tags, self.param_roles)]
                self.receiver, self.param_roles = original_receiver, original_roles
                self.events, self.results = previous_events, previous_results
                self.inner[path] = {"params": params}
                self.signatures[name] = {"params": params}
                output.append(["Fiil", path, tags, params, statements])
            self.scopes.pop()
        return output

    def program(self, tree, static=False):
        declarations = self.declare(children(tree, "declaration"))
        return declarations + [self.statement(n[1] if n[0] == "statement" and len(n) == 2 else n, static)
                               for n in children(tree, "statement")]

    def statement(self, node, static):
        kind, *parts = node
        if kind == "body":
            label = "loop@" + ":".join(map(str, first_token(node)[2]))
            self.frames.append(label)
            nested = self.program(parts[1], static)
            self.frames.pop()
            return ["Loop", label, nested]
        if kind == "bind":
            tok = parts[0]
            target = self.reference(tok)
            if "Bind" not in self.grants.get(target.path, set()):
                self.err("E_PERMISSION", tok)
            source = self.expr(parts[2])
            if isinstance(source, Access):
                self.gate(source, "Access", first_token(parts[2]))
            if not static:
                if isinstance(source, Access):
                    identity = source.identity
                    permitted = self.delegated.get(source.path, set()) & self.bounds.get(identity, set())
                else:
                    self.serial += 1
                    identity = "@" + str(self.serial)
                    self.values[identity] = source
                    self.families[identity] = "nesne"
                    permitted = {"Access", "Read"}
                    self.bounds[identity] = permitted
                self.links[target.path] = identity
                self.delegated[target.path] = self.grants[target.path] & permitted
                self.events.append(["Bind", target.path, target.identity, identity])
            return ["Bind", target.path, self.show(source)]
        if kind == "conditional":
            test = self.scalar(self.expr(parts[0]), first_token(parts[0]))
            if test.tag != "INT" or test.data not in (0, 1):
                self.err("E_TYPE", first_token(parts[0]))
            branch = self.statement(parts[-1], True)
            return ["If", self.show(test), branch]
        if kind == "repetition":
            return ["Repeat", self.frames[-1]]
        if kind == "emit":
            target = self.frames[-2]
            if parts[0][0] == "operand":
                value, _roles = self.operand(parts[0])
            else:
                value = self.expr(parts[0])
            if isinstance(value, Access) and value.identity in self.dead:
                self.err("E_NULL", first_token(parts[0]))
            sent = self.show(atom(value)) if isinstance(value, Value) else self.show(value)
            if not static:
                if isinstance(value, Access):
                    self.gate(value, "Access", first_token(parts[0]))
                    sent = ["Identity", value.identity]
                self.results.setdefault(target, []).append(sent)
                self.events.append(["Tut", self.frames[-1], target, sent])
            return ["Tut", target, sent]
        if kind == "command":
            if parts[0][0] == "BARE":
                target = self.reference(parts[0])
                sig = self.inner.get(target.identity)
                if sig is None:
                    self.err("E_NOT_CALLABLE", parts[0])
                self.gate(target, "Call", parts[0])
                self.approve_signature(sig, [], parts[0])
                return ["CallLocal", self.show(target)]
            inv = parts[0]
            before = len(self.events)
            result = self.call(inv[1] if inv[0] == "invoke" else inv, static)
            return ["Command", self.events[before:], self.show(result)]
        if kind == "statement" and parts[-1][0] == "DOT":
            value = self.expr(parts[0])
            if isinstance(value, Access):
                self.gate(value, "Access", first_token(parts[0]))
                if value.identity in self.inner:
                    self.err("E_NOT_CALLABLE", first_token(parts[0]))
            return ["Eval", self.show(value)]
        return self.statement(node[1], static) if kind == "statement" else unsupported(kind)


def unsupported(kind):
    raise Deferred("AST_" + kind)


def null_slot(value, coordinates):
    index, *rest = coordinates
    entries = list(value.data)
    entries[index - 1] = null_slot(entries[index - 1], rest) if rest else tagged("NULL", None)
    return tagged(value.tag, tuple(entries))


def contains_null(value):
    return value.tag == "NULL" or (value.tag in {"List", "Result"} and any(map(contains_null, value.data)))


def first_token(node):
    while not (len(node) == 4 and isinstance(node[2], list) and
               len(node[2]) == 2 and all(type(n) is int for n in node[2])):
        node = node[1]
    return node


def grouped_expression(node):
    if node[0] == "grouping":
        return node
    parts = [n for n in node[1:] if n[0] not in {"LP", "RP"}]
    return grouped_expression(parts[0]) if len(parts) == 1 and isinstance(parts[0][1], list) else None


def audit(raw, env):
    try:
        source = raw.decode("utf-8", errors="strict")
    except UnicodeDecodeError as error:
        fail("E_UTF8", error.start)
    tokens = list(lex(source))
    names = {key(n.split("/")[-1]) for n in env.get("objects", {}) | env.get("verbs", {}) | env.get("inner", {})}
    names |= {t.value for t in tokens if t.tag == "MACRO"}
    names |= {"tam sayı", "ondalıklı sayı"}
    aliases = {}
    for alias, op in env.get("aliases", {}).items():
        name = key(alias)
        if (name in WORDS or name in aliases or any(name in n.split() for n in names)
            or op not in {">>", "<<", "+", "-", "*", "/", "="}):
            fail("E_ALIAS", next((t.start for t in tokens if t.value == name), 0))
        aliases[name] = op
    accepted = {}
    errors = []
    deferred = []
    parse_failure = 0
    for attempt, path in enumerate(islice(candidates(tokens, names, aliases), LIMIT + 1)):
        if attempt == LIMIT:
            raise Deferred("CANDIDATE_LIMIT")
        try:
            tree = PARSER.parse(" ".join(t.tag for t in path))
        except UnexpectedInput as error:
            off = error.pos_in_stream
            total = 0
            location = len(source)
            if off is not None and off >= 0:
                for t in path:
                    if total >= off:
                        location = t.start
                        break
                    total += len(t.tag) + 1
            parse_failure = max(parse_failure, location)
            continue
        for concrete in expand(tree):
            syntax = publish_tree(concrete, path, source)
            c = Contract(source, env)
            try:
                result = {"ast": ["RootLoop", c.program(syntax)], "events": c.events,
                          "results": c.results, "links": c.links}
            except Rejected as error:
                errors.append(error)
            except Deferred as error:
                deferred.append(error)
            else:
                accepted.setdefault(json.dumps(result, sort_keys=True, ensure_ascii=False), (result, path))
    if len(accepted) > 1:
        paths = [v[1] for v in accepted.values()]
        for column in zip(*paths):
            if len(set(column)) > 1:
                fail("E_AMBIG", min(t.start for t in column))
        fail("E_AMBIG", 0)
    if deferred and not accepted:
        raise deferred[0]
    if accepted:
        result, path = next(iter(accepted.values()))
        result["spans"] = [[t.tag, position(source, t.start), position(source, t.end)] for t in path]
        return result
    if errors:
        priority = {"E_PERMISSION": 0, "E_NOT_FOUND": 4, "E_NOT_CALLABLE": 5}
        raise min(errors, key=lambda e: (priority.get(e.code, 1), e.offset, e.code))
    fail("E_PARSE", parse_failure)

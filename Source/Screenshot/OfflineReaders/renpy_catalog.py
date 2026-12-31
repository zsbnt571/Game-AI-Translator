"""Read Ren'Py source and compiled display statements as data, without importing the game."""
import itertools
import argparse
import ast
import hashlib
import io
import json
import os
from pathlib import Path, PurePosixPath
import pickletools
import re
import struct
import sys
import textwrap
import tokenize
import zlib

if "RenpyDataCandidates" not in globals():  # standalone reader; embedded host prepends the shared parser
    from renpy_data import RenpyDataCandidates

MAX_FILE = 64 * 1024 * 1024
MAX_INDEX = 32 * 1024 * 1024
MAX_ITEMS = 1_000_000
MAX_ROWS = 360_000
MAX_TEXT = 6000
MARK = object()


class Symbol:
    __slots__ = ("name", "args", "fields", "items")

    def __init__(self, name, args=()):
        self.name = name
        self.args = args
        self.fields = {}
        self.items = []


def unpack_data(data, *, script=False):
    """A bounded pickle stack reader. Symbols are descriptions, never Python callables."""
    stream = io.BytesIO(data)
    stack, marks, memo = [], [], {}
    operations = 0

    def marked():
        if not marks:
            raise ValueError("invalid stack mark")
        start = marks.pop()
        values = stack[start:]
        del stack[start:]
        return values

    def put_pairs(target, pairs):
        if len(pairs) % 2:
            raise ValueError("odd mapping state")
        if isinstance(target, Symbol):
            target = target.fields
        if not isinstance(target, dict):
            raise ValueError("invalid mapping")
        for i in range(0, len(pairs), 2):
            target[pairs[i]] = pairs[i + 1]

    def descriptor(value):
        if not isinstance(value, Symbol):
            raise ValueError("invalid constructor description")
        return value.name

    def construct(name, args):
        if not isinstance(args, tuple):
            raise ValueError("invalid argument tuple")
        if name in ("copy_reg._reconstructor", "copyreg._reconstructor") and args:
            return Symbol(descriptor(args[0]), args[2:])
        # Protocol 2 may encode a bytes value as a latin-1 string.
        if name == "_codecs.encode" and len(args) == 2 and isinstance(args[0], str) and args[1] in ("latin1", "latin-1"):
            return args[0].encode("latin1")
        return Symbol(name, args)

    for opcode, arg, _ in pickletools.genops(stream):
        tag = opcode.name
        operations += 1
        if operations > 5_000_000 or max(len(stack), len(memo), len(marks)) > MAX_ITEMS:
            raise ValueError("object table exceeds the reading limit")
        if tag in ("PROTO", "FRAME"):
            continue
        if tag == "STOP":
            if len(stack) != 1 or marks:
                raise ValueError("incomplete object")
            return stack[0]
        if tag == "MARK":
            marks.append(len(stack))
        elif tag in ("BINUNICODE", "SHORT_BINUNICODE", "BINUNICODE8", "UNICODE", "STRING", "BINSTRING", "SHORT_BINSTRING", "SHORT_BINBYTES", "BINBYTES", "BINBYTES8", "BININT", "BININT1", "BININT2", "INT", "LONG", "LONG1", "LONG4", "FLOAT", "BINFLOAT", "BYTEARRAY8"):
            stack.append(arg)
        elif tag in ("NONE", "NEWTRUE", "NEWFALSE"):
            stack.append({"NONE": None, "NEWTRUE": True, "NEWFALSE": False}[tag])
        elif tag == "EMPTY_DICT":
            stack.append({})
        elif tag in ("EMPTY_LIST", "EMPTY_SET"):
            stack.append([])
        elif tag == "EMPTY_TUPLE":
            stack.append(())
        elif tag in ("LIST", "TUPLE", "FROZENSET"):
            v = marked()
            stack.append(v if tag == "LIST" else tuple(v))
        elif tag in ("TUPLE1", "TUPLE2", "TUPLE3"):
            n = int(tag[-1])
            v = tuple(stack[-n:])
            del stack[-n:]
            stack.append(v)
        elif tag == "DICT":
            d = {}
            put_pairs(d, marked())
            stack.append(d)
        elif tag in ("APPEND", "APPENDS", "ADDITEMS"):
            v = [stack.pop()] if tag == "APPEND" else marked()
            dest = stack[-1]
            dest = dest.items if isinstance(dest, Symbol) else dest
            if not isinstance(dest, list) or len(dest) + len(v) > MAX_ITEMS:
                raise ValueError("invalid sequence")
            dest.extend(v)
        elif tag == "SETITEM":
            v, k = stack.pop(), stack.pop()
            put_pairs(stack[-1], (k, v))
        elif tag == "SETITEMS":
            v = marked()
            put_pairs(stack[-1], v)
        elif tag in ("PUT", "BINPUT", "LONG_BINPUT", "MEMOIZE"):
            idx = len(memo) if tag == "MEMOIZE" else arg
            if not 0 <= idx < MAX_ITEMS:
                raise ValueError("invalid memo number")
            memo[idx] = stack[-1]
        elif tag in ("GET", "BINGET", "LONG_BINGET"):
            stack.append(memo[arg])
        elif tag == "POP":
            stack.pop()
        elif tag == "POP_MARK":
            marked()
        elif tag == "DUP":
            stack.append(stack[-1])
        elif script and tag in ("GLOBAL", "STACK_GLOBAL"):
            if tag == "GLOBAL":
                module, name = arg.split(" ", 1)
            else:
                name, module = stack.pop(), stack.pop()
            if not isinstance(module, str) or not isinstance(name, str) or len(module) + len(name) > 512:
                raise ValueError("invalid symbol name")
            stack.append(Symbol(module + "." + name))
        elif script and tag in ("NEWOBJ", "NEWOBJ_EX", "REDUCE", "OBJ", "INST"):
            if tag == "OBJ":
                v = marked()
                stack.append(construct(descriptor(v[0]), tuple(v[1:])))
            elif tag == "INST":
                stack.append(construct(arg.replace(" ", ".", 1), tuple(marked())))
            else:
                if tag == "NEWOBJ_EX":
                    stack.pop()  # keyword arguments do not describe displayed text
                args, name = stack.pop(), descriptor(stack.pop())
                stack.append(construct(name, args))
        elif script and tag == "BUILD":
            state = stack.pop()
            dest = stack[-1]
            if not isinstance(dest, Symbol):
                raise ValueError("invalid type state")
            if dest.name == "renpy.ast.PyCode" and isinstance(state, tuple) and len(state) >= 4 and plain(state[1]):
                dest.fields["source"], dest.fields["mode"] = plain(state[1]), state[3]
                dest.fields["location"] = state[2]
            for part in (state if isinstance(state, tuple) else (state,)):
                if isinstance(part, dict):
                    dest.fields.update(part)
        else:
            raise ValueError("unsupported data opcode " + tag)
    raise ValueError("incomplete document")


def inflate(data, limit):
    z = zlib.decompressobj()
    out = z.decompress(data, limit + 1)
    if len(out) > limit or z.unconsumed_tail or not z.eof:
        raise ValueError("compressed document exceeds bounds or is incomplete")
    return out


def archive_index(file):
    size = os.fstat(file.fileno()).st_size
    header = file.readline(96).split()
    if len(header) not in (2, 3) or header[0] not in (b"RPA-2.0", b"RPA-3.0"):
        raise ValueError("unsupported archive header")
    offset = int(header[1], 16)
    key = int(header[2], 16) if header[0] == b"RPA-3.0" and len(header) == 3 else 0
    if not 0 < offset <= size or size - offset > MAX_INDEX:
        raise ValueError("invalid archive directory")
    file.seek(offset)
    value = unpack_data(inflate(file.read(size - offset), MAX_INDEX))
    if not isinstance(value, dict):
        raise ValueError("invalid archive directory")
    return value, key, offset


def archive_file(stream, rows, key, stop):
    if not isinstance(rows, (tuple, list)) or len(rows) > 4096:
        raise ValueError("invalid file record")
    output = bytearray()
    for item in rows:
        if not isinstance(item, tuple) or len(item) not in (2, 3):
            raise ValueError("invalid archive entry")
        pos, length = item[0] ^ key, item[1] ^ key
        prefix = item[2] if len(item) == 3 else b""
        if isinstance(prefix, str):
            prefix = prefix.encode("latin1")
        if not isinstance(prefix, bytes) or len(prefix) > 4096 or pos < 0 or length < 0 or pos + length > stop or len(output) + len(prefix) + length > MAX_FILE:
            raise ValueError("script resource exceeds bounds")
        stream.seek(pos)
        segment = stream.read(length)
        if len(segment) != length:
            raise ValueError("truncated archive entry")
        output.extend(prefix)
        output.extend(segment)
    return bytes(output)


def compiled(data):
    if data.startswith(b"RENPY RPC2"):
        for pos in range(10, min(len(data) - 11, 10 + 12 * 32), 12):
            slot, start, size = struct.unpack_from("<III", data, pos)
            if slot == 1:
                if size == 0 or start + size > len(data):
                    break
                return unpack_data(inflate(data[start:start + size], MAX_FILE), script=True)
            if slot == 0:
                break
        raise ValueError("compiled script lacks the main syntax tree")
    return unpack_data(inflate(data, MAX_FILE), script=True)


# Only syntax constructs whose value is drawn by Ren'Py are admitted.
QUOTED = re.compile(r"""(?:[uU])?(?:"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')""")
CONTROL = frozenset(("image scene show hide play stop queue voice call jump return if elif else while python init define default transform style screen use add key mousearea hotspot imagemap ATL pause camera with window zorder at on action sensitive selected hover unhovered hovered frame has vbox hbox grid fixed side null bar viewport vpgrid tag modal timer transclude".split()))
SCREEN_CALLS = {"renpy.ui._textbutton", "renpy.ui._label", "renpy.text.text.Text"}


def plain(value):
    if isinstance(value, Symbol) and value.name.rsplit(".", 1)[-1] == "PyExpr" and value.args:
        value = value.args[0]
    if isinstance(value, bytes):
        return value.decode("utf-8", "strict")
    return value if isinstance(value, str) else ""


def literal(expression):
    """Accept a literal or a localization marker around a literal. Never evaluate an expression."""
    value = plain(expression).strip()
    if not value or len(value) > MAX_TEXT * 3:
        return ""
    try:
        node = ast.parse(value, mode="eval").body
    except (SyntaxError, ValueError, RecursionError):
        return ""
    if isinstance(node, ast.Call) and isinstance(node.func, ast.Name) and node.func.id in ("_", "__", "_p") and len(node.args) == 1 and not node.keywords:
        node = node.args[0]
    return node.value if isinstance(node, ast.Constant) and isinstance(node.value, str) else ""


def decorator_preserves_text(function, known):
    # Abstract syntax only: no eval, function invocation, attribute
    # lookup or game variable reading. Every return must preserve its
    # first argument once, adding only formatting tags around it.
    marker = '\x01TEXT\x01'
    names = [getattr(arg, 'arg', getattr(arg, 'id', '')) for arg in function.args.args]
    if not names or function.decorator_list or getattr(function.args, 'vararg', None) or getattr(function.args, 'kwarg', None): return False
    if getattr(function.args, 'posonlyargs', None) or getattr(function.args, 'kwonlyargs', None): return False
    if len(names) > 16: return False
    if any(index > 2048 for index, unused in enumerate(ast.walk(function))): return False
    def literal(expression):
        try: return ast.literal_eval(expression)
        except Exception: return None
    def condition(expression, env):
        if isinstance(expression, ast.Name): return expression.id in env or expression.id in ('True','False','None')
        if isinstance(expression, (ast.Str, ast.Num)) or type(expression).__name__ in ('Constant','NameConstant'): return True
        if isinstance(expression, (ast.Compare, ast.BoolOp, ast.UnaryOp)):
            return all(condition(child, env) for child in ast.iter_child_nodes(expression) if not isinstance(child, (ast.cmpop, ast.boolop, ast.unaryop)))
        if isinstance(expression, ast.Call) and isinstance(expression.func, ast.Name) and expression.func.id == 'isinstance' and len(expression.args) == 2 and not expression.keywords:
            return 'isinstance' not in env and condition(expression.args[0], env) and isinstance(expression.args[1], ast.Name) and expression.args[1].id in ('str','int','float','bool') and expression.args[1].id not in env
        return False
    def values(expression, env):
        value = literal(expression)
        if isinstance(value, str): return [value]
        if isinstance(value, (int, float, bool)) or isinstance(expression, ast.Name) and expression.id in ('True','False','None') or type(expression).__name__ in ('Constant','NameConstant') and value is None: return ['FUSION_VALUE']
        if isinstance(expression, ast.Name): return env.get(expression.id)
        if isinstance(expression, ast.BinOp) and isinstance(expression.op, ast.Add):
            left, right = values(expression.left, env), values(expression.right, env)
            if left is None or right is None or len(left) * len(right) > 64: return None
            result = [a + b for a in left for b in right]
            return result if all(len(item) < 4096 for item in result) else None
        if isinstance(expression, ast.IfExp) and condition(expression.test, env):
            left, right = values(expression.body, env), values(expression.orelse, env)
            return left + right if left is not None and right is not None else None
        if isinstance(expression, ast.Call) and isinstance(expression.func, ast.Name) and not expression.keywords:
            name = expression.func.id
            if name in env: return None
            if name == 'str' and len(expression.args) == 1: return values(expression.args[0], env)
            if name in known and expression.args:
                first = values(expression.args[0], env)
                other = [values(arg, env) for arg in expression.args[1:]]
                if first is not None and all(item is not None and all(marker not in s for s in item) for item in other):
                    return ['{fusion}' + s + '{/fusion}' for s in first]
        return None
    returns = []
    def statements(body, states, depth=0):
        if depth > 12: return None
        for statement in body:
            if isinstance(statement, ast.Expr) and isinstance(literal(statement.value), str): continue
            upcoming = []
            for env in states:
                if isinstance(statement, ast.Assign) and len(statement.targets) == 1 and isinstance(statement.targets[0], ast.Name):
                    result = values(statement.value, env)
                    if result is None: return None
                    copy = dict(env); copy[statement.targets[0].id] = result; upcoming.append(copy)
                elif isinstance(statement, ast.Return):
                    result = values(statement.value, env)
                    if result is None: return None
                    returns.extend(result)
                elif isinstance(statement, ast.If) and condition(statement.test, env):
                    yes = statements(statement.body, [dict(env)], depth + 1)
                    no = statements(statement.orelse, [dict(env)], depth + 1)
                    if yes is None or no is None: return None
                    upcoming.extend(yes + no)
                else: return None
            states = upcoming
            if len(states) > 64 or len(returns) > 512: return None
        return states
    env = dict((name, [marker if index == 0 else 'FUSION_VALUE']) for index, name in enumerate(names))
    remaining = statements(function.body, [env])
    return remaining == [] and bool(returns) and all(re.sub(r'\{[^{}]*\}', '', value).strip() == marker for value in returns)


def register_functions(code, functions, rebound):
    try:
        module = ast.parse(code)
    except (SyntaxError, ValueError, RecursionError):
        return
    for item in module.body:
        if isinstance(item, ast.FunctionDef):
            if item.name in functions:
                rebound.add(item.name)
            functions[item.name] = item
            continue
        for child in ast.walk(item):
            if isinstance(child, ast.Name) and isinstance(child.ctx, (ast.Store, ast.Del)):
                rebound.add(child.id)
            elif isinstance(child, (ast.Import, ast.ImportFrom)):
                rebound.update(a.asname or a.name.split('.')[0] for a in child.names)
            elif isinstance(child, (ast.FunctionDef, ast.ClassDef)):
                rebound.add(child.name)


def character_writes(code, writes, nested=False):
    """Collect identifiable writes to store variables without evaluating game code."""
    if not isinstance(code, str) or not any(token in code for token in ("=", "del", "setattr", "exec", "eval", "import", "def ", "class ", "for ")):
        return
    try:
        pending = [(ast.parse(code), None)]
    except (SyntaxError, ValueError, RecursionError):
        return
    def store(owner):
        return getattr(owner, "id", None) == "store" or getattr(owner, "attr", None) == "store"

    while pending:
        node, scope = pending.pop()
        name = None
        if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef)):
            if scope is None or node.name in scope:
                writes.add(node.name)
            local_globals = {key for sub in ast.walk(node) if isinstance(sub, ast.Global) for key in sub.names}
            pending.extend((child, local_globals) for child in node.body)
            continue
        pending.extend((child, scope) for child in ast.iter_child_nodes(node))
        if isinstance(getattr(node, "ctx", None), (ast.Store, ast.Del)):
            if isinstance(node, ast.Name) and (scope is None or node.id in scope):
                name = node.id
            elif isinstance(node, ast.Attribute) and store(node.value):
                name = node.attr
            elif isinstance(node, ast.Subscript):
                owner = node.value
                call = getattr(owner.func, "id", "") if isinstance(owner, ast.Call) else ""
                if (call == "globals" or call in ("vars", "locals") and not owner.args and scope is None
                        or call == "vars" and owner.args and store(owner.args[0])
                        or isinstance(owner, ast.Attribute) and owner.attr == "__dict__" and store(owner.value)):
                    name = getattr(node.slice, "value", None)
        elif isinstance(node, (ast.Import, ast.ImportFrom)):
            for alias in node.names:
                key = alias.asname or alias.name.split(".")[0]
                if scope is None or key in scope:
                    writes.add(key)
        elif isinstance(node, ast.Call):
            op = getattr(node.func, "id", "")
            if op in ("setattr", "delattr") and len(node.args) >= 2 and store(node.args[0]):
                name = getattr(node.args[1], "value", None)
            if not nested and op in ("exec", "eval") and node.args:
                character_writes(getattr(node.args[0], "value", None), writes, True)
        if isinstance(name, str):
            writes.add(name)


def source_functions(text, functions, rebound, registry=None, writes=None, declared=None):
    import textwrap
    lines = text.expandtabs(4).splitlines()
    for i, line in enumerate(lines):
        binding = re.match(r"^\s*(?:define|default)\s+([a-zA-Z_]\w*)\s*=", line)
        if binding:
            rebound.add(binding[1])
            if declared is not None:
                if binding[1] in declared:
                    writes.add(binding[1])
                declared.add(binding[1])
        if writes is not None and line.lstrip().startswith("$"):
            character_writes(line.lstrip()[1:].strip(), writes)
        if not re.fullmatch(r"\s*(?:(?:init(?:\s+-?\d+)?)\s+)?python\s*:\s*(?:#.*)?", line): continue
        indent = len(line) - len(line.lstrip())
        end = i + 1
        while end < len(lines) and (not lines[end].strip() or len(lines[end])-len(lines[end].lstrip())>indent):
            end += 1
        block = textwrap.dedent("\n".join(lines[i+1:end]))
        register_functions(block, functions, rebound)
        if writes is not None:
            character_writes(block, writes)
        registry_names(block, registry)


def verified(functions, rebound):
    known = set()
    if (set(functions) | rebound).intersection(('str', 'isinstance', 'int', 'float', 'bool')):
        return []
    for _ in range(8):
        new = {k for k, fn in functions.items() if k not in rebound and k not in known and decorator_preserves_text(fn, known)}
        if not new: break
        known.update(new)
    return sorted(known)


def character_definition(definitions, name, expression):
    if definitions is None or not isinstance(name, str) or not re.fullmatch(r"[A-Za-z_]\w{0,70}", name):
        return
    try:
        node = ast.parse(expression, mode="eval").body
    except (SyntaxError, ValueError, TypeError):
        return
    if not isinstance(node, ast.Call) or not isinstance(node.func, ast.Name) or node.func.id not in ("Character", "DynamicCharacter"):
        return
    dynamic = node.func.id == "DynamicCharacter" or any(kw.arg == "dynamic" and isinstance(kw.value, ast.Constant) and kw.value.value is True for kw in node.keywords)
    label = node.args[0] if node.args else next((kw.value for kw in node.keywords if kw.arg == "name"), None)
    if isinstance(label, ast.Call) and isinstance(label.func, ast.Name) and label.func.id == "_" and len(label.args) == 1:
        label = label.args[0]
    if dynamic or isinstance(label, ast.Constant) and isinstance(label.value, str) and any(c in label.value for c in "[]{}"):
        definitions.setdefault(name, set()).add(None)
        return
    if isinstance(label, ast.Constant) and isinstance(label.value, str) and len(label.value) <= 100 and not any(c in label.value for c in "[]{}\r\n"):
        definitions.setdefault(name, set()).add(label.value.strip())
        return label.value.strip()


def source_characters(text, definitions):
    import codeop
    lines = text.splitlines()
    for i, line in enumerate(lines):
        match = re.match(r"^\s*define\s+([A-Za-z_]\w*)\s*=\s*((?:Dynamic)?Character\s*\(.*)$", line)
        if not match:
            continue
        expression = match[2]
        for j in range(i + 1, min(i + 128, len(lines)) + 1):
            try:
                ready = codeop.compile_command(expression, symbol="eval")
            except (SyntaxError, ValueError, OverflowError):
                break
            if ready is not None:
                name = character_definition(definitions, match[1], expression)
                if name:
                    yield i + 1, "display-name", name
                break
            if j >= len(lines) or len(expression) > 16384:
                break
            expression += "\n" + lines[j]


def registry_names(code, registry):
    # Static cast metadata, corroborated against an actual Say speaker below.
    if registry is None or not isinstance(code, str) or ".name" not in code and ".display_name" not in code:
        return
    try:
        block = ast.parse(code)
    except (SyntaxError, ValueError, RecursionError):
        return
    for stmt in block.body:
        if not isinstance(stmt, ast.Assign):
            continue
        val = stmt.value
        if isinstance(val, ast.Call) and isinstance(val.func, ast.Name) and val.func.id == "_" and len(val.args) == 1:
            val = val.args[0]
        if not isinstance(val, ast.Constant) or not isinstance(val.value, str):
            continue
        label = val.value.strip()
        if not label or len(label) > 100 or any(c in label for c in "[]{}\\\n\r"):
            continue
        for target in stmt.targets:
            if isinstance(target, ast.Attribute) and target.attr in ("name", "display_name") and isinstance(target.value, ast.Attribute) and isinstance(target.value.value, ast.Name):
                registry.setdefault(target.value.attr, set()).add(label)


def marked_rows(code, first_line):
    """Read literal localization calls, without executing the surrounding script."""
    if not isinstance(code, str) or not re.search(r"(?<!\w)(?:_|__|_p)\s*\(", code):
        return
    try:
        tokens = []
        reader = tokenize.generate_tokens(io.StringIO(textwrap.dedent(code)).readline)
        for token in reader:
            if token.type not in (tokenize.INDENT, tokenize.DEDENT, tokenize.COMMENT, tokenize.NL):
                tokens.append(token)
    except (tokenize.TokenError, IndentationError, SyntaxError):
        pass
    for i, token in enumerate(tokens):
        if token.type != tokenize.NAME or token.string not in ("_", "__", "_p"):
            continue
        if i and tokens[i - 1].string == "." or i + 3 >= len(tokens) or tokens[i + 1].string != "(":
            continue
        j = i + 2
        while j < len(tokens) and tokens[j].type == tokenize.STRING:
            j += 1
        if j == i + 2 or j >= len(tokens) or tokens[j].string != ")":
            continue
        value = literal(" ".join(t.string for t in tokens[i + 2:j]))
        if not value or re.fullmatch(r"[^\s]+\.(?:png|jpe?g|webp|gif|svg|ogg|mp3|wav|mp4|webm|rpyc?|ttf|otf)", value, re.I):
            continue
        speaker = ""
        if i >= 2 and tokens[i - 1].string == "(" and tokens[i - 2].type == tokenize.NAME:
            if i < 3 or tokens[i - 3].string != ".":
                speaker = tokens[i - 2].string
        yield first_line + token.start[0] - 1, "say" if speaker else "string", value, speaker


def conditional_screen_rows(expression, line):
    # Only the parenthesized text argument belongs to Python. Screen style
    # properties can follow it on the same line and are Ren'Py syntax.
    if not expression.startswith("(") or "else" not in expression:
        return
    tokens = []
    depth = 0
    try:
        for tok in tokenize.generate_tokens(io.StringIO(expression).readline):
            tokens.append((tok.type, tok.string))
            if tok.type != tokenize.OP:
                continue
            if tok.string in ("(", "[", "{"):
                depth += 1
            elif tok.string in (")", "]", "}"):
                depth -= 1
                if depth == 0:
                    break
        result = ast.parse(tokenize.untokenize(tokens), mode="eval").body
        if not isinstance(result, ast.IfExp):
            return
        branches = [result]
        while branches:
            branch = branches.pop()
            if isinstance(branch, ast.IfExp):
                branches.extend((branch.orelse, branch.body))
            elif isinstance(branch, ast.Constant) and isinstance(branch.value, str):
                yield line + branch.lineno - 1, "screen-text", branch.value
    except (SyntaxError, ValueError, RecursionError, tokenize.TokenError):
        return


def data_rows(code, mode, first_line, flags=None):
    for offset, value in RenpyDataCandidates.extract(code, mode, flags):
        yield first_line + offset - 1, "data-candidate", value


def screen_expressions(statement):
    # Property boundaries occur outside parentheses/quoted strings. Screen expressions
    # can span physical lines and an inline action can follow a text caption.
    if not re.match(r'^(?:text|textbutton|tooltip|alt|action|hovered|unhovered|use|label|for|button|imagebutton|key|hotspot|bar|(?:call|show)\s+screen)\b', statement):
        return
    boundaries = []
    depth = 0
    lines = statement.splitlines(keepends=True)
    offsets = [0]
    for line in lines:
        offsets.append(offsets[-1] + len(line))
    try:
        for tok in tokenize.generate_tokens(io.StringIO(statement).readline):
            if depth == 0 and tok.type == tokenize.NAME:
                boundaries.append((tok.string, offsets[tok.start[0]-1] + tok.start[1],
                                    offsets[tok.end[0]-1] + tok.end[1]))
            if tok.type == tokenize.OP:
                depth += int(tok.string in ('(', '[', '{')) - int(tok.string in (')', ']', '}'))
    except (tokenize.TokenError, IndentationError):
        return
    if not boundaries:
        return
    first = boundaries[0][0]
    for index, (name, start, end) in enumerate(boundaries):
        if index == 0 and name in ('text','textbutton','tooltip','alt','action','hovered','unhovered','use','label'):
            pass
        elif name == 'screen' and first in ('show','call'):
            pass
        elif name == 'in' and first == 'for' or name in ('action','hovered','unhovered','tooltip','alt') and first in (
                'button','imagebutton','textbutton','key','hotspot','bar','text','label'):
            pass
        else:
            continue
        for stop in [len(statement)] + [pos for _, pos, _ in reversed(boundaries[index + 1:])]:
            expr = statement[end:stop].strip().rstrip(':').rstrip()
            if not expr:
                continue
            try:
                ast.parse(expr, mode='eval')
                yield expr, statement[:end].count('\n'), name
                break
            except (SyntaxError, ValueError):
                continue


def source_markers(text, flags=None):
    lines = text.splitlines(keepends=True)
    i = 0
    while i < len(lines):
        start = i
        line = lines[i].lstrip()
        i += 1
        if line.startswith("#"):
            continue
        if re.match(r"^(?:(?:init(?:\s+-?\d+)?|early)\s+)?python\b.*:\s*(?:#.*)?$", line):
            indent = len(lines[start].expandtabs()) - len(lines[start].expandtabs().lstrip())
            while i < len(lines) and (not lines[i].strip() or lines[i].lstrip().startswith("#") or len(lines[i].expandtabs()) - len(lines[i].expandtabs().lstrip()) > indent):
                i += 1
            block = "".join(lines[start + 1:i])
            yield from marked_rows(block, start + 2)
            yield from data_rows(block, "exec", start + 2, flags)
        else:
            # Screen-language arguments and $ expressions may span physical lines.
            expression = line[1:].lstrip() if line.startswith("$") else line
            depth = resource_expression_depth(expression)
            while depth > 0 and i < len(lines):
                expression += lines[i]
                depth += resource_expression_depth(lines[i])
                i += 1
            conditional = re.match(r'^(?:if|elif|while)\s+(.+):\s*(?:#.*)?$', expression.strip(), re.S)
            if conditional: RenpyDataCandidates.condition_inputs(conditional[1], flags)
            yield from marked_rows(expression, start + 1)
            screen = re.match(r"^(?:text|textbutton|label)\s+", expression)
            if screen:
                yield from conditional_screen_rows(expression[screen.end():], start + 1)
            for expr, delta, prop in screen_expressions(expression):
                if prop in ("tooltip", "alt"):
                    label_text = literal(expr)
                    if label_text:
                        yield start + 1 + delta, "screen", label_text
                    yield from conditional_screen_rows(expr, start + 1 + delta)
                # Direct screen strings already have an explicit screen-text origin.
                explicit = {r[2] for r in conditional_screen_rows(expr, start + 1)} if screen else set()
                if screen:
                    explicit.add(literal(expr))
                for row in data_rows(expr, 'eval', start + 1 + delta, flags):
                    if row[2] not in explicit:
                        yield row
            binding = re.match(r"^(?:define|default)\s+(?:[-+]?\d+\s+)?([\w.]+)\s*(?:\+?=)\s*", expression)
            if binding and not RenpyDataCandidates.key_binding(binding.group(1)):
                if flags is not None: flags.add(binding.group(1))
                yield from data_rows(expression[binding.end():], "eval", start + 1 + expression[:binding.end()].count("\n"), flags)
            elif line.startswith("$"):
                yield from data_rows(expression, "exec", start + 1, flags)


def compiled_nodes(root, folder=""):
    pending = [(root, 0, folder)]
    visited = set()
    while pending:
        item, parent_line, language = pending.pop()
        if not isinstance(item, (Symbol, list, tuple, dict)) or id(item) in visited:
            continue
        visited.add(id(item))
        if len(visited) > MAX_ITEMS:
            raise ValueError("script node limit")
        line = parent_line
        if isinstance(item, Symbol):
            info = item.fields
            line = info.get("linenumber", 0)
            location = info.get("location", ())
            if not line and isinstance(location, tuple) and len(location) > 1:
                line = location[1]
            if not isinstance(line, int) or line <= 0:
                line = parent_line
            if item.name in ("renpy.ast.Translate", "renpy.ast.TranslateSay", "renpy.ast.TranslateString", "renpy.ast.TranslateBlock", "renpy.ast.TranslateEarlyBlock", "renpy.ast.TranslatePython"):
                language = plain(info.get("language"))
            yield item, line, language
            pending.extend((child, line, language) for child in reversed(list(info.values())))
            pending.extend((child, line, language) for child in reversed(item.items))
            pending.extend((child, line, language) for child in reversed(item.args))
        elif isinstance(item, dict):
            pending.extend((child, line, language) for child in reversed(list(item.values())))
        else:
            pending.extend((child, line, language) for child in reversed(item))


def compiled_rows(root, functions=None, rebound=None, definitions=None, registry=None, remember=None, images=None, flags=None, writes=None, declared=None, scoped=False, folder=""):
    def display_rows(item, line):
        info = item.fields
        if images is not None and item.name == "renpy.ast.Image":
            name = info.get("imgname")
            if isinstance(name, (list, tuple)) and all(isinstance(part, str) for part in name):
                images.add(" ".join(name))
        if item.name in ("renpy.ast.Python", "renpy.ast.EarlyPython", "renpy.ast.Define", "renpy.ast.Default"):
            code = info.get("code")
            if isinstance(code, Symbol) and not RenpyDataCandidates.key_binding(info.get('varname')):
                if flags is not None and info.get('varname'): flags.add(info['varname'])
                statement = item.name in ("renpy.ast.Python", "renpy.ast.EarlyPython")
                yield from data_rows(plain(code.fields.get("source")), "exec" if statement else "eval", line or 1, flags)
        if item.name in ('renpy.ast.If', 'renpy.sl2.slast.SLIf'):
            for entry in info.get('entries', ()):
                if isinstance(entry, (tuple, list)) and entry:
                    RenpyDataCandidates.condition_inputs(plain(entry[0]), flags)
        if item.name == "renpy.ast.PyCode":
            yield from marked_rows(info.get("source"), line)
        elif item.name.endswith(".PyExpr"):
            yield from marked_rows(plain(item), line or 1)
        if writes is not None and info.get("store", "store") in ("store", None):
            if item.name in ("renpy.ast.Python", "renpy.ast.EarlyPython"):
                code = info.get("code")
                if isinstance(code, Symbol):
                    character_writes(plain(code.fields.get("source")), writes)
            elif item.name in ("renpy.ast.Define", "renpy.ast.Default"):
                key = info.get("varname")
                if key in declared:
                    writes.add(key)
                declared.add(key)
        if registry is not None and item.name in ("renpy.ast.Python", "renpy.ast.EarlyPython"):
            code = info.get("code")
            if isinstance(code, Symbol):
                registry_names(code.fields.get("source"), registry)
        if functions is not None and item.name in ("renpy.ast.Python", "renpy.ast.EarlyPython") and info.get("store", "store") in ("store", None):
            code = info.get("code")
            if isinstance(code, Symbol) and code.fields.get("mode") == "exec":
                register_functions(code.fields.get("source", ""), functions, rebound)
        if functions is not None and item.name in ("renpy.ast.Define","renpy.ast.Default"):
            rebound.add(info.get("varname",""))
        if definitions is not None and item.name == "renpy.ast.Define" and info.get("store", "store") in ("store", None):
            code = info.get("code")
            if isinstance(code, Symbol):
                name = character_definition(definitions, info.get("varname"), plain(code.fields.get("source")))
                if name:
                    yield line or 1, "display-name", name
        if remember and item.name in ("renpy.ast.Translate", "renpy.ast.TranslateSay"):
            identifier = plain(info.get("identifier"))
            language = plain(info.get("language")) or "source"
            block = [item] if item.name.endswith("TranslateSay") else info.get("block") or []
            for index, child in enumerate(block):
                if identifier and isinstance(child, Symbol) and child.name in ("renpy.ast.Say", "renpy.ast.TranslateSay"):
                    remember(language, "say/" + identifier + "/" + str(index), plain(child.fields.get("what")))
        if item.name == "renpy.ast.TranslateString" and remember:
            original, translated = plain(info.get("old")), plain(info.get("new"))
            if original:
                remember("source", "string/" + original, original)
                remember(plain(info.get("language")), "string/" + original, translated)
        if item.name in ("renpy.ast.Say", "renpy.ast.TranslateSay"):
            yield line, "say", plain(info.get("what")), plain(info.get("who"))
        elif item.name == "renpy.ast.Menu":
            for choice in info.get("items", []):
                if isinstance(choice, (tuple, list)) and len(choice) >= 2:
                    yield line, "choice", plain(choice[0])
        elif item.name == "renpy.ast.TranslateString":
            yield line, "string", plain(info.get("new") or info.get("old"))
        elif item.name == "renpy.sl2.slast.SLUse":
            args = info.get("args") or info.get("arguments")
            if isinstance(args, Symbol):
                for pair in args.fields.get("arguments", ()):
                    if isinstance(pair, (tuple, list)) and len(pair) == 2 and not RenpyDataCandidates.key_arg(pair[0]):
                        yield from data_rows(plain(pair[1]), "eval", line or 1, flags)
        elif item.name.endswith('.ArgumentInfo'):
            for pair in info.get('arguments', ()):
                if isinstance(pair, (tuple,list)) and len(pair) == 2 and not RenpyDataCandidates.key_arg(pair[0]):
                    yield from data_rows(plain(pair[1]), 'eval', line or 1, flags)
        elif item.name == "renpy.sl2.slast.SLFor":
            yield from data_rows(plain(info.get("expression")), "eval", line or 1, flags)
        elif item.name == "renpy.sl2.slast.SLDisplayable":
            for expr in info.get("positional", ()):
                yield from marked_rows(plain(expr), line or 1)
            for pair in info.get("keyword", ()):
                if isinstance(pair, (tuple, list)) and len(pair) == 2:
                    yield from marked_rows(plain(pair[1]), line or 1)
            display = info.get("displayable")
            args = info.get("positional")
            if isinstance(display, Symbol) and display.name in SCREEN_CALLS and isinstance(args, (tuple, list)) and args:
                yield line, "screen", literal(args[0])
                yield from conditional_screen_rows(plain(args[0]).lstrip(), line or 1)
                yield from data_rows(plain(args[0]), 'eval', line or 1, flags)
            for pair in info.get("keyword", ()):
                if isinstance(pair, (tuple, list)) and len(pair) == 2 and pair[0] in ('action', 'hovered', 'unhovered', 'tooltip', 'alt'):
                    yield from data_rows(plain(pair[1]), 'eval', line or 1, flags)
                if isinstance(pair, (tuple, list)) and len(pair) == 2 and pair[0] in ("tooltip", "alt"):
                    yield line, "screen", literal(pair[1])
                    yield from conditional_screen_rows(plain(pair[1]).lstrip(), line or 1)

    for item, line, language in compiled_nodes(root, folder):
        if scoped and item.name == "renpy.ast.TranslateString" and item.fields.get("old"):
            yield "", (line, "string", plain(item.fields["old"]))
        for row in display_rows(item, line):
            yield (language, row) if scoped else row


def resource_expression_depth(statement):
    # Ren'Py image/define expressions can continue on following physical lines.
    plain = QUOTED.sub('""', statement).split("#", 1)[0]
    return sum(plain.count(c) for c in "([{") - sum(plain.count(c) for c in ")]}")


def screen_values(text):
    # A local string that the screen itself interpolates is visible text. Restrict
    # assignments and uses to the same screen, and ignore arbitrary Python strings.
    bindings = {}
    displayed = set()
    screen_indent = None
    for line_no, line in enumerate(text.splitlines() + [""], 1):
        statement = line.strip()
        if not statement or statement.startswith("#"):
            continue
        indent = len(line.expandtabs()) - len(line.expandtabs().lstrip())
        if screen_indent is not None and indent <= screen_indent:
            for symbol in sorted(displayed):
                yield from bindings.get(symbol, ())
            screen_indent = None
        if re.match(r"screen\s+[a-zA-Z_]\w*\b", statement):
            screen_indent, bindings, displayed = indent, {}, set()
        elif screen_indent is not None:
            assignment = re.fullmatch(r"(?:\$\s*)?([A-Za-z_]\w*)\s*=\s*(.+)", statement)
            if assignment:
                value = literal(assignment[2])
                if value:
                    bindings.setdefault(assignment[1], []).append((line_no, "screen-text", value))
            label = re.match(r"^(?:text|textbutton|label)\s+", statement)
            if label:
                match = QUOTED.match(statement, label.end())
                if match:
                    displayed.update(re.findall(r"(?<!\[)\[([A-Za-z_]\w*)(?:![a-z]+)?\]", literal(match.group()) or ""))
    for symbol in sorted(displayed) if screen_indent is not None else ():
        yield from bindings.get(symbol, ())


def source_choices(text):
    """Only literal choices in a named script label, preceded by adjacent say statements."""
    links = {}
    lines = text.splitlines()
    labels = []
    for i, raw in enumerate(lines):
        statement = raw.strip()
        if not statement or statement.startswith("#"):
            continue
        indent = len(raw) - len(raw.lstrip(" "))
        while labels and labels[-1][0] >= indent:
            labels.pop()
        if re.fullmatch(r"label [A-Za-z_]\w*:", statement):
            labels.append((indent, statement[6:-1] not in ("main_menu","before_main_menu","splashscreen","preferences","settings","_game_menu")))
            continue
        if statement != "menu:" or not labels or not labels[-1][1] or "\t" in raw:
            continue
        previous = []
        for j in range(i-1, max(-1, i-25), -1):
            row = lines[j]
            if not row.strip() or row.lstrip().startswith("#"):
                continue
            if len(row)-len(row.lstrip(" ")) != indent:
                break
            literal_row = row.strip()
            quote = QUOTED.search(literal_row)
            if not quote or literal_row[quote.end():].strip() or not re.fullmatch(r"(?:[A-Za-z_]\w*)?", literal_row[:quote.start()].strip()):
                break
            value = literal(quote.group())
            if not value or len(value)>600 or sum(map(len,previous))+len(value)>1200:
                break
            previous.append(value)
            if len(previous)==3:
                break
        if not previous:
            continue
        choices, level = [], None
        for j in range(i+1,min(len(lines),i+513)):
            row = lines[j]
            if not row.strip() or row.strip().startswith("#"):
                continue
            depth = len(row) - len(row.lstrip(" "))
            if depth<=indent:
                break
            if level is None:
                level=depth
            if depth>level:
                continue
            item=row.strip()
            quote=QUOTED.match(item)
            if depth!=level or not quote or item[quote.end():].strip()!=":":
                choices=[];break
            choices.append((j+1,literal(quote.group())))
            if len(choices)>64:
                break
        if 2<=len(choices)<=64:
            for k,(line,value) in enumerate(choices):
                links[line,value]=[list(reversed(previous)),"line:"+str(i+1)+"/choices/"+str(k)]
    return links


def source_rows(text, flags=None):
    yield from source_markers(text, flags)
    yield from screen_values(text)
    blocks = []
    expression_depth = 0
    for line_no, line in enumerate(text.splitlines(), 1):
        statement = line.lstrip()
        if expression_depth:
            expression_depth = max(0, expression_depth + resource_expression_depth(statement))
            continue
        if re.match(r"^(?:image|define|default)\s+[^=]+=", statement):
            expression_depth = max(0, resource_expression_depth(statement))
            continue
        if not statement or statement.startswith("#"):
            continue
        indent = len(line[:len(line)-len(statement)].expandtabs(8))
        while blocks and blocks[-1][0] >= indent:
            blocks.pop()
        parent = blocks[-1][1] if blocks else ""
        prefix = statement.split(None, 1)[0].rstrip(":")
        if parent == "skip" or re.match(r"^(?:(?:init(?:\s+-?\d+)?|early)\s+)?python\b.*:\s*(?:#.*)?$", statement) or prefix in ("image", "layeredimage", "scene", "show", "camera", "transform", "style") and re.search(r":\s*(?:#.*)?$", statement):
            blocks.append((indent, "skip"))
            continue
        if prefix in ("screen", "menu") and statement.rstrip().endswith(":"):
            blocks.append((indent, prefix))
            continue
        if re.match(r"^translate\s+[\w.-]+\s+strings\s*:", statement):
            blocks.append((indent, "translation"))
            continue
        if parent == "translation":
            if prefix == "new":
                yield line_no, "string", literal(statement[len(prefix):])
            continue
        strings = QUOTED.finditer(statement)
        first = next(strings, None)
        if not first:
            continue
        left = statement[:first.start()].strip()
        if prefix in ("text", "textbutton", "tooltip", "alt") or prefix == "label" and parent == "screen":
            if re.fullmatch(r"(?:text|textbutton|label|alt|tooltip)\s*(?:__?\s*\(\s*)?", left):
                yield line_no, "screen", literal(first.group())
            continue
        if parent == "screen" or prefix in CONTROL or statement.startswith("$"):
            continue
        if not left:
            after = statement[first.end():].lstrip()
            second = QUOTED.match(after)
            yield line_no, "choice" if parent == "menu" else "say", literal(second.group() if second else first.group())
        elif re.fullmatch(r"[^\W\d]\w*(?:\.[^\W\d]\w*)*(?:\s+@?[-\w]+)*", left, re.UNICODE):
            yield line_no, "say", literal(first.group()), left.split()[0]


def relname(value):
    name = plain(value).replace("\\", "/")
    path = PurePosixPath(name)
    if not name or path.is_absolute() or ".." in path.parts or "\0" in name or ":" in name or len(name) > 2048:
        return ""
    return path.as_posix()


def script_name(name):
    path = PurePosixPath(name)
    return (path.suffix.lower() in (".rpy", ".rpyc", ".rpym", ".rpymc")
            and not path.name.lower().startswith(("zz_fusion_", "zz-fusion-"))
            and not any(p.lower() in ("cache", "saves", "__pycache__") for p in path.parts))


def translation_locales(text):
    # A translate block owns its indented suite, even outside a tl directory.
    result = {}
    scope = None
    for number, line in enumerate(text.splitlines(), 1):
        statement = line.lstrip()
        if not statement or statement.startswith("#"):
            continue
        indent = len(line[:len(line) - len(statement)].expandtabs(8))
        if scope and indent <= scope[0]:
            scope = None
        declaration = re.match(r"^translate\s+([\w.-]+)\s+[^:]+:", statement)
        if declaration:
            scope = (indent, declaration[1] if declaration[1] != "None" else "")
        if scope:
            result[number] = scope[1]
    return result


def localized_source_rows(text, scopes, folder, rows):
    lines = text.splitlines()
    for row in rows:
        number, kind, value = row[:3]
        language = scopes.get(number, folder)
        yield language, row
        # Ren'Py's generated dialogue translations keep the original say statement
        # directly above its replacement. The same literal in both is also original.
        if language and kind == "say" and number > 1:
            comment = lines[number - 2].lstrip()
            if comment.startswith("#") and comment[1:].strip() == lines[number - 1].strip():
                yield "", row


def folder_locale(name):
    parts = PurePosixPath(name).parts
    return next((parts[i+1] for i in range(len(parts)-2) if parts[i].lower() == "tl"), "")


def scan_tree(root, prefix):
    engine = prefix == "renpy/common/"
    functions, rebound = {}, set()
    rows, issues, inputs, native, shared_positions = [], [], [], [], []
    definitions, speakers, registry, observed = {}, {}, {}, set()
    images, flags = set(), set()
    writes, declared = set(), set()
    count = total_bytes = text_bytes = candidate_bytes = 0
    candidates = []
    candidates_limited = False
    partial = False
    def issue(where, message):
        nonlocal partial
        partial = True
        if len(issues) < 128:
            issues.append([where, str(message)[:250]])

    sources = {}  # loose files shadow archived copies; plaintext shadows compiled siblings.
    archives = []
    try:
        for base, directories, names in os.walk(root, followlinks=False):
            directories[:] = sorted(d for d in directories if d.lower() not in ("saves", "cache", "__pycache__") and not os.path.islink(os.path.join(base, d)) and not getattr(os.lstat(os.path.join(base, d)), "st_file_attributes", 0) & 0x400)
            if engine and Path(base) == root:
                # SDK language packs cannot prove the game's story has a localization.
                directories[:] = [d for d in directories if d.lower() != "tl"]
            for file in sorted(names):
                path = Path(base) / file
                if path.is_symlink() or getattr(path.lstat(), "st_file_attributes", 0) & 0x400:
                    continue
                name = path.relative_to(root).as_posix()
                if script_name(name):
                    sources[name] = (path, None, ())
                elif path.suffix.lower() == ".rpa":
                    archives.append(path)
                if len(sources) + len(archives) > 60000:
                    raise ValueError("script directory limit")
        for archive in sorted(archives, reverse=True):
            where = archive.relative_to(root).as_posix()
            try:
                with archive.open("rb") as stream:
                    index, key, stop = archive_index(stream)
                for keyname, spans in index.items():
                    name = relname(keyname)
                    if name and script_name(name):
                        sources.setdefault(name, (archive, where, (spans, key, stop)))
                        if len(sources) > 60000:
                            raise ValueError("script directory limit")
            except (OSError, ValueError, TypeError, KeyError, IndexError, OverflowError, zlib.error) as error:
                issue(where, error)
        handlers = {}
        try:
            # Loose updated compiled-only overrides must take precedence over an archived source.
            # Read neutral/original scripts before processing alternate localizations.
            for name in sorted(sources, key=lambda n: (bool(folder_locale(n)), n)):
                path, archive, spec = sources[name]
                compiled_script = name.lower().endswith(("rpyc", "rpymc"))
                if compiled_script and name[:-1] in sources and (archive or not sources[name[:-1]][1]):
                    continue
                if not compiled_script and archive and name+"c" in sources and not sources[name+"c"][1]:
                    continue
                origin = prefix + (archive+"!/" if archive else "") + name
                try:
                    if archive:
                        if path not in handlers:
                            handlers[path] = path.open("rb")
                        body = archive_file(handlers[path], *spec)
                    else:
                        if path.stat().st_size > MAX_FILE:
                            raise ValueError("script file limit")
                        body = path.read_bytes()
                    total_bytes += len(body)
                    if total_bytes > 1024 * 1024 * 1024:
                        issue(origin, "script byte limit")
                        break
                    digest = hashlib.sha256(body).hexdigest()
                    locale = folder_locale(name)
                    def remember(language, key, value):
                        if len(native) < MAX_ROWS and isinstance(value, str) and len(value) <= MAX_TEXT:
                            native.append([language or locale or "source", key, value, origin])
                        elif len(native) == MAX_ROWS:
                            issue(origin, "localized table limit")
                    choice_refs = {}
                    original_strings = []
                    if compiled_script:
                        parsed = compiled_rows(compiled(body), functions if not locale else None, rebound, definitions if not locale else None, registry if not locale else None, remember, images, flags, writes if not locale else None, declared, scoped=True, folder=locale)
                    else:
                        text = body.decode("utf-8-sig")
                        images.update(" ".join(m[1].split()) for m in re.finditer(
                            r"(?m)^image[ \t]+([\w.-]+(?:[ \t]+[\w.-]+)*)[ \t]*(?:=|:)", text))
                        if not locale:
                            source_functions(text, functions, rebound, registry, writes, declared)
                            character_rows = list(source_characters(text, definitions))
                        scopes = translation_locales(text)
                        if locale or scopes:
                            original = ""
                            for number, statement in enumerate(text.splitlines(), 1):
                                match = re.match(r"^\s*(old|new)\s+(.+)$", statement)
                                if not match:
                                    if statement.strip() and not statement.lstrip().startswith("#"):
                                        original = ""
                                    continue
                                if match[1] == "old":
                                    original = literal(match[2])
                                    original_line = number
                                elif original:
                                    original_strings.append(("", (original_line, "string", original)))
                                    remember("source", "string/" + original, original)
                                    remember(scopes.get(number, locale), "string/" + original, literal(match[2]))
                                    original = ""
                        choice_refs = source_choices(text)
                        parsed = itertools.chain(original_strings, localized_source_rows(text, scopes, locale, itertools.chain(() if locale else character_rows, source_rows(text, flags))))
                    inputs.append(origin)
                    emitted = set()
                    positions = {}
                    for declared_locale, entry in parsed:
                        row_locale = declared_locale
                        line, kind, value = entry[:3]
                        if engine and kind == "data-candidate":
                            continue  # SDK tables describe the engine; its marked interface strings are read above.
                        if (row_locale, tuple(entry)) in emitted:
                            continue
                        emitted.add((row_locale, tuple(entry)))
                        if value and not row_locale and kind != "data-candidate":
                            speaker = entry[3] if len(entry) == 4 and kind == "say" else ""
                            if speaker: observed.add(speaker)
                            if value in speakers and speakers[value] != speaker:
                                speakers[value] = ""
                            else:
                                speakers[value] = speaker
                        if value and len(value) <= MAX_TEXT and "\0" not in value and value.strip() and any(c.isalpha() for c in value):
                            size = len(value.encode("utf-8"))
                            if kind == "data-candidate":
                                if len(candidates) >= MAX_ROWS or candidate_bytes + size > 96 * 1024 * 1024:
                                    candidates_limited = True
                                else:
                                    candidate_bytes += size
                                    candidates.append((origin, line, kind, value, row_locale, digest, size))
                                continue
                            text_bytes += size
                            if text_bytes > 96 * 1024 * 1024:
                                issue(origin, "display text byte limit")
                                break
                            # Compiled statements can share a physical line. The original-text
                            # digest below keeps every distinct display string addressable.
                            if kind == "say" and (line <= 0 or positions.setdefault(line, value) != value):
                                if len(shared_positions) < 128:
                                    shared_positions.append([origin, line])
                            key = hashlib.sha256((str(line) + "\0" + kind + "\0" + value).encode("utf-8")).hexdigest()
                            rows.append([origin, line, kind, value, row_locale, digest, key] + (choice_refs.get((line,value),[]) if kind=="choice" else []))
                            if len(rows) >= MAX_ROWS:
                                issue(origin, "display record limit")
                                break
                    count += 1
                    if len(rows) >= MAX_ROWS or text_bytes > 96 * 1024 * 1024:
                        break
                except (OSError, ValueError, TypeError, KeyError, IndexError, OverflowError, RecursionError, zlib.error, struct.error) as error:
                    issue(origin, error)
        finally:
            for stream in handlers.values():
                stream.close()
    except OSError as error:
        issue("game", error)
    # Original dialogue, choices and screen rows retain priority at the cap.
    # A technical image id can coincide with a word in independent dialogue.
    for origin, line, kind, value, row_locale, digest, size in candidates:
        if value in images or RenpyDataCandidates.is_known_test(value, flags):
            continue
        if len(rows) >= MAX_ROWS or text_bytes + size > 96 * 1024 * 1024:
            candidates_limited = True
            break
        key = hashlib.sha256((str(line) + "\0" + kind + "\0" + value).encode("utf-8")).hexdigest()
        rows.append([origin, line, kind, value, row_locale, digest, key] + (choice_refs.get((line,value),[]) if kind=="choice" else []))
        text_bytes += size
    if candidates_limited:
        issue(prefix, "data candidate record or byte limit")
    dynamic = sorted(k for k, values in definitions.items() if values == {None})
    labels = {key: next(iter(values - {None})) for key, values in definitions.items() if len(values - {None}) == 1}
    labels.update((key, key) for key in dynamic)
    for key in observed.intersection(registry):
        if key not in definitions and len(registry[key]) == 1:
            labels[key] = next(iter(registry[key]))
    # Dynamic declarations remain editable in the roster. Only attribute their
    # dialogue when the variable has a single identity across known writes.
    unstable = writes.intersection(dynamic)
    bindings = {text: symbol for text, symbol in speakers.items() if symbol in labels and symbol not in unstable}
    return {"native": native if any(r[0] != "source" for r in native) else [], "positions": shared_positions, "speakers": bindings, "characters": labels, "dynamicCharacters": dynamic, "files": count, "inputs": inputs, "rows": rows, "issues": issues, "partial": partial, "formatters": verified(functions, rebound) if not issues and not partial else []}


def scan(root, common=None):
    result = scan_tree(root, "game/")
    common = common if common is not None else root.parent / "renpy" / "common"
    if not common.is_dir() or common.is_symlink():
        return result
    shared = scan_tree(common, "renpy/common/")
    for field in ("rows", "issues", "positions", "inputs"):
        result[field].extend(shared[field])
    result["partial"] = result["partial"] or shared["partial"]
    result["files"] += shared["files"]
    return result


if __name__ == "__main__":
    arguments = argparse.ArgumentParser()
    arguments.add_argument("game")
    args = arguments.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")
    json.dump(scan(Path(args.game)), sys.stdout, ensure_ascii=False, separators=(",", ":"))

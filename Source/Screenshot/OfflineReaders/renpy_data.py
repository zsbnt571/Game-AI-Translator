# Shared by the isolated offline reader and the Ren'Py 7/8 bridge.
# Never evaluate author expressions, import game modules or enumerate game objects.
class RenpyDataCandidates(object):
    import ast as _ast
    import re as _re

    try:
        _string_types = (basestring,)
    except NameError:
        _string_types = (str,)
    _identifier = _re.compile(r"^[a-zA-Z_][a-zA-Z_0-9]*$")
    _qualified = _re.compile(r"^[\w-]+(?:[./\\][\w-]+)+$", _re.UNICODE)
    _path = _re.compile(r"^(?:[a-z]:[/\\]|(?:[a-z]+:)?//|\.{0,2}[/\\])|\.(?:png|jpe?g|webp|gif|svg|bmp|ogg|mp[34]|wav|opus|flac|webm|mov|avi|otf|ttf|rpy[cm]?|pyc?|json|yaml|xml|zip|rpa|dll|exe)(?:$|[?#])", _re.I)
    _hex = _re.compile(r'^(?:[\da-fA-F]{6}|[\da-fA-F]{8})$')
    _palette_value = _re.compile(r'^(?:#(?:[\da-fA-F]{3}|[\da-fA-F]{4})|#?(?:[\da-fA-F]{6}|[\da-fA-F]{8}))\Z')
    _condition = _re.compile(r"^(?:[\w.]+(?:\s+(?:and|or)\s+[\w.]+)+$)|^(?:!?[\w.-]+\s*\|\s*)+!?[\w.-]+$|^(?:[#][\da-fA-F]{3,8}|[+\-=\s]+)$")
    _expression = _re.compile(r"^\s*[\w.]+\s*(?:==|!=|<=|>=|:=)\s*[\w.'\x22]+$")

    @classmethod
    def _string(cls, node):
        if hasattr(cls._ast, 'Constant'):
            if isinstance(node, cls._ast.Constant) and isinstance(node.value, cls._string_types):
                return node.value
        elif isinstance(node, cls._ast.Str):
            value = node.s
            return value if isinstance(value, cls._string_types) else None
        return None

    @classmethod
    def _none(cls, node):
        return isinstance(node, cls._ast.Name) and node.id == 'None' or (
            hasattr(node, 'value') and node.value is None)

    @classmethod
    def _readable(cls, value, prose_slot):
        text = value.strip()
        if not text or len(text) > 6000 or not any(c.isalpha() for c in text):
            return False
        if ('|' in text and cls._re.match(r'^[\w.\s!|()-]+$', text)) or cls._path.search(text) or cls._qualified.match(text) or cls._condition.search(text) or cls._expression.match(text):
            return False
        if cls._re.match(r'^(?:\[[\w.!]+\]|\{[^{}]*\})+$', text):
            return False
        if text.startswith(('[(', '[{', "['", '["', "{'", '{"', "('", '("')) and text.endswith((']', '}', ')')):
            return False  # serialized tables used as keys, not their display values
        if cls._hex.match(text) and any(c.isdigit() for c in text):
            return False
        if cls._re.match(r'^\d{3,}[a-zA-Z]\w*$', text) or text.endswith(('/', '\\')) and not any(c.isspace() for c in text):
            return False
        if cls._identifier.match(text):
            if '_' in text or any(c.isdigit() for c in text):
                return False
            return bool(prose_slot or not text.islower())
        return True

    @classmethod
    def implementation_literal(cls, text):
        value = text.strip()
        if cls._re.search(r'(?:^|[/\\])\*{1,2}(?:[./\\]|\Z)|^\*\*[^ ]*\Z|^(?:function\s*\(|\(function\s*\(|(?:const|let|var)\s+[\w$]+\s*=)', value):
            return True
        if cls._re.match(r'^\[[^\s]+\]\Z', value) or cls._re.match(r'^(?:[%][sdif]|[%]\([.\w]+\)[sdif]|[\s,./+:()-])+\Z', value):
            return True
        if '{/' not in value and not any(c.isspace() for c in value) and any(c in value for c in ('[','{','%')):
            if ('/' in value or '\\' in value or cls._re.match(r'^[\w.-]+=[\[{%]', value)
                    or '_' in value and cls._re.match(r'^[\w.%[\]{}-]+$', value)):
                return True
        # Computed identifiers and resource keys (sprite_[pose], [screen]_screen)
        # are not visible prose. A literal word separator or punctuation distinguishes captions.
        return bool(cls._re.match(r'^(?=[\w.\[\]-]*_)(?=[\w.\[\]-]*\[)[\w.\[\]-]+$', value))

    @classmethod
    def condition_inputs(cls, expr, flags):
        if flags is None or not isinstance(expr, cls._string_types): return
        try:
            root = cls._ast.parse(expr.strip(), mode='eval')
        except (SyntaxError, ValueError, TypeError, RuntimeError, OverflowError):
            return
        for part in cls._ast.walk(root):
            if isinstance(part, cls._ast.Name):
                flags.add(part.id)
            if isinstance(part, cls._ast.Attribute):
                flags.add(part.attr)
            literal = cls._string(part)
            if literal and cls._identifier.match(literal):
                flags.add(literal)

    @classmethod
    def key_binding(cls, name):
        return bool(name and (name.startswith(('build.', 'style.')) or name.startswith('config.')
                    and name not in ('config.name','config.window_title','config.about')))

    @classmethod
    def is_known_test(cls, text, flags):
        match = cls._re.match(r'^not\s+([\w.]+)\Z', text.strip())
        return bool(match and match.group(1) in flags)

    @classmethod
    def key_arg(cls, name):
        return name in ('id','key','flag','flags','condition','filename','file','asset','image','icon',
                        'style','color','background','foreground','font','channel','label_name','screen_name')

    @classmethod
    def extract(cls, source, mode='exec', flags=None):
        if not isinstance(source, cls._string_types) or not source.strip():
            return []
        source = source.replace('\r\n', '\n').replace('\r', '\n')
        offset = 0
        try:
            if mode == 'exec' and any(line.strip() and not line.lstrip().startswith('#') for line in source.splitlines()):
                first = next(line for line in source.splitlines() if line.strip() and not line.lstrip().startswith('#'))
                if first[:1].isspace():
                    # Keep indentation inside multiline literals exactly as written.
                    source = 'if True:\n' + source
                    offset = 1
            tree = cls._ast.parse(source.lstrip(' \t') if mode == 'eval' else source, mode=mode)
        except (SyntaxError, ValueError, TypeError, RuntimeError, OverflowError):
            return []
        ast = cls._ast
        flags = set() if flags is None else flags
        def remember_flags(expr):
            for part in ast.walk(expr):
                if isinstance(part, ast.Name):
                    flags.add(part.id)
                literal = cls._string(part)
                if literal and cls._identifier.match(literal):
                    flags.add(literal)
        for part in ast.walk(tree):
            if isinstance(part, (ast.If, ast.IfExp, ast.While)):
                remember_flags(part.test)
            if isinstance(part, ast.Dict):
                for key, child in zip(part.keys, part.values):
                    if cls._string(key) in ('set','flags','flag','condition'):
                        remember_flags(child)
            if isinstance(part, ast.Name) and isinstance(part.ctx, ast.Store):
                flags.add(part.id)
            if isinstance(part, ast.Attribute) and isinstance(part.value, ast.Name) and part.value.id == 'store':
                flags.add(part.attr)
        # Statically collect text-bearing columns first. A plain lowercase word
        # may be dialogue in a text column but an internal id in the next one.
        candidates = []
        prose_columns = set()
        color_columns = set()

        def template(node):
            # Use positional Ren'Py fields for computed values. Only visible output is
            # captured at runtime. No author expression is evaluated by the bridge.
            parts = []
            def visit(part):
                literal = cls._string(part)
                if literal is not None:
                    parts.append(literal)
                elif isinstance(part, ast.BinOp) and isinstance(part.op, ast.Add):
                    visit(part.left)
                    visit(part.right)
                elif hasattr(ast, 'JoinedStr') and isinstance(part, ast.JoinedStr):
                    for child in part.values:
                        visit(child)
                else:
                    expr = part.value if hasattr(ast, 'FormattedValue') and isinstance(part, ast.FormattedValue) else part
                    parts.append('[%s]' % expr.id if isinstance(expr, ast.Name) else '[fusion_arg_%d]' % len(parts))
            visit(node)
            return ''.join(parts)

        def value(node, column=None, accept_string=False):
            if node is None:
                return
            literal = cls._string(node)
            if literal is not None:
                if accept_string:
                    if cls._hex.match(literal) and any(c.isdigit() for c in literal):
                        color_columns.add(column)
                    candidates.append((getattr(node, 'lineno', 1) - offset, literal, column))
                    if cls._readable(literal, False) and any(c.isspace() for c in literal.strip()):
                        prose_columns.add(column)
                return
            if isinstance(node, ast.Dict):
                # Some palettes omit # on individual entries. Numeric digits or
                # an explicit # elsewhere distinguish a palette from ordinary
                # words like DECADE or an isolated shout of AAAAAA.
                if len(node.values) > 1:
                    colors = [cls._string(child) for child in node.values]
                    if all(c and cls._palette_value.match(c) for c in colors) and any(
                            c.startswith('#') or any(ch.isdigit() for ch in c) for c in colors):
                        return
                for key, child in zip(node.keys, node.values):
                    if not cls.key_arg(cls._string(key)):
                        value(child, ('field', cls._string(key)), True)
            elif isinstance(node, (ast.List, ast.Tuple, ast.Set)):
                elements = node.elts
                # Conditional text variants are commonly [(condition, text),
                # (None, fallback)]. Conditions can contain human-looking words.
                pairs = bool(elements) and all(isinstance(e, (ast.Tuple, ast.List)) and len(e.elts) == 2 for e in elements)
                choices = pairs and any(cls._none(e.elts[0]) for e in elements) and all(
                    cls._none(e.elts[0]) or (cls._string(e.elts[0]) is not None and
                    cls._re.match(r'^(?:not\s+)?[\w.]+(?:\s*(?:\||and|or)\s*[\w.]+)*$', cls._string(e.elts[0]))) for e in elements)
                # Choice/label pairs also have positional structure. A sibling
                # identifier proves which side is an internal branch target.
                labels = pairs and not choices and all(cls._string(e.elts[1]) is not None and
                    cls._identifier.match(cls._string(e.elts[1])) for e in elements) and any(
                    '_' in cls._string(e.elts[1]) or any(c.isdigit() for c in cls._string(e.elts[1])) for e in elements)
                if choices or labels:
                    side = 1 if choices else 0
                    for entry in elements:
                        value(entry.elts[side], ('row', id(node), side), True)
                else:
                    for index, child in enumerate(elements):
                        slot = ('tuple', column, index) if isinstance(node, ast.Tuple) else ('list', id(node))
                        value(child, slot, True)
            elif isinstance(node, ast.IfExp):
                value(node.body, column, accept_string)
                value(node.orelse, column, accept_string)
            elif (isinstance(node, ast.BinOp) and isinstance(node.op, ast.Add)) or (
                    hasattr(ast, 'JoinedStr') and isinstance(node, ast.JoinedStr)):
                text = template(node)
                if cls._readable(text, False):
                    candidates.append((node.lineno - offset, text, column))
                elif isinstance(node, ast.BinOp):
                    value(node.left, column, accept_string)
                    value(node.right, column, accept_string)
            elif isinstance(node, ast.BinOp) and isinstance(node.op, ast.Mod):
                value(node.left, column, True)
            elif isinstance(node, ast.Call):
                func = node.func
                name = getattr(func, 'id', None) or getattr(func, 'attr', '')
                if isinstance(func, ast.Attribute) and isinstance(func.value, ast.Name) and func.value.id in ('build','re','os','sys','logging'):
                    return
                # These argument positions are text shown to the player. A prompt
                # default, input history, routing key, or return value isn't a label.
                direct = isinstance(func, ast.Name)
                engine = isinstance(func, ast.Attribute) and isinstance(func.value, ast.Name) and func.value.id == 'renpy'
                if (direct and name in ('Notify','Confirm','Text','Tooltip')) or (
                        engine and name in ('notify','input','confirm','say','display_menu')):
                    display = ('display', id(node))
                    prose_columns.add(display)
                    if name == 'display_menu':
                        pairs = node.args[0] if node.args else next((x.value for x in node.keywords if x.arg == 'items'), None)
                        if isinstance(pairs, (ast.List, ast.Tuple)):
                            for pair in pairs.elts:
                                if isinstance(pair, (ast.List, ast.Tuple)) and len(pair.elts) == 2:
                                    value(pair.elts[0], display, True)
                        return
                    index = 1 if name == 'say' else 0
                    key = {'input':'prompt', 'say':'what', 'Text':'text', 'Tooltip':'default'}.get(name, 'message')
                    msg = node.args[index] if len(node.args)>index else next((x.value for x in node.keywords if x.arg==key), None)
                    value(msg, display, True)
                    return
                if name == 'format' and isinstance(func, ast.Attribute):
                    value(func.value, column, True)
                    return
                if name in ('startswith','endswith','split','rsplit','splitlines','replace','join','strip','lstrip','rstrip',
                            'find','rfind','index','count','partition','rpartition','getattr','setattr','hasattr','get','pop',
                            'compile','match','fullmatch','search','sub','subn','findall','finditer','escape','open','load',
                            'loadable','play','queue','Image','Frame','Movie','Animation','Sound','Play','Queue',
                            'Hide','Jump','Preference','ShowMenu','SetField','ToggleField','FileAction','__import__','exec','eval',
                            'system','print','log','debug','range','set','add','remove','discard'):
                    return
                start = 1 if name in ('insert','setdefault','Show','Call','SetScreenVariable','SetVariable') else 0
                for child in node.args[start:]:
                    value(child, column, True)
                for kw in node.keywords:
                    if not cls.key_arg(kw.arg):
                        value(kw.value, ('field', kw.arg), True)
            elif isinstance(node, (ast.ListComp, ast.GeneratorExp)):
                value(node.elt, column, True)
                for comp in node.generators:
                    value(comp.iter, column, True)
            # Subscripts, comparisons, attributes and test expressions hold keys.

        def statement(node):
            if isinstance(node, (ast.Assign, getattr(ast, 'AnnAssign', ast.Assign), ast.AugAssign)):
                targets = getattr(node, 'targets', None) or [getattr(node, 'target', None)]
                # A subscript on the LHS is a table update. Only its RHS can be text.
                if not all(isinstance(t, ast.Name) and cls.key_arg(t.id) for t in targets):
                    value(node.value, ('assigned', id(node)), True)
            elif isinstance(node, ast.Return):
                value(node.value, None, True)
            elif isinstance(node, ast.Expr) and isinstance(node.value, ast.Call):
                value(node.value, ('call', id(node)), True)
            else:
                if isinstance(node, (ast.FunctionDef, getattr(ast, 'AsyncFunctionDef', ast.FunctionDef))):
                    for default in list(node.args.defaults) + list(getattr(node.args, 'kw_defaults', ())):
                        value(default, None, True)
                if isinstance(node, ast.For):
                    value(node.iter)
                for block in ('body', 'orelse', 'finalbody', 'handlers'):
                    for child in getattr(node, block, ()):
                        statement(child)
        try:
            if mode == 'eval':
                value(tree.body, None, True)
            else:
                for node in tree.body:
                    statement(node)
            return [(line, text) for line, text, column in candidates if not cls.implementation_literal(text) and not cls.is_known_test(text, flags) and cls._readable(text, column in prose_columns)
                    and not (column in color_columns and cls._hex.match(text))]
        except (ValueError, TypeError, RuntimeError, OverflowError):
            return []


class RenpyDisplayForms(object):
    """Map one rendered Text back to an authored row without executing game code."""
    import re as _re
    _tag = _re.compile(r'(?<!\{)\{(/?)([A-Za-z#][\w#-]*)(?:=[^{}\n]*)?\}')
    _field = _re.compile(r'(?<!%)%(?:[A-Za-z_][A-Za-z_0-9]+%|\([A-Za-z_]\w*\)[sdif]|[sdif])|(?<!\{)\{(?:\d*|[A-Za-z_]\w*)(?::[^{}\n]+)?\}(?!\})|(?<!\[)\[[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*(?:![a-z]+)?\]')
    _tags = frozenset(('b','i','u','s','a','color','size','font','alpha','cps','outlinecolor','plain','k','rb','rt','noalt','alt','nw','w','p','fast','vspace','space','image','art','shader','vertical','horiz','ruby'))
    def __init__(self):
        self.patterns = {}
        self.segments = {}
        self.styled = {}
        self.spellings = set()

    @classmethod
    def fields(cls, text):
        return [m for m in cls._field.finditer(text)
                if not (m.group().startswith('{') and m.group()[1:-1] in cls._tags)]

    def register(self, source):
        if source in self.spellings: return
        self.spellings.add(source)
        if '{' in source:
            plain, spans = self.untag(source)
            if spans and plain:
                self.styled.setdefault(plain, []).append((source, spans))
        lines = source.split('\n')
        if len(lines) > 1:
            for pos, line in enumerate(lines):
                if len(line.strip()) >= 3:
                    self.segments.setdefault(line, []).append((source, pos, len(lines)))
        fields = self.fields(source)
        if not fields or len(fields) > 12: return
        pieces, cursor = [], 0
        for m in fields:
            pieces.append(source[cursor:m.start()])
            cursor = m.end()
        pieces.append(source[cursor:])
        weight = sum(len(s.strip()) for s in pieces)
        if weight < 3 or any(not s for s in pieces[1:-1]): return
        prefix = pieces[0][:2] if len(pieces[0]) >= 2 else ''
        self.patterns.setdefault(prefix, []).append((source, weight, [m.group() for m in fields], pieces))

    @staticmethod
    def captures(query, pieces):
        if not query.startswith(pieces[0]) or not query.endswith(pieces[-1]): return None
        begin, end = len(pieces[0]), len(query) - len(pieces[-1])
        values = []
        for index, anchor in enumerate(pieces[1:-1], 1):
            at = query.find(anchor, begin, end)
            if at <= begin: return None
            values.append(query[begin:at])
            begin = at + len(anchor)
        values.append(query[begin:end])
        if any(not v or len(v) > 256 or any(a in v for a in pieces[1:-1]) for v in values):
            return None
        return values

    @classmethod
    def untag(cls, raw):
        # Retain only balanced markup. Arbitrary brace expressions remain literal.
        stack, spans, chunks, cursor, visible = [], [], [], 0, 0
        for m in cls._tag.finditer(raw):
            name = m.group(2)
            if not name.startswith('#') and name not in cls._tags: continue
            piece = raw[cursor:m.start()]
            chunks.append(piece)
            visible += len(piece)
            cursor = m.end()
            if name.startswith('#'):
                spans.append((visible, visible, m.group(), ''))
            elif not m.group(1):
                stack.append((name, visible, m.group()))
            elif stack and stack[-1][0] == name:
                _, begin, opening = stack.pop()
                spans.append((begin, visible, opening, m.group()))
            else:
                return raw, []
        if stack: return raw, []
        chunks.append(raw[cursor:])
        return ''.join(chunks), spans

    @classmethod
    def restyle(cls, plain, text, spans):
        edits = []
        for begin, end, opening, closing in spans:
            unchanged = plain[begin:end]
            if not unchanged:
                if begin not in (0, len(plain)): return None
                at = 0 if begin == 0 else len(text)
                edits.append((at, at, opening, closing))
            elif begin == 0 and end == len(plain):
                edits.append((0, len(text), opening, closing))
            elif text.count(unchanged) == 1:
                at = text.index(unchanged)
                edits.append((at, at + len(unchanged), opening, closing))
            else: return None
        # Closing inner tags first, opening outer tags first at shared boundaries.
        for pos in sorted(set(p for a,b,_,_ in edits for p in (a,b)), reverse=True):
            close = ''.join(v[3] for v in sorted(edits, key=lambda t:-t[0]) if v[1] == pos)
            op = ''.join(v[2] for v in sorted(reversed(edits), key=lambda t:-t[1]) if v[0] == pos)
            text = text[:pos] + close + op + text[pos:]
        return text

    @classmethod
    def fill(cls, text, fields, captures):
        values = {}
        for field, val in zip(fields, captures):
            values.setdefault(field, []).append(val)
        ordered = set(('%s','%d','%i','%f','{}'))
        used = {}
        chunks, offset = [], 0
        for m in cls.fields(text):
            key = m.group()
            items = values.get(key)
            index = used.get(key,0)
            if items is None or index >= len(items): return None
            if key not in ordered and len(set(items)) != 1: return None
            chunks.extend((text[offset:m.start()], items[index]))
            offset = m.end()
            used[key] = index + 1
        if any(used.get(key) != len(vals) for key, vals in values.items()): return None
        return ''.join(chunks) + text[offset:]

    def lookup(self, value, lookup, terminal_matches=None):
        trimmed = value.strip()
        if trimmed != value and trimmed:
            previous = lookup(trimmed) if trimmed in self.spellings else None
            match = (trimmed, previous, 'whitespace') if previous is not None else self.lookup(trimmed, lookup)
            if match:
                begin = len(value) - len(value.lstrip())
                return match[0], value[:begin] + match[1] + value[begin+len(trimmed):], match[2]
        plain, spans = self.untag(value)
        if spans:
            # The author may already have styled this sentence before another
            # screen pass wraps e.g. a username. Reapply only newly added tags.
            styled = list(self.styled.get(plain, ()))
            if plain in self.spellings: styled.append((plain, ()))
            matches, best = [], -1
            for source, original in styled:
                if len(original) < best: continue
                extra = list(spans)
                for span in original:
                    if span not in extra: break
                    extra.remove(span)
                else:
                    translated = lookup(source)
                    if translated is None: continue
                    result = self.restyle(plain, translated, extra)
                    if result is None: continue
                    if len(original) > best: matches, best = [], len(original)
                    matches.append((source, result, 'markup'))
            if matches and len(set(m[1] for m in matches)) == 1: return matches[0]
        for query in [value] + ([plain] if plain != value else []):
            matches, best = [], -1
            for prefix in set((query[:2], '')):
                for source, score, fields, pieces in self.patterns.get(prefix, ()):
                    if score < best: continue
                    captures = self.captures(query, pieces)
                    if not captures: continue
                    if terminal_matches and fields[-1].startswith('[') and not any(c.isalnum() for c in pieces[-1]):
                        if not terminal_matches(fields[-1], captures[-1]): continue
                    translated = lookup(source)
                    if translated is None: continue
                    result = self.fill(translated, fields, captures)
                    if result is None: continue
                    if query != value:
                        result = self.restyle(plain, result, spans)
                        if result is None: continue
                    if score > best: matches, best = [], score
                    matches.append((source, result, 'template'))
            if matches and len(set(row[1] for row in matches)) == 1: return matches[0]
        parts = []
        for source, pos, length in self.segments.get(plain, ()):
            translated = lookup(source)
            if translated is None: continue
            lines = translated.split('\n')
            if len(lines) == length:
                result = self.restyle(plain, lines[pos], spans)
                if result is not None: parts.append((source, result, 'line'))
        if parts and len(set(row[1] for row in parts)) == 1: return parts[0]
        return None

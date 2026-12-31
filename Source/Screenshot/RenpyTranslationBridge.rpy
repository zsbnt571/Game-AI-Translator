# Fusion's optional runtime bridge. No game script, variable, menu action or style is rewritten.
init 999 python hide:
    # python hide hides assignments but functions still use the game's store
    # for global lookup. Give all nested callbacks their own Python namespace.
    def _fusion_private(fn):
        import sys, types
        native = sys.modules['builtins' if sys.version_info[0] >= 3 else '__builtin__']
        scope = native.dict(__name__='_fusion_bridge', __builtins__=native.__dict__,
                            __renpy__list__=native.list, __renpy__dict__=native.dict,
                            __renpy__set__=native.set)
        scope['config'] = config
        return types.FunctionType(fn.__code__, scope, fn.__name__, fn.__defaults__, fn.__closure__)

    @_fusion_private
    def _fusion_start():
        import os
        if not os.environ.get('FUSION_RENPY_PIPE') or not os.environ.get('FUSION_RENPY_SECRET'):
            return
        import renpy, threading, collections, weakref, json, ast, re, struct, time, hashlib
        # FUSION_RENPY_DATA_CANDIDATES
        try:
            string_type = basestring
        except NameError:
            string_type = str
        startup_translation = os.environ.get('FUSION_RENPY_TRANSLATION_START', '1') != '0'
        environment_path = getattr(renpy, '_fusion_environment_path', os.environ.get)
        reported_path = getattr(renpy, '_fusion_reported_path', lambda path: path)
        percent_token = re.compile(r'%%|%[A-Za-z_][A-Za-z_0-9]*%|%[sdif](?![A-Za-z_])|%\([A-Za-z_][A-Za-z_0-9]*\)[#0 +\-]*[0-9]*(?:\.[0-9]*)?[hlL]?[diouxXeEfFgGcrsa]')

        # Older Python runtimes can store a valid supplementary character
        # as a surrogate pair. Reject only unpaired halves on the JSON wire.
        invalid_scalar = re.compile(u'[\ud800-\udbff](?![\udc00-\udfff])|(?<![\ud800-\udbff])[\udc00-\udfff]')

        class Bridge(object):
            @staticmethod
            def stored_pairs_hash(pairs):
                # .NET ordinal order compares UTF-16 units, including astral
                # characters before BMP private-use characters. Bind exact UTF-8
                # bytes with little-endian lengths; this is not a display receipt.
                digest = hashlib.sha256()
                ordered = sorted(pairs, key=lambda pair: pair[0].encode('utf-16-be'))
                digest.update(struct.pack('<I', len(ordered)))
                for pair in ordered:
                    for value in pair:
                        data = value.encode('utf-8')
                        digest.update(struct.pack('<I', len(data)))
                        digest.update(data)
                return digest.hexdigest()

            def __init__(self):
                self.lock = threading.RLock()
                self.ready = threading.Event()
                self.cache = {}
                self.startup_exact = {}
                self.desktop_lookup = False
                self.reset_desktop_lookup()
                self.speaker_roles = {}
                self.speaker_widgets = weakref.WeakKeyDictionary()
                self.staged_cache = {}
                self.preparing = False
                self.startup_loaded = False
                self.pending = collections.OrderedDict()
                self.display_observations = set()
                self.menu_labels = {}
                self.picture_labels = {}
                self.picture_buttons = weakref.WeakKeyDictionary()
                self.drawing_picture = False
                self.menu_seen = set()
                self.menu_hits = []
                self.changed = set()
                self.refresh_all = False
                # Existing translations are primed before the first frame. Missing
                # translations always leave the game's own language intact.
                self.enabled = startup_translation
                self.connected = True
                self.epoch = 0
                self.dependencies = weakref.WeakKeyDictionary()
                self.marked_input_defaults = {}
                self.edited_inputs = weakref.WeakKeyDictionary()
                self.slow_pages = weakref.WeakKeyDictionary()
                self.say_widgets = weakref.WeakKeyDictionary()
                self.current_say = ""
                self.choice_group = None
                self.scopes = weakref.WeakKeyDictionary()
                self.pretranslated = weakref.WeakKeyDictionary()
                self.patterns = {}
                self.forms = RenpyDisplayForms()
                self.resolved = collections.OrderedDict()
                self.original_render = renpy.text.text.Text.render
                self.opening_keys = {}
                self.opening_used = set()
                self.opening_active = None
                self.opening_last_frame = None
                self.opening_widgets = weakref.WeakKeyDictionary()
                self.opening_policy = None
                self.opening_keep = ""
                self.opening_until = 0
                self.opening_pages = []
                self.fragment_paths = {}
                self.fragment_samples = {}
                self.original_set_text = renpy.text.text.Text.set_text
                self.original_tokenize = renpy.text.text.Text.tokenize
                self.decorated_dialogue = weakref.WeakKeyDictionary()
                self.contextual_outputs = set()
                self.cursor_next = 0
                self.cursor_state = None
                self.cursor_repairs = 0
                self.cursor_query = None
                self.cursor_query_source = 'pygame'
                self.cursor_history = []
                self.catalog = []
                self.catalog_set = set()
                self.catalog_skipped = 0
                self.source_language = 'Auto'
                self.catalog_source_locales = set()
                self.active_text_language = getattr(renpy.game.preferences, 'language', None)
                self.language_excluded = set()
                self.nonoriginal_nodes = set()
                self.ahead = []
                self.last_current = None
                self.character_runtime = False
                self.character_runtime_row = None
                self.character_runtime_displayable = None
                self.character_runtime_serial = 0
                self.character_runtime_facts = {}
                self.catalog_requested = startup_translation
                self.collect_catalog()
                self.previous_periodic = config.periodic_callback
                self.original_tags = renpy.text.text.Text.apply_custom_tags
                self.tags_static = isinstance(renpy.text.text.Text.__dict__.get('apply_custom_tags'), staticmethod)
                self.original_subsegment = renpy.text.text.TextSegment.subsegment
                self.font = os.path.join(os.environ.get('WINDIR', 'C:/Windows'), 'Fonts', 'msyh.ttc').replace('\\', '/')
                if not os.path.isfile(self.font):
                    self.font = None
                # Keep the existing Chinese/Japanese fallback first. Korean is
                # covered by Malgun when installed; never bundle system fonts.
                korean_font = os.path.join(os.environ.get('WINDIR', 'C:/Windows'), 'Fonts', 'malgun.ttf').replace('\\', '/')
                self.fallback_fonts = [font for font in (self.font, korean_font) if font and os.path.isfile(font)]
                self.glyph_fallback = os.environ.get('FUSION_RENPY_GLYPH_FALLBACK','1') != '0'
                # Explicit per-game selection only. Empty means the existing
                # original-font/missing-glyph behavior, including style metrics.
                self.custom_font = environment_path('FUSION_GAME_FONT_PATH', '').replace('\\', '/')
                self.independent_font = os.environ.get('FUSION_GAME_FONT_INDEPENDENT', '') == '1'
                if not self.custom_font or not os.path.isfile(self.custom_font):
                    self.custom_font = None
                self.font_maps = {}
                self.ink_heights = {}
                self.line_fonts = weakref.WeakKeyDictionary()
                self.layout_widget = None
                self.layout_probe = None
                self.size_percent = int(os.environ.get('FUSION_GAME_FONT_PERCENT','0') or 0)
                self.font_retry_at = {}
                self.glyph_maps = {}
                self.font_pending = None
                self.font_connection = 0
                self.font_peer_check = None
                self.load_startup_cache()

            def load_startup_cache(self):
                # The host publishes only this session's exact, language-filtered
                # translations before launch. No network or desktop wait occurs
                # in Ren'Py's init/render thread, and no entry enters save data.
                path = environment_path('FUSION_RENPY_STARTUP_FILE')
                if not startup_translation or not path:
                    return
                try:
                    with open(path, 'rb') as stream:
                        raw = stream.read(33554433)
                    if len(raw) > 33554432:
                        return
                    # Some shipped Ren'Py 7 runtimes omit the utf_8_sig codec.
                    # Plain UTF-8 is built in; consume only a leading byte BOM.
                    if raw.startswith(b'\xef\xbb\xbf'):
                        raw = raw[3:]
                    data = json.loads(raw.decode('utf-8'))
                    if not isinstance(data, dict) or data.get('secret') != os.environ.get('FUSION_RENPY_SECRET') or data.get('exactOnly') is not True:
                        return
                    entries = data.get('entries')
                    if not isinstance(entries, list) or len(entries) > 150000:
                        return
                    accepted = {}
                    for item in entries:
                        if not isinstance(item, dict):
                            continue
                        source, text = item.get('source'), item.get('text')
                        if self.valid(source) and self.valid_pair(source, text):
                            accepted[source] = text
                    roles = data.get('speakerRoles')
                    if isinstance(roles, dict) and len(roles) <= 5000:
                        self.speaker_roles = dict((s,t) for s,t in roles.items() if self.valid(s) and self.valid_pair(s,t))
                    self.startup_exact = accepted
                    for source in accepted:
                        self.forms.register(source)
                    self.startup_loaded = True
                except (IOError, OSError, ValueError, TypeError, LookupError):
                    # A missing/corrupt snapshot keeps the game's original text.
                    return

            def valid(self, text):
                if not isinstance(text, string_type) or not 0 < len(text) <= 6000 or '\x00' in text:
                    return False
                # Ren'Py also creates Text widgets for its exception screen.
                # Exclude the actual stack, not story text which mentions errors.
                if '{a=edit:' in text or ('File "' in text and '", line ' in text and
                        ('.rpy' in text or '.py"' in text or 'traceback:' in text or
                         'Traceback (most recent call last):' in text)):
                    return False
                return any(c.isalpha() for c in text)

            def text_codes(self, text):
                # Match the host's token scanner: nested indices and quoted
                # brackets are legal, while doubled delimiters are literals.
                codes, i = [], 0
                while i < len(text):
                    opening = text[i]
                    if opening == '%':
                        token = percent_token.match(text, i)
                        if token is not None:
                            codes.append(token.group())
                            i = token.end()
                            continue
                    if opening not in '[{':
                        i += 1
                        continue
                    end = i + 1
                    if end < len(text) and text[end] == opening:
                        end += 1
                    else:
                        closing = ']' if opening == '[' else '}'
                        quote, depth = None, 1
                        while end < len(text):
                            char = text[end]
                            if quote is not None:
                                if char == '\\':
                                    end += 2
                                    continue
                                if char == quote: quote = None
                            elif opening == '[' and char in ('\"', "'"):
                                quote = char
                            elif char == opening:
                                depth += 1
                            elif char == closing:
                                depth -= 1
                                if depth == 0: break
                            end += 1
                        if end >= len(text):
                            i += 1
                            continue
                        end += 1
                    codes.append(text[i:end])
                    i = end
                return codes

            def display_argument(self, code):
                # RenPy 6 scans double quotes even inside a triple-quoted regex.
                head = re.match(r"^\[([A-Za-z_]\w*)[ \t]*\([ \t]*(['\x22])((?:(?!\2)[^\[\]{}\\%\r\n])+)\2", code)
                if not head: return None
                i = head.end()
                while i < len(code) and code[i] in ' \t': i += 1
                if i >= len(code) or code[i] not in ',)': return None
                closes, quote = [')'], None
                while i < len(code):
                    c = code[i]
                    if c in '\n\r': return None
                    if quote:
                        if c == '\\': i += 1
                        elif c == quote: quote = None
                    elif c in ('"', "'"): quote = c
                    elif c in '([{':
                        if len(closes) >= 64: return None
                        closes.append({'(':')', '[':']', '{':'}'}[c])
                    elif c in ')]}':
                        if closes.pop() != c: return None
                        if not closes: return head if i == len(code)-2 and code[-1] == ']' else None
                    elif c == '#': return None
                    i += 1
                return None

            def valid_pair(self, source, text):
                if not isinstance(text, string_type) or not text.strip() or len(text) > 12000 or '\x00' in text or u'⟦RPG' in text:
                    return False
                a, b = self.text_codes(source), self.text_codes(text)
                # Only literal arguments of this game's proven display decorators can change.
                # The grammar keeps names, quotes and parentheses fixed and rejects escapes,
                # extra syntax, nested interpolation and text tags in translated arguments.
                known = getattr(self, 'text_decorators', set())
                def signature(code):
                    match = self.display_argument(code)
                    if match and match.group(1) in known:
                        return code[:match.start(3)] + u'\x01' + code[match.end(3):]
                    return code
                a, b = list(map(signature,a)), list(map(signature,b))
                if sorted(a) != sorted(b): return False
                def control(code):
                    return not ((code.startswith('[') and not code.startswith('[[')) or code.startswith('%('))
                return list(filter(control, a)) == list(filter(control, b))

            def contextual_say(self, original):
                # Resolve the authored line before Ren'Py expands a display function.
                # Only permit proven decorators with an unchanged call signature.
                # All other syntax stays on the existing post-render path.
                if not self.enabled or not self.valid(original) or '[' not in original:
                    return original
                fields = self.text_codes(original)
                if not fields or not any(self.display_argument(field) for field in fields):
                    return original
                if original in self.contextual_outputs:
                    return original
                if not self.decorators_ready:
                    script = renpy.game.script
                    nodes = getattr(script, 'all_stmts', None) or list(script.namemap.values())
                    for unused in self.collect_text_decorators(nodes):
                        pass
                with self.lock:
                    value = self.startup_exact.get(original) or self.cache.get(original)
                    if value is None:
                        if len(self.pending) < 512: self.pending[original] = True
                        return original
                    if not self.valid_pair(original, value):
                        return original
                    # Opaque fields and author markup have already passed valid_pair.
                    # Reject any new malformed interpolation outside those matched fields.
                    plain = value
                    for field in self.text_codes(value):
                        plain = plain.replace(field, '', 1)
                    if any(c in plain for c in '[]{}'):
                        return original
                    if len(self.contextual_outputs) >= 8192:
                        self.contextual_outputs.clear()
                    self.contextual_outputs.add(value)
                    return value

            def fragments(self, text):
                try:
                    return [v for k, v in renpy.text.text.textsupport.tokenize(text) if k == renpy.text.text.TEXT]
                except Exception:
                    return [text]

            def node_data_rows(self, node, filename):
                kind = node.__class__.__name__
                if kind not in ('Define', 'Default', 'Python', 'EarlyPython'): return []
                normalized = '/' + filename.lower().strip('/')
                if '/renpy/common/' in normalized or normalized.rsplit('/', 1)[-1].startswith(('zz_fusion_', 'zz-fusion-')): return []
                source = getattr(getattr(node, 'code', None), 'source', None)
                if not isinstance(source, string_type): return []
                if RenpyDataCandidates.key_binding(getattr(node, 'varname', None)): return []
                statement = kind in ('Python', 'EarlyPython')
                return RenpyDataCandidates.extract(source, 'exec' if statement else 'eval', getattr(self, 'catalog_flags', None))

            def catalog_language_selected(self, language):
                return (language == self.active_text_language or
                        self.locale_language(language) in getattr(self, 'catalog_source_locales', ()))

            def node_texts(self, node):
                if id(node) in self.nonoriginal_nodes:
                    return []
                if isinstance(node, renpy.ast.Say):
                    return [node.what]
                if isinstance(node, renpy.ast.Menu):
                    return [item[0] for item in node.items]
                if isinstance(node, renpy.ast.TranslateString):
                    # String translations have no child Say node. The selected
                    # language displays new; absent entries fall back to old.
                    language = getattr(node, 'language', None)
                    if language is not None:
                        return [node.new] if self.catalog_language_selected(language) else []
                    return [node.old]
                if isinstance(node, renpy.ast.UserStatement):
                    # show/call screen arguments are not Say nodes. Read the parsed
                    # literals without calling ArgumentInfo.evaluate or the statement.
                    parsed = getattr(node, 'parsed', None)
                    if parsed and parsed[0] in (('show', 'screen'), ('call', 'screen')) and isinstance(parsed[1], dict):
                        args = parsed[1].get('arguments')
                        texts = []
                        for key, expr in getattr(args, 'arguments', ()):
                            texts.extend(self.expression_texts(expr))
                            if not RenpyDataCandidates.key_arg(key):
                                texts.extend(text for _, text in RenpyDataCandidates.extract(expr, 'eval', getattr(self, 'catalog_flags', None)))
                        return texts
                return []

            def inline_literals(self, text):
                # Prefetch literal arguments in display interpolation, without
                # running its function or replacing variables in game state.
                # Runtime matching still decides which words are actually shown.
                for code in self.text_codes(text):
                    if not code.startswith('[') or code.startswith('[['): continue
                    try: tree = ast.parse(code[1:-1], mode='eval').body
                    except Exception: continue
                    for node in ast.walk(tree):
                        if not isinstance(node, ast.Call): continue
                        for arg in node.args:
                            try: value = ast.literal_eval(arg)
                            except Exception: continue
                            if self.valid(value) and len(value) > 1 and not re.search(r'[/\\\\#{}\[\]]', value):
                                yield value

            def active_inline_literals(self, text):
                # Only a statically proven text-preserving decorator grants bulk
                # provenance. Unknown functions' arguments still wait for display.
                for code in self.text_codes(text):
                    if not code.startswith('[') or code.startswith('[['): continue
                    try: tree = ast.parse(code[1:-1], mode='eval').body
                    except Exception: continue
                    if not isinstance(tree, ast.Call) or not isinstance(tree.func, ast.Name) or tree.func.id not in self.text_decorators or not tree.args: continue
                    try: value = ast.literal_eval(tree.args[0])
                    except Exception: continue
                    if self.valid(value) and len(value) > 1 and not re.search(r'[/\\\\#{}\[\]]', value): yield value

            def decorator_preserves_text(self, function, known):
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
                    if isinstance(value, string_type): return [value]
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
                        if isinstance(statement, ast.Expr) and isinstance(literal(statement.value), string_type): continue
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

            def collect_text_decorators(self, nodes):
                functions, overwritten = {}, set()
                for index, node in enumerate(nodes):
                    # Entire language packs can be skipped. The budget still
                    # applies to those nodes, including ones with no code.
                    if index % 128 == 0: yield None
                    try:
                        code = getattr(node, 'code', None)
                        source = getattr(code, 'source', None)
                        if not isinstance(source, string_type) or len(source) > 500000: continue
                        filename = getattr(node, 'filename', '').replace('\\', '/')
                        if '/renpy/common/' in '/' + filename or '/tl/' in '/' + filename or id(node) in self.nonoriginal_nodes: continue
                        if getattr(node, 'store', 'store') not in ('store', None): continue
                        tree = ast.parse(source, mode=getattr(code, 'mode', 'exec'))
                        for statement in getattr(tree, 'body', ()) if isinstance(tree, ast.Module) else ():
                            if isinstance(statement, ast.FunctionDef):
                                if statement.name in functions: overwritten.add(statement.name)
                                if len(functions) < 1024: functions[statement.name] = statement
                            elif isinstance(statement, ast.Assign):
                                for target in statement.targets:
                                    if isinstance(target, ast.Name): overwritten.add(target.id)
                        # Rebinding under if/try/for still changes the module's
                        # symbol. Skip nested function/class scopes entirely;
                        # their local assignments cannot authorize global calls.
                        top_functions = set(id(statement) for statement in getattr(tree, 'body', ()) if isinstance(statement, ast.FunctionDef)) if isinstance(tree, ast.Module) else set()
                        pending = [tree]
                        while pending:
                            item = pending.pop()
                            if isinstance(item, (ast.FunctionDef, ast.ClassDef)):
                                if id(item) not in top_functions: overwritten.add(item.name)
                                continue
                            if isinstance(item, ast.Lambda): continue
                            if isinstance(item, ast.Name) and isinstance(item.ctx, (ast.Store, ast.Del)): overwritten.add(item.id)
                            if isinstance(item, (ast.Import, ast.ImportFrom)):
                                for alias in item.names: overwritten.add(alias.asname or alias.name.split('.')[0])
                            pending.extend(ast.iter_child_nodes(item))
                        if type(node).__name__ in ('Define', 'Default'): overwritten.add(getattr(node, 'varname', ''))
                    except Exception: pass
                    yield None
                known = set()
                self.character_constructor_trusted = 'Character' not in overwritten and 'Character' not in functions
                # Rebinding Python builtins invalidates the narrow proof.
                if not overwritten.union(functions).intersection(('str','isinstance','int','float','bool')):
                    for unused in range(8):
                        additions = set()
                        for name, function in functions.items():
                            if name not in overwritten and name not in known and self.decorator_preserves_text(function, known): additions.add(name)
                            yield None
                        if not additions: break
                        known.update(additions)
                        yield None
                self.text_decorators = known
                self.decorators_ready = True
                if known:
                    self.load_startup_cache()

            def walk_story(self, roots, limit):
                # Inspect graph links only: never evaluate conditions, calls or Python.
                todo = list(reversed(roots))
                seen = set()
                while todo and len(seen) < limit:
                    node = todo.pop()
                    if node is None or id(node) in seen:
                        continue
                    seen.add(id(node))
                    try:
                        if id(node) in self.nonoriginal_nodes:
                            # A covered original or an inactive translation must
                            # not lead the walk back into its excluded body.
                            todo.append(getattr(node, 'after', None))
                            continue
                        yield node
                        todo.append(getattr(node, 'next', None))
                        for item in reversed(getattr(node, 'entries', ()) or ()):
                            if isinstance(item, (tuple, list)) and len(item) > 1 and isinstance(item[1], (list, tuple)):
                                todo.extend(reversed(item[1]))
                        if isinstance(node, renpy.ast.Menu):
                            for item in reversed(node.items or ()):
                                if len(item) > 2 and item[2]: todo.extend(reversed(item[2]))
                        block = getattr(node, 'block', None)
                        if isinstance(block, (list, tuple)): todo.extend(reversed(block))
                        if isinstance(node, (renpy.ast.Jump, renpy.ast.Call)) and not getattr(node, 'expression', True):
                            target = getattr(node, 'target', getattr(node, 'label', None))
                            todo.append(renpy.game.script.namemap.get(target))
                    except Exception as error:
                        self.catalog_issue('story-links', node, error)

            def route_texts(self, root):
                # Live priority is bounded to a single known path. Keep walk_story
                # exhaustive only for the separate, explicit full script catalogue.
                seen, texts, size = set(), [], 0
                node = root
                while node is not None and id(node) not in seen and len(seen) < 192:
                    seen.add(id(node))
                    try:
                        if id(node) in self.nonoriginal_nodes:
                            node = getattr(node, 'after', None)
                            continue
                        kind = node.__class__.__name__
                        if kind in ('If', 'While', 'Return', 'Python', 'EarlyPython', 'CallScreen'):
                            break
                        if kind in ('Call','Jump'):
                            if getattr(node, 'expression', True): break
                            target = getattr(node, 'target', getattr(node, 'label', None))
                            if not isinstance(target, string_type): break
                            node = renpy.game.script.namemap.get(target)
                            continue
                        if kind == 'Menu':
                            candidates = [item[0] for item in (node.items or ())[:64]
                                          if isinstance(item,(list,tuple)) and len(item)>1 and
                                          (item[1] is None or item[1] is True or
                                           isinstance(item[1],string_type) and item[1].strip() == 'True')]
                        else:
                            candidates = self.catalog_node_texts(node)
                        for text in candidates:
                            if self.valid(text) and text not in texts:
                                if len(texts)>=16 or size+len(text)>4800: return texts
                                texts.append(text)
                                size += len(text)
                        if kind in ('Menu','UserStatement'): break
                        block = getattr(node, 'block', None)
                        if kind in ('Label','Translate','TranslateSay') and isinstance(block,(list,tuple)) and block:
                            node = block[0]
                        else:
                            node = getattr(node, 'next', None)
                    except Exception as error:
                        self.catalog_issue('story-route', node, error)
                        break
                return texts

            def locale_language(self, key):
                if not isinstance(key, string_type): return ''
                value = key.strip().lower().replace('-', '_')
                aliases = {'english':'en','eng':'en','japanese':'ja','jp':'ja','jpn':'ja','chinese':'zh','simplifiedchinese':'zh','simplified_chinese':'zh','schinese':'zh','korean':'ko','kr':'ko','kor':'ko','french':'fr','german':'de','spanish':'es','portuguese':'pt','russian':'ru'}
                value = aliases.get(value, value)
                if not re.match(r'^[a-z]{2}(?:_(?:latn|cyrl|arab|hans|hant|jpan|kore|deva|hebr|thai|grek))?(?:_(?:[a-z]{2}|[0-9]{3}))?$', value): return ''
                value = value.split('_')[0]
                return value if value in ('en','ja','zh','ko','fr','de','es','pt','ru','it','pl','tr','uk','vi','th','id','ar','he','el','hi','nl','sv','fi','da','no','cs','hu') else ''

            def locale_values(self, tree):
                if not isinstance(tree, ast.Dict): return None
                entries = []
                for key, value in zip(tree.keys, tree.values):
                    try: name = ast.literal_eval(key)
                    except Exception: return None
                    language = self.locale_language(name)
                    if language: entries.append((language, value))
                    elif name not in ('key', 'context', 'comment'): return None
                languages = set(language for language, value in entries)
                if len(languages) < 2 or not languages.difference(('id','no')): return None
                mode = self.source_language
                selected = self.locale_language(self.active_text_language) or ('und-declared' if self.active_text_language is not None else self.locale_language(mode))
                if not selected:
                    selected = 'en' if 'en' in languages else ('ja' if 'ja' in languages else sorted(languages)[0])
                kept = []
                for language, value in entries:
                    if selected == '*' or language == selected: kept.append(value)
                    else:
                        for text in self.literal_values(value, False):
                            if self.valid(text): self.language_excluded.add(text)
                return kept

            def translation_source(self, tree):
                if not isinstance(tree, ast.Call): return None
                func = tree.func
                marker = isinstance(func, ast.Name) and func.id in ('_', '__', '___')
                native = isinstance(func, ast.Attribute) and isinstance(func.value, ast.Name) and func.value.id == 'renpy' and func.attr == 'translate_string'
                if not marker and not native: return None
                # Read the original literal only. In particular, ___ interpolation
                # and translate_string language selection are never executed.
                if tree.args: return tree.args[0]
                for keyword in tree.keywords:
                    if keyword.arg == 's': return keyword.value
                return None

            def selected_string(self, source):
                # Match StringTranslator's lookup without calling translate(),
                # which can record unknown strings in the game's language data.
                if not isinstance(source, string_type): return source
                translator = getattr(renpy.game.script, 'translator', None)
                languages = getattr(translator, 'strings', None)
                selected = languages.get(self.active_text_language) if isinstance(languages, dict) else None
                translations = getattr(selected, 'translations', None)
                if not isinstance(translations, dict): return source
                result = translations.get(source)
                if result is None: result = translations.get(re.sub(r'\{\#.*?\}', '', source))
                return result if isinstance(result, string_type) else source

            def literal_values(self, tree, select_language=True):
                # Only evaluate Python literals. Conditions, variables and function
                # calls are never executed while discovering unvisited text.
                try:
                    value = ast.literal_eval(tree)
                    if isinstance(value, string_type):
                        yield value
                        return
                except Exception:
                    pass
                translated = self.translation_source(tree)
                if translated is not None:
                    for text in self.literal_values(translated, select_language): yield text
                elif isinstance(tree, ast.IfExp):
                    for branch in (tree.body, tree.orelse):
                        for text in self.literal_values(branch, select_language): yield text
                elif isinstance(tree, ast.BinOp) and isinstance(tree.op, ast.Add):
                    left, right = list(self.literal_values(tree.left, select_language)), list(self.literal_values(tree.right, select_language))
                    if len(left) == len(right) == 1: yield left[0] + right[0]
                elif isinstance(tree, (ast.List, ast.Tuple, ast.Dict)):
                    localized = self.locale_values(tree) if select_language else None
                    children = localized if localized is not None else (tree.values if isinstance(tree, ast.Dict) else tree.elts)
                    for child in children:
                        for text in self.literal_values(child, select_language): yield text

            def expression_texts(self, expression):
                try: tree = ast.parse(expression, mode='eval').body
                except Exception: return
                for text in self.literal_values(tree): yield text

            def python_texts(self, code):
                source = getattr(code, 'source', None)
                if not isinstance(source, string_type): return
                try: tree = ast.parse(source, mode=getattr(code, 'mode', 'exec'))
                except Exception: return
                todo = [tree]
                while todo:
                    node = todo.pop()
                    # Do not revisit display calls inside a discarded language
                    # branch after an outer assignment has already been filtered.
                    localized = self.locale_values(node)
                    todo.extend(localized if localized is not None else ast.iter_child_nodes(node))
                    expressions = []
                    if isinstance(node, (ast.Assign, ast.Expression)):
                        expressions = [node.value if isinstance(node, ast.Assign) else node.body]
                    elif isinstance(node, ast.Call):
                        func = node.func
                        name = func.id if isinstance(func, ast.Name) else (func.attr if isinstance(func, ast.Attribute) and isinstance(func.value, ast.Name) and func.value.id == 'renpy' else '')
                        translated = self.translation_source(node)
                        if translated is not None: expressions = [translated]
                        elif name in ('notify', 'Text', 'text', 'textbutton', 'label'):
                            expressions = node.args[:1]
                        elif name == 'say': expressions = node.args[1:2]
                        if not expressions and name in ('notify', 'say'):
                            key = 'message' if name == 'notify' else 'what'
                            expressions = [keyword.value for keyword in node.keywords if keyword.arg == key]
                    for expression in expressions:
                        for text in self.literal_values(expression):
                            # Data assignments often contain asset paths/internal IDs.
                            # Display calls are explicit; other data must look like prose.
                            if isinstance(node, ast.Call) or ((any(c.isspace() for c in text) or any(c in text for c in u'。！？')) and not re.search(r'[/\\\\]|https?:', text)):
                                yield text

            def screen_texts(self, root, marked=False):
                todo, seen = [root], set()
                while todo and len(seen) < 50000:
                    node = todo.pop()
                    if node is None or id(node) in seen: continue
                    seen.add(id(node))
                    displayable = getattr(node, 'displayable', None)
                    text_types = (renpy.text.text.Text, getattr(renpy.ui, '_textbutton', None), getattr(renpy.ui, '_label', None))
                    if displayable is not None and displayable in text_types:
                        for expression in getattr(node, 'positional', ())[:1]:
                            for text in self.expression_texts(expression):
                                text = self.selected_string(text)
                                yield (text, True) if marked else text
                    if displayable is renpy.display.behavior.Input:
                        for key, expression in getattr(node, 'keyword', ()):
                            if key != 'default': continue
                            try:
                                call = ast.parse(expression, mode='eval').body
                                if (isinstance(call, ast.Call) and isinstance(call.func, ast.Name)
                                    and call.func.id in ('_', '__') and len(call.args) == 1 and not call.keywords):
                                    original = ast.literal_eval(call.args[0])
                                    if isinstance(original, string_type):
                                        self.marked_input_defaults[node.location] = original
                            except (ValueError, TypeError, SyntaxError, AttributeError): pass
                    extra = []
                    args = getattr(node, 'args', None) or getattr(node, 'arguments', None)
                    for key, expression in getattr(args, 'arguments', ()):
                        if not RenpyDataCandidates.key_arg(key):
                            extra.append(expression)
                        for text in self.expression_texts(expression): yield (text, False) if marked else text
                    if node.__class__.__name__ == 'SLIf':
                        for test, block in getattr(node, 'entries', ()):
                            RenpyDataCandidates.condition_inputs(test, getattr(self, 'catalog_flags', None))
                    if node.__class__.__name__ == 'SLFor': extra.append(getattr(node, 'expression', None))
                    if displayable is not None and displayable in text_types: extra.extend(getattr(node, 'positional', ())[:1])
                    extra.extend(expr for key, expr in getattr(node, 'keyword', ()) if key in ('action','hovered','unhovered','tooltip','alt'))
                    for expr in extra:
                        for offset, text in RenpyDataCandidates.extract(expr, 'eval', getattr(self, 'catalog_flags', None)):
                            yield (text, True) if marked else text
                    for text in self.python_texts(getattr(node, 'code', None)): yield (text, False) if marked else text
                    todo.extend(getattr(node, 'children', ()) or ())
                    for entry in getattr(node, 'entries', ()):
                        if isinstance(entry, (tuple, list)) and len(entry) > 1: todo.append(entry[1])
                if todo: self.catalog_issue('screen-limit', root, RuntimeError('screen traversal limit'))

            def common_ui_texts(self, code):
                # Common contains much more than UI. Read only explicit _()/Text
                # markers in its module-level statements, never a function body,
                # arbitrary assignments or a language table's unused values.
                source = getattr(code, 'source', None)
                if not isinstance(source, string_type): return
                try: tree = ast.parse(source, mode=getattr(code, 'mode', 'exec'))
                except Exception: return
                todo = [tree]
                while todo:
                    node = todo.pop()
                    if isinstance(node, (ast.FunctionDef, ast.ClassDef, ast.Lambda)): continue
                    localized = self.locale_values(node)
                    if localized is not None:
                        todo.extend(localized)
                        continue
                    marker = self.translation_source(node)
                    if marker is not None:
                        for text in self.literal_values(node): yield self.selected_string(text)
                        continue
                    if isinstance(node, ast.Call):
                        func = node.func
                        name = func.id if isinstance(func, ast.Name) else ''
                        if name in ('Text', 'text', 'textbutton', 'label', 'notify'):
                            for expression in node.args[:1]:
                                for text in self.literal_values(expression): yield self.selected_string(text)
                            continue
                    todo.extend(ast.iter_child_nodes(node))

            def display_names(self, node):
                # Character declarations are explicit names. Variables, custom
                # constructors and player-entered/interpolated names are not.
                code = getattr(node, 'code', None)
                if not self.character_constructor_trusted or getattr(node, 'store', 'store') not in ('store', None): return
                source = getattr(code, 'source', None)
                if not isinstance(source, string_type): return
                try: tree = ast.parse(source, mode=getattr(code, 'mode', 'exec'))
                except Exception: return
                declarations = []
                if isinstance(tree, ast.Expression) and type(node).__name__ == 'Define':
                    declarations.append((getattr(node, 'varname', ''), tree.body))
                elif isinstance(tree, ast.Module):
                    for statement in tree.body:
                        if isinstance(statement, ast.Assign) and len(statement.targets) == 1 and isinstance(statement.targets[0], ast.Name):
                            declarations.append((statement.targets[0].id, statement.value))
                for binding, expression in declarations:
                    if not isinstance(binding, string_type) or not re.match(r'^[A-Za-z_]\w{0,117}$', binding): continue
                    if not isinstance(expression, ast.Call) or not isinstance(expression.func, ast.Name) or expression.func.id != 'Character': continue
                    if any(keyword.arg == 'dynamic' and not (isinstance(keyword.value, ast.Name) and keyword.value.id == 'False' or getattr(keyword.value, 'value', None) is False) for keyword in expression.keywords): continue
                    value = expression.args[0] if expression.args else next((keyword.value for keyword in expression.keywords if keyword.arg == 'name'), None)
                    if value is None: continue
                    names = list(self.literal_values(value))
                    if len(names) != 1: continue
                    name = self.selected_string(names[0])
                    if not self.valid(name) or not 2 <= len(name) <= 80 or any(c in name for c in '[]\r\n\x00'): continue
                    filename = getattr(node, 'filename', '').replace('\\', '/')
                    if '/game/' in filename: filename = filename.split('/game/', 1)[1]
                    elif filename.startswith('game/'): filename = filename[5:]
                    if len(filename) > 512 or filename.startswith('/') or ':' in filename or any(part in ('','..','.') for part in filename.split('/')): filename = ''
                    yield {'source': name, 'kind': 'display-name', 'path': filename,
                        'key': 'character:' + binding, 'context': 'character-display-name'}

            def collect_catalog(self):
                self.reset_desktop_lookup()
                self.forms = RenpyDisplayForms()
                for source in self.cache: self.forms.register(source)
                for source in self.startup_exact: self.forms.register(source)
                self.catalog_script_stamp = self.script_catalog_stamp()
                self.catalog_blocks = []
                self.catalog_block_at = 0
                self.catalog_block_check_at = 0
                self.catalog_check_at = time.time() + 0.5
                self.catalog = []
                self.catalog_set = set()
                self.catalog_active_sources = set()
                self.catalog_name_origins = {}
                self.catalog_data_origins = {}
                self.catalog_flags = set()
                self.text_decorators = set()
                self.decorators_ready = False
                self.character_constructor_trusted = False
                self.catalog_skipped = 0
                self.language_excluded = set()
                self.nonoriginal_nodes = set()
                self.catalog_marked = False
                self.catalog_finished = False
                self.catalog_work = 0
                self.catalog_errors = []
                self.catalog_error_keys = set()
                self.catalog_error_count = 0
                self.choice_contexts = {}
                self.dialogue_contexts = {}
                self.dialogue_roles = {}
                self.dialogue_speakers = set()
                self.character_bindings = {}
                self.character_names = {}
                self.character_binding_generation = getattr(self, 'character_binding_generation', 0) + 1
                self.dialogue_roles_ready = False
                self.catalog_iter = self.catalog_steps() if self.catalog_requested else None

            def script_catalog_stamp(self):
                # O(1) on the engine thread. No polling walk of the full AST.
                # load_module/new chapters may replace or grow these collections.
                script = renpy.game.script
                statements = getattr(script, 'all_stmts', None)
                names = getattr(script, 'namemap', None)
                translator = getattr(script, 'translator', None)
                languages = getattr(translator, 'language_translates', None)
                defaults = getattr(translator, 'default_translates', None)
                return (id(script), id(statements), len(statements or ()),
                    id(names), len(names or ()), id(languages), len(languages or ()),
                    id(defaults), len(defaults or ()))

            def refresh_loaded_catalog(self):
                if not self.catalog_requested or not (self.enabled or self.preparing): return
                now = time.time()
                # A module can replace a scene inside all_stmts in place.
                # Compare a bounded group of identities, never the full AST in
                # periodic(), and never access user-defined equality methods.
                check_structure = now >= getattr(self, 'catalog_check_at', 0)
                blocks = getattr(self, 'catalog_blocks', None)
                sample = blocks and self.catalog_marked and now >= self.catalog_block_check_at
                if not (check_structure or sample): return
                with self.lock:
                    changed = False
                    if check_structure:
                        self.catalog_check_at = now + 0.5
                        changed = self.script_catalog_stamp() != getattr(self, 'catalog_script_stamp', None)
                    if not changed and sample and blocks is self.catalog_blocks:
                        self.catalog_block_check_at = now + 0.05
                        nodes = getattr(renpy.game.script, 'all_stmts', None)
                        if type(nodes) in (tuple, list):
                            for unused in range(min(4, len(blocks))):
                                index = self.catalog_block_at
                                start = index * 128
                                self.catalog_block_at = (index + 1) % len(blocks)
                                if blocks[index] != hash(tuple(id(item) for item in nodes[start:start+128])):
                                    changed = True
                                    break
                    if not changed: return
                    self.collect_catalog()
                    # Existing transport epoch invalidates old page offsets and
                    # pending source bindings; translation cache itself survives.
                    self.epoch += 1
                    self.ahead = []
                    self.last_current = None

            def catalog_issue(self, stage, node, error):
                # A malformed/custom node must not silently end the directory.
                # Keep diagnostics bounded and omit dialogue and Python contents.
                key = (stage, id(node), type(error).__name__)
                if key in self.catalog_error_keys: return
                self.catalog_error_keys.add(key)
                self.catalog_error_count += 1
                if len(self.catalog_errors) >= 32: return
                try: filename = getattr(node, 'filename', '')
                except Exception: filename = ''
                if not isinstance(filename, string_type) or invalid_scalar.search(filename): filename = ''
                self.catalog_errors.append({'stage': stage, 'nodeType': type(node).__name__,
                    'file': filename.replace('\\', '/')[-240:], 'error': type(error).__name__})

            def catalog_node_texts(self, node):
                try: return self.node_texts(node)
                except Exception as error:
                    self.catalog_issue('node-text', node, error)
                    return []

            def collect_dialogue_speakers(self, nodes):
                declarations, writes, names = {}, {}, {}
                def write(name):
                    if isinstance(name,string_type): writes[name] = writes.get(name,0) + 1
                def store_owner(value):
                    return getattr(value,'id','') == 'store' or getattr(value,'attr','') == 'store'
                missing=object()
                def literal(node):
                    try: return ast.literal_eval(node)
                    except (ValueError, TypeError, SyntaxError): return missing
                def inspect_tree(tree, discover):
                    pending=[(tree,None)]
                    while pending:
                        item,global_names=pending.pop()
                        if isinstance(item,(ast.FunctionDef,ast.ClassDef)) or type(item).__name__ == 'AsyncFunctionDef':
                            if global_names is None or item.name in global_names: write(item.name)
                            declared=set(name for stmt in ast.walk(item) if isinstance(stmt,ast.Global) for name in stmt.names)
                            pending.extend((child,declared) for child in item.body)
                            continue
                        pending.extend((child,global_names) for child in ast.iter_child_nodes(item))
                        if isinstance(item,ast.Name) and isinstance(item.ctx,(ast.Store,ast.Del)) and (global_names is None or item.id in global_names): write(item.id)
                        elif isinstance(item,(ast.Import,ast.ImportFrom)):
                            for alias in item.names:
                                name=alias.asname or alias.name.split('.')[0]
                                if global_names is None or name in global_names: write(name)
                        elif isinstance(item,ast.Attribute) and isinstance(item.ctx,(ast.Store,ast.Del)) and store_owner(item.value): write(item.attr)
                        elif isinstance(item,ast.Subscript) and isinstance(item.ctx,(ast.Store,ast.Del)):
                            owner=item.value
                            call=getattr(owner.func,'id','') if isinstance(owner,ast.Call) else ''
                            if (call=='globals' or call in ('locals','vars') and not owner.args and global_names is None or
                                    call=='vars' and owner.args and store_owner(owner.args[0]) or
                                    getattr(owner,'attr','')=='__dict__' and store_owner(owner.value)):
                                key=item.slice.value if type(item.slice).__name__=='Index' else item.slice
                                write(literal(key))
                        elif isinstance(item,ast.Call):
                            name=getattr(item.func,'id','')
                            if name in ('setattr','delattr') and len(item.args)>=2 and store_owner(item.args[0]):
                                write(literal(item.args[1]))
                            if name in ('exec','eval') and discover and item.args:
                                script=literal(item.args[0])
                                if isinstance(script,string_type):
                                    try: inspect_tree(ast.parse(script),False)
                                    except (SyntaxError,ValueError,TypeError): pass

                for index, node in enumerate(nodes):
                    if index % 128 == 0: yield None
                    try:
                        filename=getattr(node,'filename','').replace(chr(92),'/')
                    except Exception as error:
                        self.catalog_issue('character-source', node, error)
                        continue
                    if '/renpy/common/' in '/'+filename or '/tl/' in '/'+filename or id(node) in self.nonoriginal_nodes: continue
                    if filename.rsplit('/',1)[-1] in ('zz_fusion_translation.rpy','zz_fusion_translation.rpyc'): continue
                    if getattr(node,'store','store') not in ('store',None): continue
                    code=getattr(node,'code',None)
                    source=getattr(code,'source',None)
                    if type(node).__name__ in ('Define','Default'): write(getattr(node,'varname',None))
                    if isinstance(source,string_type):
                        try:
                            mode=getattr(code,'mode','exec')
                            tree=ast.parse(source,mode='exec' if mode=='hide' else mode)
                            inspect_tree(tree,True)
                            if type(node).__name__=='Define' and isinstance(tree,ast.Expression):
                                assignments=[(node.varname,tree.body)]
                            else:
                                assignments=[(stmt.targets[0].id,stmt.value) for stmt in getattr(tree,'body',[])
                                    if isinstance(stmt,ast.Assign) and len(stmt.targets)==1 and isinstance(stmt.targets[0],ast.Name)] if isinstance(tree,ast.Module) else []
                            for key,call in assignments:
                                if not isinstance(call,ast.Call) or len(call.args)>1: continue
                                constructor=getattr(call.func,'id','')
                                if constructor not in ('Character','DynamicCharacter') or not re.match(r'^[A-Za-z_]\w{0,117}$',key): continue
                                if any(kw.arg not in ('name','dynamic','color','who_color','what_color','who_style','what_style','window_style','image','voice_tag','who_prefix','who_suffix','what_prefix','what_suffix') or
                                       (kw.arg!='name' and not isinstance(literal(kw.value),(string_type,bool,int,float,type(None)))) for kw in call.keywords): continue
                                value=call.args[0] if call.args else next((kw.value for kw in call.keywords if kw.arg=='name'),None)
                                if value is None: continue
                                dynamic=constructor=='DynamicCharacter' or any(kw.arg=='dynamic' and literal(kw.value) is True for kw in call.keywords)
                                options=list(self.literal_values(value))
                                if len(options)!=1 and not dynamic: continue
                                label=key if dynamic else self.selected_string(options[0])
                                if not isinstance(label,string_type): continue
                                if any(c in label for c in '[]{}'): label=key
                                elif not dynamic and (not self.valid(label) or not 2<=len(label)<=80): continue
                                declarations.setdefault(key,[]).append(constructor)
                                names[key]=label
                        except (SyntaxError,TypeError,ValueError): pass
                    yield None
                self.dialogue_speakers=set(key for key,kinds in declarations.items() if len(kinds)==1 and writes.get(key)==1
                    and kinds[0] not in writes and self.character_constructor_trusted)
                store_values=vars(renpy.store)
                objects=dict((key,store_values[key]) for key in self.dialogue_speakers if key in store_values and store_values[key] is not None)
                owners={}
                for obj in objects.values(): owners[id(obj)]=owners.get(id(obj),0)+1
                self.speaker_objects=dict((key,obj) for key,obj in objects.items() if owners[id(obj)]==1)
                self.character_names.update(names)

            def current_speaker(self, who):
                objects=getattr(self,'speaker_objects',{})
                return who in objects and vars(renpy.store).get(who) is objects[who]

            def dialogue_speaker(self, node):
                who=getattr(node,'who',None)
                if who is None: return 'narrator'
                if isinstance(who,string_type) and self.current_speaker(who): return who
                return None

            def build_dialogue_contexts(self, nodes):
                # Fixed AST neighbours, not traversal order or predicted branches.
                # Repeated strings and multiple incoming edges remain context-free.
                parents, counts = {}, {}
                for node in nodes:
                    try:
                        for text in self.catalog_node_texts(node):
                            if isinstance(text, string_type): counts[text] = counts.get(text, 0) + 1
                        successor = getattr(node, 'next', None)
                        if successor is not None:
                            key = id(successor)
                            parents[key] = node if key not in parents else None
                    except Exception as error:
                        self.catalog_issue('context-links', node, error)
                    yield None
                contexts, roles, characters, choice_contexts = {}, {}, {}, {}
                transparent = ('Show', 'Hide', 'With', 'Voice', 'Pass', 'Window', 'Translate', 'EndTranslate')
                for index, node in enumerate(nodes):
                    if index % 128 == 0: yield None
                    try:
                        if isinstance(node, getattr(renpy.ast, 'Menu', ())):
                            captions = tuple(item[0] for item in getattr(node, 'items', ()) if len(item) >= 3 and item[2] is not None)
                            if 2 <= len(captions) <= 64 and all(isinstance(t, string_type) for t in captions):
                                previous, current = [], node
                                for _ in range(3):
                                    current = parents.get(id(current))
                                    if not isinstance(current, renpy.ast.Say) or current.filename != node.filename: break
                                    text = getattr(current, 'what', None)
                                    if not isinstance(text, string_type) or not 0 < len(text) <= 600 or invalid_scalar.search(text): break
                                    previous.append(text)
                                choice_contexts[captions] = list(reversed(previous)) if captions not in choice_contexts else []
                        if not isinstance(node, renpy.ast.Say): continue
                        source = getattr(node, 'what', None)
                        if not isinstance(source, string_type) or not self.valid(source) or counts.get(source) != 1: continue
                        previous, previous_speakers, current, seen = [], [], node, set()
                        for step in range(32):
                            current = parents.get(id(current))
                            if current is None or id(current) in seen: break
                            seen.add(id(current))
                            if getattr(current, 'filename', '') != getattr(node, 'filename', ''): break
                            if isinstance(current, renpy.ast.Say):
                                text = getattr(current, 'what', None)
                                if not isinstance(text, string_type) or not self.valid(text) or len(text) > 600 or invalid_scalar.search(text): break
                                previous.append(text)
                                previous_speakers.append(self.dialogue_speaker(current))
                                if len(previous) == 3: break
                            elif type(current).__name__ not in transparent: break
                        speaker = self.dialogue_speaker(node)
                        if speaker and speaker != 'narrator' and getattr(self, 'character_bindings_requested', False):
                            # The original occurrence must be unique, even when
                            # there is no preceding gender evidence. A manual
                            # profile may then apply without guessing a speaker.
                            evidence = [text for text, who in zip(reversed(previous), reversed(previous_speakers)) if who == speaker]
                            scoped = (speaker + '\\0' + source).encode('utf8')
                            characters[source] = {'source': source, 'unique': True, 'characterId': 'renpy:' + speaker,
                                'displayName': self.character_names.get(speaker, speaker),
                                'scope': hashlib.sha256(scoped).hexdigest().upper(), 'evidence': evidence}
                        if previous and sum(len(text) for text in previous) <= 1200:
                            contexts[source] = list(reversed(previous))
                            speaker = self.dialogue_speaker(node)
                            # At least one earlier line must belong to this exact
                            # static binding. Unknown speakers are not merged.
                            if speaker and speaker != 'narrator' and speaker in previous_speakers:
                                bindings = {speaker: 'r0'}
                                def opaque(value):
                                    if value is None: return 'unknown'
                                    if value == 'narrator': return value
                                    if value not in bindings: bindings[value] = 'r' + str(len(bindings))
                                    return bindings[value]
                                roles[source] = {'contract': 'renpy-ast-speaker-v1', 'speaker': 'r0',
                                    'previousSpeakers': [opaque(value) for value in reversed(previous_speakers)]}
                    except Exception as error:
                        self.catalog_issue('context-neighbours', node, error)
                    yield None
                self.choice_contexts = choice_contexts
                self.dialogue_contexts = contexts
                self.dialogue_roles = roles
                self.character_bindings = characters

            def context_fields(self, texts):
                rows, size, seen = [], 0, set()
                for source in texts:
                    if source in seen: continue
                    seen.add(source)
                    previous = self.dialogue_contexts.get(source)
                    if not previous: continue
                    row = {'source': source, 'unique': True, 'previous': previous}
                    attribution = getattr(self, 'dialogue_roles', {}).get(source)
                    if attribution and getattr(self, 'dialogue_roles_requested', False): row['speakerAttribution'] = attribution
                    try:
                        if not isinstance(previous,(list,tuple)) or any(not isinstance(t,string_type) or invalid_scalar.search(t) for t in previous):
                            raise ValueError('invalid context')
                        cost = len(json.dumps(row, ensure_ascii=True))
                    except Exception as error:
                        self.catalog_issue('context-encode', source, error)
                        continue
                    if size + cost > 12000: continue
                    rows.append(row); size += cost
                    if len(rows) == 8: break
                result = {'dialogueContextContract': 'renpy-static-unique-1', 'dialogueContexts': rows}
                if getattr(self, 'dialogue_roles_requested', False):
                    result.update({'speakerAttributionContract': 'renpy-ast-speaker-v1',
                        'speakerAttributionReady': self.dialogue_roles_ready})
                if getattr(self, 'character_bindings_requested', False):
                    character_rows, character_size, character_seen = [], 0, set()
                    for source in texts:
                        if source in character_seen: continue
                        character_seen.add(source)
                        row = getattr(self, 'character_bindings', {}).get(source)
                        if row is None: continue
                        try:
                            if not self.current_speaker(row['characterId'][6:]): continue
                            if invalid_scalar.search(row.get('displayName','')) or any(invalid_scalar.search(t) for t in row.get('evidence',())):
                                raise ValueError('invalid binding')
                            cost = len(json.dumps(row, ensure_ascii=True))
                        except Exception as error:
                            # A broken character record in a later chapter must
                            # not strand the page containing its dialogue.
                            self.catalog_issue('character-binding', source, error)
                            continue
                        if character_size + cost > 24000: continue
                        character_rows.append(row); character_size += cost
                        if len(character_rows) == 64: break
                    result.update({'characterBindingContract': 'fusion-character-bindings-1',
                        'characterBindingEpoch': str(getattr(self, 'character_binding_generation', 0)),
                        'characterBindingsReady': self.dialogue_roles_ready, 'characterBindings': character_rows})
                return result

            def catalog_steps(self):
                def add(text, active_source=False):
                    if not isinstance(text, string_type): return
                    if len(text) > 6000:
                        self.catalog_skipped += 1
                    elif invalid_scalar.search(text):
                        # A lone surrogate would make GetString fail on the
                        # receiving side. Never change the key to a replacement
                        # character or report a clean scan for this chapter.
                        self.catalog_issue('invalid-unicode', text, ValueError('invalid unicode'))
                    elif self.valid(re.sub(r'\[[^\]]*\]|\{[^}]*\}', '', text)):
                        if active_source: self.catalog_active_sources.add(text)
                        if text not in self.catalog_set:
                            self.resolved.pop(text, None)
                            self.catalog_set.add(text)
                            self.forms.register(text)
                            self.catalog.append(text)
                script = renpy.game.script
                nodes = getattr(script, 'all_stmts', None) or list(script.namemap.values())
                translated_types = tuple(t for t in (getattr(renpy.ast, name, None) for name in ('Translate','TranslateSay','TranslateBlock','TranslateEarlyBlock','TranslatePython','TranslateString')) if t is not None)
                # all_stmts also contains translated children, even when their
                # filename is an ordinary script. Mark structural descendants
                # without following next/call/jump links into original statements.
                todo, active_nodes, marked = [], set(), set()
                selected_roots = set()
                active_language = self.active_text_language
                # Ren'Py selects a translation for each identifier, then falls
                # back to that identifier's default block when the pack lacks it.
                # A saved language preference alone does not prove translated
                # text exists (partial packs and removed packs are both valid).
                translator = getattr(script, 'translator', None)
                language_translates = getattr(translator, 'language_translates', None)
                default_translates = getattr(translator, 'default_translates', None)
                if not isinstance(language_translates, dict):
                    language_translates = {}
                    for node in nodes:
                        try:
                            identifier = getattr(node, 'identifier', None)
                            language = getattr(node, 'language', None)
                            if identifier is not None and language is not None:
                                language_translates[(identifier, language)] = node
                        except Exception as error: self.catalog_issue('language-index', node, error)
                        yield None
                if not isinstance(default_translates, dict):
                    default_translates = {}
                    for node in nodes:
                        try:
                            identifier = getattr(node, 'identifier', None)
                            if identifier is not None and getattr(node, 'language', None) is None:
                                default_translates[identifier] = node
                        except Exception as error: self.catalog_issue('default-index', node, error)
                        yield None
                if active_language is not None:
                    for identifier, original in getattr(default_translates, 'iteritems', default_translates.items)():
                        try:
                            key = identifier.replace('.', '_') if isinstance(identifier, string_type) else identifier
                            selected = language_translates.get((key, active_language))
                            if selected is None:
                                alternate = getattr(original, 'alternate', None)
                                if alternate: selected = language_translates.get((key, alternate))
                            if selected is not None and selected is not original:
                                selected_roots.add(id(selected))
                                todo.append((original, False))
                                todo.append((selected, True))
                        except Exception as error: self.catalog_issue('translation-selection', original, error)
                        yield None
                # The translator owns these roots even when a loader exposes only
                # the flattened children in all_stmts or a DLC has no default block.
                for pair, node in getattr(language_translates, 'iteritems', language_translates.items)():
                    if isinstance(pair, tuple) and len(pair) == 2:
                        todo.append((node, self.catalog_language_selected(pair[1])))
                    yield None
                for node in nodes:
                    try:
                        if isinstance(node, translated_types) and getattr(node, 'language', None) is not None:
                            todo.append((node, id(node) in selected_roots or self.catalog_language_selected(getattr(node, 'language', None))))
                    except Exception as error: self.catalog_issue('translation-roots', node, error)
                    yield None
                visits = 0
                while todo and len(marked) < 1000000:
                    visits += 1
                    if visits % 128 == 0: yield None
                    node, is_active = todo.pop()
                    if node is None or id(node) in marked: continue
                    marked.add(id(node))
                    if is_active: active_nodes.add(id(node))
                    else: self.nonoriginal_nodes.add(id(node))
                    try:
                        block = getattr(node, 'block', None)
                        if isinstance(block, (list, tuple)): todo.extend((child, is_active) for child in block)
                        for entry in getattr(node, 'entries', ()) or ():
                            if isinstance(entry, (list, tuple)) and len(entry) > 1 and isinstance(entry[1], (list, tuple)):
                                todo.extend((child, is_active) for child in entry[1])
                        if isinstance(node, renpy.ast.Menu):
                            for item in node.items or ():
                                if len(item) > 2 and item[2]: todo.extend((child, is_active) for child in item[2])
                    except Exception as error: self.catalog_issue('translation-children', node, error)
                    yield None
                if todo: self.catalog_issue('translation-limit', None, RuntimeError('translation traversal limit'))
                self.catalog_marked = True
                if not self.decorators_ready:
                    for step in self.collect_text_decorators(nodes): yield None
                # The opening graph goes first. The remaining loaded scripts include
                # unvisited branches and compiled/archive scripts, without playing them.
                import itertools
                seen = set()
                extras, data_candidates = [], []
                self.catalog_flags = set()
                images = set()
                watch = type(nodes) in (tuple, list) and nodes is getattr(script, 'all_stmts', None)
                blocks = []
                for index, entry in enumerate(nodes):
                    if index % 64 == 0: yield None
                    if watch and index % 128 == 0:
                        blocks.append(hash(tuple(id(item) for item in nodes[index:index+128])))
                    try:
                        if type(entry).__name__ in ('If','SLIf'):
                            for test, block in getattr(entry, 'entries', ()):
                                RenpyDataCandidates.condition_inputs(test, self.catalog_flags)
                        if type(entry).__name__ in ('Define', 'Default') and getattr(entry, 'varname', None):
                            self.catalog_flags.add(entry.varname)
                        if type(entry).__name__ == 'Image':
                            name = getattr(entry, 'imgname', None)
                            if isinstance(name, (tuple, list)) and all(isinstance(part, string_type) for part in name):
                                images.add(' '.join(name))
                    except Exception as error:
                        self.catalog_issue('condition-metadata', entry, error)
                self.catalog_blocks = blocks
                for node in itertools.chain(self.walk_story([script.namemap.get('start')], 3000), nodes):
                    if id(node) in seen or id(node) in self.nonoriginal_nodes:
                        yield None
                        continue
                    seen.add(id(node))
                    try:
                        filename = getattr(node, 'filename', '')
                        if not isinstance(filename, string_type): raise TypeError('node filename')
                        filename = filename.replace('\\', '/')
                        if invalid_scalar.search(filename):
                            self.catalog_issue('invalid-filename', node, ValueError('invalid unicode'))
                            filename = invalid_scalar.sub(u'\ufffd', filename)
                    except Exception as error:
                        self.catalog_issue('node-source', node, error)
                        continue
                    if '/tl/' in '/' + filename and id(node) not in active_nodes:
                        yield None
                        continue
                    # These are actual Say/Menu statements in the selected AST
                    # view. The engine's default language is None, not an ISO
                    # code; that does not make its original story an unused pack.
                    # Arbitrary Python/screen data and interpolation arguments
                    # remain unproven and wait for their own runtime evidence.
                    active_source = isinstance(node, (renpy.ast.Say, renpy.ast.Menu))
                    try:
                        for text in self.catalog_node_texts(node):
                            if not isinstance(text, string_type): continue
                            add(text, active_source)
                            yield None
                    except Exception as error:
                        self.catalog_issue('node-text', node, error)
                    data_file = filename.split('/game/', 1)[-1]
                    if data_file.startswith('game/'): data_file = data_file[5:]
                    if len(data_file) > 512 or ':' in data_file or any(part in ('', '.', '..') for part in data_file.split('/')): data_file = ''
                    try:
                        for offset, text in self.node_data_rows(node, filename):
                            if text not in images:
                                data_candidates.append((text, data_file, max(1, getattr(node, 'linenumber', 1) or 1) + offset - 1))
                            yield None
                    except Exception as error:
                        self.catalog_issue('node-data', node, error)
                    extras.append(node)
                    yield None
                for text, filename, line in data_candidates:
                    try:
                        if not RenpyDataCandidates.is_known_test(text, self.catalog_flags):
                            add(text, True)
                            if text in self.catalog_set:
                                self.catalog_data_origins.setdefault(text, [filename, line])
                    except Exception as error:
                        self.catalog_issue('data-candidate', text, error)
                    yield None
                if getattr(self, 'dialogue_roles_requested', False) or getattr(self, 'character_bindings_requested', False):
                    for step in self.collect_dialogue_speakers(nodes): yield None
                else:
                    self.dialogue_speakers = set()
                for step in self.build_dialogue_contexts(extras): yield None
                self.dialogue_roles_ready = True
                # Publish all ordinary dialogue/choices before expensive screen
                # expressions and Python data tables. They need no event execution.
                for node in extras:
                    try:
                        filename = getattr(node, 'filename', '').replace('\\', '/')
                        if isinstance(node, renpy.ast.Screen):
                            for text, active_source in self.screen_texts(node.screen, True):
                                add(text, active_source)
                                yield None
                        if '/renpy/common/' in '/' + filename:
                            for text in self.common_ui_texts(getattr(node, 'code', None)):
                                add(text, True)
                                yield None
                        elif filename.rsplit('/', 1)[-1] not in ('zz_fusion_translation.rpy', 'zz_fusion_translation.rpyc'):
                            for text in self.python_texts(getattr(node, 'code', None)):
                                add(text)
                                yield None
                            for origin in self.display_names(node):
                                text = origin['source']
                                add(text, True)
                                if text in self.catalog_set and len(self.catalog_name_origins) < 10000:
                                    self.catalog_name_origins.setdefault(text, origin)
                                yield None
                    except Exception as error: self.catalog_issue('node-expressions', node, error)
                    yield None

            def advance_catalog(self, budget=None):
                if not self.catalog_requested or not (self.enabled or self.preparing): return
                # Only the game thread reads engine AST objects. Small batches
                # allow UI and the transport to start before a large scan ends.
                clock = getattr(time, 'perf_counter', getattr(time, 'clock', time.time))
                if budget is None:
                    # Avoid spending the long menu wait on the very small
                    # budget reserved for live dialogue. All AST access stays
                    # on the game thread, within the normal 4 ms scan budget.
                    busy = getattr(self, 'current_say', '') or getattr(self, 'choice_group', None)
                    budget = 0.002 if busy and getattr(self, 'dialogue_roles_requested', False) else 0.004
                deadline = clock() + budget
                with self.lock:
                    if self.catalog_iter is None: return
                    steps = 0
                    try:
                        while steps < 65536:
                            next(self.catalog_iter)
                            steps += 1
                            if clock() >= deadline: break
                    except StopIteration:
                        self.dialogue_roles_ready = True
                        self.catalog_finished = True
                        self.catalog_iter = None
                    except Exception as error:
                        self.catalog_issue('catalog-scan', None, error)
                        self.dialogue_roles_ready = True
                        self.catalog_iter = None
                    finally:
                        self.catalog_work = getattr(self, 'catalog_work', 0) + steps

            def reset_desktop_lookup(self):
                self.desktop_owned = set()
                self.desktop_absent = collections.OrderedDict()
                self.desktop_queries = collections.OrderedDict()
                self.desktop_revision = -1

            def desktop_allows_format(self, value):
                if not self.desktop_lookup or value in self.desktop_absent: return True
                if len(self.desktop_queries) < 256: self.desktop_queries[value] = True
                return False

            def desktop_poll(self, request):
                receipt = request.get('desktopLookup')
                if isinstance(receipt, dict) and receipt.get('epoch') == self.epoch:
                    self.desktop_lookup = True
                    revision = receipt.get('revision')
                    if revision != self.desktop_revision:
                        self.desktop_owned.clear()
                        self.desktop_absent.clear()
                        self.resolved.clear()
                        self.desktop_revision = revision
                    for source, owned in receipt.get('rows', [])[:24]:
                        if source not in self.desktop_queries: continue
                        self.desktop_queries.pop(source)
                        if owned: self.desktop_owned.add(source)
                        else:
                            if len(self.desktop_absent) >= 2048: self.desktop_absent.popitem(last=False)
                            self.desktop_absent[source] = True
                        self.changed.add(source)
                result, size = [], 0
                for source in self.desktop_queries:
                    if len(result) == 24 or size + len(source) > 6000: break
                    size += len(source)
                    result.append(source)
                return result

            def terminal_value_matches(self, field, capture):
                name = re.match(r'^\[(?:(persistent|store)\.)?([A-Za-z]\w*)\]$', field)
                if name:
                    values = vars(renpy.store)
                    if name.group(1) == 'persistent':
                        instance = values.get('persistent')
                        if instance is None: return False
                        try: values = object.__getattribute__(instance, '__dict__')
                        except (AttributeError, TypeError): return False
                    value = values.get(name.group(2))
                    return isinstance(value, string_type) and value == capture or type(value) in (int, float) and str(value) == capture
                # A previously verified decoration of a literal has an independently
                # known argument even when its rendered value contains style tags.
                arg = self.display_argument(field)
                return bool(arg and arg.group(1) in self.text_decorators and
                            re.sub(r'\{[^{}]*\}', '', capture) == arg.group(3))

            def register_template(self, source):
                # Character dialogue may interpolate before constructing Text. Match
                # the already-rendered values; never evaluate game expressions again.
                self.forms.register(source)
                if '[' not in source: return
                literals, fields, literal = [], [], ''
                i = 0
                while i < len(source):
                    if source[i:i+2] == '[[':
                        literal += '['; i += 2; continue
                    if source[i] != '[':
                        literal += source[i]; i += 1; continue
                    start, depth, quote = i, 1, None
                    i += 1
                    while i < len(source) and depth:
                        c = source[i]
                        if quote:
                            if c == '\\': i += 2; continue
                            if c == quote: quote = None
                        elif c in ('"', "'"): quote = c
                        elif c == '[': depth += 1
                        elif c == ']': depth -= 1
                        i += 1
                    if depth: return
                    literals.append(literal); literal = ''
                    fields.append(source[start:i])
                literals.append(literal)
                if (not fields and literals[0] == source) or len(fields) > 16 or sum(len(t) for t in literals) < 4: return
                # Adjacent fields cannot be separated reliably after interpolation.
                if any(not t for t in literals[1:-1]): return
                pattern = re.escape(literals[0])
                for index, field in enumerate(fields):
                    if field in fields[:index]: pattern += '(?P=f%d)' % fields.index(field)
                    else: pattern += '(?P<f%d>.*?)' % index
                    pattern += re.escape(literals[index + 1])
                prefix = literals[0][:2] if len(literals[0]) >= 2 else ''
                # A short template ending in a variable can also swallow an entire
                # longer sentence. Prefer the match with the most literal context.
                specificity = sum(len(t) for t in literals)
                self.patterns.setdefault(prefix, {})[source] = (re.compile('^' + pattern + r'\Z', re.DOTALL), fields, specificity, bool(fields and not any(c.isalnum() for c in literals[-1])))

            def resolve(self, value, keys):
                if not self.enabled or not isinstance(value, string_type): return value
                if value in self.catalog_set or value in self.desktop_owned or value in self.cache or value in self.startup_exact:
                    # A late catalogue page can establish that an earlier inferred
                    # nickname was actually a different authored sentence.
                    self.resolved.pop(value, None)
                    keys.add(value)
                    if value in self.cache or value in self.startup_exact:
                        return self.cache.get(value, self.startup_exact.get(value))
                    if len(self.pending) < 512:
                        self.pending[value] = True
                    return value
                if value in self.resolved:
                    source, result = self.resolved[value]
                    keys.add(source)
                    return result
                whole = self.forms.lookup(value, lambda s: self.cache.get(s, self.startup_exact.get(s)), self.terminal_value_matches)
                if whole:
                    if not self.desktop_allows_format(value):
                        keys.add(value)
                        return value
                    keys.add(whole[0])
                    if whole[2] != 'template':
                        if len(self.resolved) >= 2048: self.resolved.popitem(last=False)
                        self.resolved[value] = whole[:2]
                    return whole[1]
                found = None
                best = -1
                ambiguous = False
                for prefix in (value[:2], ''):
                    for source, (pattern, fields, specificity, terminal) in self.patterns.get(prefix, {}).items():
                        if specificity < best: continue
                        match = pattern.match(value)
                        if match is None: continue
                        if terminal and not self.terminal_value_matches(fields[-1], match.group('f%d' % fields.index(fields[-1]))): continue
                        rendered = self.cache[source].replace('[[', '[')
                        # Replace fields in one pass so values containing bracket text
                        # are never mistaken for another interpolation expression.
                        names = list(collections.OrderedDict.fromkeys(fields))
                        substitutions = dict((field, match.group('f%d' % fields.index(field))) for field in names)
                        # Captures have already run in Ren'Py. Keep their exact styling and
                        # replace only the displayed text, without evaluating a second expression.
                        originals = {}
                        for field in fields:
                            arg = self.display_argument(field)
                            if arg and arg.group(1) in getattr(self,'text_decorators',set()):
                                originals.setdefault((field[:arg.start(3)],field[arg.end(3):]), []).append((field,arg.group(3)))
                        for field in self.text_codes(rendered):
                            arg = self.display_argument(field)
                            if not arg: continue
                            entries = originals.get((field[:arg.start(3)],field[arg.end(3):]), [])
                            if not entries: continue
                            original, literal = entries.pop(0)
                            if field == original: continue
                            captured = substitutions[original]
                            substitutions[field] = captured
                            pieces = re.split(r'(\{[^{}]*\})', captured)
                            if ''.join(pieces[::2]) == literal and sum(bool(x) for x in pieces[::2]) == 1:
                                substitutions[field] = ''.join(arg.group(3) if i%2==0 and v else v for i,v in enumerate(pieces))
                        names = list(substitutions)
                        expression = '|'.join(re.escape(field) for field in sorted(names, key=len, reverse=True))
                        if names: rendered = re.sub(expression, lambda m: substitutions[m.group(0)], rendered)
                        if specificity == best:
                            if found[1] != rendered: ambiguous = True
                            continue
                        best = specificity
                        ambiguous = False
                        found = (source, rendered)
                if found and not ambiguous:
                    if not self.desktop_allows_format(value):
                        keys.add(value)
                        return value
                    keys.add(found[0])
                    return found[1]
                return value

            def refresh_text(self, displayable, original, keys):
                # Text.text belongs to Ren'Py's say-screen identity and slow-text
                # checks. Invalidate only layout; translation happens in tokenize.
                displayable.dirty = True
                displayable.kill_layout()
                renpy.display.render.redraw(displayable, 0)
                return True

            def legacy_say_source(self, displayable):
                if not self.enabled or not getattr(config, 'old_substitutions', False): return None
                try:
                    node = renpy.game.script.namemap.get(getattr(renpy.game.context(), 'current', None))
                    if not isinstance(node, renpy.ast.Say) or not isinstance(node.what, string_type) or '%(' not in node.what: return None
                    current = renpy.display.screen.get_widget('say', 'what')
                except Exception:
                    # During transitions the old say screen may already be gone.
                    return None
                return node.what if current is displayable else None

            def legacy_say_text(self, source, visible, keys):
                # Bind only the active say statement to the actual text widget.
                # Capture the game's already formatted fields, without reading
                # player variables or re-running the game's formatting code.
                if not source or not isinstance(visible, string_type) or visible == source: return None
                literals, fields = [], []
                start = 0
                for match in percent_token.finditer(source):
                    if match.group() == '%%': continue
                    literals.append(source[start:match.start()].replace('%%', '%'))
                    fields.append(match.group())
                    start = match.end()
                literals.append(source[start:].replace('%%', '%'))
                if not fields or len(fields) > 16 or not visible.startswith(literals[0]) or not visible.endswith(literals[-1]): return None
                position = len(literals[0])
                limit = len(visible) - len(literals[-1])
                values = {}
                for i, field in enumerate(fields):
                    end = limit
                    if i + 1 < len(fields):
                        separator = literals[i + 1]
                        if not separator: return None
                        end = visible.find(separator, position, limit)
                        if end < 0 or visible.find(separator, end + 1, limit) >= 0: return None
                    if end < position: return None
                    part = visible[position:end]
                    if field in values and values[field] != part: return None
                    values[field] = part
                    position = end + len(literals[i + 1])
                keys.add(source)
                translated = self.cache.get(source) or self.startup_exact.get(source)
                if translated is None:
                    if len(self.pending) < 512: self.pending[source] = True
                    return visible
                return percent_token.sub(lambda m: '%' if m.group() == '%%' else values[m.group()], translated)

            def record_fragment(self, path, source):
                with self.lock:
                    row = self.fragment_paths.setdefault(path, {'n': 0, 's': []})
                    row['n'] += 1
                    if self.fragment_samples.get(path, 0) < 5:
                        row['s'].append({'length': len(source), 'start': source[:20]})
                        self.fragment_samples[path] = self.fragment_samples.get(path, 0) + 1

            def take_reveal_report(self):
                data = {'pages': self.opening_pages, 'blocks': self.fragment_paths}
                self.opening_pages, self.fragment_paths = [], {}
                return data

            def opening_clock(self):
                return getattr(time, 'monotonic', time.time)()

            def opening_event(self, ev):
                if not self.enabled or self.opening_policy is None or ev is None:
                    return False
                pg = renpy.display.core.pygame
                if ev.type == getattr(pg, 'WINDOWFOCUSLOST', -1) or (ev.type == getattr(pg, 'ACTIVEEVENT', -1) and not getattr(ev, 'gain', True)):
                    self.opening_keys.clear()
                    self.opening_used.clear()
                    return False
                self.opening_frame()
                button = getattr(ev, 'button', None)
                key = getattr(ev, 'key', None)
                down = ev.type in (pg.KEYDOWN, pg.MOUSEBUTTONDOWN)
                up = ev.type in (pg.KEYUP, pg.MOUSEBUTTONUP)
                mapping = renpy.display.behavior.map_event
                if down or up:
                    if button is not None:
                        if button not in (1, 3):
                            return False
                        identity = ('button', button)
                        confirm = button == 1
                    elif key is not None:
                        identity = ('key', key)
                        confirm = mapping(ev, 'dismiss')
                        if identity not in self.opening_keys and not confirm and not mapping(ev, 'game_menu'):
                            return False
                    else:
                        return False
                elif 'dismiss' in getattr(ev, 'eventnames', ()) or 'game_menu' in getattr(ev, 'eventnames', ()):
                    confirm = 'dismiss' in ev.eventnames
                    identity = ('action', 'dismiss' if confirm else 'game_menu')
                    up = getattr(ev, 'up', False)
                    down = not up
                else:
                    return False
                widget = self.opening_active() if self.opening_active else None
                row = self.opening_widgets.get(widget) if widget is not None else None
                if down and confirm and row and not row['swapped']:
                    if row.get('dismiss_pending'):
                        return True
                    if getattr(widget, 'slow', False):
                        row['dismiss_pending'] = True
                if up:
                    self.opening_keys.pop(identity, None)
                elif down and identity not in self.opening_keys and not getattr(ev, 'repeat', False):
                    self.opening_keys[identity] = 0 if confirm else -1
                return False

            def opening_frame(self):
                frame = getattr(renpy.game.interface, 'frame_time', None)
                if frame is None or frame != self.opening_last_frame:
                    self.opening_last_frame = frame
                    for key, age in list(self.opening_keys.items()):
                        if age >= 0:
                            self.opening_keys[key] = age + 1

            def opening_row(self, widget, source):
                row = self.opening_widgets.get(widget)
                if row is None or row['source'] != source:
                    keys = set()
                    self.update_character_runtime()
                    with self.lock:
                        target, attributed = self.character_runtime_text(widget, source, keys)
                        if not attributed:
                            target = self.resolve(source, keys)
                    row = {'source': source, 'initial_target': target if target != source else None,
                           'finished': None, 'swapped': False, 'skip': False}
                    self.opening_widgets[widget] = row
                    self.opening_active = weakref.ref(widget)
                return row

            def engine_export(self, name):
                # The real Python package imported in this private scope is
                # distinct from the object called renpy in the game's store.
                exports = getattr(renpy, 'exports', None)
                return getattr(exports, name, None) or getattr(renpy, name, None)

            def engine_flag(self, name):
                query = self.engine_export(name)
                try: return bool(query and query())
                except (AttributeError, TypeError, RuntimeError, IndexError): return False

            def current_screen(self, name):
                query = self.engine_export('get_screen')
                try: return query(name) if query else None
                except (AttributeError, TypeError, RuntimeError, KeyError, IndexError): return None

            def picture_action(self, button):
                # Only the engine's own typed menu actions, paired idle/hover
                # artwork and an unambiguous matching purpose. Never call an
                # action, predict a screen, or infer controls from a filename.
                action = getattr(button, 'action', None)
                if action is None: action = getattr(button, 'clicked', None)
                store = getattr(renpy, 'store', None)
                states = getattr(button, 'state_children', None)
                if not isinstance(states, dict) or action is None or store is None: return None
                idle = getattr(states.get('idle_'), 'filename', None)
                hover = getattr(states.get('hover_'), 'filename', None)
                if not isinstance(idle, string_type) or not isinstance(hover, string_type): return None
                idle, hover = idle.replace('\\', '/').lower(), hover.replace('\\', '/').lower()
                if len(idle) > 512 or idle.rpartition('/')[0] != hover.rpartition('/')[0]: return None
                match = re.match(r'^(start|load|cont|options?|opt|settings|prefs|preferences|quit|exit|help|about|gallery)(?:[-_ ]?(?:btn|button))?([-_ ])idle\.(png|webp|jpe?g)$', idle.rsplit('/', 1)[-1])
                if not match or idle[:idle.rfind(match.group(2)+'idle.')]+match.group(2)+'hover.'+match.group(3) != hover: return None
                key = match.group(1)
                if type(action) is getattr(store, 'Start', None) and getattr(action, 'label', None) == 'start':
                    return 'start' if key == 'start' else None
                if type(action) is getattr(store, 'Quit', None):
                    return key if key in ('quit','exit') else None
                if type(action) is not getattr(store, 'ShowMenu', None): return None
                target = getattr(action, 'screen', None)
                if target == 'load' and key in ('cont','load'): return 'load'
                if target in ('preferences','options','settings'):
                    if key in ('opt','option','options'): return 'options'
                    if key in ('prefs','preferences'): return 'preferences'
                    if key == 'settings': return key
                if target in ('help','about','gallery') and key == target: return key
                return None

            def picture_hint(self, button, rendered, st, at):
                if self.drawing_picture: return rendered
                w, h = rendered.get_size()
                if not (28 <= h <= 240 and 4*h <= w <= 2048): return rendered
                screen = self.current_screen('main_menu')
                if screen is None or self.current_screen('choice') is not None: return rendered
                # Restrict to direct controls of the active title screen.
                children = getattr(getattr(screen, 'child', None), 'children', ())
                if not any(child is button for child in children): return rendered
                action = self.picture_action(button)
                if action is None: return rendered
                self.picture_buttons[button] = True
                if not self.enabled or not self.picture_labels: return rendered
                label = self.picture_labels.get(action)
                if not label or not self.font: return rendered
                import renpy.display.render as drawing
                self.drawing_picture = True
                try:
                    size = min(36, int(h * .46), int(w * .21 / len(label)))
                    if size < 14: return rendered
                    fg = renpy.text.text.Text(label, substitute=False, style='default', font=self.font, size=size,
                        color='#ffffff', outlines=[(2,'#112433',0,0)], slow=False)
                    badge = drawing.render(fg, w // 4, h, st, at)
                    bw, bh = badge.get_size()
                    if bw <= 0 or bw > w // 4 or bh <= 0 or bh > h: return rendered
                    result = drawing.Render(w,h)
                    result.blit(rendered,(0,0))
                    result.blit(badge,(int(w-bw-max(5,h//6)),int((h-bh)//2)),focus=False)
                    return result
                finally:
                    self.drawing_picture = False

            def inspect_choices(self):
                # Run on the Ren'Py thread. The pipe worker sees plain
                # strings, never a live displayable, script, or player action.
                screen = self.current_screen("choice")
                if screen is None: return None
                try:
                    items = getattr(screen, "scope", {}).get('items', ())
                    if not 2 <= len(items) <= 64: return None
                    choices = [getattr(item, 'caption', None) for item in items]
                    if not all(isinstance(s, string_type) and s.strip() and len(s) <= 600 for s in choices): return None
                    preceding = getattr(renpy.store, '_last_say_what', '')
                    return {'options': choices, 'question': preceding[:1200] if isinstance(preceding, string_type) else '',
                            'linearPrevious': getattr(self, 'choice_contexts', {}).get(tuple(choices), [])}
                except (AttributeError, TypeError, KeyError, IndexError, RuntimeError):
                    return None

            def opening_render(self, widget, width, height, st, at):
                source = self.say_widgets.get(widget)
                if not source or not self.enabled or self.engine_flag('predicting'):
                    return self.original_render(widget, width, height, st, at)
                self.opening_frame()
                row = self.opening_row(widget, source)
                with self.lock:
                    target, attributed = self.character_runtime_text(widget, source, set())
                    if not attributed:
                        target = self.resolve(source, set())
                skip = self.engine_flag('is_skipping') or getattr(config, 'skipping', False) or any(age >= 24 for age in self.opening_keys.values())
                def record(kind, ms=0):
                    if len(self.opening_pages) < 512:
                        self.opening_pages.append({'result': kind, 'ms': ms, 'text': source, 'ready': target != source})
                def swap():
                    row['swapped'] = True
                    self.slow_pages.pop(widget, None)
                    widget.slow = False
                    widget.dirty = True
                    widget.kill_layout()
                if skip and not row['skip']:
                    row['skip'] = True
                    record('skipTranslated' if target != source else 'skipOriginal')
                    if target != source: swap()
                result = self.original_render(widget, width, height, st, at)
                if not row['swapped'] and getattr(widget, 'slow', False) is False:
                    now = self.opening_clock()
                    row.pop('dismiss_pending', None)
                    first = row['finished'] is None
                    if first:
                        row['finished'] = now
                        record('observedFinish', 0)
                    if target != source:
                        swap()
                        record('readyAtFinish' if first else 'late', int((now-row['finished'])*1000))
                        result = self.original_render(widget, width, height, st, at)
                return result

            def input_default_text(self, widget, text):
                # Translate only rendered glyphs. The value, caret, change callbacks
                # and persistent page names must retain the game's original text.
                if not self.enabled or getattr(widget, 'editable', True): return text
                value = getattr(widget, 'value', None)
                page_class = getattr(renpy.store, 'FilePageNameInputValue', None)
                page = None
                if page_class is not None and type(value) is page_class:
                    active = self.engine_export('get_editable_input_value')
                    if active is not None:
                        current, editing = active()
                        if current is value and editing: return text
                    persistent = renpy.store.persistent
                    slot = getattr(value, '_page', None)
                    if slot is None: slot = getattr(persistent, '_file_page', None)
                    if slot == 'auto': source = value.auto
                    elif slot == 'quick': source = value.quick
                    else:
                        try: page = int(slot)
                        except (TypeError, ValueError): return text
                        if page in getattr(persistent, '_file_page_name', {}): return text
                        source = value.pattern
                elif value is None and widget not in self.edited_inputs:
                    source = self.marked_input_defaults.get(getattr(widget, '_location', None))
                else: return text
                if not isinstance(source, string_type) or not source: return text
                selected = self.selected_string(source)
                def formatted(pattern):
                    if page is None: return pattern
                    # Only a page-number field is needed. Never evaluate an
                    # attribute or a game-supplied formatting expression.
                    if pattern.count('{') != 1 or pattern.count('}') != 1: return None
                    if '{}' not in pattern and '{0}' not in pattern: return None
                    return pattern.replace('{}', str(page)).replace('{0}', str(page))
                # Older engines return auto/quick directly, even with a native
                # locale selected. Use the string actually supplied by the engine.
                if page is None and getattr(widget, 'content', None) == source: selected = source
                expected = formatted(selected)
                if expected is None or getattr(widget, 'content', None) != expected: return text
                if value is None and getattr(widget, 'default', None) != expected: return text
                escaped = expected.replace('{', '{{')
                if len(text) == 3 and text[1] == escaped: index = 1
                elif len(text) == 1 and text[0] == escaped: index = 0
                else: return text
                self.dependencies[widget] = set([selected])
                translated = self.cache.get(selected, self.startup_exact.get(selected))
                if translated is None:
                    if len(self.pending) < 512: self.pending[selected] = True
                    return text
                result = formatted(translated)
                if result is None: return text
                rendered = list(text)
                rendered[index] = result.replace('{', '{{')
                return rendered

            def menu_control_text(self, displayable, value, keys):
                if not self.enabled or not isinstance(value, string_type) or len(value) > 128 or '\n' in value or '\r' in value:
                    return None
                label = value.strip()
                # Only paired display tags around the entire caption. The
                # original Text payload, actions and interpolation are untouched.
                prefix, suffix = 0, len(value)
                if '{' in value:
                    if value in self.cache or value in getattr(self, 'startup_exact', {}): return None
                    for unused in range(6):
                        candidate = value[prefix:suffix]
                        match = re.match(r'^\s*\{(b|i|u|s|color|size)(=[^{}[\]\r\n]{1,20})?\}', candidate)
                        if not match: break
                        tag, argument = match.groups()
                        if tag == 'color':
                            if not argument or not re.match(r'^=#[0-9a-fA-F]{3,8}$', argument): return None
                        elif tag == 'size':
                            if not argument or not re.match(r'^=[+-]?\d{1,3}%?$', argument): return None
                        elif argument: return None
                        end = '{/' + tag + '}'
                        if not candidate.rstrip().endswith(end): return None
                        suffix = prefix + len(candidate.rstrip()) - len(end)
                        prefix += match.end()
                    label = value[prefix:suffix].strip()
                    if not label or any(c in label for c in '{}[]'): return None
                target = self.menu_labels.get(label.lower())
                if not target or displayable in self.say_widgets or displayable in self.speaker_widgets:
                    return None
                # Only Ren'Py's dedicated menu styles. Never infer a menu from
                # the spelling of the caption, or from a generic choice button.
                style = getattr(displayable, 'style', None)
                name = getattr(style, 'name', None) or getattr(style, 'parent', None)
                if isinstance(name, (tuple, list)) and name: name = name[0]
                if not isinstance(name, string_type) or 'choice' in name: return None
                if name not in ('navigation_button_text','quick_button_text','return_button_text',
                                'confirm_button_text','radio_button_text','check_button_text',
                                'page_button_text','help_button_text','game_menu_label_text','check_label_text'):
                    # Themed navigation can supply a custom prefix. Require
                    # the main menu itself, not a similarly named variable.
                    if not name.endswith('_button_text') or self.current_screen('main_menu') is None or self.current_screen('choice') is not None:
                        return None
                keys.add(value)
                visible = value[prefix:suffix]
                if len(self.menu_seen) < 96 and visible not in self.menu_seen:
                    self.menu_seen.add(visible); self.menu_hits.append(visible)
                return value[:prefix] + visible.replace(label, target, 1) + value[suffix:]

            def tokenize(self, displayable, text):
                if getattr(self, 'drawing_picture', False):
                    return self.original_tokenize(displayable, text)
                if isinstance(displayable, renpy.display.behavior.Input):
                    return self.original_tokenize(displayable, self.input_default_text(displayable, text))
                if getattr(displayable, 'tokenized', False) or self.layout_only(displayable):
                    return self.original_tokenize(displayable, text)
                if self.enabled and displayable in self.speaker_widgets and self.speaker_roles:
                    text = [self.speaker_roles.get(v, v) if isinstance(v, string_type) else v for v in text]
                self.update_character_runtime()
                legacy_source = self.legacy_say_source(displayable)
                keys = set(self.scopes.get(displayable, (None, set()))[1])
                mapped, prepared = [], set()
                if self.enabled and len(text) > 1 and all(isinstance(t, string_type) for t in text):
                    text = [''.join(text)]
                authored = self.say_widgets.get(displayable)
                if self.enabled and authored:
                    if self.engine_flag('predicting'):
                        return self.original_tokenize(displayable, text)
                    self.current_say = authored
                    row = self.opening_row(displayable, authored)
                    if not row['swapped'] and row['initial_target'] is not None and len(text) == 1:
                        target = row['initial_target']
                        if text[0] == authored:
                            self.dependencies[displayable] = keys | {authored}
                            self.pretranslated[displayable] = set(self.fragments(target))
                            return self.tokenize_measured(displayable, [target])
                        if isinstance(text[0], string_type) and authored.startswith(text[0]):
                            # Some screens deliver a prefix instead of using Text.slow.
                            # Slice visible tokens, preserving the engine's tag boundaries.
                            tokens = self.original_tokenize(displayable, [target])
                            remaining = len(text[0])
                            visible = []
                            for kind, value in tokens:
                                if kind == renpy.text.text.TEXT:
                                    if remaining > 0:
                                        visible.append((kind, value[:remaining]))
                                    remaining -= len(value)
                                else:
                                    visible.append((kind, value))
                            return visible
                    if not row['swapped']:
                        with self.lock:
                            self.resolve(authored, keys)
                        keys.add(authored)
                        self.dependencies[displayable] = keys
                        self.slow_pages[displayable] = authored
                        if len(text) == 1 and isinstance(text[0], string_type) and text[0] != authored and authored.startswith(text[0]):
                            self.record_fragment("renpy.tokenize", text[0])
                        return self.original_tokenize(displayable, text)
                with self.lock:
                    for value in text:
                        if self.enabled and isinstance(value, string_type) and 0 < len(value) <= 6000 and len(self.display_observations) < 256:
                            self.display_observations.add(value)
                        translated = self.legacy_say_text(legacy_source, value, keys)
                        attributed = translated is not None
                        if not attributed:
                            translated, attributed = self.character_runtime_text(displayable, value, keys)
                            if not attributed and not authored and not legacy_source and self.menu_labels:
                                menu = self.menu_control_text(displayable, value, keys)
                                if menu is not None: translated, attributed = menu, True
                            if not attributed: translated = self.resolve(value, keys)
                        if authored and value == authored and value == translated and getattr(displayable, 'slow', None) is not False:
                            self.slow_pages[displayable] = authored
                        mapped.append(translated)
                        if not isinstance(value, string_type): continue
                        if value != translated or attributed:
                            prepared.update(self.fragments(translated))
                        elif self.enabled and self.valid(value):
                            # Ren'Py splits formatting, links and their captions only after tokenize.
                            # Request the complete Text or its proven source template, never its text tokens.
                            if value in self.desktop_queries:
                                keys.add(value)
                                prepared.update(self.fragments(value))
                                continue
                            match = None if value in self.catalog_set or value in self.desktop_owned else self.forms.lookup(value, lambda s: s if s in self.catalog_set else None, self.terminal_value_matches)
                            if match and not self.desktop_allows_format(value):
                                keys.add(value)
                                prepared.update(self.fragments(value))
                                continue
                            source = match[0] if match else value
                            keys.add(source)
                            if source not in self.cache and source not in self.startup_exact and len(self.pending) < 512:
                                self.pending[source] = True
                            prepared.update(self.fragments(value))
                    # Decorated values were produced by the game, not evaluated by
                    # Fusion. Translate their visible text before custom tags can
                    # turn animated characters into displayables.
                    # A captured field belongs to the complete dialogue. Its individual
                    # token must never take a different word from the fragment cache.
                    contextual = self.decorated_dialogue.get(displayable)
                    if contextual:
                        for part in mapped:
                            if isinstance(part, string_type):
                                prepared.update(self.fragments(part))
                self.pretranslated[displayable] = prepared
                self.dependencies[displayable] = keys
                return self.tokenize_measured(displayable, mapped)

            def tokenize_measured(self, displayable, values):
                sample = self.font_sample(''.join(part for part in values if isinstance(part, string_type)))
                self.line_fonts[displayable] = sample
                if self.layout_widget is displayable: self.layout_probe = sample
                return self.original_tokenize(displayable, values)

            def character_runtime_text(self, displayable, value, keys):
                row = self.character_runtime_row
                if not self.enabled or not self.character_runtime or not row or self.character_runtime_displayable is not displayable or row['source'] != value:
                    return value, False
                keys.add(value)
                if row.get('text') is not None: return row['text'], True
                ordinary = self.resolve(value, keys)
                if ordinary != value: return ordinary, True
                if row.get('fallback') or time.time() > row['deadline']: return value, False
                return value, True

            def update_character_runtime(self):
                # Only the actual say-screen "what" Text is attributed. A menu,
                # history view, name label or same-text sibling cannot borrow it.
                if not self.enabled or not self.character_runtime: return
                row = None
                try:
                    current = getattr(renpy.game.context(), 'current', None)
                    node = renpy.game.script.namemap.get(current)
                    speaker = self.dialogue_speaker(node)
                    widget = renpy.display.screen.get_widget('say', 'what')
                    source = getattr(node, 'what', None)
                    if (isinstance(node, renpy.ast.Say) and speaker and speaker != 'narrator' and self.valid(source) and widget is not None
                        and isinstance(widget, renpy.text.text.Text) and list(widget.text) == [source]):
                        old = self.character_runtime_row
                        if old and self.character_runtime_displayable is widget and old['source'] == source and old['characterId'] == 'renpy:' + speaker:
                            return
                        self.character_runtime_serial += 1
                        facts = self.character_runtime_facts.get(speaker, [])
                        row = {'requestId': 'r' + str(self.character_runtime_serial), 'source': source, 'characterId': 'renpy:' + speaker,
                            'displayName': self.character_names.get(speaker, speaker), 'evidence': facts[-3:], 'text': None,
                            'deadline': time.time() + 3.0, 'fallback': False}
                        if len(source) <= 600 and (not facts or facts[-1] != source) and (len(self.character_runtime_facts) < 256 or speaker in self.character_runtime_facts):
                            self.character_runtime_facts[speaker] = (facts + [source])[-3:]
                except Exception:
                    widget = None
                with self.lock:
                    if self.character_runtime_row != row:
                        self.character_runtime_row = row
                        self.character_runtime_displayable = widget if row else None
                        self.refresh_all = True
                        if row: self.pending.pop(row['source'], None)

            def character_runtime_poll(self, request):
                row = self.character_runtime_row
                accepted = []
                if self.character_runtime and request.get('characterRuntimeContract') == 'fusion-character-runtime-1':
                    results = request.get('characterResults', [])
                    if isinstance(results, list):
                        for result in results[:16]:
                            if not isinstance(result, dict) or not row or any(result.get(k) != row.get(k) for k in ('requestId', 'source', 'characterId')): continue
                            if result.get('pending') is True: row['deadline'] = time.time() + 3.0
                            elif result.get('fallback') is True:
                                row['text'] = None; row['fallback'] = True; self.refresh_all = True
                            elif self.valid_pair(row['source'], result.get('text')):
                                if row.get('text') != result['text']: self.refresh_all = True
                                row['text'] = result['text']; row['fallback'] = False
                            else: continue
                            accepted.append(row['requestId'])
                # A missing/older host must not leave an idle say screen waiting
                # forever for its first redraw after the bounded role wait.
                if row and row.get('text') is None and not row.get('fallback') and time.time() > row['deadline']:
                    row['fallback'] = True; self.refresh_all = True
                visible = [{k: row[k] for k in ('requestId', 'source', 'characterId', 'displayName', 'evidence')}] if self.character_runtime and row else []
                return {'characterRuntimeContract': 'fusion-character-runtime-1' if self.character_runtime else None,
                    'characterRequests': visible, 'characterAccepted': accepted}

            def display_string(self, value):
                # Some Python 2 Chinese localizations hand Text a legacy byte
                # string (for example a character's already-substituted name).
                # Ren'Py decodes those as UTF-8 with replacement, losing the text
                # before font fallback can see it. Normalize only this display
                # value, with strict decoding/roundtrip; never change game data.
                if type(value) is not type(b'') or len(value)>32768:return value
                language=getattr(renpy.game.preferences,'language',None)
                if not isinstance(language,string_type) or language.lower().replace('-','_') not in ('chinese','schinese','simplified_chinese','simplified','zh','zh_cn','zh_hans'):return value
                try:value.decode('utf8');return value
                except UnicodeError:pass
                try:
                    try:
                        decoded=value.decode('gb18030');roundtrip=decoded.encode('gb18030')
                    except LookupError:
                        # Older Windows Ren'Py bundles omit CJK Python codecs.
                        # Windows provides strict GB18030 conversion without
                        # installing anything into the game's Python runtime.
                        if os.name!='nt':return value
                        import ctypes
                        api=ctypes.windll.kernel32
                        decode=api.MultiByteToWideChar
                        decode.argtypes=[ctypes.c_uint,ctypes.c_ulong,ctypes.c_char_p,ctypes.c_int,ctypes.c_wchar_p,ctypes.c_int]
                        decode.restype=ctypes.c_int
                        count=decode(54936,8,value,len(value),None,0)
                        if count<=0:return value
                        buffer=ctypes.create_unicode_buffer(count)
                        if decode(54936,8,value,len(value),buffer,count)!=count:return value
                        decoded=buffer[:count]
                        encode=api.WideCharToMultiByte
                        encode.argtypes=[ctypes.c_uint,ctypes.c_ulong,ctypes.c_wchar_p,ctypes.c_int,ctypes.c_char_p,ctypes.c_int,ctypes.c_void_p,ctypes.c_void_p]
                        encode.restype=ctypes.c_int
                        length=encode(54936,0,decoded,len(decoded),None,0,None,None)
                        if length<=0:return value
                        target=ctypes.create_string_buffer(length)
                        if encode(54936,0,decoded,len(decoded),target,length,None,None)!=length:return value
                        roundtrip=target.raw
                    if roundtrip==value and any(0x3400<=ord(c)<=0x9fff or 0x20000<=ord(c)<=0x323af for c in decoded):return decoded
                except Exception:pass
                return value

            def layout_only(self, displayable):
                # Games use fully transparent Text as a spacer behind image UI.
                # Translating that invisible string changes its height and moves
                # neighbouring sliders. Visible outlined text is still eligible.
                try:
                    color = displayable.style.color
                    if color is None or len(color) < 4 or color[3] != 0:
                        return False
                    for outline in displayable.style.outlines or ():
                        if outline[1] is not None and outline[1][3] != 0:
                            return False
                    return True
                except Exception:
                    return False

            def set_text(self, displayable, text, scope=None, substitute=False, update=True):
                if getattr(self, 'drawing_picture', False):
                    return self.original_set_text(displayable, text, scope, substitute, update)
                if (isinstance(displayable, renpy.display.behavior.Input) and getattr(displayable, 'editable', False)
                    and getattr(displayable, 'shown', False) and getattr(displayable, 'value', None) is None):
                    self.edited_inputs[displayable] = True
                if isinstance(displayable, renpy.display.behavior.Input) or getattr(displayable, 'tokenized', False) or getattr(displayable, 'locked', False) or self.layout_only(displayable):
                    self.scopes.pop(displayable, None)
                    self.pretranslated.pop(displayable, None)
                    self.dependencies.pop(displayable, None)
                    return self.original_set_text(displayable, text, scope, substitute, update)
                what = scope.get('what') if isinstance(scope, dict) else None
                item = text[0] if isinstance(text, list) and len(text) == 1 else text
                if isinstance(what, string_type) and self.valid(what) and isinstance(item, string_type) and item and what.startswith(item) and item != scope.get('who'):
                    if self.say_widgets.get(displayable) != what: self.slow_pages.pop(displayable, None)
                    self.say_widgets[displayable] = what
                else:
                    self.opening_widgets.pop(displayable, None)
                    self.say_widgets.pop(displayable, None)
                    self.slow_pages.pop(displayable, None)
                who = scope.get('who') if isinstance(scope, dict) and 'what' in scope else None
                if isinstance(who, string_type) and who and scope.get('what') != who and (text == who or text == [who]):
                    self.speaker_widgets[displayable] = True
                else:
                    self.speaker_widgets.pop(displayable, None)
                text=[self.display_string(value) for value in text] if isinstance(text,list) else self.display_string(text)
                values = text if isinstance(text, list) else [text]
                decorated = [v for v in values if self.valid(v) and '[' in v and
                             any(self.display_argument(c) for c in self.text_codes(v))]
                if decorated:
                    self.decorated_dialogue[displayable] = True
                    converted = [self.contextual_say(v) if v in decorated else v for v in values]
                    text = converted if isinstance(text, list) else converted[0]
                else:
                    self.decorated_dialogue.pop(displayable, None)
                result = self.original_set_text(displayable, text, scope, substitute, update)
                if update:
                    original = list(displayable.text)
                    source = text if isinstance(text, list) else [text]
                    keys = set(t for t in source + original if self.valid(t))
                    self.scopes[displayable] = (original, keys)
                return result

            def tags(self, displayable, tokens):
                if getattr(self, 'drawing_picture', False) or isinstance(displayable, renpy.display.behavior.Input) or self.layout_only(displayable):
                    return self.original_tags(tokens) if self.tags_static else self.original_tags(displayable, tokens)
                keys = set(self.dependencies.get(displayable, self.scopes.get(displayable, (None, set()))[1]))
                prepared = self.pretranslated.get(displayable, set())
                contextual = self.decorated_dialogue.get(displayable)
                if not contextual:
                    try:
                        widget = renpy.display.screen.get_widget('say', 'what')
                        node = renpy.game.script.namemap.get(renpy.game.context().current)
                        raw = getattr(node, 'what', None)
                        contextual = displayable is widget and self.valid(raw) and '[' in raw and any(
                            self.display_argument(c) for c in self.text_codes(raw))
                    except Exception:
                        pass
                output = []
                with self.lock:
                    for kind, value in tokens:
                        if displayable not in self.say_widgets and not contextual and kind == renpy.text.text.TEXT and self.valid(value) and value not in prepared:
                            keys.add(value)
                            if self.enabled:
                                original = value
                                value = self.resolve(value, keys)
                                if original not in self.cache and original not in self.startup_exact and original not in self.resolved:
                                    if len(self.pending) < 512: self.pending[original] = True
                        output.append((kind, value))
                self.dependencies[displayable] = keys
                return self.original_tags(output) if self.tags_static else self.original_tags(displayable, output)

            def open_font_stream(self, filename):
                # Ren'Py strips a leading slash on game assets. ntpath.isabs
                # also accepts /gui/... and would look on the current drive.
                if os.name == 'nt' and filename.startswith('/') and not filename.startswith('//'):
                    relative=filename[1:]
                    if not relative or ':' in relative or '\\' in relative or '..' in relative.split('/'):
                        raise ValueError('invalid font asset')
                    filename=relative
                if os.path.isabs(filename):
                    return open(filename,'rb')
                try:return renpy.loader.load(filename,directory="fonts")
                except TypeError:return renpy.loader.load(filename)

            def font_map(self, name):
                # Read only the small Unicode cmap table, including fonts inside
                # game archives and TTC face indices. No font/style is rewritten.
                if name in self.font_maps:return self.font_maps[name]
                retry=getattr(self, 'font_retry_at', {})
                if retry.get(name,0)>time.time():return None
                result=None;stream=None
                try:
                    index=0;filename=name
                    if '@' in filename:
                        face,filename=filename.split('@',1);index=int(face)
                    stream=self.open_font_stream(filename)
                    def read_at(offset,length):
                        if offset<0 or length<0 or length>4194304:raise ValueError('font table bounds')
                        stream.seek(offset);value=stream.read(length)
                        if len(value)!=length:raise ValueError('short font table')
                        return value
                    header=read_at(0,12);base=0
                    if header[:4]==b'ttcf':
                        faces=struct.unpack_from('>I',header,8)[0]
                        if index<0 or index>=faces or faces>256:raise ValueError('font face bounds')
                        base=struct.unpack('>I',read_at(12+4*index,4))[0]
                        header=read_at(base,12)
                    count=struct.unpack_from('>H',header,4)[0]
                    if count>256:raise ValueError('font directory bounds')
                    tables=read_at(base+12,count*16);cmap=None
                    for pos in range(0,len(tables),16):
                        if tables[pos:pos+4]==b'cmap':
                            offset,length=struct.unpack_from('>II',tables,pos+8);cmap=read_at(offset,length);break
                    if cmap is None:raise ValueError('missing cmap')
                    count=struct.unpack_from('>H',cmap,2)[0]
                    if count>256:raise ValueError('cmap directory bounds')
                    result=[]
                    for pos in range(4,4+count*8,8):
                        platform,encoding,offset=struct.unpack_from('>HHI',cmap,pos)
                        if not (platform==0 or platform==3 and encoding in (1,10)):continue
                        fmt=struct.unpack_from('>H',cmap,offset)[0]
                        if fmt not in (4,12):continue
                        length=struct.unpack_from('>H' if fmt==4 else '>I',cmap,offset+(2 if fmt==4 else 4))[0]
                        table=cmap[offset:offset+length]
                        if len(table)!=length:raise ValueError('short cmap')
                        result.append((fmt,table))
                    if not result:result=None
                except Exception:result=None
                finally:
                    if stream is not None:
                        try:stream.close()
                        except Exception:pass
                if len(self.font_maps)>=64:self.font_maps.clear()
                if result is not None:
                    self.font_maps[name]=result
                    retry.pop(name,None)
                else:
                    if len(retry)>=64:retry.clear()
                    retry[name]=time.time()+1.0
                return result

            def has_glyph(self, segment, character, fallback=False, font=None):
                name=font or (self.font if fallback else segment.font)
                if not isinstance(name,string_type):return None
                bold,italic=segment.bold,segment.italic
                name,bold,italic=config.font_replacement_map.get((name,bold,italic),(name,bold,italic))
                image_font=renpy.text.font.image_fonts.get((name,segment.size,bold,italic))
                if image_font is not None:return character in image_font.chars
                key=(name,ord(character))
                if key not in self.glyph_maps:
                    if len(self.glyph_maps)>=32768:self.glyph_maps.clear()
                    present=self.font_has_glyph(name,character)
                    if present is None:return None
                    self.glyph_maps[key]=present
                return self.glyph_maps[key]

            def font_has_glyph(self, name, character):
                index=self.font_glyph_index(name,character)
                return None if index is None else bool(index)

            def font_glyph_index(self, name, character):
                tables=self.font_map(name)
                if tables is None:return None
                code=ord(character)
                try:
                    for fmt,table in tables:
                        if fmt==12:
                            lo=0;hi=struct.unpack_from('>I',table,12)[0]
                            if 16+hi*12>len(table):continue
                            while lo<hi:
                                mid=(lo+hi)//2;start,end,glyph=struct.unpack_from('>III',table,16+mid*12)
                                if code<start:hi=mid
                                elif code>end:lo=mid+1
                                else:
                                    if glyph+code-start!=0:return glyph+code-start
                                    break
                        elif code<=65535:
                            count=struct.unpack_from('>H',table,6)[0]//2
                            for i in range(count):
                                end=struct.unpack_from('>H',table,14+2*i)[0]
                                if code>end:continue
                                start=struct.unpack_from('>H',table,16+2*count+2*i)[0]
                                if code<start:break
                                delta=struct.unpack_from('>h',table,16+4*count+2*i)[0]
                                address=16+6*count+2*i;offset=struct.unpack_from('>H',table,address)[0]
                                if not offset:
                                    if (code+delta)&65535!=0:return (code+delta)&65535
                                    break
                                glyph=struct.unpack_from('>H',table,address+offset+2*(code-start))[0]
                                if glyph!=0 and (glyph+delta)&65535!=0:return (glyph+delta)&65535
                                break
                except Exception:return None
                return False

            def ink_height(self, name, letter):
                if not isinstance(name,string_type):return None
                key=(name,letter)
                if key in self.ink_heights:return self.ink_heights[key]
                ratio=None;stream=None
                try:
                    glyph=self.font_glyph_index(name,letter)
                    if not glyph:return None
                    index=0;filename=name
                    if '@' in filename:
                        face,filename=filename.split('@',1);index=int(face)
                    stream=self.open_font_stream(filename)
                    def at(off,n):
                        if off<0 or n<0 or n>8192:raise ValueError('font bounds')
                        stream.seek(off);b=stream.read(n)
                        if len(b)!=n:raise ValueError('font truncated')
                        return b
                    head=at(0,12);base=0
                    if head[:4]==b'ttcf':
                        if not 0<=index<min(256,struct.unpack_from('>I',head,8)[0]):raise ValueError('font face')
                        base=struct.unpack('>I',at(12+4*index,4))[0];head=at(base,12)
                    n=struct.unpack_from('>H',head,4)[0]
                    if not 0<n<=256:raise ValueError('font directory')
                    tables={}
                    for i in range(n):
                        t,_,off,length=struct.unpack('>4sIII',at(base+12+16*i,16));tables[t]=(off,length)
                    def table(tag,off,n):
                        start,length=tables[tag]
                        if off<0 or off+n>length:raise ValueError('font table')
                        return at(start+off,n)
                    units=struct.unpack('>H',table(b'head',18,2))[0]
                    fmt=struct.unpack('>h',table(b'head',50,2))[0]
                    if fmt==0:start,end=[x*2 for x in struct.unpack('>HH',table(b'loca',glyph*2,4))]
                    elif fmt==1:start,end=struct.unpack('>II',table(b'loca',glyph*4,8))
                    else:raise ValueError('font index')
                    if end-start>=10 and units:
                        _,_,low,_,high=struct.unpack('>hhhhh',table(b'glyf',start,10))
                        height=float(high-low)/units
                        if 0.05<height<1.8:ratio=height
                except Exception:pass
                finally:
                    if stream is not None:stream.close()
                if len(self.ink_heights)>=256:self.ink_heights.clear()
                self.ink_heights[key]=ratio
                return ratio

            def font_sample(self, text):
                # Choose from the whole final line, independently of its reveal cursor.
                kana = hangul = cyrillic = letters = False
                for char in re.sub(r'\{[^{}]*\}', '', text):
                    point = ord(char)
                    if 0x3400 <= point <= 0x9fff or 0xf900 <= point <= 0xfaff: return u'\u4e2d'
                    kana |= 0x3040 <= point <= 0x30ff or 0xff66 <= point <= 0xff9f
                    hangul |= 0x1100 <= point <= 0x11ff or 0x3130 <= point <= 0x318f or 0xac00 <= point <= 0xd7af
                    cyrillic |= 0x0400 <= point <= 0x052f
                    letters |= char.isalnum()
                return u'\u3042' if kana else u'\ud55c' if hangul else u'\u041d' if cyrillic else 'H' if letters else None

            def scaled_segment(self, original, selected, value):
                percent=getattr(self,'size_percent',0)
                if not self.enabled and not getattr(self,'independent_font',False):return selected
                scale=percent/100.0 if percent else 1.0
                if not percent and original.font!=selected.font:
                    cap=self.ink_height(original.font,'H')
                    if cap is not None and cap<0.60:
                        probe = getattr(self, 'layout_probe', None) or self.font_sample(value)
                        if probe:
                            # All fallback runs in the line use the face that can draw its sample.
                            faces = ([self.custom_font] if getattr(self, 'custom_font', None) else []) + list(getattr(self, 'fallback_fonts', ()) or ())
                            for face in faces + [selected.font]:
                                ink = self.ink_height(face, probe)
                                if ink:
                                    scale = min(1.0, 1.10*cap/ink)
                                    break
                if scale!=1.0 and getattr(original,'size',0)>0:
                    if selected is original:selected=renpy.text.text.TextSegment(original)
                    selected.size=max(1,int(round(original.size*scale)))
                return selected

            def subsegment(self, segment, text):
                # Local glyph fallback only. Never assign style.font or style.size:
                # Ren'Py shares styles between unrelated controls, including menu buttons.
                for original, value in self.original_subsegment(segment, text):
                    if (self.enabled or getattr(self, 'independent_font', False)) and self.custom_font:
                        # Clone only this render segment. Styles, saves, font size,
                        # bold/italic and the game's reusable segment stay intact.
                        # Keep icon/unsupported glyph runs in their original face.
                        start = 0
                        while start < len(value):
                            use_custom = self.has_glyph(original, value[start], font=self.custom_font) is True
                            end = start + 1
                            while end < len(value) and (self.has_glyph(original, value[end], font=self.custom_font) is True) == use_custom:
                                end += 1
                            selected = original
                            if use_custom:
                                selected = renpy.text.text.TextSegment(original)
                                selected.font = self.custom_font
                            yield self.scaled_segment(original,selected,value[start:end]), value[start:end]
                            start = end
                        continue
                    if not self.glyph_fallback or not self.fallback_fonts:
                        yield self.scaled_segment(original,original,value), value
                        continue
                    def fallback_font(c):
                        n = ord(c)
                        # Preserve the original font when supported or coverage is
                        # unknown; fallback only for a confirmed missing glyph.
                        try:
                            if n < 32 or c.isspace() or self.has_glyph(original,c) is not False:
                                return None
                            for candidate in self.fallback_fonts:
                                if self.has_glyph(original,c,font=candidate) is True:
                                    return candidate
                        except Exception:pass
                        return None
                    start = 0
                    while start < len(value):
                        fallback = fallback_font(value[start])
                        end = start + 1
                        while end < len(value) and fallback_font(value[end]) == fallback:
                            end += 1
                        selected = original
                        if fallback:
                            selected = renpy.text.text.TextSegment(original)
                            selected.font = fallback
                        yield self.scaled_segment(original,selected,value[start:end]), value[start:end]
                        start = end

            def cursor_visible(self, mouse):
                if hasattr(mouse, 'get_visible'): return bool(mouse.get_visible())
                # pygame_sdl2 shipped with Ren'Py lacks pygame's get_visible.
                # Query the SDL already loaded by this game; -1 never changes it.
                if self.cursor_query is None:
                    self.cursor_query = False
                    if os.name == 'nt':
                        import ctypes
                        module = ctypes.windll.kernel32.GetModuleHandleW
                        module.argtypes = [ctypes.c_wchar_p]
                        module.restype = ctypes.c_void_p
                        for name in ('librenpython.dll', 'SDL2.dll', 'libSDL2.dll'):
                            handle = module(name)
                            if not handle: continue
                            try:
                                query = ctypes.CDLL(name, handle=handle).SDL_ShowCursor
                                query.argtypes = [ctypes.c_int]
                                query.restype = ctypes.c_int
                                self.cursor_query = query
                                self.cursor_query_source = 'loaded-sdl'
                                break
                            except (AttributeError, OSError): pass
                        if not self.cursor_query:
                            # Older bundled SDL builds do not export the query.
                            # Read Windows' cursor state; never alter ShowCursor's
                            # counter. Recovery below still requires game focus.
                            class Point(ctypes.Structure):
                                _fields_ = [('x', ctypes.c_long), ('y', ctypes.c_long)]
                            class CursorInfo(ctypes.Structure):
                                _fields_ = [('size', ctypes.c_uint), ('flags', ctypes.c_uint),
                                            ('cursor', ctypes.c_void_p), ('position', Point)]
                            get_info = ctypes.windll.user32.GetCursorInfo
                            get_info.argtypes = [ctypes.POINTER(CursorInfo)]
                            get_info.restype = ctypes.c_int
                            def system_cursor_query(ignored):
                                info = CursorInfo()
                                info.size = ctypes.sizeof(CursorInfo)
                                if not get_info(ctypes.byref(info)) or info.flags & 2: return -1
                                return 1 if info.flags & 1 else 0
                            self.cursor_query = system_cursor_query
                            self.cursor_query_source = 'windows'
                if self.cursor_query:
                    result = self.cursor_query(-1)
                    if result in (0, 1): return bool(result)
                return None

            def record_cursor(self, state):
                if state == self.cursor_state: return
                self.cursor_state = state
                self.cursor_history.append(state)
                self.cursor_history = self.cursor_history[-24:]
                path = environment_path('FUSION_RENPY_CURSOR_LOG')
                if path:
                    with open(path, 'wb') as stream:
                        stream.write(json.dumps({'current': state, 'recentStates': self.cursor_history}).encode('ascii'))

            def cursor_health(self):
                now = time.time()
                if now < self.cursor_next: return
                self.cursor_next = now + 1.0
                try:
                    interface = renpy.game.interface
                    mouse = renpy.display.core.pygame.mouse
                    intended = bool(interface.is_mouse_visible())
                    focused = bool(mouse.get_focused())
                    visible = self.cursor_visible(mouse)
                    recent = 0 <= renpy.display.core.get_time() - interface.mouse_event_time < 2
                    ordinary = config.mouse_displayable is None
                    # Repair only a stale system-cursor cache. Respect cutscenes,
                    # gamepad hiding, idle hiding and software cursors. The engine
                    # restores its own hardware cursor image when one is configured.
                    if intended and focused and recent and ordinary and interface.old_mouse is not False and visible is False:
                        interface.old_mouse = None
                        interface.update_mouse(None)
                        self.cursor_repairs += 1
                        visible = self.cursor_visible(mouse)
                    state = {'intended': intended, 'focused': focused, 'visible': visible,
                             'visibilitySource': self.cursor_query_source,
                             'recentMouse': recent, 'systemCursor': ordinary,
                             'fullscreen': bool(renpy.game.preferences.fullscreen), 'repairs': self.cursor_repairs,
                             'gameVisible': bool(getattr(renpy.store, 'mouse_visible', True)),
                             'interactionVisible': bool(getattr(interface, 'show_mouse', True)),
                             'video': bool(getattr(renpy.display.video, 'fullscreen', False)),
                             'lessMouse': bool(getattr(renpy.game, 'less_mouse', False))}
                    self.record_cursor(state)
                except Exception as error:
                    try: self.record_cursor({'error': type(error).__name__})
                    except Exception: pass

            def periodic(self):
                self.pump_font_preferences()
                self.refresh_loaded_catalog()
                try:
                    widget = renpy.display.screen.get_widget('say', 'what')
                    self.current_say = self.say_widgets.get(widget, '') if widget is not None else ''
                except (AttributeError, TypeError):
                    pass
                group = self.inspect_choices() if self.enabled else None
                with self.lock:
                    self.choice_group = group if self.enabled else None
                latest_language = getattr(renpy.game.preferences, 'language', None)
                if latest_language != self.active_text_language:
                    with self.lock:
                        self.active_text_language = latest_language
                        self.collect_catalog()
                        self.epoch += 1
                        self.ahead = []
                        self.last_current = None
                        self.refresh_all = True
                self.advance_catalog()
                if self.enabled:
                    self.cursor_health()
                if self.previous_periodic is not None:
                    self.previous_periodic()
                self.update_character_runtime()
                current = getattr(renpy.game.context(), 'current', None)
                if self.enabled and self.catalog_marked and current != self.last_current:
                    self.last_current = current
                    root = renpy.game.script.namemap.get(current)
                    texts = self.route_texts(root)
                    with self.lock: self.ahead = texts
                with self.lock:
                    changed, all_text = self.changed, self.refresh_all
                    self.changed, self.refresh_all = set(), False
                for displayable, source in list(self.slow_pages.items()):
                    if getattr(displayable, 'slow', None) is False:
                        self.slow_pages.pop(displayable, None)
                        if source in self.cache or source in self.startup_exact:
                            renpy.display.render.redraw(displayable, 0)
                if not changed and not all_text:
                    return
                if all_text:
                    for button in list(getattr(self, 'picture_buttons', {})):
                        renpy.display.render.redraw(button, 0)
                for displayable, entry in list(self.scopes.items()):
                    if self.enabled and displayable in self.slow_pages: continue
                    if all_text or entry[1].intersection(changed):
                        self.refresh_text(displayable, entry[0], entry[1])
                for displayable, keys in list(self.dependencies.items()):
                    if self.enabled and displayable in self.slow_pages: continue
                    if all_text or keys.intersection(changed):
                        displayable.dirty = True
                        displayable.kill_layout()
                        renpy.display.render.redraw(displayable, 0)

            def cancel_font_request(self, job, message):
                with self.lock:
                    if job is None or job.get('result') is not None:
                        return
                    job['cancelled'] = True
                    job['error'] = message
                    if self.font_pending is job:
                        self.font_pending = None
                    job['done'].set()

            def font_request_current(self, job):
                if (job['cancelled'] or self.font_pending is not job or not self.connected
                    or job['connection'] != self.font_connection):
                    return False
                try:
                    return self.font_peer_check is not None and self.font_peer_check()
                except Exception:
                    return False

            def request_font_preferences(self, request):
                # The pipe worker never touches the renderer's font/glyph caches.
                with self.lock:
                    if not self.connected or self.font_peer_check is None or not self.font_peer_check():
                        raise Exception('Font connection unavailable')
                    if self.font_pending is not None:
                        raise Exception('A font request is already pending')
                    job = {'request': dict(request), 'connection': self.font_connection,
                        'done': threading.Event(),
                        'cancelled': False, 'processing': False, 'result': None, 'error': None}
                    self.font_pending = job
                while not job['done'].wait(0.05):
                    with self.lock:
                        if not self.font_request_current(job):
                            self.cancel_font_request(job, 'Font request expired or connection closed')
                if job['error'] is not None:
                    raise Exception(job['error'])
                return job['result']

            def load_custom_font(self, selected):
                # These named arguments match the shipped Ren'Py 7/8 font.py
                # APIs (9, 12 and 13 parameters); unknown variants fail closed.
                loader = renpy.text.font.get_font
                code = getattr(loader, '__code__', getattr(loader, 'func_code', None))
                if code is None:
                    raise Exception('RenPy font loader signature unavailable')
                names = code.co_varnames[:code.co_argcount]
                values = {'fn': selected, 'size': 24, 'bold': False, 'italics': False,
                    'outline': 0, 'antialias': True, 'vertical': False, 'hinting': True,
                    'scale': 1.0, 'shaper': 'freetype', 'instance': None, 'axis': None, 'features': None}
                if not names or names[0] != 'fn' or any(name not in values for name in names):
                    raise Exception('Unsupported RenPy font loader signature')
                face = loader(**dict((name, values[name]) for name in names))
                if face is None or not callable(getattr(face, 'glyphs', None)):
                    raise Exception('RenPy did not load a usable font face')
                # Newer text renderers pass the bidi embedding level to the
                # native face. Probe it the same way this game lays out text.
                segment = getattr(renpy.text.text, 'TextSegment', None)
                method = getattr(segment, 'glyphs', None)
                method = getattr(method, 'im_func', method)
                layout_code = getattr(method, '__code__', getattr(method, 'func_code', None))
                sample = u'A\u0410\u4e2d'
                if layout_code is not None and 'level' in layout_code.co_varnames[:layout_code.co_argcount]:
                    face.glyphs(sample, 0)
                else:
                    face.glyphs(sample)

            def pump_font_preferences(self):
                # Called only by Ren'Py's periodic main-thread callback. Load
                # first; commit only if the requesting connection still exists.
                with self.lock:
                    job = self.font_pending
                    if job is None or job['processing']:
                        return
                    if not self.font_request_current(job):
                        self.cancel_font_request(job, 'Font request expired or connection closed')
                        return
                    job['processing'] = True
                try:
                    request = job['request']
                    mode = request.get('mode')
                    if mode not in ('default', 'custom'):
                        raise Exception('Invalid font mode')
                    selected = None
                    if mode == 'custom':
                        selected = request.get('path', '').replace('\\', '/')
                        if not selected or not os.path.isabs(selected) or not os.path.isfile(selected):
                            raise Exception('Font file unavailable')
                        if os.path.getsize(selected) <= 0 or os.path.getsize(selected) > 33554432:
                            raise Exception('Font file exceeds size limit')
                        with open(selected, 'rb') as font_file:
                            if font_file.read(4) not in (b'\x00\x01\x00\x00', b'OTTO', b'ttcf', b'true'):
                                raise Exception('Unsupported font file')
                        self.load_custom_font(selected)
                    with self.lock:
                        if not self.font_request_current(job):
                            self.cancel_font_request(job, 'Font request expired or connection closed')
                            return
                        self.custom_font = selected
                        self.size_percent = int(request.get('sizePercent',self.size_percent))
                        self.independent_font = request.get('independent') is True
                        self.glyph_maps.clear()
                        if self.enabled or self.independent_font:
                            self.refresh_all = True
                        job['result'] = {'accepted': True, 'mode': mode, 'enabled': self.enabled,
                            'independent': self.independent_font, 'fontLoaded': selected is not None,
                            'writebackPending': self.enabled or self.independent_font,
                            'restorePending': (self.enabled or self.independent_font) and mode == 'default', 'restartRequired': False}
                        self.font_pending = None
                        job['done'].set()
                except Exception as error:
                    self.cancel_font_request(job, 'Font load failed: ' + type(error).__name__)

            def command(self, request):
                if request.get('op') == 'fontPreferences':
                    return self.request_font_preferences(request)
                if request.get('op', '').startswith('data') or request.get('op') in ('lifecycleState','prepareRestart'):
                    data = getattr(renpy, '_fusion_data', None)
                    if data is None:raise Exception('此游戏的修改数据尚未适配，游戏和翻译可继续使用。')
                    return data.request(request)
                with self.lock:
                    op = request.get('op')
                    if op in ('translationPrepare', 'translationDisable'):
                        self.menu_labels.clear(); self.menu_seen.clear(); self.menu_hits = []
                        self.picture_labels = {}
                        self.choice_group = None
                    if op in ('translationEnable','translationPoll') and isinstance(request.get('pictureLabels'),dict) and request.get('epoch',self.epoch) == self.epoch:
                        self.picture_labels = dict((k,v) for k,v in list(request['pictureLabels'].items())[:24]
                            if isinstance(k,string_type) and isinstance(v,string_type) and 0 < len(v) <= 8 and not any(c in v for c in '{}[]\r\n'))
                        self.refresh_all = True
                    if op in ('translationEnable', 'translationPoll') and isinstance(request.get('menuLabels'), dict) and request.get('epoch', self.epoch) == self.epoch:
                        self.menu_labels = dict((k, v) for k, v in list(request['menuLabels'].items())[:96]
                            if isinstance(k, string_type) and 0 < len(k) <= 48 and isinstance(v, string_type) and 0 < len(v) <= 64)
                        self.menu_seen.clear(); self.menu_hits = []
                        self.refresh_all = True
                    if op in ('translationEnable', 'translationPoll') and 'openingHealthy' in request:
                        self.opening_keep = request.get('openingKeep', '')
                        self.opening_policy = bool(request['openingHealthy']) if request.get('liveFill', True) else None
                        self.opening_until = self.opening_clock() + 1.2
                    if op == 'translationPrepare':
                        self.opening_policy = None
                        self.reset_desktop_lookup()
                        self.desktop_lookup = request.get('desktopExactLookup') is True
                        self.fragment_samples = {}
                        self.opening_widgets = weakref.WeakKeyDictionary()
                        self.opening_active = None
                        self.opening_keys.clear()
                        self.opening_used.clear()
                        self.character_runtime = request.get('characterRuntimeContract') == 'fusion-character-runtime-1'
                        self.character_runtime_row = None
                        self.character_runtime_displayable = None
                        self.character_runtime_facts = {}
                        roles_requested = request.get('speakerAttributionContract') == 'renpy-ast-speaker-v1'
                        newly_requested_roles = roles_requested and not getattr(self, 'dialogue_roles_requested', False)
                        self.dialogue_roles_requested = roles_requested
                        characters_requested = request.get('characterBindingContract') == 'fusion-character-bindings-1'
                        newly_requested_characters = characters_requested and not getattr(self, 'character_bindings_requested', False)
                        self.character_bindings_requested = characters_requested
                        if not self.catalog_requested or newly_requested_roles or newly_requested_characters:
                            self.catalog_requested = True
                            self.collect_catalog()
                        preserve = self.startup_loaded and request.get('preserveStartup') is True
                        self.startup_loaded = False
                        self.preparing = True
                        self.staged_cache.clear()
                        self.cache.clear()
                        if not preserve:
                            self.enabled = False
                            self.startup_exact.clear()
                        self.epoch += 1
                        self.patterns.clear()
                        self.resolved.clear()
                        self.pending.clear()
                        mode = request.get('sourceLanguage', 'Auto')
                        if mode not in ('Auto','English','Japanese','SimplifiedChinese','Korean','Mixed'): mode = 'Auto'
                        selected = set(request.get('catalogSourceLocales') or ())
                        if mode != self.source_language or selected != getattr(self, 'catalog_source_locales', set()):
                            self.catalog_source_locales = selected
                            self.source_language = mode
                            self.collect_catalog()
                        self.ahead = []
                        self.last_current = None
                        self.refresh_all = True
                        return {'epoch': self.epoch, 'liveScriptLookahead': True, 'characterRuntimeContract': 'fusion-character-runtime-1' if self.character_runtime else None}
                    if op == 'translationEnable':
                        if not self.catalog_requested:
                            self.catalog_requested = True
                            self.collect_catalog()
                        if self.preparing:
                            self.cache = self.staged_cache
                            self.staged_cache = {}
                            self.preparing = False
                            self.patterns.clear()
                            self.resolved.clear()
                            for source in self.cache:
                                self.register_template(source)
                        self.enabled = True
                        self.refresh_all = True
                        self.ready.set()
                        return {'epoch': self.epoch}
                    if op == 'translationDisable':
                        self.opening_keys.clear()
                        self.opening_used.clear()
                        self.opening_active = None
                        self.opening_policy = None
                        self.enabled = False
                        self.character_runtime = False
                        self.character_runtime_row = None
                        self.character_runtime_displayable = None
                        self.character_runtime_facts = {}
                        self.epoch += 1
                        self.startup_loaded = False
                        self.startup_exact.clear()
                        self.preparing = False
                        self.staged_cache.clear()
                        self.ready.set()
                        self.pending.clear()
                        self.refresh_all = True
                        return {'epoch': self.epoch, 'revealReport': self.take_reveal_report()}
                    if op == 'translationCatalog':
                        if getattr(self, 'dialogue_roles_requested', False) and not self.dialogue_roles_ready:
                            # New role-aware hosts wait for attribution before
                            # dispatching early story pages. Legacy hosts and
                            # unaffected targets retain their existing paging.
                            response = {'texts': [], 'next': 0, 'total': len(self.catalog) if request.get('bulkContexts') else 0, 'scanning': True, 'skipped': 0,
                                'epoch': self.epoch, 'catalogComplete': False, 'catalogErrorCount': self.catalog_error_count}
                            response['scanWork'] = getattr(self, 'catalog_work', 0)
                            response.update(self.context_fields([]))
                            return response
                        wide = request.get('bulkContexts') is True
                        offset = max(0, min(len(self.catalog), int(request.get('cursor', 0))))
                        texts, size = [], 0
                        context = self.context_fields([])
                        roles = context['dialogueContexts']
                        bindings = context.get('characterBindings', [])
                        role_bytes = binding_bytes = 0
                        clock = getattr(time, 'perf_counter', getattr(time, 'clock', time.time))
                        page_deadline = clock() + 0.002
                        need_roles = getattr(self, 'dialogue_roles_requested', False)
                        known_bindings = self.character_bindings if getattr(self, 'character_bindings_requested', False) else {}
                        limit = 256 if wide and (need_roles or known_bindings) else 512
                        if 'maxRows' in request:
                            limit = max(1, min(limit, int(request['maxRows'])))
                        for text in self.catalog[offset:offset + limit]:
                            if texts and len(texts) % 8 == 0 and clock() >= page_deadline: break
                            cost = len(json.dumps(text, ensure_ascii=True))
                            if text in self.catalog_data_origins:
                                cost += len(json.dumps(self.catalog_data_origins[text], ensure_ascii=True)) + 12
                            if texts and size + cost > 42000: break
                            if not need_roles and text not in known_bindings:
                                texts.append(text)
                                size += cost
                                continue
                            metadata = self.context_fields([text])
                            role = metadata['dialogueContexts']
                            binding = metadata.get('characterBindings', [])
                            role_cost = len(json.dumps(role[0], ensure_ascii=True)) if role else 0
                            binding_cost = len(json.dumps(binding[0], ensure_ascii=True)) if binding else 0
                            if role and (len(roles) >= (128 if wide else 8) or role_bytes + role_cost > (36000 if wide else 12000)):
                                if getattr(self, 'dialogue_roles_requested', False): break
                                role = []
                            if binding and (len(bindings) >= 64 or binding_bytes + binding_cost > 24000): break
                            if role:
                                roles.extend(role)
                                role_bytes += role_cost
                            if binding:
                                bindings.extend(binding)
                                binding_bytes += binding_cost
                            texts.append(text)
                            size += cost
                        response = {'texts': texts, 'next': offset + len(texts), 'total': len(self.catalog), 'scanning': self.catalog_iter is not None, 'skipped': self.catalog_skipped, 'sourceLanguage': self.source_language, 'skippedByLanguage': len(self.language_excluded), 'epoch': self.epoch, 'activeSourceTexts': [text for text in texts if text in self.catalog_active_sources]}
                        response.update({'scanWork': getattr(self, 'catalog_work', 0),
                            'catalogComplete': self.catalog_finished and self.catalog_error_count == 0,
                            'catalogErrorCount': self.catalog_error_count, 'catalogErrors': list(self.catalog_errors)})
                        response['dataCandidates'] = [[i] + self.catalog_data_origins[text] for i, text in enumerate(texts) if text in self.catalog_data_origins]
                        response.update({'nameOriginContract': 'fusion-display-names-1', 'nameOriginEngine': 'renpy',
                            'nameOrigins': [self.catalog_name_origins[text] for text in texts if text in self.catalog_name_origins]})
                        response.update(context if need_roles else self.context_fields(texts))
                        if wide: response['bulkContexts'] = True
                        return response
                    if op == 'translationPoll':
                        role = self.character_runtime_poll(request)
                        texts = list(self.pending.keys())[:128]
                        if self.current_say in self.pending:
                            texts = [self.current_say] + [t for t in texts if t != self.current_say][:127]
                        for text in texts:
                            self.pending.pop(text, None)
                        response = {'bulkCatalogPages': True, 'desktopCandidates': self.desktop_poll(request), 'revealReport': self.take_reveal_report(), 'sourcePaths': {t: ('renpy.say' if t == self.current_say else 'renpy.tokenize') for t in texts}, 'epoch': self.epoch, 'texts': texts, 'currentMessage': self.current_say, 'ahead': self.ahead, 'activeTextLanguage': self.locale_language(self.active_text_language)}
                        if self.enabled and self.choice_group:
                            response['choiceGroup'] = self.choice_group
                        response['menuHits'], self.menu_hits = self.menu_hits, []
                        response['observedDisplay'] = list(self.display_observations)
                        self.display_observations.clear()
                        response.update(self.context_fields(texts + self.ahead))
                        response.update(role)
                        return response
                    if op == 'translationApply':
                        if request.get('epoch') != self.epoch:
                            return {'stale': True}
                        count = 0
                        accepted_pairs = []
                        for pair in request.get('entries', [])[:128]:
                            if not isinstance(pair, dict): continue
                            source, text = pair.get('source'), pair.get('text')
                            if self.valid(source) and self.valid_pair(source, text):
                                if request.get('prime') and request.get('exactOnly') and not self.preparing:
                                    self.startup_exact[source] = text
                                    self.forms.register(source)
                                    self.resolved.clear()
                                    self.changed.add(source)
                                    accepted_pairs.append((source, text))
                                    count += 1
                                    continue
                                target = self.staged_cache if self.preparing and request.get('prime') else self.cache
                                if target.get(source) != text:
                                    target[source] = text
                                    if target is self.cache:
                                        self.register_template(source)
                                        self.resolved.clear()
                                        self.changed.add(source)
                                    # Character may already have substituted its variables
                                    # before Text was created. A new template can therefore
                                    # match visible text whose dependency key is the resolved form.
                                        if '[' in source or '%' in source or '{' in source or '\n' in source: self.refresh_all = True
                                accepted_pairs.append((source, text))
                                count += 1
                        return {'applied': count, 'epoch': self.epoch, 'sourcePairsHash': self.stored_pairs_hash(accepted_pairs)}
                    if op == 'translationState':
                        return {'enabled': self.enabled, 'entries': len(set(self.cache).union(self.startup_exact)), 'startupExactCache': len(self.startup_exact), 'savedir': reported_path(config.savedir), 'version': renpy.version_only, 'pending': len(self.pending), 'catalog': len(self.catalog)}
                    raise Exception('Unknown translation request')

            def serve(self):
                pipe, secret = os.environ['FUSION_RENPY_PIPE'], os.environ['FUSION_RENPY_SECRET']
                while True:
                    self.serve_once(pipe, secret)
                    threading.Event().wait(1.0)
                    try:
                        path = environment_path('FUSION_RENPY_RECONNECT')
                        if path:
                            with open(path, 'rb') as stream: raw = stream.read(4097)
                            if len(raw) > 4096: continue
                            if raw.startswith(b'\xef\xbb\xbf'): raw = raw[3:]
                            data = json.loads(raw.decode('utf-8'))
                            if data.get('protocol') != 156 or data.get('pid') != os.getpid(): continue
                            if not re.match(r'^fusion-rpg-[a-f0-9]{32}$', data.get('pipe', '')) or not re.match(r'^[a-f0-9]{64}$', data.get('secret', '')): continue
                            pipe, secret = data['pipe'], data['secret']
                    except Exception:
                        pass

            def serve_once(self, pipe, secret):
                fd = None
                try:
                    fd = os.open('\\\\.\\pipe\\' + pipe, os.O_RDWR | os.O_BINARY)
                    peer_check = None
                    try:
                        import ctypes, msvcrt
                        peek = ctypes.windll.kernel32.PeekNamedPipe
                        peek.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_uint32,
                            ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p]
                        peek.restype = ctypes.c_int
                        handle = msvcrt.get_osfhandle(fd)
                        peer_check = lambda: bool(peek(ctypes.c_void_p(handle), None, 0, None, None, None))
                    except Exception:
                        pass
                    def send(value):
                        data = (json.dumps(value, ensure_ascii=True) + '\n').encode('utf8')
                        while data:
                            written = os.write(fd, data)
                            if written <= 0:
                                raise IOError('Connection closed')
                            data = data[written:]
                    send({'hello': 1, 'secret': secret, 'pid': os.getpid(), 'reconnect': 156})
                    with self.lock:
                        self.connected = True
                        self.font_connection += 1
                        self.font_peer_check = peer_check
                    pending = b''
                    while True:
                        while b'\n' not in pending and len(pending) <= 262144:
                            chunk = os.read(fd, 4096)
                            if not chunk:
                                raise IOError('Connection closed')
                            pending += chunk
                        if len(pending) > 262144:
                            break
                        line, pending = pending.split(b'\n', 1)
                        request = json.loads(line.decode('utf8'))
                        try:
                            response = {'id': request['id'], 'ok': True, 'result': self.command(request)}
                        except Exception as ex:
                            detailed = request.get('op','').startswith('data') or request.get('op') == 'fontPreferences'
                            message = ex.args[0] if detailed and ex.args else 'Translation request failed'
                            # Short diagnostic only. Never send game text, exception
                            # messages or request bodies with translation failures.
                            op = request.get('op')
                            if op in ('translationPrepare', 'translationEnable', 'translationDisable',
                                      'translationCatalog', 'translationPoll', 'translationApply', 'translationState'):
                                kind = type(ex).__name__
                                if kind not in ('TypeError', 'AttributeError', 'KeyError', 'IndexError',
                                                'ValueError', 'RuntimeError', 'NameError', 'UnicodeEncodeError'):
                                    kind = 'Exception'
                                message += ' (%s, %s)' % (op, kind)
                            response = {'id': request.get('id'), 'ok': False, 'error': message}
                        send(response)
                except Exception:
                    pass
                finally:
                    if fd is not None:
                        os.close(fd)
                    data = getattr(renpy, '_fusion_data', None)
                    if data is not None:data.revoke()
                    with self.lock:
                        self.cancel_font_request(self.font_pending, 'Font connection closed')
                        self.font_peer_check = None
                        self.font_connection += 1
                        # A transport loss does not invalidate accepted translations.
                        # A new authenticated prepare or an explicit disable controls reset.
                        self.preparing = False
                        self.staged_cache.clear()
                        self.connected = False
                    self.ready.set()

        bridge = Bridge()
        class TextTags(object):
            # Ren'Py 8.5 also calls Text.apply_custom_tags(tokens) without an
            # instance (notifications, accessibility and tag filtering). Preserve
            # that original API; only instance rendering needs display dependencies.
            def __get__(self, displayable, owner):
                if displayable is None:
                    return bridge.original_tags
                def apply(tokens):
                    return bridge.tags(displayable, tokens)
                return apply
        def subsegment(self, s):
            return bridge.subsegment(self, s)
        def set_text(self, text, scope=None, substitute=False, update=True):
            return bridge.set_text(self, text, scope, substitute, update)
        def tokenize(self, text):
            return bridge.tokenize(self, text)
        def render_say(self, width, height, st, at):
            previous = bridge.layout_widget, bridge.layout_probe
            bridge.layout_widget, bridge.layout_probe = self, bridge.line_fonts.get(self)
            try: return bridge.opening_render(self, width, height, st, at)
            finally: bridge.layout_widget, bridge.layout_probe = previous
        controller = getattr(renpy.display, 'controller', None)
        if controller is not None and callable(getattr(controller, 'event', None)):
            original_input_event = controller.event
            def input_event(ev):
                ev = original_input_event(ev)
                return None if bridge.opening_event(ev) else ev
            controller.event = input_event
        else:
            original_say_event = renpy.display.behavior.SayBehavior.event
            def say_event(self, ev, x, y, st):
                if bridge.opening_event(ev):
                    raise renpy.display.core.IgnoreEvent()
                return original_say_event(self, ev, x, y, st)
            renpy.display.behavior.SayBehavior.event = say_event
        renpy.text.text.Text.render = render_say
        picture_type = getattr(renpy.display.behavior, 'ImageButton', None)
        if picture_type is not None and callable(getattr(picture_type, 'render', None)):
            original_picture_render = picture_type.render
            def render_picture(self, width, height, st, at):
                rendered = original_picture_render(self, width, height, st, at)
                try: return bridge.picture_hint(self, rendered, st, at)
                except Exception: return rendered
            picture_type.render = render_picture
        renpy.text.text.Text.tokenize = tokenize
        renpy.text.text.Text.set_text = set_text
        renpy.text.text.Text.apply_custom_tags = TextTags()
        renpy.text.text.TextSegment.subsegment = subsegment
        if config.replace_text is None:
            config.replace_text = lambda text: text
        earlier_filter = getattr(config, 'say_menu_text_filter', None)
        def contextual_filter(value):
            return bridge.contextual_say(earlier_filter(value) if earlier_filter else value)
        config.say_menu_text_filter = contextual_filter
        config.periodic_callback = bridge.periodic
        # Script ASTs are already loaded at init 999. Seed the first directory
        # page here, before connection, menus or live translation can run. Keep
        # the startup allowance bounded; later ticks continue larger catalogues.
        bridge.advance_catalog(0.002)
        worker = threading.Thread(target=bridge.serve)
        worker.daemon = True
        worker.start()
        # Cached exact translations were loaded locally before hooks were installed.
        # Newly encountered text keeps its original while the worker translates it;
        # never stall game initialization on a desktop/API handshake.
    _fusion_start()


# Filesystem paths can arrive from old Windows Ren'Py players as escaped
# ANSI bytes. Keep the engine's own save configuration and state untouched.
init 997 python hide:
    # python hide hides assignments but functions still use the game's store
    # for global lookup. Give all nested callbacks their own Python namespace.
    def _fusion_private(fn):
        import sys, types
        native = sys.modules['builtins' if sys.version_info[0] >= 3 else '__builtin__']
        scope = native.dict(__name__='_fusion_bridge', __builtins__=native.__dict__,
                            __renpy__list__=native.list, __renpy__dict__=native.dict,
                            __renpy__set__=native.set)
        return types.FunctionType(fn.__code__, scope, fn.__name__, fn.__defaults__, fn.__closure__)

    @_fusion_private
    def _fusion_paths():
        import os, sys, renpy
        if not os.environ.get('FUSION_RENPY_PIPE'):
            # Steam creates this process. Fetch only Fusion's launch fields
            # from the temporary user-only broker, never edit Steam options.
            import json, re, struct
            app = os.environ.get('SteamAppId', '')
            if os.name != 'nt' or not re.match(r'^[1-9][0-9]{0,9}$', app): return
            # Python 2's buffered update stream can seek on read -> write.
            # A Windows named pipe is duplex but cannot seek. Keep the binary
            # descriptor for both the payload and its one-byte acknowledgement.
            def read_exact(fd, size):
                chunks = []
                while size:
                    chunk = os.read(fd, size)
                    if not chunk: raise IOError('Incomplete Steam launch data')
                    chunks.append(chunk)
                    size -= len(chunk)
                return b''.join(chunks)

            try:
                channel = os.open(r'\\.\pipe\fusion-steam-' + app, os.O_RDWR | os.O_BINARY)
                try:
                    size = struct.unpack('<I', read_exact(channel, 4))[0]
                    if not 0 < size <= 16384: return
                    data = json.loads(read_exact(channel, size).decode('utf-8'))
                    if not re.match(r'^fusion-rpg-[a-f0-9]{32}$', data.get('FUSION_RENPY_PIPE', '')): return
                    if not re.match(r'^[a-f0-9]{64}$', data.get('FUSION_RENPY_SECRET', '')): return
                    allowed = ['FUSION_RENPY_' + key for key in ('PIPE','SECRET','RECONNECT','TRANSLATION_START','STARTUP_FILE','CURSOR_LOG','DATA_LOG')]
                    allowed += ['FUSION_GAME_FONT_PATH','FUSION_GAME_FONT_FAMILY','FUSION_GAME_FONT_INDEPENDENT']
                    values = {}
                    for key in allowed:
                        if key in data:
                            values[key] = data[key] if sys.version_info[0] >= 3 else data[key].encode(sys.getfilesystemencoding() or 'utf-8')
                    if os.write(channel, b'\x01') != 1: return
                finally:
                    os.close(channel)
                os.environ.update(values)
            except Exception: return
        try: text_type = unicode
        except NameError: text_type = str
        encoding = sys.getfilesystemencoding() or 'utf-8'

        def reported_path(value):
            if value is None: return None
            def decode_run(raw):
                decoded = raw.decode(encoding, 'strict')
                if bytearray(decoded.encode(encoding, 'strict')) != raw:
                    raise ValueError('Filesystem path does not round-trip')
                return decoded
            try:
                if not isinstance(value, text_type): value = value.decode(encoding, 'strict')
                parts, raw = [], bytearray()
                previous = 0
                for char in value:
                    code = ord(char)
                    # In narrow Python 2 builds a valid astral character is a
                    # high/low pair. Only an unpaired low surrogate encodes a byte.
                    if 0xdc80 <= code <= 0xdcff and not 0xd800 <= previous <= 0xdbff:
                        raw.append(code - 0xdc00)
                    else:
                        if raw:
                            parts.append(decode_run(raw))
                            raw = bytearray()
                        parts.append(char)
                    previous = code
                if raw: parts.append(decode_run(raw))
                return u''.join(parts)
            except (UnicodeError, LookupError, ValueError, AttributeError):
                return None

        def environment_path(name, default=None):
            if os.name == 'nt':
                try:
                    import ctypes
                    buffer = ctypes.create_unicode_buffer(32768)
                    length = ctypes.windll.kernel32.GetEnvironmentVariableW(text_type(name), buffer, len(buffer))
                    if 0 < length < len(buffer): return buffer.value
                except (AttributeError, ImportError, OSError, TypeError):
                    pass
            return reported_path(os.environ.get(name)) or default

        renpy._fusion_reported_path = reported_path
        renpy._fusion_environment_path = environment_path
    _fusion_paths()

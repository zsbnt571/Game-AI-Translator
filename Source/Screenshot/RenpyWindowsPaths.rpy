# Filesystem paths can arrive from old Windows Ren'Py players as escaped
# ANSI bytes. Keep the engine's own save configuration and state untouched.
init 997 python hide:
    def _fusion_paths():
        import os, sys, renpy
        if not os.environ.get('FUSION_RENPY_PIPE'): return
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

extends Node

# Godot 3.4.4+ bridge. Godot 4 uses the separately compiled dialect.
# Text is looked up immediately before drawing, without changing the game's locale.
# Catalog reads serialized scenes without instantiating their game nodes.
var session = ""
var secret = ""
var enabled = false
var epoch = 0
var cache = {}
var cache_revision = 0
var first_cached_at = {}
var reveal_sources = []
var reveal_catalog_size = -1
var reveal_cache_revision = -1
# Session-start entries stay exact-only and never enter template indices.
var startup_exact = {}
var startup_loaded = false
var staged_cache = {}
var activation_exact = {}
var activation_observed = {}
var staged_exact = {}
var staged_exact_bytes = 0
var activation_exact_bytes = 0
var staged_exact_ready = false
var preparing = false
var pending = {}
var menu_labels = {}
var menu_seen = {}
var menu_hits = []
var entries = []
var known = {}
var slot_groups = []
var slot_known = {}
var slot_cursor = 0
var slot_rows = 0
var slot_limit_hits = 0
var slot_max_ms = 0.0
var catalog = []
var catalog_seen = {}
var authored_texts = {}
var catalog_metadata = []
var catalog_skipped = 0
var catalog_warnings = []
var source_language = "Auto"
var language_revision = 0
var built_language_revision = -1
var selected_catalog = []
var selected_metadata = []
var selected_language = ""
var language_excluded = 0
var language_letter_pattern = null
var language_locale_pattern = null
var directories = ["res://"]
var resources = []
var paths_seen = {}
var scan_complete = false
var directory_reader = null
var directory_path = ""
var json_work = []
var optimized_work = {}
var scan_max_ms = 0
var scan_overruns = 0
var last_id = 0
var last_request = 0
var elapsed = 0.0
var chinese_font = null
var custom_font = null
var independent_font = false
var current_locale = ""
var active_pack_locale = ""
var loaded_pack_count = 0
var pack_check_at = 0
var refreshing = false
var scan_thread = Thread.new()
var catalog_mutex = Mutex.new()
var scan_stop = false
var collection_started = false
var font_preference_mode = "default"
var font_preference_path = ""
var font_preference_family = ""
var pending_writes = {}
var dirty_viewports = {}
var character_runtime = false
var character_rows = {}
var character_facts = {}
var character_serial = 0

# Dialogic 1 exposes a current event and the exact RichTextLabel owned by that
# event. A displayed name or another nearby label is never a speaker identity.
func _character_script(value, path):
    if not is_instance_valid(value):
        return false
    var script = value.get_script()
    for ignored in range(12):
        if script == null:
            return false
        if script.resource_path == path:
            return true
        script = script.get_base_script()
    return false

func _character_reset(active):
    character_runtime = active
    character_rows.clear()
    character_facts.clear()

func _character_context(node):
    if not node is RichTextLabel or not node.is_visible_in_tree():
        return null
    var bubble = node.get_parent().get_parent() if node.get_parent() != null else null
    if not _character_script(bubble, "res://addons/dialogic/Nodes/TextBubble.gd") or bubble.get("text_label") != node or bubble.get("_finished") != true:
        return null
    var handler = bubble.get_parent()
    if not _character_script(handler, "res://addons/dialogic/Nodes/DialogNode.gd") or not handler.get("_state") in [1, 4]:
        return null
    var event = handler.get("current_event")
    if typeof(event) != TYPE_DICTIONARY or not event.get("event_id", "") in ["dialogic_001", "dialogic_010"]:
        return null
    var identity = event.get("character")
    if typeof(identity) != TYPE_STRING or identity.empty() or identity.length() > 1000 or identity.find("\n") >= 0 or identity.find("\r") >= 0:
        return null
    var label = bubble.get("name_label")
    var display_name = str(label.text) if is_instance_valid(label) else ""
    if display_name.length() == 0 or display_name.length() > 200:
        display_name = identity.get_file().left(200)
    return {"id": "dialogic1:" + identity.sha256_text(), "name": display_name, "index": handler.get("dialog_index")}

func _character_row(node, entry, raw_source, source):
    var key = node.get_instance_id()
    var context = _character_context(node) if character_runtime and enabled else null
    if context == null or not _valid(source):
        character_rows.erase(key)
        return null
    var row = character_rows.get(key)
    if row != null and row.source == source and row.characterId == context.id and row.index == context.index:
        return row
    if character_rows.size() >= 32 and not character_rows.has(key):
        return null
    character_serial += 1
    row = {"requestId": "g3" + str(character_serial), "source": source, "characterId": context.id, "displayName": context.name,
        "evidence": character_facts.get(context.id, []).duplicate(), "text": null, "fallback": false, "deadline": _ticks() + 3000,
        "ref": weakref(node), "entry": entry, "raw": raw_source, "index": context.index}
    character_rows[key] = row
    if source.length() <= 600 and (character_facts.size() < 256 or character_facts.has(context.id)):
        var facts = character_facts.get(context.id, [])
        if facts.empty() or facts.back() != source:
            facts.append(source)
            if facts.size() > 3:
                facts.pop_front()
        character_facts[context.id] = facts
    return row

func _character_poll(q, receipt):
    if not character_runtime:
        return receipt
    for key in character_rows.keys():
        var row = character_rows[key]
        var node = row.ref.get_ref()
        if node == null or str(node.get(row.entry.property)) != row.raw:
            character_rows.erase(key)
        else:
            _character_row(node, row.entry, row.raw, row.source)
    var accepted = []
    var changed = false
    var results = q.get("characterResults", [])
    if q.get("characterRuntimeContract") == "fusion-character-runtime-1" and typeof(results) == TYPE_ARRAY:
        for result in results.slice(0, 15):
            if typeof(result) != TYPE_DICTIONARY:
                continue
            for row in character_rows.values():
                if result.get("requestId") != row.requestId or result.get("source") != row.source or result.get("characterId") != row.characterId:
                    continue
                if result.get("pending", false) == true:
                    row.deadline = _ticks() + 3000
                elif result.get("fallback", false) == true:
                    changed = changed or row.text != null
                    row.text = null
                    row.fallback = true
                elif typeof(result.get("text")) == TYPE_STRING and result.text.length() > 0 and result.text.length() <= 12000 and not _has_nul(_utf8(result.text)):
                    changed = changed or row.text != result.text
                    row.text = result.text
                    row.fallback = false
                else:
                    continue
                accepted.append(row.requestId)
    if changed:
        _refresh(true)
    var requests = []
    for row in character_rows.values().slice(0, 15):
        requests.append({"requestId":row.requestId, "source":row.source, "characterId":row.characterId, "displayName":row.displayName, "evidence":row.evidence})
    receipt.characterRuntimeContract = "fusion-character-runtime-1"
    receipt.characterRequests = requests
    receipt.characterAccepted = accepted
    return receipt


# Godot 3.4 PoolByteArray lacks has(). Preserve the same rejection of
# interior NUL bytes before parsing paths, text and imported sidecars.
var _legacy_bytes = int(Engine.get_version_info().minor) < 5

func _has_nul(bytes):
    if not _legacy_bytes:
        return bytes.has(0)
    for value in bytes:
        if value == 0:
            return true
    return false

var steam_launch = {}

func _launch_value(key):
    return str(steam_launch.get(key, OS.get_environment(key)))

func _steam_launch():
    if OS.get_environment("FUSION_GODOT_SESSION") != "" or OS.get_environment("FUSION_GODOT_SECRET") != "":
        return
    var app = OS.get_environment("SteamAppId")
    var base = OS.get_environment("LOCALAPPDATA").replace("\\", "/")
    if app == "" or app.length() > 10 or str(int(app)) != app or int(app) <= 0 or base == "":
        return
    var path = base + "/FusionGodotLaunch/" + app + ".json"
    if not _exists(path):
        return
    var data = _json(_read(path, 16384))
    if typeof(data) != TYPE_DICTIONARY or str(data.get("FUSION_GODOT_SECRET", "")).length() != 64:
        return
    if str(data.get("exe", "")).to_lower() != OS.get_executable_path().replace("\\", "/").to_lower():
        return
    var age = int(OS.get_unix_time()) - int(str(data.get("issued", "0")))
    if age >= 0 and age <= 180:
        steam_launch = data

func _ready():
    _steam_launch()
    session = _launch_value("FUSION_GODOT_SESSION")
    secret = _launch_value("FUSION_GODOT_SECRET")
    if session == "" or secret == "":
        set_process(false)
        return
    # Startup cache can reach multiline presentation before translationPrepare.
    _field_set([])
    pause_mode = Node.PAUSE_MODE_PROCESS
    process_priority = 2147483647
    last_request = _ticks()
    current_locale = TranslationServer.get_locale()
    active_pack_locale = _loaded_locale(current_locale)
    enabled = _launch_value("FUSION_GODOT_TRANSLATION") == "1"
    if enabled:
        _load_startup(_json(_read(session + "/startup.json", 33554432)))
    _prepare_font()
    get_tree().connect("node_added", self, "_added")
    VisualServer.connect("frame_pre_draw", self, "_before_draw")
    VisualServer.connect("frame_post_draw", self, "_finish_redraw")
    if enabled:
        _ensure_collection()
        _refresh(true)
    _write("hello.json", {"pid": OS.get_process_id(), "secret": secret, "protocol": 73, "version": Engine.get_version_info().string})

# A connected standby bridge must not enumerate game text or resources.
# Enable/preparation starts collection once, without relaunching the process.
func _ensure_collection():
    if collection_started or not is_inside_tree():
        return
    collection_started = true
    _collect(get_tree().root)
    # Inspect configured resources to identify their language before publishing one source-language catalogue.
    _project_catalog_resources()
    scan_thread.start(self, "_scan_worker")

# Keep editor tools out of the static catalogue, including exported scene aliases.
# Actual visible nodes are collected independently and never go through this filter.
var editor_roots = {}
var editor_scripts = {}
var resource_alias = {}
var resource_edges = {}
var runtime_roots = {}
var runtime_paths = {}
var editor_dependencies = {}

func _logical(path):
    if path.ends_with(".remap") or path.ends_with(".import"):
        return path.get_basename()
    if path.ends_with(".gdc"):
        return path.get_basename() + ".gd"
    return path

func _addon(path):
    if not path.begins_with("res://addons/"):
        return ""
    var end = path.find("/", 13)
    return path.substr(0, end + 1) if end > 13 else ""

func _project_roots():
    if ProjectSettings.has_setting("editor_plugins/enabled"):
        var declared = ProjectSettings.get_setting("editor_plugins/enabled")
        if declared != null:
            for plugin in declared:
                var root = _addon(str(plugin))
                if root != "":
                    editor_roots[root] = true
    for setting in ProjectSettings.get_property_list():
        var key = str(setting.name)
        if key.begins_with("autoload/") or key == "application/run/main_scene":
            var value = str(ProjectSettings.get_setting(key)).trim_prefix("*")
            if value.begins_with("res://"):
                runtime_roots[_logical(value)] = true

func _edge(owner, raw):
    var path = str(raw).split("::")[-1]
    if not path.begins_with("res://"):
        if path.find(":") >= 0 or path.get_extension() == "" or path.begins_with("/"):
            return
        path = owner.get_base_dir().plus_file(path)
    if not _catalog_path_valid(path):
        return
    if not resource_edges.has(owner):
        resource_edges[owner] = {}
    resource_edges[owner][_logical(path)] = true

func _tool_header(source):
    for line in source.split("\n"):
        var header = line.strip_edges()
        if header == "@tool" or header == "tool":
            return true
        if header.begins_with("func ") or header.begins_with("var "):
            break
    return false

func _mark_tool_script(source, path):
    if _tool_header(source):
        editor_scripts[_logical(path)] = true

func _script_usage(tokens, path):
    var owner = _logical(path)
    for at in range(tokens.size()):
        var token = tokens[at]
        if token.kind == "string" and str(token.value).get_extension().to_lower() in ["tscn","scn","gd","gdc","tres","res","po","json","cfg"]:
            _edge(owner, token.value)
        if at < 20 and token.kind != "string" and str(token.value) in ["EditorPlugin","EditorInspectorPlugin","EditorImportPlugin","EditorNode3DGizmoPlugin","EditorSpatialGizmoPlugin"]:
            editor_scripts[owner] = true
            var root = _addon(owner)
            if root != "":
                editor_roots[root] = true

func _resource_usage(logical, actual):
    if logical == actual and logical.begins_with("res://.godot/"):
        return
    logical = _logical(logical)
    resource_alias[actual] = logical
    if logical.ends_with("/plugin.cfg") and _addon(logical) != "":
        var manifest = ConfigFile.new()
        if manifest.parse(_read(actual, 65536)) == OK and manifest.has_section_key("plugin","script"):
            editor_roots[_addon(logical)] = true
    if logical.get_extension() in ["tscn","scn","tres","res"] and _file_size(actual) <= 8388608 and ResourceLoader.exists(logical):
        for dep in ResourceLoader.get_dependencies(logical):
            _edge(logical, dep)

func _visit_resources(seeds, visited):
    var pending = seeds.duplicate()
    while pending.size() > 0:
        var path = pending.pop_back()
        if visited.has(path):
            continue
        visited[path] = true
        for dep in resource_edges.get(path, {}):
            if not visited.has(dep):
                pending.append(dep)

func _resolve_runtime_paths():
    editor_dependencies.clear()
    runtime_paths.clear()
    var editor = editor_scripts.keys()
    for owner in resource_edges:
        if editor_roots.has(_addon(owner)):
            editor.append(owner)
    _visit_resources(editor, editor_dependencies)
    var runtime = runtime_roots.keys()
    for owner in resource_edges:
        if not editor_dependencies.has(owner) and not editor_roots.has(_addon(owner)):
            runtime.append(owner)
    _visit_resources(runtime, runtime_paths)

func _editor_resource(path):
    var logical = resource_alias.get(path, _logical(path))
    return editor_scripts.has(logical) or ((editor_dependencies.has(logical) or editor_roots.has(_addon(logical))) and not runtime_paths.has(logical))

func _project_catalog_resources():
    _project_roots()
    for setting in ProjectSettings.get_property_list():
        var key = str(setting.name)
        # POT entries are source files, not translation binaries. Resolve their
        # data-only import mapping before dispatching by the actual file type.
        if key in ["locale/translations", "internationalization/locale/translations", "locale/translations_pot_files", "internationalization/locale/translations_pot_files"]:
            var value = ProjectSettings.get_setting(key)
            if typeof(value) in [TYPE_ARRAY, TYPE_STRING_ARRAY]:
                for path in value:
                    if typeof(path) == TYPE_STRING:
                        _queue_resource(path, true)

# Read only the host's bounded snapshot for this session. Normal launches do
# not retain translations for a later enable, and malformed rows keep originals.
func _load_startup(startup):
    if not enabled or typeof(startup) != TYPE_DICTIONARY or startup.get("secret", "") != secret or typeof(startup.get("entries")) != TYPE_DICTIONARY:
        return
    if startup.entries.size() > 100000:
        return
    for source in startup.entries:
        var text = startup.entries[source]
        if _valid(source) and typeof(text) == TYPE_STRING and text.strip_edges() != "" and text.length() <= 12000 and not _has_nul(source.to_utf8()) and not _has_nul(text.to_utf8()):
            startup_exact[source] = text
    startup_loaded = true

func _ticks():
    return OS.get_ticks_msec()

func _read(path, limit = 8388608):
    var f = File.new()
    if f.open(path, File.READ) != OK:
        return ""
    if f.get_len() > limit:
        f.close()
        return ""
    var value = f.get_as_text()
    f.close()
    return value

func _exists(path):
    return File.new().file_exists(path)

func _json(text):
    if text.strip_edges() == "":
        return null
    var parsed = JSON.parse(text)
    return parsed.result if parsed.error == OK else null

func _write(name, value):
    pending_writes[name] = {"text": JSON.print(value), "prepared": false}
    _flush_write(name)

func _flush_write(name):
    if not pending_writes.has(name):
        return
    var pending = pending_writes[name]
    var f = File.new()
    var path = session + "/" + name
    if not pending.prepared:
        if f.open(path + ".tmp", File.WRITE) != OK:
            return
        f.store_string(pending.text)
        var write_error = f.get_error()
        f.close()
        if write_error != OK:
            return
        pending.prepared = true
    var directory = Directory.new()
    if directory.file_exists(path):
        if directory.remove(path) != OK:
            return
    if directory.rename(path + ".tmp", path) == OK:
        pending_writes.erase(name)

func _flush_writes():
    # One non-blocking attempt per pending file per frame. A failed publication
    # retains its already-computed response; the command/epoch is not repeated.
    for name in pending_writes.keys():
        _flush_write(name)

func _directory_start(path):
    directory_reader = Directory.new()
    directory_path = path
    if directory_reader.open(path) != OK:
        directory_reader = null
        return
    directory_reader.list_dir_begin(true, false)

func _read_bytes(path, limit):
    var f = File.new()
    if f.open(path, File.READ) != OK:
        return _bytes([])
    var value = _bytes([])
    if f.get_len() <= limit:
        value = f.get_buffer(f.get_len())
    f.close()
    return value
func _scan_worker(_unused = null):
    while true:
        catalog_mutex.lock()
        var stop = scan_stop
        var revision = language_revision
        var mode = source_language
        var rebuild = built_language_revision != revision
        catalog_mutex.unlock()
        if stop:
            break
        if not scan_complete:
            _scan_step()
        elif rebuild:
            _build_language_catalog(mode, revision)
        OS.delay_msec(10 if scan_complete else 1)
    return null

func _catalog_page(cursor):
    catalog_mutex.lock()
    var ready = scan_complete and built_language_revision == language_revision
    var size = selected_catalog.size() if ready else 0
    var start = int(clamp(int(cursor), 0, size))
    var stop = min(start + 128, size)
    var texts = []
    var metadata = []
    for i in range(start, stop):
        texts.append(selected_catalog[i])
        metadata.append(selected_metadata[i].duplicate())
    var result = {"texts": texts, "metadata": metadata, "next": stop, "total": size, "skipped": catalog_skipped, "done": ready, "scanning": not ready, "warnings": catalog_warnings.duplicate(), "sourceLanguage": source_language, "selectedLanguage": selected_language if ready else "", "skippedByLanguage": language_excluded if ready else 0, "catalogRevision": language_revision, "catalogRebuilding": not ready}
    catalog_mutex.unlock()
    # IPC pages run on the main thread. Resolve actual serialized localization
    # keys only after releasing the scanner lock, with at most 128 lookups.
    # The raw row cursor remains unchanged even when localized values duplicate
    # existing Translation rows; the session deduplicates actual source text.
    var active_locale = TranslationServer.get_locale()
    for i in range(metadata.size()):
        var row = metadata[i]
        if not row.kind in ["scene", "scene_binary", "resource_text", "script_tr", "script_display", "script_display_unconfirmed"]:
            continue
        var localized = str(TranslationServer.translate(row.source))
        if localized == row.source or not _valid(localized):
            continue
        row["originalKey"] = row.source
        row["resolvedBy"] = "TranslationServer"
        row.source = localized
        # Requested locale may fall back to a different Translation resource.
        # Preserve the request separately; do not claim it is the result language.
        row["requestedLocale"] = active_locale
        row["originalLocale"] = row.locale
        row["originalLanguage"] = row.language
        row["resolvedLocale"] = ""
        row["resourceLocale"] = ""
        row.locale = ""
        row.language = _text_language(localized)
        row["languageEvidence"] = "text-inference"
        texts[i] = localized
    # Shared serialized/traced display fields are original content. Language
    # files, locale-dependent scripts and arbitrary literals remain unproven.
    var active_sources = []
    for row in metadata:
        var base_field = row.kind in ["scene", "scene_binary", "resource_text", "script_display", "json"] and row.locale == "" and _path_language(row.path) == ""
        if row.kind == "config_text":
            base_field = row.locale == "" or (source_language in ["Auto", "Mixed"] and _locale_language(row.locale) == config_active_locale and config_active_locale != "")
        if ((base_field and loaded_pack_count == 0) or row.get("resolvedBy", "") == "TranslationServer") and not active_sources.has(row.source):
            active_sources.append(row.source)
    result["activeSourceTexts"] = active_sources
    # Explicit-resource preparation is distinct from actual display provenance.
    # The desktop still requires the user's single matching source language.
    var selected_resources = []
    for row in metadata:
        if row.kind in ["translation_text", "gettext", "optimized_value", "translation", "translation_plural", "config_text"] and row.get("resourceLocale", "") != "":
            if not selected_resources.has(row.source):
                selected_resources.append(row.source)
    result["selectedResourceTexts"] = selected_resources
    result["epoch"] = epoch
    return result

func _locale_language(value):
    var token = str(value).strip_edges().to_lower().replace("-", "_")
    var aliases = {"english":"en", "eng":"en", "japanese":"ja", "jp":"ja", "jpn":"ja", "simplifiedchinese":"zh", "simplified_chinese":"zh", "chinese":"zh", "schinese":"zh", "korean":"ko", "kr":"ko", "kor":"ko"}
    if aliases.has(token):
        return aliases[token]
    if language_locale_pattern == null:
        language_locale_pattern = RegEx.new()
        language_locale_pattern.compile("^(?:und|[a-z]{2}(?:_(?:latn|cyrl|arab|hans|hant|jpan|kore|deva|hebr|thai|grek))?(?:_(?:[a-z]{2}|[0-9]{3}))?)$")
    if language_locale_pattern.search(token) == null:
        return ""
    var base = token.split("_")[0]
    if base in ["en", "ja", "zh", "ko", "fr", "de", "es", "pt", "ru", "it", "pl", "tr", "uk", "vi", "th", "id", "ar", "he", "el", "hi", "und", "nl", "sv", "fi", "da", "no", "cs", "hu"]:
        return base
    return ""

func _path_language(path):
    # Whole path/file tokens only, never substrings such as 'enemy' or 'plan'.
    var normalized = str(path).to_lower().replace("\\", "/").replace("-", "/").replace(".", "/").replace("_", "/")
    for token in normalized.split("/"):
        var language = _locale_language(token)
        if language != "":
            return language
    return ""

# Preserve a declared locale (including script/region); whole file/path tokens
# are accepted, while guessed text language and arbitrary substrings are not.
func _resource_locale(path, locale):
    if not _locale_language(locale) in ["", "und"]:
        return str(locale)
    var normalized = str(path).to_lower().replace("\\", "/").replace(".", "/")
    for token in normalized.split("/"):
        if not _locale_language(token) in ["", "und"]:
            return token
    return ""

func _text_language(value):
    if language_letter_pattern == null:
        language_letter_pattern = RegEx.new()
        language_letter_pattern.compile("\\p{L}")
    var kana = 0
    var han = 0
    var hangul = 0
    var latin = 0
    var cyrillic = 0
    var scripts = {}
    for at in range(value.length()):
        var code = value.ord_at(at)
        if (code >= 0x3040 and code <= 0x30ff) or (code >= 0xff66 and code <= 0xff9d):
            kana += 1
        elif code >= 0x3400 and code <= 0x9fff:
            han += 1
        elif (code >= 0xac00 and code <= 0xd7af) or (code >= 0x1100 and code <= 0x11ff):
            hangul += 1
        elif (code >= 65 and code <= 90) or (code >= 97 and code <= 122):
            latin += 1
        elif code >= 0x400 and code <= 0x52f:
            cyrillic += 1
        elif language_letter_pattern.search(value.substr(at, 1)) != null:
            var script = "und"
            if (code >= 0x600 and code <= 0x6ff) or (code >= 0x750 and code <= 0x77f) or (code >= 0x8a0 and code <= 0x8ff):
                script = "ar"
            elif code >= 0x590 and code <= 0x5ff:
                script = "he"
            elif code >= 0xe00 and code <= 0xe7f:
                script = "th"
            elif (code >= 0x370 and code <= 0x3ff) or (code >= 0x1f00 and code <= 0x1fff):
                script = "el"
            elif code >= 0x900 and code <= 0x97f:
                script = "hi"
            scripts[script] = int(scripts.get(script, 0)) + 1
    if kana > 0:
        return "ja"
    if hangul > 0:
        return "ko"
    if han > 0:
        return "han"
    if cyrillic > 0:
        return "ru"
    var selected = ""
    var weight = 0
    for script in scripts:
        if script != "und" and int(scripts[script]) > weight:
            selected = script
            weight = int(scripts[script])
    if selected != "":
        return selected
    if latin == 0 and scripts.size() > 0:
        return "und"
    return "en" if latin > 0 else ""

func _catalog_identity(value, path, locale):
    var language = _locale_language(locale)
    if language == "":
        language = _path_language(path)
    return language if language != "" else _text_language(value)


# The requested locale can fall back to a loaded pack. Never infer a pack
# merely because a resource exists on disk. Ambiguous variants need a visible match.
func _loaded_locale(request):
    if not TranslationServer.has_method("get_loaded_locales"):
        return ""
    var loaded = TranslationServer.call("get_loaded_locales")
    loaded_pack_count = loaded.size()
    var fallback = ProjectSettings.get_setting("internationalization/locale/fallback") if ProjectSettings.has_setting("internationalization/locale/fallback") else ""
    if str(fallback) == "" and ProjectSettings.has_setting("locale/fallback"):
        fallback = ProjectSettings.get_setting("locale/fallback")
    for candidate in [request, fallback]:
        if str(candidate) == "":
            continue
        var best = ""
        var score = 0
        for raw in loaded:
            var locale = str(raw)
            var rank = 0
            if TranslationServer.has_method("compare_locales"):
                rank = int(TranslationServer.call("compare_locales", str(candidate), locale))
            elif str(candidate).replace("-", "_").to_lower() == locale.replace("-", "_").to_lower():
                rank = 10
            elif _locale_language(str(candidate)) != "" and _locale_language(str(candidate)) == _locale_language(locale):
                rank = 1
            if rank > score:
                score = rank
                best = locale
            elif rank == score and rank > 0 and locale != best:
                best = ""
        if score > 0:
            return best
    return ""

func _choose_catalog_language(mode):
    if mode in ["Auto", "Mixed"] and config_active_locale != "":
        return config_active_locale
    # An actual active translation resource outranks a fallback or allow-list.
    # The operating-system locale alone is not proof of a game resource.
    var active = _locale_language(active_pack_locale)
    if active != "":
        for row in catalog_metadata:
            if row.kind != "config_text" and (_locale_language(row.locale) == active or _path_language(row.path) == active):
                return active
    if mode == "Mixed":
        mode = "Auto"
    if mode != "Auto":
        return _locale_language(mode)
    var weights = {}
    var english_prose = 0
    var english_prose_letters = 0
    var english_labels = {}
    for row in catalog_metadata:
        var language = row.language
        weights[language] = int(weights.get(language, 0)) + min(row.source.length(), 512)
        if language != "en":
            continue
        var text = row.source.strip_edges()
        var words = text.split(" ", false)
        # A Latin character name or engine identifier is not evidence that the
        # original story is English. Require multiple real lines or UI labels.
        if words.size() >= 3 and text.length() >= 12 and text.find("_") < 0 and text.find("/") < 0:
            english_prose += 1
            english_prose_letters += text.length()
        if text.to_lower() in ["start", "new game", "continue", "load game", "save game", "settings", "options", "quit", "exit", "back", "resume"]:
            english_labels[text.to_lower()] = true
    if (english_prose >= 2 and english_prose_letters >= 60) or english_labels.size() >= 3:
        return "en"
    if int(weights.get("ja", 0)) > 0:
        return "ja"
    var selected = ""
    var weight = -1
    for language in weights:
        if language != "" and int(weights[language]) > weight:
            selected = language
            weight = int(weights[language])
    return "zh" if selected == "han" else selected

func _build_language_catalog(mode, revision):
    _resolve_runtime_paths()
    var translated_keys = {}
    for entry in catalog_metadata:
        if entry.kind == "gettext" and _locale_language(entry.get("resourceLocale","")) == _locale_language(active_pack_locale) and entry.key != entry.source:
            translated_keys[str(entry.path) + "\u001f" + str(entry.key)] = true
    # The scanner is the only writer. Publish one stable filtered page space
    # after discovery; never send earlier-language pages that cannot be recalled.
    var selected = _choose_catalog_language(mode)
    var texts = []
    var metadata = []
    var seen = {}
    var excluded = 0
    for row in catalog_metadata:
        if row.kind == "gettext_source" and translated_keys.has(str(row.path) + "\u001f" + str(row.source)):
            excluded += 1
            continue
        if _editor_resource(row.path):
            continue
        var matches = selected == "*" or row.language == selected or (row.language == "han" and selected in ["zh", "ja"])
        if mode in ["Auto", "Mixed"] and row.locale == "" and _path_language(row.path) == "":
            # A genuine foreign line inside shared source is not a backup pack.
            matches = true
        if row.kind == "config_text" and row.locale != "":
            matches = _locale_language(row.locale) == (config_active_locale if mode in ["Auto", "Mixed"] else _locale_language(mode))
        if not matches:
            excluded += 1
        elif not seen.has(row.source):
            seen[row.source] = true
            texts.append(row.source)
            metadata.append(row)
    catalog_mutex.lock()
    if revision == language_revision:
        selected_catalog = texts
        selected_metadata = metadata
        selected_language = selected
        language_excluded = excluded
        built_language_revision = revision
    catalog_mutex.unlock()

func _prepare_catalog_language(mode):
    _config_clear_evidence()
    if not mode in ["Auto", "English", "Japanese", "SimplifiedChinese", "Korean", "Mixed"]:
        mode = "Auto"
    catalog_mutex.lock()
    if source_language != mode:
        source_language = mode
        language_revision += 1
        selected_catalog = []
        selected_metadata = []
    catalog_mutex.unlock()


func _bytes(value):
    return PoolByteArray(value)

func _utf8(value):
    return value.to_utf8()

var program_text_pattern = null

func _program_text(value):
    if typeof(value) != TYPE_STRING:
        return false
    if not program_text_pattern:
        program_text_pattern = RegEx.new()
        program_text_pattern.compile("(?m)^\\s*(?:shader_type\\s+\\w+\\s*;|(?:float|int|bool|[biu]?vec[234]|mat[234])\\s+\\w+\\s*=\\s*(?:texture(?:Lod|Grad)?|smoothstep|normalize|mix|clamp|[biu]?vec[234]|mat[234])\\s*\\([^\\n;]*;|(?:uniform|varying)\\s+\\w+\\s+\\w+[^;\\n]*;|(?:void|vec[234]|float[234]?)\\s+(?:vertex|fragment|light|main)\\s*\\([^)\\n]*\\)\\s*\\{)|^\\s*(?:(?:async\\s+)?(?:def|func|function)\\s+[A-Za-z_]\\w*\\s*\\([^\\n)]*\\)\\s*(?:->[^:\\n]+)?\\s*[:{]|(?:public|private|internal|static)\\s+(?:static\\s+)?(?:void|bool|string|int)\\s+\\w+\\s*\\([^\\n)]*\\)\\s*\\{)")
    return program_text_pattern.search(value) != null

func _valid(value):
    if typeof(value) != TYPE_STRING or value.length() > 6000 or value.is_valid_float():
        return false
    var caption = value.strip_edges()
    if caption == "" or caption.begins_with("res://") or caption.begins_with("user://") or caption.begins_with("file://"):
        return false
    # Absolute save paths are data, not dialogue.
    if caption.length() >= 3 and caption.substr(1, 2) in [":/", ":\\"] and caption.substr(0, 1).to_lower() in "abcdefghijklmnopqrstuvwxyz":
        return false
    return not caption.begins_with("\\\\")

func _warning(value):
    catalog_skipped += 1
    catalog_mutex.lock()
    if catalog_warnings.size() < 32 and not catalog_warnings.has(value):
        catalog_warnings.append(value)
    catalog_mutex.unlock()

func _catalog_add(value, path, key, locale, kind):
    if typeof(value) != TYPE_STRING:
        return
    if _program_text(value):
        return
    if value.length() > 6000:
        catalog_skipped += 1
        return
    var language = _text_language(value) if kind == "gettext_source" else _catalog_identity(value, path, locale)
    var identity = language + "\u001f" + value + "\u001f" + path
    if not _valid(value) or catalog_seen.has(identity):
        return
    if catalog.size() >= 100000:
        _warning("文本目录达到 100000 条上限，仍可实时补译。")
        return
    catalog_mutex.lock()
    catalog_seen[identity] = true
    authored_texts[value] = true
    catalog.append(value)
    catalog_metadata.append({"source": value, "path": path, "key": key, "locale": locale, "kind": kind, "language": language, "resourceLocale": _resource_locale(path, locale)})
    catalog_mutex.unlock()

func _catalog_path_valid(path):
    if not path.begins_with("res://") or path.length() > 4096 or path.find("\\") >= 0 or _has_nul(path.to_utf8()):
        return false
    for part in path.substr(6).split("/"):
        if part in ["", ".", ".."] or part.find(":") >= 0:
            return false
    return true

func _catalog_resource_path(path, configured):
    # Plain file reads never execute Resource loaders or attached scripts.
    # Exported custom resources are reachable through these bounded sidecars.
    var visited = {}
    for hop in range(8):
        if not _catalog_path_valid(path):
            _warning("文本资源导入路径无效或超出游戏目录。")
            return ""
        if visited.has(path):
            _warning("文本资源导入映射形成循环：" + path)
            return ""
        visited[path] = true
        var sidecars = [path] if path.get_extension().to_lower() in ["remap", "import"] else [path + ".remap", path + ".import"]
        var sidecar = ""
        for candidate in sidecars:
            if File.new().file_exists(candidate):
                sidecar = candidate
                break
        if sidecar == "":
            return path
        if _file_size(sidecar) > 262144:
            _warning("文本资源导入映射超过读取上限：" + sidecar)
            return ""
        var sidecar_bytes = _read_bytes(sidecar, 262144)
        # Exported import metadata may include a C-string terminator. Remove
        # only trailing padding before UTF-8 decoding; interior NUL is invalid.
        while sidecar_bytes.size() > 0 and sidecar_bytes[sidecar_bytes.size() - 1] == 0:
            sidecar_bytes.resize(sidecar_bytes.size() - 1)
        if sidecar_bytes.size() == 0 or _has_nul(sidecar_bytes):
            _warning("文本资源导入映射无法解析：" + sidecar)
            return ""
        var remap = ConfigFile.new()
        if remap.parse(sidecar_bytes.get_string_from_utf8()) != OK:
            _warning("文本资源导入映射无法解析：" + sidecar)
            return ""
        # Importers for multiple outputs and textures need not declare one path.
        var mapped = remap.get_value("remap", "path", "")
        if typeof(mapped) != TYPE_STRING or mapped == "":
            if configured:
                _warning("配置的文本资源没有单一导入路径：" + sidecar)
            return ""
        path = mapped
    _warning("文本资源导入映射超过层数上限。")
    return ""

func _queue_resource(path, configured = false):
    var logical = path
    path = _catalog_resource_path(path, configured)
    if path == "":
        return
    if not path.get_extension().to_lower() in ["translation", "po", "tscn", "scn", "tres", "res", "json", "gd", "ini", "cfg"]:
        if configured:
            _warning("配置的文本资源暂不支持或未找到可读导入资源：" + path)
        return
    # Imported 3D model scene data cannot contain GUI controls. Do not decompress
    # model geometry merely to discover there are no interface text properties.
    if path.get_extension().to_lower() == "scn":
        for model_extension in [".glb-", ".gltf-", ".fbx-", ".blend-", ".dae-", ".obj-"]:
            if path.get_file().to_lower().find(model_extension) >= 0:
                return
    _resource_usage(logical, path)
    if paths_seen.has(path) or paths_seen.size() >= 50000:
        return
    paths_seen[path] = true
    resources.append(path)
    scan_complete = false

func _scan_step():
    var start = _ticks()
    var count = 0
    while count < 128 and _ticks() - start < 3:
        count += 1
        if optimized_work.size() > 0:
            _optimized_step()
        elif json_work.size() > 0:
            _json_step()
        elif resources.size() > 0:
            var path = resources.pop_front()
            if path.get_extension().to_lower() in ["json", "gd", "tscn", "tres", "po", "ini", "cfg"]:
                _extract_text(path)
            else:
                _binary_extract(path)
        elif directory_reader != null:
            var name = directory_reader.get_next()
            if name == "":
                directory_reader.list_dir_end()
                directory_reader = null
            elif name != "." and name != "..":
                var path = directory_path + ("" if directory_path.ends_with("/") else "/") + name
                if directory_reader.current_is_dir():
                    if directories.size() < 10000 and name != ".git":
                        directories.append(path)
                else:
                    var extension = path.get_extension().to_lower()
                    if extension in ["translation", "po", "tscn", "scn", "tres", "res", "json", "gd", "ini", "cfg"]:
                        if not path.ends_with("/fusion_translation.gd"):
                            _queue_resource(path)
                    elif extension == "gdc":
                        _warning("编译脚本未反编译；其未登记文字将在运行时补译。")
                    elif extension in ["remap", "import"] or File.new().file_exists(path + ".import") or File.new().file_exists(path + ".remap"):
                        # Exported listings may expose the logical extension
                        # while hiding the .import file that maps its bytes.
                        _queue_resource(path)
        elif directories.size() > 0:
            _directory_start(directories.pop_front())
        else:
            catalog_mutex.lock()
            scan_complete = true
            catalog_mutex.unlock()
            break
    var duration = _ticks() - start
    scan_max_ms = max(scan_max_ms, duration)
    if duration > 16:
        scan_overruns += 1

# ConfigFile narrative data is read as bounded literal text. Never call a
# Resource loader, evaluate a Variant expression, or execute a game script.
var config_source_locales = {}
var config_active_locale = ""
var config_pending_proofs = {}

func _config_locale(path):
    var declared = _resource_locale(path, "")
    if declared != "":
        return declared
    var stem = path.get_basename()
    var suffix = stem.substr(max(0, stem.length() - 2))
    var locale = _locale_language(suffix)
    if locale == "" or suffix != suffix.to_upper():
        return ""
    # A trailing EN/RU/etc token is meaningful only with a matching peer. Do
    # not classify arbitrary names ending in a two-letter language substring.
    var prefix = stem.substr(0, stem.length() - 2)
    for other in ["en", "ru", "ja", "zh", "ko", "fr", "de", "es", "pt", "it", "pl", "tr", "uk", "vi", "th", "id", "ar", "he", "el", "hi", "nl", "sv", "fi", "da", "no", "cs", "hu"]:
        if other != locale and _file_size(prefix + other.to_upper() + "." + path.get_extension()) >= 0:
            return locale
    return ""

func _config_display_field(key):
    if key in ["text", "bbcode_text", "dialogue", "dialog_text", "narration", "caption", "message", "tooltip", "tooltip_text", "hint_tooltip", "placeholder_text"]:
        return true
    var choice = RegEx.new()
    choice.compile("^(?:choice|option|button)_?[0-9]{0,3}_?(?:text|label)$")
    return choice.search(key) != null

func _scan_cancelled():
    catalog_mutex.lock()
    var cancelled = scan_stop
    catalog_mutex.unlock()
    return cancelled

func _config_catalog(source, path):
    var locale = _config_locale(path)
    var expression = RegEx.new()
    expression.compile('(?m)^[ \\t]*(?:\\[([^\\]\\r\\n]{1,256})\\][ \\t]*|([A-Za-z_][A-Za-z_0-9]{0,127})[ \\t]*=[ \\t]*("(?:[^"\\\\]|\\\\.)*")[ \\t]*(?:[;#][^\\r\\n]*)?\\r?$)')
    var sections = {}
    var section = ""
    var count = 0
    for found in expression.search_all(source):
        count += 1
        if count > 100000 or (count % 128 == 0 and _scan_cancelled()):
            return
        if found.get_string(1) != "":
            section = found.get_string(1)
            if not sections.has(section):
                sections[section] = {}
            continue
        var key = found.get_string(2)
        var literal = found.get_string(3)
        if section == "" or literal.length() > 24002:
            continue
        # ConfigFile uses C-string escaping. Quoted values are decoded only;
        # constructors, script references, arrays and objects are not accepted.
        sections[section][key] = literal.substr(1, literal.length() - 2).c_unescape()
    for name in sections:
        var fields = sections[name]
        var narrative = false
        for key in fields:
            if _config_display_field(key.to_lower()) and _script_human_text(fields[key]):
                narrative = true
                break
        if not narrative:
            continue
        for key in fields:
            var display = _config_display_field(key.to_lower())
            if not display and not key.to_lower() in ["name", "speaker", "speaker_name", "character_name"]:
                continue
            var value = fields[key]
            if not _script_human_text(value):
                continue
            _catalog_add(value, path, name + "/" + key, locale, "config_text")
            if display and locale != "":
                _config_register_evidence(value, locale)

func _config_register_evidence(value, locale):
    var variants = [value]
    var leading = _leading_rich_text(value)
    if leading != null:
        variants.append(leading.text)
    catalog_mutex.lock()
    for text in variants:
        if config_source_locales.size() >= 100000 and not config_source_locales.has(text):
            continue
        if not config_source_locales.has(text):
            config_source_locales[text] = {}
        config_source_locales[text][_locale_language(locale)] = true
    catalog_mutex.unlock()

func _config_control_visible(node, entry = {}):
    if not enabled or not node is Control or not node.is_inside_tree() or not node.is_visible_in_tree():
        return false
    var paint = node
    if node.self_modulate.a <= 0.01:
        for prefix in ["label", "rich"]:
            var key = prefix + "_display"
            if not entry.has(key) or not entry.has(prefix + "_hidden_modulate") or not entry.has(prefix + "_original_modulate"):
                continue
            var owned = entry[key].get_ref()
            if owned != null and owned.is_visible_in_tree() and node.self_modulate == entry[prefix + "_hidden_modulate"] and entry[prefix + "_original_modulate"].a > 0.01:
                paint = owned
                break
        if paint.self_modulate.a <= 0.01:
            return false
    var ancestor = node
    while ancestor is CanvasItem:
        if ancestor.modulate.a <= 0.01:
            return false
        ancestor = ancestor.get_parent()
    if not node.get_global_rect().intersects(node.get_viewport_rect()):
        return false
    if node is RichTextLabel and node.visible_characters >= 0 and (node.get_total_character_count() <= 0 or node.visible_characters < node.get_total_character_count()):
        return false
    return true

func _config_observe_control(node, value, entry = {}):
    var id = node.get_instance_id()
    if not _config_control_visible(node, entry):
        config_pending_proofs.erase(id)
        return
    var leading = _leading_rich_text(value)
    var text = leading.text if leading != null else value
    if not _script_human_text(text, true):
        config_pending_proofs.erase(id)
        return
    catalog_mutex.lock()
    var choices = config_source_locales.get(text, {}) if scan_complete and source_language in ["Auto", "Mixed"] else {}
    var locale = choices.keys()[0] if choices.size() == 1 else ""
    catalog_mutex.unlock()
    if locale == "":
        config_pending_proofs.erase(id)
        return
    var now = _ticks()
    var proof = config_pending_proofs.get(id)
    if proof == null or proof.text != text or proof.locale != locale or proof.epoch != epoch:
        if config_pending_proofs.size() >= 256 and not config_pending_proofs.has(id):
            return
        proof = {"ref":weakref(node), "entry":entry, "text":text, "locale":locale, "epoch":epoch, "since":now, "seen":now}
        config_pending_proofs[id] = proof
    proof.seen = now
    var observed = {}
    for key in config_pending_proofs.keys():
        var other = config_pending_proofs[key]
        var control = other.ref.get_ref()
        if control == null or other.epoch != epoch or now - other.seen > 500 or not _config_control_visible(control, other.entry):
            config_pending_proofs.erase(key)
        else:
            observed[other.locale] = true
    # A timer never grants authority: this point is reached only after the
    # same substantive line is re-observed on a still-visible control. Opposite
    # visible branches defer preparation; normal live translation never waits.
    catalog_mutex.lock()
    if observed.size() > 1:
        if config_active_locale != "":
            config_active_locale = ""
            language_revision += 1
    elif now - proof.since >= 250 and config_active_locale != locale:
        config_active_locale = locale
        language_revision += 1
    catalog_mutex.unlock()

func _config_clear_evidence():
    config_pending_proofs.clear()
    catalog_mutex.lock()
    if config_active_locale != "":
        config_active_locale = ""
        language_revision += 1
    catalog_mutex.unlock()

func _extract_text(path):
    var limit = 8388608 if path.get_extension().to_lower() in ["tscn", "tres", "json", "ini", "cfg"] else 262144
    var size = _file_size(path)
    if size < 0 or size > limit:
        _warning("文本文件不可读或超过读取上限：" + path)
        return
    var source = _read(path, limit)
    if source == "":
        if _read_bytes(path, limit).size() > 0:
            _warning("文本文件无法解析：" + path)
        return
    if path.get_extension().to_lower() in ["ini", "cfg"]:
        _config_catalog(source, path)
    elif path.get_extension().to_lower() == "po":
        _extract_po(source, path)
    elif path.get_extension().to_lower() == "json":
        var data = _json(source)
        if data != null:
            json_work.append({"value":data,"path":path,"key":"","depth":0,"accepted":false,"index":0})
    elif path.get_extension().to_lower() == "tres":
        _text_resource(source, path)
    elif path.get_extension().to_lower() == "gd":
        _mark_tool_script(source, path)
        _script_catalog(_script_text_tokens(source), path)
    else:
        var expression = RegEx.new()
        var kind = "script_tr"
        if path.get_extension().to_lower() == "tscn":
            kind = "scene"
            expression.compile("(?m)^(?:text|bbcode_text|tooltip_text|hint_tooltip|placeholder_text|dialog_text|window_title)\\s*=\\s*(\"(?:[^\"\\\\]|\\\\.)*\")")
        else:
            expression.compile("(?:tr|tr_n)\\s*\\(\\s*(\"(?:[^\"\\\\]|\\\\.)*\")")
        for found in expression.search_all(source):
            var literal = found.get_string(1).replace("\n", "\\n").replace("\r", "\\r")
            _catalog_add(_json(literal), path, str(found.get_start()), "", kind)


# Read script syntax as data only. Strings enter the catalog only when a known
# display assignment/call (or its bounded local constant dependency) uses them.
func _script_text_tokens(source):
    var lexer = RegEx.new()
    lexer.compile("(?s)\"\"\".*?\"\"\"|'''.*?'''|\"(?:[^\"\\\\]|\\\\.)*\"|'(?:[^'\\\\]|\\\\.)*'|#[^\\n]*|[A-Za-z_][A-Za-z_0-9]*|:=|==|!=|<=|>=|[+*/%!-]?=|[^\\s]")
    var tokens = []
    var line = 1
    var previous_end = 0
    for found in lexer.search_all(source):
        if tokens.size() >= 250000:
            return []
        line += source.substr(previous_end, found.get_start() - previous_end).count("\n")
        var token = found.get_string()
        previous_end = found.get_end()
        if token.begins_with("#"):
            continue
        var value = token
        var kind = "symbol"
        if token.begins_with('"') or token.begins_with("'"):
            var edge = 3 if token.begins_with('"""') or token.begins_with("'''") else 1
            value = token.substr(edge, token.length() - edge * 2).c_unescape()
            kind = "string"
        elif token.is_valid_identifier():
            kind = "id"
        tokens.append({"kind":kind,"value":value,"line":line})
        line += token.count("\n")
    return tokens

func _script_human_text(value, sentence = false):
    if not _valid(value):
        return false
    var trimmed = value.strip_edges()
    if trimmed in ["...", "…"] or (trimmed.length() == 1 and trimmed.ord_at(0) < 128) or trimmed.trim_suffix("x").is_valid_float():
        return false
    if trimmed.find("://") >= 0 or trimmed.begins_with("/") or trimmed.begins_with("\\"):
        return false
    for extension in [".png", ".jpg", ".webp", ".ogg", ".wav", ".tscn", ".scn", ".tres", ".res", ".gd", ".gdc", ".json", ".cfg"]:
        if trimmed.to_lower().ends_with(extension):
            return false
    # Machine keys and paths are not prose, including values in UI dictionaries.
    if trimmed.find(" ") < 0 and trimmed.find("\n") < 0 and (trimmed.find("_") >= 0 or trimmed.find("/") >= 0):
        return false
    if sentence:
        return (trimmed.length() >= 12 and trimmed.split(" ", false).size() >= 3) or (trimmed.length() >= 8 and (trimmed.find("。") >= 0 or trimmed.find("！") >= 0 or trimmed.find("？") >= 0))
    return true

func _text_map(data):
    # A flat ID -> sentence table is common for descriptions/dialogue. Do not
    # translate its identifiers, or interpret ordinary settings as a text table.
    if typeof(data) != TYPE_DICTIONARY or data.size() < 2 or data.size() > 20000:
        return false
    for key in data:
        if str(key).to_lower() in ["path", "file", "script", "url", "id", "key", "type"] or not _script_human_text(data[key], true):
            return false
    return true

func _script_expression_end(tokens, start):
    var depth = 0
    var at = start
    var line = tokens[start].line if start < tokens.size() else 0
    while at < tokens.size() and at - start < 20000:
        var value = tokens[at].value if tokens[at].kind == "symbol" else ""
        if depth == 0 and (tokens[at].line > line or value in [",", ";", ")", "]", "}"]):
            break
        if value in ["(", "[", "{"]:
            depth += 1
        elif value in [")", "]", "}"]:
            depth -= 1
        line = tokens[at].line
        at += 1
    return at

func _script_metadata_literal(tokens, at, start):
    var depth = 0
    var argument = 0
    for before in range(at - 1, max(start - 1, at - 512), -1):
        if tokens[before].kind != "symbol":
            continue
        var value = tokens[before].value
        if value in [")", "]", "}"]:
            depth += 1
        elif value in ["(", "[", "{"]:
            if depth > 0:
                depth -= 1
            elif value == "(" and before > 0:
                var call_name = tokens[before - 1].value
                return (call_name == "tr" and argument > 0) or (call_name == "tr_n" and argument > 1) or (call_name in ["get", "has", "set_item_text", "set_item_tooltip", "set_tab_title", "set_tab_tooltip", "set_column_title"] and argument == 0) or call_name in ["load", "preload", "get_node", "get_node_or_null"]
            else:
                return value == "[" and before > 0 and (tokens[before - 1].kind == "id" or tokens[before - 1].value in ["]", ")"])
        elif value == "," and depth == 0:
            argument += 1
    return false

func _script_catalog(tokens, path):
    if tokens != null:
        _script_usage(tokens, path)
    var definitions = {}
    var sinks = []
    var scope = ""
    # Only shared display sources can pretranslate without a reported locale.
    # Locale-selecting scripts retain their text but wait for runtime evidence.
    var display_kind = "script_display"
    var locale_selector = false
    var ambiguous_keys = {}
    for at in range(tokens.size()):
        var token = tokens[at]
        if token.kind == "id" and (str(token.value).to_lower().find("locale") >= 0 or str(token.value).to_lower().find("lang") >= 0):
            locale_selector = true
        if token.kind == "string" and str(token.value).to_lower() in ["no", "id"] and at + 2 < tokens.size() and tokens[at + 1].value == ":":
            var value = tokens[at + 2]
            if value.value in ["{", "["] or (value.kind == "string" and _script_human_text(value.value, true)):
                ambiguous_keys[str(token.value).to_lower()] = true
    for token in tokens:
        if token.kind == "string" and _locale_language(token.value) != "" and (not str(token.value).to_lower() in ["no", "id"] or locale_selector or ambiguous_keys.size() >= 2):
            display_kind = "script_display_unconfirmed"
            break
    for at in range(tokens.size()):
        if tokens[at].kind != "string" and tokens[at].value == "func" and at + 1 < tokens.size():
            scope = str(at) + ":" + tokens[at + 1].value
        tokens[at]["scope"] = scope
    for at in range(tokens.size()):
        var token = tokens[at]
        if token.kind == "symbol" and token.value in ["=", ":="] and at > 0 and tokens[at - 1].kind == "id":
            var name = tokens[at - 1].value
            for before in range(at - 1, max(-1, at - 10), -1):
                if tokens[before].line != token.line:
                    break
                if tokens[before].value in ["var", "const"] and before + 1 < at:
                    name = tokens[before + 1].value
                    break
            var span = {"start":at + 1,"end":_script_expression_end(tokens, at + 1),"depth":0}
            var member_assignment = at > 1 and tokens[at - 2].value == "."
            if not member_assignment:
                var definition_key = token.scope + "\u001f" + name
                if not definitions.has(definition_key):
                    definitions[definition_key] = []
                if definitions[definition_key].size() < 64:
                    definitions[definition_key].append(span)
            if member_assignment and name in ["text", "bbcode_text", "tooltip_text", "hint_tooltip", "placeholder_text", "dialog_text"]:
                sinks.append(span)
        elif token.kind == "id" and at + 1 < tokens.size() and tokens[at + 1].value == "(":
            var argument_count = 0
            if token.value in ["tr", "set_text", "set_bbcode", "append_text", "add_text", "set_tooltip_text", "set_placeholder", "set_placeholder_text", "add_item", "add_check_item", "add_radio_check_item", "add_tab", "set_tooltip", "add_separator"]:
                argument_count = 1
            elif token.value in ["tr_n", "set_item_text", "set_item_tooltip", "set_tab_title", "set_tab_tooltip", "set_column_title"]:
                argument_count = 2
            var drawing = token.value in ["draw_string", "draw_string_outline", "draw_multiline_string", "draw_multiline_string_outline"]
            if drawing:
                argument_count = 3
            var start = at + 2
            for ignored in range(argument_count):
                var end = _script_expression_end(tokens, start)
                if not drawing or ignored == 2:
                    sinks.append({"start":start,"end":end,"depth":0})
                if end >= tokens.size() or tokens[end].value != ",":
                    break
                start = end + 1
    var visited = {}
    var work = 0
    var inspected = 0
    while sinks.size() > 0 and work < 10000 and inspected < 500000:
        var span = sinks.pop_back()
        work += 1
        if span.depth > 8:
            continue
        var identity = str(span.start) + ":" + str(span.end)
        if visited.has(identity):
            continue
        visited[identity] = true
        for at in range(span.start, span.end):
            inspected += 1
            if inspected >= 500000:
                return
            var token = tokens[at]
            if token.kind == "string":
                # Dictionary keys, get_node paths and format-method arguments
                # are metadata, even inside a display expression.
                if at + 1 < span.end and tokens[at + 1].value == ":":
                    continue
                if at > 0 and tokens[at - 1].value in ["$", "^", "&"]:
                    continue
                if at > 1 and tokens[at - 1].value == "(" and tokens[at - 2].value in ["load", "preload", "get_node", "get_node_or_null"]:
                    continue
                if at > 1 and tokens[at - 1].value == "[" and (tokens[at - 2].kind == "id" or tokens[at - 2].value in ["]", ")"]):
                    continue
                if at > 1 and tokens[at - 1].value == "(" and tokens[at - 2].value in ["get", "has"]:
                    continue
                if _script_metadata_literal(tokens, at, span.start):
                    continue
                if _script_human_text(token.value):
                    _catalog_add(token.value, path, "line:" + str(token.line), "", display_kind)
            elif token.kind == "id":
                if (at > span.start and tokens[at - 1].value == ".") or (at + 1 < span.end and tokens[at + 1].value == "("):
                    continue
                var definition_key = token.scope + "\u001f" + token.value
                if not definitions.has(definition_key):
                    definition_key = "\u001f" + token.value
                if definitions.has(definition_key):
                    for definition in definitions[definition_key]:
                        sinks.append({"start":definition.start,"end":definition.end,"depth":span.depth + 1})


func _text_field(key):
    var lower = key.to_lower().replace("_", "")
    return lower in ["text", "bbcodetext", "tooltiptext", "hinttooltip", "placeholdertext", "message", "messages", "dialog", "dialogue", "dialogtext", "dialoguetext", "caption", "description", "desc", "questdescription", "itemdescription", "skilldescription", "objectivetext", "buttontext", "choicetext", "title", "body", "prompt", "choices", "options", "subtitle", "content", "sentence", "displayname"]

func _text_resource(source, path):
    if _text_translation_resource(source, path):
        return
    var lex = RegEx.new()
    lex.compile("\"(?:[^\"\\\\]|\\\\.)*\"|[A-Za-z_][A-Za-z_0-9]*|[{}\\[\\]:=,()]")
    var stack = []
    var previous = ""
    var accepted = false
    var count = 0
    for found in lex.search_all(source):
        count += 1
        if count > 500000:
            _warning("文本资源字段超过读取上限：" + path)
            return
        var token = found.get_string()
        if token in ["=", ":"]:
            accepted = _text_field(previous)
        elif token in ["{", "[", "("]:
            stack.append({"kind":token,"accepted":accepted})
            accepted = accepted and token == "["
        elif token in ["}", "]", ")"]:
            if stack.size() > 0:
                stack.pop_back()
            accepted = false
        elif token == ",":
            accepted = stack.size() > 0 and stack[-1].kind == "[" and stack[-1].accepted
        else:
            var value = _json(token.replace("\n", "\\n").replace("\r", "\\r")) if token.begins_with("\"") else token
            if accepted and token.begins_with("\""):
                _catalog_add(value, path, str(found.get_start()), "", "resource_text")
            previous = str(value)
            accepted = false

func _text_translation_resource(source, path):
    var header = RegEx.new()
    header.compile('\\[gd_resource[^\\n]*type="(?:Translation|OptimizedTranslation|PHashTranslation)"')
    if header.search(source) == null:
        return false
    var locale = _path_language(path)
    var locale_expression = RegEx.new()
    locale_expression.compile('(?m)^locale\\s*=\\s*"([^"]+)"')
    var locale_match = locale_expression.search(source)
    if locale_match != null:
        locale = locale_match.get_string(1)
    var messages = RegEx.new()
    messages.compile('(?m)^messages\\s*=\\s*')
    var found = messages.search(source)
    if found == null:
        return true
    # Translation resources are data, not scripts. Parse only their bounded
    # literal message table; never load a resource or execute constructors.
    # Godot 3 saves alternating strings, while Godot 4.6 saves context/key and
    # plural-form StringName arrays. Older plain string dictionaries still work.
    var tokens = _translation_tokens(source, found.get_end())
    var cursor = {"at": 0, "bad": false}
    var table = _translation_literal(tokens, cursor, 0)
    var rows = []
    if not cursor.bad and cursor.at == tokens.size():
        rows = _translation_rows(table)
    if cursor.bad or rows == null:
        _warning("翻译资源消息表无法解析：" + path)
        return true
    for row in rows:
        _catalog_add(row.value, path, row.key, locale, "translation_text")
    return true

func _translation_tokens(source, start):
    var tokens = []
    var at = start
    var depth = 0
    var opened = false
    while at < source.length() and tokens.size() < 400000:
        if tokens.size() % 128 == 0:
            catalog_mutex.lock()
            var cancelled = scan_stop
            catalog_mutex.unlock()
            if cancelled:
                return []
        var c = source.substr(at, 1)
        if c in [" ", "\t", "\r", "\n"]:
            at += 1
            continue
        if c == "&":
            # StringName's serialized prefix is allowed only before a string.
            at += 1
            if at >= source.length() or source.substr(at, 1) != '"':
                return []
            c = '"'
        if c == '"':
            var begin = at
            at += 1
            var closed = false
            while at < source.length():
                c = source.substr(at, 1)
                if c == "\\":
                    at += 2
                elif c == '"':
                    at += 1
                    closed = true
                    break
                else:
                    at += 1
            if not closed:
                return []
            var literal = source.substr(begin, at - begin).replace("\n", "\\n").replace("\r", "\\r").replace("\t", "\\t")
            var value = _json(literal)
            if typeof(value) != TYPE_STRING:
                return []
            tokens.append({"kind": "string", "value": value})
            continue
        if c in ["{", "[", "("]:
            opened = true
            depth += 1
            if depth > 8:
                return []
            tokens.append(c)
            at += 1
            continue
        if c in ["}", "]", ")"]:
            depth -= 1
            if depth < 0:
                return []
            tokens.append(c)
            at += 1
            if opened and depth == 0:
                return tokens
            continue
        if c in [",", ":"]:
            tokens.append(c)
            at += 1
            continue
        var matched = false
        for constructor in ["PoolStringArray", "PackedStringArray"]:
            if source.substr(at, constructor.length()) == constructor:
                tokens.append(constructor)
                at += constructor.length()
                matched = true
                break
        if not matched:
            return []
    return []

func _translation_at(tokens, at, value):
    return at < tokens.size() and typeof(tokens[at]) == TYPE_STRING and tokens[at] == value

func _translation_literal(tokens, cursor, depth):
    if cursor.bad or depth > 8 or cursor.at >= tokens.size():
        cursor.bad = true
        return null
    var token = tokens[cursor.at]
    cursor.at += 1
    if typeof(token) == TYPE_DICTIONARY:
        return token
    if token in ["PoolStringArray", "PackedStringArray"]:
        if not _translation_at(tokens, cursor.at, "("):
            cursor.bad = true
            return null
        cursor.at += 1
        token = "("
    if not token in ["{", "[", "("]:
        cursor.bad = true
        return null
    var close = "}" if token == "{" else ("]" if token == "[" else ")")
    var values = []
    while cursor.at < tokens.size() and not _translation_at(tokens, cursor.at, close):
        var item = _translation_literal(tokens, cursor, depth + 1)
        if cursor.bad:
            return null
        if token == "{":
            if not _translation_at(tokens, cursor.at, ":"):
                cursor.bad = true
                return null
            cursor.at += 1
            var value = _translation_literal(tokens, cursor, depth + 1)
            if cursor.bad:
                return null
            values.append({"key": item, "value": value})
        else:
            values.append(item)
        if _translation_at(tokens, cursor.at, ","):
            cursor.at += 1
        elif not _translation_at(tokens, cursor.at, close):
            cursor.bad = true
            return null
    if not _translation_at(tokens, cursor.at, close):
        cursor.bad = true
        return null
    cursor.at += 1
    return {"kind": "map" if token == "{" else "array", "values": values}

func _translation_rows(table):
    if typeof(table) != TYPE_DICTIONARY:
        return null
    var rows = []
    if table.kind == "array":
        if table.values.size() % 2 != 0:
            return null
        for at in range(0, table.values.size(), 2):
            if table.values[at].kind != "string" or table.values[at + 1].kind != "string":
                return null
            rows.append({"key": table.values[at].value, "value": table.values[at + 1].value})
        return rows
    if table.kind != "map":
        return null
    for pair in table.values:
        var key = ""
        if pair.key.kind == "string":
            key = pair.key.value
        elif pair.key.kind == "array" and pair.key.values.size() == 2 and pair.key.values[0].kind == "string" and pair.key.values[1].kind == "string":
            key = str(pair.key.values[0].value.length()) + ":" + pair.key.values[0].value + pair.key.values[1].value
        else:
            return null
        if pair.value.kind == "string":
            rows.append({"key": key, "value": pair.value.value})
        elif pair.value.kind == "array":
            for at in range(pair.value.values.size()):
                if pair.value.values[at].kind != "string":
                    return null
                rows.append({"key": key + "#" + str(at), "value": pair.value.values[at].value})
        else:
            return null
    return rows

func _file_size(path):
    var f = File.new()
    if f.open(path, File.READ) != OK:
        return -1
    var length = f.get_len()
    f.close()
    return length
func _extract_po(source, path):
    var locale = _path_language(path)
    var locale_header = RegEx.new()
    locale_header.compile("Language: ([A-Za-z_@-]+)")
    var found_locale = locale_header.search(source)
    if found_locale != null:
        locale = _locale_language(found_locale.get_string(1))
    var key = ""
    var value = ""
    var field = ""
    for line in (source + "\n").split("\n"):
        var trimmed = line.strip_edges()
        if trimmed == "":
            if key != "":
                if value != "":
                    _catalog_add(value, path, key, locale, "gettext")
                var original_language = _text_language(key)
                _catalog_add(key, path, key, original_language, "gettext_source")
            key = ""
            value = ""
            field = ""
        elif trimmed.begins_with("msgid "):
            field = "key"
            var decoded = _json(trimmed.substr(6))
            key = decoded if typeof(decoded) == TYPE_STRING else ""
        elif trimmed.begins_with("msgstr ") or trimmed.begins_with("msgstr[0] "):
            field = "value"
            var quote = trimmed.find("\"")
            var decoded = _json(trimmed.substr(quote)) if quote >= 0 else null
            value = decoded if typeof(decoded) == TYPE_STRING else ""
        elif trimmed.begins_with("\""):
            var decoded = _json(trimmed)
            if typeof(decoded) == TYPE_STRING:
                if field == "key":
                    key += decoded
                elif field == "value":
                    value += decoded

func _json_step():
    var task = json_work.pop_back()
    var data = task.value
    if task.depth > 16:
        return
    if typeof(data) == TYPE_STRING:
        if task.accepted:
            _catalog_add(data, task.path, task.key, task.get("locale", ""), "json")
    elif typeof(data) == TYPE_ARRAY or typeof(data) == TYPE_DICTIONARY:
        if task.index >= min(data.size(), 20000):
            return
        var child = task.index
        var accepted = task.accepted
        var locale = task.get("locale", "")
        var language_values = task.get("language_values", false)
        if typeof(data) == TYPE_DICTIONARY:
            if not task.has("keys"):
                task.keys = data.keys()
                task.text_map = _text_map(data)
                for locale_field in ["locale", "language", "lang"]:
                    if data.has(locale_field) and typeof(data[locale_field]) == TYPE_STRING:
                        var declared_locale = _locale_language(data[locale_field])
                        if declared_locale != "":
                            locale = declared_locale
                            task["locale"] = locale
                            break
                var language_keys = {}
                var clear_map = true
                for candidate in task.keys:
                    var candidate_language = _locale_language(str(candidate))
                    if candidate_language != "" and typeof(data[candidate]) in [TYPE_STRING, TYPE_ARRAY, TYPE_DICTIONARY]:
                        language_keys[candidate_language] = true
                    elif not str(candidate) in ["key", "context", "comment"]:
                        clear_map = false
                # Business objects with id/no/name are not language dictionaries.
                task.language_map = language_keys.size() >= 2 or (clear_map and language_keys.size() >= 1)
            child = task.keys[task.index]
            var child_locale = _locale_language(str(child))
            if child_locale != "" and (task.language_map or not child_locale in ["id", "no"] or typeof(data[child]) in [TYPE_DICTIONARY, TYPE_ARRAY] or _script_human_text(data[child], true)):
                locale = child_locale
                language_values = true
                accepted = true
            else:
                accepted = language_values or task.text_map or _text_field(str(child))
        task.index += 1
        json_work.append(task)
        json_work.append({"value":data[child],"path":task.path,"key":task.key+"/"+str(child),"depth":task.depth+1,"accepted":accepted,"index":0,"locale":locale,"language_values":language_values})

func _optimized_step():
    # Original keys are absent in optimized resources. Read values for pretranslation,
    # then use the game's TranslationServer resolution when the real key is displayed.
    var work = optimized_work
    var buckets = work.buckets
    var strings = work.strings
    var index = work.index
    if index + 2 > buckets.size():
        optimized_work = {}
        return
    var count = int(buckets[index])
    if count < 0 or count > 100000 or index + 2 + count * 4 > buckets.size():
        _warning("压缩语言表结构无法读取：" + work.path)
        optimized_work = {}
        return
    if work.row >= count:
        work.index += 2 + count * 4
        work.row = 0
        return
    var position = index + 2 + work.row * 4
    work.row += 1
    var offset = int(buckets[position + 1])
    var length = int(buckets[position + 2])
    var raw_length = int(buckets[position + 3])
    if offset < 0 or length < 0 or raw_length < 0 or raw_length > 24000 or offset + length > strings.size():
        catalog_skipped += 1
        return
    var data = []
    for at in range(offset, offset + length):
        data.append(strings[at])
    var value = _decode(data) if length == raw_length else _smaz(data, raw_length)
    _catalog_add(value, work.path, "", work.locale, "optimized_value")

func _decode(data):
    while data.size() > 0 and data[data.size() - 1] == 0:
        data.pop_back()
    return _bytes(data).get_string_from_utf8()

func _smaz(data, expected):
    var output = []
    var position = 0
    while position < data.size() and output.size() <= expected:
        var code = int(data[position])
        position += 1
        if code < 254:
            for byte in _utf8(SMAZ[code]):
                output.append(byte)
        elif code == 254:
            if position >= data.size():
                return ""
            output.append(data[position])
            position += 1
        else:
            if position >= data.size():
                return ""
            var count = int(data[position]) + 1
            position += 1
            if position + count > data.size():
                return ""
            for i in range(count):
                output.append(data[position + i])
            position += count
    return _decode(output) if output.size() == expected else ""

func _collect(node):
    _added(node)
    for child in node.get_children():
        _collect(child)

func _added(node):
    if not collection_started and not enabled and not preparing and not independent_font:
        return
    _slot_added(node)
    if node == self or node.has_meta("fusion_rich_display") or (node.get_parent() != null and node.get_parent().has_meta("fusion_rich_display")) or known.has(node.get_instance_id()) or entries.size() >= 20000:
        return
    _discard_cloned_display(node)
    var properties = []
    if node is Label or (node is Button and not node is OptionButton):
        properties.append("text")
    elif node is RichTextLabel:
        properties.append("bbcode_text" if node.bbcode_enabled and node.bbcode_text != "" else "text")
    elif node is LineEdit:
        properties.append("placeholder_text")
    if node is WindowDialog:
        properties.append("window_title")
    elif node is GraphNode:
        properties.append("title")
    if node is Control:
        properties.append("hint_tooltip")
    if properties.size() == 0:
        return
    known[node.get_instance_id()] = true
    for property in properties:
        var value = str(node.get(property))
        var entry = {"id": node.get_instance_id(), "ref": weakref(node), "property": property, "source": value, "last": value, "fonts": {}}
        entries.append(entry)

# Collection text lives behind item APIs, not the node's text property. Keep
# only weak references and re-read the current slot before using a cache hit.
# Indexed items can move: a unique owned text can follow a reorder; ambiguous
# equal translations are never installed for different originals in one list.
func _slot_added(node):
    if node is PopupMenu and node.get_parent() is OptionButton:
        return
    if not (node is PopupMenu or node is OptionButton or node is ItemList or node is Tree or (node is Tabs or node is TabContainer)):
        return
    var id = node.get_instance_id()
    if slot_known.has(id) or slot_groups.size() >= 2000:
        return
    slot_known[id] = true
    var group = {"id":id,"ref":weakref(node),"property":"items","fonts":{},"rows":{},"owned":{},"next":0,"cycle":0,"tree_ref":null,"column":0,"cleanup":[],"cleanup_at":0,"cleanup_owned":{}}
    slot_groups.append(group)

func _slot_read(node, row):
    var tip = row.get("tip", false)
    if node is Tree:
        if row.index >= node.columns:
            return null
        if row.has("heading"):
            return node.get_column_title(row.index)
        var item = row.ref.get_ref()
        if item == null:
            return null
        if tip:
            return item.get_tooltip(row.index)
        # Range cells store comma-separated choices with game-defined IDs.
        if not item.get_cell_mode(row.index) in [TreeItem.CELL_MODE_STRING, TreeItem.CELL_MODE_CHECK]:
            return null
        return item.get_text(row.index)
    if (node is Tabs or node is TabContainer):
        if row.index >= node.get_tab_count():
            return null
        return node.get_tab_title(row.index)
    if row.index >= node.get_item_count():
        return null
    if tip:
        return node.get_item_tooltip(row.index)
    return node.get_item_text(row.index)

func _slot_write(node, row, text):
    var tip = row.get("tip", false)
    if node is Tree:
        if row.has("heading"):
            node.set_column_title(row.index, text)
            return
        var item = row.ref.get_ref()
        if item != null and row.index < node.columns:
            if tip:
                item.set_tooltip(row.index, text)
            else:
                item.set_text(row.index, text)
    elif (node is Tabs or node is TabContainer):
        node.set_tab_title(row.index, text)
    elif tip:
        node.set_item_tooltip(row.index, text)
    else:
        node.set_item_text(row.index, text)

func _slot_cycle(group, node):
    group.cleanup = group.rows.keys()
    group.cleanup_at = 0
    group.cleanup_owned = {}
    if group.cleanup.empty():
        _slot_cycle_ready(group, node)

func _slot_cycle_ready(group, node):
    group.owned = group.cleanup_owned
    group.cleanup = []
    group.cycle += 1
    group.next = 0
    group.column = 0
    var item = node.get_root() if node is Tree else null
    group.tree_ref = weakref(item) if item != null else null

func _slot_step(group, node):
    # Reclaim stale rows and rebuild ownership a row at a time. A large menu's
    # cycle boundary must not add an unbudgeted full-table walk to a draw frame.
    if not group.cleanup.empty():
        var key = group.cleanup[group.cleanup_at]
        var row = group.rows[key]
        if row.cycle < group.cycle:
            group.rows.erase(key)
            slot_rows -= 1
        elif row.last != row.source:
            group.cleanup_owned[row.last] = row.source
        group.cleanup_at += 1
        if group.cleanup_at >= group.cleanup.size():
            _slot_cycle_ready(group, node)
        return
    if group.cycle == 0:
        _slot_cycle(group, node)
    var row
    var key
    if node is Tree:
        if node.are_column_titles_visible() and group.next < node.columns:
            var column = group.next
            group.next += 1
            _slot_bind(group, node, "heading:" + str(column), {"index":column, "heading":true})
            return
        var item = group.tree_ref.get_ref() if group.tree_ref != null else null
        if item == null:
            _slot_cycle(group, node)
            return
        key = str(item.get_instance_id()) + ":" + str(group.column)
        row = {"ref":weakref(item),"index":group.column}
        group.column += 1
        if group.column >= node.columns:
            group.column = 0
            var next = item.get_next_visible()
            group.tree_ref = weakref(next) if next != null else null
    else:
        var count = node.get_tab_count() if (node is Tabs or node is TabContainer) else node.get_item_count()
        if group.next >= count:
            _slot_cycle(group, node)
            return
        key = group.next
        row = {"index":group.next}
        group.next += 1
    _slot_bind(group, node, key, row)
    if not is_instance_valid(node):
        return
    if node is Tabs or node is TabContainer:
        return
    var hover = row.duplicate()
    hover.tip = true
    _slot_bind(group, node, "tip:" + str(key), hover)

func _slot_bind(group, node, key, row):
    var current = _slot_read(node, row)
    if current == null or (current == "" and not group.rows.has(key)):
        return
    if not group.rows.has(key):
        if slot_rows >= 20000:
            slot_limit_hits += 1
            return
        row.source = group.owned.get(current, current)
        row.last = current
        group.rows[key] = row
        slot_rows += 1
    row = group.rows[key]
    row.cycle = group.cycle
    if current != row.last:
        row.source = group.owned.get(current, current)
    var result = row.source
    if _valid(result):
        var localized = str(TranslationServer.translate(result))
        var translated = _menu_lookup(localized, node if node is PopupMenu or node is OptionButton else null)
        if translated == null and localized != result:
            translated = _menu_lookup(result, node if node is PopupMenu or node is OptionButton else null)
        if translated != null:
            result = translated
        elif pending.size() < 4096:
            pending[localized] = true
    if result != row.source and group.owned.has(result) and group.owned[result] != row.source:
        result = row.source
    if result != current:
        _slot_write(node, row, result)
        if not is_instance_valid(node) or _slot_read(node, row) != result:
            return
        _redraw_viewport(node.get_viewport())
    row.last = result
    if result != row.source:
        group.owned[result] = row.source
        _font(node, group, result)

func _slots_refresh():
    var began = OS.get_ticks_usec()
    if not enabled:
        # Explicit disable/exit restores only values that still equal ours.
        for group in slot_groups:
            var node = group.ref.get_ref()
            if node == null:
                continue
            for row in group.rows.values():
                var current = _slot_read(node, row)
                if current != null and group.owned.has(current):
                    _slot_write(node, row, group.owned[current])
            if is_instance_valid(node):
                _font(node, group, "")
            slot_rows -= group.rows.size()
            group.rows.clear()
            group.owned.clear()
            group.cleanup.clear()
            group.cleanup_owned.clear()
            group.cycle = 0
        return
    var count = 0
    var finished = {}
    while finished.size() < slot_groups.size() and not slot_groups.empty() and count < 128:
        slot_cursor %= slot_groups.size()
        var group = slot_groups[slot_cursor]
        var node = group.ref.get_ref()
        if node == null:
            slot_rows -= group.rows.size()
            slot_known.erase(group.id)
            slot_groups.remove(slot_cursor)
        else:
            if not finished.has(group.id) and node.is_inside_tree() and node.get_viewport() != null:
                var before = group.cycle
                _slot_step(group, node)
                if group.cycle != before and before > 0:
                    finished[group.id] = true
            else:
                finished[group.id] = true
            slot_cursor += 1
        count += 1
        if OS.get_ticks_usec() - began >= 2000:
            break
    slot_max_ms = max(slot_max_ms, (OS.get_ticks_usec() - began) / 1000.0)

# A duplicated game label can inherit our transparent parent and display child.
# Remove only a copied display, and restore paint only while it is still ours.
func _discard_cloned_display(node):
    if not (node is Label or node is RichTextLabel):
        return
    for child in node.get_children():
        if not child is CanvasItem or not child.has_meta("fusion_rich_display") or not child.has_meta("fusion_text_owner_id"):
            continue
        if child.get_meta("fusion_text_owner_id") == node.get_instance_id():
            continue
        if child.has_meta("fusion_text_hidden_modulate") and child.has_meta("fusion_text_original_modulate") and node.self_modulate == child.get_meta("fusion_text_hidden_modulate"):
            node.self_modulate = child.get_meta("fusion_text_original_modulate")
        child.hide()
        child.queue_free()

func _font_style_changed(entry):
    entry.font_style_dirty = true
    entry.rich_style_dirty = true

# Owned display controls prevent translated text from changing game-owned
# minimum sizes. Only the viewport and actual clipping ancestors limit it.
func _text_bounds(node):
    # Clipping belongs to the renderer. Scrolling must not reshape the child.
    return Rect2(Vector2.ZERO, node.rect_size) if node.is_inside_tree() else Rect2()

func _rich_scrolls(node):
    var bar = node.get_v_scroll()
    return node.scroll_active and bar.visible and bar.max_value > bar.page + 1.0

func _label_release(node, entry):
    if not entry.has("label_display"):
        return
    var display = entry.label_display.get_ref()
    if node.self_modulate == entry.label_hidden_modulate:
        node.self_modulate = entry.label_original_modulate
    if display != null:
        display.hide()
        display.queue_free()
    entry.erase("label_display")
    entry.erase("label_fonts")

func _rich_signal(value, original_ref, signal_name):
    var original = original_ref.get_ref()
    if original != null:
        original.emit_signal(signal_name, value)

func _label_present(node, entry, text):
    var bounds = _text_bounds(node)
    if bounds.size.x <= 1 or bounds.size.y <= 1:
        # Never leave the game text transparent when no replacement can draw.
        _label_release(node, entry)
        return
    var rich = node is RichTextLabel
    var display = entry.label_display.get_ref() if entry.has("label_display") else null
    if display == null:
        display = RichTextLabel.new() if rich else Label.new()
        display.name = "FusionTranslatedText" if rich else "FusionTranslatedLabel"
        display.set_message_translation(false)
        display.set_meta("fusion_rich_display", true)
        display.mouse_filter = Control.MOUSE_FILTER_IGNORE
        display.focus_mode = Control.FOCUS_NONE
        display.rect_clip_content = true
        if not rich:
            display.clip_text = true
        if not entry.has("label_display") or node.self_modulate != entry.label_hidden_modulate:
            entry.label_original_modulate = node.self_modulate
            entry.label_hidden_modulate = Color(node.self_modulate.r, node.self_modulate.g, node.self_modulate.b, 0)
        entry.label_display = weakref(display)
        entry.label_fonts = {"property":"text", "fonts":{}}
        entry.label_layout_key = []
        node.add_child(display)
        if rich:
            entry.rich_scroll_original = 0.0
            entry.rich_scroll_display = 0.0
            for signal_name in ["meta_clicked", "meta_hover_started", "meta_hover_ended"]:
                if display.has_signal(signal_name):
                    display.connect(signal_name, self, "_rich_signal", [weakref(node), signal_name])
    if node.self_modulate != entry.label_hidden_modulate:
        entry.label_original_modulate = node.self_modulate
        entry.label_hidden_modulate = Color(node.self_modulate.r, node.self_modulate.g, node.self_modulate.b, 0)
    node.self_modulate = entry.label_hidden_modulate
    display.self_modulate = entry.label_original_modulate
    display.set_meta("fusion_text_owner_id", node.get_instance_id())
    display.set_meta("fusion_text_original_modulate", entry.label_original_modulate)
    display.set_meta("fusion_text_hidden_modulate", entry.label_hidden_modulate)
    var names = ["normal_font", "bold_font", "italics_font", "bold_italics_font"] if rich else ["font"]
    var style = []
    for name in names:
        style.append([node.get_font(name), _font_signature(node.get_font(name))])
    for name in ["default_color", "font_shadow_color"] if rich else ["font_color", "font_color_shadow"]:
        style.append(node.get_color(name))
    style.append(node.get_constant("line_separation" if rich else "line_spacing"))
    var key = [text, bounds, style, node.bbcode_enabled if rich else node.autowrap, _rich_scrolls(node) if rich else node.align, 0 if rich else node.valign]
    if key != entry.label_layout_key:
        display.theme = node.theme
        entry.label_fonts.fonts.clear()
        for name in names:
            display.add_font_override(name, node.get_font(name))
        for name in ["default_color", "font_shadow_color", "selection_color", "selected_font_color"] if rich else ["font_color", "font_color_shadow"]:
            display.add_color_override(name, node.get_color(name))
        for name in ["line_separation", "shadow_offset_x", "shadow_offset_y", "shadow_as_outline"] if rich else ["line_spacing", "shadow_offset_x", "shadow_offset_y", "shadow_as_outline"]:
            display.add_constant_override(name, node.get_constant(name))
        if rich:
            display.bbcode_enabled = node.bbcode_enabled
            display.scroll_active = _rich_scrolls(node)
            display.bbcode_text = text if node.bbcode_enabled else ""
            if not node.bbcode_enabled:
                display.text = text
        else:
            display.align = node.align
            display.valign = node.valign
            display.uppercase = node.uppercase
            display.text = text
        _font(display, entry.label_fonts, text)
        _label_fit(node, display, bounds, entry.label_fonts.get("font_cjk", false))
        entry.label_layout_key = key
        _redraw_viewport(node.get_viewport())
    display.percent_visible = node.percent_visible
    if node.visible_characters > 0 and display.visible_characters == 0 and text != "":
        display.visible_characters = 1
    display.visible = bounds.size.x > 1 and bounds.size.y > 1
    if rich:
        display.selection_enabled = node.selection_enabled
        display.mouse_filter = Control.MOUSE_FILTER_PASS if node.selection_enabled or (node.bbcode_enabled and text.find("[url") >= 0) else Control.MOUSE_FILTER_IGNORE
        var original_scroll = node.get_v_scroll()
        var translated_scroll = display.get_v_scroll()
        var original_range = max(0.0, original_scroll.max_value - original_scroll.page)
        var translated_range = max(0.0, translated_scroll.max_value - translated_scroll.page)
        if original_scroll.value != entry.rich_scroll_original:
            translated_scroll.value = original_scroll.value / original_range * translated_range if original_range > 0 else 0.0
        elif translated_scroll.value != entry.rich_scroll_display:
            original_scroll.value = translated_scroll.value / translated_range * original_range if translated_range > 0 else 0.0
        entry.rich_scroll_original = original_scroll.value
        entry.rich_scroll_display = translated_scroll.value

func _label_fit(node, display, bounds, cjk):
    var rich = node is RichTextLabel
    var names = ["normal_font", "bold_font", "italics_font", "bold_italics_font"] if rich else ["font"]
    var base_sizes = {}
    for name in names:
        var font = display.get_font(name)
        if font is DynamicFont:
            var owned = font.duplicate()
            if cjk:
                owned.outline_size = min(owned.outline_size, max(1, int(floor(owned.size / 8.0))))
            display.add_font_override(name, owned)
            base_sizes[name] = owned.size
    var font = display.get_font(names[0])
    var padding = font.outline_size if font is DynamicFont else 0
    bounds = Rect2(bounds.position + Vector2(padding, padding), Vector2(max(1.0, bounds.size.x - padding * 2), max(1.0, bounds.size.y - padding * 2)))
    if not rich:
        var original_height = font.get_height()
        var minimum_height = original_height
        var long_line = false
        for line in display.text.split("\n"):
            long_line = long_line or font.get_string_size(line).x > bounds.size.x
        if font is DynamicFont:
            var original_size = font.size
            font.size = min(original_size, max(10, int(floor(original_size * 0.4))))
            minimum_height = font.get_height()
            font.size = original_size
        display.autowrap = node.autowrap or bounds.size.y >= original_height * 1.8 or (long_line and bounds.size.y >= minimum_height * 1.8)
    display.rect_position = bounds.position
    display.rect_size = bounds.size
    if rich and base_sizes.has("normal_font"):
        var base = base_sizes.normal_font
        var low = 1
        var high = base
        var candidate = base
        var best = 1
        while low <= high:
            for name in base_sizes:
                display.get_font(name).size = max(1, int(round(base_sizes[name] * float(candidate) / base)))
            if display.scroll_active or display.get_content_height() <= bounds.size.y:
                best = candidate
                low = candidate + 1
            else:
                high = candidate - 1
            candidate = int((low + high) / 2.0)
        for name in base_sizes:
            display.get_font(name).size = max(1, int(round(base_sizes[name] * float(best) / base)))
        display.rect_size = bounds.size
        return
    # Shape in the real Godot control, including CJK fallback and hard lines.
    for ignored in range(8):
        var width = float(display.get_content_height()) if rich else 0.0
        var height = float(display.get_content_height()) if rich else display.get_line_count() * (font.get_height() + display.get_constant("line_spacing"))
        if not rich:
            for line in display.text.split("\n"):
                width = max(width, font.get_string_size(line).x)
            if display.autowrap:
                width = min(width, bounds.size.x)
        var ratio = min(1.0, max(1.0, bounds.size.x) / max(1.0, width)) if not rich else 1.0
        if not rich or not display.scroll_active:
            ratio = min(ratio, max(1.0, bounds.size.y) / max(1.0, height))
        if ratio >= 0.99:
            break
        var changed = false
        for name in base_sizes:
            var owned = display.get_font(name)
            var minimum = 1 if rich else min(base_sizes[name], max(10, int(floor(base_sizes[name] * 0.4))))
            var size = max(minimum, int(floor(owned.size * ratio)))
            changed = changed or size != owned.size
            owned.size = size
            if cjk:
                owned.outline_size = min(owned.outline_size, max(1, int(floor(size / 8.0))))
        if not changed:
            break
        display.rect_size = bounds.size
    if not rich:
        display.max_lines_visible = -1
    display.rect_size = bounds.size
    if not rich:
        display.visible_characters = -1
        for ignored in range(32):
            if display.get_visible_line_count() >= display.get_line_count():
                break
            var changed = false
            for name in base_sizes:
                var owned = display.get_font(name)
                var minimum = 1 if rich else min(base_sizes[name], max(10, int(floor(base_sizes[name] * 0.4))))
                if owned.size > minimum:
                    owned.size -= 1
                    changed = true
            if not changed:
                break
            display.rect_size = bounds.size

func _button_release(node, entry):
    if not entry.has("button_layout"):
        return
    var state = entry.button_layout
    if state.has("owned_minimum") and node.rect_min_size == state.owned_minimum:
        node.rect_min_size = state.original_minimum
    if node.clip_text == true:
        node.clip_text = state.original_clip
    if state.has("owned_font") and node.get_font("font") == state.owned_font:
        if state.original_font == null:
            node.remove_font_override("font")
        else:
            node.add_font_override("font", state.original_font)
    entry.erase("button_layout")

func _button_prepare(node, entry, active):
    if not active:
        _button_release(node, entry)
        return
    if not entry.has("button_layout"):
        entry.button_layout = {"original_clip":node.clip_text}
        # Even an ordinary Control can anchor against the label's width.
        # clip_text drops that intrinsic minimum on the next layout pass.
        if node.get_parent() is Container or not node.clip_text:
            entry.button_layout.original_minimum = node.rect_min_size
            entry.button_layout.owned_minimum = node.get_combined_minimum_size()
            node.rect_min_size = entry.button_layout.owned_minimum
    var state = entry.button_layout
    if not node.clip_text:
        state.original_clip = false
    if state.has("owned_font") and node.get_font("font") != state.owned_font:
        # Adopt a replacement even when it has the previous nominal size.
        state.erase("owned_font")
        state.erase("key")
    state.bounds = _text_bounds(node)
    state.control_size = node.rect_size
    node.clip_text = true

# A small canvas may be scaled up by the game. Measure the actual hinted
# glyphs at each size, never the game's shared font or a proportional guess.
func _button_fitted_size(font, text, available, desired):
    var lower = min(desired, max(5, int(ceil(desired * 0.5))))
    var upper = desired
    var chosen = lower
    var size = desired
    var lines = text.split("\n")
    while lower <= upper:
        font.size = size
        var fits = lines.size() * font.get_height() <= available.y + 0.01
        for line in lines:
            if not fits or font.get_string_size(line).x > available.x + 0.01:
                fits = false
                break
        if fits:
            chosen = size
            lower = size + 1
        else:
            upper = size - 1
        size = int((lower + upper) / 2)
    return chosen

func _button_fit(node, entry, text):
    if not entry.has("button_layout"):
        return
    var state = entry.button_layout
    if not state.has("owned_font"):
        var base = node.get_font("font")
        if not base is DynamicFont:
            return
        state.original_font = base if node.has_font_override("font") else null
        state.base_size = base.size
        state.owned_font = base.duplicate()
        node.add_font_override("font", state.owned_font)
    var font = state.owned_font
    var available = state.bounds.size - node.get_stylebox("normal").get_minimum_size()
    if node.icon != null:
        available.x -= node.icon.get_width() + node.get_constant("hseparation")
    var key = [text, available, state.base_size]
    if state.get("key", []) != key:
        font.size = _button_fitted_size(font, text, available, state.base_size)
        state.key = key
    if node.rect_size != state.control_size:
        node.rect_size = state.control_size

func _font_signature(font):
    if font is DynamicFont:
        return [font.font_data, font.size, font.outline_size, font.outline_color, font.use_filter, font.use_mipmaps, font.get_spacing(0), font.get_spacing(1), font.get_spacing(2), font.get_spacing(3), font.get_fallback_count()]
    return [font.get_height(), font.get_ascent()]

func _font_u16(data, offset):
    return int(data[offset]) * 256 + int(data[offset + 1])

func _font_u32(data, offset):
    return int(data[offset]) * 16777216 + int(data[offset + 1]) * 65536 + int(data[offset + 2]) * 256 + int(data[offset + 3])

func _font_directory_valid(data):
    # Native font loaders may accept malformed data and silently use a fallback.
    # Bound and inspect the SFNT directory before replacing the working font.
    var size = data.size()
    if size < 12:
        return false
    var base = 0
    if _font_u32(data, 0) == 0x74746366:
        var faces = _font_u32(data, 8)
        if faces < 1 or faces > 4096 or 12 + faces * 4 > size:
            return false
        base = _font_u32(data, 12)
    if base < 0 or base + 12 > size:
        return false
    var magic = _font_u32(data, base)
    if not magic in [0x00010000, 0x4F54544F, 0x74727565]:
        return false
    var count = _font_u16(data, base + 4)
    if count < 1 or count > 256 or base + 12 + count * 16 > size:
        return false
    var tables = {}
    for index in range(count):
        var record = base + 12 + index * 16
        var tag = _font_u32(data, record)
        var offset = _font_u32(data, record + 8)
        var length = _font_u32(data, record + 12)
        if tables.has(tag) or offset > size or length > size - offset:
            return false
        tables[tag] = length
    # cmap, head, hhea, hmtx, maxp and name must contain real records.
    for tag in [0x636D6170, 0x68656164, 0x68686561, 0x686D7478, 0x6D617870, 0x6E616D65]:
        if int(tables.get(tag, 0)) < 4:
            return false
    return tables.has(0x676C7966) or tables.has(0x43464620) or tables.has(0x43464632)

func _load_font_file(path):
    if not path.get_extension().to_lower() in ["ttf", "otf", "ttc"]:
        return null
    var file = File.new()
    if file.open(path, File.READ) != OK:
        return null
    var size = file.get_len()
    if size < 12 or size > 33554432:
        file.close()
        return null
    var data = file.get_buffer(size)
    file.close()
    if data.size() != size or not _font_directory_valid(data):
        return null
    var selected = DynamicFontData.new()
    selected.font_path = path
    var probe = DynamicFont.new()
    probe.font_data = selected
    probe.size = 16
    if probe.get_height() <= 0:
        return null
    return selected

func _font_preferences(q):
    var mode = str(q.get("mode", "default"))
    var path = str(q.get("path", "")).replace("\\", "/")
    var family = str(q.get("family", ""))
    if not mode in ["default", "custom"]:
        return {"accepted":false,"error":"Unknown font preference mode.","restartRequired":false}
    var selected = null
    if mode == "custom":
        if path != "":
            selected = _load_font_file(path)
        if selected == null:
            return {"accepted":false,"error":"Cannot load the selected font. Choose a valid TTF, OTF or TTC file up to 32 MiB.","restartRequired":false}
    else:
        path = ""
        family = ""
    # Validation completed before touching any preference, text or owned font.
    var independent = q.get("independent", false) == true
    var changed = mode != font_preference_mode or path != font_preference_path or family != font_preference_family or independent != independent_font
    var was_enabled = enabled
    if changed and (was_enabled or independent_font):
        enabled = false
        independent_font = false
        _refresh(true)
    if changed:
        custom_font = selected
        independent_font = independent
        font_preference_mode = mode
        font_preference_path = path
        font_preference_family = family
    enabled = was_enabled
    # A font-only request discovers visible controls without starting resource
    # extraction or translation. No catalog thread or API queue is required.
    if independent_font and custom_font != null and is_inside_tree():
        _collect(get_tree().root)
    if changed and (was_enabled or independent_font):
        _refresh(true)
    return {"accepted":true,"mode":mode,"enabled":enabled,"independent":independent_font,"writebackPending":changed and (enabled or independent_font),"restorePending":changed and (enabled or independent_font) and mode == "default","restartRequired":false}

func _prepare_font():
    var custom_path = _launch_value("FUSION_GAME_FONT_PATH").replace("\\", "/")
    var custom_family = _launch_value("FUSION_GAME_FONT_FAMILY")
    var path = OS.get_environment("WINDIR").replace("\\", "/") + "/Fonts/msyh.ttc"
    if _exists(path):
        chinese_font = DynamicFontData.new()
        chinese_font.font_path = path
    if custom_path != "" or custom_family != "":
        _font_preferences({"mode":"custom","path":custom_path,"family":custom_family,"independent":_launch_value("FUSION_GAME_FONT_INDEPENDENT") == "1"})

func _font(node, entry, translated):
    if not node is Control or entry.property in ["tooltip_text", "hint_tooltip"]:
        return
    if node is Button and entry.has("button_layout") and entry.button_layout.has("owned_font") and node.get_font("font") == entry.button_layout.owned_font:
        return
    # Unchanged strings do not need another Unicode scan on every draw pass.
    if entry.get("font_text", null) != translated:
        entry.font_text = translated
        entry.font_cjk = false
        entry.font_extended = false
        for i in range(translated.length()):
            var character = translated.ord_at(i)
            if (character >= 0xa0 and character <= 0x024f) or (character >= 0x0400 and character <= 0x052f) or (character >= 0x1e00 and character <= 0x1eff):
                entry.font_extended = true
            if character >= 0x3000 and character <= 0x9fff or character >= 0xff00 and character <= 0xffef:
                entry.font_cjk = true
                break
    var names = ["normal_font", "bold_font", "italics_font", "bold_italics_font"] if node is RichTextLabel else ["font"]
    var selected_font = custom_font if custom_font != null else chinese_font
    if selected_font != null and ((independent_font and custom_font != null) or (enabled and (translated != "" if custom_font != null else (entry.get("font_cjk", false) or entry.get("font_extended", false))))):
        for name in names:
            if entry.fonts.has(name):
                var owned = entry.fonts[name]
                if node.get_font(name) == owned.owned:
                    if not entry.get("font_style_dirty", false) and owned.signature == _font_signature(owned.source):
                        continue
                    # Restore our override briefly to resolve a changed inherited
                    # theme. A game's replacement is adopted, never overwritten.
                    if owned.original == null:
                        node.remove_font_override(name)
                    else:
                        node.add_font_override(name, owned.original)
                entry.fonts.erase(name)
            var old = node.get_font(name)
            # A fallback list preserves every existing DynamicFont glyph.
            if custom_font == null and not entry.font_cjk and not (old is DynamicFont):
                continue
            var original = old if node.has_font_override(name) else null
            var replacement
            if old is DynamicFont:
                replacement = old.duplicate()
                if custom_font != null:
                    replacement.font_data = custom_font
                    if old.font_data != null:
                        replacement.add_fallback(old.font_data)
                else:
                    replacement.add_fallback(chinese_font)
            else:
                # Godot 3 BitmapFont cannot accept a DynamicFont fallback.
                # Keep its line height instead of treating pixel height as size.
                replacement = DynamicFont.new()
                replacement.font_data = selected_font
                replacement.size = max(1, int(old.get_height()))
                var ratio = old.get_height() / max(1.0, replacement.get_height())
                replacement.size = max(1, int(floor(replacement.size * ratio)))
            node.add_font_override(name, replacement)
            entry.fonts[name] = {"original": original, "owned": replacement, "source": old, "signature": _font_signature(old)}
    else:
        for name in entry.fonts:
            var font = entry.fonts[name]
            if node.get_font(name) == font.owned:
                if font.original == null:
                    node.remove_font_override(name)
                else:
                    node.add_font_override(name, font.original)
        entry.fonts.clear()
    # Installing our own override also emits theme_changed.
    entry.font_style_dirty = false

# Exact cache first, then reversible whole-line wrappers and explicit placeholders.
# Never fuzzy-match unrelated dialogue or infer a player name from game state.
var template_buckets = {}
var lookup_memo = {}
var lookup_dirty = true

func _regex_escape(value):
    var result = ""
    for i in range(value.length()):
        var c = value.substr(i, 1)
        result += ("\\" if c in ["\\", ".", "^", "$", "|", "?", "*", "+", "(", ")", "[", "]", "{", "}"] else "") + c
    return result

var leading_style_cache = {}

func _index_cache():
    leading_style_cache.clear()
    var leading_ambiguous = {}
    # Derived formatting aliases are rebuilt from each current cache tier.
    # Keys and persisted values stay unchanged; exact current/manual entries win.
    var leading_values = startup_exact.duplicate()
    for source in activation_exact:
        leading_values[source] = activation_exact[source]
    for source in cache:
        leading_values[source] = cache[source]
    for source in leading_values:
        var original_leading = _leading_rich_text(source)
        var translated_leading = _leading_rich_text(leading_values[source])
        if original_leading == null or translated_leading == null or original_leading.tags != translated_leading.tags:
            continue
        var body = original_leading.text
        if leading_values.has(body):
            leading_style_cache[body] = leading_values[body]
            continue
        if leading_ambiguous.has(body):
            continue
        if leading_style_cache.has(body) and leading_style_cache[body] != translated_leading.text:
            leading_style_cache.erase(body)
            leading_ambiguous[body] = true
        else:
            leading_style_cache[body] = translated_leading.text
    template_buckets.clear()
    lookup_memo.clear()
    lookup_dirty = false
    var tokens = RegEx.new()
    tokens.compile("<<(?:var[ \\t]+[A-Za-z_][A-Za-z_0-9.: -]{0,120}|arg[ \\t]+[0-9]{1,3})>>|\\{[A-Za-z_][A-Za-z_0-9]*\\}|:[A-Za-z_][A-Za-z_0-9]*:")
    for source in cache:
        var matches = tokens.search_all(source)
        if matches.size() == 0 or matches.size() > 8:
            continue
        var literal = tokens.sub(source, "", true)
        if literal.length() < 12:
            continue
        var parts = []
        var cursor = 0
        var placeholders = []
        var valid = true
        for found in matches:
            var token = found.get_string()
            if cache[source].count(token) != source.count(token):
                valid = false
                break
            parts.append(source.substr(cursor, found.get_start() - cursor))
            placeholders.append(token)
            cursor = found.get_end()
        if not valid:
            continue
        parts.append(source.substr(cursor))
        var prefix = source.substr(0, min(4, matches[0].get_start()))
        if not template_buckets.has(prefix):
            template_buckets[prefix] = []
        template_buckets[prefix].append({"parts":parts,"tokens":placeholders,"text":cache[source]})

func _match_template(candidate, value):
    if not value.begins_with(candidate.parts[0]):
        return null
    var position = candidate.parts[0].length()
    var values = {}
    for i in range(candidate.tokens.size()):
        var delimiter = candidate.parts[i + 1]
        var last = i == candidate.tokens.size() - 1
        if delimiter == "" and not last:
            return null
        var end = value.length() - delimiter.length() if last and value.ends_with(delimiter) else value.find(delimiter, position)
        if end <= position or end - position > 120:
            return null
        if not last:
            var second = value.find(delimiter, end + 1)
            if second >= 0 and second - position <= 120:
                return null
        var part = value.substr(position, end - position)
        var token = candidate.tokens[i]
        for c in ["\r", "\n", "<", ">", "[", "]", "{", "}"]:
            if part.find(c) >= 0:
                return null
        if values.has(token) and values[token] != part:
            return null
        values[token] = part
        position = end + delimiter.length()
    return values if position == value.length() else null

func _leading_rich_text(value):
    # Some engines keep a simple emphasis/color stack open for the entire
    # line. Only peel a contiguous leading formatting prefix; internal tags,
    # links, images, effects and arbitrary placeholders remain exact-only.
    if not value.begins_with("[") or value.length() > 12000:
        return null
    var pattern = RegEx.new()
    pattern.compile("\\[(b|i|u|s|color|font|font_size|outline_color|outline_size)(?:=[^\\]\\r\\n]*)?\\]")
    var position = 0
    var tags = []
    for found in pattern.search_all(value):
        if found.get_start() != position or tags.size() >= 8:
            break
        tags.append(found.get_string())
        position = found.get_end()
    if position == 0 or position >= value.length():
        return null
    var text = value.substr(position)
    if text.find("[") >= 0 or text.find("]") >= 0:
        return null
    return {"prefix":value.substr(0, position), "text":text, "tags":tags}

var display_observations = {}
var display_reported = {}
func _take_display_observations():
    var result = display_observations.keys()
    display_observations.clear()
    return result

var field_index = {}
var field_panels = {}
var field_words = {}
var field_names = {}
var field_short_name = RegEx.new()
var field_numbered = RegEx.new()
var field_leading = RegEx.new()
var field_trailing = RegEx.new()
var field_numeric = RegEx.new()
var field_separator = RegEx.new()
var field_literal = RegEx.new()
var field_label = RegEx.new()
var field_hits = 0

func _field_set(rows, panels = {}, words = {}, names = {}):
    field_names = names
    field_short_name.compile("^[\\p{L}\\p{M}]+(?:[ '’-][\\p{L}\\p{M}]+){1,3}$")
    field_words = words
    field_panels = panels
    field_index.clear()
    field_label.compile("^[\\p{L}\\p{M} \\t]{1,64}[:：]\\s*([^\\s].*)$")
    lookup_memo.clear()
    field_numbered.compile("^\\s*(?:\\(\\d+\\)|\\d+[.)])\\s+")
    field_leading.compile("^[\\s\\p{P}\\p{S}]+")
    field_trailing.compile("[\\s\\p{P}\\p{S}]+$")
    field_numeric.compile("^[-+]?[0-9]+(?:\\.[0-9]+)?$")
    field_literal.compile("^[\\s0-9/%.,+:-]*$")
    field_separator.compile("\\[/?(?:b|i|u|s|color|font_size)(?:=[^\\[\\]\\r\\n]+)?\\]|\\r?\\n")
    if typeof(rows) != TYPE_ARRAY:
        return
    for row in rows:
        if typeof(row) != TYPE_DICTIONARY or not row.has("Parts") or not row.has("Target") or not row.has("Slots"):
            continue
        if row.Slots.size() < 1 or row.Slots.size() > 6 or row.Parts.size() != row.Slots.size() + 1:
            continue
        # The engine has no cardinal-rule selector for an arbitrary target locale.
        if row.get("Category", null) != null:
            continue
        var prefix = row.Parts[0].substr(0, 3)
        if not field_index.has(prefix):
            field_index[prefix] = []
        field_index[prefix].append(row)

func _field_exact(value):
    if cache.has(value):
        return cache[value]
    if activation_exact.has(value):
        return activation_exact[value]
    return startup_exact.get(value, field_words.get(value, null))

func _field_value(value):
    if field_index.empty() or value.length() > 480:
        return null
    var result = null
    var priority = false
    for n in range(min(3, value.length()) + 1):
        for row in field_index.get(value.substr(0, n), []):
            if row.Owner == value or not value.begins_with(row.Parts[0]) or (priority and not row.Authored):
                continue
            var at = row.Parts[0].length()
            var arguments = []
            for i in range(row.Slots.size()):
                var delimiter = row.Parts[i+1]
                var end = value.length()-delimiter.length() if i+1 == row.Slots.size() else value.find(delimiter, at)
                if end <= at or end-at > 128 or value.substr(end, delimiter.length()) != delimiter:
                    break
                var part = value.substr(at, end-at)
                if not field_numeric.search(part):
                    if row.Slots[i] == "%d":
                        break
                    var word = _field_exact(part)
                    if word == null or word == part:
                        break
                    part = word
                arguments.append(part)
                at = end+delimiter.length()
            if arguments.size() != row.Slots.size() or at != value.length():
                continue
            var rendered = ""
            for piece in row.Target:
                rendered += piece if typeof(piece) == TYPE_STRING else str(arguments[int(piece)])
            if priority == row.Authored and result != null and rendered != result:
                return null
            result = rendered
            priority = row.Authored
    return result

func _field_piece(piece):
    if piece == "" or field_literal.search(piece):
        return piece
    var core = piece.strip_edges()
    var translated = _field_exact(core)
    if translated == null:
        translated = _field_value(core)
    if translated == null:
        return null
    var at = piece.find(core)
    return piece.substr(0, at) + translated + piece.substr(at + core.length())

func _field_decorated(value):
    if not field_numbered.is_valid() or value.length() > 6000:
        return null
    var numbered = field_numbered.search(value)
    var leading = numbered if numbered != null else field_leading.search(value)
    var trailing = field_trailing.search(value)
    var left = min(32, leading.get_end()) if leading != null else 0
    var right = min(32, value.length() - trailing.get_start()) if trailing != null else 0
    if left > 0 and left < value.length() and numbered == null and "0123456789".find(value.substr(left, 1)) >= 0:
        left = 0
    if right > 0 and right < value.length() and "0123456789".find(value.substr(value.length()-right-1, 1)) >= 0:
        right = 0
    for trim in range(1, left+right+1):
        var found = null
        for start in range(max(0, trim-right), min(trim, left)+1):
            if numbered != null and start != 0 and start != numbered.get_end():
                continue
            var end = value.length()-trim+start
            if end <= start:
                continue
            var outer = value.substr(0,start) + value.substr(end)
            var protected_edge = false
            for marker in ["[", "]", "{", "}", "<", ">", "\\", "/", "_", "#", "%", "$"]:
                if outer.find(marker) >= 0:
                    protected_edge = true
                    break
            if protected_edge:
                continue
            var core = value.substr(start, end-start)
            var translated = _field_exact(core)
            if translated == null:
                translated = _field_value(core)
            if translated != null:
                var candidate = value.substr(0,start) + str(translated) + value.substr(end)
                if found != null and found != candidate:
                    return null
                found = candidate
        if found != null:
            return found
    return null

func _field_name(value):
    if value.length() > 64 or value.find(" ") < 0 or field_names.size() == 0 or not field_short_name.search(value):
        return null
    var first = value.find(" ")
    var last = value.rfind(" ")
    var result = null
    for side in [["<" + value.substr(0, first + 1), value.substr(first + 1, value.length())], [">" + value.substr(last, value.length()), value.substr(0, last)]]:
        if not field_names.has(side[0]):
            continue
        var word = _field_exact(side[1])
        if word == null:
            continue
        var parts = field_names[side[0]]
        var rendered = parts[0] + word + parts[1]
        if result != null and result != rendered:
            return null
        result = rendered
    return result

func _field_render(value):
    catalog_mutex.lock()
    var own = authored_texts.has(value)
    catalog_mutex.unlock()
    if own:
        return null
    if value.find("\n") < 0:
        var field = _field_value(value)
        if field == null:
            field = _field_name(value)
        return field if field != null else _field_decorated(value)
    var lines = value.split("\n", false)
    if lines.size() < 2 or lines.size() > 32:
        return null
    var numeric = false
    for line in lines:
        var label = field_label.search(field_separator.sub(line.strip_edges(), "", true))
        if label == null:
            return null
        var first = label.get_string(1).substr(0, 1)
        numeric = numeric or "0123456789+-".find(first) >= 0
    if not numeric:
        return null
    var result = ""
    var at = 0
    for span in field_separator.search_all(value):
        var segment = _field_piece(value.substr(at, span.get_start()-at))
        if segment == null:
            return null
        result += segment + span.get_string()
        at = span.get_end()
    var tail = _field_piece(value.substr(at))
    return result + tail if tail != null else null

# Composed documents can exceed the limit for individual translation rows.
# Keep every delimiter, version header and style tag. Publish only a complete
# page assembled from exact, already available rows.
var composed_page_pattern = null
var composed_page_memo = {}

func _known_page(value):
    if typeof(value) != TYPE_STRING or value.length() > 65536 or value.find("\n") < 0:
        return null
    var known = composed_page_memo.get(value)
    if known != null and known[0] == epoch and known[1] == cache_revision:
        return known[2]
    var lines = value.split("\n", true)
    if lines.size() > 256:
        return null
    if composed_page_pattern == null:
        composed_page_pattern = RegEx.new()
        composed_page_pattern.compile("^(?:\\[/?(?:b|i|u|s|center|left|right|color|font_size)(?:=[^\\]\\r\\n]+)?\\]|[\\s•*·.\\-–—:0-9]|[vV](?=[0-9]))*$")
    var result = PoolStringArray()
    var changed = false
    for line in lines:
        var exact = _field_exact(line)
        if exact != null:
            result.append(exact)
            changed = changed or exact != line
            continue
        if composed_page_pattern.search(line) != null:
            result.append(line)
            continue
        var core = line.strip_edges()
        var at = line.find(core)
        if core.length() > 2 and core.substr(0,1) in ["-", "•", "*", "·", "–", "—"] and core.substr(1,1) == " ":
            core = core.substr(2).strip_edges()
            at = line.find(core, at+2)
        exact = _field_exact(core)
        if core == "" or at < 0 or exact == null:
            return null
        result.append(line.substr(0,at) + exact + line.substr(at+core.length()))
        changed = changed or exact != core
    if not changed:
        return null
    if composed_page_memo.size() >= 8:
        composed_page_memo.clear()
    var translated = result.join("\n")
    composed_page_memo[value] = [epoch,cache_revision,translated]
    return translated

var menu_words = null
var menu_separators = null

# Read individual words only on a control whose role is known. Never teach a
# phrase assembled for one control to the global dialogue cache.
func _menu_parts(source):
    if source.length() > 80 or source.length() < 3 or "\n" in source or "\r" in source:
        return null
    if menu_words == null:
        menu_words = RegEx.new()
        menu_words.compile("[\\p{L}][\\p{L}\\p{M}]*")
        menu_separators = RegEx.new()
        menu_separators.compile("^[ 0-9()（）:+%—–-]*$")
    var words = menu_words.search_all(source)
    if words.size() < 2 or words.size() > 6:
        return null
    var output = ""
    var at = 0
    var index = 0
    var changed = false
    var complete = true
    while index < words.size():
        var start = words[index].get_start()
        var gap = source.substr(at, start-at)
        if menu_separators.search(gap) == null:
            return null
        # A space alone does not disambiguate a noun from a command verb.
        # Keep an unmarked multiword name atomic. An upper-case suffix is a
        # separately marked field; punctuation and numbers also delimit fields.
        if index > 0 and gap.strip_edges() == "" and not _menu_suffix(words[index].get_string()):
            return null
        output += gap
        var end_index = words.size()-1
        var target = null
        var finish = 0
        while end_index >= index:
            finish = words[end_index].get_end()
            var phrase = source.substr(start, finish-start)
            # Only plain word boundaries can join a multiword dictionary key.
            if end_index == index or phrase == _menu_join(words, index, end_index):
                target = _field_exact(phrase)
                if target != null and str(target).strip_edges() != "":
                    break
            end_index -= 1
        if end_index < index:
            finish = words[index].get_end()
            output += source.substr(start, finish-start)
            complete = false
            index += 1
        else:
            output += str(target)
            changed = changed or str(target) != source.substr(start, finish-start)
            index = end_index+1
        at = finish
    var tail = source.substr(at)
    if not changed or menu_separators.search(tail) == null:
        return null
    return [output+tail,complete]

func _menu_suffix(word):
    return word.length() >= 2 and word.length() <= 6 and word == word.to_upper() and word != word.to_lower()

func _menu_join(words, start, finish):
    var parts = []
    for i in range(start, finish+1):
        parts.append(words[i].get_string())
    return PoolStringArray(parts).join(" ")

func _set_menu_labels(rows):
    menu_labels.clear()
    menu_hits.clear()
    menu_seen.clear()
    if typeof(rows) != TYPE_DICTIONARY:
        return
    for word in rows:
        if menu_labels.size() >= 96:
            break
        if typeof(word) == TYPE_STRING and word.length() > 0 and word.length() <= 48 and typeof(rows[word]) == TYPE_STRING and rows[word].length() > 0 and rows[word].length() <= 64:
            menu_labels[word] = rows[word]

func _take_menu_hits():
    var batch = menu_hits
    menu_hits = []
    return batch

# Short homonyms need a menu container or a dedicated options control.
# Do not treat ordinary lists, dialogue choices, or tooltips as commands.
func _menu_context(node):
    var certain = node is CheckBox or node is CheckButton or node is OptionButton or node is MenuButton or node is PopupMenu
    var parent = node
    for step in range(7):
        if parent == null:
            break
        var kind = str(parent.name).to_lower()
        if kind.find("choice") >= 0 or kind.find("dialogue") >= 0 or kind.find("answer") >= 0 or kind.find("response") >= 0:
            return false
        if kind.find("menu") >= 0 or kind.find("settings") >= 0 or kind.find("options") >= 0 or kind.find("preferences") >= 0 or parent is PopupMenu:
            certain = true
        parent = parent.get_parent()
    return certain

func _menu_lookup(value, control = null):
    if control != null and menu_labels.size() > 0 and value.length() <= 128 and value.find("\n") < 0 and value.find("\r") < 0:
        var label = value.strip_edges()
        var local_caption = menu_labels.get(label.to_lower())
        if local_caption != null and _menu_context(control):
            if not menu_seen.has(value) and menu_seen.size() < 96:
                menu_seen[value] = true
                menu_hits.append(value)
            return value.replace(label, local_caption)
    var dedicated = _lookup(value)
    if dedicated != null:
        return dedicated
    var parts = _menu_parts(value)
    if parts == null:
        return null
    if not parts[1] and pending.size() < 4096:
        pending[value] = true
    return parts[0]

func _menu_control(node):
    if node is Button:
        return true
    if node is Label and node.visible_characters < 0:
        var parent = node.get_parent()
        return parent is Button or parent is PopupMenu
    return false

func _lookup(value, depth = 0):
    if depth == 0 and enabled and typeof(value) == TYPE_STRING and value.length() > 0 and value.length() <= 6000 and not display_reported.has(value) and display_observations.size() < 256 and display_reported.size() < 50000:
        display_observations[value] = true
        display_reported[value] = true
    if field_panels.has(value) and _field_exact(value) == field_panels[value][0]:
        field_hits += 1
        return field_panels[value][1]
    if cache.has(value):
        return cache[value]
    if depth == 0 and activation_exact.has(value):
        # Cache presence is not observation. Report this complete live source
        # once so later corrections, revocation and retries retain authority.
        if not activation_observed.has(value) and pending.size() < 4096:
            pending[value] = true
            activation_observed[value] = true
        return activation_exact[value]
    if depth == 0 and startup_exact.has(value):
        return startup_exact[value]
    var page = _known_page(value) if depth == 0 else null
    if page != null:
        return page
    var field = _field_render(value)
    if field != null:
        field_hits += 1
        return field
    if lookup_dirty:
        _index_cache()
    if leading_style_cache.has(value):
        return leading_style_cache[value]
    if lookup_memo.has(value):
        return lookup_memo[value]
    if depth > 8:
        return null
    var translated = null
    # Only peel a balanced tag which encloses the entire string. Internal tags
    # are sent for translation unchanged, because their new positions are unknown.
    var wrapper = RegEx.new()
    wrapper.compile("(?s)^([ \\t\\r\\n]*)\\[([A-Za-z_]+)(?:=[^\\]\\r\\n]*)?\\](.*)\\[/\\2\\]([ \\t\\r\\n]*)$")
    var match_tag = wrapper.search(value)
    if match_tag != null and match_tag.get_string(3).find("[/" + match_tag.get_string(2) + "]") < 0:
        var body = match_tag.get_string(3)
        var found = _lookup(body, depth + 1)
        if found != null:
            translated = value.substr(0, match_tag.get_start(3)) + found + value.substr(match_tag.get_end(3))
    if translated == null:
        var leading = _leading_rich_text(value)
        if leading != null:
            var found = _lookup(leading.text, depth + 1)
            if found == null and activation_exact.has(leading.text):
                found = activation_exact[leading.text]
            if found == null and startup_exact.has(leading.text):
                found = startup_exact[leading.text]
            if found != null:
                translated = leading.prefix + found
    var trimmed = value.strip_edges()
    if translated == null and trimmed != value and trimmed != "":
        var found = _lookup(trimmed, depth + 1)
        if found != null:
            var offset = value.find(trimmed)
            translated = value.substr(0, offset) + found + value.substr(offset + trimmed.length())
    if translated == null and value.find("\n") >= 0:
        var lines = value.split("\n", true)
        var ready = lines.size() <= 128
        var joined = PoolStringArray()
        for line in lines:
            var found = _lookup(line, depth + 1) if line.strip_edges() != "" else line
            if found == null:
                ready = false
                break
            joined.append(found)
        if ready:
            translated = joined.join("\n")
    if translated == null:
        var candidates = []
        for length in range(0, min(4, value.length()) + 1):
            candidates += template_buckets.get(value.substr(0, length), [])
        if candidates.size() <= 256:
            for candidate in candidates:
                var values = _match_template(candidate, value)
                if values == null:
                    continue
                var replacement = _fill_template(candidate.text, values)
                if translated != null and translated != replacement:
                    translated = null
                    break
                translated = replacement
    if lookup_memo.size() >= 4096:
        lookup_memo.clear()
    lookup_memo[value] = translated
    return translated

# Insert captured game values once, without parsing the inserted data as tokens.
func _fill_template(text, values):
    var result = ""
    var cursor = 0
    while cursor < text.length():
        var position = text.length()
        var next_token = ""
        for token in values:
            var found = text.find(token, cursor)
            if found >= 0 and found < position:
                position = found
                next_token = token
        result += text.substr(cursor, position - cursor)
        if next_token == "":
            break
        result += values[next_token]
        cursor = position + next_token.length()
    return result


# Authored text or a visibility cursor identifies a complete label immediately.
# A script repeatedly assigning longer strings has neither guarantee.
var finished_pages = []
var fragment_paths = {}
var fragment_samples = {}
func _record_fragment(path, source):
    if not fragment_paths.has(path):
        fragment_paths[path] = {"n": 0, "s": []}
    fragment_paths[path].n += 1
    if fragment_samples.get(path, 0) < 5:
        fragment_paths[path].s.append({"length": source.length(), "start": source.substr(0, 20)})
        fragment_samples[path] = fragment_samples.get(path, 0) + 1

func _take_fragments():
    var blocks = fragment_paths
    fragment_paths = {}
    var pages = finished_pages
    finished_pages = []
    return {"blocks": blocks, "pages": pages}

# Only a growing native value authorizes searching for a longer sentence. Include
# untranslated authored candidates so two known sentences with one translation stay ambiguous.
func _cached_reveal(entry, source):
    if source == "":
        return null
    catalog_mutex.lock()
    var size_now = authored_texts.size()
    var rebuild = reveal_catalog_size != size_now or reveal_cache_revision != cache_revision
    var candidates = authored_texts.duplicate() if rebuild else null
    catalog_mutex.unlock()
    if rebuild:
        for tier in [startup_exact, activation_exact, cache]:
            for key in tier:
                candidates[key] = true
        var sorted = candidates.keys()
        sorted.sort()
        reveal_sources = []
        # A cached substring of a longer line can be an old partial translation.
        # Only declared complete text can compete with its extension during a reveal.
        catalog_mutex.lock()
        for index in range(sorted.size()):
            var key = sorted[index]
            if index + 1 < sorted.size() and sorted[index + 1].begins_with(key) and not authored_texts.has(key):
                continue
            reveal_sources.append(key)
        catalog_mutex.unlock()
        reveal_catalog_size = size_now
        reveal_cache_revision = cache_revision
    var full = entry.get("reveal_full", "")
    var target = entry.get("opening_target", null)
    if full == "" or not full.begins_with(source):
        var core = source
        var prefix = ""
        var i = reveal_sources.bsearch(core)
        if (i >= reveal_sources.size() or not reveal_sources[i].begins_with(core)) and field_numbered.is_valid():
            var number = field_numbered.search(source)
            if number != null and number.get_end() < source.length():
                prefix = number.get_string()
                core = source.substr(number.get_end())
                i = reveal_sources.bsearch(core)
        if i >= reveal_sources.size() or not reveal_sources[i].begins_with(core):
            return null
        var owner = reveal_sources[i]
        full = prefix + owner
        if i + 1 < reveal_sources.size() and reveal_sources[i + 1].begins_with(core):
            entry.fragment_only = true
            return null
        if full == source:
            return null
        target = cache.get(owner, activation_exact.get(owner, startup_exact.get(owner)))
        if first_cached_at.get(owner, 0) > entry.open_revision:
            target = null
        if target != null:
            target = prefix + target
        entry.numbered_prefix = prefix.length()
        entry.reveal_full = full
        entry.opening_target = target
    if source == full:
        return target
    entry.fragment_only = true
    if target == null:
        return null
    if target.find("[") >= 0 or target.find("{") >= 0:
        return target
    var prefix_count = int(entry.get("numbered_prefix", 0))
    var count = prefix_count + max(1, int(float(target.length()-prefix_count)*(source.length()-prefix_count)/max(1,full.length()-prefix_count)))
    return target.substr(0, count)

func _presentation_ready(node, entry, source):
    if entry.get("sampled_source", null) != source or entry.get("reveal_epoch", -1) != epoch:
        var previous = entry.get("sampled_source", "")
        var growing = previous != "" and source.length() > previous.length() and source.begins_with(previous) and entry.get("reveal_epoch", -1) == epoch
        if not growing:
            entry.open_revision = cache_revision
            entry.erase("reveal_full")
            entry.erase("opening_target")
        entry.reveal_epoch = epoch
        entry.fragment_only = false
        entry.reveal_target = _cached_reveal(entry, source) if (growing or source.length() == 1) and node.visible_characters < 0 else null
        entry.sampled_source = source
        entry.sampled_at = _ticks()
        entry.erase("wait_for_original")
        entry.erase("original_finished_at")
        catalog_mutex.lock()
        entry.authored_text = authored_texts.has(source)
        catalog_mutex.unlock()
    if entry.get("fragment_only", false):
        return entry.get("reveal_target", null) != null
    var localized = str(TranslationServer.translate(source))
    var exact = cache.has(source) or activation_exact.has(source) or startup_exact.has(source)
    exact = exact or cache.has(localized) or activation_exact.has(localized) or startup_exact.has(localized)
    var ready = exact or (_menu_control(node) and _menu_parts(localized) != null) or _known_page(source) != null or _field_render(source) != null or entry.get("reveal_target", null) != null or node.visible_characters >= 0 or entry.authored_text or _ticks() - entry.sampled_at >= 350
    if not ready and entry.get("last_held", null) != source:
        _record_fragment("godot.rich" if node is RichTextLabel else "godot.label", source)
        entry.last_held = source
    return ready

# Freeze the complete translation chosen for this native typewriter pass.
# Cache updates may arrive between draw calls, including the last glyph.
func _native_opening_text(node, entry, source, translated):
    var cursor = node.visible_characters
    var last_cursor = entry.get("native_cursor", -1)
    if entry.get("native_source", null) != source or entry.get("native_epoch", -1) != epoch or (cursor >= 0 and (last_cursor < 0 or cursor < last_cursor)):
        entry.erase("native_target")
        entry.native_source = source
        entry.native_epoch = epoch
        entry.erase("wait_for_original")
    entry.native_cursor = cursor
    if entry.has("native_target"):
        return entry.native_target
    if cursor >= 0 and cursor < node.get_total_character_count() and translated != null and entry.get("wait_for_original", null) != source:
        entry.native_target = translated
    return translated

func _wait_for_original(node, entry, source, has_translation, total):
    var revealing = node.visible_characters >= 0 and node.visible_characters < total
    if revealing:
        if has_translation and entry.get("wait_for_original", null) != source:
            return false
        if entry.get("cursor_recorded", -1) != node.visible_characters:
            _record_fragment("godot.cursor", source.substr(0, node.visible_characters))
            entry.cursor_recorded = node.visible_characters
        entry.wait_for_original = source
        entry.erase("original_finished_at")
        return true
    if entry.get("wait_for_original", null) == source:
        var now = _ticks()
        if not entry.has("original_finished_at"):
            entry.original_finished_at = now
            if finished_pages.size() < 512:
                finished_pages.append({"result": "observedFinish", "text": source, "ready": has_translation})
        if has_translation:
            var delay = now - entry.original_finished_at
            if finished_pages.size() < 512:
                finished_pages.append({"result": "readyAtFinish" if delay == 0 else "late", "ms": delay, "text": source})
            entry.erase("wait_for_original")
            entry.erase("original_finished_at")
    return false

func _refresh(all = false):
    if refreshing:
        return
    refreshing = true
    var stale = []
    for entry in entries:
        var node = entry.ref.get_ref()
        if node == null:
            stale.append(entry)
            continue
        # Detached pooled scenes remain known and resume after being reattached.
        if not node.is_inside_tree() or node.get_viewport() == null:
            continue
        # A full enabled refresh is still a display pass. Hidden save slots
        # and pooled controls must not enter provider requests or count as
        # visible. The disabled pass restores even controls hidden meanwhile.
        if (enabled or not all) and node is CanvasItem and not node.is_visible_in_tree():
            continue
        # Games can enable BBCode yet assign plain text, or start using BBCode
        # after node_added. Follow the populated source instead of an empty field.
        if node is RichTextLabel and entry.property in ["text", "bbcode_text"]:
            var property = "bbcode_text" if node.bbcode_enabled and node.bbcode_text != "" else "text"
            if entry.property != property:
                entry.property = property
                entry.source = str(node.get(property))
                entry.last = entry.source
        var current = str(node.get(entry.property))
        if current != entry.last:
            entry.source = current
        var result = entry.source
        if enabled and (node is Label or node is RichTextLabel) and entry.property in ["text", "bbcode_text"] and not _presentation_ready(node, entry, result):
            _label_release(node, entry)
            entry.last = current
            continue
        if enabled and (_valid(result) or _known_page(result) != null):
            if entry.property in ["text", "bbcode_text"] and not entry.get("fragment_only", false):
                _config_observe_control(node, result, entry)
            var localized = str(TranslationServer.translate(result))
            var character = null
            var translated = entry.get("reveal_target", null)
            if translated == null:
                character = _character_row(node, entry, entry.source, localized) if character_runtime else null
                translated = character.text if character != null and character.text != null else (_menu_lookup(localized, node if entry.property == "text" else null) if _menu_control(node) else _lookup(localized))
                if translated == null and localized != result:
                    translated = _menu_lookup(result, node if entry.property == "text" else null) if _menu_control(node) else _lookup(result)
            if (node is Label or node is RichTextLabel) and entry.property in ["text", "bbcode_text"]:
                translated = _native_opening_text(node, entry, result, translated)
            if (node is Label or node is RichTextLabel) and entry.property in ["text", "bbcode_text"] and _wait_for_original(node, entry, result, translated != null, node.get_total_character_count()):
                if translated == null and pending.size() < 4096:
                    pending[localized] = true
                _label_release(node, entry)
                entry.last = current
                continue
            if translated != null:
                result = translated
            elif pending.size() < 4096 and not (character != null and not character.fallback and _ticks() <= character.deadline):
                pending[localized] = true
        if (node is Label or node is RichTextLabel) and entry.property in ["text", "bbcode_text"]:
            if result != entry.source or (enabled and result == entry.source and str(TranslationServer.translate(entry.source)) != result and _lookup(str(TranslationServer.translate(entry.source))) == result) or (independent_font and custom_font != null):
                _label_present(node, entry, result)
            else:
                _label_release(node, entry)
            entry.last = current
            continue
        if node is Button and entry.property == "text":
            _button_prepare(node, entry, result != entry.source)
        if result != current:
            node.set(entry.property, result)
            _redraw_viewport(node.get_viewport())
        _font(node, entry, result if result != entry.source else "")
        if node is Button and entry.property == "text" and result != entry.source:
            _button_fit(node, entry, result)
        entry.last = result
    for entry in stale:
        known.erase(entry.id)
        entries.erase(entry)
    _slots_refresh()
    refreshing = false

# A one-shot viewport may have already consumed its draw before text and font
# layout settle. Keep only changed, normally disabled viewports updating for
# three completed frames, then relinquish the update mode we temporarily own.
func _redraw_viewport(viewport):
    if viewport == get_tree().root or not viewport is Viewport:
        return
    var id = viewport.get_instance_id()
    if dirty_viewports.has(id):
        dirty_viewports[id].frames = 3
    elif viewport.render_target_update_mode in [Viewport.UPDATE_DISABLED, Viewport.UPDATE_ONCE]:
        dirty_viewports[id] = {"ref":weakref(viewport),"frames":3,"original_mode":viewport.render_target_update_mode}
        viewport.render_target_update_mode = Viewport.UPDATE_ALWAYS

func _finish_redraw():
    for id in dirty_viewports.keys():
        var entry = dirty_viewports[id]
        var viewport = entry.ref.get_ref()
        entry.frames -= 1
        if viewport == null or entry.frames <= 0:
            if viewport != null and viewport.render_target_update_mode == Viewport.UPDATE_ALWAYS:
                viewport.render_target_update_mode = Viewport.UPDATE_DISABLED
            dirty_viewports.erase(id)

func _schedule_draw():
    if enabled or (independent_font and custom_font != null):
        call_deferred("_before_draw")

func _before_draw():
    _restore_before_frame()
    if enabled or (independent_font and custom_font != null):
        _refresh()

# Explicit modification authorization; translation alone never reads the clock.
var speed_authorized = false
var speed_owned = false
var speed_baseline = null
var speed_applied = 1.0
var speed_rate = 1.0
var speed_scale = null
var speed_state = "idle"
var speed_blocked = false
var speed_reason = ""
var bridge_poll_at = 0

func _speed_valid(value):
    return (typeof(value) == TYPE_INT or typeof(value) == TYPE_REAL) and not is_nan(float(value)) and not is_inf(float(value)) and float(value) >= 0.0

func _speed_same(a, b):
    if not _speed_valid(a) or not _speed_valid(b):
        return false
    if a == 0.0 or b == 0.0:
        return a == b
    return abs(a - b) <= 0.0000001 * max(abs(a), abs(b))

func _speed_unavailable(reason):
    speed_blocked = true
    speed_state = "unavailable"
    speed_reason = reason

func _speed_restore():
    # Cancel first; restoring never reapplies a request waiting for game resume.
    speed_rate = 1.0
    speed_blocked = false
    speed_state = "idle"
    speed_reason = ""
    if speed_owned:
        speed_scale = Engine.time_scale
        if not _speed_valid(speed_scale):
            _speed_unavailable("游戏返回了无效的时间倍率。")
            return
        if _speed_same(speed_scale, speed_applied):
            Engine.time_scale = speed_baseline
            speed_scale = Engine.time_scale
            if not _speed_same(speed_scale, speed_baseline):
                _speed_unavailable("游戏未确认恢复原来的时间倍率。")
                return
    else:
        speed_scale = null
    speed_owned = false
    speed_baseline = null

func _speed_observe(explicit = false):
    if not speed_authorized or speed_rate == 1.0 or (speed_blocked and not explicit):
        return
    speed_scale = Engine.time_scale
    if not _speed_valid(speed_scale):
        _speed_unavailable("游戏返回了无效的时间倍率。")
        return
    if speed_scale == 0.0:
        speed_owned = false
        speed_state = "paused"
        speed_reason = ""
        return
    if speed_owned and not _speed_same(speed_scale, speed_applied):
        speed_owned = false
    if not speed_owned:
        if explicit or speed_baseline == null:
            speed_baseline = speed_scale
        elif not _speed_same(speed_scale, speed_baseline):
            speed_state = "game-controlled"
            speed_reason = ""
            return
    var wanted = speed_baseline * speed_rate
    if not _speed_valid(wanted) or wanted <= 0.0:
        _speed_unavailable("请求的引擎时间倍率超出范围。")
        return
    if speed_owned and _speed_same(speed_scale, wanted):
        speed_state = "active"
        speed_reason = ""
        return
    var previous = speed_scale
    var previous_owned = speed_owned
    Engine.time_scale = wanted
    speed_scale = Engine.time_scale
    if not _speed_same(speed_scale, wanted):
        if speed_scale == 0.0:
            speed_owned = false
            speed_state = "paused"
            speed_reason = ""
            return
        # Revert this synchronous attempt, then wait for an explicit user retry.
        if _speed_valid(speed_scale) and speed_scale > 0.0 and not _speed_same(speed_scale, previous):
            Engine.time_scale = previous
            speed_scale = Engine.time_scale
        speed_owned = previous_owned and _speed_same(speed_scale, previous)
        _speed_unavailable("引擎未确认此倍率，请检查游戏状态后重新应用。")
        return
    speed_applied = speed_scale
    speed_owned = true
    speed_state = "active"
    speed_reason = ""

func _speed_status():
    var result = {"enabled": speed_authorized, "speed": speed_rate, "speedState": speed_state, "speedApplied": speed_state == "active" and speed_owned, "backend": "engine-time-scale", "reason": speed_reason}
    if _speed_valid(speed_scale):
        result["engineScale"] = speed_scale
    if speed_baseline != null:
        result["baselineScale"] = speed_baseline
    return result

func _speed_command(q):
    var op = q.get("op", "")
    if op == "speedEnable":
        speed_authorized = true
        return _speed_status()
    if op == "speedDisable":
        _speed_restore()
        speed_authorized = false
        return _speed_status()
    if not speed_authorized:
        return {"error": "请先开启修改。"}
    if q.has("rate"):
        var value = q.rate
        if (typeof(value) != TYPE_INT and typeof(value) != TYPE_REAL) or is_nan(float(value)) or is_inf(float(value)) or float(value) < 0.25 or float(value) > 100.0:
            return {"error": "倍率必须在 0.25 到 100 之间。"}
        var rate = float(value)
        if rate == 1.0:
            _speed_restore()
        else:
            speed_rate = rate
            speed_blocked = false
            _speed_observe(true)
    else:
        _speed_observe()
    return _speed_status()

func _command(q):
    if waiting_for_disable:
        if q.get("op", "") == "translationDisable":
            waiting_for_disable = false
            return {"epoch": epoch, "enabled": false, "restored": true}
        if q.get("op", "") in ["translationPrepare", "translationEnable", "translationApply"]:
            return {"epoch": epoch, "enabled": false, "stale": true}
    if q.get("op", "") in ["speedEnable", "speedDisable", "gameSpeed"]:
        return _speed_command(q)
    if q.get("op", "") in ["translationPrepare", "translationDisable"]:
        _set_menu_labels({})
    if q.has("menuLabels") and q.get("op", "") in ["translationEnable", "translationPoll"] and int(q.get("epoch", epoch)) == epoch:
        _set_menu_labels(q.menuLabels)
        if enabled and q.get("op", "") == "translationPoll":
            _refresh(true)
    if q.has("fieldFormats") and q.get("op", "") in ["translationEnable", "translationPoll"] and int(q.get("epoch", epoch)) == epoch:
        _field_set(q.fieldFormats, q.get("fieldPanels", {}), q.get("fieldWords", {}), q.get("fieldNames", {}))
    match q.get("op", ""):
        "fontPreferences":
            return _font_preferences(q)
        "translationPrepare":
            _field_set([])
            field_hits = 0
            fragment_samples.clear()
            _character_reset(q.get("characterRuntimeContract") == "fusion-character-runtime-1")
            _ensure_collection()
            var preserve = startup_loaded and q.get("preserveStartup", false) == true
            startup_loaded = false
            epoch += 1
            preparing = true
            staged_cache.clear()
            staged_exact.clear()
            staged_exact_bytes = 0
            staged_exact_ready = false
            activation_exact.clear()
            activation_exact_bytes = 0
            activation_observed.clear()
            cache.clear()
            first_cached_at.clear()
            cache_revision += 1
            reveal_catalog_size = -1
            if not preserve:
                enabled = false
                startup_exact.clear()
            lookup_dirty = true
            pending.clear()
            _prepare_catalog_language(str(q.get("sourceLanguage", "Auto")))
            return {"epoch": epoch, "fieldFormats": true, "exactStartupPrime": true, "primeDuringPreparation": true, "characterRuntimeContract": "fusion-character-runtime-1" if character_runtime else null}
        "translationEnable":
            if q.has("epoch") and int(q.epoch) != epoch:
                return {"epoch": epoch, "stale": true}
            _ensure_collection()
            if preparing:
                cache = staged_cache
                staged_cache = {}
                if staged_exact_ready:
                    activation_exact = staged_exact
                    activation_exact_bytes = staged_exact_bytes
                    activation_observed.clear()
                    startup_exact.clear()
                    staged_exact = {}
                    staged_exact_bytes = 0
                staged_exact_ready = false
                preparing = false
            lookup_dirty = true
            enabled = true
            _refresh(true)
            return {"epoch": epoch}
        "translationDisable":
            _config_clear_evidence()
            _character_reset(false)
            enabled = false
            startup_loaded = false
            startup_exact.clear()
            lookup_dirty = true
            preparing = false
            staged_cache.clear()
            staged_exact.clear()
            staged_exact_bytes = 0
            staged_exact_ready = false
            activation_exact.clear()
            activation_exact_bytes = 0
            activation_observed.clear()
            epoch += 1
            pending.clear()
            _refresh(true)
            return {"revealReport": _take_fragments(), "epoch": epoch}
        "translationCatalog":
            _ensure_collection()
            return _catalog_page(q.get("cursor", 0))
        "translationPoll":
            _refresh()
            var texts = []
            for text in pending.keys():
                if texts.size() >= 128:
                    break
                texts.append(text)
                pending.erase(text)
            return _character_poll(q, {"menuHits": _take_menu_hits(), "fieldHits":field_hits, "revealReport": _take_fragments(), "epoch": epoch, "texts": texts, "observedDisplay": _take_display_observations(), "ahead": [], "slotBindings":slot_rows, "slotRefreshMaxMs":slot_max_ms, "runtimeWarning":"本次运行部分列表文字达到读取容量上限" if slot_limit_hits > 0 else "", "activeTextLanguage": active_pack_locale if selected_language == _locale_language(active_pack_locale) else "", "catalogRevision": language_revision, "catalogRebuilding": not scan_complete or built_language_revision != language_revision})
        "translationApply":
            var exact_prime = q.get("exactOnly", false) == true
            # A deferred append may extend the exact map after activation. Only a
            # prepared snapshot may replace that map; both use the same byte bound.
            var active_tail = enabled and not preparing and q.get("startupTail", false) == true and q.get("replaceExact", false) != true
            if exact_prime and ((not preparing and not active_tail) or q.get("prime", false) != true):
                return {"epoch": epoch, "stale": true, "applied": 0, "reason": "notPreparing"}
            if int(q.get("epoch", -1)) != epoch or (not enabled and not q.get("prime", false)):
                return {"epoch": epoch, "stale": true, "applied": 0, "reason": "epochMismatch" if int(q.get("epoch", -1)) != epoch else "notEnabled"}
            var count = 0
            var exact_map = activation_exact if active_tail else staged_exact
            var exact_bytes = activation_exact_bytes if active_tail else staged_exact_bytes
            if exact_prime and not active_tail:
                if q.get("replaceExact", false) == true:
                    exact_map.clear()
                    exact_bytes = 0
                staged_exact_ready = true
            for pair in q.get("entries", []):
                if count >= 128:
                    break
                # Exact preparation stores structurally safe rows; display eligibility
                # still belongs to _valid at the actual control. An irrelevant
                # numeric/resource key must not reject an otherwise valid page.
                if typeof(pair) == TYPE_DICTIONARY and typeof(pair.get("source")) == TYPE_STRING and (exact_prime and pair.source.strip_edges() != "" and pair.source.length() <= 6000 or _valid(pair.source)) and typeof(pair.get("text")) == TYPE_STRING and pair.text.length() <= 12000:
                    if exact_prime:
                        if pair.text.strip_edges() == "" or _has_nul(_utf8(pair.source)) or _has_nul(_utf8(pair.text)):
                            continue
                        var size = _utf8(pair.source).size() + _utf8(pair.text).size()
                        if exact_map.has(pair.source):
                            size -= _utf8(pair.source).size() + _utf8(exact_map[pair.source]).size()
                        if (not exact_map.has(pair.source) and exact_map.size() >= 100000) or exact_bytes + size > 33554432:
                            continue
                        exact_map[pair.source] = pair.text
                        exact_bytes += size
                    elif preparing and q.get("prime", false):
                        staged_cache[pair.source] = pair.text
                    else:
                        if not cache.has(pair.source):
                            cache_revision += 1
                            first_cached_at[pair.source] = cache_revision
                        cache[pair.source] = pair.text
                    count += 1
            if exact_prime:
                if active_tail:
                    activation_exact_bytes = exact_bytes
                else:
                    staged_exact_bytes = exact_bytes
            if count > 0:
                lookup_dirty = true
            _refresh(true)
            return {"epoch": epoch, "applied": count}
        "translationState":
            var snapshot = _catalog_page(0)
            return {"enabled": enabled, "epoch": epoch, "entries": cache.size(), "startupExactCache": startup_exact.size(), "activationExactCache": activation_exact.size(), "savedir": OS.get_user_data_dir(), "catalog": snapshot.total, "scanning": collection_started and snapshot.scanning, "skipped": snapshot.skipped, "warnings": snapshot.warnings, "locale": TranslationServer.get_locale(), "scan_max_ms": scan_max_ms, "scan_overruns": scan_overruns, "scan_thread": collection_started, "scene_resource_loads": 0, "sourceLanguage": snapshot.sourceLanguage, "selectedLanguage": snapshot.selectedLanguage, "skippedByLanguage": snapshot.skippedByLanguage}
    return null

func _exit_tree():
    _speed_restore()
    speed_authorized = false
    independent_font = false
    catalog_mutex.lock()
    scan_stop = true
    catalog_mutex.unlock()
    if scan_thread.is_active():
        scan_thread.wait_to_finish()
    enabled = false
    _refresh(true)
    for entry in dirty_viewports.values():
        var viewport = entry.ref.get_ref()
        if viewport != null and viewport.render_target_update_mode == Viewport.UPDATE_ALWAYS:
            viewport.render_target_update_mode = entry.original_mode
    dirty_viewports.clear()
    entries.clear()
    known.clear()
    slot_groups.clear()
    slot_known.clear()
    slot_rows = 0
    cache.clear()
    startup_exact.clear()
    startup_loaded = false
    staged_cache.clear()
    staged_exact.clear()
    staged_exact_bytes = 0
    staged_exact_ready = false
    activation_exact.clear()
    activation_exact_bytes = 0
    activation_observed.clear()
    pending.clear()
    optimized_work.clear()
    json_work.clear()
    if directory_reader != null:
        directory_reader.list_dir_end()
        directory_reader = null

var last_restore_intent = ""
var previous_process_at = -1
var translation_idle_ms = 0
var waiting_for_disable = false

func _restore_before_frame():
    if session == "" or not _exists(session + "/restore-intent.json"):
        return
    var intent = _json(_read(session + "/restore-intent.json", 2048))
    if typeof(intent) != TYPE_DICTIONARY or intent.get("secret", "") != secret:
        return
    var token = intent.get("token", "")
    if token == "" or token == last_restore_intent:
        return
    last_restore_intent = token
    _command({"op": "translationDisable"})
    waiting_for_disable = true

func _process(delta):
    var process_at = _ticks()
    if previous_process_at >= 0:
        translation_idle_ms += clamp(process_at - previous_process_at, 0, 1000)
    previous_process_at = process_at
    _restore_before_frame()
    var latest_locale = TranslationServer.get_locale()
    var effective = active_pack_locale
    if latest_locale != current_locale or _ticks() >= pack_check_at:
        effective = _loaded_locale(latest_locale)
        pack_check_at = _ticks() + 1000
    if latest_locale != current_locale or effective != active_pack_locale:
        active_pack_locale = effective
        catalog_mutex.lock()
        current_locale = latest_locale
        language_revision += 1
        selected_catalog = []
        selected_metadata = []
        catalog_mutex.unlock()
        epoch += 1
        activation_observed.clear()
    if enabled or (independent_font and custom_font != null):
        _refresh()
        call_deferred("_before_draw")
    if session == "":
        return
    # Communication and revocation use real time, including when the game pauses.
    if _ticks() < bridge_poll_at:
        return
    bridge_poll_at = _ticks() + 25
    _flush_writes()
    if speed_authorized and _ticks() - last_request > 60000:
        _speed_restore()
        speed_authorized = false
    if _read(session + "/stop", 1024) == secret or (enabled and translation_idle_ms > 60000):
        _speed_restore()
        speed_authorized = false
        if _read(session + "/stop", 1024) == secret:
            independent_font = false
        enabled = false
        epoch += 1
        _refresh(true)
        if _exists(session + "/stop"):
            set_process(false)
            return
    var q = _json(_read(session + "/request.json", 262144))
    if typeof(q) != TYPE_DICTIONARY or q.get("secret", "") != secret or int(q.get("id", 0)) <= last_id:
        _speed_observe()
        return
    last_id = int(q.id)
    last_request = _ticks()
    translation_idle_ms = 0
    var result = _command(q)
    if not q.get("op", "") in ["speedEnable", "speedDisable", "gameSpeed"]:
        _speed_observe()
    _write("response.json", {"id": last_id, "ok": result != null, "result": result, "reason": "" if result != null else "unsupportedOperation"})

# Parse serialized data only. No ResourceLoader, script compilation, instancing,
# external textures, or third-party object setters are involved in this reader.
var binary_stream = null
var binary_bad = false
var binary_strings = []
var binary_real_size = 4
var binary_format = 0
var binary_items = 0

func _binary_skip(size):
    if size < 0 or binary_stream.get_position() + size > binary_stream.get_size():
        binary_bad = true
        return
    binary_stream.seek(binary_stream.get_position() + size)

func _binary_u32():
    if binary_bad or binary_stream.get_available_bytes() < 4:
        binary_bad = true
        return 0
    return binary_stream.get_u32()

func _binary_u64():
    var low = _binary_u32()
    var high = _binary_u32()
    if binary_stream.big_endian:
        return (low << 32) | high
    return low | (high << 32)

func _binary_count():
    var count = _binary_u32() & 0x7fffffff
    if count > 1000000:
        binary_bad = true
        return 0
    return count

func _binary_string(length = -1):
    if length == -1:
        length = _binary_u32()
    if binary_bad or length < 0 or length > 1048576 or length > binary_stream.get_available_bytes():
        binary_bad = true
        return ""
    if length == 0:
        return ""
    var bytes = binary_stream.get_data(length)[1]
    if bytes[bytes.size() - 1] == 0:
        bytes.resize(bytes.size() - 1)
    return bytes.get_string_from_utf8()

func _binary_name():
    var index = _binary_u32()
    if index & 0x80000000:
        return _binary_string(index & 0x7fffffff)
    if index >= binary_strings.size():
        binary_bad = true
        return ""
    return binary_strings[index]

func _binary_variant(depth = 0):
    binary_items += 1
    if binary_bad or depth > 48 or binary_items > 2000000:
        binary_bad = true
        return null
    var type = _binary_u32()
    match type:
        1, 42, 43:
            return null
        2, 3, 23:
            return _binary_u32()
        40:
            return _binary_u64()
        5, 44:
            return _binary_string()
        4:
            _binary_skip(binary_real_size)
        41:
            _binary_skip(8)
        10, 11, 12, 13, 14, 15, 16, 17, 18, 50, 52:
            var counts = {10:2, 11:4, 12:3, 13:4, 14:4, 15:6, 16:9, 17:12, 18:6, 50:4, 52:16}
            _binary_skip(counts[type] * binary_real_size)
        20:
            _binary_skip(16)
        45, 46, 47, 51:
            var counts = {45:2, 46:4, 47:3, 51:4}
            _binary_skip(counts[type] * 4)
        22:
            if binary_stream.get_available_bytes() < 4:
                binary_bad = true
                return null
            var names = binary_stream.get_u16()
            var subnames = binary_stream.get_u16() & 0x7fff
            if binary_format < 3:
                subnames += 1
            for ignored in range(names + subnames):
                _binary_name()
        24:
            var object_type = _binary_u32()
            if object_type in [2, 3]:
                _binary_skip(4)
            elif object_type == 1:
                _binary_string()
                _binary_string()
            elif object_type != 0:
                binary_bad = true
        26:
            var result = {}
            var count = _binary_count()
            for ignored in range(count):
                var key = _binary_variant(depth + 1)
                var value = _binary_variant(depth + 1)
                if binary_bad:
                    return null
                if typeof(key) in [TYPE_STRING, TYPE_INT]:
                    result[key] = value
                elif typeof(key) == TYPE_ARRAY and key.size() == 2 and typeof(key[0]) == TYPE_STRING and typeof(key[1]) == TYPE_STRING:
                    # Godot 4.6 Translation uses [context, msgid] keys.
                    result[key] = value
            return result
        30:
            var result = []
            var count = _binary_count()
            for ignored in range(count):
                result.append(_binary_variant(depth + 1))
                if binary_bad:
                    return null
            return result
        31:
            var count = _binary_count()
            if count > binary_stream.get_available_bytes():
                binary_bad = true
                return null
            var result = binary_stream.get_data(count)[1]
            _binary_skip((4 - count % 4) % 4)
            return result
        32:
            var count = _binary_count()
            var result = []
            for ignored in range(count):
                result.append(_binary_u32())
                if binary_bad:
                    return null
            return result
        34:
            var count = _binary_count()
            var result = []
            for ignored in range(count):
                result.append(_binary_string())
                if binary_bad:
                    return null
            return result
        33, 35, 36, 37, 48, 49, 53:
            # Godot binary format 6 adds PackedVector4Array (four real_t values).
            # It has no text; consume its bounded payload before the next property.
            var sizes = {33:4, 35:binary_real_size*3, 36:16, 37:binary_real_size*2, 48:8, 49:8, 53:binary_real_size*4}
            _binary_skip(_binary_count() * sizes[type])
        _:
            binary_bad = true
    return null

func _binary_extract(path):
    var data = _read_bytes(path, 33554432)
    if data.size() < 24:
        _warning("二进制资源为空、不可读或超过 32 MB：" + path)
        return
    var stream = StreamPeerBuffer.new()
    stream.data_array = data
    var magic = stream.get_u32()
    if magic == 0x43435352: # RSCC block-compressed resource
        var mode = stream.get_u32()
        var block_size = stream.get_u32()
        var total = stream.get_u32()
        if mode > 4 or block_size < 1 or block_size > 1048576 or total > 33554432:
            _warning("压缩场景超出读取范围：" + path)
            return
        var count = int(total / block_size) + 1
        if count > 100000 or stream.get_available_bytes() < count * 4:
            _warning("压缩场景目录损坏：" + path)
            return
        var lengths = []
        for ignored in range(count):
            lengths.append(stream.get_u32())
        data = _bytes([])
        for index in range(count):
            var length = lengths[index]
            if length > stream.get_available_bytes():
                _warning("压缩场景块损坏：" + path)
                return
            var packed = stream.get_data(length)[1]
            var expected = total % block_size if index == count - 1 else block_size
            if expected == 0:
                continue
            var block = packed.decompress(expected, mode)
            if block.size() != expected:
                _warning("压缩场景无法解压：" + path)
                return
            data.append_array(block)
        stream.data_array = data
        stream.seek(0)
    elif magic != 0x43525352: # RSRC
        _warning("未识别的二进制资源格式：" + path)
        return
    binary_stream = stream
    binary_bad = false
    binary_items = 0
    binary_strings = []
    var big_endian = _binary_u32()
    var real64 = _binary_u32()
    stream.big_endian = big_endian != 0
    var major = _binary_u32()
    _binary_u32() # minor
    binary_format = _binary_u32()
    if not major in [3, 4] or binary_format < 1 or binary_format > (6 if major == 4 else 5):
        _warning("二进制资源版本暂未支持：" + path)
        return
    var resource_type = _binary_string()
    _binary_skip(8) # import metadata
    var flags = 0
    binary_real_size = 8 if real64 else 4
    if major >= 4:
        flags = _binary_u32()
        binary_real_size = 8 if flags & 4 else 4
        _binary_skip(8)
        if flags & 8:
            _binary_string()
        _binary_skip(44)
    else:
        _binary_skip(56)
    var count = _binary_count()
    for ignored in range(count):
        binary_strings.append(_binary_string())
        if binary_bad:
            break
    count = _binary_count()
    for ignored in range(count):
        _binary_string()
        _binary_string()
        if flags & 2:
            _binary_skip(8)
        if binary_bad:
            break
    var offsets = []
    count = _binary_count()
    for ignored in range(count):
        _binary_string()
        offsets.append(_binary_u64())
        if binary_bad:
            break
    # Read internal serialized resources as data, without resolving scripts or objects.
    if binary_bad or offsets.size() == 0:
        _warning("二进制资源索引无法读取：" + path)
        return
    for offset in offsets:
        if offset < 0 or offset >= stream.get_size():
            binary_bad = true
            break
        stream.seek(offset)
        var internal_type = _binary_string()
        var properties = {}
        count = _binary_count()
        for ignored in range(count):
            var key = _binary_name()
            var value = _binary_variant()
            properties[key] = value
            if binary_bad:
                break
        if binary_bad:
            break
        if internal_type == "PackedScene":
            _binary_scene(properties.get("_bundled", {}), path)
        elif properties.has("bucket_table") and properties.has("strings"):
            optimized_work = {"buckets":properties.bucket_table,"strings":properties.strings,"index":0,"row":0,"path":path,"locale":properties.get("locale", "")}
        elif internal_type in ["Translation", "OptimizedTranslation", "PHashTranslation"] and typeof(properties.get("messages")) == TYPE_DICTIONARY:
            for key in properties.messages:
                var value = properties.messages[key]
                if typeof(key) == TYPE_ARRAY and typeof(value) == TYPE_ARRAY:
                    for plural in value:
                        _catalog_add(plural, path, str(key), properties.get("locale", ""), "translation_plural")
                else:
                    _catalog_add(value, path, str(key), properties.get("locale", ""), "translation")
        elif internal_type == "Translation" and typeof(properties.get("messages")) == TYPE_ARRAY:
            # Godot's ordinary Translation serializes alternating key/value
            # strings; CSV-imported OptimizedTranslation uses buckets instead.
            var messages = properties.messages
            if messages.size() % 2 == 0:
                for at in range(0, messages.size(), 2):
                    if typeof(messages[at]) == TYPE_STRING and typeof(messages[at + 1]) == TYPE_STRING:
                        _catalog_add(messages[at + 1], path, messages[at], properties.get("locale", ""), "translation")
        else:
            json_work.append({"value":properties,"path":path,"key":str(offset),"depth":0,"accepted":false,"index":0})
    if binary_bad:
        _warning("二进制资源存在未支持或损坏的字段：" + path)
    binary_stream = null
    binary_strings = []

func _binary_scene(bundle, path):
    if typeof(bundle) != TYPE_DICTIONARY or not bundle.has("names") or not bundle.has("variants") or not bundle.has("nodes"):
        _warning("二进制场景没有可读取的节点表：" + path)
        return
    var names = bundle.names
    var values = bundle.variants
    var nodes = bundle.nodes
    var cursor = 0
    for index in range(min(int(bundle.get("node_count", 0)), 100000)):
        if cursor + 6 > nodes.size():
            _warning("二进制场景节点表不完整：" + path)
            return
        var node_name = int(nodes[cursor + 3]) & 0x3ffff
        var count = int(nodes[cursor + 5])
        cursor += 6
        if count < 0 or cursor + count * 2 + 1 > nodes.size():
            _warning("二进制场景属性表不完整：" + path)
            return
        for ignored in range(count):
            var property = int(nodes[cursor]) & 0x3fffffff
            var value = int(nodes[cursor + 1]) & 0x3fffffff
            cursor += 2
            if property >= names.size() or value >= values.size():
                continue
            var name = names[property]
            if name in ["text", "bbcode_text", "tooltip_text", "hint_tooltip", "placeholder_text", "dialog_text", "window_title"] or ((name.begins_with("popup/item_") or (name.begins_with("item_") and name.length() > 10 and name.substr(5, name.length() - 10).is_valid_integer())) and name.ends_with("/text")):
                _catalog_add(values[value], path, str(index) + ":" + (names[node_name] if node_name < names.size() else "") + ":" + name, "", "scene_binary")
        var groups = int(nodes[cursor])
        cursor += 1 + groups
        if groups < 0 or cursor > nodes.size():
            _warning("二进制场景分组表不完整：" + path)
            return


# Copyright (c) 2006-2009, Salvatore Sanfilippo
# All rights reserved.
#
# Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:
#
#     * Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
#     * Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.
#     * Neither the name of Smaz nor the names of its contributors may be used to endorse or promote products derived from this software without specific prior written permission.
#
# THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
const SMAZ = [
" ", "the", "e", "t", "a", "of", "o", "and", "i", "n", "s", "e ", "r", " th",
" t", "in", "he", "th", "h", "he ", "to", "\r\n", "l", "s ", "d", " a", "an",
"er", "c", " o", "d ", "on", " of", "re", "of ", "t ", ", ", "is", "u", "at",
"   ", "n ", "or", "which", "f", "m", "as", "it", "that", "\n", "was", "en",
"  ", " w", "es", " an", " i", "\r", "f ", "g", "p", "nd", " s", "nd ", "ed ",
"w", "ed", "http://", "for", "te", "ing", "y ", "The", " c", "ti", "r ", "his",
"st", " in", "ar", "nt", ",", " to", "y", "ng", " h", "with", "le", "al", "to ",
"b", "ou", "be", "were", " b", "se", "o ", "ent", "ha", "ng ", "their", "\"",
"hi", "from", " f", "in ", "de", "ion", "me", "v", ".", "ve", "all", "re ",
"ri", "ro", "is ", "co", "f t", "are", "ea", ". ", "her", " m", "er ", " p",
"es ", "by", "they", "di", "ra", "ic", "not", "s, ", "d t", "at ", "ce", "la",
"h ", "ne", "as ", "tio", "on ", "n t", "io", "we", " a ", "om", ", a", "s o",
"ur", "li", "ll", "ch", "had", "this", "e t", "g ", "e\r\n", " wh", "ere",
" co", "e o", "a ", "us", " d", "ss", "\n\r\n", "\r\n\r", "=\"", " be", " e",
"s a", "ma", "one", "t t", "or ", "but", "el", "so", "l ", "e s", "s,", "no",
"ter", " wa", "iv", "ho", "e a", " r", "hat", "s t", "ns", "ch ", "wh", "tr",
"ut", "/", "have", "ly ", "ta", " ha", " on", "tha", "-", " l", "ati", "en ",
"pe", " re", "there", "ass", "si", " fo", "wa", "ec", "our", "who", "its", "z",
"fo", "rs", ">", "ot", "un", "<", "im", "th ", "nc", "ate", "><", "ver", "ad",
" we", "ly", "ee", " n", "id", " cl", "ac", "il", "</", "rt", " wi", "div",
"e, ", " it", "whi", " ma", "ge", "x", "e c", "men", ".com"
]

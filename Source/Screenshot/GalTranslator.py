"""Fusion translation provider for the optional, isolated LunaTranslator profile."""
from collections import deque
import json
import os
import threading
import time

import gobject
import NativeUtils
import windows
from qtsymbols import QApplication
from translator.basetranslator import basetrans


class TS(basetrans):
    def init(self):
        if getattr(self, "started", False):
            return
        self.started = True
        self.lock = threading.RLock()
        # A window and even the provider's key can be reused after a writer
        # is retired. Keep this lifetime independent of the page sequence.
        self.writer_epoch = 0
        self.pipe = None
        self.sequence = 0
        self.accepted_reply = None
        self.keys = set()
        # A compatible source can still decline selection. Keep it separate
        # from confirmed writers until the provider acknowledges the switch.
        self.pending_writers = {}
        self.checking = set()
        self.readers = set()
        self.seen_readers = set()
        self.seen_writers = set()
        self.background_mode = False
        self.writer_font = None
        self.focus_timer = None
        self.changes = deque(maxlen=48)
        self.ready = threading.Event()
        self.owner = None
        self.choice_lock = threading.Lock()
        self.preference = None
        self.forget = False
        self.reopening = False
        self.enabled = False
        self.stopping = False
        threading.Thread(target=self.start_session, daemon=True).start()

    def note(self, event, page=0):
        if hasattr(self, "changes"):
            self.changes.append([event, time.time_ns() // 1000000, page])

    def exchange(self, kind, **data):
        with self.lock:
            events = []
            while self.changes and len(events) < 48:
                events.append(self.changes.popleft())
            if events:
                data["steps"] = events
            self.sequence += 1
            packet = dict(data, n=self.sequence, kind=kind)
            if kind in ("state", "page"):
                packet["generation"] = self.writer_epoch
                # The next packet confirms an accepted response without
                # another round trip. A rejected return value, lost writer
                # or full diagnostic queue must not leave a false receipt.
                if self.accepted_reply is not None:
                    number, epoch = self.accepted_reply
                    self.accepted_reply = None
                    if epoch == packet["generation"] and number + 1 == self.sequence:
                        packet["acceptedReply"] = number
            self.pipe.write((json.dumps(packet, ensure_ascii=False) + "\n").encode("utf-8"))
            line = self.pipe.readline(65537)
            if not line.endswith(b"\n"):
                raise OSError("No reply")
            answer = json.loads(line)
            if answer.get("n") != self.sequence:
                raise ValueError("Stale reply")
            return answer

    @staticmethod
    def ui_ready():
        # A constructed dialog is not necessarily running its event loop.
        # Observe an actual dispatch before opening the private channel.
        def capable():
            return bool(getattr(gobject.base, "textsource", None) and
                        getattr(gobject.base, "hookselectdialog", None))

        for _ in range(200):
            if capable():
                dispatched = threading.Event()
                gobject.base.safeinvokefunction.emit(dispatched.set)
                return dispatched.wait(10) and capable()
            time.sleep(.05)
        return False

    def start_session(self):
        try:
            if not self.ui_ready():
                return
            name = os.environ.pop("FUSION_GAL_SESSION")
            if len(name) != 32 or not all(c in "0123456789abcdef" for c in name):
                return
            with open("\\\\.\\pipe\\FusionGal-" + name, "r+b", buffering=0) as channel:
                self.pipe = channel
                self.session = self.exchange("open")
                # On a fresh Artemis session the provider can discover a
                # title source while Fusion prepares its first page. Discovery
                # never authorizes a writer. On reopen the provider applies
                # the saved selection during discovery, so wait as before.
                discover_first = (self.session.get("sources") == ["EmbedArtemis"]
                                  and self.session.get("previous") is None)
                if discover_first:
                    gobject.base.safeinvokefunction.emit(self.select_game)
                for _ in range(25):
                    self.enabled = self.exchange("state", supported=False)["enabled"]
                    if self.enabled:
                        break
                    time.sleep(.02)
                if not discover_first:
                    gobject.base.safeinvokefunction.emit(self.select_game)
                elif self.enabled:
                    gobject.base.safeinvokefunction.emit(self.activate_discovered)
                while not self.stopping:
                    time.sleep(.05 if not self.keys and self.sequence < 150 else .25)
                    # Snapshot after any in-flight page. A queued poll must
                    # not publish the writer that just disappeared.
                    with self.lock:
                        preference, forget = self.next_choice()
                        reply = self.exchange("state", supported=bool(self.keys), observed=bool(self.seen_readers),
                                              preference=preference, forget=forget)
                        changed = reply["enabled"] != self.enabled
                        self.enabled = reply["enabled"]
                    if changed:
                        gobject.base.safeinvokefunction.emit(self.sync)
        except (OSError, ValueError, KeyError):
            pass
        finally:
            self.stopping = True
            gobject.base.safeinvokefunction.emit(self.finish)

    def matches(self):
        h = self.session["window"]
        pid = self.session["pid"]
        return (windows.GetWindowThreadProcessId(h) == pid and
                os.path.normcase(NativeUtils.GetProcessFileName(pid) or "") ==
                os.path.normcase(self.session["game"]))

    def activate_discovered(self):
        # Runs on the provider UI thread. The event may have arrived
        # before, during or after the first enabled reply. Only activate
        # a still-present, unattempted writer, once.
        if self.stopping or not self.enabled or not self.matches():
            return
        for key in tuple(self.pending_writers):
            if self.pending_writers.get(key, False) is None:
                self.select_source(key)

    def select_game(self):
        if self.stopping or not self.matches():
            self.stopping = True
            return
        self.owner = threading.get_ident()
        self.note("select")
        self.dialog = gobject.base.hookselectdialog
        # Use the provider UI loop, independently of pending page requests.
        from qtsymbols import QTimer
        self.focus_timer = QTimer()
        self.focus_timer.timeout.connect(self.refresh_skip_mode)
        self.dialog.addnewhooksignal.connect(self.source)
        self.dialog.removehooksignal.connect(self.removed)
        self.dialog.update_item_new_line.connect(self.observed)
        s = self.session
        # The private component applies its font at first contact, before
        # reporting whether a KiriKiri text source can accept translations.
        # Leave the native typeface untouched until we select a writer.
        if "EmbedKrkrZ" in s["sources"]:
            from myutils.config import globalconfig
            opts = globalconfig.get("embedded")
            if isinstance(opts, dict) and opts.get("changefont") and opts.get("changefont_font"):
                opts["changefont"] = False
                self.writer_font = opts
        previous = self.portable_choice(s.get("previous"))
        if self.enabled and previous and s["sources"] == ["EmbedArtemis"]:
            # Use only the optional provider's remembered-source setting.
            # Never install a custom source or carry a process address over.
            from myutils.config import savehook_new_data, savehook_new_list
            from myutils.utils import find_or_create_uid, findgameuidofpath
            uid, _ = findgameuidofpath(s["game"])
            if not uid:
                uid = find_or_create_uid(savehook_new_list, s["game"], "Fusion")
                savehook_new_list.insert(0, uid)
            name, channel, subchannel = previous
            savehook_new_data[uid]["embedablehook"] = [[name, 0, channel, subchannel]]
            self.reopening = True
            self.note("reopen")
        gobject.base.selectprocess(([s["pid"]], s["game"], s["window"]), "Fusion")

    # These labels belong to the verified component's KiriKiri renderer.
    # They are observation-only. The list used to enable writing is separate.
    kiri_readers = frozenset((
        "KiriKiri", "KiriKiri1", "KiriKiri2", "KiriKiri2X", "KiriKiriZ",
        "KiriKiriZ Hook", "KiriKiriZX", "KiriKiri4", "krkrz2",
        "TextRender", "Krkr2wcs", "EmbedKrkr2", "EmbedKrkrZ",
    ))

    def live_choice(self, key):
        if key[1] != "EmbedArtemis" or self.session["sources"] != ["EmbedArtemis"]:
            return None
        return self.portable_choice((key[0], getattr(key[2], "ctx", None),
                                     getattr(key[2], "ctx2", None)))

    def revoke_previous(self, key, *, invalid=False):
        # A row can disappear while the cached first page is already
        # in flight and the UI has not yet announced the live source.
        previous = self.portable_choice(self.session.get("previous"))
        if previous is None or previous != self.live_choice(key):
            return
        if self.reopening:
            self.writer_epoch += 1
            self.reopening = False
            self.note("selectionFailed")
        # A normal teardown is not evidence against the next launch.
        if invalid:
            with self.choice_lock:
                self.preference, self.forget = None, True

    def source(self, key, selected, embeddable):
        if self.stopping:
            return
        if embeddable is not True:
            self.revoke_previous(key, invalid=True)
            # Revoke permission before touching provider UI. It can dispatch
            # a second event synchronously. Never select a passive reader.
            was_active = key in self.keys
            if was_active or key in self.pending_writers:
                self.removed(key)
            if was_active:
                if key[1] == "EmbedArtemis":
                    with self.choice_lock:
                        self.preference, self.forget = None, True
                if self.matches() and self.acknowledged(key) is True and key not in self.keys:
                    self.release_source(key)
            if (self.session["sources"] != ["EmbedArtemis"] and key[1] in self.kiri_readers
                    and key not in self.keys and key not in self.pending_writers
                    and len(self.readers) < 64 and self.matches()):
                self.readers.add(key)
            return
        if key[1] not in self.session["sources"] or not self.matches():
            return
        if key in self.keys:
            self.recheck(key, retry_on_text=True)
            return
        if key not in self.pending_writers and len(self.pending_writers) >= 64:
            return
        self.readers.discard(key)
        self.seen_readers.discard(key)
        self.note("added")
        # None marks a source discovered before authorization. A failed
        # selection has its own retry policy and must not be reissued here.
        self.pending_writers[key] = None
        if self.enabled:
            self.select_source(key)

    @staticmethod
    def portable_choice(value):
        # The provider's remembered-source setting uses a name and two
        # channel selectors for equality. The live location is excluded.
        if not isinstance(value, (list, tuple)) or len(value) != 3:
            return None
        name, channel, subchannel = value
        if not (type(name) is str and 0 < len(name) <= 256 and all("!" <= c <= "~" for c in name)):
            return None
        if not all(type(x) is int and 0 <= x <= 0xffffffff for x in (channel, subchannel)):
            return None
        return name, channel, subchannel

    def acknowledged(self, key):
        try:
            return self.dialog._check_tp_using(key)
        except (AttributeError, KeyError, OSError, RuntimeError, TypeError, ValueError):
            return None

    def release_source(self, key):
        try:
            self.dialog._embedbtnfn(key, False)
        except (AttributeError, KeyError, OSError, RuntimeError, TypeError, ValueError):
            # A disappearing row must not prevent release of the rest.
            self.note("selectionFailed")

    def recheck(self, key, retry_on_text):
        # Registration and first output are synchronization points. Do not
        # poll the UI per glyph, on worker callbacks or on a timer.
        if key in self.checking or self.stopping or not self.enabled:
            return
        self.checking.add(key)
        try:
            epoch = self.writer_epoch
            if self.acknowledged(key) is True:
                return
            if key not in self.keys or self.writer_epoch != epoch or not self.matches():
                return
            self.removed(key)
            self.select_source(key, retry_on_text)
        finally:
            self.checking.discard(key)

    def select_source(self, key, retry_on_text=True):
        if self.stopping or not self.enabled or not self.matches():
            return
        # The provider's action returns no success flag. Use the same status
        # query as its own selection UI. Never perform this on a worker.
        self.pending_writers[key] = False
        try:
            self.dialog._embedbtnfn(key, True)
            accepted = self.acknowledged(key)
        except (AttributeError, KeyError, OSError, RuntimeError, TypeError, ValueError):
            accepted = False
        if key not in self.pending_writers:
            return
        if accepted is not True or self.stopping or not self.enabled or not self.matches():
            if key in self.keys:
                self.removed(key)
            if not self.stopping:
                self.pending_writers[key] = retry_on_text
            if self.reopening:
                self.writer_epoch += 1
                self.reopening = False
            self.note("selectionFailed")
            return
        if self.reopening:
            previous = self.portable_choice(self.session.get("previous"))
            if previous and previous != self.live_choice(key):
                self.writer_epoch += 1
        self.pending_writers.pop(key, None)
        self.keys.add(key)
        self.reopening = False
        self.ready.set()
        self.note("selected")
        self.watch_focus()
        if key[1] == "EmbedArtemis":
            from myutils.config import savehook_new_data
            chosen = savehook_new_data[gobject.base.gameuid].get("embedablehook", [])
            # Re-selecting an enabled source can append an identical entry.
            # Decline ambiguous settings instead of choosing the first row.
            choice = self.unique_choice(chosen, key)
            with self.choice_lock:
                self.preference = choice
                self.forget = choice is None
            self.note("unconfirmed" if choice is None else "contextual" if any(choice[1:]) else "confirmed")

    def unique_choice(self, chosen, key):
        if len(self.keys) != 1 or not isinstance(chosen, list) or not 1 <= len(chosen) <= 8:
            return None
        rows = set()
        for item in chosen:
            if not isinstance(item, (tuple, list)) or len(item) != 4 or item[0] != key[0]:
                return None
            choice = self.portable_choice((item[0], item[2], item[3]))
            if choice is None:
                return None
            rows.add(choice)
        choice = rows.pop() if len(rows) == 1 else None
        if key[2] is not None and choice != self.live_choice(key):
            return None
        return choice

    def next_choice(self):
        with self.choice_lock:
            message = self.preference, self.forget
            self.preference, self.forget = None, False
            return message

    def observed(self, key, text):
        if self.stopping or not text:
            return
        # One more attempt on the first real text event, never on a timer
        # or once per glyph. A fresh registration or manual toggle can retry.
        if self.pending_writers.get(key) and self.enabled and self.matches():
            self.select_source(key, retry_on_text=False)
        if key in self.readers and key not in self.seen_readers and self.matches():
            self.seen_readers.add(key)
            self.note("readOnlyText")
        elif key in self.keys and key not in self.seen_writers and self.matches():
            self.recheck(key, retry_on_text=False)
            if key in self.keys:
                self.seen_writers.add(key)
                self.note("displayText")

    def removed(self, key):
        if self.reopening:
            self.revoke_previous(key)
        self.pending_writers.pop(key, None)
        self.readers.discard(key)
        self.seen_readers.discard(key)
        self.seen_writers.discard(key)
        if key in self.keys:
            self.writer_epoch += 1
            self.note("removed")
            self.keys.discard(key)
            with self.choice_lock:
                self.preference = None
            if not self.keys:
                self.ready.clear()
                self.reopening = False
                self.watch_focus()

    def watch_focus(self):
        if self.focus_timer is not None:
            if self.keys and self.enabled and not self.stopping:
                self.focus_timer.start(125)
            else:
                self.focus_timer.stop()
        self.refresh_skip_mode()

    def refresh_skip_mode(self):
        # v12.1.4.12 can dispatch the text but skip drawing the reply when
        # it considers fast-forward active. Respect that preference in the
        # player window. Never collect keystrokes or identify other apps.
        if self.owner != threading.get_ident():
            return
        font = self.writer_font
        # During teardown only reset the font of our still-attached target.
        if self.stopping and (self.enabled or not font or not font.get("changefont")):
            return
        try:
            win = self.session["window"]
            active = windows.GetForegroundWindow()
            writing = bool(self.enabled and self.keys)
            background = bool(writing and (active != win if active else self.background_mode))
            font_changed = font is not None and font.get("changefont") != writing
            if gobject.base.hwnd != win or (self.background_mode == background and not font_changed):
                return
            src = gobject.base.textsource
            pid = self.session["pid"]
            if (not src or src.gameuid != gobject.base.gameuid or
                    pid not in src.pids.get(src.gameuid, ()) or not self.matches() or
                    not callable(getattr(src, "Luna_SettingsEx", None)) or
                    not callable(getattr(src, "set_settings_ex", None))):
                return
            if background or font is not None:
                # Apply the verified provider's settings together. Resetting a
                # writer must also clear its font when focus hasn't changed.
                cfg = src.embedconfig
                if font is not None and cfg is not font:
                    return
                if writing and (not cfg.get("changefont_font") or
                                (font is None and not cfg.get("changefont"))):
                    return
                src.Luna_SettingsEx(pid, int(1000 * cfg["timeout_translate"]), 2, False,
                                    cfg["changefont_font"] if writing else "", cfg["displaymode"], not background,
                                    cfg.get("clearText", False), cfg.get("changefontsize_use", False),
                                    cfg.get("changefontsize", 1.0), True, "")
                if font is not None:
                    font["changefont"] = writing
            else:
                src.set_settings_ex(pid)
            if self.background_mode != background:
                self.background_mode = background
                self.note("backgroundEmbed" if background else "normalEmbed")
        except (AttributeError, TypeError, ValueError, KeyError, OSError, RuntimeError):
            # A closed or unready source must not break ordinary translation.
            return

    def sync(self):
        if not self.enabled:
            self.writer_epoch += 1
        if self.matches():
            if self.enabled:
                for key in tuple(self.keys) + tuple(self.pending_writers):
                    if key in self.keys or key in self.pending_writers:
                        self.select_source(key)
            else:
                for key in tuple(self.keys):
                    self.pending_writers[key] = False
                    self.keys.discard(key)
                    self.seen_writers.discard(key)
                    self.release_source(key)
            if not self.enabled or not self.keys:
                self.reopening = False
                self.ready.clear()
                self.watch_focus()

    def translate(self, content):
        self.note("callback")
        if not self.enabled or not isinstance(content, str) or not 0 < len(content) <= 6000:
            self.note("disabled" if not self.enabled else "invalid")
            return ""
        epoch = self.writer_epoch
        try:
            # Source selection is delivered by the UI thread. Only a worker
            # may wait for that event. Never infer readiness from a delay.
            if not (self.keys or self.reopening) and getattr(self,"owner",None) not in (None, threading.get_ident()):
                self.note("pending")
                self.ready.wait(.18)
            if not (self.keys or self.reopening):
                self.note("notready")
                return ""
            if not self.enabled or getattr(self, "stopping", False):
                self.note("disabled")
                return ""
            def valid():
                return (self.enabled and not self.stopping and self.writer_epoch == epoch
                        and (self.keys or self.reopening) and self.matches()
                        and gobject.base.hwnd == self.session["window"])
            # Serialise only pipe traffic. The UI can still revoke a source
            # while a slow answer is in flight. A first remembered callback
            # that gains its writer during the exchange remains valid.
            with self.lock:
                if not valid():
                    self.note("sourceLost" if epoch != self.writer_epoch else "window")
                    return ""
                self.note("send" if self.keys else "remembered")
                packet = self.exchange("page", text=content)
                answer = packet["result"]
                if not valid():
                    self.note("sourceLost" if epoch != self.writer_epoch else "window", packet.get("n", 0))
                    return ""
                if answer and answer != content and packet.get("n"):
                    self.accepted_reply = (packet["n"], epoch)
                self.note("reply" if answer else "original", packet.get("n", 0))
                return answer
        except (OSError, ValueError, KeyError):
            self.stopping = True
        return ""

    def finish(self):
        try:
            self.enabled = False
            if self.focus_timer is not None:
                self.focus_timer.stop()
            if self.keys:
                self.sync()
            elif self.writer_font is not None:
                self.refresh_skip_mode()
            if gobject.base.textsource:
                gobject.base.textsource.endX()
        finally:
            QApplication.instance().exit(0)

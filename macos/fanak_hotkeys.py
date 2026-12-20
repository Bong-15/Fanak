"""Mac keyboard chords and drag-only menu activation."""
from __future__ import annotations

import ctypes
from dataclasses import dataclass


# Apple virtual key codes identify the physical keyboard keys across layouts.
MODIFIERS = {55: "⌘", 56: "⇧", 58: "⌥", 59: "⌃"}
MODIFIER_CODES = {54: 55, 55: 55, 56: 56, 60: 56, 58: 58, 61: 58, 59: 59, 62: 59}
MODIFIER_SIDES = {55: (55, 54), 56: (56, 60), 58: (58, 61), 59: (59, 62)}
MODIFIER_FLAGS = {55: 1 << 20, 56: 1 << 17, 58: 1 << 19, 59: 1 << 18}
SPECIAL_KEYS = {53: "Esc", 57: "Caps Lock", 63: "Fn/Globe", 72: "볼륨 증가", 73: "볼륨 감소", 74: "음소거", 127: "전원"}
MAX_KEYS = 3
KEY_NAMES = {
    0: "A", 1: "S", 2: "D", 3: "F", 4: "H", 5: "G", 6: "Z", 7: "X", 8: "C", 9: "V", 11: "B",
    12: "Q", 13: "W", 14: "E", 15: "R", 16: "Y", 17: "T", 18: "1", 19: "2", 20: "3", 21: "4", 22: "6", 23: "5",
    24: "=", 25: "9", 26: "7", 27: "-", 28: "8", 29: "0", 30: "]", 31: "O", 32: "U", 33: "[", 34: "I", 35: "P",
    36: "Return", 37: "L", 38: "J", 39: "'", 40: "K", 41: ";", 42: "\\", 43: ",", 44: "/", 45: "N", 46: "M", 47: ".",
    48: "Tab", 49: "Space", 50: "`", 51: "Delete", 64: "F17", 65: "Keypad .", 67: "Keypad *", 69: "Keypad +", 71: "Clear",
    75: "Keypad /", 76: "Keypad Enter", 78: "Keypad -", 79: "F18", 80: "F19", 81: "Keypad =", 82: "Keypad 0", 83: "Keypad 1",
    84: "Keypad 2", 85: "Keypad 3", 86: "Keypad 4", 87: "Keypad 5", 88: "Keypad 6", 89: "Keypad 7", 90: "F20", 91: "Keypad 8",
    92: "Keypad 9", 96: "F5", 97: "F6", 98: "F7", 99: "F3", 100: "F8", 101: "F9", 103: "F11", 105: "F13", 106: "F16",
    107: "F14", 109: "F10", 111: "F12", 113: "F15", 114: "Help", 115: "Home", 116: "Page Up", 117: "Forward Delete",
    118: "F4", 119: "End", 120: "F2", 121: "Page Down", 122: "F1", 123: "←", 124: "→", 125: "↓", 126: "↑",
}


@dataclass(frozen=True)
class HotkeyKey:
    code: int
    label: str


def key_binding(code: int, label: str) -> HotkeyKey:
    if not isinstance(code, int) or isinstance(code, bool) or not 0 <= code <= 127:
        raise ValueError("사용할 수 있는 키를 다시 눌러 주세요.")
    if code in SPECIAL_KEYS:
        raise ValueError(f"{SPECIAL_KEYS[code]} 키는 호출 키로 사용할 수 없습니다.")
    code = MODIFIER_CODES.get(code, code)
    if not isinstance(label, str) or not label.strip():
        label = KEY_NAMES.get(code, f"키 {code}")
    return HotkeyKey(code, MODIFIERS.get(code, label.strip()[:24]))


def normalize_keys(keys) -> tuple[HotkeyKey, ...]:
    result = {}
    for key in keys:
        key = key_binding(key.code, key.label)
        result[key.code] = key
    if not 1 <= len(result) <= MAX_KEYS:
        raise ValueError("호출 키는 1~3개를 동시에 지정할 수 있습니다.")
    order = {55: 0, 59: 1, 58: 2, 56: 3}
    return tuple(sorted(result.values(), key=lambda key: (order.get(key.code, 4), key.code)))


def default_keys(index=0):
    legacy = ((3, "F"), (50, "`"), (5, "G"))
    if not 0 <= index < len(legacy):
        index = 0
    code, label = legacy[index]
    return normalize_keys((HotkeyKey(55, "⌘"), HotkeyKey(56, "⇧"), HotkeyKey(code, label)))


def saved_keys(data):
    """Migrate the three preset values in earlier Fanak Mac versions."""
    try:
        if "hotkey_keys" in data:
            return normalize_keys(HotkeyKey(item["code"], item["label"]) for item in data["hotkey_keys"])
    except (TypeError, KeyError, ValueError, AttributeError):
        pass
    try:
        return default_keys(int(data.get("hotkey_index", 0)))
    except (TypeError, ValueError, AttributeError):
        return default_keys()


def serialize_keys(keys):
    return [{"code": key.code, "label": key.label} for key in normalize_keys(keys)]


def hotkey_label(keys):
    return " + ".join(key.label for key in keys)


def native_key_label(code, text):
    # Cocoa returns private-use characters for function and navigation keys.
    if code not in MODIFIER_CODES and text and text.isprintable() and text.strip() and not any(0xE000 <= ord(char) <= 0xF8FF for char in text):
        return text.upper() if len(text) == 1 and text.isalpha() else text
    return KEY_NAMES.get(code, SPECIAL_KEYS.get(code, ""))


class DragHotkey:
    """Detect one chord per drag, without reading keyboard state during normal typing."""

    def __init__(self, threshold=5):
        self.threshold = threshold
        self.reset()

    def reset(self):
        self.start = None
        self.dragging = False
        self.fired = False

    def check(self, mouse_down, position, is_finder, keys_down):
        if not mouse_down:
            self.reset()
            return False
        if self.start is None:
            self.start = position
            return False
        if self.fired:
            return False
        if not self.dragging:
            x, y = position
            start_x, start_y = self.start
            self.dragging = max(abs(x - start_x), abs(y - start_y)) >= self.threshold
        if self.dragging and is_finder() and keys_down():
            self.fired = True
            return True
        return False


class MacInput:
    """Query only the mouse button and user-selected keys from Core Graphics."""

    def __init__(self):
        self.cg = ctypes.CDLL("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")
        self.cg.CGEventSourceButtonState.argtypes = [ctypes.c_int32, ctypes.c_uint32]
        self.cg.CGEventSourceButtonState.restype = ctypes.c_bool
        self.cg.CGEventSourceKeyState.argtypes = [ctypes.c_int32, ctypes.c_uint16]
        self.cg.CGEventSourceKeyState.restype = ctypes.c_bool
        self.cg.CGPreflightListenEventAccess.argtypes = []
        self.cg.CGPreflightListenEventAccess.restype = ctypes.c_bool
        self.cg.CGRequestListenEventAccess.argtypes = []
        self.cg.CGRequestListenEventAccess.restype = ctypes.c_bool

    def left_down(self):
        return self.cg.CGEventSourceButtonState(0, 0)  # combined session, left button

    def key_down(self, code):
        return any(self.cg.CGEventSourceKeyState(0, side) for side in MODIFIER_SIDES.get(code, (code,)))

    def chord_down(self, keys):
        return all(self.key_down(key.code) for key in keys)

    def is_finder(self):
        from AppKit import NSWorkspace
        application = NSWorkspace.sharedWorkspace().frontmostApplication()
        return bool(application and application.bundleIdentifier() == "com.apple.finder")

    def has_permission(self):
        return self.cg.CGPreflightListenEventAccess()

    def request_permission(self):
        return self.cg.CGRequestListenEventAccess()

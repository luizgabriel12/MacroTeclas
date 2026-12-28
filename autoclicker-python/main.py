"""
AutoClicker Macro — by Luiz
Auto-clicker com interface gráfica, contador de cliques,
velocidade configurável, hotkeys e múltiplos métodos de clique.

Uses Windows low-level mouse hooks (WH_MOUSE_LL) via ctypes
for reliable global click capture.
"""

import ctypes
import ctypes.wintypes
import os
import struct
import sys
import threading
import time
import tkinter as tk
from tkinter import ttk

# ─── Auto-elevate to admin (games often require it) ──────────────────
def is_admin():
    try:
        return ctypes.windll.shell32.IsUserAnAdmin()
    except Exception:
        return False

if not is_admin():
    # Re-run as admin
    try:
        if getattr(sys, 'frozen', False):
            exe = sys.executable
        else:
            exe = sys.executable
        params = ' '.join([f'"{arg}"' for arg in sys.argv])
        if getattr(sys, 'frozen', False):
            ctypes.windll.shell32.ShellExecuteW(None, "runas", exe, params, None, 1)
        else:
            script = os.path.abspath(sys.argv[0])
            ctypes.windll.shell32.ShellExecuteW(None, "runas", exe, f'"{script}"', None, 1)
        sys.exit(0)
    except Exception:
        pass  # Continue without admin if user denies UAC

try:
    import ttkbootstrap as ttkb
    from ttkbootstrap.constants import *
    HAS_TTKB = True
except ImportError:
    HAS_TTKB = False

from pynput.mouse import Button, Controller as MouseController
from pynput.keyboard import Key, KeyCode, Listener as KeyboardListener

# ─── Constants ───────────────────────────────────────────────────────
APP_NAME = "AutoClicker Macro"
VERSION = "1.2.0"
DEFAULT_INTERVAL_MS = 100
MIN_INTERVAL_MS = 1
MAX_INTERVAL_MS = 5000
HOTKEY_TOGGLE = Key.f6
HOTKEY_RESET = Key.f7

MOUSE_BUTTONS = {
    "Esquerdo": Button.left,
    "Direito": Button.right,
    "Meio": Button.middle,
}

CLICK_TYPES = {
    "Simples": 1,
    "Duplo": 2,
}

# Click method names for the UI
CLICK_METHODS = [
    "1 - pynput (SendInput)",
    "2 - mouse_event (Legacy)",
    "3 - SendInput (ctypes)",
    "4 - mouse_event + abs",
]

# ─── Windows API Setup ────────────────────────────────────────────────
WH_MOUSE_LL = 14
WM_LBUTTONDOWN = 0x0201
WM_RBUTTONDOWN = 0x0204
WM_MBUTTONDOWN = 0x0207
MOUSE_DOWN_EVENTS = {WM_LBUTTONDOWN, WM_RBUTTONDOWN, WM_MBUTTONDOWN}

# mouse_event flags
MOUSEEVENTF_LEFTDOWN = 0x0002
MOUSEEVENTF_LEFTUP = 0x0004
MOUSEEVENTF_RIGHTDOWN = 0x0008
MOUSEEVENTF_RIGHTUP = 0x0010
MOUSEEVENTF_MIDDLEDOWN = 0x0020
MOUSEEVENTF_MIDDLEUP = 0x0040
MOUSEEVENTF_ABSOLUTE = 0x8000
MOUSEEVENTF_MOVE = 0x0001

# SendInput constants
INPUT_MOUSE = 0

# Use WinDLL with use_last_error for proper error handling
user32 = ctypes.WinDLL('user32', use_last_error=True)
kernel32 = ctypes.WinDLL('kernel32', use_last_error=True)

# Low-level mouse hook callback type
LRESULT = ctypes.c_long
HOOKPROC = ctypes.CFUNCTYPE(LRESULT, ctypes.c_int, ctypes.wintypes.WPARAM, ctypes.wintypes.LPARAM)

# Set proper function signatures
user32.SetWindowsHookExW.restype = ctypes.wintypes.HHOOK
user32.SetWindowsHookExW.argtypes = [
    ctypes.c_int, HOOKPROC, ctypes.wintypes.HINSTANCE, ctypes.wintypes.DWORD,
]
user32.CallNextHookEx.restype = LRESULT
user32.CallNextHookEx.argtypes = [
    ctypes.wintypes.HHOOK, ctypes.c_int, ctypes.wintypes.WPARAM, ctypes.wintypes.LPARAM,
]
user32.UnhookWindowsHookEx.argtypes = [ctypes.wintypes.HHOOK]
user32.GetMessageW.argtypes = [
    ctypes.POINTER(ctypes.wintypes.MSG), ctypes.wintypes.HWND, ctypes.c_uint, ctypes.c_uint,
]
user32.PostThreadMessageW.argtypes = [
    ctypes.wintypes.DWORD, ctypes.c_uint, ctypes.wintypes.WPARAM, ctypes.wintypes.LPARAM
]
user32.PostThreadMessageW.restype = ctypes.wintypes.BOOL
user32.TranslateMessage.argtypes = [ctypes.POINTER(ctypes.wintypes.MSG)]
user32.DispatchMessageW.argtypes = [ctypes.POINTER(ctypes.wintypes.MSG)]
kernel32.GetModuleHandleW.restype = ctypes.wintypes.HMODULE
kernel32.GetModuleHandleW.argtypes = [ctypes.wintypes.LPCWSTR]
kernel32.GetCurrentThreadId.restype = ctypes.wintypes.DWORD
kernel32.GetCurrentThreadId.argtypes = []


# ─── SendInput Structures ────────────────────────────────────────────
class MOUSEINPUT(ctypes.Structure):
    _fields_ = [
        ("dx", ctypes.c_long),
        ("dy", ctypes.c_long),
        ("mouseData", ctypes.wintypes.DWORD),
        ("dwFlags", ctypes.wintypes.DWORD),
        ("time", ctypes.wintypes.DWORD),
        ("dwExtraInfo", ctypes.POINTER(ctypes.c_ulong)),
    ]

class INPUT(ctypes.Structure):
    class _INPUT(ctypes.Union):
        _fields_ = [("mi", MOUSEINPUT)]
    _fields_ = [
        ("type", ctypes.wintypes.DWORD),
        ("_input", _INPUT),
    ]


def get_button_flags(mouse_button_name):
    """Return (down_flag, up_flag) for the given mouse button."""
    if mouse_button_name == "Direito":
        return MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP
    elif mouse_button_name == "Meio":
        return MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP
    else:  # Esquerdo
        return MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP


# ─── Click Functions ─────────────────────────────────────────────────

def click_pynput(mouse_ctrl, button, click_type):
    """Method 1: pynput (uses SendInput internally)."""
    for _ in range(click_type):
        mouse_ctrl.click(button)


def click_mouse_event(btn_name, click_type):
    """Method 2: Legacy mouse_event API."""
    down, up = get_button_flags(btn_name)
    for _ in range(click_type):
        ctypes.windll.user32.mouse_event(down, 0, 0, 0, 0)
        time.sleep(0.01)
        ctypes.windll.user32.mouse_event(up, 0, 0, 0, 0)


def click_sendinput(btn_name, click_type):
    """Method 3: Direct SendInput via ctypes."""
    down, up = get_button_flags(btn_name)

    for _ in range(click_type):
        # Mouse down
        inp_down = INPUT()
        inp_down.type = INPUT_MOUSE
        inp_down._input.mi.dwFlags = down
        # Mouse up
        inp_up = INPUT()
        inp_up.type = INPUT_MOUSE
        inp_up._input.mi.dwFlags = up

        user32.SendInput(1, ctypes.byref(inp_down), ctypes.sizeof(INPUT))
        time.sleep(0.01)
        user32.SendInput(1, ctypes.byref(inp_up), ctypes.sizeof(INPUT))


def click_mouse_event_abs(btn_name, click_type):
    """Method 4: mouse_event with absolute position (current cursor pos)."""
    down, up = get_button_flags(btn_name)
    # Get current cursor position
    point = ctypes.wintypes.POINT()
    user32.GetCursorPos(ctypes.byref(point))
    # Convert to absolute coordinates (0-65535 range)
    screen_w = user32.GetSystemMetrics(0)
    screen_h = user32.GetSystemMetrics(1)
    abs_x = int(point.x * 65535 / screen_w)
    abs_y = int(point.y * 65535 / screen_h)

    for _ in range(click_type):
        ctypes.windll.user32.mouse_event(
            down | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_MOVE,
            abs_x, abs_y, 0, 0
        )
        time.sleep(0.01)
        ctypes.windll.user32.mouse_event(
            up | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_MOVE,
            abs_x, abs_y, 0, 0
        )


# ─── Global Click Counter (Hardware Polling) ─────────────────────────

# Virtual key codes for mouse buttons
VK_LBUTTON = 0x01
VK_RBUTTON = 0x02
VK_MBUTTON = 0x04


class GlobalClickPoller:
    """
    Counts ALL mouse clicks globally using a low-level Windows hook (WH_MOUSE_LL).
    This captures both physical and synthetic clicks reliably, even rapid ones.
    """

    def __init__(self, on_click_callback):
        self._on_click = on_click_callback
        self._running = False
        self._thread = None
        self._hook_id = None
        self._thread_id = None
        self._hook_proc = HOOKPROC(self._hook_callback)

    def _hook_callback(self, nCode, wParam, lParam):
        if nCode >= 0:
            if wParam in MOUSE_DOWN_EVENTS:
                try:
                    self._on_click()
                except Exception:
                    pass
        return user32.CallNextHookEx(self._hook_id, nCode, wParam, lParam)

    def start(self):
        if self._running:
            return
        self._running = True
        self._thread = threading.Thread(target=self._hook_loop, daemon=True)
        self._thread.start()

    def stop(self):
        if not self._running:
            return
        self._running = False
        if self._thread_id:
            # Send WM_QUIT to the message loop to unblock GetMessageW
            user32.PostThreadMessageW(self._thread_id, 0x0012, 0, 0)
            
    def _hook_loop(self):
        self._thread_id = kernel32.GetCurrentThreadId()
        
        self._hook_id = user32.SetWindowsHookExW(
            WH_MOUSE_LL,
            self._hook_proc,
            kernel32.GetModuleHandleW(None),
            0
        )
        
        if not self._hook_id:
            self._running = False
            return
            
        msg = ctypes.wintypes.MSG()
        while user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
            user32.TranslateMessage(ctypes.byref(msg))
            user32.DispatchMessageW(ctypes.byref(msg))
            
        user32.UnhookWindowsHookEx(self._hook_id)
        self._hook_id = None


# ─── Auto-Clicker Engine ────────────────────────────────────────────

class AutoClicker:
    """Core auto-clicker engine running in a separate thread."""

    def __init__(self):
        self.mouse = MouseController()
        self.running = False
        self.click_count = 0
        self.interval_ms = DEFAULT_INTERVAL_MS
        self.mouse_button = Button.left
        self.mouse_button_name = "Esquerdo"
        self.click_type = 1
        self.max_clicks = 0
        self.click_method = 0  # Index into CLICK_METHODS
        self._thread = None
        self._stop_event = threading.Event()

        # Callbacks
        self.on_click_count_changed = None
        self.on_status_changed = None

        # Start global click counter (hardware polling)
        self._click_poller = GlobalClickPoller(self._on_global_click)
        self._click_poller.start()

    def _on_global_click(self):
        self.click_count += 1
        if self.on_click_count_changed:
            self.on_click_count_changed(self.click_count)
        if self.running and self.max_clicks > 0 and self.click_count >= self.max_clicks:
            self.stop()

    def stop_click_poller(self):
        self._click_poller.stop()

    def start(self):
        if self.running:
            return
        self.running = True
        self._stop_event.clear()
        self._thread = threading.Thread(target=self._click_loop, daemon=True)
        self._thread.start()
        if self.on_status_changed:
            self.on_status_changed(True)

    def stop(self):
        if not self.running:
            return
        self.running = False
        self._stop_event.set()
        if self.on_status_changed:
            self.on_status_changed(False)

    def toggle(self):
        if self.running:
            self.stop()
        else:
            self.start()

    def reset_count(self):
        self.click_count = 0
        if self.on_click_count_changed:
            self.on_click_count_changed(0)

    def _click_loop(self):
        while not self._stop_event.is_set():
            self._do_click()
            self._stop_event.wait(self.interval_ms / 1000.0)

    def _do_click(self):
        """Perform a click using the selected method."""
        method = self.click_method
        if method == 0:
            click_pynput(self.mouse, self.mouse_button, self.click_type)
        elif method == 1:
            click_mouse_event(self.mouse_button_name, self.click_type)
        elif method == 2:
            click_sendinput(self.mouse_button_name, self.click_type)
        elif method == 3:
            click_mouse_event_abs(self.mouse_button_name, self.click_type)


# ─── GUI Application ────────────────────────────────────────────────

class AutoClickerApp:
    """Main GUI application."""

    def __init__(self):
        self.clicker = AutoClicker()
        self.clicker.on_click_count_changed = self._on_click_count
        self.clicker.on_status_changed = self._on_status

        self._build_ui()
        self._start_hotkey_listener()

    def _build_ui(self):
        if HAS_TTKB:
            self.root = ttkb.Window(
                title=APP_NAME,
                themename="darkly",
                size=(500, 720),
                resizable=(False, False),
            )
        else:
            self.root = tk.Tk()
            self.root.title(APP_NAME)
            self.root.geometry("500x720")
            self.root.resizable(False, False)
            self.root.configure(bg="#1a1a2e")

        # Try to set icon
        try:
            if getattr(sys, 'frozen', False):
                base_dir = sys._MEIPASS
            else:
                base_dir = os.path.dirname(os.path.abspath(__file__))
            icon_path = os.path.join(base_dir, "icon.ico")
            if os.path.exists(icon_path):
                self.root.iconbitmap(icon_path)
        except Exception:
            pass

        self.root.protocol("WM_DELETE_WINDOW", self._on_close)
        self.root.attributes('-topmost', True)

        # ─── Styles ──────────────────────────────────────────────────
        style = ttk.Style()
        if HAS_TTKB:
            style.configure("Counter.TLabel", font=("Segoe UI", 48, "bold"))
            style.configure("Status.TLabel", font=("Segoe UI", 13, "bold"))
            style.configure("Header.TLabel", font=("Segoe UI", 10, "bold"))
            style.configure("Info.TLabel", font=("Segoe UI", 9))
        else:
            style.configure("Counter.TLabel", font=("Segoe UI", 48, "bold"), foreground="#e94560", background="#1a1a2e")
            style.configure("Status.TLabel", font=("Segoe UI", 13, "bold"), background="#1a1a2e")
            style.configure("Header.TLabel", font=("Segoe UI", 10, "bold"), foreground="#ffffff", background="#1a1a2e")
            style.configure("Info.TLabel", font=("Segoe UI", 9), foreground="#aaaaaa", background="#1a1a2e")

        # ─── Main container ──────────────────────────────────────────
        main = ttk.Frame(self.root, padding=15)
        main.pack(fill="both", expand=True)

        # ─── Title ───────────────────────────────────────────────────
        title_frame = ttk.Frame(main)
        title_frame.pack(fill="x", pady=(0, 3))
        ttk.Label(title_frame, text="🖱️ AutoClicker Macro", style="Header.TLabel",
                  font=("Segoe UI", 16, "bold")).pack(side="left")

        admin_text = "🛡️ ADMIN" if is_admin() else "⚠️ Sem Admin"
        ttk.Label(title_frame, text=f"v{VERSION} | {admin_text}", style="Info.TLabel").pack(side="right", pady=(5, 0))

        ttk.Separator(main).pack(fill="x", pady=6)

        # ─── Click Counter ───────────────────────────────────────────
        counter_frame = ttk.LabelFrame(main, text="  Contador de Cliques (Global)  ", padding=10)
        counter_frame.pack(fill="x", pady=(0, 8))

        self.counter_var = tk.StringVar(value="0")
        ttk.Label(counter_frame, textvariable=self.counter_var, style="Counter.TLabel",
                  anchor="center").pack(fill="x")

        self.status_var = tk.StringVar(value="⏸ PARADO")
        if HAS_TTKB:
            self.status_label = ttk.Label(counter_frame, textvariable=self.status_var,
                                          style="Status.TLabel", anchor="center", bootstyle="danger")
        else:
            self.status_label = ttk.Label(counter_frame, textvariable=self.status_var,
                                          style="Status.TLabel", anchor="center", foreground="#e94560")
        self.status_label.pack(fill="x", pady=(3, 0))

        # ─── Speed Configuration ─────────────────────────────────────
        speed_frame = ttk.LabelFrame(main, text="  ⚡ Velocidade  ", padding=10)
        speed_frame.pack(fill="x", pady=(0, 8))

        interval_row = ttk.Frame(speed_frame)
        interval_row.pack(fill="x", pady=(0, 3))
        ttk.Label(interval_row, text="Intervalo (ms):", style="Header.TLabel").pack(side="left")

        self.interval_var = tk.IntVar(value=DEFAULT_INTERVAL_MS)
        self.interval_entry = ttk.Spinbox(
            interval_row, from_=MIN_INTERVAL_MS, to=MAX_INTERVAL_MS,
            textvariable=self.interval_var, width=8, font=("Segoe UI", 10),
            command=self._on_interval_change
        )
        self.interval_entry.pack(side="right")

        self.speed_slider = ttk.Scale(
            speed_frame, from_=MIN_INTERVAL_MS, to=MAX_INTERVAL_MS,
            variable=self.interval_var, orient="horizontal",
            command=self._on_slider_change,
        )
        self.speed_slider.pack(fill="x", pady=(3, 1))

        speed_labels = ttk.Frame(speed_frame)
        speed_labels.pack(fill="x")
        ttk.Label(speed_labels, text="Rápido (1ms)", style="Info.TLabel").pack(side="left")
        ttk.Label(speed_labels, text="Lento (5000ms)", style="Info.TLabel").pack(side="right")

        self.cps_var = tk.StringVar(value=f"≈ {1000 / DEFAULT_INTERVAL_MS:.1f} cliques/seg")
        ttk.Label(speed_frame, textvariable=self.cps_var, style="Info.TLabel",
                  anchor="center").pack(fill="x", pady=(3, 0))

        # ─── Click Method ────────────────────────────────────────────
        method_frame = ttk.LabelFrame(main, text="  🔧 Método de Clique  ", padding=10)
        method_frame.pack(fill="x", pady=(0, 8))

        self.method_var = tk.StringVar(value=CLICK_METHODS[0])
        method_combo = ttk.Combobox(method_frame, textvariable=self.method_var,
                                     values=CLICK_METHODS, state="readonly",
                                     font=("Segoe UI", 10))
        method_combo.pack(fill="x")
        method_combo.bind("<<ComboboxSelected>>", self._on_method_change)

        self.method_info_var = tk.StringVar(value="pynput: usa SendInput do Windows internamente")
        ttk.Label(method_frame, textvariable=self.method_info_var, style="Info.TLabel",
                  wraplength=450).pack(fill="x", pady=(4, 0))

        # ─── Options ─────────────────────────────────────────────────
        opts_frame = ttk.LabelFrame(main, text="  ⚙️ Opções  ", padding=10)
        opts_frame.pack(fill="x", pady=(0, 8))

        # Mouse button
        btn_row = ttk.Frame(opts_frame)
        btn_row.pack(fill="x", pady=(0, 4))
        ttk.Label(btn_row, text="Botão do mouse:", style="Header.TLabel").pack(side="left")
        self.btn_var = tk.StringVar(value="Esquerdo")
        btn_combo = ttk.Combobox(btn_row, textvariable=self.btn_var,
                                 values=list(MOUSE_BUTTONS.keys()), state="readonly", width=12)
        btn_combo.pack(side="right")
        btn_combo.bind("<<ComboboxSelected>>", self._on_button_change)

        # Click type
        type_row = ttk.Frame(opts_frame)
        type_row.pack(fill="x", pady=(0, 4))
        ttk.Label(type_row, text="Tipo de clique:", style="Header.TLabel").pack(side="left")
        self.type_var = tk.StringVar(value="Simples")
        type_combo = ttk.Combobox(type_row, textvariable=self.type_var,
                                  values=list(CLICK_TYPES.keys()), state="readonly", width=12)
        type_combo.pack(side="right")
        type_combo.bind("<<ComboboxSelected>>", self._on_type_change)

        # Max clicks
        max_row = ttk.Frame(opts_frame)
        max_row.pack(fill="x", pady=(0, 4))
        ttk.Label(max_row, text="Máx. de cliques:", style="Header.TLabel").pack(side="left")
        max_inner = ttk.Frame(max_row)
        max_inner.pack(side="right")
        self.max_clicks_var = tk.IntVar(value=0)
        self.max_entry = ttk.Spinbox(max_inner, from_=0, to=999999,
                                      textvariable=self.max_clicks_var, width=8,
                                      font=("Segoe UI", 10), command=self._on_max_change)
        self.max_entry.pack(side="left")
        ttk.Label(max_inner, text="(0 = ∞)", style="Info.TLabel").pack(side="left", padx=(5, 0))

        # Always on top
        topmost_row = ttk.Frame(opts_frame)
        topmost_row.pack(fill="x")
        ttk.Label(topmost_row, text="Sempre no topo:", style="Header.TLabel").pack(side="left")
        self.topmost_var = tk.BooleanVar(value=True)
        ttk.Checkbutton(topmost_row, variable=self.topmost_var,
                        command=self._on_topmost_change).pack(side="right")

        # ─── Buttons ─────────────────────────────────────────────────
        btn_frame = ttk.Frame(main)
        btn_frame.pack(fill="x", pady=(3, 3))

        if HAS_TTKB:
            self.toggle_btn = ttkb.Button(
                btn_frame, text="▶  INICIAR  (F6)", bootstyle="success",
                command=self._toggle_click, width=20,
            )
            self.toggle_btn.pack(side="left", expand=True, fill="x", padx=(0, 5))
            self.reset_btn = ttkb.Button(
                btn_frame, text="🔄 RESETAR (F7)", bootstyle="warning-outline",
                command=self._reset_count, width=20,
            )
            self.reset_btn.pack(side="right", expand=True, fill="x", padx=(5, 0))
        else:
            self.toggle_btn = ttk.Button(btn_frame, text="▶  INICIAR  (F6)", command=self._toggle_click)
            self.toggle_btn.pack(side="left", expand=True, fill="x", padx=(0, 5))
            self.reset_btn = ttk.Button(btn_frame, text="🔄 RESETAR (F7)", command=self._reset_count)
            self.reset_btn.pack(side="right", expand=True, fill="x", padx=(5, 0))

        # ─── Hotkey info ─────────────────────────────────────────────
        info_frame = ttk.Frame(main)
        info_frame.pack(fill="x", pady=(3, 0))
        ttk.Label(info_frame, text="Atalhos:  F6 = Iniciar/Parar  |  F7 = Resetar Contador",
                  style="Info.TLabel", anchor="center").pack(fill="x")
        ttk.Label(info_frame, text="📡 Captura global ativo — conta cliques em qualquer janela",
                  style="Info.TLabel", anchor="center").pack(fill="x", pady=(2, 0))

    # ─── Event handlers ──────────────────────────────────────────────
    def _on_slider_change(self, value):
        val = int(float(value))
        self.interval_var.set(val)
        self._on_interval_change()

    def _on_interval_change(self):
        try:
            val = self.interval_var.get()
            val = max(MIN_INTERVAL_MS, min(MAX_INTERVAL_MS, val))
            self.clicker.interval_ms = val
            cps = 1000 / val if val > 0 else 999
            self.cps_var.set(f"≈ {cps:.1f} cliques/seg")
        except (tk.TclError, ValueError):
            pass

    def _on_button_change(self, event=None):
        name = self.btn_var.get()
        self.clicker.mouse_button = MOUSE_BUTTONS[name]
        self.clicker.mouse_button_name = name

    def _on_type_change(self, event=None):
        self.clicker.click_type = CLICK_TYPES[self.type_var.get()]

    def _on_max_change(self):
        try:
            self.clicker.max_clicks = max(0, self.max_clicks_var.get())
        except (tk.TclError, ValueError):
            pass

    def _on_topmost_change(self):
        self.root.attributes('-topmost', self.topmost_var.get())

    def _on_method_change(self, event=None):
        idx = CLICK_METHODS.index(self.method_var.get())
        self.clicker.click_method = idx
        descriptions = [
            "pynput: usa SendInput do Windows internamente",
            "mouse_event: API legada do Windows, boa compatibilidade",
            "SendInput: envio direto via ctypes, método mais oficial",
            "mouse_event + absoluto: envia com posição absoluta do cursor",
        ]
        self.method_info_var.set(descriptions[idx])

    def _toggle_click(self):
        self.clicker.toggle()

    def _reset_count(self):
        self.clicker.reset_count()

    # ─── Callbacks from AutoClicker (thread-safe) ────────────────────
    def _on_click_count(self, count):
        self.root.after(0, lambda: self.counter_var.set(f"{count:,}".replace(",", ".")))

    def _on_status(self, is_running):
        def update():
            if is_running:
                self.status_var.set("▶ CLICANDO...")
                if HAS_TTKB:
                    self.status_label.configure(bootstyle="success")
                    self.toggle_btn.configure(text="⏸  PARAR  (F6)", bootstyle="danger")
                else:
                    self.status_label.configure(foreground="#00ff88")
                    self.toggle_btn.configure(text="⏸  PARAR  (F6)")
            else:
                self.status_var.set("⏸ PARADO")
                if HAS_TTKB:
                    self.status_label.configure(bootstyle="danger")
                    self.toggle_btn.configure(text="▶  INICIAR  (F6)", bootstyle="success")
                else:
                    self.status_label.configure(foreground="#e94560")
                    self.toggle_btn.configure(text="▶  INICIAR  (F6)")
        self.root.after(0, update)

    # ─── Hotkeys ─────────────────────────────────────────────────────
    def _start_hotkey_listener(self):
        def on_press(key):
            if key == HOTKEY_TOGGLE:
                self._toggle_click()
            elif key == HOTKEY_RESET:
                self._reset_count()

        self._kb_listener = KeyboardListener(on_press=on_press)
        self._kb_listener.daemon = True
        self._kb_listener.start()

    # ─── Close ───────────────────────────────────────────────────────
    def _on_close(self):
        self.clicker.stop()
        self.clicker.stop_click_poller()
        self._kb_listener.stop()
        self.root.destroy()

    def run(self):
        self.root.mainloop()


if __name__ == "__main__":
    app = AutoClickerApp()
    app.run()

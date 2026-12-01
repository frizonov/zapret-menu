import ctypes
from ctypes import wintypes
import sys
import threading
import tkinter as tk
from tkinter import filedialog, messagebox, ttk
import webbrowser
from pathlib import Path
from typing import List, Optional

APP_DIR = Path(__file__).resolve().parent
sys.path.insert(0, str(APP_DIR))

import icon_gen
import tray_win32
import zapret_core as core


# Design Tokens (ui-ux-pro-max: Minimalism & Swiss Style - Shield Dark + Connected Green)
BG_MAIN = "#0F172A"       # Deep Slate
BG_CARD = "#192134"       # Elevated Surface
BG_CARD_ALT = "#1E293B"   # Secondary Surface
BG_HOVER = "#293548"      # Interactive Hover
BG_MUTED = "#10192E"      # Recessed Track
BORDER = "#29354D"        # Subtle 1px Border

FG_TEXT = "#F8FAFC"       # Primary Text
FG_MUTED = "#94A3B8"      # Secondary Text

PRIMARY = "#1E3A5F"       # Shield Blue
ACCENT = "#22C55E"        # Connected Green CTA
ACCENT_HOVER = "#16A34A"  # CTA Hover
ON_ACCENT = "#0F172A"     # Dark text on green CTA

DESTRUCTIVE = "#DC2626"
DESTRUCTIVE_HOVER = "#EF4444"
AMBER = "#F59E0B"

FLYOUT_W = 420
FLYOUT_H = 540

FONT_FAMILY = "Segoe UI"


def ensure_admin_and_single_instance() -> bool:
    if not core.is_admin():
        python_exe = sys.executable
        if python_exe.lower().endswith("python.exe"):
            pyw = Path(python_exe).with_name("pythonw.exe")
            if pyw.exists():
                python_exe = str(pyw)
        params = f'"{Path(__file__).resolve()}"'
        ret = ctypes.windll.shell32.ShellExecuteW(
            None, "runas", python_exe, params, str(APP_DIR), 1
        )
        return ret <= 32
    ctypes.windll.kernel32.CreateMutexW(None, False, "Global\\ZapretMenuSingleInstance")
    if ctypes.windll.kernel32.GetLastError() == 183:
        return False
    return True


def style_flyout_window(win: tk.Tk) -> None:
    """Make window a borderless, rounded, non-taskbar tray flyout."""
    try:
        win.update_idletasks()
        hwnd = win.winfo_id()
        GWL_EXSTYLE = -20
        WS_EX_TOOLWINDOW = 0x00000080
        WS_EX_APPWINDOW = 0x00040000
        style = ctypes.windll.user32.GetWindowLongW(hwnd, GWL_EXSTYLE)
        style = (style | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW
        ctypes.windll.user32.SetWindowLongW(hwnd, GWL_EXSTYLE, style)

        # Windows 11 rounded corners (DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2)
        val = ctypes.c_int(2)
        ctypes.windll.dwmapi.DwmSetWindowAttribute(hwnd, 33, ctypes.byref(val), ctypes.sizeof(val))
    except Exception:
        pass


def get_work_area() -> tuple[int, int, int, int]:
    rect = wintypes.RECT()
    ctypes.windll.user32.SystemParametersInfoW(0x0030, 0, ctypes.byref(rect), 0)
    return rect.left, rect.top, rect.right, rect.bottom


def bind_hover(widget: tk.Widget, normal_bg: str, hover_bg: str) -> None:
    def on_enter(_e):
        if str(widget.cget("state")) != "disabled":
            widget.configure(bg=hover_bg)

    def on_leave(_e):
        widget.configure(bg=normal_bg)

    widget.bind("<Enter>", on_enter)
    widget.bind("<Leave>", on_leave)


class ZapretMenuApp:
    def __init__(self) -> None:
        self.root = tk.Tk()
        self.root.title("Zapret Menu")
        self.root.overrideredirect(True)
        self.root.attributes("-topmost", True)
        self.root.configure(bg=BORDER)

        self.ico_path = APP_DIR / "zapret_menu.ico"
        if not self.ico_path.exists():
            icon_gen.create_zapret_ico(self.ico_path)

        self.zapret_root: Optional[Path] = core.load_zapret_root()
        self.profiles: List[Path] = core.list_profiles(self.zapret_root)
        self.profile_names: List[str] = [p.stem for p in self.profiles]
        self.is_testing = False
        self.cancel_test = False
        self.is_busy = False
        self.modal_open = False
        self.results: List[core.ProfileTestResult] = []

        self._setup_styles()
        self._build_ui()
        self._position_flyout()
        style_flyout_window(self.root)

        self._refresh_folder_ui()
        self._refresh_status()

        self.root.bind("<FocusOut>", self._on_focus_out)
        self.root.bind("<Escape>", lambda _e: self.hide_to_tray())

        self.tray = tray_win32.TrayIcon(
            icon_path=str(self.ico_path),
            tooltip="Zapret Menu",
            on_left_click=lambda: self.root.after(0, self.toggle_window),
            menu_builder=self._build_tray_menu,
        )
        self.tray.start()
        self._periodic_refresh()
        self._check_updates_async()

    def _position_flyout(self) -> None:
        _l, _t, right, bottom = get_work_area()
        x = right - FLYOUT_W - 12
        y = bottom - FLYOUT_H - 12
        self.root.geometry(f"{FLYOUT_W}x{FLYOUT_H}+{x}+{y}")

    def _on_focus_out(self, event) -> None:
        if event.widget is not self.root or self.modal_open or self.is_testing:
            return
        self.root.after(80, self._check_hide_if_unfocused)

    def _check_hide_if_unfocused(self) -> None:
        if self.modal_open or self.is_testing:
            return
        try:
            if self.root.focus_get() is None:
                self.hide_to_tray()
        except Exception:
            pass

    def _setup_styles(self) -> None:
        style = ttk.Style(self.root)
        style.theme_use("clam")
        style.configure(
            "Dark.TCombobox",
            fieldbackground=BG_CARD_ALT,
            background=BG_CARD_ALT,
            foreground=FG_TEXT,
            arrowcolor=FG_MUTED,
            bordercolor=BORDER,
            lightcolor=BORDER,
            darkcolor=BORDER,
            padding=4,
        )
        style.map(
            "Dark.TCombobox",
            fieldbackground=[("readonly", BG_CARD_ALT)],
            selectbackground=[("readonly", BG_CARD_ALT)],
            selectforeground=[("readonly", FG_TEXT)],
        )
        style.configure(
            "Dark.Treeview",
            background=BG_CARD,
            fieldbackground=BG_CARD,
            foreground=FG_TEXT,
            borderwidth=0,
            relief="flat",
            rowheight=27,
            font=(FONT_FAMILY, 9),
        )
        style.configure(
            "Dark.Treeview.Heading",
            background=BG_MUTED,
            foreground=FG_MUTED,
            borderwidth=0,
            relief="flat",
            font=(FONT_FAMILY, 8, "bold"),
            padding=(6, 6),
        )
        style.map(
            "Dark.Treeview",
            background=[("selected", PRIMARY)],
            foreground=[("selected", FG_TEXT)],
        )
        style.layout("Dark.Treeview", [("Dark.Treeview.treearea", {"sticky": "nswe"})])

    def _draw_logo_icon(self, parent: tk.Widget) -> tk.Canvas:
        c = tk.Canvas(parent, width=22, height=22, bg=BG_MAIN, highlightthickness=0)
        # Shield polygon
        c.create_polygon(
            11, 2, 19, 5, 19, 12, 11, 20, 3, 12, 3, 5,
            fill=PRIMARY, outline=ACCENT, width=1.5, smooth=True
        )
        # Inner lightning bolt
        c.create_polygon(
            12, 6, 8, 12, 11, 12, 10, 16, 14, 10, 11, 10,
            fill=ACCENT, outline=""
        )
        return c

    def _set_progress(self, pct: int, color: str = ACCENT) -> None:
        self.progress_canvas.update_idletasks()
        w = max(self.progress_canvas.winfo_width(), FLYOUT_W - 32)
        self.progress_canvas.delete("fill")
        if pct > 0:
            fill_w = max(4, int(w * (pct / 100.0)))
            self.progress_canvas.create_rectangle(0, 0, fill_w, 4, fill=color, outline="", tags="fill")

    def _build_ui(self) -> None:
        container = tk.Frame(self.root, bg=BG_MAIN)
        container.pack(fill="both", expand=True, padx=1, pady=1)

        # ── Header ──────────────────────────────────────────────
        header = tk.Frame(container, bg=BG_MAIN)
        header.pack(fill="x", padx=16, pady=(14, 10))

        logo = self._draw_logo_icon(header)
        logo.pack(side="left", padx=(0, 8))

        tk.Label(
            header, text="Zapret Menu", font=(FONT_FAMILY, 11, "bold"), bg=BG_MAIN, fg=FG_TEXT
        ).pack(side="left")

        close_btn = tk.Button(
            header,
            text="×",
            font=(FONT_FAMILY, 12),
            bg=BG_MAIN,
            fg=FG_MUTED,
            activebackground=BG_HOVER,
            activeforeground=FG_TEXT,
            relief="flat",
            bd=0,
            padx=7,
            pady=0,
            cursor="hand2",
            command=self.hide_to_tray,
        )
        close_btn.pack(side="right")
        bind_hover(close_btn, BG_MAIN, BG_HOVER)

        self.refresh_btn = tk.Button(
            header,
            text="↻",
            font=(FONT_FAMILY, 10, "bold"),
            bg=BG_CARD_ALT,
            fg=FG_MUTED,
            activebackground=BG_HOVER,
            activeforeground=FG_TEXT,
            relief="flat",
            bd=0,
            padx=8,
            pady=2,
            cursor="hand2",
            command=self.on_refresh_profiles,
        )
        self.refresh_btn.pack(side="right", padx=(4, 6))
        bind_hover(self.refresh_btn, BG_CARD_ALT, BG_HOVER)

        self.pick_folder_btn = tk.Button(
            header,
            text="Папка",
            font=(FONT_FAMILY, 8, "bold"),
            bg=BG_CARD_ALT,
            fg=FG_TEXT,
            activebackground=BG_HOVER,
            activeforeground=FG_TEXT,
            relief="flat",
            bd=0,
            padx=10,
            pady=3,
            cursor="hand2",
            command=self.on_pick_folder,
        )
        self.pick_folder_btn.pack(side="right")
        bind_hover(self.pick_folder_btn, BG_CARD_ALT, BG_HOVER)

        # ── Hero Status Card ────────────────────────────────────
        card = tk.Frame(container, bg=BG_CARD, highlightbackground=BORDER, highlightthickness=1)
        card.pack(fill="x", padx=16, pady=(0, 10))

        top_row = tk.Frame(card, bg=BG_CARD)
        top_row.pack(fill="x", padx=14, pady=(12, 6))

        self.status_dot = tk.Canvas(top_row, width=10, height=10, bg=BG_CARD, highlightthickness=0)
        self.status_dot.create_oval(1, 1, 9, 9, fill=AMBER, outline="", tags="dot")
        self.status_dot.pack(side="left", pady=(2, 0))

        self.status_label = tk.Label(
            top_row, text="ПРОВЕРКА...", font=(FONT_FAMILY, 9, "bold"), bg=BG_CARD, fg=FG_MUTED
        )
        self.status_label.pack(side="left", padx=(8, 0))

        self.toggle_btn = tk.Button(
            top_row,
            text="Запустить",
            font=(FONT_FAMILY, 8, "bold"),
            bg=BG_CARD_ALT,
            fg=FG_TEXT,
            activebackground=BG_HOVER,
            activeforeground=FG_TEXT,
            relief="flat",
            bd=0,
            padx=14,
            pady=5,
            cursor="hand2",
            command=self.on_toggle_service,
        )
        self.toggle_btn.pack(side="right")
        bind_hover(self.toggle_btn, BG_CARD_ALT, BG_HOVER)

        sub_row = tk.Frame(card, bg=BG_CARD)
        sub_row.pack(fill="x", padx=14, pady=(0, 12))

        self.active_profile_lbl = tk.Label(
            sub_row, text="—", font=(FONT_FAMILY, 11, "bold"), bg=BG_CARD, fg=FG_TEXT
        )
        self.active_profile_lbl.pack(side="left")

        self.folder_lbl = tk.Label(
            sub_row, text="", font=(FONT_FAMILY, 8), bg=BG_CARD, fg=FG_MUTED
        )
        self.folder_lbl.pack(side="right", pady=(3, 0))

        # ── Unobtrusive Update Banner ───────────────────────────
        self.update_url = ""
        self.update_banner = tk.Frame(
            container, bg=PRIMARY, highlightbackground="#3B82F6", highlightthickness=1
        )
        self.update_lbl = tk.Label(
            self.update_banner, text="", font=(FONT_FAMILY, 8), bg=PRIMARY, fg=FG_TEXT
        )
        self.update_lbl.pack(side="left", padx=(10, 4), pady=6)

        upd_close = tk.Button(
            self.update_banner,
            text="×",
            font=(FONT_FAMILY, 10),
            bg=PRIMARY,
            fg=FG_MUTED,
            activebackground="#2563EB",
            activeforeground=FG_TEXT,
            relief="flat",
            bd=0,
            padx=6,
            cursor="hand2",
            command=self._hide_update_banner,
        )
        upd_close.pack(side="right", padx=(0, 4), pady=3)

        upd_btn = tk.Button(
            self.update_banner,
            text="Обновить",
            font=(FONT_FAMILY, 8, "bold"),
            bg="#2563EB",
            fg=FG_TEXT,
            activebackground="#1D4ED8",
            activeforeground=FG_TEXT,
            relief="flat",
            bd=0,
            padx=10,
            pady=3,
            cursor="hand2",
            command=lambda: webbrowser.open(self.update_url) if self.update_url else None,
        )
        upd_btn.pack(side="right", padx=(0, 2), pady=4)
        bind_hover(upd_btn, "#2563EB", "#1D4ED8")

        # ── Primary CTA Button ──────────────────────────────────
        self.test_btn = tk.Button(
            container,
            text="Автоподбор лучшего профиля",
            font=(FONT_FAMILY, 10, "bold"),
            bg=ACCENT,
            fg=ON_ACCENT,
            activebackground=ACCENT_HOVER,
            activeforeground=ON_ACCENT,
            relief="flat",
            bd=0,
            pady=10,
            cursor="hand2",
            command=self.on_auto_test,
        )
        self.test_btn.pack(fill="x", padx=16, pady=(0, 8))
        bind_hover(self.test_btn, ACCENT, ACCENT_HOVER)

        # ── Progress & Feedback ─────────────────────────────────
        prog_frame = tk.Frame(container, bg=BG_MAIN)
        prog_frame.pack(fill="x", padx=16, pady=(0, 8))

        self.progress_canvas = tk.Canvas(prog_frame, height=4, bg=BG_MUTED, highlightthickness=0)
        self.progress_canvas.pack(fill="x")

        self.progress_lbl = tk.Label(
            prog_frame,
            text="Нажми для автоматической проверки всех профилей.",
            font=(FONT_FAMILY, 8),
            bg=BG_MAIN,
            fg=FG_MUTED,
            anchor="w",
        )
        self.progress_lbl.pack(fill="x", pady=(5, 0))

        # ── Results Table ───────────────────────────────────────
        table_frame = tk.Frame(container, bg=BG_CARD, highlightbackground=BORDER, highlightthickness=1)
        table_frame.pack(fill="both", expand=True, padx=16, pady=(0, 10))

        cols = ("profile", "score", "discord", "youtube", "ping")
        self.tree = ttk.Treeview(
            table_frame, columns=cols, show="headings", style="Dark.Treeview", selectmode="browse"
        )
        self.tree.heading("profile", text="ПРОФИЛЬ", anchor="w")
        self.tree.heading("score", text="ИТОГ", anchor="center")
        self.tree.heading("discord", text="DC", anchor="center")
        self.tree.heading("youtube", text="YT", anchor="center")
        self.tree.heading("ping", text="ПИНГ", anchor="center")

        self.tree.column("profile", width=165, anchor="w")
        self.tree.column("score", width=50, anchor="center")
        self.tree.column("discord", width=48, anchor="center")
        self.tree.column("youtube", width=48, anchor="center")
        self.tree.column("ping", width=55, anchor="center")

        self.tree.tag_configure("best", background="#143326", foreground="#4ADE80")
        self.tree.tag_configure("even", background=BG_CARD, foreground=FG_TEXT)
        self.tree.tag_configure("odd", background="#1D263B", foreground=FG_TEXT)

        vsb = ttk.Scrollbar(table_frame, orient="vertical", command=self.tree.yview)
        self.tree.configure(yscrollcommand=vsb.set)
        self.tree.pack(side="left", fill="both", expand=True)
        vsb.pack(side="right", fill="y")
        self.tree.bind("<Double-1>", self.on_tree_double_click)

        # ── Bottom Control Bar ──────────────────────────────────
        bottom = tk.Frame(container, bg=BG_CARD, highlightbackground=BORDER, highlightthickness=1)
        bottom.pack(fill="x", padx=16, pady=(0, 14))

        inner_b = tk.Frame(bottom, bg=BG_CARD)
        inner_b.pack(fill="x", padx=10, pady=8)

        self.profile_var = tk.StringVar()
        self.profile_combo = ttk.Combobox(
            inner_b,
            textvariable=self.profile_var,
            values=self.profile_names,
            state="readonly",
            style="Dark.TCombobox",
            width=22,
        )
        self.profile_combo.pack(side="left", padx=(0, 6))

        self.apply_btn = tk.Button(
            inner_b,
            text="Применить",
            font=(FONT_FAMILY, 8, "bold"),
            bg=BG_CARD_ALT,
            fg=FG_TEXT,
            activebackground=BG_HOVER,
            activeforeground=FG_TEXT,
            relief="flat",
            bd=0,
            padx=12,
            pady=4,
            cursor="hand2",
            command=self.on_apply_selected,
        )
        self.apply_btn.pack(side="left")
        bind_hover(self.apply_btn, BG_CARD_ALT, BG_HOVER)

        exit_btn = tk.Button(
            inner_b,
            text="Выход",
            font=(FONT_FAMILY, 8),
            bg=BG_CARD,
            fg=FG_MUTED,
            activebackground=BG_HOVER,
            activeforeground=DESTRUCTIVE,
            relief="flat",
            bd=0,
            padx=8,
            pady=4,
            cursor="hand2",
            command=self.quit_app,
        )
        exit_btn.pack(side="right")
        bind_hover(exit_btn, BG_CARD, BG_HOVER)

    def _refresh_folder_ui(self) -> None:
        self.profiles = core.list_profiles(self.zapret_root)
        self.profile_names = [p.stem for p in self.profiles]
        self.profile_combo.configure(values=self.profile_names)

        if self.zapret_root and core.is_valid_zapret_dir(self.zapret_root):
            ver = core.get_local_version(self.zapret_root) or self.zapret_root.name
            self.folder_lbl.configure(text=f"v{ver} • {len(self.profiles)} проф.", fg=FG_MUTED)
            current = self.profile_var.get()
            if current not in self.profile_names:
                active = core.get_active_service_profile()
                if active in self.profile_names:
                    self.profile_var.set(active)
                elif self.profile_names:
                    self.profile_var.set(self.profile_names[0])
                else:
                    self.profile_var.set("")
        else:
            self.folder_lbl.configure(text="папка не выбрана", fg=DESTRUCTIVE)
            self.profile_var.set("")

    def on_pick_folder(self) -> None:
        if self.is_testing or self.is_busy:
            return
        self.modal_open = True
        try:
            initial = str(self.zapret_root.parent if self.zapret_root else Path.home() / "OneDrive" / "Desktop")
            chosen = filedialog.askdirectory(
                parent=self.root,
                title="Выбери папку Zapret (где лежат .bat и папка bin)",
                initialdir=initial,
            )
        finally:
            self.modal_open = False
            self.show_window()
        if not chosen:
            return
        path = Path(chosen)
        if not core.is_valid_zapret_dir(path):
            self._show_error(
                f"В папке\n{path}\nне найден файл bin\\winws.exe.\nВыбери корневую папку zapret."
            )
            return
        self.zapret_root = path
        core.save_zapret_root(path)
        self.results.clear()
        for row in self.tree.get_children():
            self.tree.delete(row)
        self._refresh_folder_ui()
        self.progress_lbl.configure(text=f"Папка {path.name}: найдено {len(self.profiles)} конфигов.")
        self._hide_update_banner()
        self._check_updates_async()

    def on_refresh_profiles(self) -> None:
        if self.is_testing or self.is_busy:
            return
        self._refresh_folder_ui()
        self.progress_lbl.configure(text=f"Обновлено: {len(self.profiles)} конфигов.")

    def _hide_update_banner(self) -> None:
        self.update_banner.pack_forget()

    def _check_updates_async(self) -> None:
        root_dir = self.zapret_root
        if not root_dir:
            return

        def worker():
            info = core.check_zapret_update(root_dir)
            if info:
                local_v, remote_v, url = info
                self.root.after(0, lambda: self._show_update_banner(local_v, remote_v, url))

        threading.Thread(target=worker, daemon=True).start()

    def _show_update_banner(self, local_v: str, remote_v: str, url: str) -> None:
        self.update_url = url
        self.update_lbl.configure(text=f"Доступна v{remote_v} (сейчас v{local_v})")
        self.update_banner.pack(fill="x", padx=16, pady=(0, 8), before=self.test_btn)

    def _refresh_status(self) -> None:
        if self.is_testing:
            return
        running = core.is_winws_running()
        active = core.get_active_service_profile() or "—"
        if running:
            self.status_dot.itemconfig("dot", fill=ACCENT)
            self.status_label.configure(text="РАБОТАЕТ", fg=ACCENT)
            self.toggle_btn.configure(text="Остановить", fg=DESTRUCTIVE)
        else:
            self.status_dot.itemconfig("dot", fill=DESTRUCTIVE)
            self.status_label.configure(text="ОСТАНОВЛЕН", fg=DESTRUCTIVE)
            self.toggle_btn.configure(text="Запустить", fg=ACCENT)

        self.active_profile_lbl.configure(text=active)
        if active in self.profile_names and not self.profile_var.get():
            self.profile_var.set(active)

        if hasattr(self, "tray"):
            state_txt = "Работает" if running else "Остановлен"
            self.tray.update_tooltip(f"Zapret Menu: {state_txt} ({active})")

    def _periodic_refresh(self) -> None:
        self._refresh_status()
        self.root.after(4000, self._periodic_refresh)

    def _set_controls_enabled(self, enabled: bool) -> None:
        state = "normal" if enabled else "disabled"
        self.toggle_btn.configure(state=state)
        self.apply_btn.configure(state=state)
        self.pick_folder_btn.configure(state=state)
        self.refresh_btn.configure(state=state)
        self.profile_combo.configure(state="readonly" if enabled else "disabled")

    def on_toggle_service(self) -> None:
        if self.is_busy or self.is_testing:
            return
        running = core.is_winws_running()
        if not running and (not self.zapret_root or not self.profiles):
            self.progress_lbl.configure(text="Сначала выбери папку Zapret.")
            return

        self.is_busy = True
        self._set_controls_enabled(False)

        def worker():
            try:
                if running:
                    core.stop_all_zapret()
                    msg = "Zapret остановлен."
                else:
                    name = self.profile_var.get() or core.get_active_service_profile()
                    match = next((p for p in self.profiles if p.stem == name), self.profiles[0])
                    ok, msg = core.start_service_with_profile(match, self.zapret_root)
                    if not ok:
                        self.root.after(0, lambda m=msg: self._show_error(m))
                self.root.after(0, lambda m=msg: self.progress_lbl.configure(text=m))
            finally:
                self.is_busy = False
                self.root.after(0, lambda: self._set_controls_enabled(True))
                self.root.after(0, self._refresh_status)

        threading.Thread(target=worker, daemon=True).start()

    def _show_error(self, msg: str) -> None:
        self.modal_open = True
        try:
            messagebox.showerror("Zapret Menu", msg, parent=self.root)
        finally:
            self.modal_open = False

    def on_apply_selected(self) -> None:
        name = self.profile_var.get()
        if not name or self.is_busy or self.is_testing:
            return
        match = next((p for p in self.profiles if p.stem == name), None)
        if match:
            self._apply_profile(match)

    def on_tree_double_click(self, _event) -> None:
        if self.is_busy or self.is_testing:
            return
        sel = self.tree.selection()
        if not sel:
            return
        prof_name = str(self.tree.item(sel[0], "values")[0]).removeprefix("★ ")
        match = next((p for p in self.profiles if p.stem == prof_name), None)
        if match:
            self.profile_var.set(match.stem)
            self._apply_profile(match)

    def _apply_profile(self, bat_path: Path) -> None:
        if not self.zapret_root:
            return
        self.is_busy = True
        self._set_controls_enabled(False)
        self.progress_lbl.configure(text=f"Запускаю {bat_path.stem}...")

        def worker():
            try:
                ok, msg = core.start_service_with_profile(bat_path, self.zapret_root)
                self.root.after(0, lambda m=msg: self.progress_lbl.configure(text=m))
                if not ok:
                    self.root.after(0, lambda m=msg: self._show_error(m))
            finally:
                self.is_busy = False
                self.root.after(0, lambda: self._set_controls_enabled(True))
                self.root.after(0, self._refresh_status)

        threading.Thread(target=worker, daemon=True).start()

    def on_auto_test(self) -> None:
        if self.is_testing:
            self.cancel_test = True
            self.progress_lbl.configure(text="Останавливаю тест...")
            return
        if self.is_busy:
            return

        self._refresh_folder_ui()
        if not self.zapret_root or not self.profiles:
            self.progress_lbl.configure(text="В выбранной папке не найдены .bat конфиги.")
            return

        self.is_testing = True
        self.cancel_test = False
        self.results.clear()
        for row in self.tree.get_children():
            self.tree.delete(row)

        self._set_controls_enabled(False)
        self.status_dot.itemconfig("dot", fill=AMBER)
        self.status_label.configure(text="ТЕСТИРОВАНИЕ", fg=AMBER)
        self.test_btn.configure(text="Остановить тестирование", bg=DESTRUCTIVE, fg=FG_TEXT)
        bind_hover(self.test_btn, DESTRUCTIVE, DESTRUCTIVE_HOVER)
        self._set_progress(0)

        zapret_root = self.zapret_root
        profiles_snapshot = list(self.profiles)

        def worker():
            targets = core.load_test_targets(zapret_root)
            total = len(profiles_snapshot)
            try:
                for idx, prof in enumerate(profiles_snapshot, start=1):
                    if self.cancel_test:
                        break
                    self.root.after(
                        0,
                        lambda i=idx, p=prof: self.progress_lbl.configure(
                            text=f"Тест {i}/{total}: {p.stem}..."
                        ),
                    )
                    res = core.benchmark_profile(
                        prof, zapret_root, targets, cancel_check=lambda: self.cancel_test
                    )
                    if not self.cancel_test:
                        self.results.append(res)
                        self.root.after(0, self._update_results_table)
                    pct = round((idx / total) * 100)
                    self.root.after(0, lambda v=pct: self._set_progress(v))

                if self.cancel_test:
                    self.root.after(0, lambda: self.progress_lbl.configure(text="Тест отменён."))
                elif self.results:
                    best = max(self.results, key=lambda r: (r.weighted_score, r.passed_checks, -r.avg_ms))
                    self.root.after(
                        0,
                        lambda b=best: self.progress_lbl.configure(
                            text=f"Лучший: {b.profile.stem} ({b.success_pct}%). Применяю..."
                        ),
                    )
                    ok, msg = core.start_service_with_profile(best.profile, zapret_root)
                    self.root.after(0, lambda b=best: self.profile_var.set(b.profile.stem))
                    if ok:
                        self.root.after(
                            0,
                            lambda b=best: self.progress_lbl.configure(
                                text=f"Готово: {b.profile.stem} ({b.success_pct}%, {int(b.avg_ms)} мс)"
                            ),
                        )
                    else:
                        self.root.after(0, lambda m=msg: self._show_error(m))
            finally:
                self.is_testing = False
                self.root.after(0, self._restore_test_btn)
                self.root.after(0, lambda: self._set_controls_enabled(True))
                self.root.after(0, self._refresh_status)

        threading.Thread(target=worker, daemon=True).start()

    def _restore_test_btn(self) -> None:
        self.test_btn.configure(text="Автоподбор лучшего профиля", bg=ACCENT, fg=ON_ACCENT)
        bind_hover(self.test_btn, ACCENT, ACCENT_HOVER)

    def _update_results_table(self) -> None:
        for row in self.tree.get_children():
            self.tree.delete(row)
        sorted_res = sorted(
            self.results, key=lambda r: (r.weighted_score, r.passed_checks, -r.avg_ms), reverse=True
        )
        for i, r in enumerate(sorted_res):
            tag = "best" if i == 0 else ("even" if i % 2 == 0 else "odd")
            prefix = "★ " if i == 0 else ""
            ping_txt = f"{int(r.avg_ms)} мс" if r.avg_ms < 9000 else "—"
            self.tree.insert(
                "",
                "end",
                tags=(tag,),
                values=(
                    f"{prefix}{r.profile.stem}",
                    f"{r.success_pct}%",
                    f"{r.discord_ok}/{r.discord_total}",
                    f"{r.youtube_ok}/{r.youtube_total}",
                    ping_txt,
                ),
            )

    def hide_to_tray(self) -> None:
        self.root.withdraw()

    def show_window(self) -> None:
        self._position_flyout()
        self.root.deiconify()
        self.root.lift()
        self.root.focus_force()

    def toggle_window(self) -> None:
        if self.root.state() == "withdrawn" or not self.root.winfo_viewable():
            self.show_window()
        else:
            self.hide_to_tray()

    def _build_tray_menu(self):
        running = core.is_winws_running()
        active = core.get_active_service_profile() or "—"
        status_line = f"Статус: {'Работает' if running else 'Остановлен'} ({active})"
        toggle_label = "Остановить Zapret" if running else "Запустить Zapret"
        return [
            (status_line, None, False),
            ("---", None, True),
            ("Открыть меню", lambda: self.root.after(0, self.show_window), True),
            (toggle_label, lambda: self.root.after(0, self.on_toggle_service), not self.is_testing),
            (
                "Автоподбор профиля",
                lambda: self.root.after(0, self._tray_auto_test),
                not self.is_testing,
            ),
            ("---", None, True),
            ("Выход", lambda: self.root.after(0, self.quit_app), True),
        ]

    def _tray_auto_test(self) -> None:
        self.show_window()
        if not self.is_testing:
            self.on_auto_test()

    def quit_app(self) -> None:
        self.cancel_test = True
        self.tray.stop()
        self.root.destroy()

    def run(self) -> None:
        self.root.mainloop()


if __name__ == "__main__":
    if ensure_admin_and_single_instance():
        app = ZapretMenuApp()
        app.run()

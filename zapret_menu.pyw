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


BG_MAIN = "#12151e"
BG_CARD = "#1b202e"
BG_CARD_ALT = "#252c3f"
FG_TEXT = "#f1f5f9"
FG_MUTED = "#94a3b8"
ACCENT = "#38bdf8"
ACCENT_HOVER = "#0ea5e9"
GREEN = "#34d399"
RED = "#f87171"
AMBER = "#fbbf24"
BORDER = "#2e374d"

FLYOUT_W = 410
FLYOUT_H = 520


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
    ctypes.windll.user32.SystemParametersInfoW(0x0030, 0, ctypes.byref(rect), 0)  # SPI_GETWORKAREA
    return rect.left, rect.top, rect.right, rect.bottom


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
        if event.widget is not self.root:
            return
        if self.modal_open or self.is_testing:
            return
        # Check if focus moved to a child widget (e.g. Combobox dropdown)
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
            arrowcolor=FG_TEXT,
            bordercolor=BORDER,
            lightcolor=BORDER,
            darkcolor=BORDER,
        )
        style.map(
            "Dark.TCombobox",
            fieldbackground=[("readonly", BG_CARD_ALT)],
            selectbackground=[("readonly", BG_CARD_ALT)],
            selectforeground=[("readonly", FG_TEXT)],
        )
        style.configure(
            "Dark.Horizontal.TProgressbar",
            troughcolor=BG_CARD_ALT,
            background=ACCENT,
            bordercolor=BORDER,
            lightcolor=ACCENT,
            darkcolor=ACCENT,
        )
        style.configure(
            "Dark.Treeview",
            background=BG_CARD,
            fieldbackground=BG_CARD,
            foreground=FG_TEXT,
            bordercolor=BORDER,
            rowheight=24,
            font=("Segoe UI", 8),
        )
        style.configure(
            "Dark.Treeview.Heading",
            background=BG_CARD_ALT,
            foreground=FG_MUTED,
            bordercolor=BORDER,
            font=("Segoe UI", 8, "bold"),
            relief="flat",
        )
        style.map("Dark.Treeview", background=[("selected", "#1d4ed8")], foreground=[("selected", "#ffffff")])

    def _build_ui(self) -> None:
        # Outer 1px border frame
        container = tk.Frame(self.root, bg=BG_MAIN)
        container.pack(fill="both", expand=True, padx=1, pady=1)

        # Compact Header Bar
        header = tk.Frame(container, bg=BG_MAIN)
        header.pack(fill="x", padx=12, pady=(10, 6))

        tk.Label(header, text="Zapret Menu", font=("Segoe UI", 11, "bold"), bg=BG_MAIN, fg=FG_TEXT).pack(
            side="left"
        )

        tk.Button(
            header,
            text="✕",
            font=("Segoe UI", 9, "bold"),
            bg=BG_MAIN,
            fg=FG_MUTED,
            activebackground=BG_CARD_ALT,
            activeforeground=FG_TEXT,
            relief="flat",
            padx=6,
            cursor="hand2",
            command=self.hide_to_tray,
        ).pack(side="right")

        self.refresh_btn = tk.Button(
            header,
            text="↻",
            font=("Segoe UI", 9, "bold"),
            bg=BG_CARD_ALT,
            fg=FG_TEXT,
            activebackground=BORDER,
            activeforeground=FG_TEXT,
            relief="flat",
            padx=7,
            pady=1,
            cursor="hand2",
            command=self.on_refresh_profiles,
        )
        self.refresh_btn.pack(side="right", padx=(4, 4))

        self.pick_folder_btn = tk.Button(
            header,
            text="📁 Папка",
            font=("Segoe UI", 8, "bold"),
            bg=BG_CARD_ALT,
            fg=ACCENT,
            activebackground=BORDER,
            activeforeground=ACCENT,
            relief="flat",
            padx=8,
            pady=2,
            cursor="hand2",
            command=self.on_pick_folder,
        )
        self.pick_folder_btn.pack(side="right")

        # Status Card
        card = tk.Frame(container, bg=BG_CARD, highlightbackground=BORDER, highlightthickness=1)
        card.pack(fill="x", padx=12, pady=(0, 8))

        top_row = tk.Frame(card, bg=BG_CARD)
        top_row.pack(fill="x", padx=12, pady=(10, 4))

        self.status_dot = tk.Label(top_row, text="●", font=("Segoe UI", 12), bg=BG_CARD, fg=AMBER)
        self.status_dot.pack(side="left")

        self.status_label = tk.Label(
            top_row, text="Проверка...", font=("Segoe UI", 10, "bold"), bg=BG_CARD, fg=FG_TEXT
        )
        self.status_label.pack(side="left", padx=(6, 0))

        self.toggle_btn = tk.Button(
            top_row,
            text="Запустить",
            font=("Segoe UI", 8, "bold"),
            bg=BG_CARD_ALT,
            fg=FG_TEXT,
            activebackground=BORDER,
            activeforeground=FG_TEXT,
            relief="flat",
            padx=12,
            pady=4,
            cursor="hand2",
            command=self.on_toggle_service,
        )
        self.toggle_btn.pack(side="right")

        sub_row = tk.Frame(card, bg=BG_CARD)
        sub_row.pack(fill="x", padx=12, pady=(0, 8))

        self.active_profile_lbl = tk.Label(
            sub_row, text="Профиль: —", font=("Segoe UI", 8, "bold"), bg=BG_CARD, fg=ACCENT
        )
        self.active_profile_lbl.pack(side="left")

        self.folder_lbl = tk.Label(
            sub_row, text="", font=("Segoe UI", 8), bg=BG_CARD, fg=FG_MUTED
        )
        self.folder_lbl.pack(side="right")

        # Unobtrusive update banner (hidden until needed)
        self.update_url = ""
        self.update_banner = tk.Frame(
            container, bg="#172554", highlightbackground="#1d4ed8", highlightthickness=1
        )
        self.update_lbl = tk.Label(
            self.update_banner, text="", font=("Segoe UI", 8), bg="#172554", fg="#bfdbfe"
        )
        self.update_lbl.pack(side="left", padx=(8, 4), pady=5)
        tk.Button(
            self.update_banner,
            text="✕",
            font=("Segoe UI", 8, "bold"),
            bg="#172554",
            fg="#93c5fd",
            activebackground="#1e3a8a",
            activeforeground="#ffffff",
            relief="flat",
            padx=4,
            cursor="hand2",
            command=self._hide_update_banner,
        ).pack(side="right", padx=(0, 4), pady=3)
        tk.Button(
            self.update_banner,
            text="Скачать",
            font=("Segoe UI", 8, "bold"),
            bg="#2563eb",
            fg="#ffffff",
            activebackground="#1d4ed8",
            activeforeground="#ffffff",
            relief="flat",
            padx=8,
            pady=2,
            cursor="hand2",
            command=lambda: webbrowser.open(self.update_url) if self.update_url else None,
        ).pack(side="right", padx=(0, 2), pady=3)

        # Primary Auto-Test button
        self.test_btn = tk.Button(
            container,
            text="⚡  Тест всех профилей и выбрать лучший",
            font=("Segoe UI", 10, "bold"),
            bg=ACCENT,
            fg="#0b1120",
            activebackground=ACCENT_HOVER,
            activeforeground="#0b1120",
            relief="flat",
            pady=8,
            cursor="hand2",
            command=self.on_auto_test,
        )
        self.test_btn.pack(fill="x", padx=12, pady=(0, 6))

        # Progress bar & info
        prog_frame = tk.Frame(container, bg=BG_MAIN)
        prog_frame.pack(fill="x", padx=12, pady=(0, 6))

        self.progress = ttk.Progressbar(
            prog_frame, style="Dark.Horizontal.TProgressbar", mode="determinate", maximum=100
        )
        self.progress.pack(fill="x")

        self.progress_lbl = tk.Label(
            prog_frame,
            text="Нажми для автоподбора лучшего профиля.",
            font=("Segoe UI", 8),
            bg=BG_MAIN,
            fg=FG_MUTED,
            anchor="w",
        )
        self.progress_lbl.pack(fill="x", pady=(3, 0))

        # Results table
        table_frame = tk.Frame(container, bg=BG_CARD, highlightbackground=BORDER, highlightthickness=1)
        table_frame.pack(fill="both", expand=True, padx=12, pady=(0, 8))

        cols = ("profile", "score", "discord", "youtube", "ping")
        self.tree = ttk.Treeview(
            table_frame, columns=cols, show="headings", style="Dark.Treeview", selectmode="browse"
        )
        self.tree.heading("profile", text="Профиль")
        self.tree.heading("score", text="Итог")
        self.tree.heading("discord", text="DC")
        self.tree.heading("youtube", text="YT")
        self.tree.heading("ping", text="Пинг")

        self.tree.column("profile", width=165, anchor="w")
        self.tree.column("score", width=48, anchor="center")
        self.tree.column("discord", width=48, anchor="center")
        self.tree.column("youtube", width=48, anchor="center")
        self.tree.column("ping", width=55, anchor="center")

        vsb = ttk.Scrollbar(table_frame, orient="vertical", command=self.tree.yview)
        self.tree.configure(yscrollcommand=vsb.set)
        self.tree.pack(side="left", fill="both", expand=True)
        vsb.pack(side="right", fill="y")
        self.tree.bind("<Double-1>", self.on_tree_double_click)

        # Bottom bar
        bottom = tk.Frame(container, bg=BG_CARD, highlightbackground=BORDER, highlightthickness=1)
        bottom.pack(fill="x", padx=12, pady=(0, 10))

        inner_b = tk.Frame(bottom, bg=BG_CARD)
        inner_b.pack(fill="x", padx=8, pady=7)

        self.profile_var = tk.StringVar()
        self.profile_combo = ttk.Combobox(
            inner_b,
            textvariable=self.profile_var,
            values=self.profile_names,
            state="readonly",
            style="Dark.TCombobox",
            width=22,
        )
        self.profile_combo.pack(side="left", padx=(2, 6))

        self.apply_btn = tk.Button(
            inner_b,
            text="Применить",
            font=("Segoe UI", 8, "bold"),
            bg=BG_CARD_ALT,
            fg=FG_TEXT,
            activebackground=BORDER,
            activeforeground=FG_TEXT,
            relief="flat",
            padx=10,
            pady=3,
            cursor="hand2",
            command=self.on_apply_selected,
        )
        self.apply_btn.pack(side="left")

        tk.Button(
            inner_b,
            text="Выход",
            font=("Segoe UI", 8),
            bg=BG_CARD_ALT,
            fg=FG_MUTED,
            activebackground=BORDER,
            activeforeground=RED,
            relief="flat",
            padx=8,
            pady=3,
            cursor="hand2",
            command=self.quit_app,
        ).pack(side="right")

    def _refresh_folder_ui(self) -> None:
        self.profiles = core.list_profiles(self.zapret_root)
        self.profile_names = [p.stem for p in self.profiles]
        self.profile_combo.configure(values=self.profile_names)

        if self.zapret_root and core.is_valid_zapret_dir(self.zapret_root):
            ver = core.get_local_version(self.zapret_root) or self.zapret_root.name
            self.folder_lbl.configure(text=f"v{ver} ({len(self.profiles)})", fg=FG_MUTED)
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
            self.folder_lbl.configure(text="папка не выбрана", fg=RED)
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
            self.modal_open = True
            try:
                messagebox.showerror(
                    "Неверная папка",
                    f"В папке\n{path}\nне найден файл bin\\winws.exe.\nВыбери корневую папку zapret.",
                    parent=self.root,
                )
            finally:
                self.modal_open = False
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
        self.update_lbl.configure(text=f"✨ Новая версия {remote_v} (сейчас {local_v})")
        self.update_banner.pack(fill="x", padx=12, pady=(0, 8), before=self.test_btn)

    def _refresh_status(self) -> None:
        if self.is_testing:
            return
        running = core.is_winws_running()
        active = core.get_active_service_profile() or "—"
        if running:
            self.status_dot.configure(fg=GREEN)
            self.status_label.configure(text="Работает")
            self.toggle_btn.configure(text="⏹ Остановить", fg=RED)
        else:
            self.status_dot.configure(fg=RED)
            self.status_label.configure(text="Остановлен")
            self.toggle_btn.configure(text="▶ Запустить", fg=GREEN)

        self.active_profile_lbl.configure(text=f"Профиль: {active}")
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
        self.status_dot.configure(fg=AMBER)
        self.status_label.configure(text="Тестирование...")
        self.test_btn.configure(text="⏹  Остановить тест", bg=RED, fg="#ffffff", activebackground="#ef4444")
        self.progress["value"] = 0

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
                            text=f"Тестирую {i}/{total}: {p.stem}..."
                        ),
                    )
                    res = core.benchmark_profile(
                        prof, zapret_root, targets, cancel_check=lambda: self.cancel_test
                    )
                    if not self.cancel_test:
                        self.results.append(res)
                        self.root.after(0, self._update_results_table)
                    pct = round((idx / total) * 100)
                    self.root.after(0, lambda v=pct: self.progress.configure(value=v))

                if self.cancel_test:
                    self.root.after(0, lambda: self.progress_lbl.configure(text="Тест отменён."))
                elif self.results:
                    best = max(self.results, key=lambda r: (r.weighted_score, r.passed_checks, -r.avg_ms))
                    self.root.after(
                        0,
                        lambda b=best: self.progress_lbl.configure(
                            text=f"Лучший: {b.profile.stem} ({b.success_pct}%). Запускаю..."
                        ),
                    )
                    ok, msg = core.start_service_with_profile(best.profile, zapret_root)
                    self.root.after(0, lambda b=best: self.profile_var.set(b.profile.stem))
                    if ok:
                        self.root.after(
                            0,
                            lambda b=best: self.progress_lbl.configure(
                                text=f"Готово! {b.profile.stem} ({b.success_pct}%, {int(b.avg_ms)} мс)"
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
        self.test_btn.configure(
            text="⚡  Тест всех профилей и выбрать лучший",
            bg=ACCENT,
            fg="#0b1120",
            activebackground=ACCENT_HOVER,
        )

    def _update_results_table(self) -> None:
        for row in self.tree.get_children():
            self.tree.delete(row)
        sorted_res = sorted(
            self.results, key=lambda r: (r.weighted_score, r.passed_checks, -r.avg_ms), reverse=True
        )
        for i, r in enumerate(sorted_res):
            prefix = "★ " if i == 0 else ""
            ping_txt = f"{int(r.avg_ms)} мс" if r.avg_ms < 9000 else "—"
            self.tree.insert(
                "",
                "end",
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
        toggle_label = "⏹ Остановить Zapret" if running else "▶ Запустить Zapret"
        return [
            (status_line, None, False),
            ("---", None, True),
            ("Открыть меню", lambda: self.root.after(0, self.show_window), True),
            (toggle_label, lambda: self.root.after(0, self.on_toggle_service), not self.is_testing),
            (
                "⚡ Тест и выбор лучшего",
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

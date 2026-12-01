import ctypes
import json
import os
import re
import subprocess
import time
import urllib.request
from concurrent.futures import ThreadPoolExecutor, as_completed
from dataclasses import dataclass
from pathlib import Path
from typing import Callable, List, Optional, Tuple


APP_DATA_DIR = Path(os.environ.get("LOCALAPPDATA", Path.home() / "AppData" / "Local")) / "ZapretMenu"
CONFIG_FILE = APP_DATA_DIR / "config.json"

SERVICE_NAME = "zapret"
REG_SUBKEY = r"SYSTEM\CurrentControlSet\Services\zapret"
REG_VALUE_NAME = "zapret-discord-youtube"
GITHUB_VERSION_URL = "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/main/.service/version.txt"
GITHUB_LATEST_URL = "https://github.com/Flowseal/zapret-discord-youtube/releases/latest"


def _parse_ver_tuple(ver: str) -> Tuple[int, ...]:
    nums = re.findall(r"\d+", ver)
    return tuple(int(n) for n in nums) if nums else (0,)


def get_local_version(zapret_root: Optional[Path]) -> Optional[str]:
    if not zapret_root:
        return None
    svc = zapret_root / "service.bat"
    if svc.is_file():
        try:
            head = svc.read_text(encoding="utf-8", errors="ignore")[:1000]
            m = re.search(r'LOCAL_VERSION\s*=\s*([0-9]+(?:\.[0-9]+)+)', head, re.IGNORECASE)
            if m:
                return m.group(1)
        except Exception:
            pass
    m = re.search(r'([0-9]+\.[0-9]+(?:\.[0-9]+)*)', zapret_root.name)
    return m.group(1) if m else None


def check_zapret_update(zapret_root: Optional[Path]) -> Optional[Tuple[str, str, str]]:
    """Return (local_ver, remote_ver, release_url) if a newer version exists, else None."""
    local_ver = get_local_version(zapret_root)
    if not local_ver:
        return None
    try:
        req = urllib.request.Request(
            GITHUB_VERSION_URL,
            headers={"Cache-Control": "no-cache", "User-Agent": "ZapretMenu"},
        )
        with urllib.request.urlopen(req, timeout=4) as resp:
            remote_ver = resp.read().decode("utf-8", errors="ignore").strip()
        if remote_ver and _parse_ver_tuple(remote_ver) > _parse_ver_tuple(local_ver):
            return local_ver, remote_ver, GITHUB_LATEST_URL
    except Exception:
        pass
    return None


def is_valid_zapret_dir(path: Path) -> bool:
    return path.is_dir() and (path / "bin" / "winws.exe").is_file()


def find_default_zapret_dir() -> Optional[Path]:
    """Auto-detect zapret folder on Desktop (OneDrive or standard) or UserProfile."""
    candidates: List[Path] = []
    for base in [
        Path.home() / "OneDrive" / "Desktop",
        Path.home() / "Desktop",
        Path.home(),
    ]:
        if base.is_dir():
            for p in base.iterdir():
                if p.is_dir() and "zapret" in p.name.lower() and is_valid_zapret_dir(p):
                    candidates.append(p)
    if candidates:
        # Prefer newest / highest version name
        candidates.sort(key=lambda p: natural_sort_key(p.name), reverse=True)
        return candidates[0]
    return None


def load_zapret_root() -> Optional[Path]:
    APP_DATA_DIR.mkdir(parents=True, exist_ok=True)
    if CONFIG_FILE.exists():
        try:
            data = json.loads(CONFIG_FILE.read_text(encoding="utf-8"))
            saved = Path(data.get("zapret_root", ""))
            if is_valid_zapret_dir(saved):
                return saved
        except Exception:
            pass
    detected = find_default_zapret_dir()
    if detected:
        save_zapret_root(detected)
    return detected


def save_zapret_root(path: Path) -> None:
    APP_DATA_DIR.mkdir(parents=True, exist_ok=True)
    CONFIG_FILE.write_text(
        json.dumps({"zapret_root": str(path)}, ensure_ascii=False, indent=2),
        encoding="utf-8",
    )


def is_admin() -> bool:
    try:
        return bool(ctypes.windll.shell32.IsUserAnAdmin())
    except Exception:
        return False


def natural_sort_key(name: str):
    return [int(part) if part.isdigit() else part.lower() for part in re.split(r"(\d+)", name)]


def list_profiles(zapret_root: Optional[Path]) -> List[Path]:
    if not zapret_root or not is_valid_zapret_dir(zapret_root):
        return []
    files = [
        p
        for p in zapret_root.glob("*.bat")
        if p.is_file() and not p.name.lower().startswith("service")
    ]
    files.sort(key=lambda p: natural_sort_key(p.stem))
    return files


def load_game_filter_ports(zapret_root: Path) -> Tuple[str, str]:
    tcp_port = "12"
    udp_port = "12"
    game_filter_file = zapret_root / "utils" / "game_filter.enabled"
    if not game_filter_file.exists():
        return tcp_port, udp_port

    mode = "disabled"
    tcp_range = "1024-65535"
    udp_range = "1024-65535"
    try:
        for raw_line in game_filter_file.read_text(encoding="utf-8", errors="ignore").splitlines():
            line = raw_line.strip()
            if not line or "=" not in line:
                continue
            k, v = [x.strip() for x in line.split("=", 1)]
            kl = k.lower()
            if kl == "mode":
                mode = v.lower()
            elif kl == "all":
                mode = "all"
            elif kl == "tcp":
                mode = "tcp"
                if v:
                    tcp_range = v
            elif kl == "udp":
                mode = "udp"
                if v:
                    udp_range = v
        if mode == "all":
            return tcp_range, udp_range
        if mode == "tcp":
            return tcp_range, "12"
        if mode == "udp":
            return "12", udp_range
    except Exception:
        pass
    return tcp_port, udp_port


def parse_bat_winws_args(bat_path: Path, zapret_root: Path) -> List[str]:
    """Extract winws.exe command-line arguments from any general*.bat file."""
    text = bat_path.read_text(encoding="utf-8", errors="ignore")
    raw_lines = text.splitlines()
    joined_lines: List[str] = []
    buf = ""
    for line in raw_lines:
        stripped = line.rstrip()
        if stripped.endswith("^"):
            buf += stripped[:-1] + " "
        else:
            buf += stripped
            joined_lines.append(buf)
            buf = ""
    if buf:
        joined_lines.append(buf)

    winws_line = ""
    for line in joined_lines:
        if "winws.exe" in line.lower():
            idx = line.lower().find("winws.exe")
            after = line[idx + len("winws.exe") :].lstrip()
            if after.startswith('"'):
                after = after[1:].lstrip()
            winws_line = after
            break

    if not winws_line:
        raise ValueError(f"Не найдена команда winws.exe в {bat_path.name}")

    game_tcp, game_udp = load_game_filter_ports(zapret_root)
    bin_dir = zapret_root / "bin"
    lists_dir = zapret_root / "lists"
    bin_str = str(bin_dir) + os.sep
    lists_str = str(lists_dir) + os.sep

    winws_line = (
        winws_line.replace("%BIN%", bin_str)
        .replace("%LISTS%", lists_str)
        .replace("%~dp0", str(zapret_root) + os.sep)
        .replace("%GameFilterTCP%", game_tcp)
        .replace("%GameFilterUDP%", game_udp)
        .replace("%GameFilter%", game_tcp)
        .replace("^^", "^")
    )

    args: List[str] = []
    current = []
    in_quotes = False
    for ch in winws_line:
        if ch == '"':
            in_quotes = not in_quotes
        elif ch.isspace() and not in_quotes:
            if current:
                args.append("".join(current))
                current = []
        else:
            current.append(ch)
    if current:
        args.append("".join(current))

    return args


def _run_silent(cmd: List[str], timeout: int = 15) -> subprocess.CompletedProcess:
    startupinfo = subprocess.STARTUPINFO()
    startupinfo.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    return subprocess.run(
        cmd,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="ignore",
        timeout=timeout,
        startupinfo=startupinfo,
        creationflags=subprocess.CREATE_NO_WINDOW,
    )


def get_active_service_profile() -> Optional[str]:
    try:
        import winreg

        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, REG_SUBKEY) as key:
            val, _ = winreg.QueryValueEx(key, REG_VALUE_NAME)
            return str(val)
    except Exception:
        return None


def set_active_service_profile_reg(profile_stem: str) -> None:
    _run_silent(
        [
            "reg",
            "add",
            f"HKLM\\{REG_SUBKEY}",
            "/v",
            REG_VALUE_NAME,
            "/t",
            "REG_SZ",
            "/d",
            profile_stem,
            "/f",
        ]
    )


def is_winws_running() -> bool:
    res = _run_silent(["tasklist", "/FI", "IMAGENAME eq winws.exe"])
    return "winws.exe" in res.stdout.lower()


def service_exists() -> bool:
    res = _run_silent(["sc", "query", SERVICE_NAME])
    return res.returncode == 0


def stop_all_zapret() -> None:
    if service_exists():
        _run_silent(["net", "stop", SERVICE_NAME], timeout=15)
    _run_silent(["taskkill", "/IM", "winws.exe", "/F"], timeout=10)
    time.sleep(0.35)


def start_service_with_profile(bat_path: Path, zapret_root: Path) -> Tuple[bool, str]:
    if not is_admin():
        return False, "Требуются права администратора"
    if not is_valid_zapret_dir(zapret_root):
        return False, f"В папке {zapret_root} не найден bin\\winws.exe"

    winws_exe = zapret_root / "bin" / "winws.exe"
    args = parse_bat_winws_args(bat_path, zapret_root)
    quoted_args = []
    for a in args:
        if any(c in a for c in (" ", "\t", ";")) or ("=" in a and any(c in a for c in ("\\", "/"))):
            quoted_args.append(f'\\"{a}\\"')
        else:
            quoted_args.append(a)
    bin_path_value = f'\\"{winws_exe}\\" ' + " ".join(quoted_args)

    stop_all_zapret()
    if service_exists():
        _run_silent(["sc", "delete", SERVICE_NAME], timeout=10)
        time.sleep(0.3)

    _run_silent(["netsh", "interface", "tcp", "set", "global", "timestamps=enabled"], timeout=10)
    create_res = _run_silent(
        [
            "sc",
            "create",
            SERVICE_NAME,
            "binPath=",
            bin_path_value,
            "DisplayName=",
            "zapret",
            "start=",
            "auto",
        ],
        timeout=15,
    )
    if create_res.returncode != 0:
        return False, f"Ошибка sc create: {create_res.stdout or create_res.stderr}"

    _run_silent(["sc", "description", SERVICE_NAME, "Zapret DPI bypass software"], timeout=10)
    start_res = _run_silent(["sc", "start", SERVICE_NAME], timeout=15)
    if start_res.returncode != 0:
        return False, f"Ошибка sc start: {start_res.stdout or start_res.stderr}"

    set_active_service_profile_reg(bat_path.stem)
    time.sleep(0.5)
    if is_winws_running():
        return True, f"Запущен профиль: {bat_path.stem}"
    return False, "Сервис создан, но winws.exe не запустился"


def start_temporary_winws(bat_path: Path, zapret_root: Path) -> subprocess.Popen:
    winws_exe = zapret_root / "bin" / "winws.exe"
    bin_dir = zapret_root / "bin"
    args = parse_bat_winws_args(bat_path, zapret_root)
    startupinfo = subprocess.STARTUPINFO()
    startupinfo.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    return subprocess.Popen(
        [str(winws_exe)] + args,
        cwd=str(bin_dir),
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        startupinfo=startupinfo,
        creationflags=subprocess.CREATE_NO_WINDOW,
    )


@dataclass
class Target:
    name: str
    url: str
    weight: float = 1.0


def load_test_targets(zapret_root: Optional[Path]) -> List[Target]:
    targets: List[Target] = []
    targets_file = (zapret_root / "utils" / "targets.txt") if zapret_root else None
    if targets_file and targets_file.exists():
        for line in targets_file.read_text(encoding="utf-8", errors="ignore").splitlines():
            line = line.strip()
            if not line or line.startswith("#") or "=" not in line:
                continue
            k, v = [x.strip() for x in line.split("=", 1)]
            v = v.strip('"').strip("'")
            if v.upper().startswith("PING:"):
                continue
            kl = k.lower()
            weight = 2.0 if ("discord" in kl or "youtube" in kl) else 1.0
            targets.append(Target(name=k, url=v, weight=weight))
    if not targets:
        targets = [
            Target("DiscordMain", "https://discord.com", 2.0),
            Target("DiscordGateway", "https://gateway.discord.gg", 2.0),
            Target("DiscordCDN", "https://cdn.discordapp.com", 2.0),
            Target("YouTubeWeb", "https://www.youtube.com", 2.0),
            Target("YouTubeShort", "https://youtu.be", 2.0),
            Target("YouTubeImage", "https://i.ytimg.com", 2.0),
            Target("GoogleMain", "https://www.google.com", 1.0),
            Target("CloudflareWeb", "https://www.cloudflare.com", 1.0),
        ]
    return targets


@dataclass
class ProfileTestResult:
    profile: Path
    passed_checks: int
    total_checks: int
    weighted_score: float
    avg_ms: float
    discord_ok: int
    discord_total: int
    youtube_ok: int
    youtube_total: int
    error: Optional[str] = None

    @property
    def success_pct(self) -> int:
        if self.total_checks == 0:
            return 0
        return round((self.passed_checks / self.total_checks) * 100)


def _check_single_curl(target: Target, tls_args: List[str], timeout_sec: int = 3) -> Tuple[bool, float]:
    cmd = [
        "curl.exe",
        "-I",
        "-s",
        "-m",
        str(timeout_sec),
        "--connect-timeout",
        "2",
        "-w",
        "%{http_code} %{time_total}",
        "-o",
        "NUL",
    ] + tls_args + [target.url]
    try:
        res = _run_silent(cmd, timeout=timeout_sec + 2)
        out = res.stdout.strip()
        parts = out.split()
        if len(parts) == 2 and parts[0].isdigit():
            code = int(parts[0])
            elapsed_ms = float(parts[1]) * 1000.0
            if 100 <= code < 500:
                return True, elapsed_ms
    except Exception:
        pass
    return False, timeout_sec * 1000.0


def benchmark_profile(
    bat_path: Path,
    zapret_root: Path,
    targets: List[Target],
    cancel_check: Optional[Callable[[], bool]] = None,
) -> ProfileTestResult:
    stop_all_zapret()
    proc: Optional[subprocess.Popen] = None
    try:
        proc = start_temporary_winws(bat_path, zapret_root)
        time.sleep(0.6)
        if proc.poll() is not None:
            return ProfileTestResult(
                profile=bat_path,
                passed_checks=0,
                total_checks=len(tasks) if False else len(targets) * 2,
                weighted_score=0.0,
                avg_ms=9999.0,
                discord_ok=0,
                discord_total=sum(1 for t in targets if "discord" in t.name.lower()) * 2,
                youtube_ok=0,
                youtube_total=sum(1 for t in targets if "youtube" in t.name.lower()) * 2,
                error="winws.exe завершился сразу",
            )

        tls_variants = [
            ["--tlsv1.2", "--tls-max", "1.2"],
            ["--tlsv1.3", "--tls-max", "1.3"],
        ]

        tasks = [(t, tls) for t in targets for tls in tls_variants]
        passed = 0
        weighted = 0.0
        latencies: List[float] = []
        discord_ok = 0
        discord_total = 0
        youtube_ok = 0
        youtube_total = 0

        with ThreadPoolExecutor(max_workers=12) as pool:
            future_map = {pool.submit(_check_single_curl, t, tls, 3): t for t, tls in tasks}
            for fut in as_completed(future_map):
                if cancel_check and cancel_check():
                    break
                t = future_map[fut]
                ok, ms = fut.result()
                nl = t.name.lower()
                if "discord" in nl:
                    discord_total += 1
                    if ok:
                        discord_ok += 1
                elif "youtube" in nl:
                    youtube_total += 1
                    if ok:
                        youtube_ok += 1

                if ok:
                    passed += 1
                    weighted += t.weight
                    latencies.append(ms)

        avg_ms = sum(latencies) / len(latencies) if latencies else 9999.0
        return ProfileTestResult(
            profile=bat_path,
            passed_checks=passed,
            total_checks=len(tasks),
            weighted_score=weighted,
            avg_ms=avg_ms,
            discord_ok=discord_ok,
            discord_total=discord_total,
            youtube_ok=youtube_ok,
            youtube_total=youtube_total,
        )
    finally:
        if proc and proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=2)
            except Exception:
                proc.kill()
        stop_all_zapret()

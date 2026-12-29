using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using Forms = System.Windows.Forms;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.IO.Path;

namespace ZapretMenu
{
    internal static class ModernFolderPicker
    {
        [ComImport]
        [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogRCW { }

        [ComImport]
        [Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise(IntPtr pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
            void AddPlace(IShellItem psi, int fdap);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr pFilter);
            void GetResults(out IntPtr ppenum);
            void GetSelectedItems(out IntPtr ppsai);
        }

        [ComImport]
        [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            string pszPath, IntPtr pbc, ref Guid riid, out IShellItem ppv);

        public static string PickFolder(IntPtr owner, string title, string initialDir)
        {
            IFileOpenDialog dlg = null;
            try
            {
                dlg = (IFileOpenDialog)new FileOpenDialogRCW();
                uint options;
                dlg.GetOptions(out options);
                dlg.SetOptions(options | 0x20u | 0x40u | 0x800u); // FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST
                if (!string.IsNullOrEmpty(title)) dlg.SetTitle(title);

                if (!string.IsNullOrEmpty(initialDir) && Directory.Exists(initialDir))
                {
                    Guid iid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
                    IShellItem item;
                    if (SHCreateItemFromParsingName(initialDir, IntPtr.Zero, ref iid, out item) == 0 && item != null)
                        dlg.SetFolder(item);
                }

                int hr = dlg.Show(owner);
                if (hr == 0)
                {
                    IShellItem res;
                    dlg.GetResult(out res);
                    if (res != null)
                    {
                        string path;
                        res.GetDisplayName(0x80058000u, out path); // SIGDN_FILESYSPATH
                        return path;
                    }
                }
            }
            catch { }
            finally
            {
                if (dlg != null) Marshal.ReleaseComObject(dlg);
            }
            return null;
        }
    }

    public class TargetItem
    {
        public string Name;
        public string Url;
        public double Weight;
    }

    public class ProfileResult
    {
        public string Name;
        public string FilePath;
        public int Passed;
        public int Total;
        public double WeightedScore;
        public double AvgMs;
        public bool Tested;

        public int Percent
        {
            get { return Total > 0 ? (int)Math.Round((double)Passed / Total * 100.0) : 0; }
        }
    }

    internal static class ZapretCore
    {
        public const string ServiceName = "zapret";
        public const string RegPath = @"SYSTEM\CurrentControlSet\Services\zapret";
        public const string RegValue = "zapret-discord-youtube";
        public const string GithubVersionUrl = "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/main/.service/version.txt";
        public const string GithubLatestUrl = "https://github.com/Flowseal/zapret-discord-youtube/releases/latest";

        public static readonly string AppDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZapretMenu");
        public static readonly string ConfigFile = Path.Combine(AppDataDir, "config.txt");

        public static bool IsAdmin()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal principal = new WindowsPrincipal(id);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        public static string GetWinwsExe(string dir, out bool isV2)
        {
            isV2 = false;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
            string v2 = Path.Combine(dir, "bin", "winws2.exe");
            if (File.Exists(v2)) { isV2 = true; return v2; }
            string v1 = Path.Combine(dir, "bin", "winws.exe");
            if (File.Exists(v1)) return v1;
            return null;
        }

        public static bool IsValidZapretDir(string dir)
        {
            bool isV2;
            return GetWinwsExe(dir, out isV2) != null;
        }

        public static string LoadZapretRoot()
        {
            try
            {
                if (File.Exists(ConfigFile))
                {
                    string saved = File.ReadAllText(ConfigFile, Encoding.UTF8).Trim();
                    if (IsValidZapretDir(saved)) return saved;
                }
            }
            catch { }

            string[] bases = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive", "Desktop"),
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };

            List<string> candidates = new List<string>();
            foreach (string b in bases)
            {
                if (!Directory.Exists(b)) continue;
                try
                {
                    foreach (string d in Directory.GetDirectories(b))
                    {
                        string name = Path.GetFileName(d);
                        if (name.IndexOf("zapret", StringComparison.OrdinalIgnoreCase) >= 0 && IsValidZapretDir(d))
                            candidates.Add(d);
                    }
                }
                catch { }
            }

            if (candidates.Count > 0)
            {
                candidates.Sort(NaturalCompare);
                string best = candidates[candidates.Count - 1];
                SaveZapretRoot(best);
                return best;
            }
            return null;
        }

        public static readonly string ThemeFile = Path.Combine(AppDataDir, "theme.txt");

        public static void SaveZapretRoot(string dir)
        {
            try
            {
                Directory.CreateDirectory(AppDataDir);
                File.WriteAllText(ConfigFile, dir, Encoding.UTF8);
            }
            catch { }
        }

        public static bool LoadDarkTheme()
        {
            try
            {
                if (File.Exists(ThemeFile))
                {
                    string v = File.ReadAllText(ThemeFile, Encoding.UTF8).Trim().ToLowerInvariant();
                    if (v == "light") return false;
                    if (v == "dark") return true;
                }
            }
            catch { }
            return true;
        }

        public static void SaveDarkTheme(bool isDark)
        {
            try
            {
                Directory.CreateDirectory(AppDataDir);
                File.WriteAllText(ThemeFile, isDark ? "dark" : "light", Encoding.UTF8);
            }
            catch { }
        }

        private static int NaturalCompare(string a, string b)
        {
            string sa = Regex.Replace(a ?? "", @"\d+", m => m.Value.PadLeft(8, '0'));
            string sb = Regex.Replace(b ?? "", @"\d+", m => m.Value.PadLeft(8, '0'));
            return string.Compare(sa, sb, StringComparison.OrdinalIgnoreCase);
        }

        public static List<string> ListProfiles(string zapretRoot)
        {
            List<string> list = new List<string>();
            if (!IsValidZapretDir(zapretRoot)) return list;
            foreach (string f in Directory.GetFiles(zapretRoot, "*.bat"))
            {
                string name = Path.GetFileName(f);
                if (!name.StartsWith("service", StringComparison.OrdinalIgnoreCase))
                    list.Add(f);
            }
            list.Sort((a, b) => NaturalCompare(Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b)));
            return list;
        }

        public static string GetLocalVersion(string zapretRoot)
        {
            if (string.IsNullOrEmpty(zapretRoot)) return null;
            string svc = Path.Combine(zapretRoot, "service.bat");
            if (File.Exists(svc))
            {
                try
                {
                    string[] lines = File.ReadLines(svc, Encoding.UTF8).Take(10).ToArray();
                    foreach (string l in lines)
                    {
                        Match m = Regex.Match(l, @"LOCAL_VERSION\s*=\s*([0-9]+(?:\.[0-9]+)+)", RegexOptions.IgnoreCase);
                        if (m.Success) return m.Groups[1].Value;
                    }
                }
                catch { }
            }
            Match dm = Regex.Match(Path.GetFileName(zapretRoot), @"([0-9]+\.[0-9]+(?:\.[0-9]+)*)");
            return dm.Success ? dm.Groups[1].Value : null;
        }

        public static Tuple<string, string> CheckUpdate(string zapretRoot)
        {
            string localVer = GetLocalVersion(zapretRoot);
            if (string.IsNullOrEmpty(localVer)) return null;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

            // 1. Primary: raw version.txt
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(GithubVersionUrl);
                req.Timeout = 8000;
                req.UserAgent = "ZapretMenu";
                req.Headers["Cache-Control"] = "no-cache";
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string remoteVer = sr.ReadToEnd().Trim();
                    if (!string.IsNullOrEmpty(remoteVer))
                    {
                        return CompareVersions(remoteVer, localVer) > 0
                            ? Tuple.Create(localVer, remoteVer)
                            : null;
                    }
                }
            }
            catch { }

            // 2. Fallback: GitHub Releases API
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/latest");
                req.Timeout = 8000;
                req.UserAgent = "ZapretMenu";
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string json = sr.ReadToEnd();
                    Match m = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"v?([0-9]+(?:\\.[0-9]+)+)\"");
                    if (m.Success)
                    {
                        string remoteVer = m.Groups[1].Value;
                        if (CompareVersions(remoteVer, localVer) > 0)
                            return Tuple.Create(localVer, remoteVer);
                    }
                }
            }
            catch { }

            return null;
        }

        private static int CompareVersions(string a, string b)
        {
            string[] pa = Regex.Matches(a, @"\d+").Cast<Match>().Select(m => m.Value).ToArray();
            string[] pb = Regex.Matches(b, @"\d+").Cast<Match>().Select(m => m.Value).ToArray();
            int len = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < len; i++)
            {
                int va = i < pa.Length ? int.Parse(pa[i]) : 0;
                int vb = i < pb.Length ? int.Parse(pb[i]) : 0;
                if (va != vb) return va.CompareTo(vb);
            }
            return 0;
        }

        private static Tuple<string, string> LoadGameFilterPorts(string zapretRoot)
        {
            string gf = Path.Combine(zapretRoot, "utils", "game_filter.enabled");
            if (!File.Exists(gf)) return Tuple.Create("12", "12");
            string mode = "disabled", tcpR = "1024-65535", udpR = "1024-65535";
            try
            {
                foreach (string raw in File.ReadAllLines(gf, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    if (k == "mode") mode = v.ToLowerInvariant();
                    else if (k == "all") mode = "all";
                    else if (k == "tcp") { mode = "tcp"; if (v.Length > 0) tcpR = v; }
                    else if (k == "udp") { mode = "udp"; if (v.Length > 0) udpR = v; }
                }
                if (mode == "all") return Tuple.Create(tcpR, udpR);
                if (mode == "tcp") return Tuple.Create(tcpR, "12");
                if (mode == "udp") return Tuple.Create("12", udpR);
            }
            catch { }
            return Tuple.Create("12", "12");
        }

        private static Tuple<string, string> LoadYoutubeWs(string zapretRoot)
        {
            string wf = Path.Combine(zapretRoot, "utils", "youtube_ws.enabled");
            string mode = "ws-disorder";
            if (File.Exists(wf))
            {
                try
                {
                    foreach (string raw in File.ReadAllLines(wf, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        if (line.StartsWith("mode=", StringComparison.OrdinalIgnoreCase))
                        {
                            string v = line.Substring(5).Trim().ToLowerInvariant();
                            if (v.Length > 0) mode = v;
                        }
                    }
                }
                catch { }
            }

            string actions = "";
            string extra = "";
            if (mode == "disabled") return Tuple.Create("", "");
            if (mode == "ws-fake")
            {
                actions = "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero";
                extra = "--blob=gz:0x00000000";
            }
            else if (mode == "ws-disorder2")
            {
                actions = "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero";
            }
            else
            {
                actions = "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero";
            }

            string options = "--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"..\\lua\\wssize-compensate.lua\" --lua-init=@\"..\\lua\\wssize-retry.lua\"";
            if (!string.IsNullOrEmpty(extra)) options += " " + extra;
            string profile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello " + actions + " --new";
            return Tuple.Create(options, profile);
        }

        public static List<string> ParseBatArgs(string batPath, string zapretRoot, out bool isV2)
        {
            string[] rawLines = File.ReadAllLines(batPath, Encoding.UTF8);
            List<string> joined = new List<string>();
            StringBuilder sb = new StringBuilder();
            foreach (string line in rawLines)
            {
                string trimmed = line.TrimEnd();
                if (trimmed.EndsWith("^"))
                {
                    sb.Append(trimmed.Substring(0, trimmed.Length - 1)).Append(" ");
                }
                else
                {
                    sb.Append(trimmed);
                    joined.Add(sb.ToString());
                    sb.Clear();
                }
            }
            if (sb.Length > 0) joined.Add(sb.ToString());

            isV2 = false;
            string winwsLine = "";
            foreach (string l in joined)
            {
                int idx = l.IndexOf("winws2.exe", StringComparison.OrdinalIgnoreCase);
                string token = "winws2.exe";
                if (idx >= 0)
                {
                    isV2 = true;
                }
                else
                {
                    idx = l.IndexOf("winws.exe", StringComparison.OrdinalIgnoreCase);
                    token = "winws.exe";
                }
                if (idx >= 0)
                {
                    string after = l.Substring(idx + token.Length).TrimStart();
                    if (after.StartsWith("\"")) after = after.Substring(1).TrimStart();
                    winwsLine = after;
                    break;
                }
            }
            if (string.IsNullOrEmpty(winwsLine))
                throw new InvalidOperationException("winws.exe / winws2.exe not found in " + Path.GetFileName(batPath));

            Tuple<string, string> gf = LoadGameFilterPorts(zapretRoot);
            Tuple<string, string> yws = isV2 ? LoadYoutubeWs(zapretRoot) : Tuple.Create("", "");
            string binDir = isV2 ? ".\\" : Path.Combine(zapretRoot, "bin") + Path.DirectorySeparatorChar;
            string listsDir = isV2 ? "..\\lists\\" : Path.Combine(zapretRoot, "lists") + Path.DirectorySeparatorChar;
            string luaDir = isV2 ? "..\\lua\\" : Path.Combine(zapretRoot, "lua") + Path.DirectorySeparatorChar;

            winwsLine = winwsLine
                .Replace("%BIN%", binDir)
                .Replace("%LISTS%", listsDir)
                .Replace("%LUA%", luaDir)
                .Replace("%~dp0", zapretRoot + Path.DirectorySeparatorChar)
                .Replace("%GameFilterTCP%", gf.Item1)
                .Replace("%GameFilterUDP%", gf.Item2)
                .Replace("%GameFilter%", gf.Item1)
                .Replace("%YoutubeWSOptions%", yws.Item1)
                .Replace("%YoutubeWSProfile%", yws.Item2)
                .Replace("^^", "^");

            List<string> args = new List<string>();
            if (isV2) args.Add("--chdir");
            StringBuilder cur = new StringBuilder();
            bool inQuotes = false;
            foreach (char ch in winwsLine)
            {
                if (ch == '"') inQuotes = !inQuotes;
                else if (char.IsWhiteSpace(ch) && !inQuotes)
                {
                    if (cur.Length > 0) { args.Add(cur.ToString()); cur.Clear(); }
                }
                else cur.Append(ch);
            }
            if (cur.Length > 0) args.Add(cur.ToString());
            return args;
        }

        private static string RunSilent(string file, string arguments, int timeoutMs, out int exitCode)
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.GetEncoding(866),
                StandardErrorEncoding = Encoding.GetEncoding(866)
            };
            using (Process p = Process.Start(psi))
            {
                string outText = p.StandardOutput.ReadToEnd();
                string errText = p.StandardError.ReadToEnd();
                p.WaitForExit(timeoutMs);
                exitCode = p.ExitCode;
                return (outText + "\n" + errText).Trim();
            }
        }

        public static bool IsWinwsRunning()
        {
            return Process.GetProcessesByName("winws").Length > 0
                || Process.GetProcessesByName("winws2").Length > 0;
        }

        public static string GetActiveProfileName()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(RegPath))
                {
                    if (key != null)
                    {
                        object v = key.GetValue(RegValue);
                        if (v != null) return v.ToString();
                    }
                }
            }
            catch { }
            return null;
        }

        public static bool ServiceExists()
        {
            int code;
            RunSilent("sc.exe", "query " + ServiceName, 5000, out code);
            return code == 0;
        }

        public static bool IsAutostartEnabled()
        {
            int code;
            RunSilent("schtasks.exe", "/query /tn \"ZapretMenu\"", 5000, out code);
            return code == 0;
        }

        public static bool SetAutostart(bool enable, string exePath)
        {
            int code;
            if (enable)
            {
                string args = string.Format(
                    "/create /tn \"ZapretMenu\" /tr \"\\\"{0}\\\" --tray\" /sc onlogon /rl highest /f",
                    exePath
                );
                RunSilent("schtasks.exe", args, 8000, out code);
                return code == 0;
            }
            else
            {
                RunSilent("schtasks.exe", "/delete /tn \"ZapretMenu\" /f", 8000, out code);
                return code == 0;
            }
        }

        public static void StopAllZapret()
        {
            int code;
            if (ServiceExists())
                RunSilent("net.exe", "stop " + ServiceName, 12000, out code);
            foreach (string procName in new[] { "winws", "winws2" })
            {
                foreach (Process p in Process.GetProcessesByName(procName))
                {
                    try { p.Kill(); p.WaitForExit(2000); } catch { }
                }
            }
            Thread.Sleep(350);
        }

        public static Tuple<bool, string> StartServiceWithProfile(string batPath, string zapretRoot)
        {
            if (!IsAdmin()) return Tuple.Create(false, "Требуются права администратора");
            bool dirIsV2;
            string winwsExe = GetWinwsExe(zapretRoot, out dirIsV2);
            if (winwsExe == null) return Tuple.Create(false, "Не найден bin\\winws.exe или bin\\winws2.exe");

            bool batIsV2;
            List<string> args = ParseBatArgs(batPath, zapretRoot, out batIsV2);
            if (batIsV2)
            {
                string v2Exe = Path.Combine(zapretRoot, "bin", "winws2.exe");
                if (File.Exists(v2Exe)) winwsExe = v2Exe;
            }
            else
            {
                string v1Exe = Path.Combine(zapretRoot, "bin", "winws.exe");
                if (File.Exists(v1Exe)) winwsExe = v1Exe;
            }
            StringBuilder binPath = new StringBuilder();
            binPath.Append("\\\"").Append(winwsExe).Append("\\\"");
            foreach (string a in args)
            {
                if (a.IndexOfAny(new[] { ' ', '\t', ';' }) >= 0 || (a.Contains("=") && (a.Contains("\\") || a.Contains("/"))))
                    binPath.Append(" \\\"").Append(a).Append("\\\"");
                else
                    binPath.Append(" ").Append(a);
            }

            StopAllZapret();
            int code;
            if (ServiceExists())
            {
                RunSilent("sc.exe", "delete " + ServiceName, 8000, out code);
                Thread.Sleep(300);
            }

            RunSilent("netsh.exe", "interface tcp set global timestamps=enabled", 8000, out code);
            string createOut = RunSilent("sc.exe",
                string.Format("create {0} binPath= \"{1}\" DisplayName= \"zapret\" start= auto", ServiceName, binPath.ToString()),
                12000, out code);
            if (code != 0)
                return Tuple.Create(false, "Ошибка sc create: " + createOut);

            RunSilent("sc.exe", string.Format("description {0} \"Zapret DPI bypass software\"", ServiceName), 5000, out code);
            string startOut = RunSilent("sc.exe", "start " + ServiceName, 12000, out code);
            if (code != 0)
                return Tuple.Create(false, "Ошибка sc start: " + startOut);

            string stem = Path.GetFileNameWithoutExtension(batPath);
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(RegPath, true))
                {
                    if (key != null) key.SetValue(RegValue, stem, RegistryValueKind.String);
                }
            }
            catch { }

            Thread.Sleep(450);
            if (IsWinwsRunning())
                return Tuple.Create(true, "Запущен: " + stem);
            return Tuple.Create(false, "Служба запущена, но winws.exe не стартовал");
        }

        public static List<TargetItem> LoadTargets(string zapretRoot)
        {
            List<TargetItem> targets = new List<TargetItem>();
            string tf = string.IsNullOrEmpty(zapretRoot) ? null : Path.Combine(zapretRoot, "utils", "targets.txt");
            if (!string.IsNullOrEmpty(tf) && File.Exists(tf))
            {
                foreach (string raw in File.ReadAllLines(tf, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || !line.Contains("=")) continue;
                    int eq = line.IndexOf('=');
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim().Trim('"', '\'');
                    if (v.StartsWith("PING:", StringComparison.OrdinalIgnoreCase)) continue;
                    string kl = k.ToLowerInvariant();
                    double w = (kl.Contains("discord") || kl.Contains("youtube")) ? 2.0 : 1.0;
                    targets.Add(new TargetItem { Name = k, Url = v, Weight = w });
                }
            }
            if (targets.Count == 0)
            {
                targets.Add(new TargetItem { Name = "Discord", Url = "https://discord.com", Weight = 2.0 });
                targets.Add(new TargetItem { Name = "DiscordGW", Url = "https://gateway.discord.gg", Weight = 2.0 });
                targets.Add(new TargetItem { Name = "YouTube", Url = "https://www.youtube.com", Weight = 2.0 });
                targets.Add(new TargetItem { Name = "YouTubeImg", Url = "https://i.ytimg.com", Weight = 2.0 });
                targets.Add(new TargetItem { Name = "Google", Url = "https://www.google.com", Weight = 1.0 });
                targets.Add(new TargetItem { Name = "Cloudflare", Url = "https://www.cloudflare.com", Weight = 1.0 });
            }
            return targets;
        }

        private static Tuple<bool, double> CheckCurl(string url, string tlsArgs)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = "curl.exe",
                    Arguments = string.Format("-I -s -m 3 --connect-timeout 2 -w \"%{{http_code}} %{{time_total}}\" -o NUL {0} \"{1}\"", tlsArgs, url),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true
                };
                using (Process p = Process.Start(psi))
                {
                    string outText = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit(4500);
                    string[] parts = outText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    int code;
                    double sec;
                    if (parts.Length == 2 && int.TryParse(parts[0], out code) &&
                        double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sec))
                    {
                        if (code >= 100 && code < 500)
                            return Tuple.Create(true, sec * 1000.0);
                    }
                }
            }
            catch { }
            return Tuple.Create(false, 3000.0);
        }

        public static ProfileResult BenchmarkProfile(string batPath, string zapretRoot, List<TargetItem> targets, CancellationToken ct)
        {
            StopAllZapret();
            Process proc = null;
            try
            {
                bool batIsV2;
                List<string> args = ParseBatArgs(batPath, zapretRoot, out batIsV2);
                StringBuilder argStr = new StringBuilder();
                foreach (string a in args)
                {
                    if (a.Contains(" ")) argStr.Append("\"").Append(a).Append("\" ");
                    else argStr.Append(a).Append(" ");
                }
                string exeName = batIsV2 ? "winws2.exe" : "winws.exe";
                proc = Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(zapretRoot, "bin", exeName),
                    Arguments = argStr.ToString().Trim(),
                    WorkingDirectory = Path.Combine(zapretRoot, "bin"),
                    UseShellExecute = false,
                    CreateNoWindow = true
                });

                Thread.Sleep(550);
                if (proc == null || proc.HasExited)
                {
                    return new ProfileResult
                    {
                        Name = Path.GetFileNameWithoutExtension(batPath),
                        FilePath = batPath,
                        Passed = 0,
                        Total = targets.Count * 2,
                        WeightedScore = 0,
                        AvgMs = 9999,
                        Tested = true
                    };
                }

                string[] tlsVariants = new[] { "--tlsv1.2 --tls-max 1.2", "--tlsv1.3 --tls-max 1.3" };
                List<Task<Tuple<TargetItem, bool, double>>> tasks = new List<Task<Tuple<TargetItem, bool, double>>>();
                foreach (TargetItem t in targets)
                {
                    foreach (string tls in tlsVariants)
                    {
                        TargetItem capT = t;
                        string capTls = tls;
                        tasks.Add(Task.Run(() =>
                        {
                            if (ct.IsCancellationRequested) return Tuple.Create(capT, false, 3000.0);
                            Tuple<bool, double> r = CheckCurl(capT.Url, capTls);
                            return Tuple.Create(capT, r.Item1, r.Item2);
                        }, ct));
                    }
                }

                Task.WaitAll(tasks.ToArray());
                int passed = 0;
                double weighted = 0;
                List<double> latencies = new List<double>();
                foreach (Task<Tuple<TargetItem, bool, double>> tsk in tasks)
                {
                    if (tsk.Result.Item2)
                    {
                        passed++;
                        weighted += tsk.Result.Item1.Weight;
                        latencies.Add(tsk.Result.Item3);
                    }
                }

                return new ProfileResult
                {
                    Name = Path.GetFileNameWithoutExtension(batPath),
                    FilePath = batPath,
                    Passed = passed,
                    Total = tasks.Count,
                    WeightedScore = weighted,
                    AvgMs = latencies.Count > 0 ? latencies.Average() : 9999,
                    Tested = true
                };
            }
            finally
            {
                if (proc != null && !proc.HasExited)
                {
                    try { proc.Kill(); proc.WaitForExit(1500); } catch { }
                }
                StopAllZapret();
            }
        }
    }

    public class FlyoutWindow : Window
    {
        private string _zapretRoot;
        private List<string> _profiles = new List<string>();
        private List<ProfileResult> _items = new List<ProfileResult>();
        private sealed class ThemePalette
        {
            public string Bg;
            public string WinBorder;
            public string Hero;
            public string HeroBorder;
            public string Card;
            public string CardBorder;
            public string CardHover;
            public string Lit;
            public string LitBorder;
            public string LitHover;
            public string LitText;
            public string LitBadgeBg;
            public string LitBadgeFg;
            public string Tonal;
            public string TonalHover;
            public string TonalFg;
            public string Primary;
            public string PrimaryHover;
            public string PrimaryFg;
            public string DangerBg;
            public string DangerHover;
            public string DangerFg;
            public string IconBtnBg;
            public string IconBtnHover;
            public string IconBtnFg;
            public string TextMain;
            public string TextMuted;
            public string TextSub;
            public string Track;
            public string ScrollThumb;
            public string Amber;
            public string Error;
            public string InfoBg;
            public string InfoBorder;
            public string InfoText;
            public string InfoBtnBg;
            public string InfoBtnHover;
            public string InfoBtnFg;
            public string LogoBg;
            public string LogoFg;

            public static ThemePalette CreateDark()
            {
                return new ThemePalette
                {
                    Bg = "#141218",
                    WinBorder = "#2D2A33",
                    Hero = "#211F26",
                    HeroBorder = "#2D2A33",
                    Card = "#1D1B20",
                    CardBorder = "#26232C",
                    CardHover = "#282430",
                    Lit = "#172720",
                    LitBorder = "#264537",
                    LitHover = "#1E332A",
                    LitText = "#8CE0B3",
                    LitBadgeBg = "#264537",
                    LitBadgeFg = "#A7F3D0",
                    Tonal = "#332D41",
                    TonalHover = "#403852",
                    TonalFg = "#EADDFF",
                    Primary = "#FFB4AB",
                    PrimaryHover = "#F2A198",
                    PrimaryFg = "#690005",
                    DangerBg = "#3E1A1D",
                    DangerHover = "#522327",
                    DangerFg = "#FFB4AB",
                    IconBtnBg = "#211F26",
                    IconBtnHover = "#2D2A35",
                    IconBtnFg = "#CAC4D0",
                    TextMain = "#F4EFF4",
                    TextMuted = "#B8B2BE",
                    TextSub = "#938F99",
                    Track = "#2B2832",
                    ScrollThumb = "#3A3642",
                    Amber = "#F5B400",
                    Error = "#F28B82",
                    InfoBg = "#1E2438",
                    InfoBorder = "#354268",
                    InfoText = "#C5D5FF",
                    InfoBtnBg = "#334785",
                    InfoBtnHover = "#3F58A3",
                    InfoBtnFg = "#EEF2FF",
                    LogoBg = "#FFB4AB",
                    LogoFg = "#690005"
                };
            }

            public static ThemePalette CreateLight()
            {
                return new ThemePalette
                {
                    Bg = "#FBF8F7",
                    WinBorder = "#E6DEDC",
                    Hero = "#F2ECEB",
                    HeroBorder = "#E6DEDC",
                    Card = "#FFFFFF",
                    CardBorder = "#ECE4E2",
                    CardHover = "#F6F0EE",
                    Lit = "#EBF7F0",
                    LitBorder = "#C2E7D1",
                    LitHover = "#DFF2E7",
                    LitText = "#146C43",
                    LitBadgeBg = "#D1F0DF",
                    LitBadgeFg = "#0F5132",
                    Tonal = "#E7DFF2",
                    TonalHover = "#DBD0EB",
                    TonalFg = "#422C6B",
                    Primary = "#D9385A",
                    PrimaryHover = "#C02E4C",
                    PrimaryFg = "#FFFFFF",
                    DangerBg = "#FDE8E8",
                    DangerHover = "#FBD5D5",
                    DangerFg = "#9B1C1C",
                    IconBtnBg = "#F2ECEB",
                    IconBtnHover = "#E7DFDD",
                    IconBtnFg = "#4A4044",
                    TextMain = "#1F1A1C",
                    TextMuted = "#6B5C60",
                    TextSub = "#77686C",
                    Track = "#E5DDD9",
                    ScrollThumb = "#D0C6C3",
                    Amber = "#D97706",
                    Error = "#B3261E",
                    InfoBg = "#EEF2FF",
                    InfoBorder = "#C7D2FE",
                    InfoText = "#312E81",
                    InfoBtnBg = "#4338CA",
                    InfoBtnHover = "#3730A3",
                    InfoBtnFg = "#FFFFFF",
                    LogoBg = "#D9385A",
                    LogoFg = "#FFFFFF"
                };
            }
        }

        private bool _isDark;
        private ThemePalette _theme;

        private CancellationTokenSource _cts;
        private bool _isTesting = false;
        private bool _isBusy = false;
        private bool _modalOpen = false;
        private string _updateUrl = "";

        private Forms.NotifyIcon _tray;
        private DispatcherTimer _timer;

        // UI Elements
        private Border _rootBorder;
        private Border _logoBox;
        private Polygon _logoBolt;
        private TextBlock _titleText;
        private Button _themeBtn;
        private Button _refBtn;
        private Button _closeBtn;
        private Border _heroBorder;
        private Border _statusDot;
        private TextBlock _statusLabel;
        private TextBlock _activeProfileLabel;
        private Button _toggleBtn;
        private Button _folderBtn;
        private Border _updateBanner;
        private TextBlock _updateText;
        private Button _updateDlBtn;
        private Button _updateCloseBtn;
        private Button _autoTestBtn;
        private Border _progressBg;
        private Border _progressFill;
        private Grid _progressTrack;
        private TextBlock _captionLabel;
        private ScrollViewer _scrollViewer;
        private StackPanel _listPanel;
        private Button _autostartBtn;
        private Button _exitBtn;
        private Canvas _snowCanvas;
        private DispatcherTimer _snowTimer;
        private readonly List<Tuple<Ellipse, double, double, double, double>> _snowFlakes = new List<Tuple<Ellipse, double, double, double, double>>();
        private readonly List<double> _snowX = new List<double>();
        private readonly List<double> _snowY = new List<double>();
        private double _snowTick = 0;

        private static SolidColorBrush BrushFromHex(string hex)
        {
            SolidColorBrush b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public FlyoutWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = 398;
            Height = 568;

            _isDark = ZapretCore.LoadDarkTheme();
            _theme = _isDark ? ThemePalette.CreateDark() : ThemePalette.CreateLight();

            _zapretRoot = ZapretCore.LoadZapretRoot();
            BuildLayout();
            ApplyTheme();
            SetupTray();

            Deactivated += (s, e) =>
            {
                if (!_modalOpen && !_isTesting) Hide();
            };
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) Hide();
            };

            RefreshProfiles();
            RefreshStatus();
            RefreshAutostartUi();
            CheckUpdatesAsync();

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _timer.Tick += (s, e) => RefreshStatus();
            _timer.Start();
        }

        private Icon CreateTrayIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush bg = new SolidBrush(System.Drawing.Color.FromArgb(20, 18, 24)))
                using (System.Drawing.Pen pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(255, 180, 171), 2f))
                {
                    g.FillEllipse(bg, 2, 2, 28, 28);
                    g.DrawEllipse(pen, 2, 2, 28, 28);
                }
                PointF[] bolt = new[]
                {
                    new PointF(17f, 6f), new PointF(10f, 17f), new PointF(15f, 17f),
                    new PointF(14f, 26f), new PointF(22f, 14f), new PointF(17f, 14f)
                };
                using (SolidBrush b = new SolidBrush(System.Drawing.Color.FromArgb(255, 180, 171)))
                    g.FillPolygon(b, bolt);
                return System.Drawing.Icon.FromHandle(bmp.GetHicon());
            }
        }

        private void SetupTray()
        {
            _tray = new Forms.NotifyIcon();
            _tray.Icon = CreateTrayIcon();
            _tray.Text = "Zapret Menu";
            _tray.Visible = true;

            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Открыть", null, (s, e) => Dispatcher.Invoke(new Action(ShowFlyout)));
            menu.Items.Add("Вкл / Выкл", null, (s, e) => Dispatcher.Invoke(new Action(OnToggleClick)));
            menu.Items.Add("Автоподбор", null, (s, e) => Dispatcher.Invoke(new Action(() => { ShowFlyout(); if (!_isTesting) OnAutoTestClick(); })));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Выход", null, (s, e) => Dispatcher.Invoke(new Action(ExitApp)));
            _tray.ContextMenuStrip = menu;

            _tray.MouseUp += (s, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left)
                    Dispatcher.Invoke(new Action(ToggleFlyout));
            };
        }

        private void PositionNearTray()
        {
            Rect wa = SystemParameters.WorkArea;
            Left = wa.Right - Width - 4;
            Top = wa.Bottom - Height - 4;
        }

        private void ShowFlyout()
        {
            PositionNearTray();
            Show();
            Activate();
        }

        private void ToggleFlyout()
        {
            if (IsVisible) Hide();
            else ShowFlyout();
        }

        private void ExitApp()
        {
            if (_cts != null) _cts.Cancel();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            Application.Current.Shutdown();
        }

        private void StyleButton(Button btn, string bgHex, string hoverHex, string fgHex, double radius)
        {
            btn.Background = BrushFromHex(bgHex);
            btn.Foreground = BrushFromHex(fgHex);

            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.Name = "bd";
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);
            tpl.VisualTree = border;

            Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, BrushFromHex(hoverHex), "bd"));
            tpl.Triggers.Add(hover);

            btn.Template = tpl;
        }

        private Button MakePillButton(string text, string bgHex, string hoverHex, string fgHex, double fontSize, FontWeight weight, Thickness pad, double radius)
        {
            Button btn = new Button
            {
                Content = text,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = fontSize,
                FontWeight = weight,
                Padding = pad,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            StyleButton(btn, bgHex, hoverHex, fgHex, radius);
            return btn;
        }

        private Button MakeCircleIconButton(string glyph, double fontSize, string tooltip)
        {
            Button btn = new Button
            {
                Content = glyph,
                Width = 30,
                Height = 30,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = fontSize,
                FontWeight = FontWeights.Normal,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                VerticalAlignment = VerticalAlignment.Center
            };
            StyleButton(btn, _theme.IconBtnBg, _theme.IconBtnHover, _theme.IconBtnFg, 15);
            return btn;
        }

        private void ApplySlimScrollBarStyle(ScrollViewer sv)
        {
            string xaml = string.Format(
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                "<Setter Property='Width' Value='6'/>" +
                "<Setter Property='MinWidth' Value='6'/>" +
                "<Setter Property='Background' Value='Transparent'/>" +
                "<Setter Property='Template'><Setter.Value>" +
                "<ControlTemplate TargetType='ScrollBar'>" +
                "<Grid><Track x:Name='PART_Track' IsDirectionReversed='True'>" +
                "<Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/></Track.DecreaseRepeatButton>" +
                "<Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>" +
                "<Border Background='{0}' CornerRadius='3' Margin='1,2,0,2'/>" +
                "</ControlTemplate></Thumb.Template></Thumb></Track.Thumb>" +
                "<Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/></Track.IncreaseRepeatButton>" +
                "</Track></Grid></ControlTemplate></Setter.Value></Setter></Style>",
                _theme.ScrollThumb);
            try
            {
                Style sbStyle = (Style)System.Windows.Markup.XamlReader.Parse(xaml);
                sv.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = sbStyle;
            }
            catch { }
        }

        private void BuildLayout()
        {
            Grid shadowWrap = new Grid { Margin = new Thickness(10) };

            _rootBorder = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(24),
                Padding = new Thickness(16),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    Opacity = 0.35,
                    BlurRadius = 18,
                    ShadowDepth = 4,
                    Direction = 270
                }
            };

            DockPanel main = new DockPanel { LastChildFill = true };

            // 1. Header
            Grid header = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            DockPanel.SetDock(header, Dock.Top);

            StackPanel titleLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _logoBox = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Canvas boltCanvas = new Canvas { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _logoBolt = new Polygon
            {
                Points = new PointCollection(new[] {
                    new System.Windows.Point(9.2, 1.5), new System.Windows.Point(3.5, 9), new System.Windows.Point(7.6, 9),
                    new System.Windows.Point(6.8, 14.5), new System.Windows.Point(12.5, 7), new System.Windows.Point(8.4, 7)
                })
            };
            boltCanvas.Children.Add(_logoBolt);
            _logoBox.Child = boltCanvas;
            titleLeft.Children.Add(_logoBox);

            _titleText = new TextBlock
            {
                Text = "Zapret",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleLeft.Children.Add(_titleText);

            _folderBtn = MakePillButton("Папка", _theme.Tonal, _theme.TonalHover, _theme.TonalFg, 10.5, FontWeights.SemiBold, new Thickness(10, 4, 10, 4), 11);
            _folderBtn.Margin = new Thickness(9, 1, 0, 0);
            _folderBtn.VerticalAlignment = VerticalAlignment.Center;
            _folderBtn.ToolTip = "Выбрать папку Zapret";
            _folderBtn.Click += (s, e) => OnPickFolder();
            titleLeft.Children.Add(_folderBtn);
            header.Children.Add(titleLeft);

            StackPanel titleRight = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            _themeBtn = MakeCircleIconButton(_isDark ? "☀" : "☾", 13, "Переключить тему");
            _themeBtn.Margin = new Thickness(0, 0, 5, 0);
            _themeBtn.Click += (s, e) => OnToggleTheme();

            _refBtn = MakeCircleIconButton("↻", 13.5, "Обновить список конфигов");
            _refBtn.Margin = new Thickness(0, 0, 5, 0);
            _refBtn.Click += (s, e) => { RefreshProfiles(); CheckUpdatesAsync(); _captionLabel.Text = string.Format("Конфигов: {0}", _profiles.Count); };

            _closeBtn = MakeCircleIconButton("×", 16, "Свернуть в трей");
            _closeBtn.Padding = new Thickness(0, 0, 0, 2);
            _closeBtn.Click += (s, e) => Hide();

            titleRight.Children.Add(_themeBtn);
            titleRight.Children.Add(_refBtn);
            titleRight.Children.Add(_closeBtn);
            header.Children.Add(titleRight);
            main.Children.Add(header);

            // 2. Hero Status Card
            _heroBorder = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(20),
                Padding = new Thickness(15, 14, 15, 13),
                Margin = new Thickness(0, 0, 0, 12)
            };
            DockPanel.SetDock(_heroBorder, Dock.Top);

            StackPanel heroStack = new StackPanel();

            Grid heroTop = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            heroTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            heroTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel heroLeft = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _activeProfileLabel = new TextBlock
            {
                Text = "—",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            StackPanel statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            _statusDot = new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _statusLabel = new TextBlock
            {
                Text = "ПРОВЕРКА...",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold
            };
            statusRow.Children.Add(_statusDot);
            statusRow.Children.Add(_statusLabel);
            heroLeft.Children.Add(_activeProfileLabel);
            heroLeft.Children.Add(statusRow);
            Grid.SetColumn(heroLeft, 0);
            heroTop.Children.Add(heroLeft);

            _toggleBtn = MakePillButton("Включить", _theme.Tonal, _theme.TonalHover, _theme.TonalFg, 11.5, FontWeights.SemiBold, new Thickness(15, 8, 15, 8), 16);
            _toggleBtn.VerticalAlignment = VerticalAlignment.Center;
            _toggleBtn.Click += (s, e) => OnToggleClick();
            Grid.SetColumn(_toggleBtn, 1);
            heroTop.Children.Add(_toggleBtn);
            heroStack.Children.Add(heroTop);

            _autoTestBtn = MakePillButton("Подобрать лучший профиль", _theme.Primary, _theme.PrimaryHover, _theme.PrimaryFg, 12.5, FontWeights.Bold, new Thickness(0, 10, 0, 10), 18);
            _autoTestBtn.Click += (s, e) => OnAutoTestClick();
            heroStack.Children.Add(_autoTestBtn);

            _progressTrack = new Grid { Height = 4, Margin = new Thickness(2, 10, 2, 0), ClipToBounds = true };
            _progressBg = new Border { CornerRadius = new CornerRadius(2) };
            _progressTrack.Children.Add(_progressBg);
            _progressFill = new Border { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            _progressTrack.Children.Add(_progressFill);
            heroStack.Children.Add(_progressTrack);

            _heroBorder.Child = heroStack;
            main.Children.Add(_heroBorder);

            // 3. Unobtrusive Update Banner
            _updateBanner = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 8, 8, 8),
                Margin = new Thickness(0, 0, 0, 10),
                Visibility = Visibility.Collapsed
            };
            DockPanel.SetDock(_updateBanner, Dock.Top);
            Grid updGrid = new Grid();
            updGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            updGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _updateText = new TextBlock
            {
                Text = "",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(_updateText, 0);
            updGrid.Children.Add(_updateText);

            StackPanel updBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            _updateDlBtn = MakePillButton("Скачать", _theme.InfoBtnBg, _theme.InfoBtnHover, _theme.InfoBtnFg, 10.5, FontWeights.SemiBold, new Thickness(10, 4, 10, 4), 10);
            _updateDlBtn.Click += (s, e) => { if (!string.IsNullOrEmpty(_updateUrl)) Process.Start(new ProcessStartInfo(_updateUrl) { UseShellExecute = true }); };
            _updateCloseBtn = MakePillButton("×", _theme.InfoBg, _theme.InfoBorder, _theme.InfoText, 12, FontWeights.Normal, new Thickness(7, 1, 7, 2), 10);
            _updateCloseBtn.Margin = new Thickness(4, 0, 0, 0);
            _updateCloseBtn.Click += (s, e) => _updateBanner.Visibility = Visibility.Collapsed;
            updBtns.Children.Add(_updateDlBtn);
            updBtns.Children.Add(_updateCloseBtn);
            Grid.SetColumn(updBtns, 1);
            updGrid.Children.Add(updBtns);
            _updateBanner.Child = updGrid;
            main.Children.Add(_updateBanner);

            // 4. Caption Label
            _captionLabel = new TextBlock
            {
                Text = "Кликни по профилю ниже или запусти автоподбор",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11,
                Margin = new Thickness(4, 0, 4, 8),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            DockPanel.SetDock(_captionLabel, Dock.Top);
            main.Children.Add(_captionLabel);

            // 5. Footer
            Grid footer = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            _autostartBtn = MakePillButton("Автозапуск: —", _theme.Card, _theme.CardHover, _theme.TextSub, 10.5, FontWeights.SemiBold, new Thickness(10, 5, 10, 5), 11);
            _autostartBtn.HorizontalAlignment = HorizontalAlignment.Left;
            _autostartBtn.Click += (s, e) => OnToggleAutostart();
            footer.Children.Add(_autostartBtn);

            _exitBtn = MakePillButton("Выход", _theme.Card, _theme.CardHover, _theme.TextMuted, 10.5, FontWeights.SemiBold, new Thickness(12, 5, 12, 5), 11);
            _exitBtn.HorizontalAlignment = HorizontalAlignment.Right;
            _exitBtn.Click += (s, e) => ExitApp();
            footer.Children.Add(_exitBtn);
            main.Children.Add(footer);

            // 6. Scrollable Profile / Results List
            _scrollViewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 2, 0)
            };
            _listPanel = new StackPanel();
            _scrollViewer.Content = _listPanel;
            main.Children.Add(_scrollViewer);

            Grid rootLayers = new Grid { ClipToBounds = true };
            rootLayers.Children.Add(main);

            int curMonth = DateTime.Now.Month;
            if (curMonth == 12 || curMonth == 1)
            {
                _snowCanvas = new Canvas { IsHitTestVisible = false, ClipToBounds = true, Margin = new Thickness(-16) };
                rootLayers.Children.Add(_snowCanvas);
                Random rng = new Random();
                for (int i = 0; i < 24; i++)
                {
                    double sz = 2.0 + rng.NextDouble() * 3.0;
                    Ellipse fl = new Ellipse
                    {
                        Width = sz,
                        Height = sz,
                        Opacity = 0.25 + rng.NextDouble() * 0.45,
                        Fill = Brushes.White,
                        IsHitTestVisible = false
                    };
                    double sx = rng.NextDouble() * 376.0;
                    double sy = rng.NextDouble() * 546.0;
                    double vy = 0.45 + rng.NextDouble() * 0.75;
                    double amp = 0.25 + rng.NextDouble() * 0.45;
                    double ph = rng.NextDouble() * Math.PI * 2.0;
                    Canvas.SetLeft(fl, sx);
                    Canvas.SetTop(fl, sy);
                    _snowCanvas.Children.Add(fl);
                    _snowFlakes.Add(Tuple.Create(fl, vy, amp, ph, sz));
                    _snowX.Add(sx);
                    _snowY.Add(sy);
                }
                _snowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
                _snowTimer.Tick += (s, e) =>
                {
                    if (!IsVisible) return;
                    _snowTick += 0.045;
                    double cw = _snowCanvas.ActualWidth > 10 ? _snowCanvas.ActualWidth : 376.0;
                    double ch = _snowCanvas.ActualHeight > 10 ? _snowCanvas.ActualHeight : 546.0;
                    for (int i = 0; i < _snowFlakes.Count; i++)
                    {
                        Tuple<Ellipse, double, double, double, double> f = _snowFlakes[i];
                        double nx = _snowX[i] + Math.Sin(_snowTick * 1.4 + f.Item4) * f.Item3;
                        double ny = _snowY[i] + f.Item2;
                        if (ny > ch + 4) { ny = -4; nx = (i * 53.0 + _snowTick * 37.0) % cw; }
                        if (nx > cw + 4) nx = -4;
                        if (nx < -4) nx = cw + 4;
                        _snowX[i] = nx;
                        _snowY[i] = ny;
                        Canvas.SetLeft(f.Item1, nx);
                        Canvas.SetTop(f.Item1, ny);
                    }
                };
                _snowTimer.Start();
            }

            _rootBorder.Child = rootLayers;
            shadowWrap.Children.Add(_rootBorder);
            Content = shadowWrap;
        }

        private void OnToggleTheme()
        {
            _isDark = !_isDark;
            _theme = _isDark ? ThemePalette.CreateDark() : ThemePalette.CreateLight();
            ZapretCore.SaveDarkTheme(_isDark);
            ApplyTheme();
            RefreshStatus();
            RefreshAutostartUi();
            RenderList();
        }

        private void ApplyTheme()
        {
            _rootBorder.Background = BrushFromHex(_theme.Bg);
            _rootBorder.BorderBrush = BrushFromHex(_theme.WinBorder);

            System.Windows.Media.Effects.DropShadowEffect fx = _rootBorder.Effect as System.Windows.Media.Effects.DropShadowEffect;
            if (fx != null) fx.Opacity = _isDark ? 0.42 : 0.16;

            _logoBox.Background = BrushFromHex(_theme.LogoBg);
            _logoBolt.Fill = BrushFromHex(_theme.LogoFg);
            _titleText.Foreground = BrushFromHex(_theme.TextMain);

            _themeBtn.Content = _isDark ? "☀" : "☾";
            StyleButton(_themeBtn, _theme.IconBtnBg, _theme.IconBtnHover, _theme.IconBtnFg, 15);
            StyleButton(_refBtn, _theme.IconBtnBg, _theme.IconBtnHover, _theme.IconBtnFg, 15);
            StyleButton(_closeBtn, _theme.IconBtnBg, _theme.IconBtnHover, _theme.IconBtnFg, 15);
            StyleButton(_folderBtn, _theme.Tonal, _theme.TonalHover, _theme.TonalFg, 11);

            _heroBorder.Background = BrushFromHex(_theme.Hero);
            _heroBorder.BorderBrush = BrushFromHex(_theme.HeroBorder);
            _activeProfileLabel.Foreground = BrushFromHex(_theme.TextMain);

            if (_isTesting)
                StyleButton(_autoTestBtn, _theme.DangerBg, _theme.DangerHover, _theme.DangerFg, 18);
            else
                StyleButton(_autoTestBtn, _theme.Primary, _theme.PrimaryHover, _theme.PrimaryFg, 18);

            _progressBg.Background = BrushFromHex(_theme.Track);
            _progressFill.Background = BrushFromHex(_theme.Primary);

            _updateBanner.Background = BrushFromHex(_theme.InfoBg);
            _updateBanner.BorderBrush = BrushFromHex(_theme.InfoBorder);
            _updateText.Foreground = BrushFromHex(_theme.InfoText);
            StyleButton(_updateDlBtn, _theme.InfoBtnBg, _theme.InfoBtnHover, _theme.InfoBtnFg, 10);
            StyleButton(_updateCloseBtn, _theme.InfoBg, _theme.InfoBorder, _theme.InfoText, 10);

            _captionLabel.Foreground = BrushFromHex(_theme.TextSub);
            StyleButton(_exitBtn, _theme.IconBtnBg, _theme.IconBtnHover, _theme.TextMuted, 11);

            if (_snowCanvas != null)
            {
                SolidColorBrush snowBrush = BrushFromHex(_isDark ? "#FFFFFF" : "#AAB9D2");
                foreach (Tuple<Ellipse, double, double, double, double> f in _snowFlakes)
                    f.Item1.Fill = snowBrush;
            }

            ApplySlimScrollBarStyle(_scrollViewer);
        }

        private void RenderList()
        {
            _listPanel.Children.Clear();
            string active = ZapretCore.GetActiveProfileName();
            bool running = ZapretCore.IsWinwsRunning();

            List<ProfileResult> ordered;
            if (_items.Any(x => x.Tested))
            {
                ordered = _items
                    .OrderByDescending(x => x.Tested)
                    .ThenByDescending(x => x.WeightedScore)
                    .ThenByDescending(x => x.Passed)
                    .ThenBy(x => x.AvgMs)
                    .ToList();
            }
            else
            {
                ordered = _items.ToList();
            }

            for (int i = 0; i < ordered.Count; i++)
            {
                ProfileResult item = ordered[i];
                bool isBest = item.Tested && i == 0;
                bool isActive = running && string.Equals(item.Name, active, StringComparison.OrdinalIgnoreCase);
                bool isLit = isBest || isActive;

                string baseBg = isLit ? _theme.Lit : _theme.Card;
                string hoverBg = isLit ? _theme.LitHover : _theme.CardHover;
                string borderCol = isLit ? _theme.LitBorder : _theme.CardBorder;

                Border row = new Border
                {
                    Background = BrushFromHex(baseBg),
                    BorderBrush = BrushFromHex(borderCol),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(15),
                    Padding = new Thickness(13, 10, 13, 10),
                    Margin = new Thickness(0, 0, 0, 6),
                    Cursor = Cursors.Hand
                };

                row.MouseEnter += (s, e) => row.Background = BrushFromHex(hoverBg);
                row.MouseLeave += (s, e) => row.Background = BrushFromHex(baseBg);

                string capPath = item.FilePath;
                row.MouseLeftButtonUp += (s, e) => ApplyProfile(capPath);

                Grid g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (isActive)
                {
                    left.Children.Add(new Border
                    {
                        Width = 7,
                        Height = 7,
                        CornerRadius = new CornerRadius(3.5),
                        Background = BrushFromHex(_theme.LitText),
                        Margin = new Thickness(0, 0, 8, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                left.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    Foreground = BrushFromHex(isLit ? _theme.LitText : _theme.TextMain),
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 12.5,
                    FontWeight = isLit ? FontWeights.SemiBold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                if (isBest)
                {
                    Border badge = new Border
                    {
                        Background = BrushFromHex(_theme.LitBadgeBg),
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(6, 2, 6, 2),
                        Margin = new Thickness(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    badge.Child = new TextBlock
                    {
                        Text = "BEST",
                        Foreground = BrushFromHex(_theme.LitBadgeFg),
                        FontSize = 9,
                        FontWeight = FontWeights.Bold
                    };
                    left.Children.Add(badge);
                }
                else if (isActive)
                {
                    Border badge = new Border
                    {
                        Background = BrushFromHex(_theme.LitBadgeBg),
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(6, 2, 6, 2),
                        Margin = new Thickness(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    badge.Child = new TextBlock
                    {
                        Text = "АКТИВЕН",
                        Foreground = BrushFromHex(_theme.LitBadgeFg),
                        FontSize = 8.5,
                        FontWeight = FontWeights.Bold
                    };
                    left.Children.Add(badge);
                }
                Grid.SetColumn(left, 0);
                g.Children.Add(left);

                if (item.Tested)
                {
                    string pctColor = item.Percent >= 80 ? _theme.LitText : (item.Percent >= 50 ? _theme.Amber : _theme.Error);
                    string pingTxt = item.AvgMs < 9000 ? string.Format("{0} мс", (int)item.AvgMs) : "—";
                    StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                    right.Children.Add(new TextBlock
                    {
                        Text = item.Percent + "%",
                        Foreground = BrushFromHex(pctColor),
                        FontSize = 11.5,
                        FontWeight = FontWeights.Bold,
                        Margin = new Thickness(0, 0, 7, 0)
                    });
                    right.Children.Add(new TextBlock
                    {
                        Text = pingTxt,
                        Foreground = BrushFromHex(_theme.TextSub),
                        FontSize = 10.5
                    });
                    Grid.SetColumn(right, 1);
                    g.Children.Add(right);
                }

                row.Child = g;
                _listPanel.Children.Add(row);
            }
        }

        private void RefreshProfiles()
        {
            _profiles = ZapretCore.ListProfiles(_zapretRoot);
            _items = _profiles.Select(p => new ProfileResult
            {
                Name = Path.GetFileNameWithoutExtension(p),
                FilePath = p,
                Tested = false
            }).ToList();

            string ver = ZapretCore.GetLocalVersion(_zapretRoot);
            _folderBtn.Content = !string.IsNullOrEmpty(ver) ? ("v" + ver) : "Папка";
            RenderList();
        }

        private void RefreshStatus()
        {
            if (_isTesting) return;
            bool running = ZapretCore.IsWinwsRunning();
            string active = ZapretCore.GetActiveProfileName() ?? "—";

            if (running)
            {
                _statusDot.Background = BrushFromHex(_theme.LitText);
                _statusLabel.Text = "ПОДКЛЮЧЁН";
                _statusLabel.Foreground = BrushFromHex(_theme.LitText);
                _toggleBtn.Content = "Отключить";
                StyleButton(_toggleBtn, _theme.DangerBg, _theme.DangerHover, _theme.DangerFg, 16);
            }
            else
            {
                _statusDot.Background = BrushFromHex(_theme.Error);
                _statusLabel.Text = "ОТКЛЮЧЁН";
                _statusLabel.Foreground = BrushFromHex(_theme.Error);
                _toggleBtn.Content = "Включить";
                StyleButton(_toggleBtn, _theme.Tonal, _theme.TonalHover, _theme.TonalFg, 16);
            }

            _activeProfileLabel.Text = running ? active : (active != "—" ? active : "Не запущен");
            string trayMsg = string.Format("Zapret: {0} ({1})", running ? "Вкл" : "Выкл", active);
            _tray.Text = trayMsg.Length > 63 ? trayMsg.Substring(0, 63) : trayMsg;
        }

        private void RefreshAutostartUi()
        {
            bool on = ZapretCore.IsAutostartEnabled();
            _autostartBtn.Content = on ? "● Автозапуск: Вкл" : "Автозапуск: Выкл";
            StyleButton(
                _autostartBtn,
                on ? _theme.Lit : _theme.IconBtnBg,
                on ? _theme.LitHover : _theme.IconBtnHover,
                on ? _theme.LitText : _theme.TextSub,
                11);
        }

        private void OnToggleAutostart()
        {
            bool target = !ZapretCore.IsAutostartEnabled();
            string exe = Assembly.GetExecutingAssembly().Location;
            if (ZapretCore.SetAutostart(target, exe))
            {
                RefreshAutostartUi();
                _captionLabel.Text = target ? "Автозапуск с правами админа включён." : "Автозапуск отключён.";
            }
        }

        private void OnPickFolder()
        {
            if (_isTesting || _isBusy) return;
            _modalOpen = true;
            try
            {
                IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                string initial = !string.IsNullOrEmpty(_zapretRoot)
                    ? Path.GetDirectoryName(_zapretRoot)
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive", "Desktop");
                string chosen = ModernFolderPicker.PickFolder(hwnd, "Выбери папку Zapret (где лежат .bat и bin\\winws.exe или winws2.exe)", initial);
                if (!string.IsNullOrEmpty(chosen))
                {
                    if (!ZapretCore.IsValidZapretDir(chosen))
                    {
                        MessageBox.Show("В выбранной папке не найден bin\\winws.exe или bin\\winws2.exe", "Zapret Menu", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    _zapretRoot = chosen;
                    ZapretCore.SaveZapretRoot(_zapretRoot);
                    _updateBanner.Visibility = Visibility.Collapsed;
                    RefreshProfiles();
                    CheckUpdatesAsync();
                }
            }
            finally
            {
                _modalOpen = false;
                ShowFlyout();
            }
        }

        private void CheckUpdatesAsync()
        {
            string root = _zapretRoot;
            if (string.IsNullOrEmpty(root)) return;
            Task.Run(() =>
            {
                Tuple<string, string> upd = ZapretCore.CheckUpdate(root);
                if (upd != null)
                {
                    Dispatcher.Invoke(() =>
                    {
                        _updateUrl = ZapretCore.GithubLatestUrl;
                        _updateText.Text = string.Format("Доступна v{0} (сейчас v{1})", upd.Item2, upd.Item1);
                        _updateBanner.Visibility = Visibility.Visible;
                    });
                }
            });
        }

        private void OnToggleClick()
        {
            if (_isTesting || _isBusy) return;
            bool running = ZapretCore.IsWinwsRunning();
            if (!running && (_profiles.Count == 0)) { _captionLabel.Text = "Сначала выбери папку Zapret."; return; }

            _isBusy = true;
            _captionLabel.Text = running ? "Останавливаю..." : "Запускаю...";
            Task.Run(() =>
            {
                string msg;
                bool ok = true;
                if (running)
                {
                    ZapretCore.StopAllZapret();
                    msg = "Zapret остановлен.";
                }
                else
                {
                    string active = ZapretCore.GetActiveProfileName();
                    string target = _profiles.FirstOrDefault(p => string.Equals(Path.GetFileNameWithoutExtension(p), active, StringComparison.OrdinalIgnoreCase)) ?? _profiles[0];
                    Tuple<bool, string> res = ZapretCore.StartServiceWithProfile(target, _zapretRoot);
                    ok = res.Item1;
                    msg = res.Item2;
                }
                Dispatcher.Invoke(() =>
                {
                    _isBusy = false;
                    _captionLabel.Text = msg;
                    if (!ok) { _modalOpen = true; MessageBox.Show(msg, "Zapret Menu", MessageBoxButton.OK, MessageBoxImage.Error); _modalOpen = false; }
                    RefreshStatus();
                    RenderList();
                });
            });
        }

        private void ApplyProfile(string batPath)
        {
            if (_isTesting || _isBusy) return;
            _isBusy = true;
            _captionLabel.Text = "Запускаю " + Path.GetFileNameWithoutExtension(batPath) + "...";
            Task.Run(() =>
            {
                Tuple<bool, string> res = ZapretCore.StartServiceWithProfile(batPath, _zapretRoot);
                Dispatcher.Invoke(() =>
                {
                    _isBusy = false;
                    _captionLabel.Text = res.Item2;
                    if (!res.Item1) { _modalOpen = true; MessageBox.Show(res.Item2, "Zapret Menu", MessageBoxButton.OK, MessageBoxImage.Error); _modalOpen = false; }
                    RefreshStatus();
                    RenderList();
                });
            });
        }

        private void OnAutoTestClick()
        {
            if (_isTesting)
            {
                if (_cts != null) _cts.Cancel();
                _captionLabel.Text = "Останавливаю тест...";
                return;
            }
            if (_isBusy) return;
            RefreshProfiles();
            if (_profiles.Count == 0) { _captionLabel.Text = "Не найдены .bat конфиги."; return; }

            _isTesting = true;
            _cts = new CancellationTokenSource();
            CancellationToken ct = _cts.Token;

            _statusDot.Background = BrushFromHex(_theme.Amber);
            _statusLabel.Text = "ТЕСТИРОВАНИЕ";
            _statusLabel.Foreground = BrushFromHex(_theme.Amber);
            _autoTestBtn.Content = "Остановить тест";
            StyleButton(_autoTestBtn, _theme.DangerBg, _theme.DangerHover, _theme.DangerFg, 18);
            _progressFill.Width = 0;

            string root = _zapretRoot;
            List<string> snapshot = _profiles.ToList();

            Task.Run(() =>
            {
                List<TargetItem> targets = ZapretCore.LoadTargets(root);
                List<ProfileResult> results = new List<ProfileResult>();
                for (int i = 0; i < snapshot.Count; i++)
                {
                    if (ct.IsCancellationRequested) break;
                    string prof = snapshot[i];
                    int idx = i + 1;
                    Dispatcher.Invoke(() =>
                    {
                        _captionLabel.Text = string.Format("Тест {0}/{1}: {2}", idx, snapshot.Count, Path.GetFileNameWithoutExtension(prof));
                    });

                    ProfileResult r = ZapretCore.BenchmarkProfile(prof, root, targets, ct);
                    if (!ct.IsCancellationRequested)
                    {
                        results.Add(r);
                        Dispatcher.Invoke(() =>
                        {
                            _items = results.ToList();
                            double trackW = _progressTrack.ActualWidth > 0 ? _progressTrack.ActualWidth : 310;
                            _progressFill.Width = trackW * ((double)idx / snapshot.Count);
                            RenderList();
                        });
                    }
                }

                if (ct.IsCancellationRequested)
                {
                    Dispatcher.Invoke(() => _captionLabel.Text = "Тест отменён.");
                }
                else if (results.Count > 0)
                {
                    ProfileResult best = results
                        .OrderByDescending(x => x.WeightedScore)
                        .ThenByDescending(x => x.Passed)
                        .ThenBy(x => x.AvgMs)
                        .First();

                    Dispatcher.Invoke(() => _captionLabel.Text = string.Format("Лучший: {0} ({1}%). Применяю...", best.Name, best.Percent));
                    Tuple<bool, string> startRes = ZapretCore.StartServiceWithProfile(best.FilePath, root);
                    Dispatcher.Invoke(() =>
                    {
                        if (startRes.Item1)
                            _captionLabel.Text = string.Format("Готово: {0} ({1}%, {2} мс)", best.Name, best.Percent, (int)best.AvgMs);
                        else
                        {
                            _captionLabel.Text = startRes.Item2;
                            _modalOpen = true;
                            MessageBox.Show(startRes.Item2, "Zapret Menu", MessageBoxButton.OK, MessageBoxImage.Error);
                            _modalOpen = false;
                        }
                    });
                }

                Dispatcher.Invoke(() =>
                {
                    _isTesting = false;
                    _autoTestBtn.Content = "Подобрать лучший профиль";
                    StyleButton(_autoTestBtn, _theme.Primary, _theme.PrimaryHover, _theme.PrimaryFg, 18);
                    RefreshStatus();
                    RenderList();
                });
            });
        }

        [STAThread]
        public static void Main(string[] args)
        {
            bool startInTray = args != null && args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
            if (!ZapretCore.IsAdmin())
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = Assembly.GetExecutingAssembly().Location,
                        Arguments = startInTray ? "--tray" : "",
                        Verb = "runas",
                        UseShellExecute = true
                    });
                }
                catch { }
                return;
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Global\\ZapretMenuSingleInstance", out createdNew))
            {
                if (!createdNew) return;
                Application app = new Application();
                FlyoutWindow win = new FlyoutWindow();
                win.PositionNearTray();
                if (startInTray)
                {
                    app.Run();
                }
                else
                {
                    app.Run(win);
                }
            }
        }
    }
}

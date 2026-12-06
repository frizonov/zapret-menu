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

        public static void SaveZapretRoot(string dir)
        {
            try
            {
                Directory.CreateDirectory(AppDataDir);
                File.WriteAllText(ConfigFile, dir, Encoding.UTF8);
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
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(GithubVersionUrl);
                req.Timeout = 4000;
                req.UserAgent = "ZapretMenu";
                req.Headers["Cache-Control"] = "no-cache";
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string remoteVer = sr.ReadToEnd().Trim();
                    if (!string.IsNullOrEmpty(remoteVer) && CompareVersions(remoteVer, localVer) > 0)
                        return Tuple.Create(localVer, remoteVer);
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
        private CancellationTokenSource _cts;
        private bool _isTesting = false;
        private bool _isBusy = false;
        private bool _modalOpen = false;
        private string _updateUrl = "";

        private Forms.NotifyIcon _tray;
        private DispatcherTimer _timer;

        // UI Elements
        private Border _statusDot;
        private TextBlock _statusLabel;
        private TextBlock _activeProfileLabel;
        private Button _toggleBtn;
        private Button _folderBtn;
        private Border _updateBanner;
        private TextBlock _updateText;
        private Button _autoTestBtn;
        private Border _progressFill;
        private Grid _progressTrack;
        private TextBlock _captionLabel;
        private StackPanel _listPanel;
        private Button _autostartBtn;

        private static SolidColorBrush BrushFromHex(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        public FlyoutWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = 376;
            Height = 520;

            _zapretRoot = ZapretCore.LoadZapretRoot();
            BuildLayout();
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
                using (SolidBrush bg = new SolidBrush(System.Drawing.Color.FromArgb(17, 17, 22)))
                using (System.Drawing.Pen pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(34, 197, 94), 2f))
                {
                    g.FillEllipse(bg, 2, 2, 28, 28);
                    g.DrawEllipse(pen, 2, 2, 28, 28);
                }
                PointF[] bolt = new[]
                {
                    new PointF(17f, 6f), new PointF(10f, 17f), new PointF(15f, 17f),
                    new PointF(14f, 26f), new PointF(22f, 14f), new PointF(17f, 14f)
                };
                using (SolidBrush b = new SolidBrush(System.Drawing.Color.FromArgb(34, 197, 94)))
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
            Left = wa.Right - Width - 12;
            Top = wa.Bottom - Height - 12;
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

        private Button MakeFlatButton(string text, string bgHex, string hoverHex, string fgHex, double fontSize, FontWeight weight, Thickness pad, double radius)
        {
            Button btn = new Button
            {
                Content = text,
                Background = BrushFromHex(bgHex),
                Foreground = BrushFromHex(fgHex),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = fontSize,
                FontWeight = weight,
                Padding = pad,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };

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
            return btn;
        }

        private void BuildLayout()
        {
            Border root = new Border
            {
                Background = BrushFromHex("#111116"),
                BorderBrush = BrushFromHex("#262630"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16)
            };

            DockPanel main = new DockPanel { LastChildFill = true };

            // 1. Header
            Grid header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(header, Dock.Top);

            StackPanel titleLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Canvas logo = new Canvas { Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) };
            Ellipse ring = new Ellipse { Width = 18, Height = 18, Stroke = BrushFromHex("#22C55E"), StrokeThickness = 1.6, Fill = BrushFromHex("#18221D") };
            Polygon bolt = new Polygon
            {
                Fill = BrushFromHex("#22C55E"),
                Points = new PointCollection(new[] {
                    new System.Windows.Point(10, 3), new System.Windows.Point(5.5, 10), new System.Windows.Point(8.5, 10),
                    new System.Windows.Point(8, 15), new System.Windows.Point(12.5, 8), new System.Windows.Point(9.5, 8)
                })
            };
            logo.Children.Add(ring);
            logo.Children.Add(bolt);
            titleLeft.Children.Add(logo);
            titleLeft.Children.Add(new TextBlock
            {
                Text = "Zapret",
                Foreground = BrushFromHex("#FAFAFA"),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });

            _folderBtn = MakeFlatButton("v—", "#1C1C24", "#282833", "#8E8E99", 11, FontWeights.Medium, new Thickness(8, 3, 8, 3), 6);
            _folderBtn.Margin = new Thickness(8, 0, 0, 0);
            _folderBtn.ToolTip = "Выбрать папку Zapret";
            _folderBtn.Click += (s, e) => OnPickFolder();
            titleLeft.Children.Add(_folderBtn);
            header.Children.Add(titleLeft);

            StackPanel titleRight = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button refBtn = MakeFlatButton("↻", "#111116", "#20202A", "#8E8E99", 13, FontWeights.Normal, new Thickness(7, 2, 7, 2), 6);
            refBtn.ToolTip = "Обновить список конфигов";
            refBtn.Click += (s, e) => { RefreshProfiles(); _captionLabel.Text = string.Format("Конфигов: {0}", _profiles.Count); };
            Button closeBtn = MakeFlatButton("×", "#111116", "#20202A", "#8E8E99", 15, FontWeights.Normal, new Thickness(8, 0, 8, 2), 6);
            closeBtn.Click += (s, e) => Hide();
            titleRight.Children.Add(refBtn);
            titleRight.Children.Add(closeBtn);
            header.Children.Add(titleRight);
            main.Children.Add(header);

            // 2. Hero Status Card
            Border hero = new Border
            {
                Background = BrushFromHex("#18181F"),
                BorderBrush = BrushFromHex("#262630"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 0, 10)
            };
            DockPanel.SetDock(hero, Dock.Top);

            Grid heroGrid = new Grid();
            StackPanel heroLeft = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            StackPanel statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
            _statusDot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = BrushFromHex("#F59E0B"), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            _statusLabel = new TextBlock { Text = "Проверка...", Foreground = BrushFromHex("#8E8E99"), FontFamily = new FontFamily("Segoe UI"), FontSize = 11, FontWeight = FontWeights.SemiBold };
            statusRow.Children.Add(_statusDot);
            statusRow.Children.Add(_statusLabel);
            _activeProfileLabel = new TextBlock { Text = "—", Foreground = BrushFromHex("#FAFAFA"), FontFamily = new FontFamily("Segoe UI"), FontSize = 14, FontWeight = FontWeights.SemiBold };
            heroLeft.Children.Add(statusRow);
            heroLeft.Children.Add(_activeProfileLabel);
            heroGrid.Children.Add(heroLeft);

            _toggleBtn = MakeFlatButton("Включить", "#22C55E", "#16A34A", "#090D16", 11.5, FontWeights.SemiBold, new Thickness(14, 7, 14, 7), 8);
            _toggleBtn.HorizontalAlignment = HorizontalAlignment.Right;
            _toggleBtn.VerticalAlignment = VerticalAlignment.Center;
            _toggleBtn.Click += (s, e) => OnToggleClick();
            heroGrid.Children.Add(_toggleBtn);
            hero.Child = heroGrid;
            main.Children.Add(hero);

            // 3. Unobtrusive Update Banner
            _updateBanner = new Border
            {
                Background = BrushFromHex("#172554"),
                BorderBrush = BrushFromHex("#1D4ED8"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 10),
                Visibility = Visibility.Collapsed
            };
            DockPanel.SetDock(_updateBanner, Dock.Top);
            Grid updGrid = new Grid();
            _updateText = new TextBlock { Text = "", Foreground = BrushFromHex("#DBEAFE"), FontFamily = new FontFamily("Segoe UI"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            updGrid.Children.Add(_updateText);
            StackPanel updBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button dlBtn = MakeFlatButton("Скачать", "#2563EB", "#1D4ED8", "#FFFFFF", 10.5, FontWeights.SemiBold, new Thickness(9, 3, 9, 3), 5);
            dlBtn.Click += (s, e) => { if (!string.IsNullOrEmpty(_updateUrl)) Process.Start(new ProcessStartInfo(_updateUrl) { UseShellExecute = true }); };
            Button xBtn = MakeFlatButton("×", "#172554", "#1E3A8A", "#93C5FD", 12, FontWeights.Normal, new Thickness(6, 0, 6, 1), 5);
            xBtn.Margin = new Thickness(4, 0, 0, 0);
            xBtn.Click += (s, e) => _updateBanner.Visibility = Visibility.Collapsed;
            updBtns.Children.Add(dlBtn);
            updBtns.Children.Add(xBtn);
            updGrid.Children.Add(updBtns);
            _updateBanner.Child = updGrid;
            main.Children.Add(_updateBanner);

            // 4. Primary CTA + Progress
            StackPanel ctaWrap = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(ctaWrap, Dock.Top);

            _autoTestBtn = MakeFlatButton("Подобрать лучший профиль", "#22C55E", "#16A34A", "#090D16", 12.5, FontWeights.SemiBold, new Thickness(0, 10, 0, 10), 9);
            _autoTestBtn.Click += (s, e) => OnAutoTestClick();
            ctaWrap.Children.Add(_autoTestBtn);

            _progressTrack = new Grid { Height = 3, Margin = new Thickness(0, 8, 0, 4), ClipToBounds = true };
            _progressTrack.Children.Add(new Border { Background = BrushFromHex("#1E1E28"), CornerRadius = new CornerRadius(1.5) });
            _progressFill = new Border { Background = BrushFromHex("#22C55E"), CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            _progressTrack.Children.Add(_progressFill);
            ctaWrap.Children.Add(_progressTrack);

            _captionLabel = new TextBlock { Text = "Кликни по профилю ниже или запусти автоподбор", Foreground = BrushFromHex("#6B7280"), FontFamily = new FontFamily("Segoe UI"), FontSize = 11 };
            ctaWrap.Children.Add(_captionLabel);
            main.Children.Add(ctaWrap);

            // 5. Footer
            Grid footer = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            _autostartBtn = MakeFlatButton("Автозапуск: —", "#111116", "#20202A", "#71717A", 10.5, FontWeights.Normal, new Thickness(6, 3, 6, 3), 6);
            _autostartBtn.HorizontalAlignment = HorizontalAlignment.Left;
            _autostartBtn.Click += (s, e) => OnToggleAutostart();
            footer.Children.Add(_autostartBtn);
            Button exitBtn = MakeFlatButton("Выход", "#111116", "#20202A", "#71717A", 11, FontWeights.Normal, new Thickness(8, 3, 8, 3), 6);
            exitBtn.HorizontalAlignment = HorizontalAlignment.Right;
            exitBtn.Click += (s, e) => ExitApp();
            footer.Children.Add(exitBtn);
            main.Children.Add(footer);

            // 6. Scrollable Profile / Results List
            ScrollViewer sv = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _listPanel = new StackPanel();
            sv.Content = _listPanel;
            main.Children.Add(sv);

            root.Child = main;
            Content = root;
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

                Border row = new Border
                {
                    Background = BrushFromHex(isBest ? "#132A20" : "#18181F"),
                    BorderBrush = BrushFromHex(isBest ? "#1F5139" : (isActive ? "#2A3447" : "#22222B")),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(11, 8, 11, 8),
                    Margin = new Thickness(0, 0, 0, 5),
                    Cursor = Cursors.Hand
                };

                string baseBg = isBest ? "#132A20" : "#18181F";
                row.MouseEnter += (s, e) => row.Background = BrushFromHex("#22222C");
                row.MouseLeave += (s, e) => row.Background = BrushFromHex(baseBg);

                string capPath = item.FilePath;
                row.MouseLeftButtonUp += (s, e) => ApplyProfile(capPath);

                Grid g = new Grid();
                StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (isActive)
                {
                    left.Children.Add(new Border
                    {
                        Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                        Background = BrushFromHex("#22C55E"), Margin = new Thickness(0, 0, 7, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                left.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    Foreground = BrushFromHex(isBest ? "#4ADE80" : "#E4E4E7"),
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 12,
                    FontWeight = isBest || isActive ? FontWeights.SemiBold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center
                });
                if (isBest)
                {
                    Border badge = new Border
                    {
                        Background = BrushFromHex("#166534"),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(5, 1, 5, 1),
                        Margin = new Thickness(7, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    badge.Child = new TextBlock { Text = "BEST", Foreground = BrushFromHex("#86EFAC"), FontSize = 9, FontWeight = FontWeights.Bold };
                    left.Children.Add(badge);
                }
                g.Children.Add(left);

                if (item.Tested)
                {
                    string pctColor = item.Percent >= 80 ? "#4ADE80" : (item.Percent >= 50 ? "#FBBF24" : "#F87171");
                    string pingTxt = item.AvgMs < 9000 ? string.Format("{0} мс", (int)item.AvgMs) : "—";
                    StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                    right.Children.Add(new TextBlock { Text = item.Percent + "%", Foreground = BrushFromHex(pctColor), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0) });
                    right.Children.Add(new TextBlock { Text = pingTxt, Foreground = BrushFromHex("#71717A"), FontSize = 11 });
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
            _folderBtn.Content = !string.IsNullOrEmpty(ver) ? ("Папка: v" + ver) : "Выбрать папку";
            RenderList();
        }

        private void RefreshStatus()
        {
            if (_isTesting) return;
            bool running = ZapretCore.IsWinwsRunning();
            string active = ZapretCore.GetActiveProfileName() ?? "—";

            if (running)
            {
                _statusDot.Background = BrushFromHex("#22C55E");
                _statusLabel.Text = "ПОДКЛЮЧЁН";
                _statusLabel.Foreground = BrushFromHex("#22C55E");
                _toggleBtn.Content = "Отключить";
                _toggleBtn.Background = BrushFromHex("#272732");
                _toggleBtn.Foreground = BrushFromHex("#F87171");
            }
            else
            {
                _statusDot.Background = BrushFromHex("#EF4444");
                _statusLabel.Text = "ОТКЛЮЧЁН";
                _statusLabel.Foreground = BrushFromHex("#EF4444");
                _toggleBtn.Content = "Включить";
                _toggleBtn.Background = BrushFromHex("#22C55E");
                _toggleBtn.Foreground = BrushFromHex("#090D16");
            }

            _activeProfileLabel.Text = active;
            _tray.Text = string.Format("Zapret: {0} ({1})", running ? "Вкл" : "Выкл", active).Substring(0, Math.Min(63, string.Format("Zapret: {0} ({1})", running ? "Вкл" : "Выкл", active).Length));
        }

        private void RefreshAutostartUi()
        {
            bool on = ZapretCore.IsAutostartEnabled();
            _autostartBtn.Content = on ? "Автозапуск: Вкл" : "Автозапуск: Выкл";
            _autostartBtn.Foreground = BrushFromHex(on ? "#22C55E" : "#71717A");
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

            _statusDot.Background = BrushFromHex("#F59E0B");
            _statusLabel.Text = "ТЕСТИРОВАНИЕ";
            _statusLabel.Foreground = BrushFromHex("#F59E0B");
            _autoTestBtn.Content = "Остановить тест";
            _autoTestBtn.Background = BrushFromHex("#DC2626");
            _autoTestBtn.Foreground = BrushFromHex("#FFFFFF");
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
                            double trackW = _progressTrack.ActualWidth > 0 ? _progressTrack.ActualWidth : 340;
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
                    _autoTestBtn.Background = BrushFromHex("#22C55E");
                    _autoTestBtn.Foreground = BrushFromHex("#090D16");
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

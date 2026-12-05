// App.cs — 局域网共享 · 桌面应用（服务端）
//
// 一个单文件 Windows 程序：常驻托盘、跑共享服务、管生命周期。
// 用户端（访客和机主自己）都用浏览器打开 http://<地址>:<端口>/ —— 那套页面就是引擎自带的。
// 所以这个 exe 里没有任何浏览器内核，也不重写界面。
//
// 编译：用系统自带的 csc（.NET Framework 4.8，本机 14.8.10001.0），/target:winexe。
// 语言限制（C# 5）：不能用 $"" 插值、?. 、nameof、表达式体成员、out var、元组、using static。
//
// 引擎（Node SEA 单文件）以 gzip 资源内嵌；首启解压到 %LOCALAPPDATA%\lan-share\app\engine\<hash>\
// 并校验 SHA-256。也支持两文件模式（同目录放 best-lan-share-engine.exe）用于测试和兜底发布。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BestLanShare
{
    internal static class Const
    {
        public const string AppName = "局域网共享";
        public const string AppVersion = "0.4.0";
        public const string EngineConfigName = "lan-share.json";
        public const string EngineExeName = "best-lan-share-engine.exe";
        public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string TestRunKeyPath = @"Software\best-lan-share-test\Run";
        public const string RunValueName = "BestLanShareApp";
    }

    // ------------------------------------------------------------------ 命令行
    internal sealed class Options
    {
        public bool Tray;            // 自启/静默启动
        public bool NoBrowser;       // 测试用：任何情况都不开浏览器
        public bool Selftest;        // 无界面跑一遍完整生命周期
        public string SelftestOut;   // 自检结果 JSON 写到这里
        public string EngineExe;     // 外部引擎（两文件模式 / 测试）
        public string AppDataDir;    // 状态、日志、引擎缓存
        public string ConfigDir;     // 引擎配置目录（默认 %APPDATA%\lan-share）
        public bool AutostartTest;   // 自启测试：写测试注册表子键
        public bool AutostartOn;     // 测试钩子：写入开机启动后退出
        public bool AutostartOff;    // 测试钩子：删掉开机启动后退出
        public int ExitAfter;        // N 秒后自动退出（测试）
        public bool Help;

        public string DefaultAppDir
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "lan-share", "app");
            }
        }

        public string DefaultConfigDir
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "lan-share");
            }
        }

        public string AppDir { get { return string.IsNullOrEmpty(AppDataDir) ? DefaultAppDir : Path.GetFullPath(AppDataDir); } }
        public string CfgDir { get { return string.IsNullOrEmpty(ConfigDir) ? DefaultConfigDir : Path.GetFullPath(ConfigDir); } }
        public string LogDir { get { return Path.Combine(AppDir, "logs"); } }
        public string EngineCacheRoot { get { return Path.Combine(AppDir, "engine"); } }
        public string ConfigFile { get { return Path.Combine(CfgDir, Const.EngineConfigName); } }
        public string AppJsonFile { get { return Path.Combine(CfgDir, "app.json"); } }

        public static Options Parse(string[] args)
        {
            Options o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] == null ? "" : args[i];
                string v = null;
                int eq = a.IndexOf('=');
                if (eq > 0) { v = a.Substring(eq + 1); a = a.Substring(0, eq); }
                switch (a.ToLowerInvariant())
                {
                    case "--tray": o.Tray = true; break;
                    case "--no-browser": o.NoBrowser = true; break;
                    case "--selftest": o.Selftest = true; break;
                    case "--autostart-test": o.AutostartTest = true; break;
                    case "--autostart-on": o.AutostartOn = true; break;
                    case "--autostart-off": o.AutostartOff = true; break;
                    case "--help":
                    case "-h":
                    case "/?": o.Help = true; break;
                    case "--selftest-out": o.SelftestOut = v != null ? v : Next(args, ref i); break;
                    case "--engine-exe": o.EngineExe = v != null ? v : Next(args, ref i); break;
                    case "--app-dir": o.AppDataDir = v != null ? v : Next(args, ref i); break;
                    case "--config-dir": o.ConfigDir = v != null ? v : Next(args, ref i); break;
                    case "--exit-after": o.ExitAfter = ToInt(v != null ? v : Next(args, ref i), 0); break;
                }
            }
            return o;
        }

        static string Next(string[] args, ref int i)
        {
            if (i + 1 < args.Length) { i++; return args[i]; }
            return null;
        }

        static int ToInt(string s, int def)
        {
            int x;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out x) ? x : def;
        }
    }

    // ------------------------------------------------------------------ 日志
    internal static class AppLog
    {
        static readonly object Gate = new object();
        static string path;

        public static string FilePath { get { return path; } }
        public static string Dir { get; private set; }

        public static void Init(string dir)
        {
            Dir = dir;
            try { Directory.CreateDirectory(dir); } catch { }
            path = Path.Combine(dir, "app.log");
            RotateTo(path);
        }

        public static void Info(string m) { Write("INFO", m); }
        public static void Warn(string m) { Write("WARN", m); }
        public static void Error(string m) { Write("ERROR", m); }
        public static void Error(string m, Exception e) { Write("ERROR", m + " :: " + Describe(e)); }

        public static string Describe(Exception e)
        {
            if (e == null) return "(null)";
            if (e.InnerException != null) return e.GetType().Name + ": " + e.Message + " <- " + Describe(e.InnerException);
            return e.GetType().Name + ": " + e.Message;
        }

        public static void AppendEngine(string line)
        {
            try
            {
                lock (Gate)
                {
                    string p = Path.Combine(Dir == null ? "." : Dir, "engine.log");
                    RotateTo(p);
                    File.AppendAllText(p, line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        static void Write(string level, string msg)
        {
            try
            {
                lock (Gate)
                {
                    if (path == null) return;
                    RotateTo(path);
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " [" + level + "] " + msg + Environment.NewLine;
                    File.AppendAllText(path, line, Encoding.UTF8);
                }
            }
            catch { }
        }

        static void RotateTo(string p)
        {
            try
            {
                FileInfo fi = new FileInfo(p);
                if (!fi.Exists || fi.Length <= 1024 * 1024) return;
                string bak = p + ".1";
                try { if (File.Exists(bak)) File.Delete(bak); } catch { }
                try { File.Move(p, bak); } catch { }
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ JSON
    internal static class Json
    {
        static readonly JavaScriptSerializer Ser = new JavaScriptSerializer();

        public static Dictionary<string, object> Load(string file)
        {
            try
            {
                if (!File.Exists(file)) return new Dictionary<string, object>();
                string text = File.ReadAllText(file, Encoding.UTF8);
                if (text.Trim().Length == 0) return new Dictionary<string, object>();
                Dictionary<string, object> d = Ser.Deserialize<Dictionary<string, object>>(text);
                return d == null ? new Dictionary<string, object>() : d;
            }
            catch (Exception e)
            {
                AppLog.Warn("json 读取失败 " + file + " :: " + AppLog.Describe(e));
                return new Dictionary<string, object>();
            }
        }

        public static void Save(string file, Dictionary<string, object> data)
        {
            string dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, Ser.Serialize(data), new UTF8Encoding(false));
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
        }

        public static string Str(Dictionary<string, object> d, string key, string def)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static int Int(Dictionary<string, object> d, string key, int def)
        {
            string s = Str(d, key, null);
            if (s == null) return def;
            int x;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out x) ? x : def;
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool def)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
            if (v is bool) return (bool)v;
            string s = Convert.ToString(v, CultureInfo.InvariantCulture);
            if (s == null) return def;
            s = s.Trim().ToLowerInvariant();
            return s == "1" || s == "true" || s == "yes" || s == "on";
        }
    }

    // ------------------------------------------------------------------ 杂项
    internal static class HashUtil
    {
        public static string Sha256File(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return Hex(sha.ComputeHash(fs));
            }
        }

        public static string Sha256Stream(Stream s)
        {
            using (SHA256 sha = SHA256.Create()) return Hex(sha.ComputeHash(s));
        }

        public static string Sha1Text(string text)
        {
            using (SHA1 sha = SHA1.Create())
            {
                return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
            }
        }

        public static string Hex(byte[] b)
        {
            StringBuilder sb = new StringBuilder(b.Length * 2);
            for (int i = 0; i < b.Length; i++) sb.Append(b[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    internal static class Http
    {
        // /rev 正常回 {"rev":N}；但向导模式下所有请求都会 302 到 /setup?k=，这也算“活着”
        public static bool RevAlive(int port, int timeoutMs)
        {
            int status;
            string body;
            if (!TryGet(port, "/rev", timeoutMs, out status, out body)) return false;
            if (status == 200 && body != null && body.IndexOf("\"rev\"", StringComparison.Ordinal) >= 0) return true;
            if (status == 302)
            {
                int st2;
                string loc = Location(port, "/rev", out st2);
                if (st2 == 302 && loc != null && loc.IndexOf("/setup?k=", StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        public static bool TryGet(int port, string path, int timeoutMs, out int status, out string body)
        {
            status = 0;
            body = null;
            if (port <= 0) return false;
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + path);
                req.Proxy = null;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.KeepAlive = false;
                req.AllowAutoRedirect = false;
                req.UserAgent = "BestLanShareApp/" + Const.AppVersion;
                using (HttpWebResponse res = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                {
                    status = (int)res.StatusCode;
                    body = sr.ReadToEnd();
                }
                return true;
            }
            catch (WebException we)
            {
                HttpWebResponse r = we.Response as HttpWebResponse;
                if (r != null)
                {
                    try
                    {
                        using (r)
                        {
                            status = (int)r.StatusCode;
                            using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) body = sr.ReadToEnd();
                        }
                    }
                    catch { }
                    return true;
                }
                return false;
            }
            catch { return false; }
        }

        public static string Location(int port, string path, out int status)
        {
            status = 0;
            if (port <= 0) return null;
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + path);
                req.Proxy = null;
                req.Timeout = 3000;
                req.AllowAutoRedirect = false;
                using (HttpWebResponse res = (HttpWebResponse)req.GetResponse())
                {
                    status = (int)res.StatusCode;
                    return res.Headers["Location"];
                }
            }
            catch (WebException we)
            {
                HttpWebResponse r = we.Response as HttpWebResponse;
                if (r != null)
                {
                    try { using (r) { status = (int)r.StatusCode; return r.Headers["Location"]; } }
                    catch { }
                }
                return null;
            }
            catch { return null; }
        }
    }

    internal static class NetInfo
    {
        public static string FirstLanIPv4()
        {
            try
            {
                NetworkInterface[] all = NetworkInterface.GetAllNetworkInterfaces();
                foreach (NetworkInterface ni in all)
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    IPInterfaceProperties props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (IPAddress.IsLoopback(ua.Address)) continue;
                        string s = ua.Address.ToString();
                        if (s.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                        return s;
                    }
                }
            }
            catch { }
            return "127.0.0.1";
        }
    }

    internal static class Browser
    {
        public static bool Open(string url)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(url);
                psi.UseShellExecute = true;
                Process.Start(psi);
                AppLog.Info("打开浏览器 " + url);
                return true;
            }
            catch (Exception e)
            {
                AppLog.Warn("打开浏览器失败 " + url + " :: " + AppLog.Describe(e));
                return false;
            }
        }
    }

    internal static class Autostart
    {
        public static string KeyPath(Options opt)
        {
            return opt.AutostartTest ? Const.TestRunKeyPath : Const.RunKeyPath;
        }

        public static bool IsEnabled(Options opt)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath(opt), false))
                {
                    if (k == null) return false;
                    return k.GetValue(Const.RunValueName) != null;
                }
            }
            catch { return false; }
        }

        public static void Set(Options opt, bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath(opt)))
                {
                    if (k == null) return;
                    if (on)
                    {
                        string cmd = "\"" + Application.ExecutablePath + "\" --tray";
                        k.SetValue(Const.RunValueName, cmd, RegistryValueKind.String);
                    }
                    else
                    {
                        k.DeleteValue(Const.RunValueName, false);
                    }
                }
                AppLog.Info("开机启动 " + (on ? "开" : "关") + " key=" + KeyPath(opt));
            }
            catch (Exception e)
            {
                AppLog.Error("写开机启动失败", e);
            }
        }
    }

    // ------------------------------------------------------------------ 应用图标
    internal static class AppIcon
    {
        static Icon cached;

        public static Icon Get()
        {
            if (cached != null) return cached;
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream("app.ico"))
                {
                    if (s != null) { cached = new Icon(s); return cached; }
                }
            }
            catch { }
            cached = SystemIcons.Application;
            return cached;
        }
    }

    // ------------------------------------------------------------------ 引擎配置
    internal sealed class EngineConfig
    {
        public readonly string File;
        public Dictionary<string, object> Raw;

        public EngineConfig(string file)
        {
            File = file;
            Raw = Json.Load(file);
        }

        public bool Exists { get { return System.IO.File.Exists(File); } }
        public int Port { get { return Json.Int(Raw, "port", 8080); } }
        public string Root { get { return Json.Str(Raw, "root", ""); } }
        public DateTime Stamp
        {
            get
            {
                try { return System.IO.File.Exists(File) ? System.IO.File.GetLastWriteTimeUtc(File) : DateTime.MinValue; }
                catch { return DateTime.MinValue; }
            }
        }

        public bool ReadOnly
        {
            get { return Json.Bool(Raw, "readOnly", false); }
            set { Raw["readOnly"] = value; }
        }

        public void Save() { Json.Save(File, Raw); }
    }

    // ------------------------------------------------------------------ 引擎管理
    internal sealed class EngineManager : IDisposable
    {
        readonly Options opt;
        EngineConfig cfg;
        Process proc;
        bool owned;
        int port;
        DateTime startedAt;
        volatile int bannerPort;
        bool[] preAlive;

        public string EngineExe { get; private set; }
        public string EngineSha256 { get; private set; }
        public long EngineSize { get; private set; }
        public bool Embedded { get; private set; }

        public int Port { get { return port; } }
        public bool Owned { get { return owned; } }
        public EngineConfig Config { get { return cfg; } }

        public bool Alive
        {
            get
            {
                try { return proc != null && !proc.HasExited; }
                catch { return false; }
            }
        }

        public int Pid
        {
            get
            {
                try { return (owned && proc != null) ? proc.Id : 0; }
                catch { return 0; }
            }
        }

        public string StartTicks
        {
            get
            {
                try { return proc != null ? startedAt.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) : "0"; }
                catch { return "0"; }
            }
        }

        public int BannerPort { get { return bannerPort; } }

        // 把当前状态写到 app.json：下次启动靠它判断“上次的引擎是不是我们的”
        public void SaveState()
        {
            try
            {
                Dictionary<string, object> st = Json.Load(opt.AppJsonFile);
                st["schema"] = 1;
                st["version"] = Const.AppVersion;
                st["lastPort"] = port;
                st["enginePid"] = Pid;
                st["engineExe"] = EngineExe == null ? "" : EngineExe;
                st["engineStartTicks"] = StartTicks;
                st["setupDone"] = System.IO.File.Exists(opt.ConfigFile);
                EngineConfig c = cfg;
                if (c != null)
                {
                    st["readOnly"] = c.ReadOnly;
                    st["root"] = c.Root;
                }
                st["autostart"] = Autostart.IsEnabled(opt);
                Json.Save(opt.AppJsonFile, st);
            }
            catch (Exception e)
            {
                AppLog.Warn("保存状态失败 " + AppLog.Describe(e));
            }
        }

        public EngineManager(Options o)
        {
            opt = o;
            cfg = new EngineConfig(o.ConfigFile);
        }

        public string LocalAddress()
        {
            if (port <= 0) return "";
            return "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/";
        }

        public string LanAddress()
        {
            if (port <= 0) return "";
            return "http://" + NetInfo.FirstLanIPv4() + ":" + port.ToString(CultureInfo.InvariantCulture) + "/";
        }

        // 取内嵌引擎（没有就退回同目录/指定的外部引擎），必要时解压并校验
        public bool Prepare(out string error)
        {
            error = null;
            try
            {
                Directory.CreateDirectory(opt.EngineCacheRoot);
                Assembly asm = Assembly.GetExecutingAssembly();
                string resHash = null;
                using (Stream s = asm.GetManifestResourceStream("engine.gz"))
                {
                    if (s != null) resHash = HashUtil.Sha256Stream(s);
                }

                if (resHash != null)
                {
                    Embedded = true;
                    string dir = Path.Combine(opt.EngineCacheRoot, resHash.Substring(0, 16));
                    Directory.CreateDirectory(dir);
                    string target = Path.Combine(dir, Const.EngineExeName);
                    if (!System.IO.File.Exists(target) || new FileInfo(target).Length == 0)
                    {
                        AppLog.Info("解压内嵌引擎 -> " + target);
                        string tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        using (Stream s2 = asm.GetManifestResourceStream("engine.gz"))
                        using (GZipStream gz = new GZipStream(s2, CompressionMode.Decompress))
                        using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            byte[] buf = new byte[262144];
                            int n;
                            while ((n = gz.Read(buf, 0, buf.Length)) > 0) fs.Write(buf, 0, n);
                        }
                        string got = HashUtil.Sha256File(tmp);
                        if (System.IO.File.Exists(target)) System.IO.File.Delete(target);
                        System.IO.File.Move(tmp, target);
                        File.WriteAllText(Path.Combine(dir, "engine.sha256"), got, Encoding.ASCII);
                    }
                    EngineExe = target;
                }
                else
                {
                    Embedded = false;
                    string ext = opt.EngineExe;
                    if (string.IsNullOrEmpty(ext))
                    {
                        string sibling = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Const.EngineExeName);
                        if (System.IO.File.Exists(sibling)) ext = sibling;
                    }
                    if (string.IsNullOrEmpty(ext) || !System.IO.File.Exists(ext))
                    {
                        error = "没有内嵌引擎，也没找到同目录的 " + Const.EngineExeName;
                        return false;
                    }
                    EngineExe = Path.GetFullPath(ext);
                }

                EngineSha256 = HashUtil.Sha256File(EngineExe);
                EngineSize = new FileInfo(EngineExe).Length;
                AppLog.Info("引擎就绪 embedded=" + Embedded + " size=" + EngineSize + " sha256=" + EngineSha256);
                return true;
            }
            catch (Exception e)
            {
                error = AppLog.Describe(e);
                AppLog.Error("准备引擎失败", e);
                return false;
            }
        }

        static int FindPort(int basePort)
        {
            for (int i = 0; i <= 10; i++)
            {
                int p = basePort + i;
                if (Http.RevAlive(p, 350)) return p;
            }
            return 0;
        }

        // 上次应用被强杀时留下的引擎进程：确认是我们自己的就收掉，避免端口被占着
        void KillOrphan()
        {
            try
            {
                Dictionary<string, object> st = Json.Load(opt.AppJsonFile);
                int pid = Json.Int(st, "enginePid", 0);
                string exe = Json.Str(st, "engineExe", "");
                string ticks = Json.Str(st, "engineStartTicks", "0");
                if (pid <= 0 || string.IsNullOrEmpty(exe) || string.IsNullOrEmpty(EngineExe)) return;
                if (!string.Equals(Path.GetFullPath(exe), Path.GetFullPath(EngineExe), StringComparison.OrdinalIgnoreCase)) return;

                Process p;
                try { p = Process.GetProcessById(pid); }
                catch { return; }
                if (p == null) return;
                bool alive;
                try { alive = !p.HasExited; } catch { alive = false; }
                if (!alive) return;

                string exe2 = null;
                try { exe2 = p.MainModule.FileName; } catch { }
                if (string.IsNullOrEmpty(exe2) || !string.Equals(Path.GetFullPath(exe2), Path.GetFullPath(EngineExe), StringComparison.OrdinalIgnoreCase)) return;

                long want;
                if (long.TryParse(ticks, NumberStyles.Integer, CultureInfo.InvariantCulture, out want) && want > 0)
                {
                    long have;
                    try { have = p.StartTime.ToUniversalTime().Ticks; } catch { have = 0; }
                    if (have > 0 && Math.Abs(have - want) > TimeSpan.FromSeconds(3).Ticks) return;   // pid 被复用，不是我们的
                }

                AppLog.Info("清理上次残留的引擎 pid=" + pid);
                try { p.Kill(); } catch { }
                try { p.WaitForExit(3000); } catch { }
                try { p.Dispose(); } catch { }
            }
            catch (Exception e)
            {
                AppLog.Warn("清理残留引擎失败 " + AppLog.Describe(e));
            }
        }

        public bool Start(out string error)
        {
            error = null;
            try
            {
                cfg = new EngineConfig(opt.ConfigFile);
                int basePort = cfg.Port;
                bannerPort = 0;
                preAlive = new bool[11];
                for (int i = 0; i <= 10; i++) preAlive[i] = Http.RevAlive(basePort + i, 250);

                KillOrphan();

                if (string.IsNullOrEmpty(EngineExe)) { error = "引擎还没有准备好"; return false; }

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = EngineExe;
                psi.Arguments = "";
                psi.WorkingDirectory = Path.GetDirectoryName(EngineExe);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.EnvironmentVariables["SHARE_NO_BROWSER"] = "1";
                psi.EnvironmentVariables["SHARE_CONFIG"] = opt.ConfigFile;

                proc = Process.Start(psi);
                if (proc == null) { error = "无法启动引擎进程"; return false; }
                owned = true;
                try { startedAt = proc.StartTime; } catch { startedAt = DateTime.Now; }
                proc.OutputDataReceived += EngineOut;
                proc.ErrorDataReceived += EngineErr;
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                AppLog.Info("引擎已启动 pid=" + Pid + " exe=" + EngineExe);

                // 首次运行大 exe 可能被杀软扫描拖慢，给足 60 秒
                int found = WaitForPort(basePort, 60000, out error);
                if (found <= 0) return false;
                port = found;
                SaveState();
                AppLog.Info("服务就绪 port=" + port);
                return true;
            }
            catch (Exception e)
            {
                error = AppLog.Describe(e);
                AppLog.Error("启动引擎失败", e);
                return false;
            }
        }

        // 端口以引擎自己打印的 URL 为准（只认 ASCII 数字，不受中文编码影响）；
        // 只有等不到横幅时才退回扫描，并且跳过启动前就已经活着的端口（别把别人的实例当成自己的）。
        int WaitForPort(int basePort, int timeoutMs, out string error)
        {
            error = null;
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (proc != null && proc.HasExited)
                {
                    error = "引擎启动后立即退出（exit code " + proc.ExitCode.ToString(CultureInfo.InvariantCulture) + "），详见 engine.log";
                    AppLog.Error(error);
                    return 0;
                }
                int b = bannerPort;
                if (b > 0 && Http.RevAlive(b, 400)) return b;
                if (sw.ElapsedMilliseconds > 5000)
                {
                    for (int i = 0; i <= 10; i++)
                    {
                        if (preAlive != null && i < preAlive.Length && preAlive[i]) continue;
                        int p = basePort + i;
                        if (Http.RevAlive(p, 300)) return p;
                    }
                }
                Thread.Sleep(150);
            }
            error = "等待服务就绪超时（端口 " + basePort + " 起的 10 个都没响应）";
            AppLog.Error(error);
            return 0;
        }

        void EngineOut(object sender, DataReceivedEventArgs e)
        {
            if (e == null || e.Data == null) return;
            AppLog.AppendEngine(e.Data);
            int p = ParseBannerPort(e.Data);
            if (p > 0) { bannerPort = p; AppLog.Info("引擎横幅端口 " + p); }
        }

        static int ParseBannerPort(string line)
        {
            try
            {
                const string key = "http://127.0.0.1:";
                int i = line.IndexOf(key, StringComparison.Ordinal);
                if (i < 0) return 0;
                i += key.Length;
                int j = i;
                while (j < line.Length && char.IsDigit(line[j])) j++;
                if (j == i) return 0;
                int x;
                if (int.TryParse(line.Substring(i, j - i), NumberStyles.Integer, CultureInfo.InvariantCulture, out x)) return x;
            }
            catch { }
            return 0;
        }

        void EngineErr(object sender, DataReceivedEventArgs e)
        {
            if (e != null && e.Data != null) AppLog.AppendEngine(e.Data);
        }

        // 向导可能把服务换到新端口（引擎会再打印一行横幅）：以横幅端口为准重新探活
        public int Reprobe()
        {
            int b = bannerPort;
            if (b > 0 && b != port && Http.RevAlive(b, 400)) { port = b; SaveState(); return port; }
            if (port > 0 && Http.RevAlive(port, 350)) return port;
            int basePort = cfg.Port;
            for (int i = 0; i <= 10; i++)
            {
                if (preAlive != null && i < preAlive.Length && preAlive[i]) continue;
                int p = basePort + i;
                if (Http.RevAlive(p, 300)) { port = p; SaveState(); return port; }
            }
            return port;
        }

        public bool Restart(out string error)
        {
            Stop();
            return Start(out error);
        }

        bool IsOwnedProcess()
        {
            try
            {
                if (proc == null || proc.HasExited) return false;
                if (Math.Abs((proc.StartTime - startedAt).TotalSeconds) > 2) return false;
                string exe = null;
                try { exe = proc.MainModule.FileName; } catch { }
                if (string.IsNullOrEmpty(exe)) return false;
                return string.Equals(Path.GetFullPath(exe), Path.GetFullPath(EngineExe), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public void Stop()
        {
            try
            {
                if (owned && proc != null && Alive && IsOwnedProcess())
                {
                    AppLog.Info("停止引擎 pid=" + Pid);
                    try { proc.Kill(); } catch { }
                    try { proc.WaitForExit(3000); } catch { }
                }
            }
            catch (Exception e)
            {
                AppLog.Warn("停止引擎失败 " + AppLog.Describe(e));
            }
            finally
            {
                owned = false;
                proc = null;
                bannerPort = 0;
                preAlive = null;
                SaveState();
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }

    // ------------------------------------------------------------------ 单实例
    internal sealed class SingleInstance : IDisposable
    {
        readonly Mutex mutex;
        public bool IsFirst { get; private set; }

        public SingleInstance(string name)
        {
            bool first;
            mutex = new Mutex(true, name, out first);
            IsFirst = first;
        }

        public void Dispose()
        {
            try
            {
                if (IsFirst) mutex.ReleaseMutex();
            }
            catch { }
            try { mutex.Dispose(); } catch { }
        }
    }

    // ------------------------------------------------------------------ 托盘主程序
    internal sealed class TrayApp : ApplicationContext
    {
        readonly Options opt;
        readonly EngineManager eng;
        readonly NotifyIcon ni;
        readonly ContextMenuStrip menu;
        readonly ToolStripMenuItem miStatus;
        readonly ToolStripMenuItem miOpen;
        readonly ToolStripMenuItem miFolder;
        readonly ToolStripMenuItem miCopy;
        readonly ToolStripMenuItem miReadOnly;
        readonly ToolStripMenuItem miAutostart;
        readonly ToolStripMenuItem miLog;
        readonly ToolStripMenuItem miRestart;
        readonly ToolStripMenuItem miExit;
        readonly System.Windows.Forms.Timer tick;
        readonly System.Windows.Forms.Timer exitTimer;
        readonly EventWaitHandle activate;
        readonly Thread activateThread;

        volatile bool pendingOpen;
        DateTime cfgStamp;
        volatile bool exiting;
        int restartCount;
        DateTime restartWindowStart = DateTime.MinValue;
        StatusForm statusForm;

        public TrayApp(Options o, EventWaitHandle act)
        {
            opt = o;
            activate = act;
            eng = new EngineManager(o);
            cfgStamp = eng.Config.Stamp;

            miStatus = new ToolStripMenuItem("状态…");
            miOpen = new ToolStripMenuItem("打开网页");
            miFolder = new ToolStripMenuItem("打开共享文件夹");
            miCopy = new ToolStripMenuItem("复制本机地址");
            miReadOnly = new ToolStripMenuItem("只读模式（别人只能下载）");
            miAutostart = new ToolStripMenuItem("开机启动");
            miLog = new ToolStripMenuItem("查看日志");
            miRestart = new ToolStripMenuItem("重新启动服务");
            miExit = new ToolStripMenuItem("退出并停止共享");

            miStatus.Click += delegate { ShowStatus(); };
            miOpen.Click += delegate { OpenPage(false); };
            miFolder.Click += delegate { OpenFolder(); };
            miCopy.Click += delegate { CopyAddress(); };
            miReadOnly.Click += delegate { ToggleReadOnly(); };
            miAutostart.Click += delegate { ToggleAutostart(); };
            miLog.Click += delegate { OpenLogDir(); };
            miRestart.Click += delegate { RestartEngine(); };
            miExit.Click += delegate { ExitApp(); };

            menu = new ContextMenuStrip();
            menu.Items.Add(miStatus);
            menu.Items.Add(miOpen);
            menu.Items.Add(miFolder);
            menu.Items.Add(miCopy);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miReadOnly);
            menu.Items.Add(miAutostart);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miRestart);
            menu.Items.Add(miLog);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miExit);

            ni = new NotifyIcon();
            ni.Icon = AppIcon.Get();
            ni.Text = Const.AppName;
            ni.ContextMenuStrip = menu;
            ni.Visible = true;
            ni.DoubleClick += delegate { OpenPage(false); };
            ni.BalloonTipClicked += delegate { OpenPage(false); };

            tick = new System.Windows.Forms.Timer();
            tick.Interval = 2000;
            tick.Tick += delegate { OnTick(); };
            tick.Start();

            if (opt.ExitAfter > 0)
            {
                exitTimer = new System.Windows.Forms.Timer();
                exitTimer.Interval = Math.Max(1000, opt.ExitAfter * 1000);
                exitTimer.Tick += delegate { ExitApp(); };
                exitTimer.Start();
            }

            if (activate != null)
            {
                activateThread = new Thread(ActivateLoop);
                activateThread.IsBackground = true;
                activateThread.Start();
            }

            StartEngine();
        }

        // 第二个实例唤醒时只置一个标志，真正的动作在界面线程的 tick 里做
        void ActivateLoop()
        {
            try
            {
                while (!exiting)
                {
                    if (activate.WaitOne(400)) pendingOpen = true;
                }
            }
            catch { }
        }

        void StartEngine()
        {
            bool firstRun = !File.Exists(opt.ConfigFile);
            string err;
            if (!eng.Prepare(out err))
            {
                Fail("准备共享引擎失败", err);
                return;
            }
            if (!eng.Start(out err))
            {
                Fail("启动共享服务失败", err);
                return;
            }

            UpdateTray();
            Balloon(Const.AppName + " 已就绪", eng.LanAddress());
            if (firstRun && !opt.NoBrowser) OpenPage(true);
        }

        void Fail(string title, string detail)
        {
            AppLog.Error(title + ": " + (detail == null ? "" : detail));
            Balloon(title, "点「查看日志」看原因");
            if (opt.NoBrowser) return;      // 测试/无人值守时不要弹模态框卡住
            try
            {
                MessageBox.Show(title + "\r\n\r\n" + (detail == null ? "" : detail) +
                    "\r\n\r\n日志：" + AppLog.FilePath, Const.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }

        void UpdateTray()
        {
            EngineConfig cfg = eng.Config;
            string addr = eng.LanAddress();
            string text = Const.AppName + (addr.Length > 0 ? " · " + addr : " · 未就绪");
            if (cfg != null && cfg.ReadOnly) text += " · 只读";
            if (text.Length > 63) text = text.Substring(0, 63);
            ni.Text = text;
            miReadOnly.Checked = cfg != null && cfg.ReadOnly;
            miAutostart.Checked = Autostart.IsEnabled(opt);
            miOpen.Enabled = eng.Port > 0;
            miCopy.Enabled = eng.Port > 0;
        }

        void Balloon(string title, string text)
        {
            try
            {
                ni.ShowBalloonTip(4000, title, text == null ? "" : text, ToolTipIcon.Info);
            }
            catch { }
        }

        void OpenPage(bool local)
        {
            if (eng.Port <= 0)
            {
                Balloon("服务还没就绪", "稍等一会，或点「重新启动服务」");
                return;
            }
            string url = local ? eng.LocalAddress() : eng.LanAddress();
            if (!Browser.Open(url)) Balloon("打不开浏览器", "地址：" + url);
        }

        void OpenFolder()
        {
            EngineConfig cfg = eng.Config;
            string dir = (cfg != null && cfg.Root.Length > 0) ? cfg.Root : opt.CfgDir;
            try
            {
                if (Directory.Exists(dir))
                {
                    ProcessStartInfo psi = new ProcessStartInfo("explorer.exe", "\"" + dir + "\"");
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                }
                else
                {
                    Balloon("共享文件夹不存在", dir);
                }
            }
            catch (Exception e) { AppLog.Warn("打开目录失败 " + AppLog.Describe(e)); }
        }

        void CopyAddress()
        {
            try
            {
                string url = eng.LanAddress();
                if (url.Length == 0) { Balloon("服务还没就绪", "稍等一会"); return; }
                Clipboard.SetText(url);
                Balloon("已复制", url);
            }
            catch (Exception e) { AppLog.Warn("复制地址失败 " + AppLog.Describe(e)); }
        }

        void ToggleReadOnly()
        {
            EngineConfig cfg = eng.Config;
            if (cfg == null) return;
            bool want = !cfg.ReadOnly;
            try
            {
                cfg.ReadOnly = want;
                cfg.Save();
                cfgStamp = cfg.Stamp;
                AppLog.Info("只读模式 -> " + (want ? "开" : "关"));
                string err;
                if (!eng.Restart(out err))
                {
                    Fail("切换只读模式后重启服务失败", err);
                    return;
                }
                UpdateTray();
                Balloon(want ? "已开启只读模式" : "已关闭只读模式", "别人" + (want ? "只能下载" : "可以上传"));
            }
            catch (Exception e) { AppLog.Error("切换只读失败", e); }
        }

        void ToggleAutostart()
        {
            bool on = !Autostart.IsEnabled(opt);
            Autostart.Set(opt, on);
            UpdateTray();
            Balloon(on ? "已设为开机启动" : "已取消开机启动", on ? "登录后自动在托盘运行" : "");
        }

        void OpenLogDir()
        {
            try
            {
                Directory.CreateDirectory(AppLog.Dir);
                ProcessStartInfo psi = new ProcessStartInfo("explorer.exe", "\"" + AppLog.Dir + "\"");
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception e) { AppLog.Warn("打开日志目录失败 " + AppLog.Describe(e)); }
        }

        void RestartEngine()
        {
            if (eng.Owned)
            {
                string err;
                if (!eng.Restart(out err)) { Fail("重启服务失败", err); return; }
            }
            else
            {
                // 接管来的实例不归我们管，重新探活即可
                eng.Reprobe();
            }
            UpdateTray();
            Balloon("服务已就绪", eng.LanAddress());
        }

        void ShowStatus()
        {
            try
            {
                if (statusForm != null && !statusForm.IsDisposed)
                {
                    statusForm.Reload();
                    statusForm.Activate();
                    return;
                }
                statusForm = new StatusForm(opt, eng, this);
                statusForm.Show();
            }
            catch (Exception e) { AppLog.Warn("打开状态窗失败 " + AppLog.Describe(e)); }
        }

        public void OpenPageFromStatus() { OpenPage(false); }
        public void OpenFolderFromStatus() { OpenFolder(); }
        public void CopyFromStatus() { CopyAddress(); }

        void OnTick()
        {
            if (exiting) return;
            try
            {
                if (pendingOpen)
                {
                    pendingOpen = false;
                    AppLog.Info("第二个实例请求打开网页");
                    if (!opt.NoBrowser) OpenPage(false);
                }
                DateTime stamp = eng.Config.Stamp;
                if (stamp != cfgStamp)
                {
                    cfgStamp = stamp;
                    int p = eng.Reprobe();
                    AppLog.Info("配置变更，当前端口=" + p);
                    UpdateTray();
                }
                else if (eng.Owned && !eng.Alive)
                {
                    AppLog.Warn("引擎异常退出");
                    HandleCrash();
                }
                else if (eng.Port > 0 && !Http.RevAlive(eng.Port, 300))
                {
                    int p = eng.Reprobe();
                    if (p != eng.Port) UpdateTray();
                }
            }
            catch (Exception e) { AppLog.Warn("定时检查失败 " + AppLog.Describe(e)); }
        }

        void HandleCrash()
        {
            if (DateTime.Now - restartWindowStart > TimeSpan.FromMinutes(5))
            {
                restartWindowStart = DateTime.Now;
                restartCount = 0;
            }
            if (restartCount >= 3)
            {
                Balloon("共享服务已停止", "重启次数过多，请点「重新启动服务」或查看日志");
                return;
            }
            restartCount++;
            Balloon("共享服务异常退出", "正在自动重启（第 " + restartCount + " 次）");
            string err;
            if (!eng.Restart(out err)) { Fail("自动重启失败", err); return; }
            UpdateTray();
        }

        void ExitApp()
        {
            if (exiting) return;
            exiting = true;
            AppLog.Info("退出应用");
            try { tick.Stop(); } catch { }
            try { if (exitTimer != null) exitTimer.Stop(); } catch { }
            try { if (activate != null) activate.Close(); } catch { }
            try { eng.Stop(); } catch { }
            try { ni.Visible = false; ni.Dispose(); } catch { }
            try { if (statusForm != null && !statusForm.IsDisposed) statusForm.Close(); } catch { }
            ExitThread();
        }
    }

    // ------------------------------------------------------------------ 状态小窗
    internal sealed class StatusForm : Form
    {
        readonly Options opt;
        readonly EngineManager eng;
        readonly TrayApp owner;
        readonly Label lblState;
        readonly Label lblAddr;
        readonly Label lblPort;
        readonly Label lblRoot;
        readonly Label lblCfg;

        public StatusForm(Options o, EngineManager e, TrayApp t)
        {
            opt = o;
            eng = e;
            owner = t;

            AutoScaleMode = AutoScaleMode.Dpi;
            Text = Const.AppName + " · 状态";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 300);
            Icon = AppIcon.Get();

            lblState = MakeLabel(16, 16, 520, "状态：");
            lblAddr = MakeLabel(16, 52, 520, "地址：");
            lblPort = MakeLabel(16, 88, 520, "端口：");
            lblRoot = MakeLabel(16, 124, 520, "共享目录：");
            lblCfg = MakeLabel(16, 160, 520, "配置：");

            Button bOpen = MakeButton(16, 230, 120, "打开网页");
            bOpen.Click += delegate { owner.OpenPageFromStatus(); };
            Button bCopy = MakeButton(148, 230, 120, "复制地址");
            bCopy.Click += delegate { owner.CopyFromStatus(); };
            Button bFolder = MakeButton(280, 230, 120, "打开目录");
            bFolder.Click += delegate { owner.OpenFolderFromStatus(); };
            Button bClose = MakeButton(412, 230, 120, "关闭");
            bClose.Click += delegate { Close(); };

            Controls.Add(lblState);
            Controls.Add(lblAddr);
            Controls.Add(lblPort);
            Controls.Add(lblRoot);
            Controls.Add(lblCfg);
            Controls.Add(bOpen);
            Controls.Add(bCopy);
            Controls.Add(bFolder);
            Controls.Add(bClose);

            Reload();
        }

        static Label MakeLabel(int x, int y, int w, string text)
        {
            Label l = new Label();
            l.Left = x; l.Top = y; l.Width = w;
            l.Text = text;
            return l;
        }

        static Button MakeButton(int x, int y, int w, string text)
        {
            Button b = new Button();
            b.Left = x; b.Top = y; b.Width = w; b.Height = 30;
            b.Text = text;
            return b;
        }

        public void Reload()
        {
            try
            {
                string state = eng.Port > 0 ? "运行中" : "未就绪";
                if (eng.Owned) state += "（本应用启动）";
                else if (eng.Port > 0) state += "（接管已有实例）";
                lblState.Text = "状态：" + state;
                lblAddr.Text = "地址：" + eng.LanAddress();
                lblPort.Text = "端口：" + (eng.Port > 0 ? eng.Port.ToString(CultureInfo.InvariantCulture) : "-");
                EngineConfig cfg = eng.Config;
                lblRoot.Text = "共享目录：" + ((cfg != null && cfg.Root.Length > 0) ? cfg.Root : "（还没配置）");
                lblCfg.Text = "配置：" + opt.ConfigFile;
            }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
        }
    }

    // ------------------------------------------------------------------ 自检（无界面）
    internal sealed class SelfTest
    {
        public static int Run(Options opt)
        {
            Dictionary<string, object> r = new Dictionary<string, object>();
            int code = 0;
            EngineManager eng = null;
            try
            {
                r["appVersion"] = Const.AppVersion;
                r["embedded"] = false;
                r["portClosed"] = false;
                eng = new EngineManager(opt);
                string err;
                if (!eng.Prepare(out err)) throw new Exception("prepare: " + err);
                r["embedded"] = eng.Embedded;
                r["engineExe"] = eng.EngineExe;
                r["engineSha256"] = eng.EngineSha256;
                r["engineSize"] = eng.EngineSize;

                if (!eng.Start(out err)) throw new Exception("start: " + err);
                r["port"] = eng.Port;
                r["owned"] = eng.Owned;
                r["started"] = true;
                r["rev"] = Http.RevAlive(eng.Port, 1500);

                int st;
                string body;
                Http.TryGet(eng.Port, "/", 3000, out st, out body);
                r["rootStatus"] = st;
                r["rootIsSetup"] = st == 302;

                int after = opt.ExitAfter > 0 ? opt.ExitAfter : 2;
                Thread.Sleep(after * 1000);

                int p = eng.Port;
                eng.Stop();
                r["stopped"] = true;
                r["portClosed"] = !Http.RevAlive(p, 700);
                r["logFile"] = AppLog.FilePath;
                r["ok"] = true;
            }
            catch (Exception e)
            {
                r["ok"] = false;
                r["error"] = AppLog.Describe(e);
                AppLog.Error("自检失败", e);
                code = 1;
            }
            finally
            {
                if (eng != null) eng.Stop();
            }

            if (!string.IsNullOrEmpty(opt.SelftestOut))
            {
                try { Json.Save(opt.SelftestOut, r); }
                catch (Exception e) { AppLog.Error("写自检结果失败", e); code = 2; }
            }
            return code;
        }
    }

    // ------------------------------------------------------------------ 入口
    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Options opt = Options.Parse(args);

            if (opt.Help)
            {
                MessageBox.Show(
                    "局域网共享 " + Const.AppVersion + "\r\n\r\n" +
                    "用法：best-lan-share-app.exe [--tray]\r\n\r\n" +
                    "  --tray          静默启动（开机自启用，不自动打开浏览器）\r\n" +
                    "  --no-browser    不打开浏览器\r\n" +
                    "  --selftest      无界面自检（测试用）\r\n" +
                    "  --selftest-out  自检结果写入 JSON\r\n" +
                    "  --engine-exe    使用外部引擎（两文件模式）\r\n" +
                    "  --app-dir       状态/日志/缓存目录\r\n" +
                    "  --config-dir    引擎配置目录\r\n" +
                    "  --autostart-test 开机启动写测试注册表子键\r\n" +
                    "  --exit-after    N 秒后退出（测试用）",
                    Const.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            AppLog.Init(opt.LogDir);
            AppLog.Info("启动 v" + Const.AppVersion + " args=" + string.Join(" ", args));

            if (opt.AutostartOn) { Autostart.Set(opt, true); return 0; }
            if (opt.AutostartOff) { Autostart.Set(opt, false); return 0; }

            if (opt.Selftest) return SelfTest.Run(opt);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { AppLog.Error("界面线程异常", e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { AppLog.Error("未处理异常", e.ExceptionObject as Exception); };

            string baseName = "BestLanShareApp-" + HashUtil.Sha1Text(opt.CfgDir.ToLowerInvariant()).Substring(0, 12);
            using (SingleInstance guard = new SingleInstance("Local\\" + baseName))
            {
                if (!guard.IsFirst)
                {
                    AppLog.Info("已有实例在运行，通知它打开网页后退出");
                    SignalExisting("Local\\" + baseName + "-activate");
                    return 0;
                }

                bool created;
                EventWaitHandle activate = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\" + baseName + "-activate", out created);
                TrayApp ctx = new TrayApp(opt, activate);
                Application.Run(ctx);
                try { activate.Close(); } catch { }
            }
            AppLog.Info("已退出");
            return 0;
        }

        // 第二个实例：给已有实例发一个信号（它会打开网页），最多等 3 秒，避免刚启动时的竞态
        static void SignalExisting(string name)
        {
            for (int i = 0; i < 15; i++)
            {
                try
                {
                    using (EventWaitHandle h = EventWaitHandle.OpenExisting(name))
                    {
                        h.Set();
                        return;
                    }
                }
                catch { }
                Thread.Sleep(200);
            }
        }
    }
}

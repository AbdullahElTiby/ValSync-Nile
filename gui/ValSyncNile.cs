// VALSYNC Nile - setup app for the DPI bypass engines.
// The app only configures two Windows services (ValSync = GoodbyeDPI for websites, ValSync-Voice = zapret
// winws for UDP voice). The services run on their own, so the app can be closed or deleted after setup.
// Targets .NET Framework 4.x (C# 5) so it builds with the csc.exe that ships with Windows.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("VALSYNC Nile")]
[assembly: AssemblyDescription("Unblocks websites and game voice chat on Egyptian ISPs")]
[assembly: AssemblyCompany("VALSYNC")]
[assembly: AssemblyProduct("VALSYNC Nile")]
[assembly: AssemblyCopyright("Copyright © VALSYNC")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

namespace ValSyncNile
{
    static class Program
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            // GDI+ text rendering, needed for the embedded brand fonts.
            Application.SetCompatibleTextRenderingDefault(true);

            if (args.Length >= 2 && args[0] == "--selftest")
            {
                File.WriteAllText(args[1], Engine.SelfTest());
                return 0;
            }
            if (args.Length >= 3 && args[0] == "--preview")
                return MainForm.Preview(args[1], args[2], args.Length > 3 ? args[3] : "off");

            bool created;
            using (var mutex = new Mutex(true, "Global\\ValSyncNileSetup", out created))
            {
                if (!created)
                {
                    IntPtr hWnd = FindWindow(null, "VALSYNC Nile");
                    if (hWnd != IntPtr.Zero)
                    {
                        ShowWindow(hWnd, 9);
                        SetForegroundWindow(hWnd);
                    }
                    return 0;
                }
                Application.Run(new MainForm(false));
            }
            return 0;
        }
    }

    // ---------------------------------------------------------------- diagnostics log

    static class Log
    {
        static readonly object Sync = new object();
        const long MaxBytes = 256 * 1024;

        public static string FilePath { get { return Path.Combine(Engine.Dir, "valsync.log"); } }

        public static void Write(string message)
        {
            try
            {
                lock (Sync)
                {
                    Engine.EnsureOwnedDirectory(Engine.Dir);
                    string path = FilePath;
                    try
                    {
                        if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                        {
                            string old = path + ".old";
                            if (File.Exists(old)) File.Delete(old);
                            File.Move(path, old);
                        }
                    }
                    catch { }
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine);
                }
            }
            catch { }
        }

        public static void Error(string message)
        {
            Write("ERROR: " + message);
        }
    }

    // ---------------------------------------------------------------- engine: files, services, tests

    static class Engine
    {
        public const string Version = "1.2.0";
        public const string WebService = "ValSync";
        public const string VoiceService = "ValSync-Voice";
        public const int WebModes = 6;
        public const int WebOff = 7;

        static readonly string[] DriverNames = { "WinDivert", "WinDivert1.4", "WinDivert14" };

        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ValSync-Nile");
        public static string EngineDir { get { return Path.Combine(Dir, "engine"); } }
        public static bool Is64 { get { return Environment.Is64BitOperatingSystem; } }

        // Yandex DNS on a non-standard port: Egyptian ISPs cannot hijack it like port 53.
        const string Dns = "--dns-addr 77.88.8.8 --dns-port 1253 --dnsv6-addr 2a02:6b8::feed:0ff --dnsv6-port 1253";

        // Index = website mode (1-6). Same flags as profiles.cmd.
        static readonly string[] WebTemplates =
        {
            null,
            "-9 " + Dns,
            "-5 --set-ttl 5 " + Dns,
            "-9 --frag-by-sni --fake-gen 5 --fake-resend 2 " + Dns,
            "-5 --set-ttl 3 -q",
            "-1 -q " + Dns,
            "-9 --frag-by-sni " + Dns + " --blacklist \"{E}\\egypt-blacklist.txt\" --allow-no-sni",
        };
        // Modes tried by automatic detection, in order. 6 only covers listed sites, so it is not a candidate.
        public static readonly int[] DetectOrder = { 1, 2, 3, 4, 5 };

        // Index = voice mode (1 light, 2 full). Same flags as voice_profiles.cmd.
        static readonly string[] VoiceTemplates =
        {
            null,
            "--wf-raw-part=@\"{F}\\windivert_part.discord_media.txt\" --wf-raw-part=@\"{F}\\windivert_part.stun.txt\" " +
                "--filter-l7=discord,stun --dpi-desync=fake --dpi-desync-repeats=6",
            "--wf-udp=12000-65535 --wf-raw-part=@\"{F}\\windivert_part.discord_media.txt\" " +
                "--wf-raw-part=@\"{F}\\windivert_part.stun.txt\" --wf-raw-part=@\"{F}\\windivert_part.wireguard.txt\" " +
                "--filter-l7=discord,stun,wireguard --dpi-desync=fake --dpi-desync-repeats=6 --new " +
                "--filter-udp=12000-65535 --dpi-desync=fake --dpi-desync-any-protocol=1 --dpi-desync-cutoff=n3 --dpi-desync-repeats=6",
        };

        public static string WebExe { get { return Path.Combine(EngineDir, Is64 ? "x86_64" : "x86", "goodbyedpi.exe"); } }
        public static string VoiceExe { get { return Path.Combine(EngineDir, "voice", "winws.exe"); } }

        public static string WebArgs(int mode) { return WebTemplates[mode].Replace("{E}", EngineDir); }
        public static string VoiceArgs(int mode)
        {
            return VoiceTemplates[mode].Replace("{F}", Path.Combine(EngineDir, "voice", "windivert.filter"));
        }

        // ---- embedded engine files

        public static string BlacklistPath { get { return Path.Combine(EngineDir, "egypt-blacklist.txt"); } }

        static bool IsReparsePoint(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch { return true; }
        }

        static void CheckExistingDirectory(string path)
        {
            FileAttributes attrs;
            try { attrs = File.GetAttributes(path); }
            catch (Exception ex) { throw new IOException("Cannot inspect directory " + path + ": " + ex.Message, ex); }
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing to use reparse point directory: " + path);
            if ((attrs & FileAttributes.Directory) == 0)
                throw new IOException("Expected a directory: " + path);
        }

        static void ApplyAdministratorsAcl(string path)
        {
            var admin = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            security.AddAccessRule(new FileSystemAccessRule(admin, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            // Users may read (for logs/licenses) but cannot create or modify files.
            security.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(path, security);
        }

        static void EnsureDirectory(string path, bool harden)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) throw new IOException("Invalid directory path: " + path);
            string current = root;
            CheckExistingDirectory(current);
            string[] parts = full.Substring(root.Length).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                current = Path.Combine(current, part);
                if (Directory.Exists(current))
                {
                    CheckExistingDirectory(current);
                }
                else
                {
                    if (File.Exists(current))
                        throw new IOException("Expected a directory but found a file: " + current);
                    Directory.CreateDirectory(current);
                    CheckExistingDirectory(current);
                }
            }
            if (harden) ApplyAdministratorsAcl(full);
        }

        public static void EnsureOwnedDirectory(string path)
        {
            EnsureDirectory(path, true);
        }

        public static void PrepareDirectories()
        {
            EnsureOwnedDirectory(Dir);
            EnsureOwnedDirectory(EngineDir);
        }

        static bool IsBlacklistRel(string rel)
        {
            return string.Equals(rel, "engine\\egypt-blacklist.txt", StringComparison.OrdinalIgnoreCase);
        }

        static string StreamHash(Stream stream)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        static string ResourceHash(Assembly asm, string name)
        {
            using (Stream src = asm.GetManifestResourceStream(name))
            {
                if (src == null) throw new FileNotFoundException("Missing embedded resource: " + name);
                return StreamHash(src);
            }
        }

        static string FileHash(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return StreamHash(fs);
        }

        static void CheckOverwriteTarget(string target)
        {
            if (File.Exists(target) && IsReparsePoint(target))
                throw new IOException("Refusing to overwrite reparse point: " + target);
        }

        static void ExtractResource(Assembly asm, string name, string target)
        {
            string dir = Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(dir)) throw new IOException("Invalid target path: " + target);
            EnsureDirectory(dir, true);
            CheckOverwriteTarget(target);
            string temp = Path.Combine(dir, Path.GetFileName(target) + ".tmp-" + Guid.NewGuid().ToString("N"));
            try
            {
                string expected = ResourceHash(asm, name);
                using (Stream src = asm.GetManifestResourceStream(name))
                {
                    if (src == null) throw new FileNotFoundException("Missing embedded resource: " + name);
                    using (var dst = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        src.CopyTo(dst);
                        dst.Flush(true);
                    }
                }
                string actual = FileHash(temp);
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Extracted file hash mismatch: " + target);
                if (File.Exists(target))
                    File.Replace(temp, target, null);
                else
                    File.Move(temp, target);
                temp = null;
            }
            finally
            {
                if (temp != null)
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                }
            }
        }

        static void WriteTextAtomic(string path, string text)
        {
            string dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir)) throw new IOException("Invalid target path: " + path);
            EnsureDirectory(dir, true);
            CheckOverwriteTarget(path);
            string temp = Path.Combine(dir, Path.GetFileName(path) + ".tmp-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    writer.Write(text);
                    writer.Flush();
                    fs.Flush(true);
                }
                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
                temp = null;
            }
            finally
            {
                if (temp != null)
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                }
            }
        }

        public static string EnsureBlacklist()
        {
            PrepareDirectories();
            string target = BlacklistPath;
            if (File.Exists(target) && !IsReparsePoint(target) && new FileInfo(target).Length > 0)
                return target;
            ExtractResource(Assembly.GetExecutingAssembly(), "engine/egypt-blacklist.txt", target);
            Log.Write("Extracted default egypt-blacklist.txt");
            return target;
        }

        public static void Extract()
        {
            PrepareDirectories();
            var asm = Assembly.GetExecutingAssembly();
            string[] names = asm.GetManifestResourceNames().Where(n => n.StartsWith("engine/", StringComparison.Ordinal)).ToArray();
            string versionFile = Path.Combine(EngineDir, "version.txt");

            string installedVersion = null;
            try { if (File.Exists(versionFile)) installedVersion = File.ReadAllText(versionFile).Trim(); }
            catch { installedVersion = null; }
            bool needed = !string.Equals(installedVersion, Version, StringComparison.Ordinal);
            if (!needed)
            {
                foreach (string name in names)
                {
                    string rel = name.Replace('/', '\\');
                    string target = Path.Combine(Dir, rel);
                    if (IsBlacklistRel(rel))
                    {
                        if (!File.Exists(target) || IsReparsePoint(target) || new FileInfo(target).Length == 0)
                        {
                            needed = true;
                            break;
                        }
                        continue;
                    }
                    if (!File.Exists(target) || IsReparsePoint(target))
                    {
                        needed = true;
                        break;
                    }
                    if (!string.Equals(ResourceHash(asm, name), FileHash(target), StringComparison.OrdinalIgnoreCase))
                    {
                        Log.Write("Extracted file hash mismatch: " + rel);
                        needed = true;
                        break;
                    }
                }
            }
            if (!needed) return;

            // Running services lock their files; restart them only after a successful extraction.
            bool webWasRunning = IsRunning(WebService), voiceWasRunning = IsRunning(VoiceService);
            Log.Write("Extracting engine files (version " + Version + ", webRunning=" + webWasRunning + ", voiceRunning=" + voiceWasRunning + ")");
            Stop(VoiceService);
            Stop(WebService);
            // WinDivert 1.4 registers itself as WinDivert1.4; stop all known driver services before overwriting files.
            foreach (string driver in DriverNames) StopDriver(driver);

            bool extracted = false;
            try
            {
                foreach (string name in names)
                {
                    string rel = name.Replace('/', '\\');
                    string target = Path.Combine(Dir, rel);
                    // Keep a user-edited blocked-sites list across upgrades and re-extractions.
                    if (IsBlacklistRel(rel) && File.Exists(target) && !IsReparsePoint(target) && new FileInfo(target).Length > 0)
                        continue;
                    ExtractResource(asm, name, target);
                }
                WriteTextAtomic(versionFile, Version);
                extracted = true;
                Log.Write("Engine extraction complete");
            }
            catch (Exception ex)
            {
                Log.Error("Engine extraction failed: " + ex);
                throw;
            }
            finally
            {
                if (extracted)
                {
                    string restartError = null;
                    if (webWasRunning && !Start(WebService))
                        restartError = "ValSync service failed to restart after engine extraction";
                    if (voiceWasRunning && !Start(VoiceService))
                    {
                        if (restartError == null) restartError = "ValSync-Voice service failed to restart after engine extraction";
                        else restartError += "; ValSync-Voice service failed to restart after engine extraction";
                    }
                    if (restartError != null)
                    {
                        Log.Error("Engine restart failed: " + restartError);
                        throw new InvalidOperationException(restartError);
                    }
                }
            }
        }

        // ---- services (sc.exe, same commands as the .cmd scripts)

        sealed class ScResult
        {
            public int Code;
            public string Output;
        }

        static ScResult Sc(string arguments) { return Sc(arguments, false); }

        static ScResult Sc(string arguments, bool allowMissing)
        {
            var result = new ScResult();
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), arguments);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    Task<string> outTask = p.StandardOutput.ReadToEndAsync();
                    Task<string> errTask = p.StandardError.ReadToEndAsync();
                    p.WaitForExit();
                    string stdout = outTask.Result;
                    string stderr = errTask.Result;
                    result.Code = p.ExitCode;
                    result.Output = (stdout + Environment.NewLine + stderr).Trim();
                }
            }
            catch (Exception ex)
            {
                result.Code = -1;
                result.Output = ex.Message;
                Log.Write("sc.exe failed to run (" + arguments + "): " + ex.Message);
                return result;
            }
            if (result.Code != 0)
            {
                bool expected = allowMissing && (result.Code == 1060 || result.Code == 1062);
                if (!expected)
                    Log.Write("sc.exe " + arguments + " exited with " + result.Code + ": " + result.Output);
            }
            return result;
        }

        public static ServiceControllerStatus? Status(string name)
        {
            try
            {
                using (var sc = new ServiceController(name))
                    return sc.Status;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }

        public static bool Exists(string name) { return Status(name).HasValue; }
        public static bool IsRunning(string name) { return Status(name) == ServiceControllerStatus.Running; }

        public static string BinPath(string exe, string args)
        {
            // sc.exe takes binPath as one quoted argument, so every inner quote is escaped.
            return "\"" + ("\"" + exe + "\" " + args).Replace("\"", "\\\"") + "\"";
        }

        public static bool Install(string name, string display, string description, string exe, string args, bool autoStart, out string error)
        {
            error = null;
            string start = autoStart ? "auto" : "demand";
            var timer = Stopwatch.StartNew();
            while (true)
            {
                bool exists = Exists(name);
                ScResult r = exists
                    ? Sc("config " + name + " binPath= " + BinPath(exe, args) + " start= " + start)
                    : Sc("create " + name + " binPath= " + BinPath(exe, args) + " start= " + start + " DisplayName= \"" + display + "\"");
                if (r.Code == 0) break;
                if (r.Code == 1072 && timer.ElapsedMilliseconds < 3000)
                {
                    Log.Write("Service " + name + " is marked for deletion; retrying");
                    Thread.Sleep(300);
                    continue;
                }
                error = "sc.exe " + (exists ? "config " : "create ") + name + " failed (exit " + r.Code + "): " + r.Output;
                Log.Write("Install failed: " + error);
                return false;
            }

            ScResult desc = Sc("description " + name + " \"" + description + "\"");
            if (desc.Code != 0)
                Log.Write("Warning: could not set description for " + name + " (exit " + desc.Code + "): " + desc.Output);

            ScResult fail = Sc("failure " + name + " reset= 86400 actions= restart/5000/restart/5000/restart/5000");
            if (fail.Code != 0)
                Log.Write("Warning: could not configure crash recovery for " + name + " (exit " + fail.Code + ")");

            ScResult flag = Sc("failureflag " + name + " 1");
            if (flag.Code != 0)
                Log.Write("Warning: could not configure non-zero-exit failure recovery for " + name + " (exit " + flag.Code + ")");

            Log.Write("Installed service " + name + " (autostart=" + autoStart + ")");
            return true;
        }

        public static bool Start(string name)
        {
            if (Status(name) == null)
            {
                Log.Write("Start " + name + " skipped: service does not exist");
                return false;
            }
            ScResult r = Sc("start " + name);
            Log.Write("Start " + name + " (sc exit " + r.Code + ")");
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 10000)
            {
                ServiceControllerStatus? s = Status(name);
                if (s == ServiceControllerStatus.Running)
                {
                    Log.Write("Service " + name + " running");
                    return true;
                }
                if (s == null)
                {
                    Log.Write("Service " + name + " disappeared while starting");
                    return false;
                }
                // Exited right away: usually the antivirus removed or blocked the WinDivert driver.
                if (s == ServiceControllerStatus.Stopped && timer.ElapsedMilliseconds > 1500)
                {
                    Log.Write("Service " + name + " stopped immediately after start");
                    return false;
                }
                Thread.Sleep(200);
            }
            Log.Write("Service " + name + " did not start within timeout");
            return false;
        }

        public static void Stop(string name)
        {
            if (!Exists(name)) return;
            Log.Write("Stopping service " + name);
            Sc("stop " + name, true);
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 10000)
            {
                ServiceControllerStatus? s = Status(name);
                if (s == null || s == ServiceControllerStatus.Stopped)
                {
                    Log.Write("Service " + name + " stopped");
                    return;
                }
                Thread.Sleep(200);
            }
            Log.Write("Service " + name + " stop timed out");
        }

        static void StopDriver(string driver)
        {
            Log.Write("Stopping driver " + driver);
            Sc("stop " + driver, true);
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 5000)
            {
                ServiceControllerStatus? s = Status(driver);
                if (s == null || s == ServiceControllerStatus.Stopped) break;
                Thread.Sleep(150);
            }
        }

        public static bool Remove(string name)
        {
            Stop(name);
            if (!Exists(name)) return true;
            var timer = Stopwatch.StartNew();
            while (true)
            {
                ScResult r = Sc("delete " + name, true);
                Log.Write("Delete service " + name + " (sc exit " + r.Code + ")");
                if (r.Code == 0 || r.Code == 1060 || r.Code == 1062) return true;
                if (r.Code == 1072 && timer.ElapsedMilliseconds < 3000)
                {
                    Log.Write("Service " + name + " is marked for deletion; retrying");
                    Thread.Sleep(300);
                    continue;
                }
                Log.Error("Failed to delete service " + name + " (exit " + r.Code + "): " + r.Output);
                return false;
            }
        }

        public static void SetAutoStart(string name, bool autoStart)
        {
            if (Exists(name)) Sc("config " + name + " start= " + (autoStart ? "auto" : "demand"));
        }

        public static bool RemoveDrivers()
        {
            bool ok = true;
            foreach (string driver in DriverNames)
            {
                StopDriver(driver);
                ScResult r = Sc("delete " + driver, true);
                Log.Write("Delete driver " + driver + " (sc exit " + r.Code + ")");
                if (r.Code != 0 && r.Code != 1060 && r.Code != 1062)
                {
                    Log.Error("Failed to delete driver " + driver + " (exit " + r.Code + "): " + r.Output);
                    ok = false;
                }
            }
            return ok;
        }

        // ---- connection test against sites Egyptian ISPs block

        public static readonly string[] TestUrls = { "https://www.madamasr.com/", "https://www.aljazeera.net/", "https://www.hrw.org/" };
        static readonly string[] OnlineUrls = { "https://www.google.com/generate_204", "https://1.1.1.1/" };

        static Engine()
        {
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
            catch (NotSupportedException) { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
            // Every mode test must resolve and connect again from scratch.
            ServicePointManager.DnsRefreshTimeout = 0;
        }

        [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
        static extern bool DnsFlushResolverCache();

        public static void FlushDns()
        {
            try { DnsFlushResolverCache(); } catch { }
        }

        static int WaitProbes(Task<bool>[] probes, CancellationToken ct)
        {
            while (true)
            {
                if (ct.IsCancellationRequested) return -1;
                if (Task.WaitAll(probes, 100)) break;
            }
            if (ct.IsCancellationRequested) return -1;
            return 0;
        }

        public static bool Online(CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return false;
            Task<bool>[] probes = OnlineUrls.Select(u => Task.Run(() => Probe(u, 5000, ct))).ToArray();
            if (WaitProbes(probes, ct) < 0) return false;
            bool ok = probes.Any(t => t.Result);
            Log.Write("Internet connectivity probe: " + (ok ? "online" : "offline"));
            return ok;
        }

        // Number of test sites that answered. Any HTTP answer (even 403) means the block was bypassed.
        // Returns -1 when cancelled.
        public static int Reachable()
        {
            return Reachable(CancellationToken.None);
        }

        public static int Reachable(CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return -1;
            Task<bool>[] probes = TestUrls.Select(u => Task.Run(() =>
            {
                bool ok = Probe(u, 8000, ct);
                if (!ct.IsCancellationRequested)
                    Log.Write("Probe " + u + ": " + (ok ? "reachable" : "blocked"));
                return ok;
            })).ToArray();
            if (WaitProbes(probes, ct) < 0) return -1;
            return probes.Count(t => t.Result);
        }

        static bool Probe(string url, int timeoutMs, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return false;
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Timeout = timeoutMs;
                request.ReadWriteTimeout = timeoutMs;
                request.KeepAlive = false;
                request.AllowAutoRedirect = false;
                request.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36";
                using (ct.Register(delegate
                {
                    try { request.Abort(); } catch { }
                }))
                using (request.GetResponse()) return true;
            }
            catch (WebException e)
            {
                if (ct.IsCancellationRequested) return false;
                if (e.Response == null) return false;
                e.Response.Close();
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string FetchLatestRelease()
        {
            return FetchLatestRelease(CancellationToken.None);
        }

        public static string FetchLatestRelease(CancellationToken ct)
        {
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            var request = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/AbdullahElTiby/ValSync-Nile/releases/latest");
            request.UserAgent = "VALSYNC-Nile/" + Version;
            request.Accept = "application/vnd.github+json";
            request.Timeout = 10000;
            request.ReadWriteTimeout = 10000;
            request.KeepAlive = false;
            using (ct.Register(delegate { try { request.Abort(); } catch { } }))
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return reader.ReadToEnd();
        }

        public static string SelfTest()
        {
            var lines = new List<string>();
            for (int m = 1; m <= WebModes; m++) lines.Add("web " + m + ": " + BinPath(WebExe, WebArgs(m)));
            for (int v = 1; v <= 2; v++) lines.Add("voice " + v + ": " + BinPath(VoiceExe, VoiceArgs(v)));
            lines.Add("resources: " + string.Join(", ", Assembly.GetExecutingAssembly().GetManifestResourceNames()));
            return string.Join(Environment.NewLine, lines);
        }
    }

    // ---------------------------------------------------------------- settings

    class Settings
    {
        public int Web;          // 0 = automatic, 1-6 = fixed mode, 7 = off (voice only)
        public int Detected;     // mode found by automatic detection, 0 = not yet
        public int Voice = 2;    // 0 off, 1 light, 2 full
        public bool AutoStart = true;
        public string Lang;
        public bool Existed;

        static string FilePath { get { return Path.Combine(Engine.Dir, "settings.ini"); } }

        public static Settings Load()
        {
            var s = new Settings();
            s.Lang = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? "ar" : "en";
            try
            {
                string[] lines = File.ReadAllLines(FilePath);
                s.Existed = true;
                foreach (string line in lines)
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                    int n;
                    int.TryParse(value, out n);
                    if (key == "web") s.Web = Math.Max(0, Math.Min(Engine.WebOff, n));
                    else if (key == "detected") s.Detected = Math.Max(0, Math.Min(Engine.WebModes, n));
                    else if (key == "voice") s.Voice = Math.Max(0, Math.Min(2, n));
                    else if (key == "autostart") s.AutoStart = n != 0;
                    else if (key == "lang" && (value == "en" || value == "ar")) s.Lang = value;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            try
            {
                Engine.EnsureOwnedDirectory(Engine.Dir);
                File.WriteAllLines(FilePath, new[]
                {
                    "web=" + Web, "detected=" + Detected, "voice=" + Voice,
                    "autostart=" + (AutoStart ? 1 : 0), "lang=" + Lang,
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }
    }

    // ---------------------------------------------------------------- strings (English / Arabic)

    static class L
    {
        public static string Lang = "en";
        public static bool Rtl { get { return Lang == "ar"; } }

        static readonly Dictionary<string, string[]> S = new Dictionary<string, string[]>
        {
            { "subtitle", new[] { "Unblock websites & game voice chat in Egypt", "افتح المواقع المحجوبة وصوت الألعاب في مصر" } },
            { "lang", new[] { "عربي", "English" } },
            { "off", new[] { "DISCONNECTED", "غير متصل" } },
            { "on", new[] { "CONNECTED", "متصل" } },
            { "busy", new[] { "WORKING", "جاري العمل" } },
            { "orb_off", new[] { "OFF", "إيقاف" } },
            { "orb_on", new[] { "ON", "تشغيل" } },
            { "connect", new[] { "CONNECT", "اتصال" } },
            { "disconnect", new[] { "DISCONNECT", "قطع الاتصال" } },
            { "cancel", new[] { "CANCEL", "إلغاء" } },
            { "detail_off", new[] { "Press Connect. Setup takes about a minute the first time.", "اضغط اتصال. أول مرة بتاخد حوالي دقيقة." } },
            { "detail_none", new[] { "Choose Websites or Game Voice Chat to connect.", "اختر المواقع أو صوت الألعاب للاتصال." } },
            { "detail_web_on", new[] { "Websites: mode {0}", "المواقع: الوضع {0}" } },
            { "detail_web_off", new[] { "Websites: Off", "المواقع: متوقف" } },
            { "detail_voice_on", new[] { "Voice: {0}", "الصوت: {0}" } },
            { "detail_voice_off", new[] { "Voice: Off", "الصوت: متوقف" } },
            { "redetect", new[] { "Find best settings again", "ابحث عن أفضل إعدادات مرة تانية" } },
            { "websites", new[] { "WEBSITES", "المواقع" } },
            { "editlist", new[] { "Edit list", "تعديل القائمة" } },
            { "voice", new[] { "GAME VOICE CHAT", "صوت الألعاب والمكالمات" } },
            { "web0", new[] { "Automatic — finds what works on your ISP", "تلقائي — يختار الأنسب لشبكتك" } },
            { "web1", new[] { "Mode 1 · Recommended", "الوضع 1 · موصى به" } },
            { "web2", new[] { "Mode 2 · Fixed TTL", "الوضع 2 · TTL ثابت" } },
            { "web3", new[] { "Mode 3 · Aggressive", "الوضع 3 · قوي" } },
            { "web4", new[] { "Mode 4 · No DNS change", "الوضع 4 · بدون تغيير DNS" } },
            { "web5", new[] { "Mode 5 · Compatible (old routers)", "الوضع 5 · متوافق (راوترات قديمة)" } },
            { "web6", new[] { "Mode 6 · Blocked sites list only", "الوضع 6 · قائمة المواقع المحجوبة فقط" } },
            { "web7", new[] { "Off — voice only", "إيقاف — صوت فقط" } },
            { "voice0", new[] { "Off", "إيقاف" } },
            { "voice1", new[] { "Light", "خفيف" } },
            { "voice2", new[] { "Full", "كامل" } },
            { "vhint0", new[] { "Voice bypass is off.", "تخطي الصوت متوقف." } },
            { "vhint1", new[] { "Discord voice, WhatsApp & Telegram calls.", "صوت ديسكورد ومكالمات واتساب وتليجرام." } },
            { "vhint2", new[] { "Adds Valorant and all other game voice chat.", "يضيف فالورانت وكل صوت الألعاب التانية." } },
            { "vhint32", new[] { "Voice bypass needs 64-bit Windows.", "تخطي الصوت محتاج ويندوز 64 بت." } },
            { "autostart", new[] { "Start automatically with Windows", "التشغيل تلقائياً مع الويندوز" } },
            { "note_off", new[] { "VALSYNC Nile runs in the background. After setup you can close this window.", "VALSYNC Nile بيشتغل في الخلفية. بعد الإعداد تقدر تقفل النافذة دي." } },
            { "note_on", new[] { "Done! You can close this window. Restart your game or Discord once so voice goes through.", "تمام! تقدر تقفل النافذة دي. اقفل اللعبة أو ديسكورد وافتحهم تاني مرة واحدة عشان الصوت يشتغل." } },
            { "uninstall", new[] { "Uninstall", "إزالة" } },
            { "logs", new[] { "Logs", "السجل" } },
            { "update_name", new[] { "Check for updates", "التحقق من التحديثات" } },
            { "update_uptodate", new[] { "You have the latest version (v{0}).", "لديك أحدث إصدار (v{0})." } },
            { "update_available", new[] {
                "A newer version {0} is available (you have v{1}).\n\nOpen the download page?",
                "يوجد إصدار أحدث {0} (لديك v{1}).\n\nهل تريد فتح صفحة التحميل؟" } },
            { "update_error", new[] { "Couldn't check for updates right now.", "تعذر التحقق من التحديثات الآن." } },
            { "preparing", new[] { "Preparing…", "جاري التجهيز…" } },
            { "checking", new[] { "Checking your connection…", "جاري فحص الاتصال…" } },
            { "testing", new[] { "Testing mode {0} of {1}…", "جاري تجربة الوضع {0} من {1}…" } },
            { "connecting", new[] { "Connecting…", "جاري الاتصال…" } },
            { "disconnecting", new[] { "Disconnecting…", "جاري قطع الاتصال…" } },
            { "closebusy", new[] { "VALSYNC Nile is still working. Please wait a moment.", "VALSYNC Nile ما زال يعمل. انتظر لحظة من فضلك." } },
            { "nointernet", new[] {
                "No internet connection.\n\nConnect to the internet and try again.",
                "لا يوجد اتصال بالإنترنت.\n\nاتصل بالإنترنت وحاول مرة أخرى." } },
            { "noprofile", new[] {
                "No mode fully opened the test sites, so VALSYNC Nile connected with the recommended mode.\n\nIf blocked sites still don't open, pick another mode under Websites. If a site still fails to load, disable QUIC in your browser (for example chrome://flags/#enable-quic) and try again.",
                "مفيش وضع فتح مواقع الاختبار بالكامل، فـ VALSYNC Nile اتصل بالوضع الموصى به.\n\nلو المواقع المحجوبة لسه مش بتفتح، اختار وضع تاني من المواقع. ولو موقع لسه مش بيفتح، عطّل QUIC في المتصفح (مثلاً chrome://flags/#enable-quic) وجرب تاني." } },
            { "startfail", new[] {
                "VALSYNC Nile couldn't start. Your antivirus may have blocked or deleted its network driver (WinDivert).\n\nAdd VALSYNC Nile to your antivirus exclusions and press Connect again.",
                "VALSYNC Nile مقدرش يشتغل. ممكن برنامج الحماية يكون منع أو مسح الدرايفر بتاعه (WinDivert).\n\nضيف VALSYNC Nile للاستثناءات في برنامج الحماية واضغط اتصال تاني." } },
            { "voice_fail", new[] {
                "Websites are working, but game voice chat failed to start. Your antivirus may have blocked its network driver (WinDivert).\n\nAdd VALSYNC Nile to your antivirus exclusions and try again.",
                "المواقع شغالة، لكن صوت الألعاب فشل في التشغيل. ممكن برنامج الحماية يكون منع الدرايفر بتاعه (WinDivert).\n\nضيف VALSYNC Nile للاستثناءات في برنامج الحماية وجرب تاني." } },
            { "web_fail", new[] {
                "Game voice chat is working, but websites failed to start. Your antivirus may have blocked its network driver (WinDivert).\n\nAdd VALSYNC Nile to your antivirus exclusions and try again.",
                "صوت الألعاب شغال، لكن المواقع فشلت في التشغيل. ممكن برنامج الحماية يكون منع الدرايفر بتاعه (WinDivert).\n\nضيف VALSYNC Nile للاستثناءات في برنامج الحماية وجرب تاني." } },
            { "uninstall_confirm", new[] {
                "Remove VALSYNC Nile from this PC? This stops it and deletes its services and files.",
                "عايز تشيل VALSYNC Nile من الجهاز؟ ده هيوقفه ويمسح الخدمات والملفات بتاعته." } },
            { "uninstalled", new[] {
                "VALSYNC Nile was removed. You can now delete VALSYNC-Nile.exe.",
                "تم إزالة VALSYNC Nile. تقدر دلوقتي تمسح VALSYNC-Nile.exe." } },
            { "uninstall_incomplete", new[] {
                "VALSYNC Nile could not be completely removed.\n\n{0}\n\nClose any programs that may be using its files and try again.",
                "تعذرت إزالة VALSYNC Nile بالكامل.\n\n{0}\n\nاقفل البرامج اللي ممكن تكون بتستخدم ملفاته وجرب تاني." } },
            { "disconnect_failed", new[] {
                "Some services could not be removed. Please try again.",
                "تعذرت إزالة بعض الخدمات. جرب تاني." } },
            { "web_remove_fail", new[] {
                "Websites are off, but the ValSync service could not be removed.\n\nClose any programs that may be using it and try again.",
                "المواقع متوقفة، لكن خدمة ValSync مقدرتش تتشال.\n\nاقفل أي برامج ممكن تكون بتستخدمها وجرب تاني." } },
            { "voice_remove_fail", new[] {
                "Game Voice Chat is off, but the ValSync-Voice service could not be removed.\n\nClose any programs that may be using it and try again.",
                "صوت الألعاب متوقف، لكن خدمة ValSync-Voice مقدرتش تتشال.\n\nاقفل أي برامج ممكن تكون بتستخدمها وجرب تاني." } },
            { "remove_fail", new[] {
                "Some VALSYNC Nile services could not be removed.\n\nClose any programs that may be using them and try again.",
                "تعذرت إزالة بعض خدمات VALSYNC Nile.\n\nاقفل أي برامج ممكن تكون بتستخدمها وجرب تاني." } },
            { "error", new[] { "Something went wrong:\n\n{0}", "حصلت مشكلة:\n\n{0}" } },
        };

        public static string T(string key) { return S[key][Rtl ? 1 : 0]; }
    }

    // ---------------------------------------------------------------- brand: colors, fonts, shapes

    static class Brand
    {
        public static readonly float DpiScale = SystemDpi() / 96f;
        static float SystemDpi() { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX; }
        public static float Scale(float v) { return v * DpiScale; }
        public static int Px(int v) { return (int)Math.Round(v * DpiScale); }

        public static readonly Color Bg = ColorTranslator.FromHtml("#0A141E");
        public static readonly Color Surface = ColorTranslator.FromHtml("#17202B");
        public static readonly Color Elevated = ColorTranslator.FromHtml("#212B35");
        public static readonly Color Red = ColorTranslator.FromHtml("#FF525D");
        public static readonly Color RedDeep = ColorTranslator.FromHtml("#E0313D");
        public static readonly Color Cyan = ColorTranslator.FromHtml("#00EAB8");
        public static readonly Color Gold = ColorTranslator.FromHtml("#EAC33D");
        public static readonly Color Text = ColorTranslator.FromHtml("#D9E3F2");
        public static readonly Color TextDim = ColorTranslator.FromHtml("#8C9AAD");
        public static readonly Color Line = ColorTranslator.FromHtml("#2A3542");

        static PrivateFontCollection fonts;
        static FontFamily display, ui, uiStrong;

        public static void LoadFonts()
        {
            fonts = new PrivateFontCollection();
            var asm = Assembly.GetExecutingAssembly();
            foreach (string name in new[] { "font/display.ttf", "font/ui.ttf", "font/ui-strong.ttf" })
            {
                using (Stream s = asm.GetManifestResourceStream(name))
                {
                    if (s == null) continue;
                    byte[] data = new byte[s.Length];
                    s.Read(data, 0, data.Length);
                    // AddMemoryFont keeps a pointer, so the copy is never freed.
                    IntPtr mem = Marshal.AllocCoTaskMem(data.Length);
                    Marshal.Copy(data, 0, mem, data.Length);
                    fonts.AddMemoryFont(mem, data.Length);
                }
            }
            foreach (FontFamily f in fonts.Families)
            {
                if (f.Name.StartsWith("Big Shoulders")) display = f;
                else if (f.Name.Contains("SemiBold")) uiStrong = f;
                else if (f.Name.StartsWith("Barlow")) ui = f;
            }
        }

        // The brand fonts have no Arabic glyphs, so Arabic always uses Segoe UI.
        // GDI+ sizes in points already scale with the screen DPI; do not multiply by DpiScale here.
        public static Font Display(float size)
        {
            if (L.Rtl || display == null) return new Font("Segoe UI", size * 0.8f, FontStyle.Bold);
            return new Font(display, size, FontStyle.Bold);
        }

        public static Font Ui(float size)
        {
            if (L.Rtl || ui == null) return new Font("Segoe UI", size * 0.85f);
            return new Font(ui, size, FontStyle.Regular);
        }

        public static Font UiStrong(float size)
        {
            if (L.Rtl || (uiStrong == null && ui == null)) return new Font("Segoe UI Semibold", size * 0.85f);
            return uiStrong != null ? new Font(uiStrong, size, FontStyle.Regular) : new Font(ui, size, FontStyle.Bold);
        }

        public static Image Logo()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("img/logo.png"))
            {
                if (s == null) return null;
                using (var tmp = new Bitmap(s))
                    return new Bitmap(tmp);
            }
        }

        // Valorant-style rectangle with two cut corners.
        public static GraphicsPath Chamfer(RectangleF r, float cut)
        {
            var p = new GraphicsPath();
            p.AddPolygon(new[]
            {
                new PointF(r.Left + cut, r.Top), new PointF(r.Right, r.Top),
                new PointF(r.Right, r.Bottom - cut), new PointF(r.Right - cut, r.Bottom),
                new PointF(r.Left, r.Bottom), new PointF(r.Left, r.Top + cut),
            });
            return p;
        }

        public static PointF[] Hexagon(float cx, float cy, float radius, float rotation)
        {
            var points = new PointF[6];
            for (int i = 0; i < 6; i++)
            {
                double a = Math.PI / 180 * (60 * i - 90 + rotation);
                points[i] = new PointF(cx + (float)(radius * Math.Cos(a)), cy + (float)(radius * Math.Sin(a)));
            }
            return points;
        }

        public static StringFormat Centered()
        {
            var f = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            if (L.Rtl) f.FormatFlags |= StringFormatFlags.DirectionRightToLeft;
            return f;
        }

        public static void Quality(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        public static void DrawFocus(Graphics g, RectangleF r)
        {
            using (var p = new Pen(Gold, Math.Max(1f, Scale(1.5f))))
            {
                p.DashStyle = DashStyle.Dot;
                g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height);
            }
        }
    }

    // ---------------------------------------------------------------- custom controls

    class BrandControl : Control
    {
        public BrandControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Space || k == Keys.Enter || k == Keys.Left || k == Keys.Right) return true;
            return base.IsInputKey(keyData);
        }
    }

    // Hexagon status indicator (the VALSYNC mark is built from hexagons).
    class StatusOrb : BrandControl
    {
        public enum State { Off, On, Busy }
        State state;
        float spin;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 30 };
        public string Caption = "";

        public StatusOrb()
        {
            timer.Tick += delegate { spin = (spin + 4) % 360; Invalidate(); };
        }

        public State Current
        {
            get { return state; }
            set { state = value; timer.Enabled = value == State.Busy; Invalidate(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Brand.Quality(g);
            float cx = Width / 2f, cy = Height / 2f, r = Math.Min(Width, Height) / 2f - Brand.Scale(6f);
            Color accent = state == State.On ? Brand.Cyan : state == State.Busy ? Brand.Gold : Brand.Line;

            if (state == State.On)
            {
                // Soft glow rings.
                for (int i = 3; i >= 1; i--)
                    using (var glow = new Pen(Color.FromArgb(18 * i, accent), Brand.Scale(10 - 2 * i)))
                        g.DrawPolygon(glow, Brand.Hexagon(cx, cy, r - Brand.Scale(2f) + i * Brand.Scale(2f), 0));
            }

            float outerWidth = Math.Max(1f, Brand.Scale(3f));
            using (var outer = new Pen(accent, outerWidth))
            {
                if (state == State.Busy)
                {
                    // Two opposite edges light up and rotate.
                    PointF[] hex = Brand.Hexagon(cx, cy, r, 0);
                    using (var dim = new Pen(Brand.Line, outerWidth)) g.DrawPolygon(dim, hex);
                    int edge = (int)(spin / 60) % 6;
                    g.DrawLine(outer, hex[edge], hex[(edge + 1) % 6]);
                    g.DrawLine(outer, hex[(edge + 3) % 6], hex[(edge + 4) % 6]);
                }
                else
                {
                    g.DrawPolygon(outer, Brand.Hexagon(cx, cy, r, 0));
                }
            }

            using (var fill = new SolidBrush(state == State.On ? Color.FromArgb(40, Brand.Cyan) : Brand.Surface))
                g.FillPolygon(fill, Brand.Hexagon(cx, cy, r * 0.74f, 0));
            using (var inner = new Pen(Color.FromArgb(state == State.Off ? 255 : 160, state == State.Off ? Brand.Elevated : accent), Math.Max(1f, Brand.Scale(2f))))
                g.DrawPolygon(inner, Brand.Hexagon(cx, cy, r * 0.74f, 0));

            using (Font f = Brand.Display(26))
            using (var b = new SolidBrush(state == State.Off ? Brand.TextDim : accent))
            using (StringFormat sf = Brand.Centered())
                g.DrawString(Caption, f, b, new RectangleF(0, 0, Width, Height), sf);
        }
    }

    class HudButton : BrandControl
    {
        public bool Outlined;
        public float FontSize = 19;
        bool hover;

        public HudButton()
        {
            AccessibleRole = AccessibleRole.PushButton;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled) return;
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Brand.Quality(g);
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            using (GraphicsPath path = Brand.Chamfer(r, Brand.Scale(12f)))
            {
                Color text;
                if (!Enabled)
                {
                    using (var b = new SolidBrush(Brand.Elevated)) g.FillPath(b, path);
                    text = Brand.TextDim;
                }
                else if (Outlined)
                {
                    using (var b = new SolidBrush(hover ? Color.FromArgb(30, Brand.Red) : Brand.Bg)) g.FillPath(b, path);
                    using (var p = new Pen(Brand.Red, Math.Max(1f, Brand.Scale(2f)))) g.DrawPath(p, path);
                    text = Brand.Red;
                }
                else
                {
                    using (var b = new SolidBrush(hover ? Brand.Red : Brand.RedDeep)) g.FillPath(b, path);
                    text = Color.White;
                }
                using (Font f = Brand.Display(FontSize))
                using (var b = new SolidBrush(text))
                using (StringFormat sf = Brand.Centered())
                    g.DrawString(Text, f, b, r, sf);
                if (Focused && ShowFocusCues)
                {
                    var fr = new RectangleF(4, 4, Width - 9, Height - 9);
                    if (fr.Width > 2 && fr.Height > 2)
                        using (GraphicsPath fp = Brand.Chamfer(fr, Brand.Scale(9f)))
                        using (var p = new Pen(Brand.Gold, Math.Max(1f, Brand.Scale(1.5f))))
                        {
                            p.DashStyle = DashStyle.Dot;
                            g.DrawPath(p, fp);
                        }
                }
            }
        }

        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    }

    class Segmented : BrandControl
    {
        public string[] Items = new string[0];
        int selected;
        int hover = -1;
        public event EventHandler SelectedChanged;

        public Segmented()
        {
            AccessibleRole = AccessibleRole.Grouping;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }

        public int Selected
        {
            get { return selected; }
            set { selected = value; Invalidate(); }
        }

        int IndexAt(int x)
        {
            if (Items.Length == 0) return -1;
            int i = Math.Max(0, Math.Min(Items.Length - 1, x * Items.Length / Math.Max(1, Width)));
            return L.Rtl ? Items.Length - 1 - i : i;
        }

        protected override void OnMouseMove(MouseEventArgs e) { int h = IndexAt(e.X); if (h != hover) { hover = h; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (!Enabled) return;
            int i = IndexAt(e.X);
            if (i < 0 || i == selected) return;
            Selected = i;
            if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
        }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled || Items.Length == 0) return;
            int delta = 0;
            if (e.KeyCode == Keys.Right) delta = L.Rtl ? -1 : 1;
            else if (e.KeyCode == Keys.Left) delta = L.Rtl ? 1 : -1;
            if (delta == 0) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            int next = Math.Max(0, Math.Min(Items.Length - 1, selected + delta));
            if (next == selected) return;
            Selected = next;
            if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Brand.Quality(g);
            float w = (Width - 1f) / Math.Max(1, Items.Length);
            using (var bg = new SolidBrush(Brand.Bg)) g.FillRectangle(bg, 0, 0, Width - 1, Height - 1);
            using (var border = new Pen(Brand.Line, Math.Max(1f, Brand.Scale(1f)))) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            float gap = Brand.Scale(3f);
            for (int i = 0; i < Items.Length; i++)
            {
                int slot = L.Rtl ? Items.Length - 1 - i : i;
                var r = new RectangleF(slot * w + gap, gap, w - gap * 2, Height - Brand.Scale(7f));
                bool sel = i == selected;
                if (sel)
                    using (var b = new SolidBrush(Enabled ? Brand.Red : Brand.Elevated)) g.FillRectangle(b, r);
                else if (i == hover && Enabled)
                    using (var b = new SolidBrush(Brand.Elevated)) g.FillRectangle(b, r);
                using (Font f = Brand.UiStrong(12))
                using (var b = new SolidBrush(sel && Enabled ? Color.White : Brand.TextDim))
                using (StringFormat sf = Brand.Centered())
                    g.DrawString(L.Rtl ? Items[i] : Items[i].ToUpperInvariant(), f, b, r, sf);
            }
            if (Focused && ShowFocusCues)
                Brand.DrawFocus(g, new RectangleF(2, 2, Width - 5, Height - 5));
        }
    }

    class Toggle : BrandControl
    {
        bool on;
        public event EventHandler CheckedChanged;

        public Toggle()
        {
            AccessibleRole = AccessibleRole.CheckButton;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }

        public bool Checked
        {
            get { return on; }
            set { on = value; Invalidate(); }
        }

        void ToggleState()
        {
            Checked = !on;
            if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (!Enabled) return;
            ToggleState();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled) return;
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                ToggleState();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Brand.Quality(g);
            float pad = Brand.Scale(1f);
            float h = Height - pad * 2, w = Width - pad * 2;
            using (var track = new GraphicsPath())
            {
                track.AddArc(pad, pad, h, h, 90, 180);
                track.AddArc(w - h + pad, pad, h, h, 270, 180);
                track.CloseFigure();
                using (var b = new SolidBrush(on ? Color.FromArgb(70, Brand.Cyan) : Brand.Bg)) g.FillPath(b, track);
                using (var p = new Pen(on ? Brand.Cyan : Brand.Line, Math.Max(1f, Brand.Scale(1.5f)))) g.DrawPath(p, track);
            }
            // Knob moves toward the reading direction's end when on.
            bool right = on != L.Rtl;
            float knob = Math.Max(1f, h - Brand.Scale(8f));
            float x = right ? w - knob - Brand.Scale(3f) : Brand.Scale(5f);
            float y = Brand.Scale(5f);
            using (var b = new SolidBrush(on ? Brand.Cyan : Brand.TextDim)) g.FillEllipse(b, x, y, knob, knob);
            if (Focused && ShowFocusCues)
                Brand.DrawFocus(g, new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f));
        }
    }

    // Dark, owner-drawn drop-down.
    class BrandCombo : ComboBox
    {
        public BrandCombo()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            FlatStyle = FlatStyle.Flat;
            BackColor = Brand.Bg;
            ForeColor = Brand.Text;
            ItemHeight = Brand.Px(26);
            Cursor = Cursors.Hand;
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool hot = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using (var b = new SolidBrush(hot ? Brand.Elevated : Brand.Bg)) e.Graphics.FillRectangle(b, e.Bounds);
            int accentW = Brand.Px(3);
            if (hot) using (var accent = new SolidBrush(Brand.Red))
                e.Graphics.FillRectangle(accent, L.Rtl ? e.Bounds.Right - accentW : e.Bounds.Left, e.Bounds.Top, accentW, e.Bounds.Height);
            Brand.Quality(e.Graphics);
            using (var sf = new StringFormat { LineAlignment = StringAlignment.Center })
            {
                if (L.Rtl) sf.FormatFlags |= StringFormatFlags.DirectionRightToLeft;
                int pad = Brand.Px(10);
                var r = new RectangleF(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - pad * 2, e.Bounds.Height);
                using (Font f = Brand.Ui(13))
                using (var t = new SolidBrush(Enabled ? Brand.Text : Brand.TextDim))
                    e.Graphics.DrawString(Items[e.Index].ToString(), f, t, r, sf);
            }
        }
    }

    class LinkText : BrandControl
    {
        public Color Ink = Brand.Cyan;
        public float FontSize = 11;
        public bool Underline = true;
        public StringAlignment Align = StringAlignment.Center;
        public bool Clickable = true;

        public LinkText()
        {
            AccessibleRole = AccessibleRole.Link;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }

        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Clickable || !Enabled) return;
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Brand.Quality(e.Graphics);
            using (Font baseFont = Brand.UiStrong(FontSize))
            using (Font f = Underline ? new Font(baseFont, baseFont.Style | FontStyle.Underline) : (Font)baseFont.Clone())
            using (var b = new SolidBrush(Enabled ? Ink : Brand.Line))
            using (StringFormat sf = Brand.Centered())
            {
                sf.Alignment = Align;
                e.Graphics.DrawString(Text, f, b, new RectangleF(0, 0, Width, Height), sf);
            }
            if (Clickable && Focused && ShowFocusCues)
                Brand.DrawFocus(e.Graphics, new RectangleF(1, 1, Width - 3, Height - 3));
        }
    }

    // Plain painted text (labels with brand fonts and RTL support).
    class TextLine : LinkText
    {
        public TextLine()
        {
            AccessibleRole = AccessibleRole.StaticText;
            Cursor = Cursors.Default;
            Underline = false;
            Ink = Brand.TextDim;
            Clickable = false;
            TabStop = false;
            SetStyle(ControlStyles.Selectable, false);
        }
        public bool Strong = true;
        public bool Display;

        protected override void OnPaint(PaintEventArgs e)
        {
            Brand.Quality(e.Graphics);
            using (Font f = Display ? Brand.Display(FontSize) : Strong ? Brand.UiStrong(FontSize) : Brand.Ui(FontSize))
            using (var b = new SolidBrush(Ink))
            using (StringFormat sf = Brand.Centered())
            {
                sf.Alignment = Align;
                e.Graphics.DrawString(Text, f, b, new RectangleF(0, 0, Width, Height), sf);
            }
        }
    }

    class Card : Panel
    {
        public Card()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Brand.Surface;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Brand.Quality(e.Graphics);
            using (var p = new Pen(Brand.Line, Math.Max(1f, Brand.Scale(1f)))) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            // Red tick at the top corner, like the VALSYNC HUD panels.
            int tickW = Brand.Px(40), tickH = Math.Max(1, Brand.Px(3));
            using (var b = new SolidBrush(Brand.Red))
                e.Graphics.FillRectangle(b, L.Rtl ? Width - tickW : 0, 0, tickW, tickH);
        }
    }

    // ---------------------------------------------------------------- main window

    class MainForm : Form
    {
        class ApplyResult
        {
            public bool WebOk = true;
            public bool VoiceOk = true;
            public bool WebRemovalFailed;
            public bool VoiceRemovalFailed;
            public string ErrorDetail = "";
        }

        readonly bool preview;
        Settings settings;
        bool busy, connected;
        bool webRunning, voiceRunning;
        bool detecting;
        bool closeAfterWork;
        bool checkingUpdate;
        bool autoStartUpdating;
        CancellationTokenSource cts;
        CancellationTokenSource updateCts;

        readonly Image logo;
        readonly TextLine title = new TextLine { Display = true, FontSize = 26, Ink = Color.White };
        readonly TextLine subtitle = new TextLine { FontSize = 11, Strong = false };
        readonly HudButton langButton = new HudButton { Outlined = true, FontSize = 13 };
        readonly StatusOrb orb = new StatusOrb();
        readonly TextLine status = new TextLine { Display = true, FontSize = 20 };
        readonly TextLine detail = new TextLine { FontSize = 11, Strong = false };
        readonly HudButton connectButton = new HudButton();
        readonly LinkText redetect = new LinkText { FontSize = 10.5f };
        readonly Card card = new Card();
        readonly TextLine websitesLabel = new TextLine { FontSize = 10.5f, Ink = Brand.TextDim };
        readonly LinkText editList = new LinkText { FontSize = 10, Ink = Brand.Cyan };
        readonly BrandCombo webCombo = new BrandCombo();
        readonly TextLine voiceLabel = new TextLine { FontSize = 10.5f, Ink = Brand.TextDim };
        readonly Segmented voiceSeg = new Segmented();
        readonly TextLine voiceHint = new TextLine { FontSize = 10.5f, Strong = false };
        readonly Toggle autoStart = new Toggle();
        readonly TextLine autoStartLabel = new TextLine { FontSize = 12, Ink = Brand.Text };
        readonly TextLine note = new TextLine { FontSize = 10.5f, Strong = false };
        readonly LinkText uninstall = new LinkText { FontSize = 10, Ink = Brand.TextDim };
        readonly LinkText logsLink = new LinkText { FontSize = 10, Ink = Brand.TextDim };
        readonly LinkText version = new LinkText { FontSize = 10, Ink = Brand.TextDim, Underline = false };

        public MainForm(bool preview)
        {
            this.preview = preview;
            Brand.LoadFonts();
            settings = preview ? new Settings { Lang = "en" } : Settings.Load();
            if (!preview && !settings.Existed)
            {
                bool web = Engine.IsRunning(Engine.WebService);
                bool voice = Engine.IsRunning(Engine.VoiceService);
                Log.Write("Startup probe (no settings.ini): ValSync=" + web + ", ValSync-Voice=" + voice);
                if (voice && !web)
                {
                    settings.Web = Engine.WebOff;
                    if (settings.Voice == 0) settings.Voice = 2;
                }
                else if (web && !voice)
                {
                    settings.Voice = 0;
                    if (settings.Web == Engine.WebOff) settings.Web = 0;
                }
                else if (web && voice)
                {
                    if (settings.Voice == 0) settings.Voice = 2;
                    if (settings.Web == Engine.WebOff) settings.Web = 0;
                }
                settings.Save();
                settings.Existed = true;
            }
            L.Lang = settings.Lang;
            logo = Brand.Logo();

            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            Text = "VALSYNC Nile";
            ClientSize = new Size(Px(440), Px(700));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Brand.Bg;
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Controls.AddRange(new Control[] { title, subtitle, langButton, orb, status, detail, connectButton, redetect, card, note, uninstall, logsLink, version });
            card.Controls.AddRange(new Control[] { websitesLabel, editList, webCombo, voiceLabel, voiceSeg, voiceHint, autoStart, autoStartLabel });
            version.Text = "v" + Engine.Version;

            langButton.Click += delegate { settings.Lang = L.Rtl ? "en" : "ar"; L.Lang = settings.Lang; settings.Save(); ApplyLanguage(); };
            connectButton.Click += OnConnectClick;
            redetect.Click += OnRedetectClick;
            webCombo.SelectionChangeCommitted += OnSettingChanged;
            voiceSeg.SelectedChanged += OnSettingChanged;
            autoStart.CheckedChanged += OnAutoStartChanged;
            uninstall.Click += OnUninstallClick;
            editList.Click += OnEditListClick;
            logsLink.Click += OnLogsClick;
            version.Click += OnVersionClick;

            ApplyLanguage();
            ResumeLayout(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (logo != null) logo.Dispose();
                if (cts != null)
                {
                    try { cts.Cancel(); } catch { }
                    cts.Dispose();
                    cts = null;
                }
                if (updateCts != null)
                {
                    try { updateCts.Cancel(); } catch { }
                }
            }
            base.Dispose(disposing);
        }

        bool CanShowUi()
        {
            return !IsDisposed && !Disposing && IsHandleCreated;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Dark title bar on Windows 10 20H1+ and 11 (ignored elsewhere).
            try { int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (preview) return;
            SetBusy(L.T("preparing"));
            try
            {
                await Task.Run(() => Engine.Extract());
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
            busy = false;
            RefreshState();
            if (closeAfterWork)
            {
                closeAfterWork = false;
                Close();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            if (busy)
            {
                if (detecting && cts != null)
                {
                    Log.Write("Close requested during detection; cancelling detection");
                    try { cts.Cancel(); } catch { }
                    closeAfterWork = true;
                    e.Cancel = true;
                    return;
                }
                Log.Write("Close blocked while operation in progress");
                e.Cancel = true;
                if (e.CloseReason == CloseReason.UserClosing)
                    Message(L.T("closebusy"), MessageBoxIcon.Information);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Brand.Quality(g);
            // Blueprint grid + header band.
            using (var grid = new Pen(Color.FromArgb(10, Brand.Cyan)))
            {
                int step = Math.Max(1, Px(22));
                for (int x = 0; x < ClientSize.Width; x += step) g.DrawLine(grid, x, 0, x, ClientSize.Height);
                for (int y = 0; y < ClientSize.Height; y += step) g.DrawLine(grid, 0, y, ClientSize.Width, y);
            }
            int header = Px(84);
            using (var band = new SolidBrush(Color.FromArgb(235, Brand.Surface))) g.FillRectangle(band, 0, 0, ClientSize.Width, header);
            using (var red = new SolidBrush(Brand.Red)) g.FillRectangle(red, 0, header - Px(2), ClientSize.Width, Px(2));
            if (logo != null)
            {
                int s = Px(44), x = L.Rtl ? ClientSize.Width - Px(20) - s : Px(20);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(logo, x, Px(20), s, s);
            }
        }

        static int Px(int v) { return Brand.Px(v); }

        // Positions are in 96-DPI units inside a container of the given width; mirrored for Arabic.
        Rectangle At(int x, int y, int w, int h, int containerWidth)
        {
            int px = L.Rtl ? containerWidth - x - w : x;
            return new Rectangle(Px(px), Px(y), Px(w), Px(h));
        }

        void Place(Control c, int x, int y, int w, int h, int containerWidth) { c.Bounds = At(x, y, w, h, containerWidth); }

        void ApplyLanguage()
        {
            RightToLeft = L.Rtl ? RightToLeft.Yes : RightToLeft.No;
            const int W = 440, CW = 400;

            Place(title, 76, 14, 260, 36, W);
            Place(subtitle, 78, 50, 270, 22, W);
            Place(langButton, 340, 26, 82, 32, W);
            title.Align = subtitle.Align = StringAlignment.Near;
            title.Text = L.Rtl ? "VALSYNC Nile" : "VALSYNC  NILE";
            subtitle.Text = L.T("subtitle");
            langButton.Text = L.T("lang");

            Place(orb, 140, 100, 160, 160, W);
            Place(status, 0, 266, W, 32, W);
            Place(detail, 20, 298, 400, 24, W);
            Place(connectButton, 70, 330, 300, 56, W);
            Place(redetect, 70, 392, 300, 24, W);

            Place(card, 20, 426, CW, 206, W);
            Place(websitesLabel, 16, 14, 250, 20, CW);
            Place(editList, 270, 14, 114, 20, CW);
            Place(webCombo, 16, 36, 368, 30, CW);
            Place(voiceLabel, 16, 78, 368, 20, CW);
            Place(voiceSeg, 16, 100, 368, 36, CW);
            Place(voiceHint, 16, 138, 368, 20, CW);
            Place(autoStart, 16, 170, 46, 24, CW);
            Place(autoStartLabel, 70, 170, 314, 24, CW);
            websitesLabel.Align = voiceLabel.Align = voiceHint.Align = autoStartLabel.Align = StringAlignment.Near;
            editList.Align = StringAlignment.Far;
            websitesLabel.Text = L.T("websites");
            editList.Text = L.T("editlist");
            voiceLabel.Text = L.T("voice");
            autoStartLabel.Text = L.T("autostart");

            Place(note, 20, 640, 400, 34, W);
            Place(uninstall, 20, 674, 110, 20, W);
            Place(logsLink, 150, 674, 110, 20, W);
            Place(version, 300, 674, 120, 20, W);
            uninstall.Align = StringAlignment.Near;
            logsLink.Align = StringAlignment.Center;
            version.Align = StringAlignment.Far;
            uninstall.Text = L.T("uninstall");
            logsLink.Text = L.T("logs");
            version.Text = "v" + Engine.Version;
            redetect.Text = L.T("redetect");

            AccessibleName = "VALSYNC Nile";
            langButton.AccessibleName = L.T("lang");
            redetect.AccessibleName = L.T("redetect");
            uninstall.AccessibleName = L.T("uninstall");
            logsLink.AccessibleName = L.T("logs");
            editList.AccessibleName = L.T("editlist");
            version.AccessibleName = L.T("update_name");
            webCombo.AccessibleName = L.T("websites");
            voiceSeg.AccessibleName = L.T("voice");
            autoStart.AccessibleName = L.T("autostart");

            webCombo.RightToLeft = RightToLeft;
            webCombo.Items.Clear();
            for (int i = 0; i <= Engine.WebOff; i++) webCombo.Items.Add(L.T("web" + i));
            webCombo.SelectedIndex = Math.Max(0, Math.Min(Engine.WebOff, settings.Web));
            voiceSeg.Items = new[] { L.T("voice0"), L.T("voice1"), L.T("voice2") };
            voiceSeg.Selected = Engine.Is64 ? settings.Voice : 0;
            voiceSeg.Enabled = Engine.Is64;
            autoStart.Checked = settings.AutoStart;

            RefreshState();
            Invalidate(true);
        }

        bool HasBypassSelected()
        {
            if (settings.Web != Engine.WebOff) return true;
            return Engine.Is64 && settings.Voice > 0;
        }

        void RefreshState()
        {
            if (busy) return;
            if (preview)
            {
                connected = false;
                webRunning = false;
                voiceRunning = false;
                ShowState(StatusOrb.State.Off, null);
                return;
            }
            webRunning = Engine.IsRunning(Engine.WebService);
            voiceRunning = Engine.IsRunning(Engine.VoiceService);
            connected = webRunning || voiceRunning;
            ShowState(connected ? StatusOrb.State.On : StatusOrb.State.Off, null);
        }

        void ShowState(StatusOrb.State state, string busyText)
        {
            orb.Current = state;
            orb.Caption = L.T(state == StatusOrb.State.On ? "orb_on" : "orb_off");
            if (state == StatusOrb.State.Busy) orb.Caption = "";
            status.Text = L.T(state == StatusOrb.State.On ? "on" : state == StatusOrb.State.Busy ? "busy" : "off");
            status.Ink = state == StatusOrb.State.On ? Brand.Cyan : state == StatusOrb.State.Busy ? Brand.Gold : Brand.TextDim;
            orb.AccessibleName = status.Text;

            if (state == StatusOrb.State.Busy)
            {
                detail.Text = busyText;
            }
            else if (state == StatusOrb.State.On)
            {
                bool webOn = preview ? settings.Web != Engine.WebOff : webRunning;
                bool voiceOn = preview ? (Engine.Is64 && settings.Voice > 0) : voiceRunning;
                int mode = settings.Web == 0 ? settings.Detected : settings.Web;
                if (mode <= 0 || mode > Engine.WebModes) mode = 1;
                string webText = webOn
                    ? string.Format(L.T("detail_web_on"), mode)
                    : L.T("detail_web_off");
                int voiceMode = settings.Voice > 0 ? settings.Voice : 2;
                if (voiceMode > 2) voiceMode = 2;
                string voiceText = voiceOn
                    ? string.Format(L.T("detail_voice_on"), L.T("voice" + voiceMode))
                    : L.T("detail_voice_off");
                detail.Text = webText + "   ·   " + voiceText;
            }
            else
            {
                detail.Text = HasBypassSelected() ? L.T("detail_off") : L.T("detail_none");
            }

            bool idle = state != StatusOrb.State.Busy;
            if (state == StatusOrb.State.Busy && detecting)
            {
                connectButton.Enabled = true;
                connectButton.Outlined = true;
                connectButton.Text = L.T("cancel");
            }
            else
            {
                connectButton.Enabled = idle && (state == StatusOrb.State.On || HasBypassSelected());
                connectButton.Outlined = state == StatusOrb.State.On;
                connectButton.Text = L.T(state == StatusOrb.State.On ? "disconnect" : "connect");
            }
            connectButton.AccessibleName = connectButton.Text;
            redetect.Visible = settings.Web == 0 && settings.Detected != 0;
            redetect.Enabled = idle;
            webCombo.Enabled = idle;
            voiceSeg.Enabled = idle && Engine.Is64;
            autoStart.Enabled = idle;
            uninstall.Enabled = idle;
            langButton.Enabled = idle;
            logsLink.Enabled = idle;
            version.Enabled = idle;
            editList.Enabled = idle;
            editList.Visible = settings.Web == Engine.WebModes;
            voiceHint.Text = Engine.Is64 ? L.T("vhint" + voiceSeg.Selected) : L.T("vhint32");
            note.Text = L.T(state == StatusOrb.State.On ? "note_on" : "note_off");
            status.Invalidate();
            connectButton.Invalidate();
        }

        void SetBusy(string text)
        {
            busy = true;
            ShowState(StatusOrb.State.Busy, text);
        }

        // Runs on a worker thread; progress text is marshalled back to the UI.
        void Progress(string text)
        {
            if (InvokeRequired) BeginInvoke(new Action(() => ShowState(StatusOrb.State.Busy, text)));
            else ShowState(StatusOrb.State.Busy, text);
        }

        // ---- actions

        async void OnConnectClick(object sender, EventArgs e)
        {
            if (detecting)
            {
                if (cts != null)
                {
                    Log.Write("Detection cancelled by user");
                    try { cts.Cancel(); } catch { }
                }
                return;
            }
            if (busy) return;
            if (connected)
            {
                SetBusy(L.T("disconnecting"));
                bool disconnected = await RunSafe(() =>
                {
                    bool voiceOk = Engine.Remove(Engine.VoiceService);
                    bool webOk = Engine.Remove(Engine.WebService);
                    return voiceOk && webOk;
                });
                Done();
                if (!disconnected && CanShowUi())
                    Message(L.T("disconnect_failed"), MessageBoxIcon.Warning);
                return;
            }
            if (!HasBypassSelected())
            {
                ShowState(StatusOrb.State.Off, null);
                return;
            }
            await ConnectAsync(false);
        }

        async void OnRedetectClick(object sender, EventArgs e)
        {
            if (busy) return;
            await ConnectAsync(true);
        }

        async void OnSettingChanged(object sender, EventArgs e)
        {
            int oldWeb = settings.Web, oldVoice = settings.Voice;
            settings.Web = Math.Max(0, Math.Min(Engine.WebOff, webCombo.SelectedIndex));
            settings.Voice = Math.Max(0, Math.Min(2, voiceSeg.Selected));
            bool webChanged = settings.Web != oldWeb;
            bool voiceChanged = settings.Voice != oldVoice;
            settings.Save();
            voiceHint.Text = Engine.Is64 ? L.T("vhint" + settings.Voice) : L.T("vhint32");
            editList.Visible = settings.Web == Engine.WebModes;

            if (!connected || busy)
            {
                ShowState(connected ? StatusOrb.State.On : StatusOrb.State.Off, null);
                return;
            }
            if (!webChanged && !voiceChanged)
            {
                ShowState(StatusOrb.State.On, null);
                return;
            }
            if (webChanged && settings.Web == 0 && settings.Detected == 0)
            {
                await ConnectAsync(false);
                return;
            }

            int mode = settings.Web == 0 ? settings.Detected : settings.Web;
            if (mode <= 0) mode = 1;
            int voice = Engine.Is64 ? settings.Voice : 0;
            bool webShouldRun = settings.Web != Engine.WebOff;
            bool voiceShouldRun = voice > 0;
            bool webActually = Engine.IsRunning(Engine.WebService);
            bool voiceActually = Engine.IsRunning(Engine.VoiceService);

            bool skipWeb = !webChanged;
            bool skipVoice = !voiceChanged;
            if (voiceChanged && !webChanged)
            {
                // Only touch ValSync if it should be running and isn't, or shouldn't be running and is.
                skipWeb = !((webShouldRun && !webActually) || (!webShouldRun && webActually));
            }
            if (webChanged && !voiceChanged)
            {
                // Don't restart a voice service whose mode didn't change.
                skipVoice = !(voiceShouldRun && !voiceActually);
                if (!voiceShouldRun && Engine.Exists(Engine.VoiceService)) skipVoice = false;
            }

            SetBusy(L.T("connecting"));
            ApplyResult result = await ApplySafe(mode, voice, settings.AutoStart, skipWeb, skipVoice);
            Done();
            ReportApplyResult(result, !skipWeb, !skipVoice);
        }

        async void OnAutoStartChanged(object sender, EventArgs e)
        {
            if (autoStartUpdating)
            {
                autoStart.Checked = settings.AutoStart;
                return;
            }
            settings.AutoStart = autoStart.Checked;
            settings.Save();
            bool auto = settings.AutoStart;
            autoStartUpdating = true;
            try
            {
                await Task.Run(() =>
                {
                    Engine.SetAutoStart(Engine.WebService, auto);
                    Engine.SetAutoStart(Engine.VoiceService, auto);
                });
            }
            catch (Exception ex)
            {
                Log.Error("Auto-start update failed: " + ex);
                if (CanShowUi())
                    Message(string.Format(L.T("error"), ex.Message), MessageBoxIcon.Error);
            }
            finally
            {
                autoStartUpdating = false;
            }
        }

        async Task ConnectAsync(bool forceDetect)
        {
            if (!connected && !HasBypassSelected())
            {
                ShowState(StatusOrb.State.Off, null);
                return;
            }
            SetBusy(L.T("connecting"));
            bool finished = false;
            try
            {
                int mode = settings.Web;
                if (mode == 0)
                {
                    if (forceDetect || settings.Detected == 0)
                    {
                        detecting = true;
                        cts = new CancellationTokenSource();
                        CancellationToken token = cts.Token;
                        ShowState(StatusOrb.State.Busy, L.T("checking"));
                        Log.Write("Automatic detection started");
                        int found = -1;
                        try
                        {
                            try
                            {
                                found = await Task.Run(() => Detect(token));
                            }
                            catch (Exception ex)
                            {
                                Log.Write("Detect error: " + ex.Message);
                                found = -1;
                            }
                        }
                        finally
                        {
                            detecting = false;
                            if (cts != null)
                            {
                                try { cts.Dispose(); } catch { }
                                cts = null;
                            }
                        }
                        if (found == -3)
                        {
                            Done();
                            finished = true;
                            return;
                        }
                        if (found == -2)
                        {
                            Done();
                            finished = true;
                            if (CanShowUi()) Message(L.T("nointernet"), MessageBoxIcon.Warning);
                            return;
                        }
                        if (found < 0)
                        {
                            Done();
                            finished = true;
                            if (CanShowUi()) Message(L.T("startfail"), MessageBoxIcon.Warning);
                            return;
                        }
                        if (found == 0)
                        {
                            found = 1;
                            if (CanShowUi()) Message(L.T("noprofile"), MessageBoxIcon.Information);
                        }
                        settings.Detected = found;
                        settings.Save();
                        Log.Write("Automatic detection selected mode " + found);
                    }
                    mode = settings.Detected;
                }

                int voice = Engine.Is64 ? settings.Voice : 0;
                bool auto = settings.AutoStart;
                Progress(L.T("connecting"));
                ApplyResult result = await ApplySafe(mode, voice, auto, false, false);
                Done();
                finished = true;
                ReportApplyResult(result, true, true);
            }
            catch (Exception ex)
            {
                Log.Error("Connect failed: " + ex);
                if (!finished)
                {
                    Done();
                    finished = true;
                }
                if (CanShowUi())
                    Message(string.Format(L.T("error"), ex.Message), MessageBoxIcon.Error);
            }
            finally
            {
                if (!finished) Done();
            }
        }

        void RestoreAfterDetect(bool webExisted, bool webWasRunning, int webMode,
                                bool voiceExisted, bool voiceWasRunning, int voiceMode, bool auto)
        {
            try
            {
                if (webExisted)
                {
                    string err;
                    if (Engine.Install(Engine.WebService, "VALSYNC Nile", "VALSYNC Nile: unblocks websites in Egypt (mode " + webMode + ").",
                                       Engine.WebExe, Engine.WebArgs(webMode), auto, out err))
                    {
                        Engine.Stop(Engine.WebService);
                        if (webWasRunning && !Engine.Start(Engine.WebService))
                            Log.Error("Detect restore: ValSync service failed to start");
                    }
                    else
                    {
                        Log.Error("Detect restore: could not reinstall ValSync: " + err);
                    }
                }
                else if (!Engine.Remove(Engine.WebService))
                {
                    Log.Error("Detect restore: could not remove temporary ValSync service");
                }

                if (voiceExisted)
                {
                    string err;
                    if (Engine.Install(Engine.VoiceService, "VALSYNC Nile Voice", "VALSYNC Nile: unblocks game voice chat and calls in Egypt.",
                                       Engine.VoiceExe, Engine.VoiceArgs(voiceMode), auto, out err))
                    {
                        Engine.Stop(Engine.VoiceService);
                        if (voiceWasRunning && !Engine.Start(Engine.VoiceService))
                            Log.Error("Detect restore: ValSync-Voice service failed to start");
                    }
                    else
                    {
                        Log.Error("Detect restore: could not reinstall ValSync-Voice: " + err);
                    }
                }
                else if (!Engine.Remove(Engine.VoiceService))
                {
                    Log.Error("Detect restore: could not remove ValSync-Voice service");
                }
                Log.Write("Detect stopped early; restored services (webExisted=" + webExisted + ", webWasRunning=" + webWasRunning +
                          ", voiceExisted=" + voiceExisted + ", voiceWasRunning=" + voiceWasRunning + ")");
            }
            catch (Exception ex)
            {
                Log.Error("Detect restore failed: " + ex);
            }
        }

        // Returns the first mode that opens every test site, 0 if none did,
        // -1 if the engine never started, -2 if offline, -3 if cancelled.
        int Detect(CancellationToken ct)
        {
            Progress(L.T("checking"));
            if (ct.IsCancellationRequested) return -3;
            if (!Engine.Online(ct))
            {
                if (ct.IsCancellationRequested) return -3;
                Log.Write("Detection aborted: no internet connection");
                return -2;
            }
            if (ct.IsCancellationRequested) return -3;

            // Capture the complete prior service state before mutating anything.
            bool webExisted = Engine.Exists(Engine.WebService);
            bool webWasRunning = webExisted && Engine.IsRunning(Engine.WebService);
            bool voiceExisted = Engine.Exists(Engine.VoiceService);
            bool voiceWasRunning = voiceExisted && Engine.IsRunning(Engine.VoiceService);
            int restoreWebMode = settings.Web;
            if (restoreWebMode <= 0 || restoreWebMode > Engine.WebModes)
                restoreWebMode = settings.Detected > 0 && settings.Detected <= Engine.WebModes ? settings.Detected : 1;
            int restoreVoiceMode = settings.Voice > 0 ? settings.Voice : 2;
            if (restoreVoiceMode > 2) restoreVoiceMode = 2;
            bool auto = settings.AutoStart;

            bool succeeded = false;
            try
            {
                if (ct.IsCancellationRequested) return -3;
                Engine.Remove(Engine.VoiceService);
                if (ct.IsCancellationRequested) return -3;
                Engine.Stop(Engine.WebService);
                if (ct.IsCancellationRequested) return -3;
                Engine.FlushDns();

                int total = Engine.TestUrls.Length;
                int direct = Engine.Reachable(ct);
                if (ct.IsCancellationRequested || direct < 0) return -3;
                Log.Write("Direct probe score " + direct + "/" + total);
                if (direct == total)
                {
                    succeeded = true;
                    return 1; // nothing blocked here, keep the recommended mode
                }

                int best = 0, bestScore = direct, started = 0;
                for (int i = 0; i < Engine.DetectOrder.Length; i++)
                {
                    if (ct.IsCancellationRequested) return -3;
                    int mode = Engine.DetectOrder[i];
                    Progress(string.Format(L.T("testing"), i + 1, Engine.DetectOrder.Length));
                    string err;
                    if (!Engine.Install(Engine.WebService, "VALSYNC Nile", "VALSYNC Nile website unblocking (testing)",
                                        Engine.WebExe, Engine.WebArgs(mode), false, out err))
                    {
                        if (ct.IsCancellationRequested) return -3;
                        continue;
                    }
                    if (ct.IsCancellationRequested) return -3;
                    int score = -1;
                    try
                    {
                        if (!Engine.Start(Engine.WebService))
                        {
                            if (ct.IsCancellationRequested) return -3;
                            continue;
                        }
                        started++;
                        if (ct.IsCancellationRequested) return -3;
                        if (ct.WaitHandle.WaitOne(800)) return -3;
                        Engine.FlushDns();
                        score = Engine.Reachable(ct);
                    }
                    finally
                    {
                        Engine.Stop(Engine.WebService);
                    }
                    if (ct.IsCancellationRequested || score < 0) return -3;
                    Log.Write("Mode " + mode + " score " + score + "/" + total);
                    if (score > bestScore) { best = mode; bestScore = score; }
                    if (score == total) break;
                }
                if (ct.IsCancellationRequested) return -3;
                if (started == 0) return -1;
                succeeded = true;
                return best;
            }
            catch (Exception ex)
            {
                Log.Write("Detect error: " + ex.Message);
                return -1;
            }
            finally
            {
                if (!succeeded)
                    RestoreAfterDetect(webExisted, webWasRunning, restoreWebMode, voiceExisted, voiceWasRunning, restoreVoiceMode, auto);
            }
        }

        static string JoinDetail(string existing, string detail)
        {
            if (string.IsNullOrEmpty(existing)) return detail ?? "";
            if (string.IsNullOrEmpty(detail)) return existing;
            return existing + " | " + detail;
        }

        static ApplyResult Apply(int mode, int voice, bool auto, bool skipWeb, bool skipVoice)
        {
            var result = new ApplyResult();
            if (!skipWeb)
            {
                try
                {
                    if (mode == Engine.WebOff)
                    {
                        if (!Engine.Remove(Engine.WebService))
                        {
                            result.WebOk = false;
                            result.WebRemovalFailed = true;
                            result.ErrorDetail = JoinDetail(result.ErrorDetail, "ValSync service could not be removed");
                        }
                        else
                        {
                            Log.Write("Websites bypass set to off (ValSync removed)");
                        }
                    }
                    else
                    {
                        string err;
                        if (!Engine.Install(Engine.WebService, "VALSYNC Nile", "VALSYNC Nile: unblocks websites in Egypt (mode " + mode + ").",
                                            Engine.WebExe, Engine.WebArgs(mode), auto, out err))
                        {
                            result.WebOk = false;
                            result.ErrorDetail = JoinDetail(result.ErrorDetail, err);
                        }
                        else
                        {
                            Engine.Stop(Engine.WebService);
                            if (!Engine.Start(Engine.WebService))
                            {
                                result.WebOk = false;
                                result.ErrorDetail = JoinDetail(result.ErrorDetail, "ValSync service failed to start");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    result.WebOk = false;
                    result.ErrorDetail = JoinDetail(result.ErrorDetail, ex.Message);
                    Log.Write("Apply web error: " + ex.Message);
                }
            }
            if (!skipVoice)
            {
                try
                {
                    if (voice > 0)
                    {
                        string err;
                        if (!Engine.Install(Engine.VoiceService, "VALSYNC Nile Voice", "VALSYNC Nile: unblocks game voice chat and calls in Egypt.",
                                            Engine.VoiceExe, Engine.VoiceArgs(voice), auto, out err))
                        {
                            result.VoiceOk = false;
                            result.ErrorDetail = JoinDetail(result.ErrorDetail, err);
                        }
                        else
                        {
                            Engine.Stop(Engine.VoiceService);
                            if (!Engine.Start(Engine.VoiceService))
                            {
                                result.VoiceOk = false;
                                result.ErrorDetail = JoinDetail(result.ErrorDetail, "ValSync-Voice service failed to start");
                            }
                        }
                    }
                    else
                    {
                        if (!Engine.Remove(Engine.VoiceService))
                        {
                            result.VoiceOk = false;
                            result.VoiceRemovalFailed = true;
                            result.ErrorDetail = JoinDetail(result.ErrorDetail, "ValSync-Voice service could not be removed");
                        }
                        else
                        {
                            Log.Write("Voice bypass set to off (ValSync-Voice removed)");
                        }
                    }
                }
                catch (Exception ex)
                {
                    result.VoiceOk = false;
                    result.ErrorDetail = JoinDetail(result.ErrorDetail, ex.Message);
                    Log.Write("Apply voice error: " + ex.Message);
                }
            }
            Engine.FlushDns();
            return result;
        }

        async Task<ApplyResult> ApplySafe(int mode, int voice, bool auto, bool skipWeb, bool skipVoice)
        {
            try
            {
                return await Task.Run(() => Apply(mode, voice, auto, skipWeb, skipVoice));
            }
            catch (Exception ex)
            {
                Log.Write("Apply failed: " + ex.Message);
                var r = new ApplyResult();
                r.WebOk = skipWeb;
                r.VoiceOk = skipVoice;
                r.ErrorDetail = ex.Message;
                return r;
            }
        }

        void ReportApplyResult(ApplyResult result, bool triedWeb, bool triedVoice)
        {
            if (result == null) return;
            bool webFail = triedWeb && !result.WebOk;
            bool voiceFail = triedVoice && !result.VoiceOk;
            if (!webFail && !voiceFail) return;
            string text;
            if (result.WebRemovalFailed && result.VoiceRemovalFailed) text = L.T("remove_fail");
            else if (result.WebRemovalFailed && !voiceFail) text = L.T("web_remove_fail");
            else if (result.VoiceRemovalFailed && !webFail) text = L.T("voice_remove_fail");
            else if (webFail && voiceFail) text = L.T("startfail");
            else if (voiceFail) text = L.T("voice_fail");
            else text = L.T("web_fail");
            if (!string.IsNullOrEmpty(result.ErrorDetail)) text += "\n\n" + result.ErrorDetail;
            if (CanShowUi()) Message(text, MessageBoxIcon.Warning);
        }

        void OnEditListClick(object sender, EventArgs e)
        {
            if (busy) return;
            try
            {
                string path = Engine.EnsureBlacklist();
                Process.Start("notepad.exe", "\"" + path + "\"");
            }
            catch (Exception ex)
            {
                Log.Write("Edit list failed: " + ex.Message);
                ShowError(ex);
            }
        }

        void OnLogsClick(object sender, EventArgs e)
        {
            if (busy) return;
            try
            {
                if (File.Exists(Log.FilePath))
                    Process.Start("notepad.exe", "\"" + Log.FilePath + "\"");
                else
                {
                    Engine.EnsureOwnedDirectory(Engine.Dir);
                    Process.Start("explorer.exe", "\"" + Engine.Dir + "\"");
                }
            }
            catch (Exception ex)
            {
                Log.Write("Open logs failed: " + ex.Message);
                ShowError(ex);
            }
        }

        static void SkipJsonWhitespace(string json, ref int i)
        {
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
        }

        static bool TryReadJsonString(string json, ref int i, out string value)
        {
            value = null;
            if (json == null || i >= json.Length || json[i] != '"') return false;
            i++;
            var sb = new StringBuilder();
            while (i < json.Length)
            {
                char c = json[i++];
                if (c == '"')
                {
                    value = sb.ToString();
                    return true;
                }
                if (c == '\\')
                {
                    if (i >= json.Length) return false;
                    char esc = json[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                        {
                            if (i + 4 > json.Length) return false;
                            int code;
                            if (!int.TryParse(json.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                return false;
                            sb.Append((char)code);
                            i += 4;
                            break;
                        }
                        default:
                            return false;
                    }
                }
                else if (c < ' ')
                {
                    return false;
                }
                else
                {
                    sb.Append(c);
                }
            }
            return false;
        }

        static bool SkipJsonValue(string json, ref int i)
        {
            SkipJsonWhitespace(json, ref i);
            if (i >= json.Length) return false;
            char c = json[i];
            if (c == '"')
            {
                string ignored;
                return TryReadJsonString(json, ref i, out ignored);
            }
            if (c == '{' || c == '[')
            {
                char open = c, close = c == '{' ? '}' : ']';
                int depth = 0;
                while (i < json.Length)
                {
                    c = json[i];
                    if (c == '"')
                    {
                        string ignored;
                        if (!TryReadJsonString(json, ref i, out ignored)) return false;
                        continue;
                    }
                    if (c == open) depth++;
                    else if (c == close)
                    {
                        depth--;
                        i++;
                        if (depth == 0) return true;
                        continue;
                    }
                    i++;
                }
                return false;
            }
            int start = i;
            while (i < json.Length && json[i] != ',' && json[i] != '}' && json[i] != ']' && !char.IsWhiteSpace(json[i])) i++;
            return i > start;
        }

        static string ExtractJsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return null;
            int i = 0;
            SkipJsonWhitespace(json, ref i);
            if (i >= json.Length || json[i] != '{') return null;
            i++;
            while (i < json.Length)
            {
                SkipJsonWhitespace(json, ref i);
                if (i >= json.Length) return null;
                if (json[i] == '}') return null;
                if (json[i] == ',') { i++; continue; }
                string name;
                if (!TryReadJsonString(json, ref i, out name)) return null;
                SkipJsonWhitespace(json, ref i);
                if (i >= json.Length || json[i] != ':') return null;
                i++;
                SkipJsonWhitespace(json, ref i);
                if (string.Equals(name, key, StringComparison.Ordinal))
                {
                    string value;
                    if (TryReadJsonString(json, ref i, out value)) return value;
                    return null;
                }
                if (!SkipJsonValue(json, ref i)) return null;
            }
            return null;
        }

        static Version ParseVersionTag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return null;
            string t = tag.Trim();
            if (t.StartsWith("v", StringComparison.OrdinalIgnoreCase)) t = t.Substring(1);
            int cut = t.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut >= 0) t = t.Substring(0, cut);
            Version v;
            return Version.TryParse(t, out v) ? v : null;
        }

        static Version NormalizeVersion(Version version)
        {
            if (version == null) return null;
            int major = version.Major < 0 ? 0 : version.Major;
            int minor = version.Minor < 0 ? 0 : version.Minor;
            int build = version.Build < 0 ? 0 : version.Build;
            int revision = version.Revision < 0 ? 0 : version.Revision;
            return new Version(major, minor, build, revision);
        }

        async void OnVersionClick(object sender, EventArgs e)
        {
            if (busy || checkingUpdate) return;
            checkingUpdate = true;
            var updateTokenSource = new CancellationTokenSource();
            updateCts = updateTokenSource;
            try
            {
                string json = await Task.Run(() => Engine.FetchLatestRelease(updateTokenSource.Token));
                if (!CanShowUi() || updateTokenSource.IsCancellationRequested) return;
                string tag = ExtractJsonString(json, "tag_name");
                string url = ExtractJsonString(json, "html_url");
                if (string.IsNullOrEmpty(url)) url = "https://github.com/AbdullahElTiby/ValSync-Nile/releases/latest";
                Uri releaseUri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out releaseUri) ||
                    !string.Equals(releaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(releaseUri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
                {
                    Log.Error("Update check returned invalid release URL: " + url);
                    if (CanShowUi()) Message(L.T("update_error"), MessageBoxIcon.Information);
                    return;
                }
                Version latest = NormalizeVersion(ParseVersionTag(tag));
                Version current = NormalizeVersion(new Version(Engine.Version));
                if (latest == null)
                {
                    if (CanShowUi()) Message(L.T("update_error"), MessageBoxIcon.Information);
                    return;
                }
                Log.Write("Update check: current=" + current + ", latest=" + latest);
                if (latest.CompareTo(current) <= 0)
                {
                    if (CanShowUi()) Message(string.Format(L.T("update_uptodate"), Engine.Version), MessageBoxIcon.Information);
                    return;
                }
                string msg = string.Format(L.T("update_available"), tag, Engine.Version);
                if (!CanShowUi()) return;
                DialogResult res = MessageBox.Show(this, msg, "VALSYNC Nile", MessageBoxButtons.YesNo, MessageBoxIcon.Information,
                    MessageBoxDefaultButton.Button1, L.Rtl ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : 0);
                if (res == DialogResult.Yes && CanShowUi() && !updateTokenSource.IsCancellationRequested)
                    Process.Start(new ProcessStartInfo(releaseUri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                if (!updateTokenSource.IsCancellationRequested)
                {
                    Log.Write("Update check failed: " + ex.Message);
                    if (CanShowUi()) Message(L.T("update_error"), MessageBoxIcon.Information);
                }
            }
            finally
            {
                if (ReferenceEquals(updateCts, updateTokenSource)) updateCts = null;
                checkingUpdate = false;
                try { updateTokenSource.Dispose(); } catch { }
            }
        }

        async void OnUninstallClick(object sender, EventArgs e)
        {
            if (busy) return;
            if (MessageBox.Show(this, L.T("uninstall_confirm"), "VALSYNC Nile", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                                MessageBoxDefaultButton.Button2, L.Rtl ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : 0) != DialogResult.Yes)
                return;
            SetBusy(L.T("disconnecting"));
            Log.Write("Uninstall requested");
            string failure = null;
            bool removedAll = await RunSafe(() =>
            {
                bool ok = true;
                if (!Engine.Remove(Engine.VoiceService))
                {
                    ok = false;
                    failure = JoinDetail(failure, "ValSync-Voice service could not be removed");
                }
                if (!Engine.Remove(Engine.WebService))
                {
                    ok = false;
                    failure = JoinDetail(failure, "ValSync service could not be removed");
                }
                if (!Engine.RemoveDrivers())
                {
                    ok = false;
                    failure = JoinDetail(failure, "WinDivert driver services could not be removed");
                }
                try
                {
                    if (Directory.Exists(Engine.Dir))
                        Directory.Delete(Engine.Dir, true);
                }
                catch (Exception ex)
                {
                    ok = false;
                    Log.Error("Uninstall could not delete " + Engine.Dir + ": " + ex.Message);
                    failure = JoinDetail(failure, Engine.Dir + " could not be deleted: " + ex.Message);
                }
                if (ok) Log.Write("Uninstall complete");
                else Log.Error("Uninstall incomplete: " + failure);
                return ok;
            });
            busy = false;
            if (removedAll)
            {
                if (CanShowUi()) Message(L.T("uninstalled"), MessageBoxIcon.Information);
                Close();
                return;
            }
            if (failure == null) failure = "One or more items could not be removed.";
            if (!CanShowUi()) return;
            RefreshState();
            Message(string.Format(L.T("uninstall_incomplete"), failure), MessageBoxIcon.Warning);
        }

        async Task<bool> RunSafe(Func<bool> work)
        {
            try
            {
                return await Task.Run(work);
            }
            catch (Exception ex)
            {
                Log.Write("Operation error: " + ex);
                ShowError(ex);
                return false;
            }
        }

        void Done()
        {
            busy = false;
            detecting = false;
            RefreshState();
            if (closeAfterWork)
            {
                closeAfterWork = false;
                Close();
            }
        }

        void ShowError(Exception ex)
        {
            Log.Write("Error: " + ex);
            if (!CanShowUi()) return;
            Message(string.Format(L.T("error"), ex.Message), MessageBoxIcon.Error);
        }

        void Message(string text, MessageBoxIcon icon)
        {
            if (!CanShowUi()) return;
            MessageBox.Show(this, text, "VALSYNC Nile", MessageBoxButtons.OK, icon, MessageBoxDefaultButton.Button1,
                            L.Rtl ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : 0);
        }

        // ---- design preview (renders the window to a PNG without touching services)

        public static int Preview(string png, string lang, string state)
        {
            using (var form = new MainForm(true))
            {
                L.Lang = lang == "ar" ? "ar" : "en";
                form.settings.Lang = L.Lang;
                form.ApplyLanguage();
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-4000, -4000);
                form.ShowInTaskbar = false;
                form.Show();
                if (state == "on")
                {
                    form.settings.Detected = 1;
                    form.ShowState(StatusOrb.State.On, null);
                }
                else if (state == "busy")
                {
                    form.ShowState(StatusOrb.State.Busy, string.Format(L.T("testing"), 2, 5));
                }
                Application.DoEvents();
                using (var bmp = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
                    bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            return 0;
        }
    }
}

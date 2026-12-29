using Amatsukaze.Lib;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Dataflow;

namespace Amatsukaze.Server
{
    public enum LaunchType {
        Standalone,
        Server,
        Client,
        Debug,
        Logo,
        Add
    };

    public class GUIOPtion
    {
        public string RootDir;
        public LaunchType LaunchType = LaunchType.Standalone;
        public int ServerPort = ServerSupport.DEFAULT_PORT;
        public string ServerIP;
        public bool AutoStart;

        // ロゴGUI用
        public string FilePath;
        public string WorkPath;
        public bool SlimTs;
        public int ServiceId;

        public GUIOPtion(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "-p" || arg == "--port")
                {
                    ServerPort = int.Parse(args[i + 1]);
                    i++;
                }
                else if (arg == "--ip")
                {
                    ServerIP = args[++i];
                }
                else if (arg == "--auto-start")
                {
                    AutoStart = true;
                }
                else if(arg == "-l" || arg == "--launch")
                {
                    string opt = args[i + 1];
                    if (opt == "standalone")
                    {
                        LaunchType = LaunchType.Standalone;
                    }
                    else if (opt == "server")
                    {
                        LaunchType = LaunchType.Server;
                    }
                    else if(opt == "debug")
                    {
                        LaunchType = LaunchType.Debug;
                    }
                    else if(opt == "client") {
                        LaunchType = LaunchType.Client;
                    }
                    else if(opt == "logo")
                    {
                        LaunchType = LaunchType.Logo;
                    }
                    else if (opt == "add")
                    {
                        LaunchType = LaunchType.Add;
                    }
                }
                else if(arg == "-r" || arg == "--root")
                {
                    RootDir = args[i + 1];
                    i++;
                }
                else if(arg == "--file")
                {
                    FilePath = args[i + 1];
                    i++;
                }
                else if (arg == "--work")
                {
                    WorkPath = args[i + 1];
                    i++;
                }
                else if(arg == "--slimts")
                {
                    SlimTs = true;
                }
                else if (arg == "--serviceid")
                {
                    ServiceId = int.Parse(args[i + 1]);
                    i++;
                }
            }
        }
    }

    // Client -> Server: 開始要求
    // Server -> Client: 開始OK
    public enum ResourcePhase
    {
        TSAnalyze = 0,
        CMAnalyze,
        Filter,
        Encode,
        Mux,
        Max,

        NoWait = 0x100,
    }

    public class Debug
    {
        //[Conditional("DEBUG")]
        public static void Print(string str)
        {
            Util.AddLog(str, null);
        }
    }

    public static class Util
    {
        public static List<Action<string>> LogHandlers = new List<Action<string>>();

        [DllImport("kernel32.dll")]
        private static extern uint GetACP();

        static Util()
        {
            // エンコーディングプロバイダを登録
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            LogoEncoding = Encoding.GetEncoding(932);

            // OSに応じてデフォルトエンコーディングを設定
            if (IsServerWindows())
            {
                // Windowsではシステムロケールに対応するANSIコードページを使用
                AmatsukazeDefaultEncoding = Encoding.GetEncoding((int)GetACP());
            }
            else
            {
                // Linux/macOSの場合はUTF-8
                AmatsukazeDefaultEncoding = Encoding.UTF8;
            }
        }

        public static bool IsServerLinux()
        {
            return RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
        }
        public static bool IsServerWindows()
        {
            return RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        }

        public static void EnsureEncodingProviderRegistered()
        {
        }

        // アプリケーション全体で使用するデフォルトエンコーディング
        public static readonly Encoding AmatsukazeDefaultEncoding;
        // ロゴファイル/ロゴ名はフォーマット上CP932固定
        public static readonly Encoding LogoEncoding;

        public static byte[] ConvertEncoding(byte[] data, Encoding srcEncoding, Encoding dstEncoding)
        {
            if (srcEncoding == dstEncoding)
            {
                return data;
            }
            string text = srcEncoding.GetString(data);
            return dstEncoding.GetBytes(text);
        }

        public static string ErrorMessage(int parallelId, string mes, Exception e)
        {
            string message = "";
            if (parallelId != -1)
            {
                message += "[" + parallelId + "] ";
            }
            if (mes != null)
            {
                message += mes;
            }
            if (e != null)
            {
                if(mes != null)
                {
                    message += "例外: ";
                }
                message += e.Message;
            }
            return message;
        }

        public static void AddLog(string log, Exception e)
        {
            AddLog(-1, log, e);
        }

        public static void AddLog(int parallelId, string log, Exception e)
        {
            string message = ErrorMessage(parallelId, log, e);
            foreach (var handler in LogHandlers)
            {
                handler(message);
                if(e != null)
                {
                    handler(e.StackTrace);
                }
            }
        }

        public static async void AttachHandler(this Task task)
        {
            try
            {
                await task;
            }
            catch (Exception e)
            {
                AddLog(null, e);
            }
        }

        public static string ToGUIString(this DateTime dt)
        {
            // UI表示は固定フォーマットで扱い、カレンダー種別の影響を受けないようにする
            return dt.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        public static string ToGUIString(this TimeSpan ts)
        {
            return (int)ts.TotalHours + "時間" + ts.ToString("mm\\分ss\\秒");
        }

        public static string CreateTmpFile(string baseDir)
        {
            for(int code = Environment.TickCount & 0xFFFFFF, 
                end = code + 0x1000; code != end; code++)
            {
                string path = Path.Combine(baseDir, "amt" + code);
                try
                {
                    using (FileStream fs = new FileStream(path, FileMode.CreateNew))
                    {
                        return path;
                    }
                }
                catch (IOException) { }
            }
            throw new IOException("一時ファイル作成に失敗");
        }

        public static string CreateSuffix(int n)
        {
            if (n == 0) return "";
            var suffix = "";
            while (n > 0)
            {
                suffix = (char)('A' + (n % 27) - ((n < 27) ? 1 : 0)) + suffix;
                n /= 27;
            }
            suffix = "-" + suffix;
            return suffix;
        }

        public static string CreateDstFile(string baseName, string ext)
        {
            for (int i = 0; i < 0x1000; i++)
            {
                string fname = baseName + CreateSuffix(i);
                string path = fname + ext;
                try
                {
                    using (FileStream fs = new FileStream(path, FileMode.CreateNew))
                    {
                        return fname;
                    }
                }
                catch (IOException) { }
            }
            throw new IOException("出力ファイル作成に失敗");
        }

        private static Regex escapeFileNameRegex = new Regex("[/:*?\"<>|\\\\]");

        // ファイル名不可文字の置換
        public static string EscapeFileName(string name, bool escapeYen)
        {
            MatchEvaluator eval = match =>
            {
                switch (match.Value)
                {
                    case "/": return "／";
                    case ":": return "：";
                    case "*": return "＊";
                    case "?": return "？";
                    case "\"": return "”";
                    case "<": return "＜";
                    case ">": return "＞";
                    case "|": return "｜";
                    case "\\": return escapeYen ? "￥" : "\\";
                    default: throw new Exception("Unexpected match!");
                }
            };
            return escapeFileNameRegex.Replace(name, eval);
        }

        public static void PlayRandomSound(string dir)
        {
            if (Directory.Exists(dir) == false) return;
            var files = Directory.EnumerateFiles(dir, "*.wav").ToArray();
            if (files.Length == 0) return;
            var file = files[Environment.TickCount % files.Length];
            SoundUtility.PlaySound(file);
        }
    }

    public abstract class ConsoleTextBase : NotificationBase
    {
        public abstract void OnAddLine(string text);
        public abstract void OnReplaceLine(string text);

        private List<byte> rawtext = new List<byte>();
        private bool isCR = false;
        private DateTime lastReplace = DateTime.MinValue;

        public virtual void Clear()
        {
            rawtext.Clear();
            isCR = false;
        }

        public void AddBytes(byte[] buf, int offset, int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (buf[i] == '\n' || buf[i] == '\r' || buf[i] == 0x08)
                {
                    if (rawtext.Count > 0)
                    {
                        OutLine();
                    }
                    isCR = (buf[i] == '\r' || buf[i] == 0x08);
                }
                else
                {
                    rawtext.Add(buf[i]);
                }
            }
        }

        public void Flush()
        {
            OutLine();
            isCR = false;
        }

        private void OutLine()
        {
            string text = Util.AmatsukazeDefaultEncoding.GetString(rawtext.ToArray());
            string svtav1_encoding = @"Encoding frame\s+[0-9]+\s+[0-9]*\.?[0-9]+ kbps ";
            if (isCR)
            {
                DateTime timeNow = DateTime.Now;
                TimeSpan threshold = new TimeSpan(0, 0, 0, 0, 500);
                bool isSVTAV1Encoding = false;
                try
                {
                    isSVTAV1Encoding = Regex.IsMatch(text, svtav1_encoding);
                } catch (Exception) {

                }
                if (!isSVTAV1Encoding || (timeNow - lastReplace) >= threshold)
                {
                    OnReplaceLine(text);
                    lastReplace = timeNow;
                }
            }
            else
            {
                OnAddLine(text);
            }
            rawtext.Clear();
        }
    }

    public class RollingTextLines
    {
        public List<string> TextLines { get; } = new List<string>();

        private int maxLines;

        public RollingTextLines(int maxLines)
        {
            this.maxLines = maxLines;
        }

        public void Clear()
        {
            TextLines.Clear();
        }

        public void AddLine(string text)
        {
            if (TextLines.Count > maxLines)
            {
                TextLines.RemoveRange(0, 100);
            }
            TextLines.Add(text);
        }

        public void ReplaceLine(string text)
        {
            if (TextLines.Count == 0)
            {
                TextLines.Add(text);
            }
            else
            {
                TextLines[TextLines.Count - 1] = text;
            }
        }
    }

    public class AffinityCreator
    {
        private ProcessGroup[][] masks = new ProcessGroup[(int)ProcessGroupKind.Count][];

        private AMTContext amtcontext = new AMTContext();
        public AffinityCreator()
        {
            //Util.AddLog(" CPU構成を検出");
            using (var cpuInfo = new CPUInfo(amtcontext))
            {
                masks[(int)ProcessGroupKind.Core] = cpuInfo.Get(ProcessGroupKind.Core);
                masks[(int)ProcessGroupKind.L2] = cpuInfo.Get(ProcessGroupKind.L2);
                masks[(int)ProcessGroupKind.L3] = cpuInfo.Get(ProcessGroupKind.L3);
                masks[(int)ProcessGroupKind.NUMA] = cpuInfo.Get(ProcessGroupKind.NUMA);
                masks[(int)ProcessGroupKind.Group] = cpuInfo.Get(ProcessGroupKind.Group);
                // ないところは前のをコピー
                for (int i = 1; i < masks.Length; i++)
                {
                    if ((masks[i]?.Length ?? 0) == 0)
                    {
                        masks[i] = masks[i - 1];
                    }
                }
            }
        }

        public List<int> GetClusters()
        {
            return masks.Select(s => s?.Length ?? 0).ToList();
        }

        public ProcessGroup GetMask(ProcessGroupKind setting, int pid)
        {
            if (setting == ProcessGroupKind.None)
            {
                throw new ArgumentException("ProcessGroupKind.Noneです");
            }
            var target = masks[(int)setting];
            if (target == null || target.Length == 0)
            {
                // 空構成では固定しない (Mask=0はSetCPUAffinityで変更なし)
                return new ProcessGroup { Group = -1, Mask = 0 };
            }
            return target[pid % target.Length];
        }
    }

    public class MultipleInstanceException : Exception { }

    public static partial class ServerSupport
    {
        public static readonly int DEFAULT_PORT = 32768;
        public static readonly string AUTO_PREFIX = "自動選択_";
        public static readonly string SUCCESS_DIR = "succeeded";
        public static readonly string FAIL_DIR = "failed";

        // キュー項目の入力TSパスを解決する
        // 元の場所に無い場合は succeeded / failed への移動先も確認する
        public static bool TryResolveInputFilePath(string srcPath, out string resolvedPath)
        {
            resolvedPath = null;
            if (string.IsNullOrEmpty(srcPath))
            {
                return false;
            }

            if (File.Exists(srcPath))
            {
                resolvedPath = srcPath;
                return true;
            }

            var dirPath = Path.GetDirectoryName(srcPath);
            var fileName = Path.GetFileName(srcPath);
            if (string.IsNullOrEmpty(dirPath) || string.IsNullOrEmpty(fileName))
            {
                return false;
            }

            var successPath = Path.Combine(dirPath, SUCCESS_DIR, fileName);
            if (File.Exists(successPath))
            {
                resolvedPath = successPath;
                return true;
            }

            var failPath = Path.Combine(dirPath, FAIL_DIR, fileName);
            if (File.Exists(failPath))
            {
                resolvedPath = failPath;
                return true;
            }

            return false;
        }

        public static string GetDefaultProfileName()
        {
            return "デフォルト";
        }

        // 「一時フォルダ: {path}」行にマッチする正規表現。
        // エンコードログの書式はAmatsukaze内部仕様だが、ログ出力側を変えるときはこれも同時に修正すること。
        private static readonly Regex TempDirRegex = new Regex(@"一時フォルダ\s*[:：]\s*(.+)", RegexOptions.Compiled);

        // エンコードログファイルから一時フォルダのパスを抽出する。
        // 一時フォルダはCLIが実行時に決めるためサーバー側では計算できず、ログが唯一の受け渡し経路である点に注意。
        // 見当たらない場合や読み込み失敗時はnullを返す。
        public static string ExtractTempDirFromLog(string logPath)
        {
            try
            {
                var bytes = File.ReadAllBytes(logPath);
                var content = Util.AmatsukazeDefaultEncoding.GetString(bytes);
                var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

                string rootedPathFallback = null;
                foreach (var line in lines)
                {
                    var match = TempDirRegex.Match(line);
                    if (match.Success)
                    {
                        var dir = match.Groups[1].Value.Trim().Trim('"');
                        if (string.IsNullOrEmpty(dir))
                        {
                            continue;
                        }
                        if (Directory.Exists(dir))
                        {
                            return dir;
                        }
                        if (Path.IsPathRooted(dir))
                        {
                            rootedPathFallback = dir;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(rootedPathFallback))
                {
                    return rootedPathFallback;
                }
            }
            catch
            {
                // ファイル読み込み失敗は無視
            }
            return null;
        }

        public static ServerLock GetLock(ServerInstanceKind kind = ServerInstanceKind.ServerCLI, int port = 0, string rootDir = null)
        {
            if (port == 0) port = DEFAULT_PORT;
            rootDir = Path.GetFullPath(rootDir ?? Directory.GetCurrentDirectory());
            string path = Path.Combine(rootDir, "data", "Server.lock");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            FileStream stream;
            try
            {
                stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException e) when (IsLockConflict(e))
            {
                throw new MultipleInstanceException();
            }
            catch (Exception e)
            {
                throw new IOException("サーバーロックを取得できません: " + path + "。" + e.Message, e);
            }
            return new ServerLock(stream, rootDir, kind, port);
        }

        public static UserSessionLaunchResult LaunchLocalServer(int port, string rootDir, string launchUser = null)
        {
            rootDir = Path.GetFullPath(rootDir);
            string guiPath = Path.Combine(AppContext.BaseDirectory, "AmatsukazeGUI.exe");
            if (OperatingSystem.IsWindows() && !string.IsNullOrEmpty(launchUser))
            {
                string sid = LaunchUserIdentity.ResolveSid(launchUser);
                using var identity = WindowsIdentity.GetCurrent();
                if (identity.User?.Value != sid || IsNonInteractiveServiceContext(out _))
                {
                    var result = SystemUtility.LaunchProcessInUserSession(sid, guiPath,
                        "-l server -p " + port + " --auto-start", rootDir);
                    Console.WriteLine("[AddTask] 指定起動ユーザー={0}、状態={1}、API={2}、Win32={3}: {4}",
                        launchUser, result.Status, result.ApiName, result.Win32Error, result.Message);
                    if (result.Status == UserSessionLaunchStatus.Launched) return result;
                    result.Dispose();
                    Console.WriteLine("[AddTask] 警告: 現在のアカウントでの起動へ切り替えます。");
                }
            }
            else if (!string.IsNullOrEmpty(launchUser))
            {
                Console.WriteLine("[AddTask] --launch-userはWindowsでのみ有効なため無視します。");
            }
            else if (IsNonInteractiveServiceContext(out _))
            {
                Console.WriteLine("[AddTask] 警告: 起動ユーザーの指定がありません。通常ユーザーでバッチを再生成するか--launch-userを指定してください。");
            }
            bool useGui = Environment.UserInteractive && !IsNonInteractiveServiceContext(out _);
            string executable = Path.Combine(AppContext.BaseDirectory,
                (useGui ? "AmatsukazeGUI" : "AmatsukazeServerCLI") + (OperatingSystem.IsWindows() ? ".exe" : ""));
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = rootDir,
                UseShellExecute = false
            };
            start.ArgumentList.Add("-l");
            start.ArgumentList.Add("server");
            start.ArgumentList.Add("-p");
            start.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add("-r");
            start.ArgumentList.Add(rootDir);
            if (OperatingSystem.IsWindows() && useGui) start.ArgumentList.Add("--auto-start");
            Console.WriteLine("[AddTask] サーバーを起動します: {0}、ルート={1}、ポート={2}", executable, rootDir, port);
            return UserSessionLaunchResult.FromProcess(Process.Start(start));
        }

        // 実行コンテキスト情報（アカウント・セッション・権限・コードページ）をログ用の1行文字列で返す
        // EDCB録画後バッチ等から起動された場合の環境切り分けに使用する
        public static string GetExecutionContextSummary()
        {
            var sb = new StringBuilder();
            try
            {
                sb.Append($"アカウント={Environment.UserDomainName}\\{Environment.UserName}");
                sb.Append($", システム機能={SystemUtility.ImplementationName}");
                if (OperatingSystem.IsWindows())
                {
                    // セッションID・対話型はWindowsでのみ意味を持つ（サービス起動の切り分け用）
                    sb.Append($", セッションID={Process.GetCurrentProcess().SessionId}");
                    sb.Append($", 対話型={(Environment.UserInteractive ? "はい" : "いいえ")}");
                    using (var identity = WindowsIdentity.GetCurrent())
                    {
                        var sid = identity.User;
                        var accountType =
                            sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ? "LocalSystem" :
                            sid.IsWellKnown(WellKnownSidType.LocalServiceSid) ? "LocalService" :
                            sid.IsWellKnown(WellKnownSidType.NetworkServiceSid) ? "NetworkService" : "通常ユーザー";
                        sb.Append($", アカウント種別={accountType}");
                        sb.Append($", 管理者権限={(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) ? "あり" : "なし")}");
                    }
                    // ANSIコードページ (65001の場合はWindows 11の「Unicode UTF-8を使用する」が有効)
                    sb.Append($", ANSIコードページ={Util.AmatsukazeDefaultEncoding.CodePage}");
                }
                else
                {
                    sb.Append($", root権限={(Environment.IsPrivilegedProcess ? "あり" : "なし")}");
                }
                try
                {
                    sb.Append($", コンソール出力={Console.OutputEncoding.WebName}");
                }
                catch
                {
                    // コンソールが割り当てられていない場合は取得できないので省略
                }
            }
            catch (Exception e)
            {
                sb.Append($" (取得中にエラー: {e.Message})");
            }
            return sb.ToString();
        }

        // サービス由来などの非対話コンテキストで動作しているかを判定する
        // この状態でサーバーを成り行き起動すると、ネットワークドライブ不可視・
        // ユーザープロファイル差・GUI不可視などの問題が起きやすい
        public static bool IsNonInteractiveServiceContext(out string reason)
        {
            reason = null;
            if (!OperatingSystem.IsWindows())
            {
                return false;
            }
            try
            {
                if (Process.GetCurrentProcess().SessionId == 0)
                {
                    reason = "セッション0（サービス用セッション）で実行されています";
                    return true;
                }
                if (IsServiceAccount())
                {
                    reason = "サービス用アカウント（LocalSystem/LocalService/NetworkService）で実行されています";
                    return true;
                }
                if (!Environment.UserInteractive)
                {
                    reason = "非対話型プロセスとして実行されています";
                    return true;
                }
            }
            catch
            {
                // 判定に失敗した場合は通常コンテキストとして扱う
            }
            return false;
        }

        // サーバ（serverモード）が既に稼働しているかをロックファイルで推定する
        public static bool IsServerProcessRunning(string rootDir)
        {
            string path = Path.Combine(rootDir ?? "", "data", "Server.lock");
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return false;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch (IOException e) when (IsLockConflict(e)) { return true; }
            catch (Exception e)
            {
                throw new IOException("サーバーロックの状態を確認できません: " + path + "。" + e.Message, e);
            }
        }

        public static bool IsLocalIP(string ip)
        {
            IPHostEntry iphostentry = Dns.GetHostEntry(Dns.GetHostName());
            try
            {
                IPAddress ipAddr = IPAddress.Parse(ip);
                if (Array.IndexOf(iphostentry.AddressList, ipAddr) != -1)
                {
                    return true;
                }
            }
            catch { }
            IPHostEntry other = null;
            try
            {
                other = Dns.GetHostEntry(ip);
            }
            catch
            {
                return false;
            }
            foreach (IPAddress addr in other.AddressList)
            {
                if (IPAddress.IsLoopback(addr) || Array.IndexOf(iphostentry.AddressList, addr) != -1)
                {
                    return true;
                }
            }
            return false;
        }

        private static FilterSetting DefaultFilterSetting()
        {
            return new FilterSetting()
            {
                KfmFps = FilterFPS.VFR,
                YadifFps = FilterFPS.CFR60,
                DeblockQuality = 3,
                DeblockStrength = DeblockStrength.Medium,
                ResizeWidth = 1280,
                ResizeHeight = 720,
                AutoVfrParallel = 4,
                AutoVfr30F = true,
                AutoVfr60F = true,
                AutoVfrSkip = 2
            };
        }

        private static EncoderFilterSetting DefaultEncoderFilterSetting()
        {
            return new EncoderFilterSetting()
            {
                KnnStrength = 0.08,
                NlmeansSigma = 0.005,
                PmdStrength = 100,
                DenoiseDctSigma = 4.0,
                SmoothQP = 12,
                Fft3dSigma = 1.0,
                Convolution3dThresh = 3.0,
                MsmoothStrength = 3,
                ResizeWidth = 1280,
                ResizeHeight = 720,
                UnsharpWeight = 0.5,
                EdgeLevelStrength = 5.0,
                WarpSharpDepth = 16.0,
                MSharpenStrength = 1.0,
                OutputDepth = EncoderFilterOutputDepth.Bit10
            };
        }

        public static ProfileSetting NormalizeProfile(ProfileSetting profile)
        {
            if(profile == null)
            {
                profile = new ProfileSetting()
                {
                    EncoderType = EncoderType.x264,
                    BitrateCM = 0.5,
                    CMQualityOffset = 0,
                    OutputMask = 1,
                    MinOutputDuration = 5,
                    DisableChapter = true, // デフォルトはチャプター解析無効
                    DisableSubs = true, // デフォルトは字幕無効
                    FilterSetting = DefaultFilterSetting()
                };
            }
            // 旧XMLで欠落した文字列も、新規プロファイルと同じ空文字に揃える。
            profile.PgsFontFamily ??= "";
            if (profile.Bitrate == null)
            {
                profile.Bitrate = new BitrateSetting();
            }
            if (profile.NicoJKReferenceMode < 0 || profile.NicoJKReferenceMode > 2)
            {
                profile.NicoJKReferenceMode = 0;
            }
            if (profile.NicoJKFormats == null)
            {
                profile.NicoJKFormats = new bool[4] { true, false, false, false };
            }
            if (profile.ReqResources == null)
            {
                // 5個でいいけど予備を3つ置いておく
                profile.ReqResources = new ReqResource[8];
            }
            if (profile.FilterSetting == null)
            {
                // 互換性維持
                profile.FilterOption = FilterOption.Custom;
                profile.FilterSetting = DefaultFilterSetting();
            }
            if (profile.EncoderFilterSetting == null)
            {
                profile.EncoderFilterSetting = DefaultEncoderFilterSetting();
            }
            if(profile.FilterSetting.AutoVfrParallel == 0)
            {
                // 初期値
                profile.FilterSetting.AutoVfrParallel = 4;
                profile.FilterSetting.AutoVfr30F = true;
                profile.FilterSetting.AutoVfr60F = true;
                profile.FilterSetting.AutoVfrSkip = 2;
            }
            if(profile.NumEncodeBufferFrames == 0)
            {
                profile.NumEncodeBufferFrames = 16;
            }
            if (profile.EncoderParallel <= 0)
            {
                profile.EncoderParallel = 1;
            }
            if (profile.MinOutputDuration < 0)
            {
                profile.MinOutputDuration = 0;
            }
            if (profile.CmCutOffsetFrames < 0 || (profile.OutputMask != 2 && profile.OutputMask != 8))
            {
                profile.CmCutOffsetFrames = 0;
            }
            if (profile.Mpeg2Partial)
            {
                profile.X262Option = "";
                profile.FilterOption = FilterOption.None;
                profile.EnableAudioEncode = false;
                profile.NoDelogo = true;
                profile.TwoPass = false;
            }
            return profile;
        }

        public static T DeepCopy<T>(T src)
        {
            var ms = new MemoryStream();
            var s = new DataContractSerializer(typeof(T));
            s.WriteObject(ms, src);
            return (T)s.ReadObject(new MemoryStream(ms.ToArray()));
        }

        public static IPAddress GetSubnetMask(IPAddress address)
        {
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (UnicastIPAddressInformation unicastIPAddressInformation in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (unicastIPAddressInformation.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        if (address.Equals(unicastIPAddressInformation.Address))
                        {
                            return unicastIPAddressInformation.IPv4Mask;
                        }
                    }
                }
            }
            return null;
        }

        public static byte[] GetMacAddress(IPAddress address)
        {
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (UnicastIPAddressInformation unicastIPAddressInformation in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (unicastIPAddressInformation.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        if (address.Equals(unicastIPAddressInformation.Address))
                        {
                            return adapter.GetPhysicalAddress().GetAddressBytes();
                        }
                    }
                }
            }
            return null;
        }

        public static IEnumerable<string> GetFileExtentions(string tsext, bool withEDCB)
        {
            if (tsext != null)
            {
                yield return tsext;
                yield return tsext + ".amt_analysis.dat";
            }
            if (withEDCB)
            {
                yield return ".ts.err";
                yield return ".ts.program.txt";
            }
            yield return ".ts.trim.avs";
        }

        public class ErrorDescription
        {
            public int[] Count { get; private set; }

            public string[] Message = new string[]
            {
                "デコードエラー",
                "時間処理エラー",
                "DRCSマッピングのない文字",
                "その他のエラー",
            };

            public string[] DecodeErrors = new string[]
            {
               "decode-packet-failed",
               "h264-pts-mismatch",
               "h264-unexpected-field",
            };

            public string[] TimeErrors = new string[]
            {
               "unknown-pts",
               "non-continuous-pts",
            };

            public string[] DrcsErrors = new string[]
            {
                "no-drcs-map",
            };

            public ErrorDescription(List<ErrorCount> error)
            {
                var tmp = new int[]
                {
                    error.Where(s => Array.IndexOf(DecodeErrors, s.Name) >= 0).Sum(s => s.Count),
                    error.Where(s => Array.IndexOf(TimeErrors, s.Name) >= 0).Sum(s => s.Count),
                    error.Where(s => Array.IndexOf(DrcsErrors, s.Name) >= 0).Sum(s => s.Count)
                };
                Count = tmp.Concat(new int[] { error.Sum(s => s.Count) - tmp.Sum() }).ToArray();
            }

            public override string ToString()
            {
                if(Count.Sum() == 0)
                {
                    return "";
                }
                var messages = Message
                    .Zip(Count, (message, count) => new { Message = message, Count = count })
                    .Where(s => s.Count > 0)
                    .Select(s => s.Message + " " + s.Count + "件");
                return string.Join(",", messages);
            }
        }

        public static string ErrorCountToString(List<ErrorCount> error)
        {
            return new ErrorDescription(error).ToString();
        }

        private static bool MatchContentConditions(List<GenreItem> genre, List<GenreItem> conds, bool matchAllGenres)
        {
            // ジャンル情報がない場合はダメ
            if (genre.Count == 0) return false;

            // 通常は１つ目だけ、指定された場合はすべてのジャンルを見る
            var targetGenre = matchAllGenres ? genre : genre.Take(1);
            foreach (var content in targetGenre)
            {
                foreach (var cond in conds)
                {
                    if (cond.Level1 == content.Level1)
                    {
                        if (cond.Level2 == -1 || cond.Level2 == content.Level2)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static VideoSizeCondition GetVideoSize(int width, int height)
        {
            if(width > 1440)
            {
                return VideoSizeCondition.FullHD;
            }
            if(width > 720)
            {
                return VideoSizeCondition.HD1440;
            }
            if(width > 320)
            {
                return VideoSizeCondition.SD;
            }
            return VideoSizeCondition.OneSeg;
        }

        public static string AutoSelectProfile(List<string> tags, string fileName, int width, int height,
            List<GenreItem> genre, int serviceId, AutoSelectProfile conds, out int priority)
        {
            var videoSize = GetVideoSize(width, height);
            foreach (var cond in conds.Conditions)
            {
                if(cond.TagEnabled)
                {
                    if (tags.Contains(cond.Tag) == false)
                    {
                        continue;
                    }
                }
                if(cond.FileNameEnabled)
                {
                    if(fileName.Contains(cond.FileName) == false)
                    {
                        continue;
                    }
                }
                if(cond.ContentConditionEnabled)
                {
                    if (MatchContentConditions(genre, cond.ContentConditions, cond.MatchAllGenres) == false)
                    {
                        continue;
                    }
                }
                if (cond.ServiceIdEnabled)
                {
                    if (cond.ServiceIds.Contains(serviceId) == false)
                    {
                        continue;
                    }
                }
                if (cond.VideoSizeEnabled)
                {
                    if (cond.VideoSizes.Contains(videoSize) == false)
                    {
                        continue;
                    }
                }
                // 全てにマッチした
                priority = cond.Priority;
                return cond.Profile;
            }
            // マッチしたのがなかった
            priority = 0;
            return null;
        }

        public static string AutoSelectProfile(QueueItem item, AutoSelectProfile conds, out int priority)
        {
            return AutoSelectProfile(item.Tags, Path.GetFileName(item.SrcPath), item.ImageWidth, item.ImageHeight,
                item.Genre, item.ServiceId, conds, out priority);
        }

        public static string ParseProfileName(string name, out bool autoSelect)
        {
            if (string.IsNullOrEmpty(name))
            {
                // 防御: null/空はデフォルト扱いにする
                Console.WriteLine("[ParseProfileName] name = null, select default profile name");
                autoSelect = false;
                return GetDefaultProfileName();
            }
            if (name.StartsWith(AUTO_PREFIX))
            {
                autoSelect = true;
                return name.Substring(AUTO_PREFIX.Length);
            }
            else
            {
                autoSelect = false;
                return name;
            }
        }

        public static GenreItem GetGenre(ContentNibbles nibbles)
        {
            var genre = new GenreItem()
            {
                Space = (int)GenreSpace.ARIB,
                Level1 = nibbles.Level1,
                Level2 = nibbles.Level2
            };
            if(nibbles.Level1 == 0xE)
            {
                // 拡張
                genre.Space = nibbles.Level2 + 1;
                genre.Level1 = nibbles.User1;
                genre.Level2 = nibbles.User2;
            }
            return genre;
        }

        public static string GetFileExtension(FormatType format)
        {
            switch(format)
            {
                case FormatType.MP4:
                    return ".mp4";
                case FormatType.MKV:
                    return ".mkv";
                case FormatType.M2TS:
                    return ".m2ts";
                case FormatType.TS:
                    return ".ts";
                case FormatType.TSREPLACE:
                    return ".ts";
            }
            throw new ArgumentException();
        }

        public static void MoveFile(string srcPath, string dstPath)
        {
            if (File.Exists(dstPath))
            {
                // 既に存在している同名ファイルは削除
                File.Delete(dstPath);
            }
            File.Move(srcPath, dstPath);
        }

        public struct MoveFileItem
        {
            public string SrcPath;
            public string DstPath;
        }

        public static List<MoveFileItem> GetMoveList(string file, string dstDir, bool withEDCB)
        {
            string body = Path.GetFileNameWithoutExtension(file);
            string tsext = Path.GetExtension(file);
            string srcDir = Path.GetDirectoryName(file);
            return ServerSupport.GetFileExtentions(tsext, withEDCB).Select(ext => new MoveFileItem()
                {
                    SrcPath = Path.Combine(srcDir, body + ext),
                    DstPath = Path.Combine(dstDir, body + ext)
                })
                .Where(pair => File.Exists(pair.SrcPath))
                .ToList();
        }

        public static void MoveTSFile(string file, string dstDir, bool withEDCB)
        {
            foreach(var item in GetMoveList(file, dstDir, withEDCB))
            {
                MoveFile(item.SrcPath, item.DstPath);
            }
        }

        public static void DeleteTSFile(string file, bool withEDCB)
        {
            string body = Path.GetFileNameWithoutExtension(file);
            string tsext = Path.GetExtension(file);
            string srcDir = Path.GetDirectoryName(file);
            foreach (var ext in ServerSupport.GetFileExtentions(tsext, withEDCB))
            {
                string srcPath = Path.Combine(srcDir, body + ext);
                if (File.Exists(srcPath))
                {
                    File.Delete(srcPath);
                }
            }
        }

        public static string ExitCodeString(int code)
        {
            if(Math.Abs(code) < 0x10000)
            {
                return code.ToString();
            }
            return "0x" + code.ToString("x");
        }
    }

    public static class TaskSupport
    {
        class TaskItem
        {
            public SendOrPostCallback d;
            public object state;
            public bool end;
        }

        class MySynchronizationContext : SynchronizationContext
        {
            BlockingCollection<TaskItem> queue = new BlockingCollection<TaskItem>();

            public override void Post(SendOrPostCallback d, object state)
            {
                queue.Add(new TaskItem() { d = d, state = state });
            }

            public void Finish()
            {
                queue.Add(new TaskItem() { end = true });
            }

            public void MessageLoop()
            {
                while (true)
                {
                    var item = queue.Take();
                    if (item.end) return;
                    item.d(item.state);
                }
            }
        }

        private static MySynchronizationContext _Context = new MySynchronizationContext();

        public static void SetSynchronizationContext()
        {
            SynchronizationContext.SetSynchronizationContext(_Context);
        }

        public static void EnterMessageLoop()
        {
            _Context.MessageLoop();
        }

        public static void Finish()
        {
            _Context.Finish();
        }
    }

    public class PipeCommunicator : IDisposable
    {
        public AnonymousPipeServerStream ReadPipe { get; private set; } // 読み取りパイプ
        public AnonymousPipeServerStream WritePipe { get; private set; } // 書き込みパイプ
        public string OutHandle { get; private set; } // 子プロセスの書き込みパイプ
        public string InHandle { get; private set; }  // 子プロセスの読み取りパイプ

        public PipeCommunicator()
        {
            ReadPipe = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
            WritePipe = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            OutHandle = ReadPipe.GetClientHandleAsString();
            InHandle = WritePipe.GetClientHandleAsString();
        }

        public void DisposeLocalCopyOfClientHandle()
        {
            ReadPipe.DisposeLocalCopyOfClientHandle();
            WritePipe.DisposeLocalCopyOfClientHandle();
        }

        #region IDisposable Support
        private bool disposedValue = false; // 重複する呼び出しを検出するには

        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                {
                    // TODO: マネージ状態を破棄します (マネージ オブジェクト)。
                    ReadPipe.Dispose();
                    WritePipe.Dispose();
                }

                // TODO: アンマネージ リソース (アンマネージ オブジェクト) を解放し、下のファイナライザーをオーバーライドします。
                // TODO: 大きなフィールドを null に設定します。

                disposedValue = true;
            }
        }

        // TODO: 上の Dispose(bool disposing) にアンマネージ リソースを解放するコードが含まれる場合にのみ、ファイナライザーをオーバーライドします。
        // ~PipeCommunicator() {
        //   // このコードを変更しないでください。クリーンアップ コードを上の Dispose(bool disposing) に記述します。
        //   Dispose(false);
        // }

        // このコードは、破棄可能なパターンを正しく実装できるように追加されました。
        public void Dispose()
        {
            // このコードを変更しないでください。クリーンアップ コードを上の Dispose(bool disposing) に記述します。
            Dispose(true);
            // TODO: 上のファイナライザーがオーバーライドされる場合は、次の行のコメントを解除してください。
            // GC.SuppressFinalize(this);
        }
        #endregion
    }

    public class AvsScriptCreator
    {
        private static string GetGPUString(D3DVPGPU gpu)
        {
            switch (gpu)
            {
                case D3DVPGPU.Auto:
                    return null;
                case D3DVPGPU.Intel:
                    return "Intel";
                case D3DVPGPU.NVIDIA:
                    return "NVIDIA";
                case D3DVPGPU.Radeon:
                    return "Radeon";
                default:
                    return null;
            }
        }

        private static string GetDeblockOption(DeblockStrength strength)
        {
            switch (strength)
            {
                case DeblockStrength.Strong:
                    return "thr=18";
                case DeblockStrength.Medium:
                    return "thr=28";
                case DeblockStrength.Weak:
                    return "str=-1.0,bratio=0,thr=38";
                case DeblockStrength.Weaker:
                default:
                    return "str=-1.5,bratio=0,thr=50";
            }
        }

        private static string GetQTGMCPreseet(QTGMCPreset preset)
        {
            switch(preset)
            {
                case QTGMCPreset.Faster:
                    return "Faster";
                case QTGMCPreset.Fast:
                    return "Fast";
                case QTGMCPreset.Medium:
                    return "Medium";
                case QTGMCPreset.Slow:
                    return "Slow";
                case QTGMCPreset.Slower:
                    return "Slower";
            }
            return null;
        }

        internal static bool AppliesDeinterlace(FilterSetting filter, bool preview) =>
            filter.EnableDeinterlace && !(preview && filter.DeinterlaceAlgorithm == DeinterlaceAlgorithm.AutoVfr);

        public static string FilterToString(FilterSetting filter, Setting setting, bool overrideBitDepth, bool preview = false)
        {
            StringBuilder sb = new StringBuilder();
            int svtAv1BitDepth = filter.SvtAv1BitDepth;
            bool overrideSvtAv1BitDepth = (svtAv1BitDepth == 8 || svtAv1BitDepth == 10) && overrideBitDepth;

            if (filter.EnableCUDA)
            {
                sb.AppendLine("SetDeviceOpt(DEV_CUDA_PINNED_HOST) # CUDAデータ転送最適化");
                sb.AppendLine("dsrc = AMT_SOURCE.OnCPU(2)");
            }
            else
            {
                sb.AppendLine("dsrc = AMT_SOURCE");
            }

            if (AppliesDeinterlace(filter, preview))
            {
                int videoOutPass = 0;
                if (filter.DeinterlaceAlgorithm == DeinterlaceAlgorithm.D3DVP)
                {
                    var device = GetGPUString(filter.D3dvpGpu);
                    sb.AppendLine("AMT_SOURCE.D3DVP(" + ((device != null) ? "device=\"" + device + "\"" : "") + ")");
                    if (filter.EnableCUDA)
                    {
                        sb.AppendLine("OnCPU(2)");
                    }
                }
                else if (filter.DeinterlaceAlgorithm == DeinterlaceAlgorithm.QTGMC)
                {
                    var preset = GetQTGMCPreseet(filter.QtgmcPreset);
                    if(preset != null)
                    {
                        preset = ", preset=\"" + preset + "\"";
                    }
                    sb.AppendLine("dsrc.KFMDeint(mode=1" + preset + ", ucf=false, nr=false" +
                        ", cuda=" + (filter.EnableCUDA ? "true" : "false") + ")");
                }
                else if (filter.DeinterlaceAlgorithm == DeinterlaceAlgorithm.KFM)
                {
                    if (preview)
                    {
                        sb.AppendLine("pass = 0");
                    }
                    else if (filter.KfmFps == FilterFPS.VFR || filter.KfmFps == FilterFPS.VFR30)
                    {
                        // VFR
                        sb.AppendLine("pass = Select(AMT_PASS, 1, 2, 3)");
                        sb.AppendLine("AMT_PRE_PROC = (AMT_PASS < 2)");
                        videoOutPass = 2;
                    }
                    else
                    {
                        sb.AppendLine("pass = Select(AMT_PASS, 1, 3)");
                        sb.AppendLine("AMT_PRE_PROC = (AMT_PASS < 1)");
                        videoOutPass = 1;
                    }
                    sb.AppendLine("dsrc.KFMDeint(mode=" + ((filter.KfmFps == FilterFPS.CFR24) ? 2 : 4) +
                        ", pass=pass" +
                        ", ucf=" + (filter.KfmEnableUcf ? "true" : "false") +
                        ", nr=" + (filter.KfmEnableNr ? "true" : "false") +
                        ", svp=" + ((filter.KfmFps == FilterFPS.SVP) ? "true" : "false") +
                        ", thswitch=" + ((filter.KfmFps == FilterFPS.VFR30) ? "-1" : "3") +
                        ", cuda=" + (filter.EnableCUDA ? "true" : "false") +
                        ", is120=" + filter.KfmVfr120fps +
                        ", dev=AMT_DEV, filepath=AMT_TMP)");
                }
                else if(filter.DeinterlaceAlgorithm == DeinterlaceAlgorithm.Yadif)
                {
                    if (filter.YadifFps == FilterFPS.CFR24)
                    {
                        sb.AppendLine("AMT_SOURCE.Yadifmod2(mode=0).TDecimate(mode=1)");
                    }
                    else if (filter.YadifFps == FilterFPS.CFR30)
                    {
                        sb.AppendLine("AMT_SOURCE.Yadifmod2(mode=0)");
                    }
                    else // 60fps
                    {
                        sb.AppendLine("AMT_SOURCE.Yadifmod2(mode=1)");
                    }
                    if (filter.EnableCUDA)
                    {
                        sb.AppendLine("OnCPU(2)");
                    }
                }
                else
                {
                    // AutoVfr
                    int parallel = filter.AutoVfrParallel;
                    var fname = filter.AutoVfrFast ? "Auto_Vfr_Fast" : "Auto_Vfr";
                    var crop = filter.AutoVfrFast ? "" : ",IsCrop=" + (filter.AutoVfrCrop ? "true" : "false");
                    // WindowsとLinuxでコマンドのパスが違うので、パスを取得する
                    var cmdpath = Util.IsServerWindows() ?
                        "C:\\Windows\\System32\\cmd.exe /c copy " : "/bin/bash -c cp ";
                    var concatarg = cmdpath +
                        string.Join("+", Enumerable.Range(1, parallel).Select(i => "$DQ\"+AMT_TMP+\".autovfr" + i + ".log$DQ")) +
                        " $DQ\"+AMT_TMP+\".autovfr.log$DQ ";
                    var autovfrarg = "$DQ" + setting.AutoVfrPath +
                        "$DQ -i $DQ\"+logp+\"$DQ -o $DQ\"+defp+\"$DQ" +
                        " -SKIP "+filter.AutoVfrSkip+
                        " -REF "+filter.AutoVfrRef+
                        " -30F "+(filter.AutoVfr30F ? "1" : "0")+
                        " -60F " + (filter.AutoVfr60F ? "1" : "0")+
                        " -24A "+(filter.AutoVfr24A ? "1" : "0")+
                        " -30A "+(filter.AutoVfr30A ? "1" : "0");

                    concatarg = concatarg.Replace("$DQ", "\"+Chr(34)+\"").Replace("+\"\"+", "+");
                    autovfrarg = autovfrarg.Replace("$DQ", "\"+Chr(34)+\"").Replace("+\"\"+", "+");

                    sb.AppendLine("Import(\"" + Path.Combine(Path.GetDirectoryName(setting.AutoVfrPath), fname + ".avs") + "\")");
                    sb.AppendLine("AMT_PRE_PROC = (AMT_PASS < 2)");
                    sb.AppendLine("logp = AMT_TMP + \".autovfr.log\"");
                    sb.AppendLine("defp = AMT_TMP + \".autovfr.def\"");
                    if (parallel <= 1)
                    {
                        sb.AppendLine("if(AMT_PASS == 0) { AMT_SOURCE." + fname + "(logp" + crop + ") }");
                        sb.AppendLine("if(AMT_PASS == 1) { AMT_SOURCE.AMTExec(\"" + autovfrarg + "\").Trim(0,-1) }");
                    }
                    else
                    {
                        sb.AppendLine("af = function[AMT_TMP](n){\n\tMakeSource()." + fname + "(AMT_TMP+\".autovfr\"+string(n)+\".log\"" + 
                            crop + ",cut=" + parallel + ",number=n)\n}");
                        sb.AppendLine("if(AMT_PASS == 0) {\n\tAMTOrderedParallel(" +
                            string.Join(",", Enumerable.Range(1, parallel).Select(i => "af(" + i + ")")) +
                            ")\n\tPrefetch(" + parallel + ")\n}");
                        sb.AppendLine("if(AMT_PASS == 1) {\n\tAMT_SOURCE\n\tAMTExec(\"" + concatarg + "\")\n\tAMTExec(\"" + autovfrarg + "\")\n\tTrim(0,-1)\n}");
                    }
                    sb.AppendLine("if(AMT_PASS == 2) { AMT_SOURCE.Its(defp,output=AMT_TMP+\".timecode.txt\") }");
                    videoOutPass = 2;
                    if (filter.EnableCUDA)
                    {
                        sb.AppendLine("OnCPU(2)");
                    }
                }
                sb.AppendLine("AssumeBFF()");
                if (videoOutPass != 0)
                {
                    // 解析フェーズはポストプロセスをスキップ
                    sb.AppendLine("if(AMT_PASS != " + videoOutPass + ") { return last }");
                }
            }
            else
            {
                sb.AppendLine("dsrc");
            }

            // ポストプロセス
            bool enablePostProcessConvert = (filter.EnableResize || filter.EnableTemporalNR ||
                filter.EnableDeband || filter.EnableEdgeLevel);
            if (enablePostProcessConvert || filter.EnableDeblock)
            {
                if (filter.EnableDeblock)
                {
                    // QPClipのOnCPUはGPUメモリ節約のため
                    // dsrcにQTGMCパスと25フレームくらいの時間差でアクセスすることになるので
                    // キャッシュを大量に消費してしまうので、CPU側に逃がす
                    sb.AppendLine("KDeblock(qpclip=dsrc.QPClip().OnCPU(2),quality=" +
                        filter.DeblockQuality + "," +
                        GetDeblockOption(filter.DeblockStrength) + ",sharp=" +
                        filter.DeblockSharpen + ")");
                }
                if (enablePostProcessConvert)
                {
                    sb.AppendLine("ConvertBits(14)");
                    if (filter.EnableResize)
                    {
                        sb.AppendLine("BlackmanResize(" + filter.ResizeWidth + "," + filter.ResizeHeight + ")");
                    }
                    if (filter.EnableTemporalNR)
                    {
                        sb.AppendLine("KTemporalNR(3, 1)");
                    }
                    if (filter.EnableDeband)
                    {
                        sb.AppendLine("KDeband(25, 1, 2, true)");
                    }
                    if (filter.EnableEdgeLevel)
                    {
                        sb.AppendLine("KEdgeLevel(16, 10, 2)");
                    }
                    sb.AppendLine("ConvertBits(" + (overrideSvtAv1BitDepth ? svtAv1BitDepth : 10) + ", dither=0)");
                    sb.AppendLine("if(IsProcess(\"AvsPmod.exe\")) { ConvertBits(8, dither=0) }");
                }
                else if (overrideSvtAv1BitDepth)
                {
                    // ポストプロセスは有効だが ConvertBits(10) が出ない場合は末尾に挿入
                    sb.AppendLine("ConvertBits(" + svtAv1BitDepth + ")");
                }
                sb.AppendLine(filter.EnableCUDA ? "OnCUDA(2, AMT_DEV)" : "Prefetch(4)");
            }
            else if (overrideSvtAv1BitDepth)
            {
                // ポストプロセスが行われないときは最後に挿入
                sb.AppendLine("ConvertBits(" + svtAv1BitDepth + ")");
            }

            return sb.ToString();
        }

    }

    public class CachedAvsScript
    {
        private static MD5 HashProvider = MD5.Create();

        private static uint GetHashCode(byte[] bytes)
        {
            byte[] hash = HashProvider.ComputeHash(bytes);
            return BitConverter.ToUInt32(hash, 0) ^
                BitConverter.ToUInt32(hash, 4) ^
                BitConverter.ToUInt32(hash, 8) ^
                BitConverter.ToUInt32(hash, 12);
        }

        private static string CodeToName(uint code, string cacheRoot)
        {
            return Path.Combine(cacheRoot, code.ToString("X8") + ".avs");
        }

        // settingのスクリプトファイルへのパスを返す
        //（同じスクリプトがあればそのパス、なければ作る）
        public static string GetAvsFilePath(FilterSetting filter, Setting setting, bool overrideBitDepth, string cacheRoot)
        {
            var textBytes = Util.AmatsukazeDefaultEncoding.GetBytes(AvsScriptCreator.FilterToString(filter, setting, overrideBitDepth));
            var code = GetHashCode(textBytes);

            if(Directory.Exists(cacheRoot) == false)
            {
                Directory.CreateDirectory(cacheRoot);
            }

            // 同じファイルを探す
            for (uint newCode = code; ; newCode++)
            {
                var fileName = CodeToName(newCode, cacheRoot);
                if (File.Exists(fileName))
                {
                    // ファイルがある
                    if(File.ReadAllBytes(fileName).SequenceEqual(textBytes))
                    {
                        // 同じファイルだった
                        return fileName;
                    }
                    // 中身が違った
                    continue;
                }
                break;
            }

            // ない場合は作って返す
            for (uint newCode = code; ; newCode++)
            {
                var fileName = CodeToName(newCode, cacheRoot);
                if (File.Exists(fileName))
                {
                    // 同名ファイルがある
                    continue;
                }
                File.WriteAllBytes(fileName, textBytes);
                return fileName;
            }
        }
    }

    // ログ書き込みができなくても処理を続行させる
    public class LogWriter
    {
        private string fileName;
        private Task writeThread;
        private BufferBlock<byte[]> writeQ = new BufferBlock<byte[]>();

        public LogWriter(string fileName)
        {
            this.fileName = fileName;
            this.writeThread = Task.Run(() => { WriteThread(); });
        }

        private void WriteThread()
        {
            var fs = File.Create(fileName);
            Action forceClose = () =>
            {
                if (fs != null)
                {
                    try
                    {
                        fs.Close();
                    }
                    catch (Exception) { }
                    finally
                    {
                        fs = null;
                    }
                }
            };
            while(true)
            {
                var data = writeQ.Receive();
                if(data == null)
                {
                    break;
                }
                int retry = 0;
                while(true)
                {
                    if (fs != null)
                    {
                        try
                        {
                            fs.Write(data, 0, data.Length);
                            fs.Flush();
                            break;
                        }
                        catch (Exception) { }

                        forceClose();
                    }

                    if(retry++ >= 5)
                    {
                        // 十分再試行したら、諦める
                        while (writeQ.TryReceive(out data)) ;
                        break;
                    }

                    // 書き込みに失敗したら少し待ってやり直す
                    Thread.Sleep(3000);

                    try
                    {
                        fs = File.OpenWrite(fileName);
                    }
                    catch (Exception)
                    {
                        fs = null;
                    }
                }
            }
            forceClose();
        }

        public void Close()
        {
            writeQ.Post(null);
            writeThread.Wait();
        }

        public void Write(byte[] array, int offset, int length)
        {
            byte[] data = new byte[length];
            Array.Copy(array, 0, data, 0, length);
            writeQ.Post(data);
        }
    }

    public class FinishActionRunner
    {
        public FinishAction Action { get; private set; }
        public int Seconds { get; private set; }
        public bool NoActionExe { get; private set; }
        public List<String> NoActionExeList { get; private set; }
        private Task Thread;

        private PowerState ActionPowerState {
            get {
                switch(Action)
                {
                    case FinishAction.Suspend:
                        return PowerState.Suspend;
                    case FinishAction.Hibernate:
                        return PowerState.Hibernate;
                }
                throw new NotSupportedException();
            }
        }

        public bool Canceled;

        public FinishActionRunner(FinishAction action, int seconds, bool noActionExe, List<String> noActionExeList, Action exitApplication)
        {
            if(action == FinishAction.None)
            {
                throw new InvalidOperationException("ActionがNoneです");
            }
            Action = action;
            Seconds = seconds;
            NoActionExe = noActionExe;
            NoActionExeList = noActionExeList;
            Thread = Run(exitApplication);
        }

        public static bool CheckNoActionExeExists(List<String> noActionExeList)
        {
            // 現在実行されているProcessModule.Filenameのリストを取得する
            var procs = new List<string>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    procs.Add(Path.GetFileName(p.MainModule.FileName.ToLower()));
                }
                catch (Exception) {
                }
            }

            // procs内の文字列が、NoActionExeList内の文字列が前方一致するかどうかをチェックする
            if (noActionExeList.Any(s => procs.Any(p => p.StartsWith(s.ToLower()))))
            {
                return true;
            }
            return false;
        }

        private async Task Run(Action exitApplication)
        {
            await Task.Delay(Seconds * 1000);

            if (Canceled) return;

            if (NoActionExe)
            {
                if (CheckNoActionExeExists(NoActionExeList)) return;
            }

            if (Action == FinishAction.ExitApplication)
            {
                exitApplication();
            }
            else if(Action == FinishAction.Shutdown)
            {
                Lib.SystemUtility.AdjustToken();
                Lib.SystemUtility.ExitWindowsExNative(Lib.ExitWindows.EWX_POWEROFF, 0);
            }
            else
            {
                SystemUtility.SetSuspendState(ActionPowerState, false, false);
            }
        }
    }

    public class BatchFileRunner
    {
        public string BatchFilePath { get; private set; }
        private Task Thread;
        public bool Canceled;
        public bool Completed { get; private set; }

        public BatchFileRunner(string batchFilePath)
        {
            if (string.IsNullOrEmpty(batchFilePath))
            {
                throw new ArgumentException("バッチファイルパスが指定されていません", nameof(batchFilePath));
            }
            BatchFilePath = batchFilePath;
            Thread = Run();
        }

        private async Task Run()
        {
            try
            {
                Debug.Print($"[BatchFileRunner] 実行開始: '{BatchFilePath}'");
                
                if (Canceled) 
                {
                    Debug.Print($"[BatchFileRunner] キャンセルされました");
                    return;
                }

                if (!File.Exists(BatchFilePath))
                {
                    throw new FileNotFoundException($"バッチファイルが見つかりません: {BatchFilePath}");
                }

                var cmd = Util.IsServerWindows() ? "cmd.exe" : "sh";
                var cmd_opt = Util.IsServerWindows() ? "/C" : "-c";
                var commandLine = cmd_opt + " \"" + BatchFilePath + "\"";
                
                Debug.Print($"[BatchFileRunner] コマンド: '{cmd}' {commandLine}");
                Debug.Print($"[BatchFileRunner] 作業ディレクトリ: '{Directory.GetCurrentDirectory()}'");
                
                var startInfo = new ProcessStartInfo(cmd, commandLine)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Directory.GetCurrentDirectory(),
                    CreateNoWindow = true,
                };

                Debug.Print($"[BatchFileRunner] プロセス開始");
                using (var process = Process.Start(startInfo))
                {
                    if (process != null)
                    {
                        Debug.Print($"[BatchFileRunner] プロセスID: {process.Id}");
                        await Task.Run(() => process.WaitForExit());
                        Debug.Print($"[BatchFileRunner] プロセス終了コード: {process.ExitCode}");
                    }
                    else
                    {
                        Debug.Print($"[BatchFileRunner] プロセス開始に失敗");
                    }
                }

                Completed = true;
                Debug.Print($"[BatchFileRunner] 実行完了");
            }
            catch (Exception ex)
            {
                // ログ出力など、エラーハンドリングを行う
                Debug.Print($"[BatchFileRunner] バッチファイル実行エラー: {ex.Message}");
                Debug.Print($"[BatchFileRunner] スタックトレース: {ex.StackTrace}");
                Completed = true; // エラーでも完了扱いにして次の処理に進む
            }
        }

        public async Task WaitForCompletion()
        {
            if (Thread != null)
            {
                await Thread;
            }
        }

        public void Cancel()
        {
            Canceled = true;
        }
    }

    public static class Extentions
    {
        public static TValue GetOrDefault<TKey, TValue>(
            this IDictionary<TKey, TValue> self,
            TKey key,
            TValue defaultValue = default(TValue))
        {
            TValue value;
            return self.TryGetValue(key, out value) ? value : defaultValue;
        }

        public static T Clamp<T>(this T val, T min, T max) where T : IComparable<T>
        {
            if (val.CompareTo(min) < 0) return min;
            else if (val.CompareTo(max) > 0) return max;
            else return val;
        }
    }

    public class Profile
    {
        private Stopwatch sw = new Stopwatch();

        public Profile()
        {
            sw.Start();
        }

        public void PrintTime(string name)
        {
            System.Diagnostics.Debug.Print(sw.ElapsedMilliseconds + " ms: " + name);
            sw.Restart();
        }
    }
}

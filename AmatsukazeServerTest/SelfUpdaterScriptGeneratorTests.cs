using System.Diagnostics;
using System.IO.Pipes;
using Amatsukaze.Server.Update;
using Xunit;

namespace AmatsukazeServerTest;

public sealed class SelfUpdaterScriptGeneratorTests
{
    [LinuxFact]
    public async Task Linux更新スクリプトは許可規則どおりに配置する()
    {
        using var fixture = new UpdaterFixture("通常 系 空白");
        fixture.CreateStaging();
        fixture.CreateInstalledFiles();
        var generated = fixture.Generate(UpdateOSKind.Linux);

        var result = await RunAsync(fixture, generated.ScriptPath);

        Assert.True(result.ExitCode == 0,
            $"exit={result.ExitCode} stdout={result.Stdout} stderr={result.Stderr}");
        Assert.Equal("new-tool", fixture.Read("exe_files/tool"));
        Assert.Equal("new-root", fixture.Read("AmatsukazeServer.sh"));
        Assert.Equal("new-base", fixture.Read("JL/base.txt"));
        Assert.Equal("mine", fixture.Read("JL/user/mine.lua"));
        Assert.Equal("mine-avs", fixture.Read("avs/mine.avs"));
        Assert.Equal("user-profile", fixture.Read("profile/sample.profile"));
        Assert.Equal("sample-avs", fixture.Read("avs/sample.avs"));
        Assert.Equal("mine-logo", fixture.Read("logo/x.lgd"));
        Assert.Equal("mine-config", fixture.Read("config/settings.xml"));
        Assert.Equal("mine-data", fixture.Read("data/state.dat"));
        Assert.Equal("keep", fixture.Read("exe_files/mytool"));
        Assert.False(fixture.Exists("exe_files/wwwroot/_framework/OLD.HASH.wasm"));
        Assert.Equal("new-index", fixture.Read("exe_files/wwwroot/index.html"));
        Assert.Contains("status=success", File.ReadAllText(generated.ResultPath));
        Assert.Equal(new[] { "1" }, File.ReadAllLines(fixture.AdvancesPath));
        Assert.False(Directory.Exists(fixture.Staging));
        Assert.False(Directory.Exists(generated.BackupDirectory));
        Assert.True(File.Exists(generated.ReadyPath));
    }

    [LinuxFact]
    public async Task 配置失敗時は全変更をバックアップから復元する()
    {
        using var fixture = new UpdaterFixture("rollback");
        fixture.CreateStaging();
        fixture.CreateInstalledFiles();
        var before = fixture.Snapshot();
        var generated = fixture.Generate(UpdateOSKind.Linux,
            new SelfUpdaterScriptOptions(FailAfterPlacedItems: 7));

        var result = await RunAsync(fixture, generated.ScriptPath);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal(before, fixture.Snapshot());
        Assert.Contains("status=rolled_back", File.ReadAllText(generated.ResultPath));
        Assert.True(Directory.Exists(fixture.Staging));
        Assert.True(Directory.Exists(generated.BackupDirectory));
        var created = File.ReadAllText(Path.Combine(generated.BackupDirectory,
            "created_paths.txt"));
        Assert.Contains("JL/user/archive.lua", created);
        Assert.Contains("avs/sample.avs", created);
    }

    [LinuxFact]
    public async Task 待機タイムアウトでは既存ファイルに触れない()
    {
        using var fixture = new UpdaterFixture("timeout");
        fixture.CreateStaging();
        fixture.CreateInstalledFiles();
        var before = fixture.Snapshot();
        var generated = fixture.Generate(UpdateOSKind.Linux,
            new SelfUpdaterScriptOptions(WaitTimeoutSeconds: 1, PollIntervalSeconds: 1),
            serverPid: UpdaterFixture.ServerPid);

        var result = await RunAsync(fixture, generated.ScriptPath, serverIsRunning: true);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(before, fixture.Snapshot());
        Assert.Contains("status=timeout", File.ReadAllText(generated.ResultPath));
        Assert.Contains("error_code=RESTART_TIMEOUT", File.ReadAllText(generated.ResultPath));
        Assert.Equal(new[] { "1" }, File.ReadAllLines(fixture.AdvancesPath));
        Assert.True(Directory.Exists(fixture.Staging));
    }

    [Fact]
    public void 生成スクリプトは許可リストを二重定義しない()
    {
        using var fixture = new UpdaterFixture("policy");
        fixture.CreateStaging();

        var generated = fixture.Generate(UpdateOSKind.Linux);
        var script = File.ReadAllText(generated.ScriptPath);

        Assert.Contains("place_file 'exe_files/tool'", script);
        Assert.Contains("place_addition 'profile/sample.profile'", script);
        Assert.Contains("place_wwwroot", script);
        Assert.DoesNotContain("logo/archive.lgd", script);
        Assert.DoesNotContain("data/archive.dat", script);
    }

    [Fact]
    public void Windows更新スクリプトはCRLFと安全な定数を使う()
    {
        using var fixture = new UpdaterFixture("batch");
        fixture.CreateWindowsStaging();

        var generated = fixture.Generate(UpdateOSKind.Windows);
        var bytes = File.ReadAllBytes(generated.ScriptPath);
        var script = File.ReadAllText(generated.ScriptPath);

        Assert.DoesNotContain("\n", script.Replace("\r\n", string.Empty));
        Assert.StartsWith("@echo off\r\nchcp 65001", script);
        Assert.Equal((byte)'@', bytes[0]);
        Assert.Contains("ROBOCOPY_SUCCESS_MAX=7", script);
        Assert.Contains("ROBOCOPY_FAILURE_MIN=8", script);
        Assert.Contains("if not exist \"%RESTART_EXE%\"", script);
        Assert.Contains("call :place_file \"exe_files\\tool.exe\"", script);
        Assert.DoesNotContain("data\\archive.dat", script);
        Assert.True(bytes.Length > 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void プロセス名フォールバックは既定で有効で明示的に無効化できる(bool windows)
    {
        var os = windows ? UpdateOSKind.Windows : UpdateOSKind.Linux;
        using var fixture = new UpdaterFixture("process fallback");
        if (os == UpdateOSKind.Windows) fixture.CreateWindowsStaging();
        else fixture.CreateStaging();

        var generated = SelfUpdaterScriptGenerator.Generate(fixture.AppRoot, 999999,
            fixture.Prepared, "1234abcd", os, fixture.GeneratedAt);
        var defaultScript = File.ReadAllText(generated.ScriptPath);
        var fallback = os == UpdateOSKind.Windows
            ? "$_.ProcessName -in" : "pgrep -f";
        var pidCheck = os == UpdateOSKind.Windows
            ? "$_.Id -eq $serverPid -and $path -eq $env:RESTART_EXE"
            : "kill -0 \"$SERVER_PID\"";
        Assert.Contains(fallback, defaultScript);
        Assert.Contains(pidCheck, defaultScript);
        if (windows) Assert.Contains("[IO.Path]::GetDirectoryName($path).TrimEnd([char]92) -in $installDirs", defaultScript);

        generated = fixture.Generate(os);
        var isolatedScript = File.ReadAllText(generated.ScriptPath);
        Assert.DoesNotContain(fallback, isolatedScript);
        Assert.Contains(pidCheck, isolatedScript);
    }

    [WindowsFact]
    public async Task Windowsは日本語パスと読み取り専用ファイルを配置し別導入を待たない()
    {
        using var fixture = new UpdaterFixture("日本語 & 更新 (空白)");
        fixture.CreateWindowsStaging();
        const string dll = "exe_files/msvcp140.dll";
        const string script = "JL/JL_ATX(ファイル分割).txt";
        fixture.Write(dll, "old-runtime");
        fixture.Write(script, "old-jls");
        fixture.WriteStaging(dll, "new-runtime");
        fixture.WriteStaging(script, "new-jls");
        fixture.WriteStaging("JL/user/新規 & 規則.txt", "new-rule");
        File.SetAttributes(fixture.InstalledPath(dll), FileAttributes.ReadOnly | FileAttributes.Archive);

        var separate = Path.Combine(fixture.AppRoot, "別導入", "exe_files");
        Directory.CreateDirectory(separate);
        var pipeName = "amatsukaze-restart-" + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut);
        var restartProbe = Path.Combine(fixture.Root, "再起動の引数.ps1");
        File.WriteAllText(restartProbe, """
            param([string]$pipeName, [string]$value, [string]$suffix, [string]$resultPath)
            $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, [IO.Pipes.PipeDirection]::InOut)
            $pipe.Connect()
            $writer = [IO.StreamWriter]::new($pipe, [Text.UTF8Encoding]::new($false), 1024, $true)
            $writer.AutoFlush = $true
            $writer.WriteLine($PID)
            try {
                $writer.WriteLine($value)
                $writer.WriteLine($suffix)
                $writer.WriteLine(([IO.File]::ReadAllLines($resultPath) -match '^status=')[0])
            } finally {
                $reader = [IO.StreamReader]::new($pipe)
                $null = $reader.ReadLine()
                $pipe.Dispose()
            }
            """);
        var restartExe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        const string value = "日本語 & (空白) %root%!\\";
        const string suffix = "C:\\別のパス\\";
        var resultPath = Path.Combine(fixture.AppRoot, ".amatsukaze_update", "result.txt");
        var restart = new RestartCommandLine(restartExe,
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", restartProbe, pipeName, value, suffix, resultPath]);
        var externalCli = Path.Combine(separate, "AmatsukazeCLI.exe");
        File.Copy(SystemCmd, externalCli);
        using var independent = Process.Start(new ProcessStartInfo
        {
            FileName = externalCli,
            Arguments = "/d /s /c \"echo ready&set /p done=\"",
            WorkingDirectory = separate,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = System.Text.Encoding.ASCII,
        })!;

        try
        {
            Assert.Equal("ready", await independent.StandardOutput.ReadLineAsync());
            Assert.Equal("AmatsukazeCLI", independent.ProcessName, ignoreCase: true);
            var generated = fixture.GenerateWindows(new SelfUpdaterScriptOptions(), restart);
            using var updater = SelfUpdaterLauncher.Start(generated.ScriptPath, UpdateOSKind.Windows);
            await updater.WaitForExitAsync();

            AssertWindowsExitCode(0, updater, generated);
            await pipe.WaitForConnectionAsync();
            using (var reader = new StreamReader(pipe, System.Text.Encoding.UTF8, leaveOpen: true))
            using (var child = Process.GetProcessById(int.Parse((await reader.ReadLineAsync())!,
                System.Globalization.CultureInfo.InvariantCulture)))
            {
                try
                {
                    Assert.Equal(value, await reader.ReadLineAsync());
                    Assert.Equal(suffix, await reader.ReadLineAsync());
                    Assert.Equal("status=success", await reader.ReadLineAsync());
                }
                finally
                {
                    using var writer = new StreamWriter(pipe, new System.Text.UTF8Encoding(false), leaveOpen: true)
                    {
                        AutoFlush = true,
                    };
                    await writer.WriteLineAsync("終了");
                    await child.WaitForExitAsync();
                }
                Assert.Equal(0, child.ExitCode);
            }
            Assert.False(independent.HasExited);
            Assert.Equal("new-runtime", fixture.Read(dll));
            Assert.Equal("new-jls", fixture.Read(script));
            Assert.Equal("new-rule", fixture.Read("JL/user/新規 & 規則.txt"));
            Assert.Equal("new-index", fixture.Read("exe_files/wwwroot/index.html"));
            Assert.Contains("status=success", File.ReadAllText(generated.ResultPath));
            Assert.Contains(fixture.AppRoot, File.ReadAllText(generated.ResultPath));
            Assert.True(File.Exists(generated.ReadyPath));
            var log = File.ReadAllText(generated.LogPath);
            Assert.Contains("ready=" + generated.ReadyPath, log);
            Assert.Contains("process=" + restartExe, log);
            Assert.False(Directory.Exists(fixture.Staging));
            Assert.False(Directory.Exists(generated.BackupDirectory));
        }
        finally
        {
            independent.StandardInput.Close();
            await independent.WaitForExitAsync();
        }
    }

    [WindowsTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Windowsの配置失敗で内容と読み取り専用属性を復元する(bool replaceWwwroot)
    {
        using var fixture = new UpdaterFixture("日本語 & 復旧");
        const string dll = "exe_files/msvcp140.dll";
        const string script = "JL/JL_ATX(ファイル分割).txt";
        fixture.Write(dll, "old-runtime");
        fixture.Write(script, "old-jls");
        fixture.Write("exe_files/wwwroot/index.html", "old-index");
        fixture.Write("exe_files/wwwroot/_framework/old.wasm", "old-application");
        if (replaceWwwroot) fixture.WriteStaging("exe_files/wwwroot/index.html", "new-index");
        fixture.WriteStaging(dll, "new-runtime");
        fixture.WriteStaging(script, "new-jls");
        fixture.WriteStaging("JL/user/新規 & 規則.txt", "new-rule");
        var attributes = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive;
        File.SetAttributes(fixture.InstalledPath(dll), attributes);
        var before = fixture.Snapshot();

        var restart = new RestartCommandLine(Path.Combine(fixture.Root, "存在しない.exe"), []);
        var generated = fixture.GenerateWindows(new SelfUpdaterScriptOptions(
            FailAfterPlacedItems: replaceWwwroot ? 4 : 3, UseProcessNameFallback: false), restart);
        using var updater = SelfUpdaterLauncher.Start(generated.ScriptPath, UpdateOSKind.Windows);
        await updater.WaitForExitAsync();

        AssertWindowsExitCode(3, updater, generated);
        Assert.Contains("status=rolled_back", File.ReadAllText(generated.ResultPath));
        Assert.Contains("error_code=PLACE_FAILED", File.ReadAllText(generated.ResultPath));
        Assert.Equal(before, fixture.Snapshot());
        Assert.Equal(attributes, File.GetAttributes(fixture.InstalledPath(dll)));
        Assert.True(Directory.Exists(fixture.Staging));
        Assert.True(Directory.Exists(generated.BackupDirectory));
    }

    [WindowsFact]
    public async Task Windowsは再起動に失敗した場合に公開済みの結果を失敗へ更新する()
    {
        using var fixture = new UpdaterFixture("再起動先なし");
        fixture.CreateWindowsStaging();
        var restart = new RestartCommandLine(Path.Combine(fixture.Root, "存在しない.exe"), []);
        var generated = fixture.GenerateWindows(new SelfUpdaterScriptOptions(), restart);
        using var updater = SelfUpdaterLauncher.Start(generated.ScriptPath, UpdateOSKind.Windows);
        await updater.WaitForExitAsync();

        AssertWindowsExitCode(3, updater, generated);
        Assert.Equal("new-tool", fixture.Read("exe_files/tool.exe"));
        Assert.Contains("status=failed", File.ReadAllText(generated.ResultPath));
        Assert.Contains("error_code=RESTART_FAILED", File.ReadAllText(generated.ResultPath));
        Assert.Contains("code=RESTART_FAILED reason=not_found", File.ReadAllText(generated.LogPath));
    }

    private static string SystemCmd => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    private static void AssertWindowsExitCode(int expected, Process updater, GeneratedSelfUpdater generated)
    {
        var log = File.Exists(generated.LogPath) ? File.ReadAllText(generated.LogPath) : "(ログなし)";
        Assert.True(expected == updater.ExitCode, $"exit={updater.ExitCode}, expected={expected}\n{log}");
    }

    [Fact]
    public void 引用符を安全に埋め込めない場合は生成を拒否する()
    {
        using var fixture = new UpdaterFixture("quote");
        fixture.CreateStaging();
        var prepared = fixture.Prepared with
        {
            RestartCommandLine = new RestartCommandLine("/tmp/has'quote", []),
        };

        var exception = Assert.Throws<UpdatePreparationException>(() =>
            SelfUpdaterScriptGenerator.Generate(fixture.AppRoot, 999999, prepared,
                "1234abcd", UpdateOSKind.Linux, fixture.GeneratedAt));

        Assert.Equal("UNSAFE_SCRIPT_ARGUMENT", exception.Code);
    }

    [LinuxFact]
    public async Task 再起動実行ファイルが無い場合は配置後に失敗を記録する()
    {
        using var fixture = new UpdaterFixture("restart missing");
        fixture.CreateStaging();
        fixture.CreateInstalledFiles();
        var prepared = fixture.Prepared with
        {
            RestartCommandLine = new RestartCommandLine(
                Path.Combine(fixture.Root, "存在しないサーバー"), []),
        };
        var generated = SelfUpdaterScriptGenerator.Generate(fixture.AppRoot, 999999,
            prepared, "1234abcd", UpdateOSKind.Linux, fixture.GeneratedAt,
            new SelfUpdaterScriptOptions(UseProcessNameFallback: false));

        var result = await RunAsync(fixture, generated.ScriptPath);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal("new-tool", fixture.Read("exe_files/tool"));
        var resultText = File.ReadAllText(generated.ResultPath);
        Assert.Contains("status=failed", resultText);
        Assert.Contains("error_code=RESTART_FAILED", resultText);
        Assert.Contains("reason=not_executable", File.ReadAllText(generated.LogPath));
    }

    private static async Task<ProcessResult> RunAsync(UpdaterFixture fixture, string scriptPath,
        bool serverIsRunning = false)
    {
        // 生成されたシェルは経過秒を自分で加算する。試験ではsleepを記録だけにし、
        // kill -0には停止待ちと再起動後のそれぞれで決まった応答を返す。
        var shellEnvironment = Path.Combine(fixture.Root, "仮想時計.sh");
        await File.WriteAllTextAsync(shellEnvironment, """
            sleep() { printf '%s\n' "$1" >> "$AMT_TEST_ADVANCES"; }
            kill() {
                if [ "$1" != '-0' ]; then
                    printf '未対応のkill呼び出し\n' >&2
                    return 1
                fi
                if [ "$2" = "$AMT_TEST_SERVER_PID" ]; then
                    [ "$AMT_TEST_SERVER_RUNNING" = 1 ]
                    return
                fi
                return 0
            }
            """.ReplaceLineEndings("\n"));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "bash",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
                UseShellExecute = false,
            },
        };
        process.StartInfo.ArgumentList.Add(scriptPath);
        process.StartInfo.Environment["BASH_ENV"] = shellEnvironment;
        process.StartInfo.Environment["AMT_TEST_ADVANCES"] = fixture.AdvancesPath;
        process.StartInfo.Environment["AMT_TEST_SERVER_PID"] = UpdaterFixture.ServerPid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        process.StartInfo.Environment["AMT_TEST_SERVER_RUNNING"] = serverIsRunning ? "1" : "0";
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(process.WaitForExitAsync(), stdout, stderr);
        return new ProcessResult(process.ExitCode, await stdout, await stderr);
    }

    private sealed record ProcessResult(int ExitCode, string Stdout, string Stderr);

    private sealed class UpdaterFixture : IDisposable
    {
        public const long ServerPid = 999999;
        public string Root { get; }
        public string AdvancesPath => Path.Combine(Root, "仮想時計の経過秒.txt");
        public string AppRoot { get; }
        public string Staging { get; }
        public DateTime GeneratedAt { get; } = new DateTime(2026, 8, 12, 1, 23, 45,
            DateTimeKind.Utc);
        public PreparedSelfUpdate Prepared => new(
            Path.Combine(AppRoot, ".amatsukaze_update"), Staging, "1.0.8.8",
            new RestartCommandLine("/bin/true", []));

        public UpdaterFixture(string name)
        {
            Root = Path.Combine(Path.GetTempPath(), "amatsukaze-p4b-" + name + "-" +
                Guid.NewGuid().ToString("N"));
            AppRoot = Path.Combine(Root, "app root");
            Staging = Path.Combine(AppRoot, ".amatsukaze_update", "staging");
            Directory.CreateDirectory(Staging);
        }

        public void CreateStaging()
        {
            WriteStaging("AmatsukazeServer.sh", "new-root");
            WriteStaging("exe_files/tool", "new-tool");
            WriteStaging("exe_files/wwwroot/index.html", "new-index");
            WriteStaging("JL/base.txt", "new-base");
            WriteStaging("JL/user/archive.lua", "archive-user");
            WriteStaging("avs/sample.avs", "sample-avs");
            WriteStaging("profile/sample.profile", "sample-profile");
            WriteStaging("scripts/install.sh", "new-script");
            WriteStaging("logo/archive.lgd", "ignored-logo");
            WriteStaging("data/archive.dat", "ignored-data");
        }

        public void CreateWindowsStaging()
        {
            WriteStaging("AmatsukazeServer.bat", "new-root");
            WriteStaging("exe_files/tool.exe", "new-tool");
            WriteStaging("exe_files/wwwroot/index.html", "new-index");
            WriteStaging("profile/sample.profile", "sample-profile");
            WriteStaging("data/archive.dat", "ignored-data");
        }

        public void CreateInstalledFiles()
        {
            Write("AmatsukazeServer.sh", "old-root");
            Write("exe_files/tool", "old-tool");
            Write("exe_files/mytool", "keep");
            Write("exe_files/wwwroot/index.html", "old-index");
            Write("exe_files/wwwroot/_framework/OLD.HASH.wasm", "old-wasm");
            Write("JL/base.txt", "old-base");
            Write("JL/user/mine.lua", "mine");
            Write("avs/mine.avs", "mine-avs");
            Write("profile/sample.profile", "user-profile");
            Write("logo/x.lgd", "mine-logo");
            Write("config/settings.xml", "mine-config");
            Write("data/state.dat", "mine-data");
        }

        public GeneratedSelfUpdater Generate(UpdateOSKind os,
            SelfUpdaterScriptOptions? options = null, long serverPid = ServerPid) =>
            SelfUpdaterScriptGenerator.Generate(AppRoot, serverPid, Prepared, "1234abcd",
                os, GeneratedAt, (options ?? new SelfUpdaterScriptOptions()) with
                { UseProcessNameFallback = false });

        public GeneratedSelfUpdater GenerateWindows(SelfUpdaterScriptOptions options,
            RestartCommandLine restart) =>
            SelfUpdaterScriptGenerator.Generate(AppRoot, 0, Prepared with
            {
                RestartCommandLine = restart,
            }, "1234abcd", UpdateOSKind.Windows, GeneratedAt, options);

        public string Snapshot() => string.Join("\n", Directory.EnumerateFiles(AppRoot, "*",
                SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + ".amatsukaze_update" +
                Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => Path.GetRelativePath(AppRoot, path).Replace('\\', '/') + "=" +
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    File.ReadAllBytes(path)))));

        public bool Exists(string relative) => File.Exists(Path.Combine(AppRoot,
            relative.Replace('/', Path.DirectorySeparatorChar)));

        public string Read(string relative) => File.ReadAllText(Path.Combine(AppRoot,
            relative.Replace('/', Path.DirectorySeparatorChar)));

        public string InstalledPath(string relative) =>
            Path.Combine(AppRoot, relative.Replace('/', Path.DirectorySeparatorChar));

        public void Write(string relative, string content)
        {
            var path = InstalledPath(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        public void WriteStaging(string relative, string content)
        {
            var path = Path.Combine(Staging, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        public void Dispose()
        {
            if (!Directory.Exists(Root)) return;
            if (OperatingSystem.IsWindows())
            {
                foreach (var path in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                }
            }
            Directory.Delete(Root, true);
        }
    }
}

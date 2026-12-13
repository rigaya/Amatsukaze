using Amatsukaze.Server;
using Xunit;

namespace AmatsukazeServerTest;

public class TranscodeWorkerTests
{
    [Theory]
    [InlineData(ProcMode.Batch)]
    [InlineData(ProcMode.AutoBatch)]
    [InlineData(ProcMode.Test)]
    public void エンコードは出力先にEncログを生成する(ProcMode mode)
    {
        Assert.Equal("output/program-enc.log", TranscodeWorker.GetOutputLogPath(mode, "output/program", false, false));
    }

    [Theory]
    [InlineData(ProcMode.CMCheck)]
    [InlineData(ProcMode.TrimAdjust)]
    public void CM解析は出力先にCMログを生成する(ProcMode mode)
    {
        Assert.Equal("output/program-cm.log", TranscodeWorker.GetOutputLogPath(mode, "output/program", false, true));
    }

    [Theory]
    [InlineData(ProcMode.DrcsCheck)]
    [InlineData(ProcMode.FilterAdjust)]
    public void DRCSチェックとTS解析は出力先ログを生成しない(ProcMode mode)
    {
        Assert.Null(TranscodeWorker.GetOutputLogPath(mode, "output/program", false, true));
    }

    [Fact]
    public void フィルタ調整はTS解析に必要な入力の引数だけを渡す()
    {
        var fixture = new RestQueueTestFixture();
        var setting = new Setting { SchedulingEnabled = true, ChapterExePath = "chapter.exe", JoinLogoScpPath = "join_logo_scp.exe" };
        var profile = ServerSupport.NormalizeProfile(null!);
        profile.EnablePmtCut = true;
        profile.PmtCutHeadRate = 25;
        profile.PmtCutTailRate = 75;
        profile.H264Deocder = DecoderType.CUVID;
        string args = fixture.Server.MakeAmatsukazeArgs(
            ProcMode.FilterAdjust, profile, setting, "作業先", false,
            "入力.ts", "コピー元.ts", "出力.mkv", "出力.json", VideoStreamFormat.H264,
            3088, ["logo.lgd"], true, "JL.txt", "JLS", "CE", "trim.avs", "div.txt", "再開先", null, "bat",
            "10", "20", 0);

        Assert.Contains(" --mode ts_analyze ", args);
        Assert.Contains(@" -i ""入力.ts"" -s 3088 ", args);
        Assert.Contains(@" --original-input-file ""コピー元.ts""", args);
        Assert.Contains(" --resource-manager 10:20", args);
        Assert.Contains(" --pmt-cut 0.25:0.75", args);
        Assert.Contains(" --h264decoder CUVID", args);
        Assert.Contains(@" -w ""作業先"" --no-remove-tmp", args);
        foreach (string option in new[] { " --chapter", " --jls", " --logo", " --auto-logo", " --trimavs", " --divfile", " --resume-dir", " --subtitles", " -o " })
            Assert.DoesNotContain(option, args);
        Assert.Equal(CheckType.TS, ProcMode.FilterAdjust.GetCheckLogType());
    }

    [Fact]
    public void エンコードログ無効時は出力先ログを生成しない()
    {
        Assert.Null(TranscodeWorker.GetOutputLogPath(ProcMode.Batch, "output/program", true, false));
    }

    [Fact]
    public void CM解析ログ無効時は出力先ログを生成しない()
    {
        Assert.Null(TranscodeWorker.GetOutputLogPath(ProcMode.CMCheck, "output/program", false, false));
    }

    [Fact]
    public void エンコードログ無効時もCM解析ログは生成できる()
    {
        Assert.Equal("output/program-cm.log",
            TranscodeWorker.GetOutputLogPath(ProcMode.CMCheck, "output/program", true, true));
    }

    [Theory]
    [InlineData(ProcMode.Batch, @"C:\input\program.ts.amt_analysis.dat")]
    [InlineData(ProcMode.AutoBatch, @"C:\input\program.ts.amt_analysis.dat")]
    [InlineData(ProcMode.CMCheck, @"C:\input\program.ts.amt_analysis.dat")]
    [InlineData(ProcMode.TrimAdjust, @"C:\input\program.ts.amt_analysis.dat")]
    [InlineData(ProcMode.Test, null)]
    public void GetAnalysisCachePath_ReturnsPathNextToSourceFileForSupportedModes(ProcMode mode, string? expectedPath)
    {
        var item = new QueueItem { Mode = mode, SrcPath = @"C:\input\program.ts" };

        Assert.Equal(expectedPath, TranscodeWorker.GetAnalysisCachePath(item));
    }

    [Fact]
    public void GetMoveListIncludesAnalysisCache()
    {
        using var temp = new TemporaryDirectory();
        string sourceDir = Path.Combine(temp.Root, "source");
        string destinationDir = Path.Combine(temp.Root, "destination");
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(destinationDir);
        string tsPath = Path.Combine(sourceDir, "program.ts");
        string cachePath = tsPath + ".amt_analysis.dat";
        File.WriteAllText(tsPath, "ts");
        File.WriteAllText(cachePath, "cache");

        var moveList = ServerSupport.GetMoveList(tsPath, destinationDir, withEDCB: false);

        Assert.Contains(moveList, item => item.SrcPath == cachePath
            && item.DstPath == Path.Combine(destinationDir, Path.GetFileName(cachePath)));
    }

    [Fact]
    public void DeleteTSFileDeletesAnalysisCache()
    {
        using var temp = new TemporaryDirectory();
        string tsPath = Path.Combine(temp.Root, "program.ts");
        string cachePath = tsPath + ".amt_analysis.dat";
        File.WriteAllText(tsPath, "ts");
        File.WriteAllText(cachePath, "cache");

        ServerSupport.DeleteTSFile(tsPath, withEDCB: false);

        Assert.False(File.Exists(tsPath));
        Assert.False(File.Exists(cachePath));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(),
            "amatsukaze-analysis-cache-test-" + Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Root);

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}

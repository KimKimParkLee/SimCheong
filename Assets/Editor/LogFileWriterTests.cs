using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

// 앱 로그를 파일로 남기는 LogFileWriter의 줄 형식, 크기 상한, 오래된 파일 정리를 확인한다.
// 폰에서 실제로 파일이 남는지는 폰에서만 알 수 있다.
public class LogFileWriterTests
{
    private GameObject host;
    private LogFileWriter logger;
    private StringWriter output;

    [SetUp]
    public void SetUp()
    {
        host = new GameObject("LogFileWriterTest");
        logger = host.AddComponent<LogFileWriter>(); // 에디트 모드라 Awake가 불리지 않아 실제 파일은 열리지 않는다
        output = new StringWriter();
    }

    [TearDown]
    public void TearDown()
    {
        logger.End();
        UnityEngine.Object.DestroyImmediate(host);
    }

    [Test]
    public void FormatEntry_InfoIsOneLineWithoutStack()
    {
        string text = LogFileWriter.FormatEntry(new DateTime(2026, 11, 9, 18, 50, 13, 404), LogType.Log, "[B 진단] 탐지 1", "Foo:Bar()\nBaz:Qux()\n");

        Assert.That(text, Is.EqualTo("18:50:13.404 I [B 진단] 탐지 1" + Environment.NewLine));
    }

    [Test]
    public void FormatEntry_ExceptionKeepsIndentedStack()
    {
        string text = LogFileWriter.FormatEntry(new DateTime(2026, 11, 9, 18, 0, 0), LogType.Exception, "NullReferenceException", "Foo:Bar()\r\nBaz:Qux()\n");
        string[] lines = text.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);

        Assert.That(lines, Is.EqualTo(new[] { "18:00:00.000 X NullReferenceException", "    Foo:Bar()", "    Baz:Qux()" }));
    }

    [Test]
    public void Begin_WritesDebugLogsUntilEnd()
    {
        logger.Begin(output);
        Debug.Log("로그 파일 테스트 1");
        Debug.LogWarning("로그 파일 테스트 2");
        logger.End();
        Debug.Log("로그 파일 테스트 3");

        string text = output.ToString();
        StringAssert.Contains(" I 로그 파일 테스트 1", text);
        StringAssert.Contains(" W 로그 파일 테스트 2", text);
        StringAssert.DoesNotContain("로그 파일 테스트 3", text);
    }

    [Test]
    public void Begin_StopsAtSizeCapAndSaysWhy()
    {
        logger.Begin(output, maxCharsPerFile: 200);
        for (int i = 0; i < 20; i++) Debug.Log($"크기 상한 테스트 {i}");

        Assert.That(logger.IsWriting, Is.False, "상한을 넘으면 기록을 멈춘다");
        StringAssert.Contains("파일 크기 상한", output.ToString());
        StringAssert.DoesNotContain("크기 상한 테스트 19", output.ToString());
    }

    [Test]
    public void PruneOldFiles_KeepsNewestByName_AndLeavesOtherFiles()
    {
        string dir = Path.Combine(Path.GetTempPath(), "SimCheongLogTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string[] names = { "log_20261109_180000.txt", "log_20261109_184408.txt", "log_20261108_214503.txt", "log_20261109_190000.txt" };
            foreach (string n in names) File.WriteAllText(Path.Combine(dir, n), "x");
            File.WriteAllText(Path.Combine(dir, "metrics_20261101_000000.csv"), "x");

            LogFileWriter.PruneOldFiles(dir, 2);

            string[] left = Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.That(left, Is.EqualTo(new[] { "log_20261109_184408.txt", "log_20261109_190000.txt", "metrics_20261101_000000.csv" }));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

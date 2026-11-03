using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

// #43(B-4): 측정 로거의 CSV 형식과 집계, 실패 처리를 검증한다. 실제 파일과 프로파일러는 쓰지 않는다.
public class MetricsLoggerTests
{
    private const float Frame = 1f / 30f;

    private StringWriter output;
    private MetricsRecorder recorder;
    private float now;

    [SetUp]
    public void SetUp()
    {
        output = new StringWriter(CultureInfo.InvariantCulture);
        now = 100f;
        recorder = new MetricsRecorder(output, FakeMemory, now);
    }

    [Test]
    public void FirstLineIsColumnHeader()
    {
        Assert.AreEqual(MetricsRecorder.ColumnHeader, Lines()[0]);
    }

    [Test]
    public void EveryRowHasSameColumnCountAsHeader()
    {
        recorder.AddDetection(now, 1f, 2f, 3f, 4f, 10f);
        RunFrames(31);

        int columns = MetricsRecorder.ColumnHeader.Split(',').Length;
        string[] lines = Lines();
        Assert.That(lines.Length, Is.EqualTo(3));
        foreach (string line in lines) Assert.AreEqual(columns, line.Split(',').Length, line);
    }

    [Test]
    public void NoFrameRowBeforeSampleInterval()
    {
        RunFrames(20);

        Assert.AreEqual(1, Lines().Length);
    }

    [Test]
    public void FrameRowReportsAverageFpsAndMemory()
    {
        RunFrames(31);

        string[] row = Row("frame");
        Assert.AreEqual(30f, Number(row, "fps"), 0.5f);
        Assert.AreEqual(1000f / 30f, Number(row, "worst_frame_ms"), 0.1f);
        Assert.AreEqual("0", Cell(row, "detections"));
        Assert.AreEqual(100f, Number(row, "allocated_mb"), 0.05f);
        Assert.AreEqual(200f, Number(row, "reserved_mb"), 0.05f);
        Assert.AreEqual(50f, Number(row, "managed_mb"), 0.05f);
    }

    [Test]
    public void WorstFrameKeepsSlowestFrameInWindow()
    {
        now += 0.2f;
        recorder.AddFrame(now, 0.2f);
        RunFrames(30);

        Assert.AreEqual(200f, Number(Row("frame"), "worst_frame_ms"), 0.1f);
    }

    [Test]
    public void DetectionRowKeepsValuesInTheirColumns()
    {
        recorder.AddDetection(now, 1.5f, 2.5f, 3.5f, 4.5f, 12f);

        string[] row = Row("detect");
        Assert.AreEqual(1.5f, Number(row, "preprocess_ms"), 0.01f);
        Assert.AreEqual(2.5f, Number(row, "stock_ms"), 0.01f);
        Assert.AreEqual(3.5f, Number(row, "custom_ms"), 0.01f);
        Assert.AreEqual(4.5f, Number(row, "postprocess_ms"), 0.01f);
        Assert.AreEqual(12f, Number(row, "total_ms"), 0.01f);
        Assert.AreEqual("", Cell(row, "fps"));
        Assert.AreEqual("", Cell(row, "allocated_mb"));
    }

    [Test]
    public void DetectionCountBelongsToItsWindow()
    {
        recorder.AddDetection(now, 1f, 1f, 1f, 1f, 4f);
        recorder.AddDetection(now, 1f, 1f, 1f, 1f, 4f);
        RunFrames(31);
        RunFrames(31);

        string[][] rows = Lines().Skip(1).Where(l => l.StartsWith("frame")).Select(l => l.Split(',')).ToArray();
        Assert.AreEqual(2, rows.Length);
        Assert.AreEqual("2", Cell(rows[0], "detections"));
        Assert.AreEqual("0", Cell(rows[1], "detections"));
    }

    [Test]
    public void ResetWindowExcludesPausedTime()
    {
        RunFrames(10);

        now += 60f;
        recorder.ResetWindow(now);
        RunFrames(31);

        string[] row = Row("frame");
        Assert.AreEqual(30f, Number(row, "fps"), 0.5f);
        Assert.AreEqual(1000f / 30f, Number(row, "worst_frame_ms"), 0.1f);
    }

    [Test]
    public void NumbersUseDotRegardlessOfDeviceLanguage()
    {
        CultureInfo original = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
            recorder.AddDetection(now, 1.5f, 2.5f, 3.5f, 4.5f, 12f);
            RunFrames(31);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }

        int columns = MetricsRecorder.ColumnHeader.Split(',').Length;
        foreach (string line in Lines()) Assert.AreEqual(columns, line.Split(',').Length, line);
        Assert.AreEqual("1.5", Cell(Row("detect"), "preprocess_ms"));
    }

    [Test]
    public void ReportDetectionWithoutLoggerDoesNothing()
    {
        Assert.DoesNotThrow(() => MetricsLogger.ReportDetection(1f, 2f, 3f, 4f, 10f));
    }

    [Test]
    public void WriteFailureStopsLoggingWithoutThrowing()
    {
        var host = new GameObject("#43 Logger");
        host.SetActive(false);
        var logger = host.AddComponent<MetricsLogger>();
        var failing = new FailingWriter();
        try
        {
            logger.Begin(failing, FakeMemory, 0f);
            failing.FailFromNowOn = true;

            Assert.DoesNotThrow(() => MetricsLogger.ReportDetection(1f, 2f, 3f, 4f, 10f));
            int attempts = failing.WriteAttempts;

            Assert.DoesNotThrow(() => MetricsLogger.ReportDetection(1f, 2f, 3f, 4f, 10f));
            Assert.AreEqual(attempts, failing.WriteAttempts, "실패한 뒤에는 더 쓰지 않아야 한다.");
        }
        finally
        {
            logger.End();
            UnityEngine.Object.DestroyImmediate(host);
        }
    }

    private void RunFrames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            now += Frame;
            recorder.AddFrame(now, Frame);
        }
    }

    private string[] Lines()
    {
        return output.ToString().Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);
    }

    private string[] Row(string kind)
    {
        return Lines().First(l => l.StartsWith(kind + ",")).Split(',');
    }

    private static string Cell(string[] row, string column)
    {
        return row[Array.IndexOf(MetricsRecorder.ColumnHeader.Split(','), column)];
    }

    private static float Number(string[] row, string column)
    {
        return float.Parse(Cell(row, column), CultureInfo.InvariantCulture);
    }

    private static MetricsMemory FakeMemory()
    {
        const long mb = 1024 * 1024;
        return new MetricsMemory(100 * mb, 200 * mb, 50 * mb);
    }

    private class FailingWriter : TextWriter
    {
        public bool FailFromNowOn;
        public int WriteAttempts;

        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string value)
        {
            WriteAttempts++;
            if (FailFromNowOn) throw new IOException("디스크 가득 참");
        }
    }
}

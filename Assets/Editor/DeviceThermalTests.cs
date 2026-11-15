using NUnit.Framework;

// A-18: 온도 로그 문구. 실제 값 읽기는 안드로이드에서만 되므로 Buddy3 로그로 확인한다.
public class DeviceThermalTests
{
    [Test]
    public void FormatLog_AllValues()
    {
        string line = DeviceThermal.FormatLog(532.06f, new ThermalReading(38.4f, 1, 0.623f));
        Assert.That(line, Is.EqualTo("[A 온도] t=532.1s 배터리 38.4°C 발열 단계 1(약함) 여유 0.62"));
    }

    [Test]
    public void FormatLog_MissingValuesShowNone()
    {
        string line = DeviceThermal.FormatLog(10f, ThermalReading.Empty);
        Assert.That(line, Is.EqualTo("[A 온도] t=10.0s 배터리 없음 발열 단계 없음 여유 없음"));
    }

    [Test]
    public void FormatLog_BatteryOnlyOnOldAndroid()
    {
        // API 28 이하: 발열 단계·여유가 없다
        string line = DeviceThermal.FormatLog(3f, new ThermalReading(31f, null, null));
        Assert.That(line, Is.EqualTo("[A 온도] t=3.0s 배터리 31.0°C 발열 단계 없음 여유 없음"));
    }

    [TestCase(0, "없음")]
    [TestCase(3, "심함")]
    [TestCase(6, "종료")]
    [TestCase(9, "알 수 없음")]
    public void StatusName_MatchesAndroidThermalStatus(int status, string expected)
    {
        Assert.That(DeviceThermal.StatusName(status), Is.EqualTo(expected));
    }

    // #166 찬빈 리뷰: 값 하나가 실패해도 그 값만 끄고 나머지는 계속 읽는다.
    [Test]
    public void ReadOnce_FailedValueIsTurnedOffOnly()
    {
        bool headroomOff = false, batteryOff = false;
        int headroomCalls = 0;
        System.Func<float?> failingHeadroom = () => { headroomCalls++; throw new System.InvalidOperationException("지원 안 함"); };

        UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex("발열 여유 읽기 실패"));
        Assert.IsNull(DeviceThermal.ReadOnce(ref headroomOff, failingHeadroom, "발열 여유"));
        Assert.IsTrue(headroomOff);

        // 다시 부르면 읽지 않는다(경고도 다시 안 남는다)
        Assert.IsNull(DeviceThermal.ReadOnce(ref headroomOff, failingHeadroom, "발열 여유"));
        Assert.AreEqual(1, headroomCalls);

        // 다른 값은 그대로 읽힌다
        Assert.AreEqual(31.5f, DeviceThermal.ReadOnce(ref batteryOff, () => (float?)31.5f, "배터리 온도"));
        Assert.IsFalse(batteryOff);
    }

    [Test]
    public void EditorReadsNothing()
    {
        // 에디터에서는 읽지 않는다. 시작 전에는 빈 값이다.
        Assert.IsFalse(DeviceThermal.Latest.BatteryCelsius.HasValue);
    }
}

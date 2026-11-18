using NUnit.Framework;

// A-24: 지도 횡단보도 찾기 계산. 폰 위치 읽기는 CrosswalkMapProbe가 하고 폰에서 확인한다.
public class CrosswalkMapTests
{
    // 전북대 근처 한 점. 위도 1도 = 111,320m, 이 위도에서 경도 1도 ≈ 90,240m
    private const double Lat = 35.8409, Lon = 127.1311;
    private const double North10m = 10.0 / 111320.0;
    private const double East10m = 10.0 / 90240.0;

    [Test]
    public void Parse_SkipsCommentsAndBadLines()
    {
        var list = CrosswalkMap.Parse("# 위도,경도,종류\n35.84,127.13,s\n\nbad,line\n35.85,127.14\r\n35.86,127.15,m\n");
        Assert.That(list.Count, Is.EqualTo(3));
        Assert.That(list[0].Kind, Is.EqualTo('s'));
        Assert.That(list[1].Kind, Is.EqualTo('u'), "종류가 없으면 신호등 없음으로 본다");
        Assert.That(list[2].Lat, Is.EqualTo(35.86).Within(1e-9));
    }

    [Test]
    public void Offset_GivesMetersAndCompassBearing()
    {
        CrosswalkMap.Offset(Lat, Lon, Lat + North10m, Lon, out float meters, out float bearing);
        Assert.That(meters, Is.EqualTo(10f).Within(0.1f));
        Assert.That(bearing, Is.EqualTo(0f).Within(0.5f), "북쪽");

        CrosswalkMap.Offset(Lat, Lon, Lat, Lon + East10m, out meters, out bearing);
        Assert.That(meters, Is.EqualTo(10f).Within(0.2f));
        Assert.That(bearing, Is.EqualTo(90f).Within(0.5f), "동쪽");

        CrosswalkMap.Offset(Lat, Lon, Lat - North10m, Lon - East10m, out _, out bearing);
        Assert.That(bearing, Is.EqualTo(225f).Within(1f), "남서쪽");
    }

    [Test]
    public void TryFindAhead_PicksNearestInFrontOnly()
    {
        var list = CrosswalkMap.Parse(string.Join("\n",
            $"{Lat + 2 * North10m:R},{Lon:R},s",              // 0: 북쪽 20m
            $"{Lat + North10m:R},{Lon:R},u",                  // 1: 북쪽 10m
            $"{Lat - North10m:R},{Lon:R},s",                  // 2: 남쪽 10m (뒤)
            $"{Lat:R},{Lon + East10m:R},m",                   // 3: 동쪽 10m (옆)
            $"{Lat + 0.3 * North10m:R},{Lon:R},s"));          // 4: 북쪽 3m (너무 가까움)

        Assert.That(CrosswalkMap.TryFindAhead(list, Lat, Lon, 0f, 5f, 30f, 40f, out var ahead), Is.True);
        Assert.That(ahead.Index, Is.EqualTo(1), "북쪽을 보면 앞쪽 10m가 가장 가깝다(3m는 최소 거리 안이라 뺌)");
        Assert.That(ahead.Meters, Is.EqualTo(10f).Within(0.2f));
        Assert.That(ahead.Kind, Is.EqualTo('u'));

        Assert.That(CrosswalkMap.TryFindAhead(list, Lat, Lon, 90f, 5f, 30f, 40f, out ahead), Is.True);
        Assert.That(ahead.Index, Is.EqualTo(3), "동쪽을 보면 동쪽 것");

        Assert.That(CrosswalkMap.TryFindAhead(list, Lat, Lon, 180f, 5f, 30f, 40f, out ahead), Is.True);
        Assert.That(ahead.Index, Is.EqualTo(2), "남쪽을 보면 뒤에 있던 것");

        Assert.That(CrosswalkMap.TryFindAhead(list, Lat, Lon, 270f, 5f, 30f, 40f, out _), Is.False, "서쪽에는 없다");
        Assert.That(CrosswalkMap.TryFindAhead(list, Lat, Lon, 0f, 5f, 8f, 40f, out _), Is.False, "8m 안에는 없다");
    }

    [Test]
    public void TryFindAhead_BearingOffIsSignedRightPositive()
    {
        var list = CrosswalkMap.Parse($"{Lat + North10m:R},{Lon + 0.5 * East10m:R},s"); // 북쪽 10m, 동쪽 5m
        Assert.That(CrosswalkMap.TryFindAhead(list, Lat, Lon, 0f, 5f, 30f, 40f, out var ahead), Is.True);
        Assert.That(ahead.BearingOff, Is.EqualTo(26.6f).Within(1.5f), "오른쪽이 +");
        Assert.That(CrosswalkMap.TryFindAhead(list, Lat, Lon, 350f, 5f, 30f, 40f, out ahead), Is.True);
        Assert.That(ahead.BearingOff, Is.EqualTo(36.6f).Within(1.5f), "0도를 넘나들어도 맞다");
    }

    [Test]
    public void FindWithin_NearestFirst_LimitedByRadiusAndCount()
    {
        var list = CrosswalkMap.Parse(string.Join("\n",
            $"{Lat + 2 * North10m:R},{Lon:R},s",              // 0: 북쪽 20m
            $"{Lat:R},{Lon - East10m:R},u",                   // 1: 서쪽 10m
            $"{Lat - 8 * North10m:R},{Lon:R},m",              // 2: 남쪽 80m (반경 밖)
            $"{Lat - 0.5 * North10m:R},{Lon:R},s"));          // 3: 남쪽 5m
        var results = new System.Collections.Generic.List<CrosswalkMap.Placed>();

        CrosswalkMap.FindWithin(list, Lat, Lon, 60f, 10, results);
        Assert.That(results.Count, Is.EqualTo(3), "80m는 반경 밖");
        Assert.That(results[0].Index, Is.EqualTo(3), "가까운 순서");
        Assert.That(results[1].Index, Is.EqualTo(1));
        Assert.That(results[2].Index, Is.EqualTo(0));
        Assert.That(results[1].East, Is.EqualTo(-10f).Within(0.2f), "서쪽은 동쪽 값이 음수");
        Assert.That(results[1].North, Is.EqualTo(0f).Within(0.01f));
        Assert.That(results[2].North, Is.EqualTo(20f).Within(0.1f));
        Assert.That(results[0].Kind, Is.EqualTo('s'));

        CrosswalkMap.FindWithin(list, Lat, Lon, 60f, 2, results);
        Assert.That(results.Count, Is.EqualTo(2), "개수 상한");
        Assert.That(results[1].Index, Is.EqualTo(1));

        CrosswalkMap.FindWithin(null, Lat, Lon, 60f, 2, results);
        Assert.That(results.Count, Is.EqualTo(0), "목록이 없으면 비운다");
    }

    [Test]
    public void AnyWithin_TrueOnlyInsideRadius()
    {
        var list = CrosswalkMap.Parse($"{Lat + 4 * North10m:R},{Lon:R},s"); // 북쪽 40m
        Assert.That(CrosswalkMap.AnyWithin(list, Lat, Lon, 50f), Is.True);
        Assert.That(CrosswalkMap.AnyWithin(list, Lat, Lon, 30f), Is.False);
        Assert.That(CrosswalkMap.AnyWithin(null, Lat, Lon, 50f), Is.False);
    }

    [Test]
    public void CrosswalkModel_RunsSparselyOnlyWhenMapSaysNoneNearby()
    {
        Assert.That(CameraObjectDetector.EffectiveCrosswalkEvery(2, true), Is.EqualTo(2), "근처에 있으면 평소대로");
        Assert.That(CameraObjectDetector.EffectiveCrosswalkEvery(2, null), Is.EqualTo(2), "모르면 평소대로");
        Assert.That(CameraObjectDetector.EffectiveCrosswalkEvery(2, false), Is.EqualTo(CameraObjectDetector.SparseCrosswalkEveryCycles), "없으면 드물게");
        Assert.That(CameraObjectDetector.SparseCrosswalkEveryCycles % 2, Is.EqualTo(0), "짝수라 custom(짝수 주기)과 겹치지 않는다");
        for (int i = 0; i < 64; i++)
        {
            bool crosswalk = CameraObjectDetector.ShouldRunEvery(i, CameraObjectDetector.SparseCrosswalkEveryCycles, 1);
            bool custom = CameraObjectDetector.ShouldRunCustom(i, 2);
            Assert.That(crosswalk && custom, Is.False, $"주기 {i}");
        }
    }

    [Test]
    public void MapView_MaterialIsInResources()
    {
        // 셰이더를 런타임에 찾으면 폰 빌드에서 빠져 분홍색이 된다. 그래서 Resources에 머티리얼 에셋을 둔다.
        Assert.That(UnityEngine.Resources.Load<UnityEngine.Material>(CrosswalkMapView.MaterialPath), Is.Not.Null);
    }

    [Test]
    public void TryFindAhead_EmptyOrNullIsFalse()
    {
        Assert.That(CrosswalkMap.TryFindAhead(null, Lat, Lon, 0f, 5f, 30f, 40f, out _), Is.False);
        Assert.That(CrosswalkMap.TryFindAhead(CrosswalkMap.Parse(""), Lat, Lon, 0f, 5f, 30f, 40f, out _), Is.False);
    }
}

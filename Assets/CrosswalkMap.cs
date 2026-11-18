using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

/// <summary>
/// A-24: 지도에 적힌 횡단보도 위치(오픈스트리트맵)에서 "걷는 방향 앞쪽 가까운 횡단보도"를 찾는다.
///
/// 왜: 11/18 밤 걷기에서 앱이 받은 카메라 화면이 거의 검은색이라 횡단보도 모델이 못 잡았다. 낮에도 2~5m에서야 잡는다.
/// 지도는 어두워도, 멀어도 알 수 있다. 대신 GPS가 6~12m 틀릴 수 있어서 정확한 거리는 못 말하고 "근처"만 알린다.
/// 카메라 모델(횡단보도 v1)을 대신하지 않고 보완한다. 신호 색은 모른다.
///
/// 데이터: Resources/Maps/crosswalks_jeonju.csv (위도,경도,종류). 종류는 s=신호등 있음, u=신호등 없음, m=표시만 있음.
/// 출처: © OpenStreetMap contributors (ODbL). 전북대 반경 4km, highway=crossing 지점. 만드는 법은 tools/map/make_crosswalk_csv.py.
/// 이 클래스는 계산만 한다(테스트 가능). 폰 위치를 읽고 로그를 남기는 것은 CrosswalkMapProbe다.
/// </summary>
public static class CrosswalkMap
{
    public struct Crossing
    {
        public double Lat, Lon;
        public char Kind; // 's' 신호등 있음, 'u' 신호등 없음, 'm' 표시만 있음
    }

    public struct Nearby
    {
        public int Index;        // 목록에서 몇 번째인지(같은 횡단보도를 두 번 알리지 않으려고 쓴다)
        public float Meters;     // 수평 거리
        public float BearingOff; // 걷는 방향에서 벗어난 각도(도). 오른쪽이 +
        public char Kind;
    }

    private const double MetersPerDegreeLat = 111320.0;

    /// <summary>CSV 글을 읽는다. 줄마다 "위도,경도,종류". #으로 시작하는 줄과 못 읽는 줄은 건너뛴다.</summary>
    public static List<Crossing> Parse(string csv)
    {
        var list = new List<Crossing>();
        if (string.IsNullOrEmpty(csv)) return list;
        foreach (string raw in csv.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            string[] parts = line.Split(',');
            if (parts.Length < 2) continue;
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)) continue;
            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)) continue;
            char kind = parts.Length > 2 && parts[2].Trim().Length > 0 ? parts[2].Trim()[0] : 'u';
            list.Add(new Crossing { Lat = lat, Lon = lon, Kind = kind });
        }
        return list;
    }

    /// <summary>두 지점 사이 수평 거리(m)와 북쪽 기준 방위각(도, 시계 방향). 몇 km 안에서는 평면으로 봐도 오차가 작다.</summary>
    public static void Offset(double fromLat, double fromLon, double toLat, double toLon, out float meters, out float bearingDegrees)
    {
        double north = (toLat - fromLat) * MetersPerDegreeLat;
        double east = (toLon - fromLon) * MetersPerDegreeLat * System.Math.Cos(fromLat * System.Math.PI / 180.0);
        meters = (float)System.Math.Sqrt(north * north + east * east);
        bearingDegrees = (float)(System.Math.Atan2(east, north) * 180.0 / System.Math.PI);
        if (bearingDegrees < 0f) bearingDegrees += 360f;
    }

    /// <summary>
    /// 걷는 방향(headingDegrees, 북쪽 기준 시계 방향) 앞쪽 halfAngleDegrees 안, maxMeters 안에서 가장 가까운 횡단보도.
    /// minMeters보다 가까운 것은 이미 그 위에 있거나 GPS 오차 안이라 뺀다. 없으면 false.
    /// </summary>
    public static bool TryFindAhead(IReadOnlyList<Crossing> crossings, double lat, double lon, float headingDegrees,
        float minMeters, float maxMeters, float halfAngleDegrees, out Nearby nearest)
    {
        nearest = default;
        bool found = false;
        if (crossings == null) return false;
        double latWindow = maxMeters / MetersPerDegreeLat; // 위도 차이로 먼저 걸러서 계산을 줄인다
        for (int i = 0; i < crossings.Count; i++)
        {
            Crossing c = crossings[i];
            if (System.Math.Abs(c.Lat - lat) > latWindow) continue;
            Offset(lat, lon, c.Lat, c.Lon, out float meters, out float bearing);
            if (meters < minMeters || meters > maxMeters) continue;
            float off = Mathf.DeltaAngle(headingDegrees, bearing);
            if (Mathf.Abs(off) > halfAngleDegrees) continue;
            if (found && meters >= nearest.Meters) continue;
            nearest = new Nearby { Index = i, Meters = meters, BearingOff = off, Kind = c.Kind };
            found = true;
        }
        return found;
    }

    /// <summary>로그·안내에 쓸 종류 이름.</summary>
    public static string KindName(char kind)
    {
        switch (kind)
        {
            case 's': return "신호등 있음";
            case 'm': return "표시만 있음";
            default: return "신호등 없음";
        }
    }
}

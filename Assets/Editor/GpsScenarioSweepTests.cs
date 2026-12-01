using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

// 11/25 탐색용: GeoAnchorController의 위치 계산(처음 3m 방향 재확정 → GpsFollow + HeadingFollow + 기준 다시 잡기)을 그대로 흉내 내
// 여러 경우(방향 오차, 시작 GPS 오차, GPS 흔들림·치우침·정확도 나쁨·늦음, AR 튐·축척·방향 흐름, 여러 경로)를 시드 5개씩 돌리고 표를 로그에 남긴다.
// 실패 조건은 없다. 결과는 "[SCN]" 줄로 본다.
public class GpsScenarioSweepTests
{
    private const float Dt = 0.1f;

    private class Scenario
    {
        public string Name;
        public float Heading;                 // 시작 방향 오차(도). 정답 yaw는 0(+AR 방향 흐름)
        public Vector2 StartError;            // 시작 GPS(기준점) 오차(m)
        public Func<float, Vector2> Path = Straight(1.3f);
        public string Gps = "drift";          // white: 매초 독립, drift: 20초 상관 흔들림
        public float Sigma = 2f;              // GPS 흔들림 표준편차(m, 축마다)
        public float Lag = 1f;                // GPS 늦음(초)
        public float Accuracy = 3.8f;         // GPS가 알려 주는 정확도(m)
        public float MultiStart = -1f, MultiEnd = -1f; public Vector2 MultiBias; // 이 구간 GPS가 치우치는데 정확도는 좋다고 나옴
        public float BadStart = -1f, BadEnd = -1f;   // 이 구간 정확도 12m(버림)
        public float JumpAt = -1f; public Vector2 Jump; // AR 위치 튐
        public float Scale = 1f;              // AR 축척
        public float DriftRate = 0f;          // AR 방향 흐름(도/초)
        public float Duration = 240f;
        public bool InitialRecalc = true;     // 처음 3m 방향 재확정을 할지(지금 앱은 함)
        public bool Follow = true;            // 걷는 동안 GPS로 고칠지(끄면 11/24 전 방식: 처음에만 잡고 그 뒤 AR만)
    }

    private struct Result
    {
        public float Final, Mean, Max, At60, At120, YawError, MaxSnap;
        public int Snaps, Rotations, WrongRotations, InitialWrong;
        public float YawAt30; // 30초 때 방향 오차(처음 재확정 직후 얼마나 틀렸나)
        public List<float> SnapSizes;
    }

    private static Vector2 Turn(Vector2 v, float degrees)
    {
        Vector3 r = Quaternion.Euler(0f, degrees, 0f) * new Vector3(v.x, 0f, v.y);
        return new Vector2(r.x, r.z);
    }

    private static float Heading(Vector2 v) => Mathf.Atan2(v.x, v.y) * Mathf.Rad2Deg;

    private static Func<float, Vector2> Straight(float speed, float direction = 0f) =>
        t => Turn(new Vector2(0f, speed * Mathf.Max(0f, t)), direction);

    // (방향 도, 초, 속도) 구간을 이어 걷는다. 마지막 구간 뒤로는 그 자리에 선다.
    private static Func<float, Vector2> Legs(params (float dir, float secs, float speed)[] legs)
    {
        return t =>
        {
            Vector2 p = Vector2.zero;
            float left = Mathf.Max(0f, t);
            foreach (var (dir, secs, speed) in legs)
            {
                float s = Mathf.Min(left, secs);
                p += Turn(new Vector2(0f, speed * s), dir);
                left -= s;
                if (left <= 0f) break;
            }
            return p;
        };
    }

    private static Func<float, Vector2> Repeat(float period, params (float dir, float secs, float speed)[] legs)
    {
        var list = new List<(float, float, float)>();
        for (float t = 0f; t < 400f; t += period) list.AddRange(legs);
        return Legs(list.ToArray());
    }

    private static float Gauss(System.Random rng)
    {
        double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
        return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    }

    private static Result Run(Scenario s, int seed)
    {
        var rng = new System.Random(seed);
        var gf = new GpsFollow();
        var hf = new HeadingFollow();
        float yaw = s.Heading;
        Vector2 mappedBase = Vector2.zero, arStart = Vector2.zero, ar = Vector2.zero;
        Vector2 prevPath = s.Path(0f);
        bool headingDone = false;
        Vector2 lastGps = Vector2.zero; bool haveGps = false; float lastAcc = 99f;
        Vector2 bias = new Vector2(Gauss(rng), Gauss(rng)) * s.Sigma;
        // 기준점은 시작 때 4초 GPS 평균이라 그때의 GPS 치우침이 같이 들어간다(상관 흔들림이면 거의 그대로, 독립 흔들림이면 4개 평균).
        Vector2 anchorNoise = s.Gps == "white" ? new Vector2(Gauss(rng), Gauss(rng)) * (s.Sigma * 0.5f) : bias;
        Vector2 e0 = s.StartError + anchorNoise; // 기준점이 정답에서 틀린 양
        const double t0 = 1000.0;
        float a = Mathf.Exp(-1f / 20f);

        var res = new Result { SnapSizes = new List<float>() };
        float sum = 0f; int count = 0;
        int frames = Mathf.RoundToInt(s.Duration / Dt);
        float t = 0f;

        Vector2 Mapped() => mappedBase + Turn(ar - arStart, yaw);
        void Rotate(float degrees, bool initial = false)
        {
            float ideal = s.DriftRate * t;
            float before = Mathf.Abs(Mathf.DeltaAngle(yaw, ideal));
            mappedBase = Mapped();
            arStart = ar;
            yaw += degrees;
            res.Rotations++;
            if (Mathf.Abs(Mathf.DeltaAngle(yaw, ideal)) > before + 10f)
            {
                if (initial) res.InitialWrong++;
                else res.WrongRotations++;
            }
        }

        for (int k = 1; k <= frames; k++)
        {
            t = k * Dt;
            Vector2 p = s.Path(t);
            ar += Turn(p - prevPath, -s.DriftRate * t) * s.Scale;
            prevPath = p;
            if (s.JumpAt >= 0f && Mathf.Abs(t - s.JumpAt) < Dt * 0.5f) ar += s.Jump;
            double now = t0 + t;
            gf.RecordPosition(now, Mapped());

            if (k % 10 == 0)
            {
                bias = s.Gps == "white"
                    ? new Vector2(Gauss(rng), Gauss(rng)) * s.Sigma
                    : bias * a + new Vector2(Gauss(rng), Gauss(rng)) * (s.Sigma * Mathf.Sqrt(1f - a * a));
                float fixT = t - s.Lag;
                if (fixT > 0f)
                {
                    Vector2 truthAtFix = s.Path(fixT) - e0;
                    Vector2 g = truthAtFix + bias + (s.Gps == "drift" ? new Vector2(Gauss(rng), Gauss(rng)) * 0.5f : Vector2.zero);
                    if (fixT >= s.MultiStart && fixT < s.MultiEnd) g += s.MultiBias;
                    float acc = fixT >= s.BadStart && fixT < s.BadEnd ? 12f : s.Accuracy;
                    lastGps = g; lastAcc = acc; haveGps = true;

                    if (s.Follow && headingDone && acc <= 8f)
                    {
                        double fixTime = now - s.Lag;
                        if (gf.AddReading(now, fixTime, g, acc, out Vector2 error) == GpsFollow.Result.Snapped)
                        {
                            res.Snaps++;
                            res.SnapSizes.Add(error.magnitude);
                        }
                        if (gf.TryGetPositionAt(fixTime, out Vector2 arAtFix)
                            && hf.AddFix(fixTime, g, arAtFix, acc, out float correction) == HeadingFollow.Result.Apply)
                            Rotate(correction);
                    }
                }
            }

            // 처음 3m 방향 재확정(GeoAnchorController.TryRecalculateHeadingFromMovement). 15초 지나면 나침반 그대로.
            if (!headingDone)
            {
                if (t > 15f) headingDone = true;
                else if (s.InitialRecalc && ar.magnitude >= 3f && haveGps && lastAcc <= 10f && lastGps.magnitude >= 1.8f)
                {
                    if (lastGps.magnitude <= 15f) Rotate(Mathf.DeltaAngle(Heading(Mapped()), Heading(lastGps)), initial: true);
                    headingDone = true;
                }
            }

            if (headingDone) gf.Step(Dt);
            if (k == Mathf.RoundToInt(30f / Dt)) res.YawAt30 = Mathf.Abs(Mathf.DeltaAngle(yaw, s.DriftRate * t));

            float err = Vector2.Distance(Mapped() + gf.Offset, p - e0);
            if (k == Mathf.RoundToInt(60f / Dt)) res.At60 = err;
            if (k == Mathf.RoundToInt(120f / Dt)) res.At120 = err;
            if (t >= 60f) { sum += err; count++; res.Max = Mathf.Max(res.Max, err); }
            res.Final = err;
        }
        res.Mean = count > 0 ? sum / count : 0f;
        res.YawError = Mathf.Abs(Mathf.DeltaAngle(yaw, s.DriftRate * s.Duration));
        res.MaxSnap = res.SnapSizes.Count > 0 ? res.SnapSizes.Max() : 0f;
        return res;
    }

    private static IEnumerable<Scenario> Scenarios()
    {
        var square = Legs((0f, 45f, 1.3f), (90f, 45f, 1.3f), (180f, 45f, 1.3f), (270f, 45f, 1.3f), (0f, 60f, 1.3f));
        var lPath = Legs((0f, 60f, 1.3f), (90f, 200f, 1.3f));
        var outBack = Legs((0f, 80f, 1.3f), (180f, 80f, 1.3f), (0f, 80f, 1.3f));
        var stopGo = Repeat(60f, (0f, 30f, 1.3f), (0f, 30f, 0f));
        var zigzag = Repeat(20f, (45f, 10f, 1.3f), (-45f, 10f, 1.3f));
        var standing = Legs((0f, 1f, 0f));

        yield return new Scenario { Name = "A 기준: 방향 맞음, 직진" };
        yield return new Scenario { Name = "B 방향 170° 틀림, 직진", Heading = 170f };
        yield return new Scenario { Name = "C 11/24 재현: 170°+AR 60m 튐", Heading = 170f, JumpAt = 8f, Jump = new Vector2(-60f, 30f), Path = lPath };
        yield return new Scenario { Name = "D 방향 90°, ㄱ자 경로", Heading = 90f, Path = lPath };
        yield return new Scenario { Name = "E 방향 45°, 한 바퀴", Heading = 45f, Path = square };
        yield return new Scenario { Name = "F 방향 30°, 직진", Heading = 30f };
        yield return new Scenario { Name = "G 방향 20°(문턱 아래), 직진", Heading = 20f };
        yield return new Scenario { Name = "H 방향 20°, 한 바퀴", Heading = 20f, Path = square };
        yield return new Scenario { Name = "I 시작 GPS 40m 틀림", StartError = new Vector2(30f, -25f) };
        yield return new Scenario { Name = "J 시작 GPS 15m 틀림", StartError = new Vector2(12f, -9f) };
        yield return new Scenario { Name = "K 건물 옆 GPS 30m 치우침 30초(걷는 중)", MultiStart = 60f, MultiEnd = 90f, MultiBias = new Vector2(30f, 0f) };
        yield return new Scenario { Name = "L 건물 옆 GPS 40m 치우침 20초(서 있음)", MultiStart = 90f, MultiEnd = 110f, MultiBias = new Vector2(0f, 40f), Path = stopGo };
        yield return new Scenario { Name = "M 멈췄다 걷기, 방향 170°", Heading = 170f, Path = stopGo };
        yield return new Scenario { Name = "N 갔다가 돌아오기, 방향 170°", Heading = 170f, Path = outBack };
        yield return new Scenario { Name = "O 천천히 0.6m/s, 방향 170°", Heading = 170f, Path = Straight(0.6f) };
        yield return new Scenario { Name = "P 지그재그, 방향 120°", Heading = 120f, Path = zigzag };
        yield return new Scenario { Name = "Q AR 축척 0.85, 방향 맞음", Scale = 0.85f };
        yield return new Scenario { Name = "R AR 방향 흐름 0.1°/s(4분 24°)", DriftRate = 0.1f, Path = square };
        yield return new Scenario { Name = "S GPS 독립 흔들림 σ4, 방향 맞음, 한 바퀴", Gps = "white", Sigma = 4f, Path = square };
        yield return new Scenario { Name = "T GPS 상관 흔들림 σ5, 방향 맞음, 지그재그", Sigma = 5f, Path = zigzag };
        yield return new Scenario { Name = "U GPS 버림 60~180초, 방향 170°", Heading = 170f, BadStart = 60f, BadEnd = 180f };
        yield return new Scenario { Name = "V GPS 2.5초 늦음, 방향 170°", Heading = 170f, Lag = 2.5f };
        yield return new Scenario { Name = "W 방향 180° 정확히, 직진", Heading = 180f };
        yield return new Scenario { Name = "X 방향 -100°, 한 바퀴", Heading = -100f, Path = square };
        yield return new Scenario { Name = "Y 서 있기만 4분, 방향 170°, GPS σ3", Heading = 170f, Sigma = 3f, Path = standing };
        yield return new Scenario { Name = "Z GPS 정확도 7m(옮김 기준 밖), 방향 170°", Heading = 170f, Accuracy = 7f };
    }

    [Test, Explicit("탐색용 표. -testFilter GpsScenarioSweepTests로만 돌린다")]
    public void Sweep()
    {
        int[] seeds = Enumerable.Range(1, 20).ToArray();
        Debug.Log("[SCN] 경우 | 처음재확정 | 끝 오차 중앙/최악 | 60초 뒤 평균 중앙 | 60초 뒤 최대 최악 | 옮김 합(최대 m) | 회전 합(처음 잘못·걷는중 잘못) | 30초 방향오차 중앙/최악 | 끝 방향오차 중앙/최악");
        foreach (Scenario s in Scenarios())
        {
            foreach (var (mode, initial, follow) in new[] { ("켬", true, true), ("끔", false, true), ("처음만", true, false) })
            {
                s.InitialRecalc = initial;
                s.Follow = follow;
                var runs = seeds.Select(seed => Run(s, seed)).ToList();
                float Median(Func<Result, float> f) { var v = runs.Select(f).OrderBy(x => x).ToList(); return v[v.Count / 2]; }
                Debug.Log($"[SCN] {s.Name} | {mode} |{Median(r => r.Final):F1}/{runs.Max(r => r.Final):F1}m | {Median(r => r.Mean):F1}m | {runs.Max(r => r.Max):F1}m | " +
                          $"{runs.Sum(r => r.Snaps)}({runs.Max(r => r.MaxSnap):F0}) | {runs.Sum(r => r.Rotations)}({runs.Sum(r => r.InitialWrong)}·{runs.Sum(r => r.WrongRotations)}) | " +
                          $"{Median(r => r.YawAt30):F0}/{runs.Max(r => r.YawAt30):F0}° | {Median(r => r.YawError):F0}/{runs.Max(r => r.YawError):F0}°");
            }
        }
        Assert.Pass();
    }
}

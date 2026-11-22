using UnityEngine;

// 트랙 하나의 위험 판정 결과. HazardEventPublisher가 위험 이벤트로 바꿔 내보내고, 표현은 C(HazardPresenter)가 정한다.
public enum HazardDecision { None, LowTone, Imminent }

/// <summary>
/// 트랙 하나가 지금 얼마나 위험한지 판정한다. 화면이나 소리를 건드리지 않아 폰 없이 테스트할 수 있다.
///
/// 핵심 원칙: "복도 안에 있다"는 사실 자체는 위험 신호가 아니다.
///   - 정적 물체는 복도 안 + 가까움(5m 이내)일 때만 진짜 위험.
///   - 동적 물체는 복도 안에 있어도, 나에게 다가오는 중일 때만 진짜 위험.
///     그냥 스쳐 지나가는 차까지 매번 강하게 경고하면 사용자 피로도만 커진다는 판단에서
///     나온 구조 - "복도 안" + "다가옴" 두 조건을 모두 만족해야 비로소 긴박 상태가 된다.
///   - 다가오지 않는 동적 물체(스쳐 지나가거나, 복도로 다가올 궤적이지만 아직 안 들어옴)는
///     낮은 톤으로 "존재만 알림" 수준으로 처리한다.
///   - 멈춰 있는 차·사람은 물체가 안 움직여도 사용자가 걸어가면 부딪힐 수 있으므로,
///     복도 안 + 가까움이면 정적 물체처럼 긴박 상태로 본다.
/// </summary>
public static class HazardEvaluator
{
    /// <summary>복도가 폰 방향(player.forward)인 판정. 걷는 방향 복도는 아래 오버로드에 hallwayForward로 넘긴다.</summary>
    public static HazardDecision Evaluate(WorldTrack track, Transform player, float hallwayLength, float hallwayHalfWidth, float staticImminentDistance)
    {
        return Evaluate(track, player, player.forward, hallwayLength, hallwayHalfWidth, staticImminentDistance);
    }

    /// <summary>
    /// hallwayForward: 복도 방향. HazardEventPublisher는 걷고 있으면 걷는 방향, 아니면 폰 방향을 넘긴다(WalkingDirection).
    /// 횡단보도 안내만은 폰을 비춰 찾는 것이라 항상 폰 방향(player.forward)으로 본다.
    /// </summary>
    public static HazardDecision Evaluate(WorldTrack track, Transform player, Vector3 hallwayForward, float hallwayLength, float hallwayHalfWidth, float staticImminentDistance)
    {
        return Evaluate(track, player, hallwayForward, hallwayLength, hallwayHalfWidth, staticImminentDistance, false, out _);
    }

    /// <summary>
    /// 11/22 깔때기 복도. 네모 복도(앞 hallwayLength, 좌우 hallwayHalfWidth) 안에서 '위험'은 깔때기(HallwayHalfWidthAt) 안만이다.
    /// 깔때기 밖 + 네모 안은 옆(side = Left·Right)이고 위험이 아니라 주의다. C는 다가오는 옆 대상의 좌우를 한 번 말하고, 서 있는 옆 대상은 비프만 낸다.
    /// wasImminent: 지금 위험으로 알리는 중인지. 위험이 풀리는 폭만 깔때기 선에서 FunnelReleaseMargin 넓힌다(네모 선은 그대로).
    /// side: Left·Right는 "네모 복도 안 + 깔때기 밖"(옆)에만 붙는다(걷는 방향 기준). 깔때기 안, 네모 밖(궤적상 복도로 들어올 것 같은 주의 포함)은
    /// OnPath다. 네모 밖에도 붙이면 C가 그것까지 "오른쪽 옆 자동차"로 말한다(#264 규민 리뷰). 위험이면 항상 OnPath다.
    /// </summary>
    public static HazardDecision Evaluate(WorldTrack track, Transform player, Vector3 hallwayForward, float hallwayLength, float hallwayHalfWidth, float staticImminentDistance,
        bool wasImminent, out PathSide side)
    {
        side = PathSide.OnPath;

        // #202: 횡단보도는 부딪힐 물체가 아니라 "앞에 횡단보도가 있다"는 안내다. 정면(복도 안) 5m 안이면 주의로만 알린다.
        // C는 횡단보도 주의를 트랙마다 음성 한 번 + 가벼운 진동으로 내고 비프는 내지 않는다(C-30). 신호 색은 모른다.
        // 횡단보도는 길 폭만큼 넓어서 깔때기 없이 네모 그대로다.
        if (track.label == DetectionLabels.Crosswalk)
        {
            bool crosswalkAhead = IsInHallway(track.position, player.position, player.forward, hallwayLength, hallwayHalfWidth)
                && HorizontalDistance(track.position, player.position) <= staticImminentDistance;
            return crosswalkAhead ? HazardDecision.LowTone : HazardDecision.None;
        }

        bool inHallway = IsInHallway(track.position, player.position, hallwayForward, hallwayLength, hallwayHalfWidth);
        bool inFunnel = inHallway && IsInFunnel(track.label, track.position, player.position, hallwayForward, hallwayHalfWidth, wasImminent);
        if (inHallway && !inFunnel) side = SideOf(track.position, player.position, hallwayForward);
        bool close = HorizontalDistance(track.position, player.position) <= staticImminentDistance;

        // 정적 물체: "깔때기 안 + 가까움" 두 조건이 곧 위험 판정. 다가오는지 따질 필요가 없다
        // (안 움직이니까) - 대신 사용자가 그 자리로 다가가고 있는 셈이므로 거리로만 판단.
        // 11/22: 깔때기 밖 옆(네모 안)의 가까운 정적 물체(옆 볼라드)는 비프만(주의).
        if (track.isStatic)
        {
            if (close && inFunnel) return HazardDecision.Imminent;
            return close && inHallway ? HazardDecision.LowTone : HazardDecision.None;
        }

        // 멈춘 차·사람도 같은 기준이다. 물체 자체는 안 움직이니 IsApproaching으로는 잡히지 않는다.
        // 가깝지 않으면 아래 판정대로 낮은 톤을 유지한다.
        // #158 리뷰: 주차 자리 근처에서 움직이기 시작한 차도 같다. 바로 앞 주차 차가 출발해 사용자 쪽으로 나오는 경우다.
        // 움직임을 믿지 않는 동안(WorldTracker.IsNearParkedSpot)에도 5m 안이면 서 있을 때처럼 위험이다.
        // 11/20: 차 정지 판정(WorldTracker, 관측 3번 연속 0.3m 안)은 흔들림에 자주 깨져서, 차·오토바이·자전거는 흔들림 안에서만 움직였으면 서 있는 것으로 본다.
        // 11/22: 멈춘 차 전용 폭(±0.9m)은 깔때기(5m 안 ±0.75~0.8m)로 바꿨다. 사람도 같다. 옆에 서 있는 것은 아래에서 주의(비프)다.
        if ((track.BehavesStatic || WorldTracker.IsNearParkedSpot(track) || LooksStoppedVehicle(track, player.position)) && close && inFunnel)
            return HazardDecision.Imminent;

        // "깔때기 안"이면서 "나에게 다가오는 중"일 때만 진짜 위험 - 두 조건 다 필요
        // 11/21: 걷는 길 한가운데(좌우 StoppedVehicleHalfWidth 안)의 차는 더 느린 속도부터 다가옴으로 본다(SlowCarApproachSpeed).
        // 11/22: 깔때기 밖에서 다가오는 것은 옆 안내(주의 + 좌우)다. 5~8m에서 옆 1.05~1.14m로 다가온 진짜 차·오토바이(11/22 횡단보도)도 여기다.
        bool inNarrowPath = inFunnel && IsInHallway(track.position, player.position, hallwayForward, hallwayLength, Mathf.Min(hallwayHalfWidth, StoppedVehicleHalfWidth));
        if (inFunnel && IsApproaching(track, player, inNarrowPath)) return HazardDecision.Imminent;

        // 복도 안이지만 안 다가옴(스쳐 지나감) / 깔때기 밖 옆 / 복도 밖이지만 궤적상 다가올 수 있음
        // - 모두 "낮은 톤으로 존재만 알림" 수준으로 통일 처리
        if (inHallway || IsApproachingHallway(track, player.position, hallwayForward, hallwayLength, hallwayHalfWidth)) return HazardDecision.LowTone;

        return HazardDecision.None;
    }

    /// <summary>
    /// 긴박 판정이 풀릴 때만 holdSeconds 동안 유지한다. 들어갈 때는 지연이 없다.
    /// 서 있는 사람이 살짝 움직이면 정차 판정이 바로 풀리는데, 유지가 없으면 위험과 주의를 오가며
    /// 그때마다 깜빡임과 음성이 다시 시작된다. 정차 판정 자체를 늘리면 위치 고정까지 길어지므로 결과에만 적용한다.
    /// </summary>
    public static HazardDecision ApplyImminentHold(WorldTrack track, HazardDecision decision, float now, float holdSeconds)
    {
        if (decision == HazardDecision.Imminent)
        {
            track.lastImminentTime = now;
            return decision;
        }

        return now - track.lastImminentTime < holdSeconds ? HazardDecision.Imminent : decision;
    }

    // 최근 위치 이력(최대 5개, WorldTracker가 관리) 중 가장 오래된 것과 가장 최신 것을 비교해,
    // 플레이어와의 거리가 실제로 줄어들고 있는지를 판단한다. 여유값은 관측 노이즈로
    // 인한 미세한 거리 변화를 "다가옴"으로 오판하지 않기 위한 완충(ApproachMargin).
    private static bool IsApproaching(WorldTrack track, Transform player, bool inNarrowPath)
    {
        if (track.positionHistory.Count < 2) return false;
        if (WorldTracker.IsFastVehicle(track.label) && !HasTrustedVehicleMotion(track, player.position, inNarrowPath)) return false;

        Vector3 oldest = track.positionHistory[0];
        Vector3 newest = track.positionHistory[track.positionHistory.Count - 1];

        float distOld = HorizontalDistance(oldest, player.position);
        float distNew = HorizontalDistance(newest, player.position);

        return distNew < distOld - ApproachMargin(track, distNew);
    }

    // #145: 차는 여러 번 봤고 충분히 빠를 때만 "다가옴"으로 본다.
    // 11/11 주차장 실외(5분 30초)에서 차 "위험"이 116번 시작됐는데 영상으로 보니 전부 주차된 차였다.
    //   - 관측 2번짜리 차에 옆에 주차된 차 관측이 붙어 5m/s 넘게 찍혔다(24번). 한 번 본 차는 같은 차로 보는 범위가 넓다.
    //   - 거의 안 움직이는 차도 위치가 0.2m만 흔들리면 다가오는 것이 됐다(1m/s 미만 39번).
    //   - 걸으면서 지나갈 때 보이는 바닥 지점이 미끄러져 1~3m/s로 보였다(39번).
    // 그 로그로 계산하면 이 기준에서 116번이 약 21번으로 준다. 대신 진짜 다가오는 차도 첫 위험이 관측 한 번 늦고,
    // 2m/s보다 느린 차는 복도 안에서 주의(낮은 톤)로만 알린다. 서 있는 차가 가까우면 정적 물체처럼 위험이다(Evaluate).
    public const int MinVehicleApproachHits = 3;
    public const float MinVehicleApproachSpeed = 2f; // m/s, 약 7km/h

    // 11/21: 걷는 길 한가운데(복도 좌우 StoppedVehicleHalfWidth 안)에 있는 차는 사용자 쪽으로 이 속도 이상 오면 다가옴으로 본다(m/s, 약 4.3km/h).
    // 주차장에서 천천히 오는 차(시속 5km 안팎)가 위 기준(7km/h)에 걸려 비프만 났다. 시뮬레이션(SideParkedCarSimulationTests, 폭 5m 주차 통로)에서
    // 1.5m/s(5.4km/h)로 오는 차를 20번 중 17번 위험으로 못 알렸다. 이 기준이면 3번이다(첫 위험 약 5m).
    //   - 모든 차에 낮추면 옆 주차 줄 헛경고가 크게 늘었다(범퍼 1m·폰 10°에서 40m에 0.65 → 2.20번). 그래서 길 한가운데 차에만 쓴다.
    //   - 길 한가운데만으로도 범퍼 1m 옆을 걸을 때 1.35 → 2.05번이었다. 늘어난 것은 거의 다 바닥 지점이 사용자와 같은 방향(앞쪽)으로
    //     1.2~2m/s 미끄러진 주차 차였다. 그래서 속도 크기가 아니라 사용자 쪽으로 오는 성분(ClosingSpeed)을 본다. 1.35 → 1.45번.
    //   - 관측을 5번 요구하는 안도 봤는데 헛경고가 거의 안 줄고(2.00번) 느린 차 놓침만 늘었다(3 → 4번).
    //   - 1.0m/s 차는 아직 20번 중 13번 놓친다. 1.0m/s로 더 낮추면 헛경고가 늘었다(방향 조건 전 1.30번). 걷기로 확인한 뒤 정한다.
    public const float SlowCarApproachSpeed = 1.2f;

    // 11/13 실외 15분 걷기에서는 이 기준으로도 주차 차 "위험"이 약 31번 나왔다(대부분 주차장 통로, 2~15m/s).
    // 그래서 두 가지를 더 본다(ParkedRowSimulationTests: 주차 통로 오탐 약 70% 감소, 다가오는 차 첫 위험 거리는 거의 같음).
    //   - 트랙이 떠났다는 자리에서 다른 관측이 나왔으면 주차 차를 옮겨 다닌 것이다(WorldTracker.CheckLeftBehind).
    //   - 최근 두 관측 사이 속도의 방향·크기가 비슷해야 한다. 옆 차로 옮겨 붙거나 바닥 지점이 튀면 들쭉날쭉하다.
    public const float MaxVehicleTurnDegrees = 45f;
    public const float MinVehicleSpeedRatio = 0.4f;

    // #169: 빠른 차는 15m 안에서 세 번 보기 전에 가까워진다(시뮬레이션: 10m/s 차 20번 중 6번, 14m/s 11번을 위험으로 못 알림).
    // 그래서 관측 2번이어도 이만큼 빠르고, 두 번째 관측 때 주변에 다른 차가 없었으면 믿는다(WorldTrack.startedNearOtherVehicle).
    // 주변 조건이 없으면 주차 통로 오탐이 약 4배가 됐다. 이 조건이면 오탐은 그대로이고 10m/s 놓침 6 → 0, 14m/s 11 → 4번이다.
    public const float FastVehicleTwoHitSpeed = 5f; // m/s, 약 18km/h

    // 11/20 찬빈: 차는 주차장·골목에서 천천히 움직이는 차를 대상으로 한다. 이보다 빠르게 보이는 차는 다가옴으로 보지 않고,
    // 복도 안이면 주의(비프)로만 알린다. 경고에서 빼지는 않는다. 서 있는 차가 복도 안 5m 안이면 위험인 것(Evaluate)도 그대로다.
    //   - 빠르게 보이는 차는 대부분 옆 주차 차로 옮겨 붙었거나 바닥 지점이 튄 것이었다(11/13 주차 오탐 2~15m/s, #145·#170·#229).
    //   - 진짜 빠른 차는 15m 안에서만 보고 10m 안에 배치돼야 판정해서, 위험을 알려도 부딪히기까지 남는 시간이
    //     0.5초(7m/s)·0.2초(10m/s)였다(CarSpeedScopeSimulationTests, 탐지 간격 0.4초). 미리 알릴 여유가 원래 거의 없었다.
    //   - 그 시뮬레이션에서 주차 통로 오탐이 0.4초 간격 2.5 → 1.85번(폰이 10° 돌아 있으면 2.8 → 1.85번), 0.3초 간격 3.75 → 1.95번으로 준다.
    //     3·5m/s 차의 위험 시점은 거의 그대로다.
    //   - 5m 안에서는 예전 기준대로 위험으로 알리는 안도 봤다. 빠른 차는 탐지 지연 동안 3~4m를 와서 그때 위험이 떠도 남은 시간이 약 0초였고,
    //     복도로 끌려온 옆 주차 차의 위치가 튈 때 위험이 돼서 오탐이 덜 줄었다(0.4초 간격 2.05·2.55번). 그래서 하지 않았다.
    //   - 조금씩 줄인다. 6m/s면 오탐이 조금 더 줄지만 위치가 크게 흔들릴 때 5m/s 차가 빠르게 찍혀
    //     첫 위험이 더 늦어졌다(TurningParkedCarTests 5m/s 7.7 → 6.3m). 걷기로 확인한 뒤 더 줄일지 정한다.
    //   - 같은 차로 이어 붙이는 범위(WorldTracker maxVehicleSpeed)는 그대로 둔다. 같이 줄여도 오탐이 더 줄지 않았다.
    // 관측 2번 예외(FastVehicleTwoHitSpeed)는 이제 5~7m/s에서만 쓰인다.
    // 자전거·오토바이는 인도·골목에서 이보다 빠를 수 있어서 넣지 않는다.
    public const float MaxCarApproachSpeed = 7f; // m/s, 약 25km/h

    private static bool HasTrustedVehicleMotion(WorldTrack track, Vector3 playerPos, bool inNarrowPath)
    {
        Vector3 velocity = track.velocity;
        velocity.y = 0f;
        if (IsCar(track.label) && LooksFasterThan(track, velocity, MaxCarApproachSpeed)) return false;
        if (!HasConsistentSizeOverSpan(track)) return false;
        if (IsFastLoneVehicleOnSecondSighting(track, playerPos)) return true;
        if (HasSteadyMotion(track, playerPos, velocity, MinVehicleApproachSpeed, MinVehicleApproachHits)) return true;
        // 11/21: 길 한가운데 차는 느린 다가옴도 본다. 사용자 쪽으로 오는 속도가 SlowCarApproachSpeed 이상이어야 한다.
        if (!inNarrowPath || ClosingSpeed(track, playerPos, velocity) < SlowCarApproachSpeed) return false;
        return HasSteadyMotion(track, playerPos, velocity, SlowCarApproachSpeed, MinVehicleApproachHits);
    }

    // 차 속도가 사용자 쪽으로 향하는 성분(m/s). 멀어지거나 옆으로 가면 0 이하다.
    private static float ClosingSpeed(WorldTrack track, Vector3 playerPos, Vector3 horizontalVelocity)
    {
        Vector3 toPlayer = playerPos - track.position;
        toPlayer.y = 0f;
        if (toPlayer.sqrMagnitude < 0.0001f) return 0f;
        return Vector3.Dot(horizontalVelocity, toPlayer.normalized);
    }

    // 관측 수·속도·흔들림·방향 일관성으로 차가 실제로 minSpeed 이상 움직이는지 본다.
    private static bool HasSteadyMotion(WorldTrack track, Vector3 playerPos, Vector3 velocity, float minSpeed, int minHits)
    {
        if (track.hitCount < minHits || velocity.magnitude < minSpeed) return false;
        // #229: 아래 속도·이동은 모두 폰이 빨리 돌지 않을 때 찍은 관측끼리만 본다. 돌 때 관측이 섞이면 주의로만 알린다.
        if (WorldTracker.SteadyObservationCount(track) < minHits) return false;
        if (track.motionContradicted || track.rawVelocityCount < 2) return false;
        if (WorldTracker.IsNearParkedSpot(track)) return false; // 멈췄던 차는 주차 자리에서 3m 벗어나야 움직임을 믿는다
        if (!MovedBeyondNoise(track, playerPos, minSpeed)) return false;

        Vector3 last = track.lastRawVelocity;
        Vector3 previous = track.previousRawVelocity;
        last.y = 0f;
        previous.y = 0f;
        float slower = Mathf.Min(last.magnitude, previous.magnitude);
        float faster = Mathf.Max(last.magnitude, previous.magnitude);
        if (faster < 0.01f) return false;
        return Vector3.Angle(last, previous) <= MaxVehicleTurnDegrees && slower / faster >= MinVehicleSpeedRatio;
    }

    // #220: 차가 실제로 움직였는지는 최근 관측 전체(최대 5개, 약 1.2초)의 처음과 끝으로 본다.
    // 11/18 밤 걷기에서 7~8m 앞 주차 차의 위치가 관측마다 0.3~0.5m 흔들렸는데, 관측 간격이 0.3초라
    // 연속 두 관측 사이 속도가 2~4m/s로 나와 위 기준(속도·방향·크기 비)을 다 넘었다(car#2·#13).
    // 흔들림은 오가므로 구간 전체로 보면 거의 안 움직인다. 그래서 그 구간에서 흔들림의 2배보다 많이 움직이고,
    // 구간 평균 속도도 MinVehicleApproachSpeed 이상이어야 한다. 다가오는 차는 관측 3번(0.3초 간격이면 0.6초)에 5m/s면 3m를 가서 늦어지지 않는다.
    // 구간 길이는 따로 보지 않는다. 탐지가 빠른 폰(0.2초 간격)에서 빠른 차를 한 관측 늦게 잡게 된다.
    // #229: 구간은 폰이 빨리 돌지 않을 때 찍은 마지막 관측들(WorldTracker.SteadyObservationCount)이다.
    private static bool MovedBeyondNoise(WorldTrack track, Vector3 playerPos, float minSpeed)
    {
        if (!TryGetSteadySpan(track, out Vector3 oldest, out Vector3 newest, out float span)) return false;
        float moved = HorizontalDistance(oldest, newest);
        if (moved / span < minSpeed) return false;
        return moved > 2f * WorldTracker.PositionNoise(HorizontalDistance(newest, playerPos));
    }

    // 11/20(11/18 밤 car#61): 같은 차라면 "상자 높이 × 바닥 광선 거리"가 거의 일정하다(가까워지면 상자가 그만큼 커진다).
    // car#61은 1.7초 동안 거리가 14.0 → 9.0m로 줄었는데 상자 높이는 0.08 → 0.09로 그대로였다(비 0.72). 서 있는 먼 주차 차인데,
    // 먼 곳은 광선이 거의 수평이라 바닥 높이가 조금만 달라도 거리가 몇 m씩 바뀌어서 걸어가는 동안 거리가 빨리 줄었다.
    // #220(WorldTracker.HasConsistentApparentSize)은 연속 두 관측만 1.45배로 봐서(쌍마다 8%) 통과했다.
    // 그래서 최근 관측 구간(MovedBeyondNoise와 같은 구간)의 처음과 끝도 비교한다. 11/18 밤·11/19 로그의 차 위험 시작에서
    //   0.46~0.76(car#61·#103·#229, 11/19 #8)과 1.32~1.61(car#6·#80, 11/19 #10)은 모두 헛경고였고,
    //   0.89~1.11(car#2·#13·#78, 11/19 #9·#17·#99)에는 맞은 경고(11/19 #17)도 있었다.
    // 잘린 상자는 높이가 줄어 비교하지 않는다. 비교할 상자가 두 개 없으면(가까이 와서 잘림, 상자를 모름) 막지 않는다.
    public const float MaxSpanSizeChange = 1.25f;

    private static bool HasConsistentSizeOverSpan(WorldTrack track)
    {
        int n = Mathf.Min(track.measuredHistory.Count, Mathf.Min(track.measuredHistoryBoxes.Count, track.measuredHistoryRanges.Count));
        int first = n - Mathf.Min(n, WorldTracker.SteadyObservationCount(track));
        int oldest = -1, newest = -1;
        for (int i = first; i < n; i++)
        {
            if (!IsUncutBox(track.measuredHistoryBoxes[i]) || track.measuredHistoryRanges[i] <= 0f) continue;
            if (oldest < 0) oldest = i;
            newest = i;
        }
        if (oldest < 0 || newest == oldest) return true;
        float ratio = track.measuredHistoryBoxes[newest].height * track.measuredHistoryRanges[newest]
            / (track.measuredHistoryBoxes[oldest].height * track.measuredHistoryRanges[oldest]);
        return ratio <= MaxSpanSizeChange && ratio >= 1f / MaxSpanSizeChange;
    }

    /// <summary>
    /// 11/20(우선순위 6, 11/18 낮 "먼 사람을 5m로" 1~3번): 마지막 관측의 상자에 비해 바닥 광선 거리가 너무 짧은 사람인지.
    /// 사람은 키가 비슷해서 "상자 높이 × 광선 거리"가 거의 일정하다. 11/18 밤·11/19 로그의 사람 위험 시작 17번 중 15번이 0.96~1.6(중앙값 약 1.2)이었다.
    /// 먼 곳은 광선이 거의 수평이라 바닥 높이가 조금만 달라도 거리가 크게 짧아진다(차 car#61과 같다). 15m 어른을 5m로 잡으면 약 0.4다.
    /// 키 작은 사람을 놓치지 않게 기준을 낮게 둔다. 거리가 맞으면 어린이(1.1m) 약 0.8, 걸음마 아이(0.85m) 약 0.6이다.
    /// HazardEventPublisher는 이런 사람으로 위험을 새로 시작하지 않고 주의로 알린다(이미 위험이면 유지).
    /// 정답을 아는 낮은 값 사례가 아직 없다(11/19 12:57 person#18 0.65·#21 0.72는 무엇인지 확인 못 함). 걷기 로그로 기준을 다시 본다.
    /// 잘린 상자(가까운 사람의 발·머리가 화면 밖)와 상자를 모르는 관측은 보지 않는다.
    /// </summary>
    public static bool PersonLooksFartherThanMeasured(WorldTrack track)
    {
        if (track.label != DetectionLabels.Person || !IsUncutBox(track.lastBox) || track.lastRange <= 0f) return false;
        return track.lastBox.height * track.lastRange < MinPersonSizeRange;
    }

    public const float MinPersonSizeRange = 0.5f;

    // 화면 가장자리에 걸리지 않은 상자(WorldTracker.HasConsistentApparentSize와 같은 기준).
    private static bool IsUncutBox(Rect box)
    {
        const float margin = 0.01f;
        return box.width > 0f && box.height > 0f
            && box.xMin > margin && box.xMax < 1f - margin
            && box.yMin > margin && box.yMax < 1f - margin;
    }

    // 스무딩한 속도나 최근 관측 구간(MovedBeyondNoise와 같은 구간)의 평균 속도 중 하나라도 maxSpeed를 넘는지.
    private static bool LooksFasterThan(WorldTrack track, Vector3 horizontalVelocity, float maxSpeed)
    {
        if (horizontalVelocity.magnitude > maxSpeed) return true;
        return TryGetSteadySpan(track, out Vector3 oldest, out Vector3 newest, out float span)
            && HorizontalDistance(oldest, newest) / span > maxSpeed;
    }

    // 폰이 빨리 돌지 않을 때 찍은 마지막 관측들(WorldTracker.SteadyObservationCount)의 처음·끝 위치와 걸린 시간. 두 개 미만이면 false.
    private static bool TryGetSteadySpan(WorldTrack track, out Vector3 oldest, out Vector3 newest, out float span)
    {
        oldest = newest = default;
        span = 0f;
        int n = track.measuredHistory.Count;
        int first = n - Mathf.Min(n, WorldTracker.SteadyObservationCount(track));
        if (n - first < 2) return false;
        span = track.measuredHistoryTimes[n - 1] - track.measuredHistoryTimes[first];
        if (span < 0.001f) return false;
        oldest = track.measuredHistory[first];
        newest = track.measuredHistory[n - 1];
        return true;
    }

    // 자동차·트럭·버스. 자전거·오토바이는 WorldTracker.IsFastVehicle이지만 MaxCarApproachSpeed를 쓰지 않는다.
    private static bool IsCar(string label) => label == DetectionLabels.Car || label == DetectionLabels.Truck || label == DetectionLabels.Bus;

    // #170 리뷰: 혼자 서 있는 차도 두 관측이 위치 흔들림(PositionNoise, 최대 0.8m)만큼 반대로 튀면 0.3초 사이 5m/s처럼 보인다.
    // 그래서 두 관측 사이 이동이 흔들림의 2배보다 확실히 커야 한다. 10m/s 차는 0.3초에 3m라 통과하고, 5m/s 차는 예전처럼 3번째에 본다.
    private static bool IsFastLoneVehicleOnSecondSighting(WorldTrack track, Vector3 playerPos)
    {
        if (track.hitCount != 2 || track.rawVelocityCount < 1 || track.startedNearOtherVehicle) return false;
        if (track.motionContradicted || WorldTracker.IsNearParkedSpot(track)) return false;
        if (track.measuredHistory.Count < 2) return false;
        // #229: 두 관측 모두 폰이 빨리 돌지 않을 때 찍었어야 한다. car#7(11/19)은 돌면서 본 두 관측이 4m 차이 나서 이 예외로 위험이 됐다.
        if (WorldTracker.SteadyObservationCount(track) < 2) return false;
        Vector3 raw = track.lastRawVelocity;
        raw.y = 0f;
        if (raw.magnitude < FastVehicleTwoHitSpeed) return false;

        Vector3 first = track.measuredHistory[track.measuredHistory.Count - 2];
        Vector3 second = track.measuredHistory[track.measuredHistory.Count - 1];
        float moved = HorizontalDistance(first, second);
        return moved > 2f * WorldTracker.PositionNoise(HorizontalDistance(second, playerPos));
    }

    // 차량은 0.2m 그대로다. 사람은 위치 흔들림보다 크게 가까워져야 한다(#121).
    // 3.5m 앞에 서 있는 사람이 흔들림 때문에 다가오는 것으로 판정돼 위험·주의를 오갔다.
    private static float ApproachMargin(WorldTrack track, float distance)
    {
        if (WorldTracker.IsFastVehicle(track.label)) return 0.2f;
        return Mathf.Max(0.2f, WorldTracker.PositionNoise(distance));
    }

    // 지금은 복도 밖에 있는 동적 물체가, 최근 이동 방향을 그대로 5m 더 연장했을 때
    // 복도 안에 들어오는지를 미리 내다본다. 이걸로 "아직 안 보이지만 곧 다가올 차"를
    // 복도 진입 전에 미리 낮은 톤으로 알릴 수 있다.
    private static bool IsApproachingHallway(WorldTrack track, Vector3 playerPos, Vector3 hallwayForward, float hallwayLength, float hallwayHalfWidth)
    {
        if (track.positionHistory.Count < 2) return false;

        Vector3 oldest = track.positionHistory[0];
        Vector3 newest = track.positionHistory[track.positionHistory.Count - 1];
        Vector3 movement = newest - oldest;

        // 거의 안 움직였으면 방향 자체가 무의미하다. 사람은 위치 흔들림만큼은 움직여야 방향을 믿는다(#121).
        float minMovement = WorldTracker.IsFastVehicle(track.label)
            ? 0.3f
            : Mathf.Max(0.3f, WorldTracker.PositionNoise(HorizontalDistance(newest, playerPos)));
        if (movement.magnitude < minMovement) return false;

        Vector3 dir = movement.normalized;
        Vector3 projectedPos = newest + dir * 5f;

        return IsInHallway(projectedPos, playerPos, hallwayForward, hallwayLength, hallwayHalfWidth);
    }

    // 11/20: 차·오토바이·자전거가 최근 관측 구간(약 1초)에서 위치 흔들림 안에서만 움직였는지. Evaluate는 복도 안 5m면 서 있는 차처럼 위험으로 본다.
    // 정지 판정(WorldTracker, 직전 관측과 0.3m 안이 3번 연속)은 흔들림에 자주 깨진다. 11/18 밤·11/19 로그의 서 있던 차는
    // 연속 관측 사이가 3m 앞에서 0.14~0.5m, 5m 앞에서 0.14~0.81m였다(car#80·#88·#99). 그래서 5m 안 멈춘 차를 3m쯤에서야 알리거나 놓쳤다
    // (SideParkedCarSimulationTests: 길 가운데 멈춘 차 20번 중 6번 놓침).
    // 흔들림은 오가므로 구간 처음과 끝을 보면 거의 안 움직인다(#220 MovedBeyondNoise와 같은 구간). 기준은 흔들림 크기(거리의 20%, 0.3~0.8m)다.
    // WorldTracker의 정지 판정은 그대로 둔다. 거기서 정지로 보면 트랙 위치가 고정돼서, 천천히 다가오는 차를 잘못 정지로 보면 다가옴을 못 본다.
    // 여기서는 판정만 바꾸고 위치는 그대로다. 그래서 초속 1m쯤 천천히 움직이는 차도 복도 안 5m면 위험이 된다(안전 쪽).
    public const int MinStoppedObservations = 3;

    // 11/22: 지금은 느린 차 다가옴(SlowCarApproachSpeed)의 "길 한가운데" 폭으로만 쓴다(깔때기 안이면서 이 폭 안).
    // 서 있는 차 위험은 깔때기(HallwayHalfWidthAt)로 바꿨다. 아래는 이 폭을 정할 때의 기록이다.
    // 11/20: 멈춘 차·오토바이·자전거는 복도 좌우 이 폭(m) 안일 때만 "서 있는 차" 위험이다(복도 폭보다 넓으면 복도 폭).
    // 위 판정으로 멈춘 차를 잘 잡게 되면, 주차 줄 옆을 바짝 붙어 걸을 때 1m 옆 범퍼까지 위험이 된다(시뮬레이션 1.20 → 2.95번).
    // 앱은 차 위치를 상자 아래 한 점(네 곳 거리 중앙값)으로 잡아서, 정면을 막은 넓은 차도 가운데에서 약 0.5m 옆으로,
    // 길에 끝만 걸친 차는 약 1m 옆으로 잡힌다. 그래서 너무 좁히면 길을 막은 차를 놓친다.
    // SideParkedCarSimulationTests(걷는 방향 복도): 0.8m는 끝만 걸친 차를 20번 중 1~2번 놓쳤고, 1.0m는 바짝 붙어 걸을 때 1.90번,
    // 0.9m는 놓침 0에 1.35번이었다. 사람은 넣지 않는다(위치를 발밑으로 잡아 폭이 좁다).
    public const float StoppedVehicleHalfWidth = 0.9f;
    public const float MinStoppedSpanSeconds = 0.5f;

    private static bool LooksStoppedVehicle(WorldTrack track, Vector3 playerPos)
    {
        if (!WorldTracker.IsFastVehicle(track.label) || track.state != WorldTrackState.Confirmed) return false;
        if (WorldTracker.SteadyObservationCount(track) < MinStoppedObservations) return false;
        if (!TryGetSteadySpan(track, out Vector3 oldest, out Vector3 newest, out float span) || span < MinStoppedSpanSeconds) return false;
        float tolerance = Mathf.Max(0.3f, WorldTracker.PositionNoise(HorizontalDistance(newest, playerPos)));
        return HorizontalDistance(oldest, newest) <= tolerance;
    }

    // 거리는 모두 수평으로 잰다. 위험 이벤트의 거리(HazardEventPublisher)와 같다(#132).
    // 사용자 위치는 눈높이(약 1.6m)라 3D 거리로 재면 "5m 이내"가 수평 약 4.74m로 줄었다.
    // 가까이서는 다가오는 만큼도 작게 계산됐다.
    private static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }

    // 11/22 깔때기 복도(찬빈·성운·규민 합의). 걷는 방향 앞 거리별 좌우 반폭(m). 0m 0.75 → 5m 0.8 → 8m 1.25(씬 복도 반폭) → 그 뒤 1.25.
    // 11/22 걷기에서 인도 옆에 세운 차(옆 0.85~0.9m)가 "바로 앞 자동차"로 5번 알려졌다. 가까운 곳은 좁혀서 옆 차·사람을 빼고,
    // 5~8m는 이어지게 넓혀서 다가오는 차가 갑자기 복도 밖으로 나가지 않게 한다(성운 리뷰: 5m에서 폭이 갑자기 바뀌면 깜빡인다).
    // 발밑 0.75m는 몸 반폭 약 0.25m + 위치 오차 0.5m(성운 리뷰 최소 0.75m).
    // 화면의 복도 표시(HallwayVisualizer)도 이 함수를 그대로 써서 판정과 같은 모양을 그린다(규민 요청).
    public const float FunnelNearHalfWidth = 0.75f;
    public const float FunnelMidHalfWidth = 0.8f;
    public const float FunnelMidDistance = 5f;
    // 8m 뒤 반폭은 씬의 네모 복도 반폭(HazardWarningManager.hallwayHalfWidth, 씬 SceneSimCheong 값 1.25)과 같은 값이다.
    // 씬 값을 바꾸면 이것도 같이 바꾼다(#264 성운 리뷰). 판정에서는 네모 반폭보다 넓어지지 않게 자른다(IsInFunnel).
    public const float FunnelFarHalfWidth = 1.25f;
    public const float FunnelFarDistance = 8f;

    /// <summary>
    /// 걷는 방향으로 forwardDistance m 앞에서 위험 복도(깔때기)의 좌우 반폭(m). 0m 0.75 → 5m 0.8 → 8m 1.25로 이어지고, 8m 뒤는 1.25다.
    /// 앞 거리가 0보다 작으면(뒤) 0m 값을 준다. 복도 길이(15m)는 따로 본다.
    /// </summary>
    public static float HallwayHalfWidthAt(float forwardDistance)
    {
        if (forwardDistance <= FunnelMidDistance)
            return Mathf.Lerp(FunnelNearHalfWidth, FunnelMidHalfWidth, Mathf.Clamp01(forwardDistance / FunnelMidDistance));
        return Mathf.Lerp(FunnelMidHalfWidth, FunnelFarHalfWidth, (forwardDistance - FunnelMidDistance) / (FunnelFarDistance - FunnelMidDistance));
    }

    // 11/22(규민 의견): 이미 위험인 대상이 풀리는 폭은 깔때기 선에서만 이만큼(m) 넓다. 위험↔옆 경계에서 위치가 흔들릴 때
    // 위험이 켜졌다 꺼졌다 하며 음성·진동·화면이 깜빡이지 않게 한다. 네모 복도 선(hallwayHalfWidth)은 넓히지 않아서 네모 밖으로 나가면 바로 빠진다.
    // 들어올 때는 여유 없이 깔때기 선에서 바로 위험이다. 판정이 풀린 뒤 1초 유지(ApplyImminentHold)는 이와 따로 그대로다.
    public const float FunnelReleaseMargin = 0.2f;

    // 계단은 폭이 넓어 사용자가 비켜 갈 수 없어서 깔때기 없이 네모 복도 그대로다(11/22 합의).
    private static bool UsesFullHallway(string label) => label == DetectionLabels.Stairs;

    // 네모 복도 안의 점이 깔때기 안인지. 위험 중이면 깔때기 반폭 + FunnelReleaseMargin(네모 반폭을 넘지 않음).
    private static bool IsInFunnel(string label, Vector3 worldPos, Vector3 playerPos, Vector3 hallwayForward, float hallwayHalfWidth, bool wasImminent)
    {
        if (UsesFullHallway(label)) return true;
        if (!TryHallwayCoordinates(worldPos, playerPos, hallwayForward, out float forwardDist, out float sideDist)) return false;
        float halfWidth = HallwayHalfWidthAt(forwardDist) + (wasImminent ? FunnelReleaseMargin : 0f);
        return Mathf.Abs(sideDist) <= Mathf.Min(halfWidth, hallwayHalfWidth);
    }

    // 걷는 방향(복도 방향) 기준 왼쪽·오른쪽. 복도 방향을 모르거나 정확히 가운데면 OnPath.
    private static PathSide SideOf(Vector3 worldPos, Vector3 playerPos, Vector3 hallwayForward)
    {
        if (!TryHallwayCoordinates(worldPos, playerPos, hallwayForward, out _, out float sideDist)) return PathSide.OnPath;
        if (sideDist > 0f) return PathSide.Right;
        return sideDist < 0f ? PathSide.Left : PathSide.OnPath;
    }

    // 복도 방향 기준 "앞으로 얼마나, 옆으로 얼마나"(m, 오른쪽 +). 복도 방향을 모르면 false.
    private static bool TryHallwayCoordinates(Vector3 worldPos, Vector3 playerPos, Vector3 hallwayForward, out float forwardDist, out float sideDist)
    {
        forwardDist = sideDist = 0f;
        Vector3 forward = hallwayForward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f) return false;
        forward.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        Vector3 offset = worldPos - playerPos;
        forwardDist = Vector3.Dot(offset, forward);
        sideDist = Vector3.Dot(offset, right);
        return true;
    }

    // 월드 좌표 하나가, 사용자 기준 복도(사각형) 안에 있는지 판정.
    // 복도 방향(forward)과 그 수평 직각(right)을 기준 축으로 삼아, 그 좌표를 "앞으로 얼마나, 옆으로 얼마나"인지로
    // 투영(Dot product)한 뒤, 그 값이 복도의 길이/폭 범위 안인지 확인하는 방식.
    private static bool IsInHallway(Vector3 worldPos, Vector3 playerPos, Vector3 hallwayForward, float hallwayLength, float hallwayHalfWidth)
    {
        Vector3 offset = worldPos - playerPos;

        Vector3 forward = hallwayForward;
        forward.y = 0f; // 위아래 기울기는 무시 - 평면상의 복도이므로
        if (forward.sqrMagnitude < 0.0001f) return false; // 폰이 바로 위·아래를 봐서 방향을 모름
        forward.Normalize();

        Vector3 right = Vector3.Cross(Vector3.up, forward);

        float forwardDist = Vector3.Dot(offset, forward);
        float sideDist = Vector3.Dot(offset, right);

        if (forwardDist < 0f || forwardDist > hallwayLength) return false; // 뒤에 있거나 너무 멀면 제외
        if (Mathf.Abs(sideDist) > hallwayHalfWidth) return false; // 좌우 폭을 벗어나면 제외

        return true;
    }
}

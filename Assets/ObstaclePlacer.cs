using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// 확정(Confirmed)된 WorldTrack을, 실제 3D 원기둥+라벨로 화면에 스폰하고 갱신하는 역할.
/// "어떤 물체인지 판단"은 WorldTracker의 몫이고, 이 클래스는 "판단된 결과를 어떻게 보여줄지"만 담당한다.
/// static 클래스인 이유: 상태를 자체적으로 갖지 않고, 매번 WorldTrack을 받아서 그 상태를 그대로 반영하기 때문.
/// </summary>
public static class ObstaclePlacer
{
    // 라벨별 원기둥 크기(지름/높이) - 실측이 아니라, 시연에서 보기 좋고 안전 마진을 주기 위한 고정값.
    // 특히 차량류는 실제 차 크기보다 작게 잡았는데, 대신 GetPushDistance로 안전 거리를 별도로 확보한다.
    public static float GetFixedDiameterForLabel(string label)
    {
        switch (label)
        {
            case "person": return 0.6f;
            case "car": return 1.0f;
            case "truck": return 1.3f;
            case "bus": return 1.5f;
            case "motorcycle": return 0.7f;
            case "bicycle": return 0.7f;
            case "bollard": return 0.4f;
            case "kickboard": return 0.5f;
            case "pillar": return 0.5f;
            case "stairs": return 1.2f;
            case "curb": return 0.3f;
            case DetectionLabels.Crosswalk: return 2.0f; // #202: 바닥에 넓게 깔린 것이라 개발 모드에서 납작한 원판으로 보인다
            default: return 0.6f;
        }
    }

    public static float GetFixedHeightForLabel(string label)
    {
        switch (label)
        {
            case "person": return 1.7f;
            case "car": return 1.5f;
            case "truck": return 2.2f;
            case "bus": return 2.8f;
            case "bollard": return 0.8f;
            case "pillar": return 1.8f;
            case "stairs": return 0.5f;
            case "curb": return 0.15f;
            case DetectionLabels.Crosswalk: return 0.05f;
            case "kickboard": return 1.0f;
            case "bicycle": case "motorcycle": return 1.1f;
            case "fire hydrant": return 0.7f;
            case "traffic light": return 2.5f;
            case "stop sign": return 2.0f;
            case "parking meter": return 1.2f;
            case "bench": return 0.8f;
            default: return 1.0f;
        }
    }

    public static Color GetColorForLabel(string label)
    {
        switch (label)
        {
            case "person": return Color.yellow;
            case "car": case "truck": case "bus": return Color.blue;
            case "bollard": return Color.black;
            case "curb": return Color.gray;
            case "kickboard": return Color.green;
            case "pillar": return Color.gray;
            case "stairs": return new Color(0.55f, 0.35f, 0.2f); // 갈색 (Unity Color엔 brown이 없음)
            case "bicycle": case "motorcycle": return Color.cyan;
            case "traffic light": return Color.gray;
            case "fire hydrant": return Color.red;
            case "stop sign": return Color.red;
            case "parking meter": return Color.gray;
            case "bench": return Color.gray;
            case DetectionLabels.Crosswalk: return Color.white;
            default: return Color.gray;
        }
    }

    // 차량류는, 실제 방향(정면/측면)을 알 수 없다는 한계를 안고 가는 대신, 사용자 반대편으로
    // 고정 거리(2.5m)만큼 밀어서 항상 여유를 둔다. 그 외 물체는 자기 반지름만큼만 민다 -
    // (밀지 않으면 원기둥 중심이 실제 물체 중심에 겹쳐서, 원기둥 앞쪽 절반이 사용자 쪽으로
    //  파고든 것처럼 보이기 때문)
    public static float GetPushDistance(string label, float diameter)
    {
        if (label == "car" || label == "truck" || label == "bus")
        {
            return 2.5f;
        }
        return diameter / 2f;
    }

    // 물리적으로 위치가 절대 안 바뀌는 라벨만 여기 등록한다.
    // "지금 안 움직이고 있는 것"(정차한 차 등)은 여기 해당 안 되고, WorldTrack.BehavesStatic이 따로 잡는다.
    public static bool IsStaticClass(string label)
    {
        switch (label)
        {
            case "bollard": case "curb": case "pillar": case "stairs": case "hole":
            case "traffic light": case "fire hydrant": case "stop sign":
            case "parking meter": case "bench": case "potted plant":
            case DetectionLabels.Crosswalk: // #202: 바닥에 칠한 줄무늬라 안 움직인다
                return true;
            default:
                return false;
        }
    }

    // 이 거리보다 멀리서 관측된 건, 스폰 후보로 삼지 않는다. (멀리서 관측된 건 위치가 불안정할 수 있으므로)
    // 동적 물체는 길게(15m) - 차 등은 미리 알아야 반응할 시간이 있음.
    // #146: 정적 물체는 1학기부터 3.5m였다("어차피 안 움직이니 가까워질 때까지 기다려도 안전").
    // 11/17 걷기에서 볼라드를 6~7m에서 이미 잡았는데 3.5m 밖 관측을 버려서 1.9·2.3m에서야 경고했다(두 번째는 8초 늦음).
    // 걸으면서 2m 앞에서 처음 들으면 피할 시간이 짧아서 6m까지 받는다. 위험은 여전히 복도 안 5m부터다(HazardEvaluator).
    // 연석·구멍은 바닥에 붙은 납작한 것이라 먼 거리 위치가 더 불안정해서 3.5m 그대로 둔다(지금은 둘 다 경고 대상이 아니다).
    public const float StaticMaxDistance = 6f;
    public const float FlatStaticMaxDistance = 3.5f;
    // 정적 물체 위치는 이 거리 안까지 와서 확정한다. 먼 관측으로 잡은 위치가 굳으면 가까이서 거리가 틀린다(#146).
    // 예전에는 관측이 3.5m 안에서만 들어와서 확정 위치도 늘 3.5m 안 관측이었다. 그 기준을 그대로 둔다.
    public const float StaticPositionLockDistance = 3.5f;

    // #202: 횡단보도는 두 번 연속(횡단보도 주기) 본 뒤 5m 전에 알려야 한다. 횡단보도 모델은 4주기에 한 번 돌아서
    // 한 번 더 보는 동안 1.2초(Flip5)~2초(Buddy3), 걸어서 약 1.5~2.8m 다가간다. 처음 보는 주기도 늦을 수 있어 10m부터 받는다.
    // 바닥에 납작한 것이라 먼 거리 위치는 흔들리지만, 위험이 아니라 "앞에 횡단보도가 있다"는 안내라서 괜찮다고 본다.
    // 위치는 가까운 관측이 들어올수록 최근 3개의 중앙값으로 고쳐진다(WorldTracker).
    public const float CrosswalkMaxDistance = 10f;

    public static float GetMaxDistanceForLabel(string label, bool isStatic)
    {
        if (!isStatic) return 15f;
        if (label == DetectionLabels.Crosswalk) return CrosswalkMaxDistance;
        return label == "curb" || label == "hole" ? FlatStaticMaxDistance : StaticMaxDistance;
    }

    /// <summary>
    /// 정적 트랙의 위치를 영구히 확정할지. 4번 이상 관측됐고 사용자와 수평으로 StaticPositionLockDistance 안이어야 한다(#146).
    /// 확정 전까지는 WorldTracker가 최근 관측 3개의 중앙값으로 계속 고친다.
    /// </summary>
    public static bool ShouldLockStaticPosition(WorldTrack track, Vector3 playerPosition)
    {
        if (!track.isStatic || track.hitCount < 4) return false;
        Vector3 offset = track.position - playerPosition;
        offset.y = 0f;
        return offset.magnitude <= StaticPositionLockDistance;
    }

    /// <summary>
    /// 확정된 트랙 하나를 화면에 스폰하거나(최초 1회), 이미 스폰된 것이면 위치/라벨을 갱신한다.
    /// OnDeviceDetector가 매 프레임 각 트랙에 대해 이 함수를 호출한다.
    ///
    /// "확신 후 배치" 원칙: Confirmed 상태가 됐다고 바로 스폰하지 않고, 정적/동적 각각의
    /// 기준 거리 안으로 들어와야 비로소 화면에 나타난다. 먼 거리에서의 불안정한 위치를
    /// 그대로 노출하지 않기 위함.
    /// </summary>
    public static void ApplyTrackVisuals(WorldTrack track, string label, GameObject cylinderPrefab, Transform playerTransform)
    {
        float height = GetFixedHeightForLabel(label);
        float diameter = GetFixedDiameterForLabel(label);

        if (track.state != WorldTrackState.Confirmed) return;

        if (!track.visualsSpawned)
        {
            float distToPlayerNow = Vector3.Distance(track.position, playerTransform.position);
            float spawnDistanceThreshold = IsStaticClass(label) ? 5f : 10f;
            if (distToPlayerNow > spawnDistanceThreshold) return; // 아직 멀어서, 계속 내부적으로만 관측

            track.visualsSpawned = true;
            if (cylinderPrefab == null) return;

            Vector3 rayDirNormalized = (track.position - playerTransform.position).normalized;
            float pushDist = GetPushDistance(label, diameter);
            Vector3 adjustedCenter = track.position + rayDirNormalized * pushDist;

            GameObject instance = Object.Instantiate(cylinderPrefab, adjustedCenter + Vector3.up * (height / 2f), Quaternion.identity);
            instance.AddComponent<BlinkWarning>(); // 위험 판정 시 색 깜빡임을 위해 항상 붙여둠

            // 스폰된 원기둥끼리 서로 Raycast에 걸리지 않도록 전용 레이어로 분리
            // (지형 레이캐스트가 이전에 스폰된 다른 원기둥에 맞아버리는 걸 방지)
            foreach (Transform child in instance.GetComponentsInChildren<Transform>(true))
            {
                child.gameObject.layer = LayerMask.NameToLayer("SpawnedHazards");
            }

            instance.transform.localScale = new Vector3(diameter, height, diameter);
            instance.name = $"{label}_{track.id}";

            Renderer renderer = instance.GetComponentInChildren<Renderer>();
            if (renderer != null) renderer.material.color = GetColorForLabel(label);

            GameObject labelObj = new GameObject("Label");
            labelObj.transform.position = adjustedCenter + Vector3.up * (height / 2f + 0.3f);

            float distToPlayer = Vector3.Distance(adjustedCenter, playerTransform.position);
            string labelText = $"{label}\nid: {track.id}, {distToPlayer:F1}m";

            TextMesh mainText = CreateOutlinedLabel(labelObj.transform, Vector3.zero, out TextMesh shadowText);
            mainText.text = labelText;
            shadowText.text = labelText;

            // 사용자 모드에서 원기둥과 함께 숨겨지도록 자식으로 둔다. 월드 크기는 유지되어 글자가 찌그러지지 않는다.
            labelObj.transform.SetParent(instance.transform, worldPositionStays: true);

            track.instance = instance;
            track.labelObj = labelObj;
            track.labelText = mainText;
            track.shadowLabelText = shadowText;
            HazardView.Register(track.id, instance); // 깜빡임과 표시 여부는 C(HazardView)가 트랙 id로 다룬다
            return;
        }

        // 이미 스폰된 것 - 위치 갱신 (확정된 정적 위치는 다시 흔들지 않는다.)
        if (!(track.isStatic && track.positionConfirmed) && !track.BehavesStatic)
        {
            Vector3 rayDirNormalized = (track.position - playerTransform.position).normalized;
            float pushDist = GetPushDistance(label, diameter);
            Vector3 adjustedCenter = track.position + rayDirNormalized * pushDist;
            track.instance.transform.position = adjustedCenter + Vector3.up * (height / 2f);
        }

        // 정적 물체가 4번 이상 관측되고 3.5m 안까지 왔으면, 그 위치를 영구히 확정(#146)
        if (ShouldLockStaticPosition(track, playerTransform.position))
        {
            track.positionConfirmed = true;
        }

        track.labelObj.transform.position = track.instance.transform.position + Vector3.up * (height / 2f + 0.3f);
        float distUpdate = Vector3.Distance(track.instance.transform.position, playerTransform.position);
        string updatedText = $"{label}\nid: {track.id}, {distUpdate:F1}m";
        track.labelText.text = updatedText;
        if (track.shadowLabelText != null) track.shadowLabelText.text = updatedText;
    }

    // 검은 그림자 텍스트를 살짝 겹쳐서, 밝은 배경(하늘 등) 위에서도 라벨 글씨가 잘 읽히게 만드는 헬퍼.
    // BillboardLabel을 둘 다 붙여서, 사용자가 어느 각도에서 보든 텍스트가 항상 카메라를 향하게 한다.
    public static TextMesh CreateOutlinedLabel(Transform parent, Vector3 localPos, out TextMesh shadowText)
    {
        GameObject shadowObj = new GameObject("LabelShadow");
        shadowObj.transform.SetParent(parent, false);
        shadowObj.transform.localPosition = localPos + new Vector3(0.02f, -0.02f, 0f);
        TextMesh shadowMesh = shadowObj.AddComponent<TextMesh>();
        shadowMesh.fontSize = 24;
        shadowMesh.characterSize = 0.08f;
        shadowMesh.anchor = TextAnchor.LowerCenter;
        shadowMesh.alignment = TextAlignment.Center;
        shadowMesh.color = Color.black;
        shadowObj.AddComponent<BillboardLabel>();

        GameObject mainObj = new GameObject("LabelMain");
        mainObj.transform.SetParent(parent, false);
        mainObj.transform.localPosition = localPos;
        TextMesh mainMesh = mainObj.AddComponent<TextMesh>();
        mainMesh.fontSize = 24;
        mainMesh.characterSize = 0.08f;
        mainMesh.anchor = TextAnchor.LowerCenter;
        mainMesh.alignment = TextAlignment.Center;
        mainMesh.color = Color.white;
        mainObj.AddComponent<BillboardLabel>();

        Renderer shadowRenderer = shadowMesh.GetComponent<Renderer>();
        Renderer mainRenderer = mainMesh.GetComponent<Renderer>();
        if (shadowRenderer != null) shadowRenderer.sortingOrder = 0;
        if (mainRenderer != null) mainRenderer.sortingOrder = 1;

        shadowText = shadowMesh;
        return mainMesh;
    }
}
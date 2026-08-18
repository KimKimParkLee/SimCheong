using UnityEngine;

public class TouchPlacer : MonoBehaviour
{
    [SerializeField] private GameObject cylinderPrefab;
    [SerializeField] private LayerMask terrainLayerMask = ~0;
    [SerializeField] private float maxRayDistance = 50f;

    void Update()
    {
        if (Input.touchCount == 0) return;
        Touch touch = Input.GetTouch(0);
        if (touch.phase != TouchPhase.Began) return;

        if (TryPlaceAtScreenPoint(touch.position, terrainLayerMask, maxRayDistance, out Vector3 hitPos, out float dist))
        {
            Instantiate(cylinderPrefab, hitPos, Quaternion.identity);
            Debug.Log($"[TouchPlacer] 배치 성공: {hitPos}, distance={dist:F2}m");
        }
    }

    // 새로 추가 - Touch랑 YOLO 둘 다 재사용할 수 있는, 완전히 동일한 로직
    public static bool TryPlaceAtScreenPoint(Vector2 screenPoint, LayerMask mask, float maxDist, out Vector3 hitPos, out float distance)
    {
        hitPos = Vector3.zero;
        distance = 0f;

        Ray ray = Camera.main.ScreenPointToRay(screenPoint);
        if (Physics.Raycast(ray, out RaycastHit hit, maxDist, mask))
        {
            float floorDot = Vector3.Dot(hit.normal, Vector3.up);
            if (floorDot < 0.7f) return false;

            hitPos = hit.point;
            distance = hit.distance;
            return true;
        }
        return false;
    }
}
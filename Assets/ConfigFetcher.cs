using System.Collections;
using UnityEngine;
using UnityEngine.Networking;

public class ConfigFetcher : MonoBehaviour
{
    [SerializeField] private string configUrl = "https://실제-render-도메인/api/v1/simcheong/config/";
    [SerializeField] private SocketReceiver socketReceiver;

    void Start()
    {
        StartCoroutine(FetchAndConnect());
    }

    private IEnumerator FetchAndConnect()
    {
        using (UnityWebRequest request = UnityWebRequest.Get(configUrl))
        {
            request.SetRequestHeader("Cache-Control", "no-cache, no-store");
            request.SetRequestHeader("Pragma", "no-cache");
            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError($"[ConfigFetcher] 설정 조회 실패: {request.error}");
                yield break;
            }

            ConfigResponse config = JsonUtility.FromJson<ConfigResponse>(request.downloadHandler.text);

            if (string.IsNullOrEmpty(config.socket))
            {
                Debug.LogError("[ConfigFetcher] socket 값이 비어있음");
                yield break;
            }

            Debug.Log($"[ConfigFetcher] 서버 주소 수신: {config.socket}");
            Debug.Log($"[ConfigFetcher] socketReceiver null 여부: {socketReceiver == null}");  // 이 줄 추가
            socketReceiver.Connect(config.socket);
            Debug.Log("[ConfigFetcher] Connect 호출 완료");  // 이 줄도 추가
        }
    }

    [System.Serializable]
    private class ConfigResponse
    {
        public string socket;
    }
}
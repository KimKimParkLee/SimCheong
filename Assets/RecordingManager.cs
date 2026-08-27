using UnityEngine;
using UnityEngine.UI;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// 좌측 상단 토글 버튼으로, "현실 카메라 프레임"과 "스폰 결과가 보이는 화면"을
/// 동시에 기록해서, 나중에 두 영상을 나란히 비교할 수
/// 있게 만드는 녹화 기능.
/// </summary>
public class RecordingManager : MonoBehaviour
{
    [SerializeField] private OnDeviceDetector detector;
    [SerializeField] private TopDownView topDownView;
    [SerializeField] private Image recordButtonImage; // 녹화 중엔 빨강, 평소엔 흰색으로 바뀌는 토글 버튼
    [SerializeField] private Color idleColor = Color.white;
    [SerializeField] private Color recordingColor = Color.red;
    [SerializeField] private float captureInterval = 0.3f; // 추론 주기와 맞춰서, 매 추론 사이클마다 한 프레임씩

    private bool isRecording = false;
    private float nextCaptureTime;
    private string sessionFolder;
    private int frameIndex = 0;

    // 녹화 중엔 인코딩된 JPG 바이트만 메모리에 쌓아둠 (디스크 쓰기는 종료 후 일괄 처리)
    private List<byte[]> camFrames = new List<byte[]>();
    private List<byte[]> screenFrames = new List<byte[]>();

    // 좌측 상단 버튼의 OnClick에 연결
    public void ToggleRecording()
    {
        isRecording = !isRecording;
        recordButtonImage.color = isRecording ? recordingColor : idleColor;

        if (isRecording)
        {
            frameIndex = 0;
            camFrames.Clear();
            screenFrames.Clear();
            nextCaptureTime = Time.time;
        }
        else
        {
            StartCoroutine(FlushToDisk());
        }
    }

    void Update()
    {
        if (!isRecording) return;
        if (Time.time < nextCaptureTime) return;
        nextCaptureTime = Time.time + captureInterval;

        CaptureThisFrame();
    }

    /// <summary>
    /// 두 종류의 프레임을 각각 인코딩해서 메모리에 추가한다.
    ///   - "현실 카메라": OnDeviceDetector가 이미 매 추론마다 갱신해두는 rotatedTex를
    ///     그대로 읽어간다 (별도 캡처 없이 재사용).
    ///   - "화면에 보이는 것": TopDownView.mainDisplay.texture를 그대로 읽는다.
    ///     이게 1인칭이든 3인칭 추적 뷰든, "지금 사용자가 실제로 보고 있는 화면 전체"를
    ///     그대로 담는다는 게 핵심 - swap 상태와 무관하게 항상 메인 화면을 기록한다.
    /// </summary>
    private void CaptureThisFrame()
    {
        Texture2D camTex = detector.GetLatestRotatedTex();
        if (camTex != null)
        {
            camFrames.Add(camTex.EncodeToJPG(80));
        }

        Texture mainTex = topDownView.GetMainDisplayTexture();
        if (mainTex is RenderTexture mainRt)
        {
            // RenderTexture는 직접 EncodeToJPG를 못 하므로, ReadPixels로 일반 Texture2D에
            // 복사한 뒤 인코딩한다. RenderTexture.active를 임시로 바꿨다가 반드시 원래대로
            // 복원해야, 다른 코드의 렌더링에 영향을 주지 않는다.
            RenderTexture prevActive = RenderTexture.active;
            RenderTexture.active = mainRt;
            Texture2D screenTex = new Texture2D(mainRt.width, mainRt.height, TextureFormat.RGB24, false);
            screenTex.ReadPixels(new Rect(0, 0, mainRt.width, mainRt.height), 0, 0);
            screenTex.Apply();
            RenderTexture.active = prevActive;

            screenFrames.Add(screenTex.EncodeToJPG(80));
            Destroy(screenTex); // Texture2D는 GC 대상이 아니라 명시적 Destroy 필요
        }

        frameIndex++;
    }

    /// <summary>
    /// 녹화 종료 시점에, 메모리에 쌓아둔 프레임들을 디스크에 저장한다.
    /// 한 번에 다 쓰지 않고 framesPerBatch개마다 한 프레임씩 쉬어가며 써서,
    /// 종료 순간에도 큰 버벅임 없이 저장이 끝난다.
    /// </summary>
    private IEnumerator FlushToDisk()
    {
        sessionFolder = System.IO.Path.Combine(Application.persistentDataPath, $"Compare_{System.DateTime.Now:yyyyMMdd_HHmmss}");
        string camFolder = System.IO.Path.Combine(sessionFolder, "camera");
        string screenFolder = System.IO.Path.Combine(sessionFolder, "screen");
        System.IO.Directory.CreateDirectory(camFolder);
        System.IO.Directory.CreateDirectory(screenFolder);

        int framesPerBatch = 3;
        for (int i = 0; i < camFrames.Count; i++)
        {
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(camFolder, $"frame_{i:D5}.jpg"), camFrames[i]);
            if (i < screenFrames.Count)
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(screenFolder, $"frame_{i:D5}.jpg"), screenFrames[i]);

            if (i % framesPerBatch == 0) yield return null;
        }

        Debug.Log($"[RecordingManager] 저장 완료: {sessionFolder}, {camFrames.Count}프레임");
        camFrames.Clear();
        screenFrames.Clear();
    }
}
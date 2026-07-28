using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using Unity.Collections;

public class ARFrameStreamer : MonoBehaviour
{
    [SerializeField] private ARCameraManager cameraManager;
    [SerializeField] private SocketReceiver socketReceiver;
    [SerializeField] private float sendInterval = 0.15f;
    [SerializeField, Range(1, 100)] private int jpegQuality = 80;

    private float nextSendTime;

    void Update()
    {
        if (Time.time < nextSendTime) return;
        nextSendTime = Time.time + sendInterval;
        TryCaptureAndSend();
    }

    private void TryCaptureAndSend()
    {
        if (!cameraManager.TryAcquireLatestCpuImage(out XRCpuImage image))
        {
            Debug.Log("[ARFrameStreamer] CPU 이미지 획득 실패");
            return;
        }

        Debug.Log($"[ARFrameStreamer] 이미지 획득 성공: {image.width}x{image.height}");

        using (image)
        {
            var conversionParams = new XRCpuImage.ConversionParams
            {
                inputRect = new RectInt(0, 0, image.width, image.height),
                outputDimensions = new Vector2Int(image.width, image.height),
                outputFormat = TextureFormat.RGB24,
                transformation = XRCpuImage.Transformation.MirrorY
            };

            int size = image.GetConvertedDataSize(conversionParams);
            var buffer = new NativeArray<byte>(size, Allocator.Temp);
            image.Convert(conversionParams, buffer);

            Texture2D tex = new Texture2D(conversionParams.outputDimensions.x, conversionParams.outputDimensions.y, TextureFormat.RGB24, false);
            tex.LoadRawTextureData(buffer);
            tex.Apply();
            buffer.Dispose();

            byte[] jpgBytes = tex.EncodeToJPG(jpegQuality);
            Destroy(tex);

            Debug.Log($"[ARFrameStreamer] 전송 시도: {jpgBytes.Length} bytes");
            socketReceiver.SendBytes(jpgBytes);
        }
    }
}
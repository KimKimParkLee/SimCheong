using UnityEngine;

/// <summary>
/// YOLO 모델이 요구하는 정사각형(예: 640x640) 입력에 맞춰, 원본 이미지의 종횡비를
/// 유지한 채로 리사이즈하고 남는 여백을 회색으로 채우는 "레터박스" 전처리.
///
/// 종횡비를 무시하고 그냥 늘려서 정사각형으로 만들면 물체가 찌그러져 보여서
/// 탐지 정확도가 떨어지므로, 비율은 유지하고 부족한 부분만 여백으로 채운다.
/// 이 여백(pad)과 축소 비율(scale)은, 나중에 모델이 출력한 bbox 좌표를 다시
/// 원본 이미지 좌표계로 되돌릴 때 반드시 필요해서 out 매개변수로 함께 반환한다.
/// </summary>
public static class LetterboxUtil
{
    /// <summary>
    /// source: 회전까지 끝난, 실제 비율 그대로인 이미지
    /// 반환: targetSize x targetSize 레터박스 처리된 RGBA32 바이트 배열
    /// scale/padX/padY: OnDeviceDetector.ProcessOutput이 bbox를 역변환할 때 사용
    /// </summary>
    public static byte[] ToLetterboxedBytes(Texture2D source, int targetSize, out float scale, out int padX, out int padY)
    {
        int origW = source.width;
        int origH = source.height;

        // 가로/세로 중 더 작게 축소되는 쪽 비율을 채택 - 이래야 원본이 targetSize 안에 완전히 들어간다
        scale = Mathf.Min((float)targetSize / origW, (float)targetSize / origH);
        int newW = Mathf.RoundToInt(origW * scale);
        int newH = Mathf.RoundToInt(origH * scale);

        // 축소된 이미지를 정중앙에 배치하기 위한 여백
        padX = (targetSize - newW) / 2;
        padY = (targetSize - newH) / 2;

        Color32[] srcPixels = source.GetPixels32();
        Color32[] dstPixels = new Color32[targetSize * targetSize];

        // 여백은 YOLO 학습 시 표준으로 쓰이는 회색(114,114,114)으로 채운다
        Color32 gray = new Color32(114, 114, 114, 255);
        for (int i = 0; i < dstPixels.Length; i++) dstPixels[i] = gray;

        // 최근접 샘플링으로 리사이즈하며 붙여넣기 (속도 우선, 필요시 이후 bilinear로 개선 가능)
        for (int y = 0; y < newH; y++)
        {
            int srcY = Mathf.Clamp(Mathf.FloorToInt(y / scale), 0, origH - 1);
            for (int x = 0; x < newW; x++)
            {
                int srcX = Mathf.Clamp(Mathf.FloorToInt(x / scale), 0, origW - 1);
                dstPixels[(y + padY) * targetSize + (x + padX)] = srcPixels[srcY * origW + srcX];
            }
        }

        // CoreML이 요구하는 순수 바이트 배열(RGBA 순서)로 변환
        byte[] result = new byte[targetSize * targetSize * 4];
        for (int i = 0; i < dstPixels.Length; i++)
        {
            result[i * 4 + 0] = dstPixels[i].r;
            result[i * 4 + 1] = dstPixels[i].g;
            result[i * 4 + 2] = dstPixels[i].b;
            result[i * 4 + 3] = dstPixels[i].a;
        }
        return result;
    }
}
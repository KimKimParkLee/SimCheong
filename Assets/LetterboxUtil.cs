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
    /// scale/padX/padY: 탐지기(DetectionMapping)가 bbox를 역변환할 때 사용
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

        if (scale < 1f) DownscaleAverage(srcPixels, origW, origH, dstPixels, targetSize, newW, newH, padX, padY, scale);
        else
        {
            // 줄이지 않을 때는 최근접 샘플링. 폰 영상(480x640)을 640에 넣으면 배율이 1이라 그대로 복사된다.
            for (int y = 0; y < newH; y++)
            {
                int srcY = Mathf.Clamp(Mathf.FloorToInt(y / scale), 0, origH - 1);
                for (int x = 0; x < newW; x++)
                {
                    int srcX = Mathf.Clamp(Mathf.FloorToInt(x / scale), 0, origW - 1);
                    dstPixels[(y + padY) * targetSize + (x + padX)] = srcPixels[srcY * origW + srcX];
                }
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

    // 줄일 때는 결과 픽셀 하나가 덮는 원본 픽셀들의 평균을 쓴다(B-11). 최근접 샘플링은 줄일수록 픽셀을 건너뛰어
    // 가는 선과 작은 물체가 깨졌다: coco128 사람 맞힘이 640 → 416에서 123 → 97로 떨어졌다.
    static void DownscaleAverage(Color32[] src, int srcW, int srcH, Color32[] dst, int dstSize, int newW, int newH, int padX, int padY, float scale)
    {
        // 결과 x마다 덮는 원본 열 범위 [x0, x1)를 미리 구한다.
        var colStart = new int[newW];
        var colEnd = new int[newW];
        for (int x = 0; x < newW; x++)
        {
            colStart[x] = Mathf.Clamp(Mathf.FloorToInt(x / scale), 0, srcW - 1);
            colEnd[x] = Mathf.Clamp(Mathf.CeilToInt((x + 1) / scale), colStart[x] + 1, srcW);
        }

        for (int y = 0; y < newH; y++)
        {
            int y0 = Mathf.Clamp(Mathf.FloorToInt(y / scale), 0, srcH - 1);
            int y1 = Mathf.Clamp(Mathf.CeilToInt((y + 1) / scale), y0 + 1, srcH);
            int dstRow = (y + padY) * dstSize + padX;
            for (int x = 0; x < newW; x++)
            {
                int x0 = colStart[x], x1 = colEnd[x];
                int r = 0, g = 0, b = 0, count = 0;
                for (int sy = y0; sy < y1; sy++)
                {
                    int row = sy * srcW;
                    for (int sx = x0; sx < x1; sx++)
                    {
                        Color32 c = src[row + sx];
                        r += c.r;
                        g += c.g;
                        b += c.b;
                        count++;
                    }
                }
                dst[dstRow + x] = new Color32((byte)(r / count), (byte)(g / count), (byte)(b / count), 255);
            }
        }
    }
}
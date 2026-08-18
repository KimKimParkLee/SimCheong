using UnityEngine;
using Unity.Collections;

public static class LetterboxUtil
{
    // source: 회전까지 끝난, 실제 비율 그대로인 이미지
    // 반환: 640x640 레터박스 처리된 RGBA32 바이트 배열 + 역변환에 필요한 scale/pad
    public static byte[] ToLetterboxedBytes(Texture2D source, int targetSize, out float scale, out int padX, out int padY)
    {
        int origW = source.width;
        int origH = source.height;

        scale = Mathf.Min((float)targetSize / origW, (float)targetSize / origH);
        int newW = Mathf.RoundToInt(origW * scale);
        int newH = Mathf.RoundToInt(origH * scale);

        padX = (targetSize - newW) / 2;
        padY = (targetSize - newH) / 2;

        Color32[] srcPixels = source.GetPixels32();
        Color32[] dstPixels = new Color32[targetSize * targetSize];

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
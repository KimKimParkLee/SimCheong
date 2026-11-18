using System;
using System.IO;
using UnityEngine;

/// <summary>
/// A-21: 앱이 모델에 실제로 넣은 화면(레터박스까지 끝난 416x416)을 시험폰에 JPG로 저장한다.
/// 11/18 찬빈 걷기에서 아이폰 영상 프레임은 횡단보도 모델이 0.5~0.7로 잡는데, 같은 시각 앱 로그는 0.001~0.14였다.
/// 폰을 든 높이·각도가 달라서인지 앱 전처리 문제인지 가르려면 앱이 본 화면이 있어야 한다. 그 화면은 v2 학습 데이터로도 쓴다.
///
/// - 앱 저장 폴더(persistentDataPath)에 bench_save_frames 파일이 있을 때만 저장한다. 평소에는 아무것도 안 한다.
/// - 횡단보도 모델이 돈 주기 2번에 1장, 실행당 최대 MaxFiles장. Buddy3 약 1.9초, Flip5 약 1.2초에 한 장이다.
/// - 파일 이름은 폰 시각(로그와 같은 시계)과 그 주기 횡단보도 최고 conf다. 예: 140350_512_cw001.jpg (conf 0.001)
/// - 사람 얼굴·번호판이 찍히므로 시험폰과 성운 PC에서만 쓰고 깃허브에는 올리지 않는다.
/// </summary>
public static class ModelInputDump
{
    public const string SwitchFileName = "bench_save_frames";
    public const string FolderName = "frames";
    public const int SaveEveryCrosswalkRuns = 2;
    public const int MaxFiles = 1500; // JPG 한 장 약 40KB, 최대 약 60MB
    private const int JpgQuality = 90;

    private static bool? enabled;
    private static string folder;
    private static int crosswalkRuns;
    private static int savedFiles;
    private static Texture2D texture;

    /// <summary>스위치 파일이 있는지. 앱을 켤 때 한 번만 본다.</summary>
    public static bool IsEnabled
    {
        get
        {
            if (!enabled.HasValue)
            {
                try { enabled = File.Exists(Path.Combine(Application.persistentDataPath, SwitchFileName)); }
                catch (Exception) { enabled = false; }
                if (enabled.Value) Debug.Log($"[A 화면 저장] 켜짐: 횡단보도 주기 {SaveEveryCrosswalkRuns}번에 1장, 최대 {MaxFiles}장 → {FolderName}/");
            }
            return enabled.Value;
        }
    }

    /// <summary>
    /// 횡단보도 모델이 돈 주기마다 부른다. rgba는 모델 입력 그대로(size x size RGBA, 첫 줄 = 화면 맨 윗줄)다.
    /// crosswalkBest는 그 주기 횡단보도 최고 conf(기준값 아래 포함)다. 저장에 실패하면 이번 실행에서는 더 저장하지 않는다.
    /// </summary>
    public static void OnCrosswalkRun(byte[] rgba, int size, float crosswalkBest)
    {
        if (rgba == null || rgba.Length != size * size * 4 || !IsEnabled) return;
        int run = crosswalkRuns++;
        if (!ShouldSave(run, SaveEveryCrosswalkRuns, savedFiles, MaxFiles)) return;

        try
        {
            if (folder == null)
            {
                folder = Path.Combine(Application.persistentDataPath, FolderName, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.CreateDirectory(folder);
            }
            if (texture == null || texture.width != size) texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.LoadRawTextureData(FlipRows(rgba, size));
            texture.Apply(false);
            File.WriteAllBytes(Path.Combine(folder, FileNameFor(DateTime.Now, crosswalkBest)), texture.EncodeToJPG(JpgQuality));
            savedFiles++;
            if (savedFiles == 1) Debug.Log($"[A 화면 저장] 첫 장 저장: {folder}");
            if (savedFiles == MaxFiles) Debug.Log($"[A 화면 저장] {MaxFiles}장을 채워서 더 저장하지 않음");
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[A 화면 저장] 실패해서 끔: {e.Message}");
            enabled = false;
        }
    }

    /// <summary>runIndex번째(0부터) 횡단보도 주기를 저장할지. every 주기마다 한 번, 첫 주기부터, max장까지.</summary>
    public static bool ShouldSave(int runIndex, int every, int savedCount, int max)
    {
        if (savedCount >= max) return false;
        return every <= 1 || runIndex % every == 0;
    }

    /// <summary>폰 시각(시분초_밀리초)과 횡단보도 최고 conf(천분율, 0~999)로 이름을 짓는다. 로그 줄과 시각으로 맞춰 볼 수 있다.</summary>
    public static string FileNameFor(DateTime time, float crosswalkBest)
    {
        int permille = Mathf.Clamp(Mathf.RoundToInt(crosswalkBest * 1000f), 0, 999);
        return $"{time:HHmmss_fff}_cw{permille:000}.jpg";
    }

    /// <summary>
    /// 모델 입력은 첫 줄이 화면 맨 윗줄이고, Texture2D는 첫 줄을 맨 아래로 저장한다. 그대로 넣으면 JPG가 위아래로 뒤집혀서 줄 순서를 바꾼다.
    /// </summary>
    public static byte[] FlipRows(byte[] rgba, int size)
    {
        int stride = size * 4;
        var flipped = new byte[rgba.Length];
        for (int y = 0; y < size; y++)
            Buffer.BlockCopy(rgba, y * stride, flipped, (size - 1 - y) * stride, stride);
        return flipped;
    }

    /// <summary>테스트용: 스위치를 다시 읽고 센 값을 지운다.</summary>
    public static void ResetForTests(bool? forceEnabled = null)
    {
        enabled = forceEnabled;
        folder = null;
        crosswalkRuns = 0;
        savedFiles = 0;
    }
}

# 모델 합치기 0단계: Buddy3에서 APK를 바꿔 깔며 stock 자리 모델 시간을 잰다.
# 두 갈래 APK는 stock 자리에 "stock + 머리 하나 더(C안)" 또는 "stock + 목·머리 하나 더(B안)" ONNX를 넣은 것이다.
# 앱은 첫 출력(stock)만 읽으니 동작은 그대로이고, 시간만 두 갈래 구조만큼 늘어난다.
# 폰은 책상 위, bench_no_anchor. 끝나면 스위치를 지우고 앱을 끄고 화면 켜짐 유지를 되돌린다.
param([int]$Seconds = 100, [string]$OutDir = 'Z:\dev\test-results\merge-bench', [string[]]$Only)
$adb = 'Z:\Unity\Editors\6000.3.20f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe'
$pkg = 'com.apot.simcheong'
$d = "/sdcard/Android/data/$pkg/files"
New-Item -ItemType Directory -Force $OutDir | Out-Null
$configs = @(
    @{ name = 'now';      apk = 'Z:\dev\test-results\apk\SimCheong_228.apk' },
    @{ name = 'neck';     apk = 'Z:\dev\test-results\apk\SimCheong_twohead_neck.apk' },
    @{ name = 'backbone'; apk = 'Z:\dev\test-results\apk\SimCheong_twohead_backbone.apk' },
    @{ name = 'now_again'; apk = 'Z:\dev\test-results\apk\SimCheong_228.apk' }
)
if ($Only) { $configs = foreach ($n in $Only) { $configs | Where-Object { $_.name -eq $n } } }

& $adb shell input keyevent KEYCODE_WAKEUP | Out-Null
& $adb shell wm dismiss-keyguard | Out-Null
& $adb shell svc power stayon true
foreach ($c in $configs) {
    & $adb shell am force-stop $pkg
    $r = & $adb install -r $c.apk 2>&1 | Select-Object -Last 1
    "[$($c.name)] install: $r"
    & $adb shell "rm -f $d/bench_save_frames $d/bench_cam_config $d/bench_litert $d/bench_serial_models $d/bench_infer_interval; touch $d/bench_no_anchor"
    Start-Sleep 20   # 조합 사이에 식힌다
    & $adb logcat -c
    & $adb shell monkey -p $pkg -c android.intent.category.LAUNCHER 1 | Out-Null
    Start-Sleep $Seconds
    & $adb logcat -d -s Unity:V | Out-File -Encoding utf8 "$OutDir\$($c.name)-logcat.txt"
    $m = (& $adb shell ls "$d/metrics" | Select-Object -Last 1).Trim()
    & $adb pull "$d/metrics/$m" "$OutDir\$($c.name)-metrics.csv" | Out-Null
    $temp = ((& $adb shell dumpsys battery | Select-String 'temperature') -replace '\D', '')

    $all = Get-Content "$OutDir\$($c.name)-metrics.csv" | Where-Object { $_ -notmatch '^#' } | ConvertFrom-Csv
    $rows = @($all | Where-Object { $_.kind -eq 'detect' } | Select-Object -Skip 8)
    $fr = @($all | Where-Object { $_.kind -eq 'frame' } | Select-Object -Skip 10)
    $span = [double]$rows[-1].time_s - [double]$rows[0].time_s
    $tot = ($rows.total_ms | ForEach-Object { [double]$_ } | Sort-Object)
    $log = Get-Content "$OutDir\$($c.name)-logcat.txt" -Encoding UTF8
    $ex = ($log | Select-String 'Exception').Count
    "{0}: 주기 {1} | 간격 {2:F0}ms | 한 주기 중앙값 {3:F0}ms | 앱 FPS {4:F1} | 예외 {5} | 배터리 {6}" -f `
        $c.name, $rows.Count, ($span / $rows.Count * 1000), $tot[[int]($tot.Count / 2)], `
        (($fr.fps | ForEach-Object { [double]$_ } | Measure-Object -Average).Average), $ex, $temp
    $cols = @($rows[0].PSObject.Properties.Name | Where-Object { $_ -match '_ms$' -and $_ -ne 'total_ms' })
    $avg = foreach ($col in $cols) {
        $v = @($rows | ForEach-Object { $_.$col } | Where-Object { $_ -and [double]$_ -gt 0 } | ForEach-Object { [double]$_ } | Sort-Object)
        if ($v.Count) { '{0} 평균 {1:F0} 중앙값 {2:F0} ({3}번)' -f $col, ($v | Measure-Object -Average).Average, $v[[int]($v.Count / 2)], $v.Count }
    }
    "   $($avg -join ' | ')"
    $log | Select-String 'SentisDetector\]|모델 입력' | Select-Object -First 4 | ForEach-Object { '   ' + $_.Line.Substring([math]::Min(31, $_.Line.Length)) }
}
& $adb shell am force-stop $pkg
& $adb shell "rm -f $d/bench_no_anchor"
& $adb shell svc power stayon false
'DONE'

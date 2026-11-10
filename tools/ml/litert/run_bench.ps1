# Buddy3에서 tflite 모델을 CPU / GPU / NNAPI 모드로 잰다. 결과는 bench_<모델>_<모드>.txt
param([string[]]$Models)
$adb = "Z:\Unity\Editors\6000.3.20f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe"
$dev = "R5CX51M2X1M"
$out = "Z:\dev\ml-work\bench\results"
New-Item -ItemType Directory -Force $out | Out-Null
& $adb -s $dev shell "svc power stayon usb" | Out-Null
$modes = [ordered]@{
    "cpu4"  = "--num_threads=4"
    "gpu"   = "--use_gpu=true"
    "nnapi" = "--use_nnapi=true"
}
foreach ($m in $Models) {
    $name = [IO.Path]::GetFileNameWithoutExtension($m)
    & $adb -s $dev push $m "/data/local/tmp/$name.tflite" | Out-Null
    foreach ($k in $modes.Keys) {
        $cmd = "/data/local/tmp/benchmark_model --graph=/data/local/tmp/$name.tflite $($modes[$k]) --num_runs=30 --warmup_runs=3 --enable_op_profiling=false 2>&1"
        $res = & $adb -s $dev shell $cmd
        $res | Out-File -Encoding utf8 (Join-Path $out "bench_${name}_$k.txt")
        $t = ($res | Select-String -Pattern "Inference timings in us" | Select-Object -Last 1)
        $d = ($res | Select-String -Pattern "delegate|Replacing|nodes|ERROR|Failed" | Select-Object -First 3 | ForEach-Object { $_.Line.Trim() }) -join ' | '
        "$name / $k : " + $(if ($t) { $t.Line.Trim() } else { "(no timing) " + (($res | Select-Object -Last 3) -join ' ') }) + "  [$d]"
        Start-Sleep 20  # 열 식히기
    }
    & $adb -s $dev shell "rm /data/local/tmp/$name.tflite" | Out-Null
}
& $adb -s $dev shell "svc power stayon false" | Out-Null

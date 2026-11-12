# 벤치마크용 ONNX 두 가지를 만든다 (입력 416).
#  1) e2e  : 앱과 같은 끝단(상자 300개 고르기 포함) — 앱 파일을 그대로 복사해 씀
#  2) raw  : 끝단의 상자 고르기(TopK/Gather)를 뺀 순수 신경망 (출력 1x84x3549)
#            NPU·GPU가 못 하는 계산이 빠져서, 엔진 자체 속도를 보기 좋다
import shutil
from ultralytics import YOLO

shutil.copy(r"Z:\dev\SimCheong\Assets\Resources\Models\yolo26n.onnx", "yolo26n_416_e2e.onnx")

m = YOLO("yolo26n.pt")
# exporter는 nms가 False일 때만 end2end를 켠다 → None으로 주면 끝단 없이 내보냄
out = m.export(format="onnx", imgsz=416, opset=15, simplify=True, dynamic=False, nms=None)
shutil.move(out, "yolo26n_416_raw.onnx")
print("done")

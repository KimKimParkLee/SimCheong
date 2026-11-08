"""A-11: YOLO .pt를 앱에서 쓰는 ONNX 형식으로 변환한다 (opset 15, NMS 없음, 입력 1x3xNxN, 출력 1x300x6).

사용: python export_onnx.py yolo26n_custom.pt [입력 크기, 기본 640]
  예) python export_onnx.py yolo26n.pt 416  ->  yolo26n.onnx (입력 1x3x416x416)
  앱은 모델의 입력 크기를 읽어서 그대로 쓴다(SentisDetector.InputSize). 두 모델은 같은 크기로 내보낸다.
필요: ultralytics==8.4.41 onnx onnxslim (커스텀 모델을 만든 버전과 맞췄다)

.pt는 불러오는 순간 안의 코드가 실행될 수 있으니 받은 곳을 확인한 파일만 쓴다.
"""
import sys

from ultralytics import YOLO

imgsz = int(sys.argv[2]) if len(sys.argv) > 2 else 640
if imgsz % 32 != 0:
    sys.exit(f"입력 크기는 32의 배수여야 해요: {imgsz}")

model = YOLO(sys.argv[1])
print("classes:", model.names)
print("imgsz:", imgsz)
print("saved:", model.export(format="onnx", imgsz=imgsz, opset=15, nms=False, simplify=True, dynamic=False))

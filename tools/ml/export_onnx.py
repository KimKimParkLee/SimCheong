"""A-11: YOLO .pt를 앱에서 쓰는 ONNX 형식으로 변환한다 (opset 15, NMS 없음, 입력 1x3x640x640, 출력 1x300x6).

사용: python export_onnx.py yolo26n_custom.pt
필요: ultralytics==8.4.41 onnx onnxslim (커스텀 모델을 만든 버전과 맞췄다)

.pt는 불러오는 순간 안의 코드가 실행될 수 있으니 받은 곳을 확인한 파일만 쓴다.
"""
import sys

from ultralytics import YOLO

model = YOLO(sys.argv[1])
print("classes:", model.names)
print("saved:", model.export(format="onnx", imgsz=640, opset=15, nms=False, simplify=True, dynamic=False))

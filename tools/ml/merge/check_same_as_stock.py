"""두 갈래 ONNX의 output0이 앱의 stock ONNX와 같은 결과인지 본다.
사용: python -I check_same_as_stock.py <stock.onnx> <twohead.onnx> <사진 폴더> [장수=20]
"""
import sys
from pathlib import Path

import numpy as np
import onnxruntime as ort
from PIL import Image

stock_path, two_path, folder = sys.argv[1:4]
count = int(sys.argv[4]) if len(sys.argv) > 4 else 20
stock = ort.InferenceSession(stock_path, providers=["CPUExecutionProvider"])
two = ort.InferenceSession(two_path, providers=["CPUExecutionProvider"])
size = stock.get_inputs()[0].shape[2]
print("입력", size, "| two 출력:", [(o.name, o.shape) for o in two.get_outputs()])


def letterbox(path):
    im = Image.open(path).convert("RGB")
    s = size / max(im.size)
    im = im.resize((round(im.width * s), round(im.height * s)))
    canvas = Image.new("RGB", (size, size), (114, 114, 114))
    canvas.paste(im, ((size - im.width) // 2, (size - im.height) // 2))
    return (np.asarray(canvas, dtype=np.float32) / 255.0).transpose(2, 0, 1)[None]


files = sorted(p for p in Path(folder).rglob("*") if p.suffix.lower() in {".jpg", ".jpeg", ".png"})[:count]
worst, kept = 0.0, 0
for p in files:
    x = letterbox(p)
    a = stock.run(None, {stock.get_inputs()[0].name: x})[0]
    b = two.run(None, {two.get_inputs()[0].name: x})[0]
    # 점수 0.35 넘는 탐지끼리 비교 (앱 stock 기준)
    ka, kb = a[0][a[0][:, 4] > 0.35], b[0][b[0][:, 4] > 0.35]
    if ka.shape != kb.shape:
        print("탐지 수 다름:", p.name, ka.shape[0], kb.shape[0])
        continue
    worst = max(worst, float(np.abs(ka - kb).max()) if ka.size else 0.0)
    kept += ka.shape[0]
print(f"사진 {len(files)}장, 탐지 {kept}개, 가장 큰 차이 {worst:.6f}")

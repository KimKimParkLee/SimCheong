# 같은 사진을 ONNX(지금 앱 모델)와 TFLite(변환본)에 넣어 결과가 같은지 본다.
import sys, numpy as np, onnxruntime as ort
from PIL import Image
from ai_edge_litert.interpreter import Interpreter

img_path = sys.argv[1]
S = 416
im = Image.open(img_path).convert("RGB")
w, h = im.size
r = min(S / w, S / h)
nw, nh = int(round(w * r)), int(round(h * r))
canvas = Image.new("RGB", (S, S), (114, 114, 114))
canvas.paste(im.resize((nw, nh), Image.BILINEAR), ((S - nw) // 2, (S - nh) // 2))
x = np.asarray(canvas, dtype=np.float32) / 255.0  # HWC

onnx_out = ort.InferenceSession("yolo26n_416_e2e.onnx").run(None, {"images": x.transpose(2, 0, 1)[None]})[0][0]
it = Interpreter(model_path=r"out_yolo26n_416_e2e\yolo26n_416_e2e_float32.tflite")
it.allocate_tensors()
it.set_tensor(it.get_input_details()[0]["index"], x[None])
it.invoke()
tfl_out = it.get_tensor(it.get_output_details()[0]["index"])[0]

def top(o, n=6):
    o = o[o[:, 4] > 0.25]
    return o[np.argsort(-o[:, 4])][:n]
a, b = top(onnx_out), top(tfl_out)
print("ONNX  :", [(int(c), round(float(s), 3), [round(float(v), 1) for v in box]) for *box, s, c in a])
print("TFLite:", [(int(c), round(float(s), 3), [round(float(v), 1) for v in box]) for *box, s, c in b])
n = min(len(a), len(b))
if n:
    print("max diff (box px, score):", float(np.abs(a[:n, :4] - b[:n, :4]).max()), float(np.abs(a[:n, 4] - b[:n, 4]).max()))

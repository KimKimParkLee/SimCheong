"""모델 합치기 0단계: stock 모델 하나에 머리를 하나 더 붙인 ONNX를 만든다.

한 번 돌리면 출력이 두 개다.
  output0 = stock 그대로 (1x300x6, 80종). 앱(SentisDetector)은 PeekOutput()으로 첫 출력만 읽으므로
            stock 자리에 이 파일을 넣으면 앱 코드를 안 바꾸고 "두 갈래 구조"의 시간을 잴 수 있다.
  output1 = 새 머리 (1x300x6, --nc종. 볼라드·계단·횡단보도면 3)

공유 범위
  neck     : stock 0~22층(뼈대+목)을 같이 쓰고 머리(23층)만 하나 더. 계산량 약 3.0 GFLOPs (C안)
  backbone : stock 0~10층(뼈대)만 같이 쓰고 목+머리(11~23층)를 하나 더. 약 3.8 GFLOPs (B안)

두 번째 갈래 가중치
  --second 를 주면 그 .pt의 해당 층을 쓴다(학습한 머리). 안 주면 새로 만든 빈 머리(시간 재기용).

사용:
  python -I build_two_head.py <stock.pt> <out.onnx> [--share neck|backbone] [--nc 3] [--second head.pt] [--imgsz 416]
앱 형식은 tools/ml/export_onnx.py와 같다(opset 15, NMS 없음, 입력 1x3xNxN, 출력 1x300x6).
"""
import argparse
import copy

import torch
from torch import nn
from ultralytics import YOLO
from ultralytics.nn.modules.block import C2f
from ultralytics.nn.modules.head import Detect
from ultralytics.nn.tasks import DetectionModel

BACKBONE_END = 10  # 0~10층이 뼈대
HEAD_INDEX = 23  # yolo26n의 Detect


def run_layers(layers, x, outputs, start, end):
    """DetectionModel._predict_once처럼 start~end층을 차례로 돌린다. outputs[i]에 i층 출력을 남긴다."""
    for m in layers[start:end + 1]:
        if m.f != -1:
            x = outputs[m.f] if isinstance(m.f, int) else [x if j == -1 else outputs[j] for j in m.f]
        x = m(x)
        outputs[m.i] = x
    return x


class TwoHead(nn.Module):
    def __init__(self, stock: DetectionModel, second: DetectionModel, share: str):
        super().__init__()
        self.stock = stock.model
        self.second = second.model
        self.branch_start = HEAD_INDEX if share == "neck" else BACKBONE_END + 1

    def forward(self, x):
        n = len(self.stock)
        outputs = [None] * n
        out0 = run_layers(self.stock, x, outputs, 0, n - 1)
        branch = list(outputs)  # 공유한 층 출력은 그대로 쓴다
        out1 = run_layers(self.second, branch[self.branch_start - 1], branch, self.branch_start, n - 1)
        return out0, out1


def prepare_for_export(model: DetectionModel, imgsz: int):
    """ultralytics Exporter(engine/exporter.py)가 onnx·nms=False일 때 하는 것과 같게 맞춘다.
    end2end를 fuse 전에 켜야 1x300x6(NMS 없는 끝단)으로 나온다. 안 켜면 1x(4+nc)x3549 원시 출력이다."""
    if hasattr(model, "end2end"):
        model.end2end = True
    for p in model.parameters():
        p.requires_grad = False
    model.eval()
    model.float()
    model = model.fuse()
    for m in model.modules():
        if isinstance(m, Detect):
            m.dynamic = False
            m.export = True
            m.format = "onnx"
            m.max_det = 300
            m.agnostic_nms = False
            m.xyxy = False
            m.shape = None
        elif isinstance(m, C2f):
            m.forward = m.forward_split
    return model


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("stock")
    ap.add_argument("out")
    ap.add_argument("--share", choices=["neck", "backbone"], default="neck")
    ap.add_argument("--nc", type=int, default=3)
    ap.add_argument("--second", default=None)
    ap.add_argument("--imgsz", type=int, default=416)
    args = ap.parse_args()

    stock = YOLO(args.stock).model
    if args.second:
        second = YOLO(args.second).model
    else:
        # stock과 같은 구조에 nc만 다른 빈 모델. 시간만 잴 때 쓴다.
        second = DetectionModel(copy.deepcopy(stock.yaml), nc=args.nc, verbose=False)
        second.model[HEAD_INDEX].stride = stock.model[HEAD_INDEX].stride
        second.stride = stock.stride
    stock_head, second_head = stock.model[HEAD_INDEX], second.model[HEAD_INDEX]
    assert isinstance(stock_head, Detect) and isinstance(second_head, Detect)
    assert stock_head.end2end == second_head.end2end, "두 머리의 end2end 설정이 다르다"

    stock = prepare_for_export(stock.float(), args.imgsz)
    second = prepare_for_export(second.float(), args.imgsz)
    model = TwoHead(stock, second, args.share).eval()

    im = torch.zeros(1, 3, args.imgsz, args.imgsz)
    with torch.no_grad():
        o0, o1 = model(im)
    print("출력 모양:", tuple(o0.shape), tuple(o1.shape))

    torch.onnx.export(model, im, args.out, opset_version=15, input_names=["images"],
                      output_names=["output0", "output1"], do_constant_folding=True, dynamo=False)
    try:
        import onnx
        import onnxslim
        slim = onnxslim.slim(onnx.load(args.out))
        onnx.save(slim, args.out)
    except ImportError as e:
        print("onnxslim 없음, 그대로 저장:", e)
    print("saved:", args.out, f"(share={args.share}, nc={second_head.nc})")


if __name__ == "__main__":
    main()

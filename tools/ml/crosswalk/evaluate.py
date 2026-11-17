"""A-20: 횡단보도 모델을 "우리 상황"으로 평가해서 앱에서 쓸 conf를 정한다.

사용:
  python -I evaluate.py <모델 .pt 또는 .onnx> <merged 폴더> [imgsz=416] [--save 출력폴더]
  예) python -I evaluate.py Z:\\dev\\ml-work\\crosswalk\\run1\\weights\\best.pt Z:\\datasets\\crosswalk\\merged

보는 것:
  - eval_korea (한국 거리, 사람 눈높이, 학습에 안 씀): conf별 상자 맞힘(TP)·잘못 잡음(FP)·놓침(FN),
    사진 기준 "횡단보도를 하나라도 잡았나"(앱은 횡단보도가 있다는 것만 알리면 된다)
  - fp_test (계단·점자블록, 횡단보도 없음, 학습에 안 씀): conf 이상 상자가 하나라도 나온 사진 비율
  - test (데이터셋 원래 test): 참고용 같은 표
맞힘 기준은 IoU 0.3이다. 횡단보도는 경계가 애매하고 앱은 상자 아래 끝(거리)만 쓰기 때문이다.
--save를 주면 eval_korea·fp_test에 conf 0.25 이상 상자를 그린 사진을 저장한다(눈으로 확인용).
conf는 .onnx로 정한다. .pt는 사진 비율대로 여백을 최소로 넣고(rect), .onnx와 앱은 416 정사각형으로 맞춰서
같은 사진이라도 점수가 다르다(11/17: .pt 97% / .onnx 87%).
"""
import os
import sys

import cv2
from ultralytics import YOLO

CONFS = [0.25, 0.3, 0.4, 0.5, 0.6, 0.7]
IOU_MATCH = 0.3
IMG_EXT = (".jpg", ".jpeg", ".png")


def iou(a, b):
    x1, y1 = max(a[0], b[0]), max(a[1], b[1])
    x2, y2 = min(a[2], b[2]), min(a[3], b[3])
    inter = max(0.0, x2 - x1) * max(0.0, y2 - y1)
    union = (a[2] - a[0]) * (a[3] - a[1]) + (b[2] - b[0]) * (b[3] - b[1]) - inter
    return inter / union if union > 0 else 0.0


def read_gt(label_path):
    boxes = []
    if os.path.exists(label_path):
        with open(label_path, encoding="utf-8") as f:
            for line in f:
                p = line.split()
                if len(p) == 5:
                    cx, cy, w, h = map(float, p[1:])
                    boxes.append((cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2))
    return boxes


def predict(model, img_path, imgsz):
    r = model.predict(img_path, imgsz=imgsz, conf=min(CONFS), verbose=False)[0]
    out = []
    if r.boxes is not None and len(r.boxes):
        for xyxyn, conf in zip(r.boxes.xyxyn.tolist(), r.boxes.conf.tolist()):
            out.append((tuple(xyxyn), conf))
    return out


def score_split(model, folder, imgsz, has_labels, save_dir=None):
    idir = os.path.join(folder, "images")
    ldir = os.path.join(folder, "labels")
    names = sorted(n for n in os.listdir(idir) if n.lower().endswith(IMG_EXT))
    rows = {c: {"tp": 0, "fp": 0, "fn": 0, "img_hit": 0, "img_any": 0} for c in CONFS}
    n_pos = 0
    for name in names:
        path = os.path.join(idir, name)
        preds = predict(model, path, imgsz)
        gts = read_gt(os.path.join(ldir, os.path.splitext(name)[0] + ".txt")) if has_labels else []
        if gts:
            n_pos += 1
        for c in CONFS:
            ps = [b for b, s in preds if s >= c]
            used = set()
            tp = 0
            for g in gts:
                best, best_i = 0.0, -1
                for i, p in enumerate(ps):
                    if i in used:
                        continue
                    v = iou(g, p)
                    if v > best:
                        best, best_i = v, i
                if best >= IOU_MATCH:
                    used.add(best_i)
                    tp += 1
            rows[c]["tp"] += tp
            rows[c]["fn"] += len(gts) - tp
            rows[c]["fp"] += len(ps) - len(used)
            if gts and tp > 0:
                rows[c]["img_hit"] += 1
            if ps:
                rows[c]["img_any"] += 1
        if save_dir:
            img = cv2.imread(path)
            if img is not None:
                h, w = img.shape[:2]
                for g in gts:
                    cv2.rectangle(img, (int(g[0] * w), int(g[1] * h)), (int(g[2] * w), int(g[3] * h)), (0, 255, 0), 2)
                for b, s in preds:
                    cv2.rectangle(img, (int(b[0] * w), int(b[1] * h)), (int(b[2] * w), int(b[3] * h)), (0, 0, 255), 2)
                    cv2.putText(img, f"{s:.2f}", (int(b[0] * w) + 3, int(b[1] * h) + 20), cv2.FONT_HERSHEY_SIMPLEX, 0.7, (0, 0, 255), 2)
                os.makedirs(save_dir, exist_ok=True)
                cv2.imwrite(os.path.join(save_dir, name), img)
    return names, n_pos, rows


def print_table(title, names, n_pos, rows, has_labels):
    print(f"\n== {title}: 사진 {len(names)}장 (횡단보도 있는 사진 {n_pos}장)")
    if has_labels:
        print("conf | 상자 맞힘 TP | 잘못 잡음 FP | 놓침 FN | 정밀도 | 재현율 | 사진 기준 잡음")
        for c, r in rows.items():
            p = r["tp"] / (r["tp"] + r["fp"]) if r["tp"] + r["fp"] else 0.0
            rc = r["tp"] / (r["tp"] + r["fn"]) if r["tp"] + r["fn"] else 0.0
            hit = r["img_hit"] / n_pos if n_pos else 0.0
            print(f"{c:.2f} | {r['tp']} | {r['fp']} | {r['fn']} | {p:.2f} | {rc:.2f} | {r['img_hit']}/{n_pos} ({hit:.0%})")
    else:
        print("conf | 상자가 하나라도 나온 사진(오탐) | 상자 수")
        for c, r in rows.items():
            print(f"{c:.2f} | {r['img_any']}/{len(names)} ({r['img_any'] / len(names):.0%}) | {r['fp']}")


def main():
    args = sys.argv[1:]
    save = None
    if "--save" in args:
        i = args.index("--save")
        save = args[i + 1]
        del args[i:i + 2]
    weights, merged = args[0], args[1]
    imgsz = int(args[2]) if len(args) > 2 else 416
    model = YOLO(weights, task="detect")
    for split, has_labels in (("eval_korea", True), ("fp_test", False), ("test", True)):
        folder = os.path.join(merged, split)
        if not os.path.isdir(os.path.join(folder, "images")):
            continue
        save_dir = os.path.join(save, split) if save and split != "test" else None
        names, n_pos, rows = score_split(model, folder, imgsz, has_labels, save_dir)
        print_table(split, names, n_pos, rows, has_labels)


if __name__ == "__main__":
    main()

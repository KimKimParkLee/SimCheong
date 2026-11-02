# A-9: 필터에 넣을지 판단하려고, 보행 관련 COCO 클래스별로 conf 0.5 / 0.7 에서의 정탐·오탐·미탐을 센다.
# 데이터: Ultralytics coco128 (COCO train2017 앞 128장, 정답 라벨 포함)
import sys
from pathlib import Path
import numpy as np
from ultralytics import YOLO
from ultralytics.data.utils import check_det_dataset

CLASSES = {0: "person", 1: "bicycle", 2: "car", 3: "motorcycle", 5: "bus", 7: "truck"}
VEHICLES = {2, 5, 7}

def iou(a, b):
    x1, y1 = max(a[0], b[0]), max(a[1], b[1])
    x2, y2 = min(a[2], b[2]), min(a[3], b[3])
    inter = max(0, x2 - x1) * max(0, y2 - y1)
    union = (a[2] - a[0]) * (a[3] - a[1]) + (b[2] - b[0]) * (b[3] - b[1]) - inter
    return inter / union if union > 0 else 0

data = check_det_dataset("coco128.yaml")
img_dir = Path(data["train"])
images = sorted(img_dir.glob("*.jpg"))
model = YOLO(sys.argv[1] if len(sys.argv) > 1 else "yolo26n.pt")

results = {}
for thr in (0.5, 0.7):
    stats = {c: {"tp": 0, "fp": 0, "fn": 0} for c in CLASSES}
    confusion = {}  # (예측, 정답) 다른 차량끼리 헷갈린 횟수
    for img in images:
        lbl = img_dir.parent.parent / "labels" / img_dir.name / (img.stem + ".txt")
        r = model.predict(str(img), imgsz=640, conf=thr, verbose=False)[0]
        h, w = r.orig_shape
        gts = []
        if lbl.exists():
            for line in lbl.read_text().split("\n"):
                if not line.strip():
                    continue
                c, cx, cy, bw, bh = map(float, line.split())
                gts.append((int(c), [(cx - bw / 2) * w, (cy - bh / 2) * h, (cx + bw / 2) * w, (cy + bh / 2) * h]))
        preds = [(int(c), b.tolist()) for c, b in zip(r.boxes.cls.tolist(), r.boxes.xyxy)]
        used = set()
        for pc, pb in preds:
            if pc not in CLASSES:
                continue
            best, bi = 0, -1
            for i, (gc, gb) in enumerate(gts):
                if i in used or gc != pc:
                    continue
                v = iou(pb, gb)
                if v > best:
                    best, bi = v, i
            if best >= 0.5:
                stats[pc]["tp"] += 1
                used.add(bi)
            else:
                stats[pc]["fp"] += 1
                if pc in VEHICLES:
                    for gc, gb in gts:
                        if gc in VEHICLES and gc != pc and iou(pb, gb) >= 0.5:
                            confusion[(CLASSES[pc], CLASSES[gc])] = confusion.get((CLASSES[pc], CLASSES[gc]), 0) + 1
        for i, (gc, _) in enumerate(gts):
            if gc in CLASSES and i not in used:
                stats[gc]["fn"] += 1
    print(f"\n== conf >= {thr} ==")
    print(f"{'class':<11}{'GT':>4}{'TP':>5}{'FP':>5}{'FN':>5}{'precision':>11}{'recall':>8}")
    for c, name in CLASSES.items():
        s = stats[c]
        gt = s["tp"] + s["fn"]
        p = s["tp"] / (s["tp"] + s["fp"]) if s["tp"] + s["fp"] else float("nan")
        rc = s["tp"] / gt if gt else float("nan")
        print(f"{name:<11}{gt:>4}{s['tp']:>5}{s['fp']:>5}{s['fn']:>5}{p:>11.2f}{rc:>8.2f}")
    print("차량끼리 헷갈림 (예측 -> 실제):", confusion or "없음")

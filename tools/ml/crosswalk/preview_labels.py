"""A-20: 라벨을 눈으로 확인하려고 상자를 그린 사진을 한 장(격자)으로 모은다.

사용:
  python -I preview_labels.py <데이터셋 폴더> <출력 폴더> [클래스 번호...] [--per N]
  예) python -I preview_labels.py Z:\\datasets\\crosswalk\\crosswalk_3 Z:\\datasets\\crosswalk\\preview 0 1 2 3
  - 클래스 번호마다 그 클래스 상자가 있는 사진 N장(기본 12)을 골라 preview_c<번호>.jpg로 저장한다.
  - 클래스 번호를 안 주면 무작위 N장을 모든 상자와 함께 preview_all.jpg로 저장한다.
  - --images <폴더>를 주면 라벨 없이 사진만 모은다(배경 사진 확인용, preview_images.jpg).
라벨은 YOLO 형식(cx cy w h, 0~1)이다. 꼭짓점이 더 있는 줄(폴리곤)은 외곽 상자로 그린다.
"""
import os
import random
import sys

import cv2
import numpy as np

TILE = 256
COLS = 6


def parse_line(parts):
    """YOLO 한 줄을 (클래스, x1, y1, x2, y2) 0~1로. 폴리곤이면 외곽 상자."""
    c = int(parts[0])
    v = [float(x) for x in parts[1:]]
    if len(v) == 4:
        cx, cy, w, h = v
        return c, cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2
    xs, ys = v[0::2], v[1::2]
    return c, min(xs), min(ys), max(xs), max(ys)


def read_labels(path):
    if not os.path.exists(path):
        return []
    out = []
    with open(path, encoding="utf-8") as f:
        for line in f:
            parts = line.split()
            if len(parts) >= 5:
                out.append(parse_line(parts))
    return out


def list_pairs(root):
    pairs = []
    for split in ("train", "valid", "test"):
        idir = os.path.join(root, split, "images")
        ldir = os.path.join(root, split, "labels")
        if not os.path.isdir(idir):
            continue
        for name in os.listdir(idir):
            stem = os.path.splitext(name)[0]
            pairs.append((os.path.join(idir, name), os.path.join(ldir, stem + ".txt")))
    return pairs


def tile(img_path, boxes, only_class=None):
    img = cv2.imread(img_path)
    if img is None:
        return np.zeros((TILE, TILE, 3), np.uint8)
    h, w = img.shape[:2]
    for c, x1, y1, x2, y2 in boxes:
        color = (0, 255, 0) if only_class is None or c == only_class else (0, 0, 255)
        cv2.rectangle(img, (int(x1 * w), int(y1 * h)), (int(x2 * w), int(y2 * h)), color, max(2, w // 200))
        cv2.putText(img, str(c), (int(x1 * w) + 4, int(y1 * h) + 24), cv2.FONT_HERSHEY_SIMPLEX, max(0.8, w / 640), color, 2)
    return cv2.resize(img, (TILE, TILE))


def montage(tiles):
    rows = (len(tiles) + COLS - 1) // COLS
    canvas = np.zeros((rows * TILE, COLS * TILE, 3), np.uint8)
    for i, t in enumerate(tiles):
        r, c = divmod(i, COLS)
        canvas[r * TILE:(r + 1) * TILE, c * TILE:(c + 1) * TILE] = t
    return canvas


def main():
    args = sys.argv[1:]
    per = 12
    if "--per" in args:
        i = args.index("--per")
        per = int(args[i + 1])
        del args[i:i + 2]
    random.seed(0)
    if args and args[0] == "--images":
        folder, out = args[1], args[2]
        os.makedirs(out, exist_ok=True)
        names = [n for n in os.listdir(folder) if n.lower().endswith((".jpg", ".jpeg", ".png"))]
        pick = random.sample(names, min(per, len(names)))
        cv2.imwrite(os.path.join(out, "preview_images.jpg"), montage([tile(os.path.join(folder, n), []) for n in pick]))
        print("saved", len(pick))
        return
    root, out = args[0], args[1]
    classes = [int(c) for c in args[2:]]
    os.makedirs(out, exist_ok=True)
    pairs = list_pairs(root)
    if not classes:
        pick = random.sample(pairs, min(per, len(pairs)))
        cv2.imwrite(os.path.join(out, "preview_all.jpg"), montage([tile(i, read_labels(l)) for i, l in pick]))
        print("saved all", len(pick))
        return
    for c in classes:
        having = [(i, l) for i, l in pairs if any(b[0] == c for b in read_labels(l))]
        pick = random.sample(having, min(per, len(having)))
        cv2.imwrite(os.path.join(out, f"preview_c{c}.jpg"), montage([tile(i, read_labels(l), c) for i, l in pick]))
        print(f"class {c}: {len(having)} images, saved {len(pick)}")


if __name__ == "__main__":
    main()

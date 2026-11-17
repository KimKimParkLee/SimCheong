"""A-20: 횡단보도 학습 데이터를 합친다 (crosswalk_3 + Blind Mix + 배경 사진).

사용:
  python -I prepare_dataset.py <데이터 루트> <출력 폴더>
  예) python -I prepare_dataset.py Z:\\datasets Z:\\datasets\\crosswalk\\merged

<데이터 루트> 아래에 다음이 있어야 한다.
  crosswalk/crosswalk_3   Roboflow crosswalk_3 v1 (YOLOv8, CC BY 4.0) - 클래스 4개가 모두 횡단보도
  crosswalk/blind_mix     Roboflow Blind Mix v3 (YOLOv8, CC BY 4.0) - 0번(Crosswalk)만 쓴다
  coco128/images/train2017                배경(횡단보도 없음) - 학습용
  stairs, tactile-paving                  배경 - 반은 학습, 반은 오탐 측정용

출력:
  <출력>/train|valid|test/images|labels   학습 데이터 (클래스 0 = crosswalk)
  <출력>/eval_korea/images|labels         한국 거리 사진(KakaoTalk_*) - 학습에서 빼고 우리 상황 평가에 쓴다
  <출력>/fp_test/images                   횡단보도 없는 사진 - 오탐 측정용(학습에 안 씀)
  <출력>/data.yaml

받은 사진은 믿지 않는 데이터로 다룬다. 이 스크립트는 파일을 읽고 복사만 한다.
"""
import hashlib
import os
import shutil
import sys

IMG_EXT = (".jpg", ".jpeg", ".png")
# 점자블록 사진 중 횡단보도 줄무늬가 같이 찍힌 것 같아 배경으로 쓰지 않는다(눈으로 확인).
EXCLUDED_BACKGROUND = {"tp10.jpg", "tp18.jpg"}


def to_box(parts):
    """YOLO 한 줄(클래스 뒤 숫자들)을 cx cy w h로. 꼭짓점이 더 있으면(폴리곤) 외곽 상자."""
    v = [float(x) for x in parts[1:]]
    if len(v) == 4:
        cx, cy, w, h = v
    else:
        xs, ys = v[0::2], v[1::2]
        x1, x2, y1, y2 = min(xs), max(xs), min(ys), max(ys)
        cx, cy, w, h = (x1 + x2) / 2, (y1 + y2) / 2, x2 - x1, y2 - y1
    clamp = lambda a: min(max(a, 0.0), 1.0)
    return clamp(cx), clamp(cy), clamp(w), clamp(h)


def read_boxes(label_path, keep_classes):
    """keep_classes에 드는 줄만 0번 상자로. 너무 작은(가로·세로 0.5% 미만) 상자는 버린다."""
    boxes, polys = [], 0
    if not os.path.exists(label_path):
        return boxes, polys
    with open(label_path, encoding="utf-8") as f:
        for line in f:
            parts = line.split()
            if len(parts) < 5 or int(parts[0]) not in keep_classes:
                continue
            if len(parts) > 5:
                polys += 1
            cx, cy, w, h = to_box(parts)
            if w >= 0.005 and h >= 0.005:
                boxes.append((cx, cy, w, h))
    return boxes, polys


def original_stem(name):
    """Roboflow 파일 이름 '72_jpg.rf.abc123.jpg'에서 원래 이름 '72_jpg'."""
    stem = os.path.splitext(name)[0]
    return stem.split(".rf.")[0]


def file_hash(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def write_item(out, split, src_img, boxes, prefix):
    name = prefix + "_" + os.path.basename(src_img)
    idir = os.path.join(out, split, "images")
    os.makedirs(idir, exist_ok=True)
    shutil.copyfile(src_img, os.path.join(idir, name))
    if boxes is None:
        return
    ldir = os.path.join(out, split, "labels")
    os.makedirs(ldir, exist_ok=True)
    with open(os.path.join(ldir, os.path.splitext(name)[0] + ".txt"), "w", encoding="utf-8") as f:
        for cx, cy, w, h in boxes:
            f.write(f"0 {cx:.6f} {cy:.6f} {w:.6f} {h:.6f}\n")


def main():
    root, out = sys.argv[1], sys.argv[2]
    if os.path.exists(out):
        sys.exit(f"출력 폴더가 이미 있어요. 지우고 다시 돌려 주세요: {out}")
    stats = {}
    seen_hash, seen_stem = set(), {}

    def count(key, n=1):
        stats[key] = stats.get(key, 0) + n

    sources = [
        ("cw3", os.path.join(root, "crosswalk", "crosswalk_3"), {0, 1, 2, 3}),
        ("bm", os.path.join(root, "crosswalk", "blind_mix"), {0}),
    ]
    for prefix, ds, keep in sources:
        for split in ("train", "valid", "test"):
            idir = os.path.join(ds, split, "images")
            for name in sorted(os.listdir(idir)):
                if not name.lower().endswith(IMG_EXT):
                    continue
                img = os.path.join(idir, name)
                boxes, polys = read_boxes(os.path.join(ds, split, "labels", os.path.splitext(name)[0] + ".txt"), keep)
                count("폴리곤→상자", polys)
                if not boxes:
                    count(f"{prefix} 횡단보도 없음(뺌)")
                    continue
                digest = file_hash(img)
                stem = original_stem(name)
                # 같은 파일, 또는 다른 데이터셋에서 이미 본 같은 원본 사진이면 뺀다.
                if digest in seen_hash or (stem in seen_stem and seen_stem[stem] != prefix):
                    count("중복(뺌)")
                    continue
                seen_hash.add(digest)
                seen_stem.setdefault(stem, prefix)
                target = "eval_korea" if name.startswith("KakaoTalk") else split
                write_item(out, target, img, boxes, prefix)
                count(f"{target} 사진")
                count(f"{target} 상자", len(boxes))

    # 배경: coco128은 학습, 계단·점자블록은 이름 순서로 번갈아 학습/오탐 측정에 나눈다.
    coco = os.path.join(root, "coco128", "images", "train2017")
    for name in sorted(os.listdir(coco)):
        if name.lower().endswith(IMG_EXT):
            write_item(out, "train", os.path.join(coco, name), [], "bg")
            count("train 배경")
    for folder in ("stairs", "tactile-paving"):
        d = os.path.join(root, folder)
        names = [n for n in sorted(os.listdir(d)) if n.lower().endswith(IMG_EXT) and n not in EXCLUDED_BACKGROUND]
        for i, name in enumerate(names):
            if i % 2 == 0:
                write_item(out, "train", os.path.join(d, name), [], "bg")
                count("train 배경")
            else:
                write_item(out, "fp_test", os.path.join(d, name), None, "bg")
                count("fp_test 사진")

    with open(os.path.join(out, "data.yaml"), "w", encoding="utf-8") as f:
        f.write(f"path: {out}\ntrain: train/images\nval: valid/images\ntest: test/images\nnc: 1\nnames: ['crosswalk']\n")
    for k in sorted(stats):
        print(f"{k}: {stats[k]}")


if __name__ == "__main__":
    main()

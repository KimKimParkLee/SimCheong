"""진짜 계단 사진과 점자블록·보도블록 사진에서 custom 모델의 Stairs 탐지를 모으고, 거르는 규칙 후보를 비교한다.

사용: python -I compare_rules.py <model.pt> <stairs_dir> <paving_dir>
- 사진마다 폰 입력처럼 12가지로 자르고(세로 3:4, 아래쪽, 크기 1.0/0.7/0.5/0.35 x 위치 3곳) 480x640 최근접으로 넣는다.
- 규칙마다 "한 번이라도 경고가 나는 사진 수"를 센다. 계단은 많을수록, 보도블록은 적을수록 좋다.
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image
from ultralytics import YOLO

model_path, stairs_dir, paving_dir = map(Path, sys.argv[1:4])
model = YOLO(str(model_path))
stairs_id = [k for k, v in model.names.items() if v == "Stairs"][0]


def variants(img):
    w, h = img.size
    for scale in (1.0, 0.7, 0.5, 0.35):
        ch = int(min(h, w * 4 / 3) * scale)
        cw = int(ch * 3 / 4)
        for fx in (0.5, 0.25, 0.75):
            x0 = int((w - cw) * fx)
            crop = img.crop((x0, h - ch, x0 + cw, h))
            yield f"s{scale}_x{fx}", crop.resize((480, 640), Image.BILINEAR).resize((480, 640), Image.NEAREST)


def collect(folder):
    out = {}
    for p in sorted(folder.glob("*.jpg")):
        dets = []
        for tag, v in variants(Image.open(p).convert("RGB")):
            r = model.predict(np.array(v)[:, :, ::-1], imgsz=640, conf=0.3, verbose=False)[0]
            H, W = r.orig_shape
            for c, s, (x1, y1, x2, y2) in zip(r.boxes.cls.tolist(), r.boxes.conf.tolist(), r.boxes.xyxy.tolist()):
                if int(c) == stairs_id:
                    dets.append(dict(tag=tag, s=s, bw=(x2 - x1) / W, bh=(y2 - y1) / H, top=y1 / H, bottom=y2 / H))
        out[p.name] = dets
    return out


RULES = {
    "지금(0.7)": lambda d: d["s"] >= 0.7,
    "0.8": lambda d: d["s"] >= 0.8,
    "0.85": lambda d: d["s"] >= 0.85,
    "0.7 + 화면 꽉 찬 상자 제외(폭·높이 0.9↑)": lambda d: d["s"] >= 0.7 and not (d["bw"] >= 0.9 and d["bh"] >= 0.9),
    "0.7 + 꽉 찬 상자는 0.9 필요": lambda d: d["s"] >= (0.9 if (d["bw"] >= 0.9 and d["bh"] >= 0.9) else 0.7),
    "0.7 + 상자 위끝이 화면 위 5% 안이면 제외": lambda d: d["s"] >= 0.7 and d["top"] > 0.05,
}

stairs = collect(stairs_dir)
paving = collect(paving_dir)


def fired(data, rule):
    imgs = sum(1 for dets in data.values() if any(rule(d) for d in dets))
    views = sum(1 for dets in data.values() for d in dets if rule(d))
    return imgs, views


print(f"계단 {len(stairs)}장, 보도블록 {len(paving)}장, 사진마다 12가지 자르기")
print("규칙 | 계단 사진 중 경고 (상자 수) | 보도블록 사진 중 경고 (상자 수)")
for name, rule in RULES.items():
    si, sv = fired(stairs, rule)
    pi, pv = fired(paving, rule)
    print(f"{name} | {si}/{len(stairs)} ({sv}) | {pi}/{len(paving)} ({pv})")

print("\n0.7 이상 상자 (계단)")
for n, dets in stairs.items():
    for d in dets:
        if d["s"] >= 0.7:
            print(f"  {n} {d['tag']} s={d['s']:.2f} 폭 {d['bw']:.2f} 높이 {d['bh']:.2f} 위끝 {d['top']:.2f}")
print("0.7 이상 상자 (보도블록)")
for n, dets in paving.items():
    for d in dets:
        if d["s"] >= 0.7:
            print(f"  {n} {d['tag']} s={d['s']:.2f} 폭 {d['bw']:.2f} 높이 {d['bh']:.2f} 위끝 {d['top']:.2f}")

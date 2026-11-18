"""A-20: 횡단보도 모델 학습 (CPU).

사용:
  python -I train.py <data.yaml> <시작 모델 .pt> <출력 폴더> <이름> [epochs] [imgsz] [fraction] [freeze]
  예) python -I train.py Z:\\datasets\\crosswalk\\merged\\data.yaml Z:\\dev\\ml-work\\yolo26n.pt Z:\\dev\\ml-work\\crosswalk run1 30 416
GPU가 없어서 device=cpu로 돈다. 먼저 epochs 1로 시간을 재고 전체 epoch 수를 정한다.
"""
import sys
import time

from ultralytics import YOLO

data, weights, project, name = sys.argv[1:5]
epochs = int(sys.argv[5]) if len(sys.argv) > 5 else 1
imgsz = int(sys.argv[6]) if len(sys.argv) > 6 else 416
fraction = float(sys.argv[7]) if len(sys.argv) > 7 else 1.0
# A-22: 앞에서부터 이 개수만큼 레이어를 얼린다(0이면 안 얼림). yolo26n은 0~10이 백본, 11~22가 목, 23이 Detect다.
# stock(yolo26n.pt)에서 시작해 11을 주면 백본이 stock과 같게 남아서, 두 모델을 백본 공유로 합칠 수 있다(share_backbone.py).
freeze = int(sys.argv[8]) if len(sys.argv) > 8 else 0

start = time.time()
model = YOLO(weights)
model.train(
    data=data,
    epochs=epochs,
    imgsz=imgsz,
    batch=16,
    device="cpu",
    workers=4,
    patience=8,
    fraction=fraction,
    freeze=freeze if freeze > 0 else None,
    project=project,
    name=name,
    exist_ok=True,
    plots=True,
    # 폰을 세로로 들고 걷는 상황이라 위아래 뒤집기는 안 쓴다(기본 0). 좌우 뒤집기만 쓴다.
    fliplr=0.5,
)
print(f"TRAIN DONE epochs={epochs} imgsz={imgsz} fraction={fraction} seconds={time.time() - start:.0f}")

"""A-22: 백본을 얼려 학습한 횡단보도 모델의 앞부분을 stock과 똑같이 맞춘다.

사용:
  python -I share_backbone.py <stock .pt> <얼려 학습한 .pt> <저장할 .pt> [얼린 레이어 수=11]
  예) python -I share_backbone.py Z:\\dev\\ml-work\\yolo26n.pt run\\weights\\best.pt yolo26n_crosswalk_shared.pt 11

왜:
  freeze로 얼리면 가중치는 안 바뀌지만, BatchNorm의 평균·분산(running_mean/var)은 학습 중에 바뀔 수 있다.
  그러면 백본 출력이 stock과 달라서 두 모델을 백본 공유로 합칠 수 없다.
  앞 N개 레이어의 값을 전부 stock에서 다시 복사하고, 얼마나 달랐는지 찍는다.
  복사한 모델로 다시 평가해야(evaluate.py) "백본을 공유했을 때"의 진짜 정확도다.

.pt는 불러오는 순간 안의 코드가 실행될 수 있으니 받은 곳을 확인한 파일만 쓴다.
"""
import sys

import torch
from ultralytics import YOLO

stock_path, trained_path, out_path = sys.argv[1:4]
frozen = int(sys.argv[4]) if len(sys.argv) > 4 else 11

stock = YOLO(stock_path)
trained = YOLO(trained_path)
stock_state = stock.model.state_dict()
trained_state = trained.model.state_dict()

worst_weight, worst_stat, copied = 0.0, 0.0, 0
for key, value in trained_state.items():
    # 키는 "model.<레이어 번호>.…" 꼴이다.
    parts = key.split(".")
    if len(parts) < 2 or not parts[1].isdigit() or int(parts[1]) >= frozen:
        continue
    if key not in stock_state or stock_state[key].shape != value.shape:
        sys.exit(f"stock과 모양이 달라요: {key}")
    if value.dtype.is_floating_point:
        diff = (value.float() - stock_state[key].float()).abs().max().item()
        if "running_" in key:
            worst_stat = max(worst_stat, diff)
        else:
            worst_weight = max(worst_weight, diff)
    trained_state[key] = stock_state[key].clone()
    copied += 1

trained.model.load_state_dict(trained_state)
trained.save(out_path)
print(f"앞 {frozen}개 레이어 값 {copied}개를 stock에서 복사")
print(f"복사 전 차이: 가중치 최대 {worst_weight:.6f}, BatchNorm 평균·분산 최대 {worst_stat:.6f}")
print("saved:", out_path)

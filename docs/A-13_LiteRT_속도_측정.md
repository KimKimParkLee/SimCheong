# A-13 LiteRT(TFLite) 엔진 속도 측정 (Buddy3)

> 작성: A(성운) · 2026-11-10 · 찬빈 제안(11/10 카톡): "엔진을 바꾸면 몇 배 빨라지는지 앱 수정 없이 반나절 측정"
> 도구: `tools/ml/litert/` (변환·결과 비교·폰 측정 스크립트)

## 1. 왜 쟀나

- 지금 앱은 Unity Sentis로 YOLO를 폰 GPU에서 돌려요. Buddy3에서 모델 하나가 앱 안에서 약 0.8초 걸려요(A-12).
- 구글 LiteRT(옛 TensorFlow Lite)는 안드로이드 전용으로 다듬어진 AI 엔진이에요. 엔진을 바꾸면 얼마나 빨라지는지 먼저 숫자로 확인했어요.
- 앱 코드는 건드리지 않았어요.

## 2. 어떻게 쟀나

**모델 변환**
- Ultralytics의 LiteRT 내보내기는 Windows를 지원하지 않아요. 그래서 앱이 쓰는 ONNX(입력 416)를 `onnx2tf`(1.28.8, TensorFlow 2.19, Python 3.11)로 TFLite로 바꿨어요.
- 두 가지로 만들었어요.
  - **e2e:** 앱과 같은 끝단(상자 300개 고르기) 포함, 출력 1×300×6
  - **raw:** 끝단을 뺀 신경망만, 출력 1×84×3549 (`export_raw_onnx.py`)
- FP32와 FP16 파일을 둘 다 만들었어요.

**변환이 맞는지 확인** (`check_same.py`)
- 같은 사진 3장(COCO 2장, 볼라드 사진 1장)을 ONNX와 TFLite에 넣었어요.
- 결과가 같았어요. 상자 위치 차이 0.001px 미만, 점수 차이 0.00001 미만이에요.

**폰 측정** (`run_bench.ps1`)
- 구글 공식 측정 도구 `benchmark_model`(TFLite nightly, android_aarch64)을 adb로 Buddy3에 올려 실행했어요.
- 폰에서 모델만 단독으로 돌린 값이에요. 앱·AR·화면 그리기는 없어요.
- 50회 평균, 측정 사이 15~20초 쉼.

## 3. 결과 (Galaxy Buddy3, 입력 416)

| 모드 | 기본 모델 (e2e, FP32) | 커스텀 모델 (e2e, FP32) |
|---|---|---|
| CPU 1스레드 | 110ms | - |
| **CPU 2스레드** | **62ms** | **57ms** |
| CPU 4스레드 | 55ms | 50ms |
| GPU (OpenCL → OpenGL) | 실행 실패 | - |
| NNAPI (NPU 경로) | 298ms | - |

- **2스레드로 60초 연속(960회):** 평균 62.1ms, p95 62.6ms. 열 때문에 느려지지 않았어요(배터리 26.4℃).
- raw(끝단 제외)는 CPU 4스레드 50ms예요. 끝단은 약 4~5ms예요.
- FP16 파일은 CPU에서 FP32와 같아요(49.8ms). CPU는 FP32로 계산해서 그래요.
- **GPU 실패 원인:** adb 셸 프로세스에서는 OpenCL 접근이 막혀 있었어요(`clGetPlatformIDs -1001`). OpenGL로 넘어갔지만 transpose 연산을 지원하지 않았어요. 앱 안에서는 OpenCL이 될 수 있어서 따로 확인해야 해요.
- **NNAPI(NPU 경로):** 모델이 153조각으로 나뉘어 일부만 NPU로 가서 오히려 느렸어요.

## 4. 지금(Sentis)과 비교

| | Sentis GPU (앱 안, A-12) | LiteRT CPU 2스레드 (폰 단독) |
|---|---|---|
| 기본 모델 | 822ms | 62ms |
| 커스텀 모델 | 806ms | 57ms |
| 두 모델 합 | 약 1.6초 (커스텀 2주기에 1번이면 평균 0.95초) | **약 0.12초** |

- **그대로 비교하면 안 돼요.** Sentis 값은 앱 안에서 AR·화면과 같이 돌고, 화면이 안 멈추게 레이어를 여러 프레임에 나눠 기다리는 시간까지 들어 있어요. LiteRT 값은 폰에서 모델만 돌린 값이에요.
- 앱 안에서는 Unity와 ARCore도 CPU를 써서 더 느려질 거예요. 그래도 차이가 10배 넘게 나서, 앱 안에서 2~3배 느려져도 지금보다 훨씬 빠를 것으로 봐요.
- 찬빈 예상(Buddy3 LiteRT GPU 100~200ms)보다 CPU가 더 빨랐어요. Buddy3에서는 GPU(Mali-G57 MC2)보다 CPU(XNNPACK)가 유리해 보여요.

## 5. 다음 할 일

1. **앱 안에서 확인 (가장 싼 실험부터)**
   - (a) Sentis를 CPU 백엔드로 바꿔 보기. `SentisDetector`의 백엔드 선택 한 줄이에요.
   - (b) LiteRT를 Unity에 붙이기. 후보는 오픈소스 Unity 플러그인(asus4/tf-lite-unity-sample)이나 안드로이드 네이티브 브리지예요. iOS의 CoreML 브리지와 같은 자리에 들어가요.
2. 탐지를 2스레드로 두고 화면 FPS와 AR이 버티는지 같이 봐요.
3. Flip5·S23 Ultra·S24+도 같은 방법으로 재요(찬빈 Flip5).
4. 엔진이 빨라져도 0.5초 틱이 남으면 간격이 안 줄어요. #126을 같이 넣어야 해요.

## 6. 다시 재는 법 (`tools/ml/litert/`)

1. `export_raw_onnx.py`: 앱 ONNX 복사 + 끝단 뺀 ONNX 만들기 (ml-venv, ultralytics)
2. `onnx2tf -i <모델>.onnx -o out_<모델> -n`: TFLite 변환 (Python 3.11 venv, tensorflow 2.19, onnx2tf, ai-edge-litert)
   - onnx2tf가 시험 이미지(`calibration_image_sample_data_20x128x128x3_float32.npy`)를 받다가 실패하면, 같은 이름으로 (20,128,128,3) float32 임의 배열을 만들어 두면 돼요. 출력 비교에만 써요.
3. `check_same.py <사진>`: ONNX와 TFLite 결과 비교
4. `benchmark_model`을 받아 `run_bench.ps1 -Models <tflite 경로들>` 실행
   - 받는 곳: `https://storage.googleapis.com/tensorflow-nightly-public/prod/tensorflow/release/lite/tools/nightly/latest/android_aarch64_benchmark_model`

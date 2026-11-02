# B-1 인터페이스 계약 초안

상태: **A·B·C 검토 전 초안. 확정 계약이나 구현 완료를 뜻하지 않는다.**

조사 기준: `main`의 `6043ce6`. 관련 이슈: [#29](https://github.com/KimKimParkLee/SimCheong/issues/29).
참고: [C-1 시나리오](./C-1_소리_음성_진동_시나리오.md), [C-2 와이어프레임](./C-2_화면_와이어프레임.md), [A-9 필터 결정](./A-9_탐지_필터_결정.md).
아래 이름·필드·코드 블록은 모두 제안이며 아직 컴파일되는 공유 계약을 추가하지 않는다.
최초 확정과 이후 변경은 세 파트가 검토·합의하는 방안을 제안한다.

## 1. 책임과 실제 연결

| 경계 | 제안 책임 |
|---|---|
| A → B | A는 플랫폼·모델 실행과 탐지 결과를 제공하고, B는 월드 관측·추적·위험 판정을 담당 |
| B → C | B는 위험 상태 이벤트를 발행하고, C는 소리·진동·시각 표현을 담당 |
| A → C | A는 음성·진동 서비스를 제공하고, C는 문구·출력 패턴·반복을 결정 |

현재 구현과 분리가 필요한 지점은 다음과 같다.

- [OnDeviceDetector](../Assets/OnDeviceDetector.cs)는 캡처·전처리 → 두 모델 추론 → bbox 처리 → raycast → 추적 → 시각 적용을 함께 수행한다. B 소유 파일의 플랫폼 구현을 A 어댑터로 옮기는 경계를 A·B가 정해야 한다.
- [CoreMLBridge](../Assets/CoreMLBridge.cs)는 iOS 네이티브를 사용하고 다른 플랫폼에서는 [SentisDetector](../Assets/SentisDetector.cs)에 위임한다. 기존 `EnsureModelsLoaded(): bool`, `RunInference(byte[], int, int, bool): float[]`를 제공한다. Sentis 입력은 640×640 RGBA32(첫 행이 영상 위), 출력은 640 좌표계 `N × 6`의 `x1,y1,x2,y2,confidence,classId`이다. custom 모델 미확보를 허용한다. Editor 추론 지원과 AR 전체 파이프라인 검증은 구분한다.
- [WorldTracker](../Assets/WorldTracker.cs)의 `Update(string, Vector3, bool, Vector3)`는 `(WorldTrack track, bool isNew)`를 반환한다. `WorldTrack`에는 추적 상태와 GameObject·TextMesh 등 표현 데이터가 섞여 있다.
- [HazardWarningManager](../Assets/HazardWarningManager.cs)는 TTS·비프·깜빡임과 복도 색상을 직접 제어한다. B-2에서 의미 이벤트로 분리해야 한다.
- [TTSBridge](../Assets/TTSBridge.cs)는 `Speak(string)`, `Speak(string, Priority)`, `Stop()`, `IsSpeaking`, `WarmUp()`, 메인 스레드의 `OnSpeechFinished`를 제공한다.
- [HapticsBridge](../Assets/HapticsBridge.cs)는 `Vibrate(long[], bool repeat = false)`, `CancelVibration()`과 Danger·Near·Notice·Error 패턴을 제공한다. Android 파형·iOS 단발 fallback·Editor 로그를 구분한다. FakeDetector·MetricsLogger·HazardPresenter와 공통 탐지 계약은 아직 없다.
- `GetLatestRotatedTex()`는 [RecordingManager](../Assets/RecordingManager.cs)가 사용하므로 탐지 분리 시 녹화 입력도 보존해야 한다.

A-9의 truck·bus 활성화 결정은 별도 [#27](https://github.com/KimKimParkLee/SimCheong/issues/27)에 구현이 요청돼 있다. 현재 stock 필터는 person·bicycle·car·motorcycle이며, 이번 문서에서 필터를 바꾸지 않는다. custom의 Kickboard·Pillar·Hole 기본안은 모델 확보 후 확정할 항목이다.

## 2. A 탐지 → B: 데이터 제안

탐지 입력의 캡처 책임과 호출 방식은 아직 미정이다. 우선 결과의 의미를 다음과 같이 제안한다.

```csharp
// 검토용 예시. 실제 Contracts 파일이나 기존 API가 아니다.
public enum DetectionStatus { Success, PartialFailure, Failed }
public enum ModelRunStatus { NotConfigured, Succeeded, Failed }

public readonly struct DetectionResult
{
    public readonly string ModelKey;   // 모델별 classId 충돌 구분
    public readonly int ClassId;
    public readonly string Label;      // 모델별 대소문자·별칭 매핑 규칙 필요
    public readonly float Confidence;  // 유한한 0..1
    public readonly UnityEngine.Rect Bounds; // 아래 정규화 좌표 규약 제안
}

public readonly struct DetectionFrame
{
    public readonly long SessionId;
    public readonly long FrameId;
    public readonly double CapturedAtSeconds;
    public readonly double CompletedAtSeconds;
    public readonly DetectionStatus Status;
    public readonly System.Collections.Generic.IReadOnlyList<DetectionResult> Results;
    public readonly System.Collections.Generic.IReadOnlyDictionary<string, ModelRunStatus> ModelStatuses;
}
```

- 프레임 ID는 세션 안에서 증가한다. 같은 캡처의 두 모델 결과는 같은 ID·캡처 시각을 공유한다.
- 시간은 세션 기준 단조 증가 시계의 초 단위로 통일한다. 캡처 시각과 추론 완료 시각을 구분한다.
- bbox는 **정방향 원본 영상, 좌상단 (0,0), 우하단 (1,1), 정규화 Rect**를 제안한다. A가 회전·패딩·미러링을 역변환할 책임을 맡을지 합의해야 한다. 현재 네이티브 출력이 이 규약이라는 뜻은 아니다.
- 결과 0개의 성공 프레임, 모델 실패, 아직 결과가 오지 않은 상태를 구분한다. 실패를 빈 성공 프레임으로 대체하지 않는다.
- 선택 custom 모델 미구성은 `NotConfigured`로 구분하며 매 프레임 추론 실패로 취급하지 않는다. 두 모델의 묶음 완료·부분 결과 사용 조건은 A·B 검토 항목이다.
- NaN·무한대·역전된 bbox는 정상 결과로 전달하지 않는다. 범위 밖 bbox의 자르기/폐기 정책은 합의한다.
- 발행된 목록은 소비 중 덮어쓰지 않는다. 읽기 전용 인터페이스만으로 불변성이 보장되지는 않으므로 버퍼 소유권과 수명을 별도로 정한다.

### 월드 투영 경계

현재 bbox → raycast → 월드 위치 변환은 B 소유 탐지기 안에 있다. 플랫폼 카메라·포즈 공급은 A, 월드 관측·추적은 B로 나누는 안을 검토한다.

B의 판정 입력은 캡처 ID·시각, 라벨, 유효한 월드 위치를 가진 관측 스냅샷으로 제한한다. raycast 실패를 좌표 원점이나 거리 0으로 표현하지 않는다.

- 위치: Unity/ArcGIS 현재 세션 월드좌표, 거리·속도: m·m/s 제안. 좌표 원점 이동·세션 재설정 정책도 필요하다.
- 상대 방향: 플레이어 전방 0°, 오른쪽 양수의 수평 부호각 제안. 측정 기준 시각을 포함한다.
- 캡처 당시 포즈·카메라 투영 정보를 해당 프레임에 묶는다. 완료 시점의 카메라 포즈와 무조건 혼합하지 않는다.
- [GeoAnchorController](../Assets/GeoAnchorController.cs)의 기존 `AnchorSnapshot`·`ConvertArLocal*`는 현재 호출부가 없다. 위치 입력이 어느 좌표계인지 먼저 합의하고 재사용한다. B-5의 활성 이동·회전 경로 수정과 구분한다.

## 3. B 위험 판정 → C: 이벤트 제안

```csharp
// 검토용 예시. 위험 임계값·정책은 기존 판정과 대조 후 확정한다.
public enum HazardChange { Raised, Updated, Cleared }
public enum HazardLevel { None, Caution, Imminent }
public enum HazardEvidence { Observed, Lost, Predicted, Stale }
public enum HazardClearReason { None, Resolved, TrackExpired, InputUnavailable, SessionReset }

public readonly struct HazardEvent
{
    public readonly long SessionId;
    public readonly int TrackId;
    public readonly HazardChange Change;
    public readonly HazardLevel Level;
    public readonly HazardLevel PreviousLevel;
    public readonly HazardEvidence Evidence;
    public readonly HazardClearReason ClearReason;
    public readonly string Label;
    public readonly float? DistanceMeters;
    public readonly float? DirectionDegrees;
    public readonly bool IsStatic;
    public readonly float? ClosingSpeedMetersPerSecond; // 접근하면 양수
    public readonly UnityEngine.Vector3? GroundPositionWorld; // 확인된 바닥 위치가 없으면 null
    public readonly double ObservedAtSeconds;
    public readonly double EmittedAtSeconds;
}
```

- 식별자는 세션 ID + 트랙 ID이다. 매 프레임 같은 대상을 새로운 `Raised`로 발행하지 않는다.
- 시작 → 상태·거리·방향 갱신 → 종료를 구분한다. 갱신 빈도와 늦게 구독한 C에 현재 활성 경고를 전달할 방식은 합의한다.
- C-1의 `isStatic`·`closingSpeed` 요청과 C-2의 바닥 월드 위치 요청을 반영한다. `PreviousLevel`과 `Level`로 단계 진입·이탈을 구분하고, 대상 사라짐은 `TrackExpired` 등 종료 이유로 전달한다. 클래스 정적 분류와 행동 기반 정지 중 `IsStatic`의 의미, 플레이어 이동을 반영한 접근 속도 계산은 B·C가 확인한다. 바닥 미확인을 임의의 y=0 위치로 대체하지 않는다.
- 거리·방향·접근 속도·바닥 위치의 `null`은 사용할 수 없다는 뜻이며 측정값 0과 다르다. `Lost`는 미관측, `Predicted`는 외삽 위치 사용을 나타내는 제안이다.
- `Lost`는 현재 미관측이라는 뜻이며 즉시 안전을 뜻하지 않는다. 외삽 위치는 실제 관측과 구분한다.
- `Stale`은 마지막 유효 입력이 오래됐다는 뜻이다. 새 탐지가 없어도 경과 시간을 평가해야 한다.
- 유지·갱신·해제 시간은 이번 초안에서 임의로 정하지 않는다. 추적 만료·입력 중단으로 종료된 경고를 안전 확인으로 읽지 않도록 이유를 보존한다.
- 탐지 준비 중·미지원·실패·입력 중단은 시스템 상태 통로로 C에 전달해야 한다. 활성 경고가 없는 경우에도 최신 판정 정보 유무를 구분할 수 있어야 한다.
- C-1의 S2(위치 찾기)·S3(멈추기)·S4(걷기), GPS 실패·복구, AR 끊김·복구 요청은 개별 위험 이벤트와 별도 앱·입력 상태 통로로 검토한다. 발행자·전환 기준·늦은 구독 처리를 A·B·C가 정하며 아직 공통 API가 있다고 가정하지 않는다.
- B는 TTS 문장, 비프 간격, 색, 깜빡임, 진동 패턴을 지정하지 않는다. 공유 이벤트에 GameObject·가변 WorldTrack·Texture2D 참조를 넣지 않는다.

## 4. A 음성·진동 → C: 최소 서비스 제안

- 음성은 기존 `Priority.Info/Warning/Urgent`, `Stop()`, `IsSpeaking`, `OnSpeechFinished`를 사용해 C-1과 연결한다. `OnSpeechFinished`는 정상 종료와 중단 모두에서 호출되므로 끝까지 들은 성공으로 해석하지 않는다.
- 진동은 기존 `Vibrate`·`CancelVibration`과 C-1 패턴을 사용한다. iOS 단발 fallback을 Android 파형과 동등한 출력으로 기록하지 않는다. 지원 여부·요청 수락/실패를 보고하는 capability API는 현재 없으므로 추가 여부를 A·C가 검토한다.
- C가 문구·반복·동시 출력 정책을 정한다. C-1의 우선순위·끼어들기 제안을 기준으로 연결하고, 발화 큐 적체·백그라운드 전환·중단 콜백의 대응은 A·C가 확인한다.
- Unity API 접근과 B→C 콜백은 메인 스레드로 전달하는 안을 기본으로 검토한다. 네이티브 완료 스레드를 그대로 C에 넘기지 않는다.

## 5. 폰 없는 검증과 이행

| 가짜 입력 | 검증할 결과 |
|---|---|
| 성공·결과 0개 / 부분 실패 / 전체 실패 / 입력 중단 | 빈 결과와 실패·stale이 구분됨 |
| 중복·역순 프레임 / 세션 변경 | 최신 상태를 과거 결과로 되돌리지 않음 |
| 좌·중앙·우 대상 / 플레이어 회전 | 좌표·방향 규약 및 B-5 회귀 검증 |
| 정지 장애물 / 차량 유실·재관측 | 속도 0·일시 유실만으로 필요한 경고가 사라지지 않음 |
| raycast 실패·잘못된 수치 | 정상 관측·거리 0 경고로 처리되지 않음 |
| 경고 단계 전환·종료 | 중복 시작 없음, 종료 이유 보존 |
| 음성 실패·진동 미지원 | C가 출력 가능 여부를 구분 |
| 선택 모델 미구성 / 발화 정상 종료·중단 | 선택 모델 없음과 실패를 구분하고 음성 콜백을 양쪽에서 처리 |
| 바닥 위치 없음 / 앱 S2·S3·S4 / GPS·AR 끊김·복구 | 임의 위치를 만들지 않고 앱·입력 상태를 개별 경고와 구분 |

FakeDetector는 합의된 탐지 계약을 따르고, B의 합성 월드 관측 테스트와 C의 가짜 위험 이벤트 테스트도 각각 독립 실행할 수 있게 한다.

제안 이행 순서: **3파트 검토 → 확정 계약 코드·탐지 분리 → 이벤트와 C 표현 연결 → Fake·계측**. 이번 #29는 문서 초안만 다루고, 실제 계약 구현과 연결은 후속 작업이다. B-5 [#30](https://github.com/KimKimParkLee/SimCheong/issues/30)은 미확정 API에 의존하지 않는 별도 변경이다.

## 6. 최초 확정 전 합의할 항목

1. A·B: 탐지 호출 시그니처, 카메라 캡처/AR 투영 책임, 입력 버퍼 수명, 메인 스레드 전달.
2. A·B: 네이티브 bbox 원점·회전·미러링과 역변환, 두 모델 부분 실패·라벨 정규화.
3. A·B·C: 좌표·시각 규약, 위험 단계·갱신 빈도, 유실·stale·경고 해제 정책, 늦은 구독과 앱 중단 처리.
4. A·C: C-1과 기존 음성·진동 API의 연결, 서비스 실패 보고와 플랫폼 차이.
5. A·B: 성능 목표의 측정 범위(단일 모델/두 모델 합계, 전처리·후처리 포함 여부).
6. A·B·C: 기준 측정 기기·조건, 계약 파일 위치·최초 버전·담당별 이행 파일, 앱 상태 발행자. C-2에서 미정인 ObstaclePlacer·ManualHeadingButton 담당도 확인한다.

문서 링크와 최신 코드의 실제 API를 대조한다. 이번 문서 변경으로 런타임 테스트·실기기 검증을 수행했다고 주장하지 않는다.

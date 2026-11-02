# B-5 방향 이중 회전 수정과 검증

관련 이슈: [#30](https://github.com/KimKimParkLee/SimCheong/issues/30).
적용 기준: `main`의 `6043ce6`.

## 원인과 변경

[씬](../Assets/Scenes/SceneSimCheong.unity)의 계층은 `XR Origin → Camera Offset → Main Camera(arTracker)`다.
자식 카메라의 world 위치·회전에는 Origin 회전이 이미 포함되어 있는데,
[GeoAnchorController](../Assets/GeoAnchorController.cs)는 지도 보정을 다시 곱하고 있었다.
Origin과 보정이 각각 90°이면 전방이 동쪽 90° 대신 남쪽 180°로 계산될 수 있다.

수정은 카메라 pose를 Origin 기준 tracking 좌표로 환원한 뒤 지도 보정을 한 번 적용한다.
초기 heading·시작점·이동 기반 방향 재보정·매 프레임 갱신이 같은 좌표계를 사용한다.
중간 Camera Offset을 보존하고, Origin 바깥 트래커는 기존 world pose 동작을 유지한다.
수동 방향 확정은 Origin에 반영된 방향을 유지하며 추가 보정만 해제하도록 맞췄다.

공개 API와 씬 연결, A·C 코드, 탐지·추적·위험 정책은 변경하지 않았다.
이전 작업 폴더에만 있던 PC 조작 코드는 옮기지 않았다.

## 자동 검증

환경: Windows, Unity **6000.3.20f1**, EditMode.
[회귀 테스트](../Assets/Editor/GeoAnchorControllerTests.cs)는 실제 Unity Transform을 만들며
네이티브 GPS·카메라 추론·ArcGIS 지도 초기화는 실행하지 않는다.

검증 항목 20개:

- Origin yaw 0°·90°·-90°·180° 각각의 이동·방향: 8개.
- 기존 Origin 회전과 카메라 초기 yaw 분리: 1개.
- 보행 없이 Origin만 이동·회전: 1개.
- 중간 부모의 위치·회전 보존: 1개.
- 카메라 pitch 보존과 제자리 회전: 1개.
- 방향 재보정에 사용하는 변위와 보정 변경 후 이동·방향: 1개.
- 외부 트래커의 Origin 유무별 기존 동작: 2개.
- 수동 방향 확정의 Origin yaw 0°·±90°·180° 및 외부 트래커 동작: 5개.

이전 작업 폴더에서 기존 world pose 계산을 helper로 추출한 단계는 **4개 통과 / 11개 실패**였다.
최신 저장소에서는 초기 15개 모두 통과했고, 수동 방향 확정 경로까지 보완한 최종 실행은
**20개 통과 / 실패·생략 0개**였다. Unity 스크립트 컴파일도 성공했다.

재실행: Unity Test Runner의 **EditMode**에서 `GeoAnchorControllerTests`를 선택한다.
별도 씬 수정이나 컴포넌트 배치가 필요하지 않다.

배치 예시(PowerShell, `.utmp/task` 폴더를 먼저 생성):

```powershell
& 'C:/Program Files/Unity/Hub/Editor/6000.3.20f1/Editor/Unity.exe' `
  -batchmode -nographics -projectPath 'C:/UnityProjects/SimCheong' `
  -runTests -testPlatform EditMode -testFilter GeoAnchorControllerTests `
  -testResults 'C:/UnityProjects/SimCheong/.utmp/task/b5-tests-final.xml' `
  -logFile 'C:/UnityProjects/SimCheong/.utmp/task/b5-tests-final.log'
```

실행 파일 호출의 셸 종료 코드뿐 아니라 XML의 테스트 수와 성공 여부를 확인한다.
테스트 실행이 자동 변경한 프로젝트 설정은 실행 전 백업과 비교해 이번 변경에서 제외한다.
최종 실행 로그의 Visual Scripting node options 종료 경고는 이번 테스트 실패가 아니며,
패키지 설정 변경은 이 작업에 포함하지 않았다.

## 남은 검증과 범위

- **실기기 검증 미실행:** 실제 GPS/나침반 초기화, 이동 기반 재보정 전체 과정,
  ArcGIS 지도 정렬, 보행·회전과 물체 위치·좌우 경고의 일치를 기기에서 확인해야 한다.
- B-6 차량 추적, B-7 정지 장애물 경고, B-8 프레임 폐기는 이번 검증 대상이 아니다.
- 기존 `AnchorSnapshot`·`ConvertArLocal*`는 현재 호출부가 없다. 입력 위치의 좌표 의미를
  임의로 바꾸지 않았으며 이 경로의 중복 회전 가능성은 별도 검토가 필요하다.
  활성 파이프라인에 연결하기 전에 B-1에서 좌표 규약을 정하고 별도 회귀 테스트를 추가한다.
- 성능 최적화는 적용하지 않았다. 이 결과는 B-9의 실기기 성능 기준값이 아니다.

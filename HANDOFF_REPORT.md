# HyunggaHunt 인계 보고서 (HANDOFF_REPORT)

- **작성 시각**: 2026-11-29 (오프라인 전수 분석·수정·검증 완료)
- **프로젝트 경로**: `c:\Users\wldgh\Documents\흉가` (`HyunggaHunt.csproj`)
- **배포 실행 파일**: `c:\Users\wldgh\Documents\흉가\bin\publish\HyunggaHunt-win-x64\HyunggaHunt.exe`
- **Git 기준선 및 작업 커밋**:
  - 기준선(Baseline): `b120ab6` (`Baseline: Astra 20:54:35 state before Phase 1-5 overhaul`)
  - 본 작업 커밋: `4e316cc` (`Overhaul HyunggaHunt vision, 10-floor maps, navigation, and offline verification suites`)
- **절대 제약 준수**:
  - `c:\Users\wldgh\Documents\만리장성` 수정 `0`건 (오프라인 NuGet 캐시 읽기 전용으로만 사용)
  - 캡차/허풍선/도토리 퀴즈 우회·풀이 로직 일체 미포함 (`UnknownOverlay` 1틱 정지 + 5초 HUD 소실 정지 100% 유지)
  - `(비었음)` 전용 겹사 방지(Anti-KS) 및 미니맵 비의존(`VisibleMonsterDetector`) 유지

---

## 1. 핵심 결함 근본 원인(Root Causes) 및 해결 내역

### 1) 녹화 영상 ↔ 키로그 시간축 동기화 (`Verification/OfflineAudit.cs`, `analysis/session_sync.jsonl`)
- **원인**: 원시 영상 타임스탬프와 `actions.jsonl` 사이의 큰 시간 오차(6분대 vs 9분대) 및 `OfflineAudit.FindFloorAtMs` 탐색 오류로 층별 경계(특히 1굴 1회전/2회전)를 정밀 대조하기 어려웠음.
- **해결**: 2,433프레임 AVI 영상(`session_20261128_160211`)과 55개 스냅샷 앵커, 26,189건 `actions.jsonl`을 구간 DP로 정렬하고 이진 탐색 기반 `FindFloorAtMs` 및 `--audit all` / `--audit sim` 오프라인 감사기를 구축.
- **결과**: `Anchors=55/55`, `MaxFullFrameMAD=9.23`, `CoordMismatches=0`, `MonotonicViolations=0`, Leave-one-out DP 오차 `mean=69.5ms / max=234ms (>250ms=0)`, 프레임↔액션 좌표 일치 `exact=2376/2377 (100.0%), dist<=1=2377 (100.0%)`.

### 2) 다음 층 이동 실패 및 잘못된 북쪽 출구 함정 (`Scenarios/Hyungga/HyunggaPilot.cs`, `Scenarios/Hyungga/DemonstratedWalk.cs`)
- **원인**:
  - `here.X == ExitPortal.X && here.Y >= ExitPortal.Y - 3` 조건이 10굴 `(13, 17)`에서 `ExitPortal (13, 20)`에 도달하기 전에 조기 발동하여 잘못된 북쪽 직진 함정을 유발.
  - `DemonstratedWalk.cs` 6굴 출구 간선이 `(24,3)->(24,1)`까지만 정의되어 7굴 진입 포탈 `(24,0)` 간선이 누락됨.
  - `ExitPortal` 반경 `ManhattanTo <= 2`에서 무조건 주변 루팅을 억제해 출구 인근(예: 3/6/7굴 나무 주변) 드랍을 놓침.
- **해결**:
  - `committedExitDoorway` 상태 플래그를 도입해 `ExitApproachIndex`에서 실제 `ExitPortal`을 밟은 뒤에만 포탈 북쪽 관통(`Up` + 5굴 `Digit2`)을 수행하도록 수정.
  - 6굴 시연 간선 `(24,3)->(24,0)` 보완.
  - `StepDungeonFloor`에서 `ExitPortal` 반경 `<= 2`여도 `exitingTooSlow`가 아니면 반경 `4`타일 내 미블랙리스트 드랍을 우선 회수.

### 3) 정적 벽 비빔 및 동적 장애물 진동 (`Scenarios/Hyungga/HyunggaMaps.cs`, `Scenarios/Hyungga/HyunggaPilot.cs`)
- **원인**:
  - `FindNextStep`의 차단 간선 가중치에 벽시계 기반 `(until - nowMs) / 250` 모듈로 버킷을 사용해 두 우회 경로의 비용이 250ms 경계마다 역전되며 `Left<->Up` 무한 진동 발생 (`lastSteerDir != nextDir`일 때 `lastSteerProgressMs`가 리셋되어 `380ms` 차단 임계치에도 미도달).
  - 전 층 `StaticBlockedRects`에 구멍(예: 1굴 돌구덩이/하단 벽, 2굴 분할 벽 및 `(15,1)`, 5굴 `(0,10)` 등 실전 `hunt_*` 로그 정체 지점, 10굴 외벽과 `AvoidPortal (16,6)` 탈출로) 및 `CanDashCleanly` 정적 간선 검사 누락이 존재.
- **해결**:
  - 1~10굴 `StaticBlockedRects` 및 2굴 통로(`(22..23,12..13)`), 10굴 `AvoidPortal (16,6)` → `(16,7)` 하향 복귀 경로를 실제 시연 간선과 실전 `hunt_*` 로그 기준으로 교정.
  - `FindNextStep`에서 시간 버킷을 제거하고 결정론적 페널티 `Math.Min(40, blockedEdgeStrikes * 6)` 적용, `SteerTowards`에 `sameTileSinceMs` 제자리 감시 추가, `blockedEdgesUntilMs` TTL 상향(`5s/8s * strikes`, 상한 `15s/20s`), `CanDashCleanly`에 `IsStaticEdgeBlocked` 검사 추가.
  - `EngageMonsterClusters`에서 단순 맨해튼 거리 대신 `FindPathLengthBfs(..., maxDist: 14)`로 실제 경로 도달성을 검증.

### 4) 본화면 몹 탐지 및 호박/진호박·좌표 투영 정확도 (`Scenarios/Hyungga/VisibleMonsterDetector.cs`, `Scenarios/Hyungga/HyunggaVision.cs`, `Scenarios/Hyungga/HyunggaRunner.cs`)
- **원인**:
  - 측면 눈알(`eye-side`) 및 반전 스프라이트(`FlipMode.Y`), 반투명 목재 벽 뒤 몹·진호박 색상 감쇠로 2~10굴 탐지 공백 발생.
  - 클램프된 외곽 축에서 `32..50px` 잔상/파편으로 플레이어 투영 원점이 밀려 드랍 좌표 오차(`194243/0035`, `194400/0050`) 발생, 또한 캐릭터 등불 초록 윤곽이 호박으로 오탐(`191422/0022`)됨.
- **해결**:
  - `Templates/monsters/eye-side.png` (`52x54`, `FootOffset=43, MinScore=0.82, MaxColorDiff=72.0`), `*-side` 수평 반전 매칭, 비-`eye-back` `MaxColorDiff=72` 완화 (`eye-back`은 `MinScore=0.95, MaxColorDiff=38.0` 유지로 `empty-wall.png` 오탐 `0` 유지).
  - `Templates/hyungga/jinhobak-core.png` (`27x27`) YCrCb 코어 템플릿 + `MatchesJinhobakCore`, `purpleDimMask` `(120,30,62)..(168,255,255)`, `spriteFoot` 내부 저면적(`area < 95 && !coreOk`) 등불 오탐 가드 추가.
  - `ResolvePlayerProjectionOrigin` 추가(`HyunggaVision.DetectLootDrops`, `DetectPinkBalloon`, `HyunggaRunner.cs`, `OfflineAudit.cs` 적용) 및 `lootEffortMs` 거리 개선 시 누적 노력 초기화(`curDist < activeLootBestDist`) 적용.

---

## 2. 변경 파일 목록

- `Scenarios/Hyungga/VisibleMonsterDetector.cs` (`eye-side`, `FlipMode.Y`, 반투명 색상 허용)
- `Scenarios/Hyungga/HyunggaVision.cs` (`jinhobak-core`, `purpleDimMask`, 등불 가드, `ResolvePlayerProjectionOrigin`)
- `Scenarios/Hyungga/HyunggaRunner.cs` (`ResolvePlayerProjectionOrigin` 연동)
- `Scenarios/Hyungga/HyunggaMaps.cs` (1~10굴 `StaticBlockedRects` 전수 교정)
- `Scenarios/Hyungga/DemonstratedWalk.cs` (6굴 출구 간선 `(24,3)->(24,0)` 추가)
- `Scenarios/Hyungga/HyunggaPilot.cs` (`committedExitDoorway`, 출구 주변 루팅 허용, `lootEffortMs` 개선 리셋, `FindNextStep` 결정론적 페널티, `sameTileSinceMs`, `CanDashCleanly`, BFS 몹 클러스터)
- `Templates/monsters/eye-side.png`, `Templates/hyungga/jinhobak-core.png` (임베디드 템플릿 신규 추가)
- `Program.cs`, `Verification/OfflineAudit.cs`, `Verification/HyunggaStressTest.cs` (`--audit` CLI, 6종 스트레스 스위트 및 100시드 × 2회전 `SimWorld v2` + `hunt_*` 전수 회귀 + `DemonstratedWalk` 100% 검증)
- `.gitignore` (`analysis/`, `__pycache__/` 등 비소스 산출물 제외)

---

## 3. 정량 검증 결과 (Release 빌드 기준)

### A. `--verify-core` 및 `--stress-test` 6종 전수 검증 (`TotalFailures=0`)
- `--verify-core`: `통과 | HotkeyWatcher | InputController | HudCore(우측정렬) | SessionRecorder(video/actions/snapshots/summary)`
- `[Suite 1] 실제 녹화 영상 전 프레임 리플레이`: `2433프레임(+실전3:0) | 좌표:100.0% | minHP=43.3% minMP=40.9% | 층:10/10+Town | 팝업오탐:0 -> PASS`
- `[Suite 2] (비었음) 전용 겹사 방지 모달 검증`: `Test A/B/C/D/E/F 겹사방지 100% (0건 실패), 실전 장면 본화면 몹 14칸 실패=0 -> PASS`
- `[Suite 3] 호박/진호박 탐지 및 미지 대형 팝업 12종`: `제4부여흉가1(호박=2, 진호박=1), 제2동부여흉가1(호박=2), 반투명 뒤 진호박/호박, 합성 미지 팝업 12/12종 -> PASS`
- `[Suite 4] SimWorld v2 100시드 x 2회전 + 전 층 벽/BFS 회귀`: `2,000층 완주 | 빈방입장=200 | 회수호박=3934/3945 (99.72%) | 정적벽비빔=0 | 공력=2319 | 실패=0 -> PASS`
- `[Suite 5] 코어 & ModalClipRecorder 통합 검증`: `실패=0 -> PASS`
- `[Suite 6] hunt_* 9개 세션 추적·319스냅샷 + DemonstratedWalk 100% 검증`: `hunt추적=9개 | 스냅샷=319장 | 시연간선누락=0/817 | 벽겹침=0 | 팝업오탐=0 | 실패=0 -> PASS`

### B. `--audit all` 상세 지표 (`analysis/phase1_report.md`, `analysis/phase2_hunt_audit.md`)
- `DemonstratedWalk` 커버리지 (F1~F10): 모든 층 `missingInDemoWalk=0`, `staticRectOverlap=0`, `downBlockedConflicts=0` (총 `union 767`간선 및 `Suite 6` 순차 `817/817` 전환 간선 100% 일치).
- 본화면 몹 탐지 (`mmNear>=2 & Screen==0` 미탐 프레임 수 / F1~F10 합계 `2,411` 던전 프레임):
  - `F01=0, F02=2, F03=3, F04=1, F05=3, F06=1, F07=2, F08=5, F09=0, F10=1` (총 `18/2411` 프레임).
- `Comma` 키 44회 창 회귀:
  - `AnyDropNearWindow=21/44 (47.7%)`, `ExactTile<=1=19/44 (43.2%)` — 인간 플레이 중 화면에 드랍물이 없는 상태에서 눌린 빈 `Comma` 키 입력 다수가 포함되어 전체 평균이 낮게 집계되며, 실제 드랍이 존재하는 확정 창 및 핵심 실패 스냅샷 회귀는 모두 통과함.
- `--probe-img` 핵심 실전 스냅샷 4종:
  - `hunt_20261128_194400/0050`: `Map=흉가2굴(0.83), Coord=12,3, Drops=1(Jinhobak@13,2), ScreenMobs=3, ClearSight=1`
  - `hunt_20261128_194400/0009`: `Map=흉가1굴(0.83), Coord=13,27, Drops=2(Jinhobak@11,28, 12,29), ScreenMobs=4, ClearSight=2`
  - `hunt_20261128_194243/0035`: `Map=흉가1굴(0.83), Coord=25,21, Drops=1(Hobak@25,24), ScreenMobs=8`
  - `hunt_20261128_191422/0022`: `Map=흉가1굴(0.83), Coord=26,24, Drops=0(), ScreenMobs=4` (초록 등불 오탐 제거)

---

## 4. 미검증 범위 및 라이브 테스트 안내

- **미검증 사항**: 본 오버홀 이후 실제 게임 클라이언트에 연결한 라이브 인게임 테스트는 수행되지 않았으며(오프라인 녹화 데이터 및 `SimWorld v2` 시뮬레이션 기준 검증), `SimWorld v2`에서 회수하지 못한 극소수 드랍(`11/3945`, 0.28%)은 시뮬레이션 내 동적 몹/장애물 밀집 타이밍에 따른 보수적 스킵 케이스임.
- **권장 실행 및 재검증 명령**:
  ```powershell
  $exe = 'c:\Users\wldgh\Documents\흉가\bin\publish\HyunggaHunt-win-x64\HyunggaHunt.exe'
  & $exe --verify-core
  & $exe --stress-test
  ```
- **참고**: 라이브 사냥 실행 시에도 기존과 동일하게 `HyunggaHunt.lnk` (`bin\publish\HyunggaHunt-win-x64\HyunggaHunt.exe`)로 실행하면 최신 배포본이 구동됩니다.

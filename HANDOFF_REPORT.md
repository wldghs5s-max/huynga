# HyunggaHunt 인계 보고서 (HANDOFF_REPORT)

## 2026-12-03 메인·서브 PC 줍기 재검증

단일 실행 파일은 `bin/portable/HyunggaHunt.exe`이며 SHA-256은 `27D476204D80CA80E7CFB13B1CF1F03DA9492E733AAA0819756DE68FC9A1A781`이다. 프로젝트 바로가기 설치본도 갱신했다.

- 구버전 첫 7분 실측은 서브 PC 28점과 35.75점, 메인 PC 19.75점·15점·21.75점이었다. 002007은 시작과 7분 시점에 장비창이 열려 점수 산정에서 제외했다. 새 빌드의 실전 점수는 아직 없다.
- 마지막 한 칸은 쉼표 입력 15ms 후 방향키를 누르고, 착지 좌표가 확인되는 첫 프레임에 마지막 쉼표를 보낸다. 실전 관측 리플레이에서 1굴 165ms, 10굴 183ms 단축했다. HP 55% 이상이면 확정된 착지 줍기를 한 틱 우선한다.
- 7굴 출구 (5,16), 9굴 (21,19) 착지와 10굴 귀환 로딩 경보를 실전 기록으로 교정했다. 실제 SHORTCUTS 화면은 첫 관측부터 정지한다.
- `--verify-core`, `--audit entry/recorded/followup/farm`, `--stress-test` 6종 통과. 3개 녹화 폴더의 정상 스냅샷 1,538장과 경보 프레임 79장에서 예상 밖 경보 및 판정 불일치 0건. 과거 선택적 캡처 6장은 원본 부재로 스킵되었다. 실제 인게임 주행 및 물리 스피커 출력은 미검증이다.
- 근거 파일은 `analysis/replay-cases/hunt_20261202_203935`부터 `hunt_20261203_005121`까지 각 세션 폴더에 있다.

## 2026-12-01 저녁 메인·서브 PC 실전

세 세션 모두 `7534D622…`로 실행했다. 스냅샷과 마지막 영상 프레임의 인벤토리를 읽어 시작 수량을 차감했다. 메인 첫 스냅샷에는 인벤토리가 닫혀 있어 첫 줍기 직전과 직후에 호박·진호박 슬롯이 생기는 것을 확인했다.

| PC / 기록 | 첫 7분 순증 (호박 / 진호박) | 첫 7분 점수 | 전체 순증 | 실가동 시간 | 전체 7분 환산 |
| --- | --- | ---: | --- | --- | ---: |
| 메인 213821 + 214919 | 21 / 16 | 41.00 | 46 / 33 | 16분 22.56초 | 37.30 |
| 서브 213805 | 19 / 17 | 40.25 | 46 / 37 | 16분 53.57초 | 38.23 |

메인 213821은 처음부터 7굴까지 호박 36개·진호박 19개를 얻은 시점에 외부 창이 게임을 가려 정지했다. 이어진 214919는 같은 수량에서 시작했다. 서브 PC는 호박 12개를 보유한 상태에서 시작해 58개로 끝났다.

8굴 다섯 번째 경유지에서 두 PC 모두 (26,24)에서 위 홀드와 풍신보를 동시에 요청했다. 메인 62768ms 입력 후 (28,24), 서브 629530ms 입력 후 (26,23)에서 긴 보행 우회로 들어갔다. 수동 시연 프레임 2729~2732에는 (26,25)에서 북향으로 접근한 뒤 (26,24)에서 풍신보를 눌러 (26,19)로 착지한 근거가 있다. 수정본은 남쪽 칸으로 정렬하고 북쪽으로 한 칸 탭한 뒤 HUD에서 발판 도착을 확인해야 풍신보를 100ms 단발로 쓴다. 마력 부족, 착지점 점유, 입력 실패 시 보행으로 진행한다.

메인 10굴 244349~245052ms에는 (11,9) 진호박을 추적하다 옆 분홍풍선을 향해 오른쪽 입력과 공격을 보냈다. 수정본은 3칸 이내의 최근 확인된 줍기 표적에 접근하는 동안 풍선 선점을 억제한다. 실제 이전 입력과 최신 회귀의 결정이 다른 것을 확인했다. 두 수정의 실전 수익 증가는 아직 미측정이다.

## 2026-12-01 메인 PC 실전과 이동 수정

측정 대상은 `hunt_20261201_061218`과 `hunt_20261201_064459`다. 두 세션의 실행 파일은 `12C81881…`이었다. 첫 세션의 시작 수량, 재개 시 인벤토리, 7분 스냅샷과 전후 영상, 사용자가 확인한 최종 수량을 기준으로 계산했다. 재개 시 호박 79개·진호박 57개였으며, 마지막은 170개·103개였다.

| 구간 | 호박 증가 | 진호박 증가 | 7분당 점수 |
| --- | ---: | ---: | ---: |
| 06:12 세션 첫 7분 | 13 | 16 | 33.00 |
| 06:44 세션 첫 7분 | 18 | 14 | 35.50 |
| 06:44 세션 전체 36분 24초 | 91 | 46 | 28.56 |
| 두 녹화 합계 68분 40초 기준 | 170 | 103 | 약 30.45 |

원점수는 298.75점이며 두 세션 사이의 정지 시간은 녹화 합계에서 제외했다. 첫 세션 종료 직전 일반 호박은 영상에서 78개까지 확인되고 재개 시점에는 79개이므로, 경계의 한 개를 어느 세션에 배분할지는 확정하기 어렵다. 첫 세션 종료 시 실제 허풍선 화면이 있었고 경고 프레임은 수정본에서도 `UnknownOverlay=True`로 판정했다.

1굴의 두 번째 방문에서 같은 경유지에 각각 약 96초와 72초가 걸렸다. 절벽 위 잘못 열린 두 줄과 돌출부를 닫고 실제 통행이 확인된 x=16을 통해 접근한다. 두 빌드에 같은 벽 판정과 관측을 공급한 재현에서 구버전은 60회 판단 중 벽 방향 입력 33회 후 미도착, 수정본은 10회 판단에 충돌 없이 도착했다. 2·6굴 북쪽 출구에는 단발 키와 전환 대기를 적용했다. 6굴에서 북쪽 키가 다음 층 진입 시점에 겹친 원본 추적이 있었고, 지연 프레임 재현에서 수정본의 중복 입력은 두 층 모두 0회였다. 마지막 근접 전투 이동은 기존 입력기의 홀드 해제·단발 입력을 같은 판단 주기에 처리한다. 순회 풍신보는 실제 경로와 착지점 주변의 몬스터·드랍을 검사한다. F11 재시작 시 세션 통계도 초기화한다.

동일한 시뮬레이터에서 구·신버전 파일을 비교했다. 개발 조건 12개 평균은 93.81점에서 94.46점으로, 별도로 선정한 이동 몬스터 16조건 평균은 94.36점에서 95.39점으로 바뀌었다. 후자에서 9조건 상승·7조건 하락했고 단일 조건 최대 하락은 6.75점이었다. 1타 조건 평균은 110.88 → 113.41점, 4타 조건 평균은 77.84 → 77.38점이었다. 실전 종전 평균과 시뮬 점수의 절대 차이가 커서 시뮬 점수를 실전 예상치로 쓸 수 없다.

메인 PC 포터블은 `bin/portable/HyunggaHunt.exe`이고 수정본 SHA-256은 `7534D622ADDCF8F6C4ACF190F071C344114A4A92601B5C5CBE62200C6AEED9FD`다. 수정본의 실전 인벤토리 증가량은 아직 미측정이다.

최종 EXE에서 `--verify-core`, `--audit entry`, `--audit recorded`, `--audit followup`, `--audit farm`, `--stress-test`가 종료 코드 0이었다. 6개 스위트 합계 실패 0, 2,000층 정적 벽 충돌 0, 1~10굴과 재입장 폐루프 통과였다. 이전 서브 PC의 선택적 원본 스냅샷 6장이 없어 해당 이미지 검사는 건너뛰었다. 별도 저장된 스냅샷 474장의 재검출에서 구버전과 수정본 모두 당시 로그와 드랍 목록이 달랐던 프레임이 93장이었다. 이 숫자는 실제 미수거 개수를 뜻하지 않는다. 실제 9굴 경고 캡처는 별도로 배포본에서 재검출했다. 빌드 시 NuGet 취약성 피드 접근 경고 NU1900이 있었다.

## 2026-12-01 서브 PC 포터블

이번에 확인한 실전 실행 파일의 SHA-256은 `562D12C09959F8B3A41F1F79AF00FD6FBFA3A17B50556CAD2D3A66455B209DBB`다. 서브 PC용 수정본은 `bin/portable/HyunggaHunt.exe`이며 SHA-256은 `12C81881B5403313A7E11984C83316C667F98C9AFBA6A25BF481A7F657F0A32A`다.

직전 이동 수정본(`281CFD43…`)은 마지막 말풍선 뒤 3.2초가 지나면 제외가 풀렸다. 현 버전은 처녀귀신마다 관측 위치와 발화 여부를 추적한다. 계속 보이거나 이동한 귀신을 하나로 식별할 수 있으면 대사가 사라져도 제외한다. 3.2초 이상 관측이 끊기거나 두 귀신 중 누가 이동했는지 모호하면 다음 대사로 재확인한다. 같은 층에서 사냥을 다시 시작할 때도 이전 표식을 지운다.

| 실전 세션 | 측정 구간 | 호박 증가 | 진호박 증가 | 7분 환산 점수 |
| --- | --- | ---: | ---: | ---: |
| hunt_20261130_232815 | 시작부터 7분 | 18 | 8 | 28.00 |
| hunt_20261130_233632 | 5굴 재개부터 7분 | 19 | 5 | 25.25 |
| hunt_20261130_233632 | 23분 58초 전체 | 55 | 26 | 25.55 |

점수는 인벤토리 증가량으로 계산한다. 8굴 수동 녹화 프레임 2731의 풍신보 입력과 2732의 착지가 벽 건너 이동의 근거다. 10굴은 실전 501126~502531ms 타임스탬프에서 종전의 아래·아래·왼쪽·왼쪽·오른쪽 입력을 재현했다. 수정본은 이 구간에서 아래 입력만 세 번 보낸다.

`HyunggaHunt.exe --audit farm "<기록의 recordings 폴더>"`로 8굴 통행, 10굴 진입, 12개 7분 파밍 조건과 실전 스냅샷을 다시 검사할 수 있다. 개발 중 사용한 12개 조건의 평균은 88.42점에서 93.88점으로, 별도 16개 이동 몹 조건의 평균은 92.33점에서 95.23점으로 바뀌었다. 별도 조건에서는 11개 상승, 2개 동점, 3개 하락했다. 과거 실행 파일도 모의 환경에서는 실전보다 높은 점수를 냈다. 다음 실전 기록은 실행 파일 해시와 인벤토리부터 대조한다.

## 2026-11-29 배포 기록

- **작성 시각**: 2026-11-29 (오프라인 전수 분석·수정·검증 완료)
- **프로젝트 경로**: `프로젝트 루트` (`HyunggaHunt.csproj`)
- **배포 실행 파일**: `bin\publish\HyunggaHunt-win-x64\HyunggaHunt.exe`
- **Git 기준선 및 작업 커밋**:
  - 기준선(Baseline): `b120ab6` (`Baseline: Astra 20:54:35 state before Phase 1-5 overhaul`)
  - 본 작업 커밋: `4e316cc` (`Overhaul HyunggaHunt vision, 10-floor maps, navigation, and offline verification suites`)
- **절대 제약 준수**:
  - `별도 프로젝트` 수정 `0`건 (오프라인 NuGet 캐시 읽기 전용으로만 사용)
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
  $exe = 'bin\publish\HyunggaHunt-win-x64\HyunggaHunt.exe'
  & $exe --verify-core
  & $exe --stress-test
  ```

---

## 5. 2026-11-29 후속 수정 · 독립 재현 및 `hunt_20261129_133412` 1굴 퇴행 해결

### 수정된 핵심 결함
1. **인접 교전 우선순위 및 출구 선교전 (`Scenarios/Hyungga/HyunggaPilot.cs`)**:
   - `Decide` / `StepDungeonFloor`에서 상하좌우 인접 교전 중(`activeHuntCardinalEngaged || hasCardinalLiveMob`)에는 발밑 이외 원거리 드랍 추적(`Priority 1c`)이나 출구 이동(`ExitPortal` 진입·문턱 커밋)을 차단하고 해당 몹의 연결 해골(`!otherMobDiedAtS`) 확인 시까지 제자리 유지.
2. **3+ 무리 미검출 유지 및 해골 중복/깜빡임 차단 (`HyunggaPilot.cs`)**:
   - `recentSkullHandledUntilMs`(1400ms 갱신, `prevFrameVisibleMobs`에서 직전 프레임 해당 타일 생존 몹이 실제 사망한 경우만 예외)와 `prevFrameVisibleMobs`를 도입해 기존 해골 재출현 중복 처치 및 옆 몹 해골 오인을 차단.
   - `residualPackTargets` 마지막 위치 추적 리스트를 추가해 3+ 무리가 잠시 `VisibleMonsters=[]`로 가려져도 미검출만으로 `residualClearRequired`를 해제하지 않고 마지막 확인 위치로 접근·재확인 후 출구 보류 유지.
3. **정지 상태 1칸 인접 진호박 단발 접근 (`HyunggaPilot.cs`, `Verification/HyunggaStressTest.cs`)**:
   - `curDist == 1` 이동 시 정지 상태(`lastCmdHold == null`) 포함 항상 단발 `Tap(dir, TapDurationMs: 60)`만 발행하며 `도착 좌표 안정화 -> Comma -> 420ms 소실 확인 -> 순회 재개` 시퀀스 검증.
4. **9→10굴 지연 HUD `↑` 중복 억제 (`HyunggaPilot.cs`)**:
   - `StepF9DiscreteExit`의 `(20,1)` 단발 `↑` 재발행 대기 창을 `650ms`에서 `1350ms`로 상향해 `960ms` HUD 지연 시에도 `(16,7)` 착지까지 `↑` 1회만 발행.
5. **`hunt_20261129_133412` 1굴 `wp=0` 89초 정체 해소 (`HyunggaMaps.cs`, `HyunggaPilot.cs`)**:
   - 원거리 비인접 가림 몹(`!activeHuntCardinalEngaged`)에 대한 제자리 해골/가림 대기(`Hold=null`) 제거 — `~550ms` 내 마지막 확인 위치 쪽으로 짧게 재확인 후 순회 경로 복귀.
   - `StepDungeonFloor` 상단에서 방문 완료 순회 지점을 즉시 전진(`AdvanceReachedWaypoints`)시키고, `PauseWaypointTimer` 상한(12s/지점)으로 원거리 추격·가림·줍기 반복 시 `waypointStartedMs` 무한 초기화를 차단.
   - 1굴 `y=16`(`x=1..14`) 동서 절벽(`StaticBlockedRects`) 추가 및 비몬스터 차단 간선 `blockedEdgesUntilMs` TTL 상향(`30s*strikes`, 최대 `90s`)으로 동일 벽 우회·복귀 시 재충돌 방지.

### 수정 전 실패 → 수정 후 통과 검증 결과 (오프라인 기준)
- **수정 전 실패 베이스라인 (`--audit followup`, Release DLL)**: `실패=10` (`F1a, F1b, F1c, F2a, F2b, F3, F4, F5a, F5b, F5c` 재현 실패 확인).
- **배포본 (`bin\publish\HyunggaHunt-win-x64\HyunggaHunt.exe`) 검증 결과**:
  - `--verify-core`: `통과 | HotkeyWatcher | InputController | HudCore(우측정렬) | SessionRecorder(video/actions/snapshots/summary)`
  - `--audit followup`: `[후속 재현] 실패=0` (`F1a, F1b, F1c, F2a, F2b, F3, F4, F5a, F5b, F5c, F5d` 전수 통과)
  - `--stress-test`: `TotalFailures=0 | ALL 6 SUITES PASSED`
    - Suite 1: `2433프레임(+실전3:0) | 좌표:100.0% | 층:10/10+Town | 팝업오탐:0 | 166.4s -> PASS`
    - Suite 2: `Test A/B/C/D/E/F 100% | 실전 장면 회귀 실패=0 -> PASS`
    - Suite 3: `합성 미지 팝업 12/12종 탐지 -> PASS`
    - Suite 4 (`SimWorld v2` 2,000층): `100시드 x 2회전 (2000층) | 빈방입장=200 | 회수호박=3920/3949 (99.27%) | 정적벽비빔=0 | 공력=2356 | 실패=0 -> PASS`
    - Suite 5: `실패=0 -> PASS`
    - Suite 6: `hunt추적=9개 | 스냅샷=500장 | 시연간선누락=0/817 | 벽겹침=0 | 팝업오탐=0 | 실패=0 -> PASS`
  - `--audit 2`: `analysis/phase2_hunt_audit.md` 생성 완료 (모든 `hunt_*` 영상·스냅샷 `coordMiss=0, unknownOverlayFP=0`, `hunt_20261129_133412` 포함).
  - `--probe-img 02-f7-loot.png`: `Map=흉가7굴(0.88), Coord=15,14, Drops=1(Jinhobak@16,15), UnknownOverlay=False`.
  - **실전 구분 안내**: 위 수치는 오프라인 시뮬레이션(2,000층 포함) 및 녹화 회귀 결과이며, 본 세션에서는 실제 게임 클라이언트에 연결한 실전 주행은 실행하지 않아 새 배포본의 실전 통과 여부는 미검증 상태입니다.
- **참고**: 라이브 사냥 실행 시에도 기존과 동일하게 `HyunggaHunt.lnk` (`bin\publish\HyunggaHunt-win-x64\HyunggaHunt.exe`)로 실행하면 최신 배포본이 구동됩니다.

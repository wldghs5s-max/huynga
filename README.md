# HyunggaHunt

Windows x64에서 실행하는 흉가 자동사냥 프로젝트입니다. 다른 PC에서는 저장소를 클론한 뒤 Windows용 .NET 10 SDK를 설치합니다.

```powershell
git clone https://github.com/wldghs5s-max/huynga.git
cd huynga
dotnet build .\HyunggaHunt.csproj -c Release
.\Publish-Portable.ps1 -DestinationDirectory .\bin\portable
.\bin\portable\HyunggaHunt.exe --verify-core
```

단일 실행 파일은 `bin\portable\HyunggaHunt.exe`에 생성됩니다. 실행하면 같은 위치의 `HyunggaHunt-logs`에 실행 정보와 테스트 자료가 저장됩니다.

- 사냥 실행 후 F11로 시작·일시정지하고 End로 종료합니다.
- `--hunt --dry-run`으로 키를 보내지 않고 판단 로그를 확인할 수 있습니다.
- `--audit entry`, `--audit followup`, `--audit farm`으로 오프라인 검증을 실행할 수 있습니다. 녹화 영상 검증에는 `--stress-test <세션 폴더>`를 사용합니다.
- 개인 녹화와 분석 자료는 로컬에 보관합니다. 선택 검사에 쓸 추가 참조 이미지는 `Verification\fixtures\local` 또는 환경 변수 `HYUNGGA_REFERENCE_DIR`에 지정한 폴더에 둡니다.

일반 실행은 텍스트 로그와 경보 스크린샷만 저장합니다. 사냥 영상과 상세 진단 기록이 필요하면 `--hunt --telemetry`, 수동 시연 녹화에는 `--record`를 사용하세요.

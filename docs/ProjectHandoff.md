# Awesome Wallpaper — 프로젝트 인수인계

이 문서는 다음 개발자나 AI 에이전트가 저장소의 현재 구조, Unity 배경화면 경로, 데스크톱 가림 최적화, 검증 경계를 빠르게 파악하도록 만든 안내서다. 구체적인 구현 사실은 코드와 아래 연결된 세부 문서를 함께 확인한다.

## 현재 상태와 검증 경계

- 제품 허브는 `DesktopHub/`의 C# WPF 앱이다. 주요 네이티브 셸 동작은 `DesktopShell/` 라이브러리에 있다.
- 이미지·슬라이드·동영상·Unity를 하나의 배경화면 라이브러리에서 관리하는 UI와 실행 경로가 연결되어 있다. Unity는 별도 Standalone Player 프로세스다.
- 바탕화면 아이콘/그룹 오버레이는 Explorer의 아이콘 보기와 별도 HWND 기반으로 관리한다. 셸 통합과 아이콘 복구는 `DesktopShell/`을 확인한다.
- Unity 직접 부모 연결은 별도 `UnityDesktopLayerTest/`에서 검증한 접근을 제품 렌더러에 적용했다. Unity `-parentHWND` direct 경로를 현재 기본 경로로 사용한다. `delayed` + 사후 `SetParent`는 이 PC에서 렌더링 실패를 기록했다.
- 사용자가 확인한 성공과 코드 빌드는 구분한다. 다른 Windows 빌드, GPU, 다중 모니터 환경의 호환성을 보장하지 않는다. 실제 사용자 검증 결과는 `docs/UnityResults.md`, `docs/Results.md` 및 이후 테스트 기록을 기준으로 갱신한다.
- 데스크톱 가림 최적화는 구현되어 있으나, 가림 감지가 기하학적 추정이므로 완전한 픽셀 단위 판정으로 표현하지 않는다. 자세한 한계와 대안은 [UnityOcclusionPolicies.md](UnityOcclusionPolicies.md)를 읽는다.

## 저장소 구조

| 경로 | 구분 | 역할 |
|---|---|---|
| `DesktopHub/` | 실사용 제품 | WPF 허브 UI, 배경화면 선택/실행, 설정·저장, 트레이와 자동 시작, Unity 브리지·가림 모니터링 |
| `DesktopHub/Services/` | 실사용 제품 서비스 | `DesktopWallpaperRenderer`, `DesktopWallpaperApi`, `DesktopOcclusionDetector`, `UnityDesktop*PipeServer`, `Windows*` 상태·미디어·오디오 서비스 |
| `DesktopShell/` | 제품 공용 모듈 | 네이티브 바탕화면 오버레이, 아이콘/그룹 입력·메뉴 및 복구 로직. Hub와 테스트가 공유하는 셸 경계 |
| `DesktopLayerTest/` | 기술 검증 | WorkerW, Progman direct, top-level Z-order 및 WPF/Win32/GDI 배치·렌더러 비교 |
| `UnityDesktopLayerTest/` | 기술 검증 | Unity Player HWND 부모 연결, 별도 프로세스 수명/크기·셸 복구 진단 |
| `UnityDesktopLayerTest/UnityDesktopInputBridge/com.awesomewallpaper.desktop-input/` | 재사용 모듈 및 테스트 | Unity UPM 로컬 패키지: 입력·시스템/미디어 상태 수신과 가림 프레임 제한기 |
| `UnityDesktopLayerTest/UnitySample/` | 샘플 소스 | 회전 큐브와 브리지 검증용 Unity 프로젝트. authored `Assets`, `Packages`, `ProjectSettings`는 소스이며 생성 캐시/빌드는 제외 |
| `UnityDesktopLayerTest/UnityBuild/` | 생성 산출물 | 테스트용 Standalone Player. 실행 검증은 가능하지만 일반적으로 저장소에 커밋하지 않음 |
| `IconGroupingTest/` | 기술 검증 | 아이콘/그룹 상호작용 및 Shell 메뉴 별도 실험 |
| `artifacts/` | 배포 산출물 | portable 빌드·ZIP 등 재생성 가능한 배포 결과 |
| `docs/` | 문서 | 제품 인수인계와 개별 기술 실험 결과·사용 가이드 |

실사용 제품 경로를 바꿀 때는 별도 테스트 하네스에서 얻은 가정을 제품 코드에 그대로 복사하기보다, 제품 경로에서 회귀 여부를 다시 확인한다. 테스트 프로젝트 결과가 제품에서 재현되었다고 자동으로 간주하지 않는다.

## Unity 배경화면 아키텍처

### 프로세스와 HWND 배치

1. Hub의 `DesktopWallpaperRenderer`가 Progman과 `SHELLDLL_DefView`를 찾는다.
2. 렌더링 호스트 HWND를 만들고 기존 RaisedDesktopLayer 순서로 셸에 배치한다.
3. Unity Player를 별도 프로세스로 실행하고 `-parentHWND <host HWND>` 및 창 모드/해상도 인수를 전달한다.
4. Unity 자식 HWND의 크기를 호스트에 맞추고, 종료·Explorer 재시작·디스플레이 변경 경로를 관리한다.
5. WPF 동영상은 별도의 자식 `HwndSource`/`MediaElement`로 표시한다. 이미지와 이미지 슬라이드는 `IDesktopWallpaper` 기반 설정 경로를 사용한다.

Unity 공식 문서의 Windows 인수는 [Unity Standalone Player command-line arguments](https://docs.unity3d.com/6000.0/Documentation/Manual/PlayerCommandLineArguments.html)이다. Unity 6000 문서는 `-parentHWND <HWND> delayed` 형식을 명시하며, `delayed` 모드에서 숨김 실행과 사후 연결 절차를 설명한다. 이 저장소의 기본 경로는 `delayed` 없이 실행하는 direct 조합으로, 현재 사용자 PC에서 실제 표시가 확인된 경험적 선택이다. 이를 Unity가 보장하는 공식 embedding 계약으로 과장하지 않는다. API 호출 반환값만으로 렌더링 성공이라고 판정하지 말고 실제 화면 출력·애니메이션·아이콘 입력·일반 창 Z-order를 확인한다.

Unity UPM 패키지 소스 변경은 이미 빌드된 Standalone Player에 자동 반영되지 않는다. `UnityDesktopLayerTest/UnityBuild/`는 무시되는 생성 산출물이므로, 브리지나 프레임 제한 코드를 바꾼 뒤에는 Unity Editor에서 Windows x64 Player를 다시 빌드해야 한다. `docs/UnityResults.md`에는 2026-12-06에 Hub의 `desktop_occluded=true`와 Unity CPU 19–23%가 함께 관측됐지만 사용한 Player가 현재 제한기 소스보다 이전 빌드였던 사례가 기록되어 있다.

### 라이브러리와 API 목록

| 기술 | 사용 위치/용도 | 주의점 |
|---|---|---|
| .NET 10 Windows Desktop, WPF | Hub UI, 서비스 오케스트레이션, 동영상의 WPF `MediaElement` 렌더링 | `DesktopHub/DesktopHub.csproj`는 x64, `net10.0-windows10.0.17763.0`을 대상으로 한다. 실제 미디어 코덱 지원은 Windows 환경에 따름 |
| Win32 User32 (`FindWindow`, `FindWindowEx`, `EnumWindows`, `EnumChildWindows`, `CreateWindowEx`, `SetParent`, `SetWindowPos`, `Get/SetWindowLongPtr`, `ShowWindow`) | 셸 계층 탐색, HWND 생성/부모 지정/크기·Z-order 설정, Unity HWND 관리 | Progman/WorkerW 계층은 공개된 안정적 임베딩 계약이 아니다. `SetParent` 성공과 실제 프레임 출력은 따로 검증한다. 스타일 전환, 좌표 공간, DPI context를 함께 관리한다. [SetParent](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setparent) |
| Unity Windows Standalone Player | 사용자 제작 Unity 콘텐츠를 독립 EXE로 호스팅 | EXE 외에 `<name>_Data`, `UnityPlayer.dll` 등 Player 전체 구성이 필요하다. Editor 프로젝트를 `dotnet build`하지 않는다. Windows x64 Player는 Unity Editor/Build Profiles에서 생성한다. |
| Unity Input System (`com.unity.inputsystem`; 로컬 UPM 패키지에서 최소 1.7.0 지정, 샘플 프로젝트는 1.19.0) | 허브가 보낸 마우스 상태를 `InputSystem.QueueStateEvent`로 Unity 입력 장치에 전달 | Player에 패키지를 포함해 재빌드해야 한다. Unity가 원래 OS 포커스를 얻지 않는 데스크톱 구조이므로 직접 마우스 입력만 기대하지 않는다. Hub hit test와 입력 우선순위가 기준이다. |
| Named pipes (`System.IO.Pipes` / Unity .NET pipe client) | Hub↔Unity 분리 프로세스 통신. 입력과 시스템/미디어 상태는 별도 파이프 | 환경 변수 `AWESOMEWALLPAPER_UNITY_INPUT_PIPE`, `AWESOMEWALLPAPER_UNITY_STATE_PIPE`로 세션별 파이프 이름 전달. 사용자 범위 접근 제어, 종료 시 버튼 해제/연결 정리를 유지한다. 입력 프로토콜은 `docs/UnityInputBridge.md` 참고. |
| Unity `Application.targetFrameRate`, `QualitySettings.vSyncCount` | 현재 가림 정책: Unity의 업데이트/렌더링 목표 프레임을 낮추는 전체 프레임 제한 | 가림 동안 기본 1 FPS, 상태가 보임으로 돌아오면 이전 값을 복구한다. 프로젝트 자체의 프레임 설정과 소유권 충돌에 유의한다. 구현은 로컬 UPM의 `DesktopHubOcclusionFrameLimiter.cs`. |
| Unity `OnDemandRendering.renderFrameInterval` | 향후 대안: 업데이트는 유지하면서 렌더링 빈도만 줄이는 실험 후보 | 현재 제품 경로에서 선택 가능한 정책으로 구현/검증된 것은 아니다. [Unity API 문서](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Rendering.OnDemandRendering-renderFrameInterval.html)에서 대상 Unity 버전 지원을 확인하고 성능을 비교한다. |
| Windows `IDesktopWallpaper` COM | 이미지 파일 설정, Windows 배경화면 위치/색상, 슬라이드쇼, 모니터 정보 등 | 임의의 프로그램 HWND나 Unity 렌더 표면을 데스크톱에 삽입하는 API가 아니다. [인터페이스 범위](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-idesktopwallpaper), [SetWallpaper](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-idesktopwallpaper-setwallpaper) |
| Windows GSMTC (`GlobalSystemMediaTransportControlsSessionManager`) | Hub가 Windows에 게시된 현재 미디어 세션의 메타데이터/재생 상태/썸네일을 읽음 | 앱이 시스템 미디어 세션을 게시하지 않으면 정보가 없을 수 있다. 임의의 브라우저 탭·YouTube 세션이 항상 제공된다고 가정하지 않는다. [Microsoft API](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager) |
| NAudio.Wasapi 3.3.0 | Windows shared output loopback을 읽어 RMS 및 주파수 밴드 값 계산 | Hub는 원시 오디오를 저장/전송하지 않고 집계값만 브리지로 보낸다. 옵트인과 오디오 장치 오류를 다룬다. [NuGet 패키지](https://www.nuget.org/packages/NAudio.Wasapi/3.3.0) |
| Win32 system APIs (`GetSystemTimes`, `GlobalMemoryStatusEx`, `GetSystemPowerStatus`, monitor/DPI APIs) | Hub의 PC 상태 스냅샷 | 캡처 간 차분으로 CPU를 계산하므로 첫 샘플은 비어 있을 수 있다. 모니터 정보는 현재 구현이 내보내는 필드와 실제 다중 모니터 테스트를 구분한다. |

## 바탕화면 가림 감지 및 Unity 연산 감소

Hub의 `DesktopOcclusionDetector`는 대략 1초마다 Progman 위쪽의 최상위 Z-order 창들과 모니터별 작업 영역을 조사한다. 데스크톱 뒤쪽 Z-order 창은 가림 계산에서 제외한다. 최소화·숨김·DWM cloaked 창, 셸 창, Hub/Unity 자체 창, `WS_EX_TRANSPARENT`, 투명/알파 layered 창 등을 제외하고, 남은 사각형의 합집합이 모든 모니터 작업 영역을 덮는다고 계산될 때 `desktopOccluded=true`를 Unity 상태 파이프로 전송한다. 한 모니터라도 덮이지 않거나 Progman 경계를 찾지 못하면 visible 상태를 보낸다.

창의 경계 사각형 기반 판정이다. 창 내부의 픽셀 투명도, 비디오 구멍, region, 항상 위 창과 DWM 합성의 실제 최종 가림을 완전히 분석하지 않는다. 따라서 창이 일부 영역만 차지하거나 투명·복합 콘텐츠를 포함하는 경우 오탐/누락이 가능하다. 현재 판정은 성능 최적화 힌트이지 화면 내용의 보안/가시성 판정이 아니다. 모니터 작업 영역 기준이라 작업 표시줄 부분은 배경화면 면적으로 요구하지 않는다.

기본 동작은 Unity 상태 수신기와 `DesktopHubOcclusionFrameLimiter`다. 가림 상태에서 vSync를 끄고 `Application.targetFrameRate`를 기본 1 FPS로 제한해 Unity Player loop/렌더링 빈도를 함께 낮춘다. 보임 상태 또는 컴포넌트 비활성 시 적용 직전 저장한 목표 FPS와 vSync 값을 복원한다. 씬 업데이트가 계속 필요한 상호작용에는 편리하지만, 시뮬레이션·애니메이션·시간 민감 처리도 느려질 수 있다. Unity 장면 메모리는 자동 해제되지 않으며 CPU/GPU 감소가 메모리 감소를 뜻하지 않는다.

다른 후보는 `OnDemandRendering.renderFrameInterval`로 렌더링만 건너뛰는 방식이다. 이 방식은 프레임 루프/게임 로직을 전체 프레임 제한과 똑같이 줄이지 않으므로 애니메이션 상태를 계속 진행시키는 장점이 있을 수 있지만 CPU 감소폭은 별도 측정해야 한다. 현재는 정책 선택 UI나 제품 동작으로 구현된 것이 아니며, 장면의 로직/물리/코루틴은 각자 별도 pause/throttle 정책이 필요할 수 있다. 전체 정책 비교와 사용자가 제공한 CSV 관찰은 [UnityOcclusionPolicies.md](UnityOcclusionPolicies.md)와 [UnityResults.md](UnityResults.md)에 있다.

성능 로그는 `%LOCALAPPDATA%\AwesomeWallpaper\Logs\unity-occlusion-resources-*.csv` 아래에 저장된다. 현재 CSV는 Unity 프로세스 CPU, working set, private memory를 시간에 따라 기록한다. CPU 값은 가림 전후의 안정 구간을 비교하고, 전환 순간 스파이크는 분리해서 읽는다. 메모리 변화는 가림 감지 자체의 효과라고 단정하지 않는다.

## GitHub에 포함할 것과 제외할 것

저장소에는 제품/재사용 소스, 솔루션 및 프로젝트 파일, authored Unity `Assets/`, `Packages/`, `ProjectSettings/`, UPM 브리지 코드와 `.meta`, 재현 가능한 문서·테스트 절차를 포함한다. Unity 프로젝트는 소스 구조가 없으면 다른 에이전트가 브리지를 다시 빌드하거나 내용을 확인하기 어렵다.

`.gitignore`는 재생성 가능한 결과와 개인 환경 정보를 제외한다.

- .NET `bin/`, `obj/`, 테스트 결과, VS 사용자 파일
- Unity `Library/`, `Temp/`, `Obj/`, `Logs/`, `UserSettings/`, `Build/`, `Builds/`, 자동 생성된 Unity `.csproj`/`.sln`/`.slnx`
- `UnityDesktopLayerTest/UnityBuild/` Player 묶음 및 `artifacts/`의 portable 출력/ZIP
- 런타임 `.log`, `.jsonl` 진단 기록 및 사용자별 `%LOCALAPPDATA%` 설정/로그
- 로컬 VS Code 편집 설정, `DesktopHub/README.md`, 오래된 개인 인수인계 메모 `docs/CoreTechnologyHandoff.md`는 로컬 전용으로 유지. GitHub에는 이 문서(`ProjectHandoff.md`)를 현재 안내서로 포함한다.

Unity 소스 프로젝트의 큰 원본 미디어/에셋을 커밋할지는 용량과 재배포 라이선스를 확인한 뒤 결정한다. Player 바이너리와 Unity 캐시는 소스 커밋에 넣지 않는다. 진단 JSONL을 회귀 fixture로 의도적으로 추가하는 경우에는 개인 경로/민감 데이터를 제거하고 범위 지정으로 추적한다.

## 권장 문서 탐색 순서

1. 이 문서로 구조와 검증 경계를 확인한다.
2. [UnityBridge.md](UnityBridge.md): Unity가 받을 수 있는 시스템/미디어/오디오/가림 상태와 C# API.
3. [UnityInputBridge.md](UnityInputBridge.md), [UnityInputRoutingDecision.md](UnityInputRoutingDecision.md): 입력 파이프, 우선순위, 재사용 방법.
4. [UnityOcclusionPolicies.md](UnityOcclusionPolicies.md): 가림 판정과 계산량 정책 비교.
5. [UnityResults.md](UnityResults.md), [UnityTestRunbook.md](UnityTestRunbook.md): Unity 레이어 테스트 환경·실측·미검증 항목.
6. [WallpaperIntegration.md](WallpaperIntegration.md), [DesktopHubRuntime.md](DesktopHubRuntime.md): 배경 라이브러리와 제품 동작.
7. [Results.md](Results.md), [Research.md](Research.md): 원래 배치 기술 조사 및 렌더러 비교.
8. 아이콘 작업 시 [IconGroupingResults.md](IconGroupingResults.md), [IconGroupingUserGuide.md](IconGroupingUserGuide.md).

테스트를 수행하지 않은 항목은 성공으로 바꾸지 않는다. 다음 AI는 먼저 `git status`, 대상 코드, 이 인수인계와 연결된 결과 문서를 읽고, 필요하면 실제 Windows 환경에서 사용자가 실행할 단계와 코드 변경을 분리해 제안한다.

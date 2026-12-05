# DesktopHub 배경화면 통합

## 기능

배경화면 페이지에는 `＋ 배경 추가` 메뉴 하나만 두며, 이미지 파일·이미지 슬라이드쇼·동영상·Unity 실행 파일을 메뉴에서 고른다. 라이브러리 항목은 `%LOCALAPPDATA%\AwesomeWallPaper\wallpapers.json`에 저장된다. 원본 파일은 복사·이동·삭제하지 않고 경로만 기록한다.

| 형식 | 구현 방식 | 상태 |
| --- | --- | --- |
| 이미지 | Windows `IDesktopWallpaper::SetWallpaper`, 전체 모니터 | 코드 연결, 사용자 화면 확인 필요 |
| 이미지 슬라이드쇼 | 파일 선택 대화상자에서 이미지 복수 선택, Windows 배경 API로 순환 | 코드 연결, 사용자 화면 확인 필요 |
| 동영상 | WPF `MediaElement`를 RaisedDesktopLayer HWND의 자식으로 생성, 음소거·반복 | 코드 연결, 코덱/실제 레이어 출력 확인 필요 |
| Unity | 별도 프로세스 시작, `-parentHWND`로 RaisedDesktopLayer HWND 전달 | 기존 검증 경로 연결, DesktopHub에서 실제 화면 확인 필요 |

슬라이드쇼는 최소 2장의 이미지를 선택한다. 간격은 1분, 5분, 10분, 30분, 1시간이며 DesktopHub가 실행 중일 때만 순환한다. 동영상과 Unity는 배경화면 중지 버튼, 앱 종료, Explorer 재시작 복구 흐름에 연결되어 있다. Unity 프로세스가 120초 안에 창을 만들지 않으면 시작 실패 처리한다. 중지할 때는 정상 종료를 요청하고 1.5초 안에 끝나지 않으면 프로세스 트리를 종료한다.

## 수동 검증 순서

1. `dotnet run --project .\DesktopHub\DesktopHub.csproj`로 허브를 실행하고 배경화면 페이지를 연다.
2. `＋ 배경 추가` 메뉴가 한 곳에 있고 네 종류가 표시되는지 확인한다.
3. 이미지 슬라이드쇼를 선택해 이미지 파일 여러 장을 한 번에 선택하고, 목록에 등록되는지 확인한다. 폴더 선택 창은 사용하지 않는다.
4. 단일 이미지를 선택해 적용한다. 바탕화면에서 이미지, 아이콘 입력, 우클릭 메뉴, 일반 프로그램 창의 가림이 정상인지 확인한다.
5. 슬라이드쇼 간격을 1분으로 설정하고 적용한다. 최소 2분 동안 이미지가 순환하는지 확인하고 중지한다.
6. H.264 MP4 등 Windows에서 재생되는 동영상을 추가하고 시작한다. 실제 움직임, 검은 화면/크롭, 아이콘 클릭·드래그, 우클릭, 일반 창이 가리는지 확인한다. 영상 디코딩은 설치된 Windows 코덱에 좌우된다.
7. Unity Standalone EXE를 추가하고 시작한다. 큐브가 움직이는지, 바탕화면 입력이 가능한지, 일반 창과 Win+D가 정상인지 확인한다.
8. 동영상과 Unity 각각에서 배경화면 중지, 앱 종료, Explorer 재시작, 해상도 변경을 확인한다. Explorer 복구 후 배경이 재실행되는지 확인한다.

실행 로그나 화면 확인 전까지 위 동작은 코드 연결 상태로만 취급하고 호환성 성공으로 기록하지 않는다. 특히 WPF MediaElement 렌더링과 Unity Player의 HWND 연결·프로세스 종료는 DesktopHub 자체에서 아직 사용자 PC 시각 검증이 필요하다.

## 참고 API

- Microsoft Learn, [IDesktopWallpaper](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-idesktopwallpaper): Windows 데스크톱 이미지·슬라이드쇼 관리.
- Microsoft Learn, [IDesktopWallpaper::SetWallpaper](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-idesktopwallpaper-setwallpaper): 이미지 경로 적용. `monitorID`를 NULL로 설정하면 모든 모니터를 대상으로 한다.
- Unity Player Windows `-parentHWND` 호스트는 기존 `UnityDesktopLayerTest`에서 성공한 직접 연결 동작을 DesktopHub 전용 서비스로 옮겼다. 기존 테스트 프로그램 코드는 수정하지 않았다.

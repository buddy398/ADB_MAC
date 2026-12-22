# ADB Deck (macOS)

Android 장비의 ADB 연결·미러링·명령 전송을 관리하는 프로그램의 macOS 판.
Windows 전용 WPF 판(`D:\02_Source\ADB`)과 같은 기능을 Avalonia 로 옮긴 것이고,
같은 소스가 Windows 에서도 실행된다 (화면 확인용).

## 빌드

```powershell
# Windows 에서 실행해 보기
dotnet run -c Debug

# macOS 배포 파일 만들기 (Apple Silicon + Intel)
pwsh .\build-mac.ps1

# 명령어 메뉴를 뺀 배포판
pwsh .\build-mac.ps1 -Edition Distribution
```

결과는 `dist\ADB-Deck-<버전>-arm64.tar.gz` (Apple Silicon), `-x64.tar.gz` (Intel).
.NET 런타임을 함께 담아서 Mac 에 .NET 을 따로 설치할 필요가 없다.

## Mac 에 설치

1. tar.gz 를 **Mac 에서** 푼다. Windows 에서 풀어서 옮기면 실행 권한이 사라진다.
2. 터미널에서 푼 폴더로 가서 `bash install.command`
3. 도구 설치: `brew install android-platform-tools scrcpy`

## WPF 판과 다른 점

| 항목 | Windows (WPF 판) | 이 프로젝트 |
|---|---|---|
| "내 PC" 명령 | PowerShell | macOS 는 zsh ("내 Mac"), Windows 는 PowerShell |
| 관리자 실행 | 별도 PowerShell 창 | macOS 는 암호 창을 거쳐 결과를 출력 창에 표시 |
| 셸 열기 | cmd | macOS 는 터미널 앱 |
| PC 쪽 경로 | `%USERPROFILE%` | `{home}` (양쪽에서 동작) |
| 도구 찾기 | PATH, winget | PATH, Homebrew, Android Studio SDK |
| 출력 창 | 글자 단위 선택 | 줄 단위 선택 (대량 출력에 가볍다) |
| 아이콘 | Segoe 글꼴 아이콘 | Material 아이콘 (양쪽에서 같은 모양) |

## 구조

- `Services/Platform.cs` — 운영체제마다 다른 동작 (셸, 터미널, 폴더 열기)
- `Services/ToolLocator.cs` — adb / scrcpy 위치 찾기
- `ViewModels/BuiltinCommands.cs` — 내장 명령 목록 (`MacCommands` / `WindowsCommands`)
- `Dev/SmokeCapture.cs` — Debug 전용. `--shot 폴더` 로 화면을 PNG 로 저장
- 환경 변수 `ADBDECK_DATA_DIR` — 데이터 폴더를 바꿔서 실행 (테스트용)

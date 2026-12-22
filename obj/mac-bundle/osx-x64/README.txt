ADB Deck (macOS)
================

설치
----
1. 이 압축 파일을 Mac 에서 풉니다 (더블 클릭 또는 tar -xzf 파일이름).
   Windows 에서 풀어서 옮기면 실행 권한이 사라져 앱이 뜨지 않습니다.
2. 터미널에서 압축을 푼 폴더로 가서 실행합니다:

       bash install.command

   격리 표시 제거 → 임시 서명 → 응용 프로그램 폴더로 복사 → 실행까지 합니다.

필요한 도구
-----------
    brew install android-platform-tools scrcpy

Homebrew 로 설치하면 앱이 자동으로 찾습니다. 다른 위치에 있으면 앱의 설정에서 경로를 지정합니다.

처음 실행할 때 macOS 가 물어보는 것
--------------------------------
- 로컬 네트워크 접근: 스캔과 ADB 연결에 필요합니다. 허용합니다.
- 터미널 제어: 장비 카드의 "셸 열기"를 처음 쓸 때 묻습니다.
- 관리자 암호: "내 Mac" 섹션의 관리자 명령(보조 IP 추가 등)을 실행할 때만 묻습니다.

데이터 위치
-----------
    ~/Library/Application Support/AdbDeck/data.json

맞는 파일 고르기
---------------
- arm64 : Apple Silicon (M1 이후)
- x64   : Intel Mac
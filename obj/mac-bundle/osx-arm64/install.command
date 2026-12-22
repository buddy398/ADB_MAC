#!/bin/bash
# ADB Deck 을 응용 프로그램 폴더에 설치하고 실행한다.
# 서명하지 않은 앱이라 macOS 가 막으므로, 격리 표시를 지우고 이 Mac 에서 임시 서명을 한다.
cd "$(dirname "$0")" || exit 1
APP="ADB Deck.app"

if [ ! -d "$APP" ]; then
    echo "이 스크립트와 같은 폴더에 '$APP' 이 없습니다."
    exit 1
fi

echo "1/3 격리 표시를 지웁니다"
xattr -cr "$APP"

echo "2/3 이 Mac 에서 서명합니다"
if ! codesign --force --deep --sign - "$APP"; then
    echo "서명에 실패했습니다. Xcode 명령줄 도구가 필요할 수 있습니다: xcode-select --install"
    exit 1
fi

echo "3/3 응용 프로그램 폴더에 복사합니다"
rm -rf "/Applications/$APP"
if ! cp -R "$APP" /Applications/; then
    echo "복사에 실패했습니다. 이 폴더에서 바로 실행합니다."
    open "$APP"
    exit 0
fi

open "/Applications/$APP"
echo "완료. 다음부터는 응용 프로그램 폴더의 ADB Deck 을 실행하면 됩니다."
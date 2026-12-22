<#
  macOS 용 배포 파일을 만든다 (Windows 에서 실행).

    pwsh .\build-mac.ps1                       # Apple Silicon(arm64) + Intel(x64)
    pwsh .\build-mac.ps1 -Runtimes osx-arm64   # 한 가지만
    pwsh .\build-mac.ps1 -Edition Distribution # 명령어 메뉴를 뺀 배포판

  결과: dist\ADB-Deck-<버전>-<arm64|x64>.tar.gz
        안에 "ADB Deck.app", install.command, README.txt 가 들어 있다.

  tar.gz 로 묶는 이유: macOS 는 실행 파일에 실행 권한이 있어야 하는데 Windows 파일 시스템에는
  그 정보가 없다. zip 이나 폴더 복사로 옮기면 권한이 빠져서 앱이 뜨지 않으므로,
  권한을 직접 적어 넣은 tar 를 만든다.
#>
param(
    [string[]]$Runtimes = @('osx-arm64', 'osx-x64'),
    [string]$Edition = ''
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$appName = 'ADB Deck.app'
$utf8 = New-Object System.Text.UTF8Encoding $false

$version = ([xml](Get-Content (Join-Path $root 'AdbDeck.csproj') -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { $version = '1.0.0' }

# macOS 는 줄바꿈이 LF 여야 스크립트가 실행된다.
function Write-Unix([string]$path, [string]$text) {
    [IO.File]::WriteAllText($path, $text.Replace("`r`n", "`n"), $utf8)
}

$infoPlist = @"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>ADB Deck</string>
    <key>CFBundleDisplayName</key><string>ADB Deck</string>
    <key>CFBundleIdentifier</key><string>com.adbdeck.app</string>
    <key>CFBundleExecutable</key><string>AdbDeck</string>
    <key>CFBundleIconFile</key><string>app.icns</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>$version</string>
    <key>CFBundleVersion</key><string>$version</string>
    <key>LSMinimumSystemVersion</key><string>12.0</string>
    <key>LSApplicationCategoryType</key><string>public.app-category.developer-tools</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>NSPrincipalClass</key><string>NSApplication</string>
    <key>NSAppleEventsUsageDescription</key><string>터미널에서 adb shell 을 열 때 사용합니다.</string>
    <key>NSLocalNetworkUsageDescription</key><string>같은 네트워크의 Android 장비를 찾고 ADB 로 연결합니다.</string>
</dict>
</plist>
"@

$installScript = @'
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
'@

$readme = @'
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
'@

New-Item -ItemType Directory -Force $dist | Out-Null

foreach ($rid in $Runtimes) {
    $arch = $rid -replace '^osx-', ''
    Write-Host "=== $rid 게시 ===" -ForegroundColor Cyan

    $publish = Join-Path $root "obj\mac-publish\$rid"
    $stage = Join-Path $root "obj\mac-bundle\$rid"
    foreach ($dir in $publish, $stage) { if (Test-Path $dir) { Remove-Item $dir -Recurse -Force } }

    $publishArgs = @('publish', (Join-Path $root 'AdbDeck.csproj'), '-c', 'Release', '-r', $rid, '--self-contained', 'true',
        '-p:DebugType=none', '-p:PublishSingleFile=false', '-o', $publish, '--nologo', '-v', 'q')
    if ($Edition) { $publishArgs += "-p:Edition=$Edition" }
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 실패 ($rid)" }

    # .app 묶음: Contents/MacOS 에 실행 파일, Contents/Resources 에 아이콘
    $app = Join-Path $stage $appName
    $macOs = Join-Path $app 'Contents\MacOS'
    $resources = Join-Path $app 'Contents\Resources'
    New-Item -ItemType Directory -Force $macOs, $resources | Out-Null
    Copy-Item (Join-Path $publish '*') $macOs -Recurse -Force
    Copy-Item (Join-Path $root 'Assets\app.icns') (Join-Path $resources 'app.icns') -Force
    Write-Unix (Join-Path $app 'Contents\Info.plist') $infoPlist
    Write-Unix (Join-Path $stage 'install.command') $installScript
    Write-Unix (Join-Path $stage 'README.txt') $readme

    # tar.gz: 실행 파일과 스크립트에는 755, 나머지 파일은 644 를 적어 넣는다.
    $suffix = if ($Edition) { "-$($Edition.ToLower())" } else { '' }
    $archive = Join-Path $dist "ADB-Deck-$version-$arch$suffix.tar.gz"
    if (Test-Path $archive) { Remove-Item $archive -Force }

    $fileStream = [IO.File]::Create($archive)
    $gzip = [IO.Compression.GZipStream]::new($fileStream, [IO.Compression.CompressionLevel]::Optimal)
    $tar = [System.Formats.Tar.TarWriter]::new($gzip, [System.Formats.Tar.TarEntryFormat]::Pax, $false)
    try {
        $mode755 = [IO.UnixFileMode]493   # rwxr-xr-x
        $mode644 = [IO.UnixFileMode]420   # rw-r--r--
        $executables = 0

        foreach ($dir in Get-ChildItem $stage -Recurse -Directory | Sort-Object FullName) {
            $name = $dir.FullName.Substring($stage.Length + 1).Replace('\', '/') + '/'
            $entry = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::Directory, $name)
            $entry.Mode = $mode755
            $tar.WriteEntry($entry)
        }
        foreach ($file in Get-ChildItem $stage -Recurse -File | Sort-Object FullName) {
            $name = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
            # 실행 권한이 필요한 것: 앱 실행 파일, 네이티브 라이브러리, 설치 스크립트
            $isExecutable = $file.Name -in 'AdbDeck', 'createdump', 'install.command' -or $file.Extension -eq '.dylib'
            if ($isExecutable) { $executables++ }

            $entry = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile, $name)
            $entry.Mode = if ($isExecutable) { $mode755 } else { $mode644 }
            $data = [IO.File]::OpenRead($file.FullName)
            try {
                $entry.DataStream = $data
                $tar.WriteEntry($entry)
            }
            finally { $data.Dispose() }
        }
    }
    finally {
        $tar.Dispose(); $gzip.Dispose(); $fileStream.Dispose()
    }

    $sizeMb = [math]::Round((Get-Item $archive).Length / 1MB, 1)
    Write-Host "  -> $archive ($sizeMb MB, 실행 권한 $executables 개)" -ForegroundColor Green
}

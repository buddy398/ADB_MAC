using System.Diagnostics;

namespace AdbDeck.Services;

/// <summary>운영체제마다 다른 부분(실행 파일 이름, 터미널, 폴더 열기, 셸)을 한곳에 모은다.</summary>
public static class Platform
{
    public static bool IsWindows => OperatingSystem.IsWindows();
    public static bool IsMac => OperatingSystem.IsMacOS();

    /// <summary>화면 문구에 쓰는 이 컴퓨터의 이름.</summary>
    public static string ComputerName => IsMac ? "Mac" : "PC";

    /// <summary>"내 PC" 명령을 실행하는 셸.</summary>
    public static string ShellName => IsWindows ? "PowerShell" : IsMac ? "zsh" : "sh";

    public static string HomeFolder => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>adb → Windows 에서는 adb.exe.</summary>
    public static string Executable(string name) => IsWindows ? name + ".exe" : name;

    public static void OpenFolder(string path)
    {
        var opener = IsWindows ? "explorer.exe" : IsMac ? "open" : "xdg-open";
        Process.Start(new ProcessStartInfo(opener) { ArgumentList = { path }, UseShellExecute = false });
    }

    /// <summary>새 터미널 창에서 해당 장비의 adb shell 을 연다.</summary>
    public static void OpenAdbShell(string adbPath, string serial)
    {
        if (IsWindows)
        {
            Process.Start(new ProcessStartInfo("cmd.exe")
            {
                Arguments = $"/k \"\"{adbPath}\" -s {serial} shell\"",
                UseShellExecute = true,
            });
            return;
        }

        string command = $"{ShellQuote(adbPath)} -s {ShellQuote(serial)} shell";
        if (IsMac)
        {
            // 터미널 앱에 명령을 넘긴다. 처음 실행할 때 macOS 가 "터미널 제어" 권한을 물어본다.
            Process.Start(new ProcessStartInfo("osascript")
            {
                ArgumentList =
                {
                    "-e", "tell application \"Terminal\" to activate",
                    "-e", $"tell application \"Terminal\" to do script \"{AppleScriptEscape(command)}\"",
                },
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            return;
        }

        Process.Start(new ProcessStartInfo("x-terminal-emulator")
        {
            ArgumentList = { "-e", "sh", "-c", command },
            UseShellExecute = false,
        });
    }

    /// <summary>
    /// "내 PC" 명령을 실행할 프로그램과 인자. Windows 는 PowerShell, 그 밖은 로그인 셸.
    /// </summary>
    /// <param name="elevated">macOS: 관리자 암호를 묻는 창을 거쳐 root 로 실행한다.</param>
    public static (string Exe, List<string> Args) ShellCommand(string script, bool elevated)
    {
        if (IsWindows)
        {
            // 출력을 UTF-8 로 맞추고 진행률 표시를 끈 뒤 실행한다. 따옴표 걱정이 없도록 Base64 로 넘긴다.
            const string prelude = "$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[System.Text.Encoding]::UTF8;\n";
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(prelude + script));
            return ("powershell.exe", new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded });
        }

        if (IsMac && elevated)
        {
            return ("osascript", new List<string>
            {
                "-e", $"do shell script \"{AppleScriptEscape(script)}\" with administrator privileges",
            });
        }

        // -l: 로그인 셸로 띄워야 Homebrew 경로 등 사용자의 PATH 가 잡힌다.
        return (IsMac ? "/bin/zsh" : "/bin/sh", new List<string> { IsMac ? "-lc" : "-c", script });
    }

    /// <summary>Windows 에서 관리자 권한 PowerShell 창을 띄워 실행한다 (결과는 그 창에 남는다).</summary>
    public static void RunElevatedWindows(string script)
    {
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        Process.Start(new ProcessStartInfo("powershell.exe")
        {
            Arguments = "-NoProfile -NoExit -EncodedCommand " + encoded,
            UseShellExecute = true,
            Verb = "runas",
        });
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static string AppleScriptEscape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}

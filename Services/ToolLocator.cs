namespace AdbDeck.Services;

/// <summary>adb / scrcpy 실행 파일 위치를 찾는다. 설정값이 있으면 그것을 우선한다.</summary>
public static class ToolLocator
{
    public static string? FindAdb(string? configured)
    {
        var exe = Platform.Executable("adb");
        if (TryFile(configured, exe) is { } fromSetting) return fromSetting;
        if (FindOnPath(exe) is { } onPath) return onPath;

        var home = Platform.HomeFolder;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string?>
        {
            Combine(Environment.GetEnvironmentVariable("ANDROID_HOME"), "platform-tools", exe),
            Combine(Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"), "platform-tools", exe),
        };
        if (Platform.IsWindows)
        {
            candidates.Add(Combine(local, "Android", "Sdk", "platform-tools", exe));
            candidates.Add(@"C:\Android\Sdk\platform-tools\adb.exe");
            candidates.Add(@"C:\platform-tools\adb.exe");
        }
        else
        {
            // Finder 에서 실행한 앱은 셸의 PATH 를 물려받지 못하므로 Homebrew 와 SDK 위치를 직접 본다.
            candidates.Add("/opt/homebrew/bin/adb");                                   // Apple Silicon Homebrew
            candidates.Add("/usr/local/bin/adb");                                      // Intel Homebrew
            candidates.Add(Combine(home, "Library", "Android", "sdk", "platform-tools", exe)); // Android Studio (macOS)
            candidates.Add(Combine(home, "Android", "Sdk", "platform-tools", exe));    // Android Studio (Linux)
            candidates.Add("/usr/bin/adb");
        }
        foreach (var c in candidates)
            if (c != null && File.Exists(c)) return c;

        // scrcpy 배포본에는 adb 가 함께 들어 있는 경우가 있다.
        if (FindScrcpy(null) is { } scrcpy)
        {
            var bundled = Path.Combine(Path.GetDirectoryName(scrcpy)!, exe);
            if (File.Exists(bundled)) return bundled;
        }
        return null;
    }

    public static string? FindScrcpy(string? configured)
    {
        var exe = Platform.Executable("scrcpy");
        if (TryFile(configured, exe) is { } fromSetting) return fromSetting;
        if (FindOnPath(exe) is { } onPath) return onPath;

        if (!Platform.IsWindows)
        {
            foreach (var c in new[] { "/opt/homebrew/bin/scrcpy", "/usr/local/bin/scrcpy", "/usr/bin/scrcpy", "/snap/bin/scrcpy" })
                if (File.Exists(c)) return c;
            return null;
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var link = Path.Combine(local, "Microsoft", "WinGet", "Links", exe);
        if (File.Exists(link)) return link;

        try
        {
            var packages = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(packages))
            {
                foreach (var dir in Directory.EnumerateDirectories(packages, "Genymobile.scrcpy*"))
                {
                    var found = Directory.EnumerateFiles(dir, exe, SearchOption.AllDirectories).FirstOrDefault();
                    if (found != null) return found;
                }
            }
        }
        catch
        {
            // 접근 권한 문제 등은 무시하고 다음 후보로 넘어간다.
        }

        foreach (var c in new[] { @"C:\scrcpy\scrcpy.exe", @"C:\Program Files\scrcpy\scrcpy.exe" })
            if (File.Exists(c)) return c;
        return null;
    }

    /// <summary>설정값이 파일이면 그대로, 폴더이면 그 안의 실행 파일을 쓴다.</summary>
    private static string? TryFile(string? configured, string exeName)
    {
        if (string.IsNullOrWhiteSpace(configured)) return null;
        var path = configured.Trim().Trim('"');
        if (File.Exists(path)) return path;
        var inFolder = Path.Combine(path, exeName);
        return File.Exists(inFolder) ? inFolder : null;
    }

    private static string? FindOnPath(string exeName)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), exeName);
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // PATH 에 잘못된 문자가 섞여 있어도 계속 찾는다.
            }
        }
        return null;
    }

    private static string? Combine(string? root, params string[] parts)
        => string.IsNullOrWhiteSpace(root) ? null : Path.Combine(new[] { root }.Concat(parts).ToArray());
}

using System.Text.Encodings.Web;
using System.Text.Json;
using AdbDeck.Models;

namespace AdbDeck.Services;

/// <summary>설정·장비 목록·명령어를 %AppData%\AdbDeck\data.json 에 저장한다.</summary>
public sealed class DataStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 기본은 %AppData%\AdbDeck. 환경 변수 ADBDECK_DATA_DIR 로 바꿀 수 있다
    /// (테스트 실행이 실제 사용 중인 데이터를 덮어쓰지 않게 할 때 쓴다).
    /// </summary>
    public string Folder { get; } = ResolveFolder();

    public static string ResolveFolder()
        => Environment.GetEnvironmentVariable("ADBDECK_DATA_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AdbDeck");

    public string FilePath => Path.Combine(Folder, "data.json");

    public AppData Load()
    {
        if (!File.Exists(FilePath)) return new AppData();
        try
        {
            return JsonSerializer.Deserialize<AppData>(File.ReadAllText(FilePath), Options) ?? new AppData();
        }
        catch
        {
            // 손상된 파일은 덮어쓰기 전에 백업해 둔다.
            try { File.Copy(FilePath, FilePath + ".bak", overwrite: true); } catch { }
            return new AppData();
        }
    }

    public void Save(AppData data)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, Options));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch
        {
            // 저장 실패는 앱 동작을 막지 않는다.
        }
    }
}

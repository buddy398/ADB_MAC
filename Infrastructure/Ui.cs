using Avalonia.Platform.Storage;

namespace AdbDeck.Infrastructure;

/// <summary>파일 선택 창과 클립보드. 운영체제의 기본 창을 쓴다.</summary>
public static class Ui
{
    /// <summary>파일 하나를 고른다. 취소하면 null.</summary>
    /// <param name="patterns">예: ("APK 파일", "*.apk"). 비우면 모든 파일.</param>
    public static Task<string?> PickFileAsync(string title, params (string Name, string Pattern)[] patterns)
        => PickFileAsync(title, null, patterns);

    /// <summary>파일 하나를 고른다. 처음 보여 줄 폴더를 정할 수 있다. 취소하면 null.</summary>
    public static async Task<string?> PickFileAsync(string title, string? startFolder, params (string Name, string Pattern)[] patterns)
    {
        if (App.MainWindow is not { } window) return null;

        var types = patterns.Select(p => new FilePickerFileType(p.Name) { Patterns = new[] { p.Pattern } }).ToList();
        types.Add(FilePickerFileTypes.All);

        IStorageFolder? start = null;
        if (startFolder != null && Directory.Exists(startFolder))
            start = await window.StorageProvider.TryGetFolderFromPathAsync(startFolder);

        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = types,
            SuggestedStartLocation = start,
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>폴더 하나를 고른다. 취소하면 null.</summary>
    public static async Task<string?> PickFolderAsync(string title, string? startFolder = null)
    {
        if (App.MainWindow is not { } window) return null;

        IStorageFolder? start = null;
        if (startFolder != null && Directory.Exists(startFolder))
            start = await window.StorageProvider.TryGetFolderFromPathAsync(startFolder);

        var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    /// <summary>저장할 파일 위치를 고른다. 취소하면 null.</summary>
    public static async Task<string?> PickSaveFileAsync(string title, string suggestedName, string extension)
    {
        if (App.MainWindow is not { } window) return null;

        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public static async Task<bool> CopyToClipboardAsync(string text)
    {
        try
        {
            if (App.MainWindow?.Clipboard is not { } clipboard) return false;
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

using System.Windows;
using FireDetectionTemplate.Services.Dialogs;
using Microsoft.Win32;

namespace FireDetectionTemplate.ViewModels.Dialogs;

/// <summary>
/// Windows 기본 파일 열기·저장 창입니다. 창을 만들어야 하므로 구현은 ViewModels 계층에 둡니다 (<see cref="DialogService"/>와 같은 이유).
/// </summary>
public sealed class FilePickerService : IFilePickerService
{
    private const string SettingsFilter = "설정 파일 (*.json)|*.json";

    public string? PickSettingsFileToOpen()
    {
        var dialog = new OpenFileDialog
        {
            Title = "설정 불러오기",
            Filter = SettingsFilter,
            CheckFileExists = true,
            Multiselect = false,
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FileName : null;
    }

    public string? PickSettingsFileToSave(string defaultFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "설정 내보내기",
            Filter = SettingsFilter,
            DefaultExt = ".json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = defaultFileName,
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FileName : null;
    }

    public string? PickImageFile(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "이미지 파일 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
            CheckFileExists = true,
            Multiselect = false,
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FileName : null;
    }
}

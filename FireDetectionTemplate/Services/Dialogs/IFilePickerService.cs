namespace FireDetectionTemplate.Services.Dialogs;

/// <summary>
/// 파일 열기·저장 창을 띄웁니다 (ViewModel이 Windows 창을 직접 만들지 않도록).
/// </summary>
public interface IFilePickerService
{
    /// <returns>고른 이미지 파일 경로. 취소하면 null</returns>
    string? PickImageFile(string title);

    /// <returns>불러올 설정 파일 경로. 취소하면 null</returns>
    string? PickSettingsFileToOpen();

    /// <returns>내보낼 설정 파일 경로 (덮어쓰기는 창에서 확인). 취소하면 null</returns>
    string? PickSettingsFileToSave(string defaultFileName);
}

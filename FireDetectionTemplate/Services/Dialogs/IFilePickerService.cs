namespace FireDetectionTemplate.Services.Dialogs;

/// <summary>
/// 파일 열기 창을 띄웁니다 (ViewModel이 Windows 창을 직접 만들지 않도록).
/// </summary>
public interface IFilePickerService
{
    /// <returns>고른 이미지 파일 경로. 취소하면 null</returns>
    string? PickImageFile(string title);
}

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Configuration;

namespace FireDetectionTemplate.ViewModels.Settings;

/// <summary>
/// 설정 화면에서 편집 중인 구역 하나입니다. 연 수를 바꾸면 필요한 보드 칸 수가 자동으로 맞춰집니다.
/// </summary>
public sealed partial class ZoneEditorViewModel : ObservableObject
{
    private readonly Func<ChannelEditorViewModel?, string> _suggestFirstBoardId;
    private readonly Action _onChanged;

    /// <summary>저장된 구역은 DB id, 새 구역은 0</summary>
    public int Id { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private DetectorKind _detectorKind;

    [ObservableProperty]
    private ChannelEditorViewModel? _channel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(NumberRange), nameof(BoardHint))]
    private string _bayCountText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(NumberRange))]
    private string _lastLevelText;

    public ObservableCollection<BoardSlotViewModel> Boards { get; } = [];

    public static IReadOnlyList<OptionItem<DetectorKind>> DetectorKindOptions { get; } =
        ProtocolCatalog.SupportedDetectorKinds.Select(k => new OptionItem<DetectorKind>(k, DisplayNames.Of(k))).ToList();

    /// <param name="suggestFirstBoardId">보드 칸이 하나도 없을 때 첫 칸에 미리 넣을 보드 ID (채널에서 아직 안 쓴 번호)</param>
    /// <param name="onChanged">구역이나 보드 칸 내용이 바뀔 때마다 호출 (변경 표시·검사용)</param>
    public ZoneEditorViewModel(
        ZoneConfig config,
        ChannelEditorViewModel? channel,
        Func<ChannelEditorViewModel?, string> suggestFirstBoardId,
        Action onChanged)
    {
        Id = config.Id;
        _name = config.Name;
        _detectorKind = config.DetectorKind;
        _channel = channel;
        _bayCountText = NumberText.Format(config.BayCount);
        _lastLevelText = NumberText.Format(config.LevelCount - 1); // 화면은 마지막 단 번호, 저장은 단 개수
        _suggestFirstBoardId = suggestFirstBoardId;
        _onChanged = onChanged;

        foreach (string boardId in config.BoardIds)
        {
            AddSlot(new BoardSlotViewModel(boardId));
        }

        UpdateBoardLabels();
        Boards.CollectionChanged += (_, _) => _onChanged();
        PropertyChanged += (_, _) => _onChanged();
    }

    /// <summary>목록에 표시하는 한 줄 요약</summary>
    public string Summary => TryGetSize(out int bays, out int levels)
        ? $"1~{bays}연 × 0~{levels - 1}단 · 감지기 {bays * levels:N0}개"
        : "연 개수와 마지막 단 번호를 확인하세요";

    /// <summary>마지막 단 번호 입력 안내 (단은 0부터라 14를 넣으면 15개)</summary>
    public string NumberRange => TryGetSize(out int bays, out int levels) && levels <= CrpLimits.MaxLevels
        ? $"단은 0부터 세므로 0~{levels - 1}단, 모두 {levels}개입니다."
        : $"마지막 단 번호는 {CrpLimits.MaxLevels - 1}까지 넣을 수 있습니다 (0~{CrpLimits.MaxLevels - 1}단).";

    public string BoardHint => TryParse(BayCountText, out int bays) && bays > 0
        ? $"{bays}연 → CRP {CrpLimits.RequiredBoardCount(bays)}개 (CRP 1개당 최대 {CrpLimits.BaysPerBoard}연 × {CrpLimits.MaxLevels}단)"
        : $"CRP 1개당 최대 {CrpLimits.BaysPerBoard}연 × {CrpLimits.MaxLevels}단";

    partial void OnBayCountTextChanged(string value)
    {
        if (!TryParse(value, out int bays) || bays is < 1 or > MonitoringConfigValidator.MaxBayCount)
            return; // 잘못된 입력 중에는 보드 칸을 그대로 둔다 (저장 전 검사에서 알림)

        int required = CrpLimits.RequiredBoardCount(bays);

        while (Boards.Count > required)
        {
            RemoveSlot(Boards[^1]);
        }

        while (Boards.Count < required)
        {
            string suggested = Boards.Count == 0
                ? _suggestFirstBoardId(Channel)
                : NextBoardId(Boards[^1].BoardId);
            AddSlot(new BoardSlotViewModel(suggested));
        }

        UpdateBoardLabels();
    }

    public ZoneConfig ToConfig(List<ConfigValidationError> inputErrors)
    {
        string at = $"구역 '{(string.IsNullOrWhiteSpace(Name) ? "(이름 없음)" : Name.Trim())}'";

        return new ZoneConfig(
            Id,
            Name.Trim(),
            DetectorKind,
            NumberText.ParseInt(BayCountText, at, "연 수", inputErrors),
            NumberText.ParseInt(LastLevelText, at, "마지막 단 번호", inputErrors) + 1,
            Channel?.Id ?? 0,
            Boards.Select(b => MonitoringConfigValidator.NormalizeBoardId(b.BoardId)).ToList());
    }

    /// <summary>"001" 또는 "1" → "002". 숫자가 아니면 빈 칸</summary>
    internal static string NextBoardId(string previous)
    {
        string id = MonitoringConfigValidator.NormalizeBoardId(previous);
        if (MonitoringConfigValidator.IsValidBoardId(id) &&
            int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
            number < 999)
        {
            return (number + 1).ToString("D3", CultureInfo.InvariantCulture);
        }

        return string.Empty;
    }

    private void UpdateBoardLabels()
    {
        int bays = TryParse(BayCountText, out int parsed) ? parsed : Boards.Count * CrpLimits.BaysPerBoard;
        for (int i = 0; i < Boards.Count; i++)
        {
            var (first, last) = CrpLimits.BayRangeOfBoard(i, bays);
            Boards[i].Label = last >= first ? $"{i + 1}번 ({first}~{last}연)" : $"{i + 1}번 (연 범위 밖)";
        }
    }

    private void AddSlot(BoardSlotViewModel slot)
    {
        slot.PropertyChanged += OnSlotChanged;
        Boards.Add(slot);
    }

    private void RemoveSlot(BoardSlotViewModel slot)
    {
        slot.PropertyChanged -= OnSlotChanged;
        Boards.Remove(slot);
    }

    private void OnSlotChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardSlotViewModel.BoardId))
        {
            _onChanged();
        }
    }

    private bool TryGetSize(out int bays, out int levels)
    {
        bool parsed = TryParse(BayCountText, out bays) & TryParse(LastLevelText, out int lastLevel);
        levels = lastLevel + 1;
        return parsed && bays > 0 && levels > 0;
    }

    private static bool TryParse(string text, out int value)
        => int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
}

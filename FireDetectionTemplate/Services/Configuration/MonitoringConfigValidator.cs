using FireDetectionTemplate.Models.Configuration;

namespace FireDetectionTemplate.Services.Configuration;

/// <summary>
/// 저장 전 검사에서 찾은 문제 하나입니다.
/// </summary>
/// <param name="Location">문제가 있는 위치 (예: "구역 '1라인'", "채널 'CRP 수신'", "임계치")</param>
public sealed record ConfigValidationError(string Location, string Message)
{
    public override string ToString() => $"{Location}: {Message}";
}

/// <summary>
/// 감시 설정을 저장하기 전에 검사합니다 (Docs/설계.md 3절 "저장 시 검증").
/// </summary>
public static class MonitoringConfigValidator
{
    public const int MinOfflineTimeoutSeconds = 3;
    public const int MaxOfflineTimeoutSeconds = 3600;
    public const int MaxBayCount = 999;
    public const double MaxTemperature = 200.0;
    public const double MaxDeltaTemperature = 100.0;

    public static IReadOnlyList<ConfigValidationError> Validate(MonitoringConfig config)
    {
        var errors = new List<ConfigValidationError>();

        ValidateChannels(config.Channels, errors);
        ValidateZones(config, errors);
        ValidateThresholds(config.Thresholds, errors);

        return errors;
    }

    private static void ValidateChannels(IReadOnlyList<ChannelConfig> channels, List<ConfigValidationError> errors)
    {
        AddDuplicateNameErrors(channels.Select(c => c.Name), "채널", errors);

        foreach (var channel in channels)
        {
            string at = $"채널 '{DisplayName(channel.Name)}'";

            if (string.IsNullOrWhiteSpace(channel.Name))
                errors.Add(new(at, "이름을 입력하세요."));

            if (!ProtocolCatalog.IsSupported(channel.Protocol, channel.Transport))
                errors.Add(new(at, $"{DisplayNames.Of(channel.Protocol)} 프로토콜은 {DisplayNames.Of(channel.Transport)} 방식을 지원하지 않습니다."));

            if (ProtocolCatalog.UsesPort(channel.Transport) && channel.Port is < 1 or > 65535)
                errors.Add(new(at, "포트는 1~65535 사이여야 합니다."));

            if (channel.Transport == TransportKind.TcpClient && string.IsNullOrWhiteSpace(channel.RemoteHost))
                errors.Add(new(at, "장비 IP를 입력하세요."));

            if (channel.Transport == TransportKind.Serial)
            {
                if (string.IsNullOrWhiteSpace(channel.SerialPortName))
                    errors.Add(new(at, "COM 포트를 입력하세요."));
                if (channel.BaudRate is null or <= 0)
                    errors.Add(new(at, "통신 속도를 입력하세요."));
            }

            if (channel.OfflineTimeoutSeconds is < MinOfflineTimeoutSeconds or > MaxOfflineTimeoutSeconds)
                errors.Add(new(at, $"통신 두절 판정 시간은 {MinOfflineTimeoutSeconds}~{MaxOfflineTimeoutSeconds}초 사이여야 합니다."));
        }

        // 사용 중인 채널 둘이 같은 방식으로 같은 포트를 열면 두 번째 채널은 열리지 않는다.
        var portConflicts = channels
            .Where(c => c.IsEnabled && ProtocolCatalog.ListensOnLocalPort(c.Transport))
            .GroupBy(c => (c.Transport, c.Port))
            .Where(g => g.Count() > 1);

        foreach (var group in portConflicts)
        {
            string names = string.Join(", ", group.Select(c => $"'{DisplayName(c.Name)}'"));
            errors.Add(new($"채널 {names}", $"{DisplayNames.Of(group.Key.Transport)} 포트 {group.Key.Port}번을 같이 쓸 수 없습니다."));
        }
    }

    private static void ValidateZones(MonitoringConfig config, List<ConfigValidationError> errors)
    {
        AddDuplicateNameErrors(config.Zones.Select(z => z.Name), "구역", errors);

        var channelsById = config.Channels.ToDictionary(c => c.Id);

        foreach (var zone in config.Zones)
        {
            string at = $"구역 '{DisplayName(zone.Name)}'";

            if (string.IsNullOrWhiteSpace(zone.Name))
                errors.Add(new(at, "이름을 입력하세요."));

            if (!ProtocolCatalog.SupportedDetectorKinds.Contains(zone.DetectorKind))
                errors.Add(new(at, $"{DisplayNames.Of(zone.DetectorKind)} 감지기는 아직 지원하지 않습니다."));

            if (!channelsById.TryGetValue(zone.ChannelId, out var channel))
            {
                errors.Add(new(at, "채널을 선택하세요."));
            }
            else if (channel.Protocol != ProtocolCatalog.ProtocolFor(zone.DetectorKind))
            {
                errors.Add(new(at, $"{DisplayNames.Of(zone.DetectorKind)} 감지기는 {DisplayNames.Of(ProtocolCatalog.ProtocolFor(zone.DetectorKind))} 채널을 써야 합니다 (선택한 채널: {DisplayNames.Of(channel.Protocol)})."));
            }

            if (zone.BayCount is < 1 or > MaxBayCount)
                errors.Add(new(at, $"연 수는 1~{MaxBayCount} 사이여야 합니다."));

            if (zone.LevelCount is < 1 or > CrpLimits.MaxLevels)
                errors.Add(new(at, $"마지막 단 번호는 0~{CrpLimits.MaxLevels - 1} 사이여야 합니다 (단은 0부터, CRP 최대 {CrpLimits.MaxLevels}개)."));

            int requiredBoards = CrpLimits.RequiredBoardCount(zone.BayCount);
            if (zone.BayCount >= 1 && zone.BoardIds.Count != requiredBoards)
                errors.Add(new(at, $"{zone.BayCount}연에는 CRP {requiredBoards}개가 필요합니다 (CRP 1개당 {CrpLimits.BaysPerBoard}연, 현재 {zone.BoardIds.Count}개)."));

            for (int i = 0; i < zone.BoardIds.Count; i++)
            {
                if (!IsValidBoardId(zone.BoardIds[i]))
                    errors.Add(new(at, $"{i + 1}번 CRP ID는 숫자 {CrpLimits.BoardIdLength}자리여야 합니다 (예: 001)."));
            }
        }

        // 같은 채널 안에서는 보드 ID로 어느 구역의 데이터인지 구분하므로 겹치면 안 된다.
        var duplicateBoards = config.Zones
            .SelectMany(z => z.BoardIds.Where(IsValidBoardId).Select(id => (z.ChannelId, BoardId: id, Zone: z.Name)))
            .GroupBy(x => (x.ChannelId, x.BoardId))
            .Where(g => g.Count() > 1);

        foreach (var group in duplicateBoards)
        {
            string zones = string.Join(", ", group.Select(x => $"'{DisplayName(x.Zone)}'").Distinct());
            errors.Add(new($"구역 {zones}", $"CRP ID {group.Key.BoardId}가 같은 채널 안에서 중복됩니다."));
        }
    }

    private static void ValidateThresholds(ThresholdSettings thresholds, List<ConfigValidationError> errors)
    {
        const string at = "임계치";

        if (thresholds.HighTemperature is <= 0 or > MaxTemperature)
            errors.Add(new(at, $"고온 화재 온도는 0℃ 초과 {MaxTemperature}℃ 이하여야 합니다."));

        if (thresholds.WarningTemperature <= 0)
            errors.Add(new(at, "주의 온도는 0℃보다 커야 합니다."));

        if (thresholds.WarningTemperature >= thresholds.HighTemperature)
            errors.Add(new(at, "주의 온도는 고온 화재 온도보다 낮아야 합니다."));

        if (thresholds.DeltaTemperature is <= 0 or > MaxDeltaTemperature)
            errors.Add(new(at, $"평균 대비 편차는 0℃ 초과 {MaxDeltaTemperature}℃ 이하여야 합니다."));
    }

    /// <summary>
    /// 입력한 보드 ID를 보드가 보내는 형식(숫자 3자리)으로 맞춥니다 ("1" → "001"). 숫자가 아니면 앞뒤 공백만 뺍니다.
    /// 수신한 보드 ID와 글자 그대로 비교하므로 자릿수가 다르면 계속 두절로 나옵니다.
    /// </summary>
    public static string NormalizeBoardId(string boardId)
    {
        string trimmed = boardId.Trim();
        return trimmed.Length > 0 && trimmed.All(char.IsAsciiDigit) ? trimmed.PadLeft(CrpLimits.BoardIdLength, '0') : trimmed;
    }

    public static bool IsValidBoardId(string boardId)
        => boardId.Length == CrpLimits.BoardIdLength && boardId.All(char.IsAsciiDigit);

    private static void AddDuplicateNameErrors(IEnumerable<string> names, string kind, List<ConfigValidationError> errors)
    {
        var duplicates = names
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .GroupBy(n => n.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);

        foreach (var group in duplicates)
        {
            errors.Add(new($"{kind} '{group.Key}'", "같은 이름이 여러 개 있습니다."));
        }
    }

    private static string DisplayName(string name) => string.IsNullOrWhiteSpace(name) ? "(이름 없음)" : name.Trim();
}

using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Storage;

namespace FireDetectionTemplate.Services.Configuration;

/// <summary>파일에서 읽은 설정입니다. 값 범위는 검사하지 않은 상태이므로 저장 전 검사를 거쳐야 합니다.</summary>
/// <param name="Config">이름이 같은 채널·구역은 기존 id, 새 채널은 음수 임시 id, 새 구역은 0</param>
public sealed record ImportedSettings(MonitoringConfig Config, StorageSettings Storage);

/// <summary>설정 파일을 쓸 수 없는 이유를 사용자에게 보여줄 문장으로 담습니다.</summary>
public sealed class SettingsFileException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>설정 내보내기·불러오기 파일을 읽고 씁니다 (Docs/설계.md 3절 "설정 내보내기·불러오기").</summary>
public interface ISettingsFileService
{
    Task ExportAsync(string path, MonitoringConfig config, StorageSettings storage);

    /// <param name="current">id를 이어 쓸 현재 저장된 설정</param>
    /// <exception cref="SettingsFileException">깨진 파일, 다른 프로그램의 파일, 더 새 버전의 파일</exception>
    Task<ImportedSettings> ImportAsync(string path, MonitoringConfig current);
}

public sealed class SettingsFileService(TimeProvider timeProvider) : ISettingsFileService
{
    /// <summary>설정 파일은 커도 수십 KB이므로, 잘못 고른 큰 파일을 통째로 읽지 않게 막는다.</summary>
    public const long MaxFileBytes = 5 * 1024 * 1024;

    public Task ExportAsync(string path, MonitoringConfig config, StorageSettings storage)
        => File.WriteAllTextAsync(path, SettingsFile.Serialize(config, storage, timeProvider.GetLocalNow()));

    public async Task<ImportedSettings> ImportAsync(string path, MonitoringConfig current)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
            throw new SettingsFileException("파일이 너무 큽니다. 이 프로그램에서 내보낸 설정 파일이 아닙니다.");

        return SettingsFile.Parse(await File.ReadAllTextAsync(path), current);
    }
}

/// <summary>
/// 설정 파일(JSON) 형식입니다. 다른 PC에서는 id가 다르므로 id를 넣지 않고 채널은 이름으로 가리킵니다.
/// 비밀번호, 시스템 이름, 로고는 넣지 않습니다.
/// </summary>
public static class SettingsFile
{
    public const string Format = "FireDetectionSettings";
    public const int Version = 1;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 한글 이름을 그대로 읽을 수 있게
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true, // 빠진 값을 0으로 채우지 않고 오류로 처리
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    private sealed record Document(
        string Format,
        int Version,
        DateTimeOffset ExportedAt,
        List<Channel> Channels,
        List<Zone> Zones,
        Thresholds Thresholds,
        Storage Storage);

    private sealed record Channel(
        string Name,
        TransportKind Transport,
        ProtocolKind Protocol,
        int Port,
        int OfflineTimeoutSeconds,
        bool IsEnabled,
        string? RemoteHost = null,
        string? SerialPortName = null,
        int? BaudRate = null);

    private sealed record Zone(
        string Name,
        DetectorKind DetectorKind,
        int BayCount,
        int LevelCount,
        string Channel,
        List<string> BoardIds);

    private sealed record Thresholds(double HighTemperature, double WarningTemperature, double DeltaTemperature);

    private sealed record Storage(int TelemetryRetentionDays, int SummaryRetentionDays, int SampleRetentionDays, int MinFreeSpaceGb);

    public static string Serialize(MonitoringConfig config, StorageSettings storage, DateTimeOffset exportedAt)
    {
        var channelNames = config.Channels.ToDictionary(c => c.Id, c => c.Name);

        var document = new Document(
            Format,
            Version,
            exportedAt,
            config.Channels
                .Select(c => new Channel(c.Name, c.Transport, c.Protocol, c.Port, c.OfflineTimeoutSeconds, c.IsEnabled, c.RemoteHost, c.SerialPortName, c.BaudRate))
                .ToList(),
            config.Zones
                .Select(z => new Zone(z.Name, z.DetectorKind, z.BayCount, z.LevelCount, channelNames.GetValueOrDefault(z.ChannelId, string.Empty), z.BoardIds.ToList()))
                .ToList(),
            new Thresholds(config.Thresholds.HighTemperature, config.Thresholds.WarningTemperature, config.Thresholds.DeltaTemperature),
            new Storage(storage.TelemetryRetentionDays, storage.SummaryRetentionDays, storage.SampleRetentionDays, storage.MinFreeSpaceGb));

        return JsonSerializer.Serialize(document, Options);
    }

    /// <exception cref="SettingsFileException">쓸 수 없는 파일</exception>
    public static ImportedSettings Parse(string json, MonitoringConfig current)
    {
        Document document;
        try
        {
            using var raw = JsonDocument.Parse(json);
            CheckHeader(raw.RootElement);
            document = raw.RootElement.Deserialize<Document>(Options) ?? throw new JsonException("내용이 비어 있습니다.");
        }
        catch (JsonException ex)
        {
            throw new SettingsFileException("파일 내용이 깨졌거나 빠진 항목이 있어 읽을 수 없습니다.", ex);
        }

        // 목록 안의 null은 역직렬화가 걸러 주지 않는다.
        if (document.Channels.Any(c => c is null) || document.Zones.Any(z => z is null || z.BoardIds.Any(b => b is null)))
            throw new SettingsFileException("파일 내용이 깨졌거나 빠진 항목이 있어 읽을 수 없습니다.");

        return new ImportedSettings(
            ToConfig(document, current),
            new StorageSettings(
                document.Storage.TelemetryRetentionDays,
                document.Storage.SummaryRetentionDays,
                document.Storage.SampleRetentionDays,
                document.Storage.MinFreeSpaceGb));
    }

    /// <summary>내용을 해석하기 전에 형식과 버전부터 확인합니다 (새 버전 파일을 "깨진 파일"로 알리지 않게).</summary>
    private static void CheckHeader(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("format", out var format) ||
            format.ValueKind != JsonValueKind.String ||
            format.GetString() != Format)
        {
            throw new SettingsFileException("이 프로그램에서 내보낸 설정 파일이 아닙니다.");
        }

        if (!root.TryGetProperty("version", out var versionElement) ||
            versionElement.ValueKind != JsonValueKind.Number ||
            !versionElement.TryGetInt32(out int version) ||
            version < 1)
        {
            throw new SettingsFileException("파일 버전을 알 수 없어 읽을 수 없습니다.");
        }

        if (version > Version)
            throw new SettingsFileException("더 새 버전의 프로그램에서 내보낸 파일입니다. 이 PC의 프로그램을 먼저 업데이트하세요.");
    }

    private static MonitoringConfig ToConfig(Document document, MonitoringConfig current)
    {
        // 이름이 같으면 기존 id를 이어 써서 이전 기록과 연결한다. 파일에 같은 이름이 또 있으면 새 항목으로 두고 저장 전 검사에서 알린다.
        var savedChannelIds = IdsByName(current.Channels.Select(c => (c.Name, c.Id)));
        var savedZoneIds = IdsByName(current.Zones.Select(z => (z.Name, z.Id)));

        var channels = new List<ChannelConfig>(document.Channels.Count);
        var channelIdsInFile = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int nextTemporaryId = -1;
        foreach (var c in document.Channels)
        {
            string name = c.Name.Trim();
            int id = savedChannelIds.Remove(name, out int saved) ? saved : nextTemporaryId--;
            channelIdsInFile.TryAdd(name, id);
            channels.Add(new ChannelConfig(id, name, c.Transport, c.Protocol, c.Port, c.RemoteHost, c.SerialPortName, c.BaudRate, c.OfflineTimeoutSeconds, c.IsEnabled));
        }

        var zones = new List<ZoneConfig>(document.Zones.Count);
        foreach (var z in document.Zones)
        {
            string name = z.Name.Trim();
            zones.Add(new ZoneConfig(
                savedZoneIds.Remove(name, out int saved) ? saved : 0,
                name,
                z.DetectorKind,
                z.BayCount,
                z.LevelCount,
                channelIdsInFile.GetValueOrDefault(z.Channel.Trim()), // 없는 채널이면 0 → "채널을 선택하세요"
                z.BoardIds.Select(MonitoringConfigValidator.NormalizeBoardId).ToList()));
        }

        return new MonitoringConfig(
            channels,
            zones,
            new ThresholdSettings(document.Thresholds.HighTemperature, document.Thresholds.WarningTemperature, document.Thresholds.DeltaTemperature));
    }

    private static Dictionary<string, int> IdsByName(IEnumerable<(string Name, int Id)> items)
    {
        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, id) in items) ids.TryAdd(name.Trim(), id);
        return ids;
    }
}

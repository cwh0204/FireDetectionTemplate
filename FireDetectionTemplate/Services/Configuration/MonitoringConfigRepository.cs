using System.Data.Common;
using System.Globalization;
using Dapper;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Storage;

namespace FireDetectionTemplate.Services.Configuration;

/// <summary>
/// 감시 설정과 전체 설정(키-값)을 <c>app.duckdb</c>에 읽고 씁니다.
/// </summary>
public sealed class MonitoringConfigRepository
{
    private readonly IDbConnectionFactory _connectionFactory;

    public MonitoringConfigRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public MonitoringConfig Load()
    {
        using var connection = _connectionFactory.OpenConnection();

        var channels = connection.Query<ChannelRow>("""
            SELECT id AS Id, name AS Name, transport AS Transport, protocol AS Protocol, port AS Port,
                   remote_host AS RemoteHost, serial_port AS SerialPort, baud_rate AS BaudRate,
                   offline_timeout_sec AS OfflineTimeoutSeconds, enabled AS IsEnabled
            FROM channels
            ORDER BY display_order, id
            """)
            .Select(r => r.ToConfig())
            .ToList();

        var boardsByZone = connection.Query<BoardRow>("""
            SELECT zone_id AS ZoneId, board_id AS BoardId
            FROM zone_boards
            ORDER BY zone_id, board_order
            """)
            .GroupBy(r => r.ZoneId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(r => r.BoardId).ToList());

        var zones = connection.Query<ZoneRow>("""
            SELECT id AS Id, name AS Name, detector_kind AS DetectorKind, bay_count AS BayCount,
                   level_count AS LevelCount, channel_id AS ChannelId
            FROM zones
            ORDER BY display_order, id
            """)
            .Select(r => r.ToConfig(boardsByZone.GetValueOrDefault(r.Id, [])))
            .ToList();

        var settings = LoadSettings(connection);
        var thresholds = new ThresholdSettings(
            ReadDouble(settings, SettingKeys.HighTemperature, ThresholdSettings.Default.HighTemperature),
            ReadDouble(settings, SettingKeys.WarningTemperature, ThresholdSettings.Default.WarningTemperature),
            ReadDouble(settings, SettingKeys.DeltaTemperature, ThresholdSettings.Default.DeltaTemperature));

        return new MonitoringConfig(channels, zones, thresholds);
    }

    /// <summary>
    /// 설정 전체를 트랜잭션 하나로 바꿔 씁니다. 실패하면 이전 설정이 그대로 남습니다.
    /// id가 0 이하인 채널·구역은 새 항목으로 보고 id를 발급하며, 구역의 채널 참조도 새 id로 바꿉니다.
    /// </summary>
    /// <returns>id가 발급된 저장 결과</returns>
    public MonitoringConfig Save(MonitoringConfig config)
    {
        using var connection = _connectionFactory.OpenConnection();
        using var transaction = connection.BeginTransaction();

        var channelIdMap = new Dictionary<int, int>();
        var savedChannels = new List<ChannelConfig>(config.Channels.Count);
        foreach (var channel in config.Channels)
        {
            int id = channel.Id > 0 ? channel.Id : NextId(connection, transaction, "channel_id_seq");
            if (!channelIdMap.TryAdd(channel.Id, id))
                throw new ArgumentException($"채널 id {channel.Id}가 중복됩니다.", nameof(config));
            savedChannels.Add(channel with { Id = id });
        }

        var savedZones = new List<ZoneConfig>(config.Zones.Count);
        var zoneIds = new HashSet<int>();
        foreach (var zone in config.Zones)
        {
            int id = zone.Id > 0 ? zone.Id : NextId(connection, transaction, "zone_id_seq");
            if (!zoneIds.Add(id))
                throw new ArgumentException($"구역 id {zone.Id}가 중복됩니다.", nameof(config));
            int channelId = channelIdMap.TryGetValue(zone.ChannelId, out int mapped) ? mapped : zone.ChannelId;
            savedZones.Add(zone with { Id = id, ChannelId = channelId });
        }

        connection.Execute("DELETE FROM zone_boards", transaction: transaction);
        connection.Execute("DELETE FROM zones", transaction: transaction);
        connection.Execute("DELETE FROM channels", transaction: transaction);

        for (int i = 0; i < savedChannels.Count; i++)
        {
            var c = savedChannels[i];
            connection.Execute("""
                INSERT INTO channels (id, display_order, name, transport, protocol, port, remote_host, serial_port, baud_rate, offline_timeout_sec, enabled)
                VALUES ($id, $order, $name, $transport, $protocol, $port, $remoteHost, $serialPort, $baudRate, $timeout, $enabled)
                """,
                new
                {
                    id = c.Id,
                    order = i,
                    name = c.Name.Trim(),
                    transport = c.Transport.ToString(),
                    protocol = c.Protocol.ToString(),
                    port = c.Port,
                    remoteHost = c.RemoteHost,
                    serialPort = c.SerialPortName,
                    baudRate = c.BaudRate,
                    timeout = c.OfflineTimeoutSeconds,
                    enabled = c.IsEnabled,
                },
                transaction);
        }

        for (int i = 0; i < savedZones.Count; i++)
        {
            var z = savedZones[i];
            connection.Execute("""
                INSERT INTO zones (id, display_order, name, detector_kind, bay_count, level_count, channel_id)
                VALUES ($id, $order, $name, $kind, $bays, $levels, $channelId)
                """,
                new
                {
                    id = z.Id,
                    order = i,
                    name = z.Name.Trim(),
                    kind = z.DetectorKind.ToString(),
                    bays = z.BayCount,
                    levels = z.LevelCount,
                    channelId = z.ChannelId,
                },
                transaction);

            for (int b = 0; b < z.BoardIds.Count; b++)
            {
                connection.Execute(
                    "INSERT INTO zone_boards (zone_id, board_order, board_id) VALUES ($zoneId, $order, $boardId)",
                    new { zoneId = z.Id, order = b, boardId = z.BoardIds[b] },
                    transaction);
            }
        }

        UpsertSetting(connection, transaction, SettingKeys.HighTemperature, FormatDouble(config.Thresholds.HighTemperature));
        UpsertSetting(connection, transaction, SettingKeys.WarningTemperature, FormatDouble(config.Thresholds.WarningTemperature));
        UpsertSetting(connection, transaction, SettingKeys.DeltaTemperature, FormatDouble(config.Thresholds.DeltaTemperature));

        transaction.Commit();

        return config with { Channels = savedChannels, Zones = savedZones };
    }

    public string? GetSetting(string key)
    {
        using var connection = _connectionFactory.OpenConnection();
        return connection.ExecuteScalar<string?>("SELECT value FROM app_settings WHERE key = $key", new { key });
    }

    public void SetSetting(string key, string value) => SetSettings([new(key, value)]);

    /// <summary>여러 키를 한 트랜잭션으로 씁니다.</summary>
    public void SetSettings(IReadOnlyList<KeyValuePair<string, string>> values)
    {
        using var connection = _connectionFactory.OpenConnection();
        using var transaction = connection.BeginTransaction();
        foreach (var (key, value) in values)
        {
            UpsertSetting(connection, transaction, key, value);
        }
        transaction.Commit();
    }

    /// <summary>키 전체 (없는 키는 빠짐)</summary>
    public IReadOnlyDictionary<string, string> GetSettings()
    {
        using var connection = _connectionFactory.OpenConnection();
        return LoadSettings(connection);
    }

    private static void UpsertSetting(DbConnection connection, DbTransaction transaction, string key, string value)
    {
        connection.Execute("""
            INSERT INTO app_settings (key, value) VALUES ($key, $value)
            ON CONFLICT (key) DO UPDATE SET value = excluded.value
            """,
            new { key, value },
            transaction);
    }

    private static int NextId(DbConnection connection, DbTransaction transaction, string sequence)
        => connection.ExecuteScalar<int>($"SELECT nextval('{sequence}')", transaction: transaction);

    private static Dictionary<string, string> LoadSettings(DbConnection connection)
        => connection.Query<(string Key, string Value)>("SELECT key, value FROM app_settings")
            .ToDictionary(r => r.Key, r => r.Value);

    private static double ReadDouble(Dictionary<string, string> settings, string key, double fallback)
        => settings.TryGetValue(key, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : fallback;

    private static string FormatDouble(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private sealed class ChannelRow
    {
        public int Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Transport { get; init; } = string.Empty;
        public string Protocol { get; init; } = string.Empty;
        public int Port { get; init; }
        public string? RemoteHost { get; init; }
        public string? SerialPort { get; init; }
        public int? BaudRate { get; init; }
        public int OfflineTimeoutSeconds { get; init; }
        public bool IsEnabled { get; init; }

        public ChannelConfig ToConfig() => new(
            Id, Name, Enum.Parse<TransportKind>(Transport), Enum.Parse<ProtocolKind>(Protocol), Port,
            RemoteHost, SerialPort, BaudRate, OfflineTimeoutSeconds, IsEnabled);
    }

    private sealed class ZoneRow
    {
        public int Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string DetectorKind { get; init; } = string.Empty;
        public int BayCount { get; init; }
        public int LevelCount { get; init; }
        public int ChannelId { get; init; }

        public ZoneConfig ToConfig(IReadOnlyList<string> boardIds) => new(
            Id, Name, Enum.Parse<Models.Configuration.DetectorKind>(DetectorKind), BayCount, LevelCount, ChannelId, boardIds);
    }

    private sealed class BoardRow
    {
        public int ZoneId { get; init; }
        public string BoardId { get; init; } = string.Empty;
    }
}

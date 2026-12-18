namespace FireDetectionTemplate.Services.Storage.Migrations;

/// <summary>
/// 설정·이벤트 DB(<c>app.duckdb</c>)의 스키마 변경 목록입니다.
/// </summary>
/// <remarks>
/// 새 테이블·컬럼은 기존 항목을 고치지 말고 다음 버전 번호로 추가합니다.
/// 스키마 변경은 <c>AGENTS.md</c> 7절에 따라 설계안을 먼저 확인받은 뒤 추가합니다.
/// </remarks>
public static class AppDbMigrations
{
    public static IReadOnlyList<DbMigration> All { get; } =
    [
        new(1, "감시 설정 (채널·구역·보드·전체 설정)", V1MonitoringConfig),
    ];

    /// <remarks>
    /// - 선택값(전송 방식·프로토콜·감지기 종류)은 enum 이름 문자열로 저장한다.
    /// - id는 시퀀스로 발급해 지운 번호를 다시 쓰지 않는다 (나중에 이벤트 이력이 id를 참조).
    /// - 설정은 항상 전체를 한 트랜잭션으로 바꿔 쓰므로 외래 키 대신 저장 전 검사(MonitoringConfigValidator)로 정합성을 지킨다.
    /// - 기본값: CRP 수신 채널 1개(TCP 서버 5000, 두절 12초), 구역 없음, 임계치 60/45/10℃ (ThresholdSettings.Default와 같아야 함).
    /// </remarks>
    private const string V1MonitoringConfig = """
        CREATE SEQUENCE channel_id_seq START 1;
        CREATE SEQUENCE zone_id_seq START 1;

        CREATE TABLE channels (
            id                  INTEGER PRIMARY KEY,
            display_order       INTEGER NOT NULL,
            name                VARCHAR NOT NULL,
            transport           VARCHAR NOT NULL,
            protocol            VARCHAR NOT NULL,
            port                INTEGER NOT NULL,
            remote_host         VARCHAR,
            serial_port         VARCHAR,
            baud_rate           INTEGER,
            offline_timeout_sec INTEGER NOT NULL,
            enabled             BOOLEAN NOT NULL
        );

        CREATE TABLE zones (
            id            INTEGER PRIMARY KEY,
            display_order INTEGER NOT NULL,
            name          VARCHAR NOT NULL,
            detector_kind VARCHAR NOT NULL,
            bay_count     INTEGER NOT NULL,
            level_count   INTEGER NOT NULL,
            channel_id    INTEGER NOT NULL
        );

        CREATE TABLE zone_boards (
            zone_id     INTEGER NOT NULL,
            board_order INTEGER NOT NULL,
            board_id    VARCHAR NOT NULL,
            PRIMARY KEY (zone_id, board_order)
        );

        CREATE TABLE app_settings (
            key   VARCHAR PRIMARY KEY,
            value VARCHAR NOT NULL
        );

        INSERT INTO channels VALUES (nextval('channel_id_seq'), 0, 'CRP 수신', 'TcpServer', 'Crp', 5000, NULL, NULL, NULL, 12, true);

        INSERT INTO app_settings VALUES
            ('threshold.high_temperature', '60'),
            ('threshold.warning_temperature', '45'),
            ('threshold.delta_temperature', '10');
        """;
}

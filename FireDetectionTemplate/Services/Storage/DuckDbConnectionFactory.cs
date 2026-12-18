using System.Data.Common;
using System.IO;
using DuckDB.NET.Data;

namespace FireDetectionTemplate.Services.Storage;

/// <summary>
/// 파일 하나에 대한 DuckDB 연결 팩토리입니다.
/// </summary>
/// <remarks>
/// DuckDB.NET은 같은 파일을 여는 연결끼리 DB 인스턴스를 공유합니다. 열린 연결이 하나도 없으면 인스턴스가 닫혀
/// 다음 연결 때 파일을 다시 열어야 하므로, 프로그램 수명 동안 유지 연결 하나를 열어 둡니다.
/// 유지 연결은 다른 프로세스가 같은 DB 파일을 쓰지 못하게 막는 역할도 합니다.
/// </remarks>
public sealed class DuckDbConnectionFactory : IDbConnectionFactory, IDisposable
{
    private readonly string _connectionString;
    private readonly object _keepAliveLock = new();
    private DuckDBConnection? _keepAlive;
    private bool _disposed;

    public DuckDbConnectionFactory(string databasePath)
    {
        string? directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = $"Data Source={databasePath}";
    }

    public DbConnection OpenConnection()
    {
        EnsureKeepAlive();

        var connection = new DuckDBConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void EnsureKeepAlive()
    {
        lock (_keepAliveLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_keepAlive != null) return;

            var connection = new DuckDBConnection(_connectionString);
            connection.Open();
            _keepAlive = connection;
        }
    }

    public void Dispose()
    {
        lock (_keepAliveLock)
        {
            if (_disposed) return;
            _disposed = true;

            _keepAlive?.Dispose();
            _keepAlive = null;
        }
    }
}

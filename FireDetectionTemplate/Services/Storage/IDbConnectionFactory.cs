using System.Data.Common;

namespace FireDetectionTemplate.Services.Storage;

/// <summary>
/// DuckDB 연결을 여는 팩토리입니다. 반환된 연결은 이미 열려 있으며, 사용한 쪽에서 <c>using</c>으로 닫습니다.
/// </summary>
public interface IDbConnectionFactory
{
    DbConnection OpenConnection();
}

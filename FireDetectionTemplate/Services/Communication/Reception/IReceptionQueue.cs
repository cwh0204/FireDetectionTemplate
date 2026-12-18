using System.Threading.Channels;
using FireDetectionTemplate.Models.Reception;

namespace FireDetectionTemplate.Services.Communication.Reception;

/// <summary>
/// 위치 매핑까지 끝난 수신값을 판정·상태 관리 단계로 넘기는 큐입니다.
/// </summary>
/// <remarks>
/// 수신 스레드는 넣기만 하고, 읽는 쪽(판정·상태 관리) 하나가 순서대로 꺼내 처리합니다.
/// </remarks>
public interface IReceptionQueue
{
    /// <summary>넣습니다. 큐가 가득 차면 자리가 날 때까지 기다립니다 (수신 쪽이 느려질 뿐 값을 버리지 않음).</summary>
    ValueTask EnqueueAsync(ReceivedBatch batch, CancellationToken cancellationToken);

    ChannelReader<ReceivedBatch> Reader { get; }
}

public sealed class ReceptionQueue : IReceptionQueue
{
    /// <summary>
    /// 최대 보관 건수. CRP 보드 22대가 4초마다 보내면 약 1시간 분량이라, 읽는 쪽이 잠깐 늦어도 넘치지 않습니다.
    /// </summary>
    public const int Capacity = 20_000;

    private readonly Channel<ReceivedBatch> _channel = Channel.CreateBounded<ReceivedBatch>(
        new BoundedChannelOptions(Capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });

    public ChannelReader<ReceivedBatch> Reader => _channel.Reader;

    public ValueTask EnqueueAsync(ReceivedBatch batch, CancellationToken cancellationToken)
        => _channel.Writer.WriteAsync(batch, cancellationToken);
}

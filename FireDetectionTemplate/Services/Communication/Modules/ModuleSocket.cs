using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FireDetectionTemplate.Services.Communication.Modules;

/// <summary>모듈 설정 명령을 주고받는 통로 (테스트에서 가짜 모듈로 바꿈)</summary>
public interface IModuleSocket : IDisposable
{
    Task SendAsync(byte[] frame, CancellationToken cancellationToken);

    /// <summary>응답 하나를 기다립니다. 취소되면 <see cref="OperationCanceledException"/></summary>
    Task<byte[]> ReceiveAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 어댑터 하나로 브로드캐스트합니다. MAC으로 대상을 정하므로 모듈과 PC의 IP 대역이 달라도 닿습니다.
/// </summary>
public sealed class UdpModuleSocket : IModuleSocket
{
    private static readonly IPEndPoint Target = new(IPAddress.Broadcast, WiznetProtocol.CommandPort);
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
    private readonly byte[] _buffer = new byte[4096];

    public UdpModuleSocket(IPAddress adapterAddress)
    {
        try
        {
            _socket.IOControl(unchecked((int)0x9800000C), [0], null); // SIO_UDP_CONNRESET 끔: ICMP 오류로 수신이 끊기지 않게
            _socket.Bind(new IPEndPoint(adapterAddress, 0)); // 이 어댑터로 나가게 한다
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
    }

    public async Task SendAsync(byte[] frame, CancellationToken cancellationToken)
        => await _socket.SendToAsync(frame, Target, cancellationToken).ConfigureAwait(false);

    public async Task<byte[]> ReceiveAsync(CancellationToken cancellationToken)
    {
        var received = await _socket.ReceiveFromAsync(_buffer, new IPEndPoint(IPAddress.Any, 0), cancellationToken).ConfigureAwait(false);
        return _buffer[..received.ReceivedBytes];
    }

    public void Dispose() => _socket.Dispose();

    public static IReadOnlyList<ModuleAdapter> GetAdapters()
        => (from nic in NetworkInterface.GetAllNetworkInterfaces()
            where nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
            from ip in nic.GetIPProperties().UnicastAddresses
            where ip.Address.AddressFamily == AddressFamily.InterNetwork
            select new ModuleAdapter(nic.Name, ip.Address, ip.IPv4Mask, ip.PrefixOrigin == PrefixOrigin.Dhcp)).ToList();
}

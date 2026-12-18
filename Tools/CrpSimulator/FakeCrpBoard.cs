using System.Net.Sockets;
using System.Text;

namespace CrpSimulator;

/// <summary>
/// 가짜 CRP 보드 1대입니다. 앱(TCP 서버)에 접속해 일정 주기로 프레임을 보냅니다.
/// </summary>
/// <remarks>
/// 실제 장비처럼 보드마다 TCP 연결 하나를 쓰고, 끊기면 다시 접속합니다.
/// 명령으로 감지기 값 바꾸기, 연결 끊기, 송신 멈추기, 깨진 데이터 보내기를 할 수 있습니다.
/// </remarks>
public sealed class FakeCrpBoard
{
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(2);

    private readonly string _host;
    private readonly int _port;
    private readonly TimeSpan _interval;
    private readonly Random _random;
    private readonly Lock _gate = new();
    private readonly double[] _baseTemperatures;
    private readonly int?[] _codeOverrides;
    private readonly double?[] _temperatureOverrides;
    private readonly Queue<byte[]> _garbage = new();

    private int _sequence;
    private long _silentUntil;          // Environment.TickCount64 기준. 이 시각 전까지 보내지 않음
    private int _dropSeconds;           // 0보다 크면 연결을 끊고 그 시간 뒤 다시 접속
    private long _framesSent;
    private long _connectCount;
    private long _connectFailures;
    private volatile bool _connected;

    public FakeCrpBoard(SimBoard board, string host, int port, TimeSpan interval, bool fragmented, int seed)
    {
        Board = board;
        _host = host;
        _port = port;
        _interval = interval;
        Fragmented = fragmented;
        _random = new Random(seed);

        int n = board.PointCount;
        _baseTemperatures = new double[n];
        _codeOverrides = new int?[n];
        _temperatureOverrides = new double?[n];
        for (int i = 0; i < n; i++)
        {
            _baseTemperatures[i] = 22.0 + _random.NextDouble() * 6.0; // 22~28℃
        }
    }

    public SimBoard Board { get; }

    /// <summary>프레임을 잘게 나눠 보내는 보드 (앱의 프레임 조립 확인용)</summary>
    public bool Fragmented { get; }

    public bool Connected => _connected;

    public bool Silent => Environment.TickCount64 < Interlocked.Read(ref _silentUntil);

    public long FramesSent => Interlocked.Read(ref _framesSent);

    public long ConnectCount => Interlocked.Read(ref _connectCount);

    public long ConnectFailures => Interlocked.Read(ref _connectFailures);

    public int OverrideCount
    {
        get
        {
            lock (_gate)
            {
                int count = 0;
                for (int i = 0; i < _codeOverrides.Length; i++)
                {
                    if (_codeOverrides[i] != null || _temperatureOverrides[i] != null) count++;
                }
                return count;
            }
        }
    }

    /// <summary>칸 하나의 상태 코드와 온도를 고정합니다. null이면 그 값은 평소대로 보냅니다.</summary>
    public void SetPoint(int pointIndex, int? code, double? temperature)
    {
        lock (_gate)
        {
            _codeOverrides[pointIndex] = code;
            _temperatureOverrides[pointIndex] = temperature;
        }
    }

    public void ClearPoint(int pointIndex) => SetPoint(pointIndex, null, null);

    public void ClearAll()
    {
        lock (_gate)
        {
            Array.Clear(_codeOverrides);
            Array.Clear(_temperatureOverrides);
        }
    }

    public void Drop(int seconds) => Interlocked.Exchange(ref _dropSeconds, Math.Max(1, seconds));

    public void SetSilent(int seconds)
        => Interlocked.Exchange(ref _silentUntil, Environment.TickCount64 + Math.Max(0, seconds) * 1000L);

    /// <summary>다음 송신 때 정상 프레임보다 먼저 보낼 데이터를 넣습니다.</summary>
    public void EnqueueGarbage(byte[] data)
    {
        lock (_gate) _garbage.Enqueue(data);
    }

    public string BuildFrame()
    {
        int n = Board.PointCount;
        var points = new SimPoint[n];
        int sequence;
        lock (_gate)
        {
            for (int i = 0; i < n; i++)
            {
                double temperature = _temperatureOverrides[i] ?? _baseTemperatures[i] + (_random.NextDouble() - 0.5) * 0.6;
                points[i] = new SimPoint(temperature, _codeOverrides[i] ?? 0);
            }
            sequence = _sequence++;
        }

        return CrpFrameBuilder.Build(Board.BoardId, Board.BayCount, Board.LevelCount, sequence, points);
    }

    /// <summary>Random은 스레드 안전하지 않으므로 콘솔 명령(garbage)과 송신 루프가 같이 쓸 때 잠근다.</summary>
    private int NextRandom(int minValue, int maxValue)
    {
        lock (_gate) return _random.Next(minValue, maxValue);
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // 보드마다 시작 시점을 흩어 모든 보드가 같은 순간에 보내지 않게 한다.
        await DelayAsync(TimeSpan.FromMilliseconds(NextRandom(0, (int)Math.Max(1, _interval.TotalMilliseconds))), cancellationToken).ConfigureAwait(false);

        while (!cancellationToken.IsCancellationRequested)
        {
            using var client = new TcpClient { NoDelay = true };
            try
            {
                await client.ConnectAsync(_host, _port, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                Interlocked.Increment(ref _connectFailures);
                await DelayAsync(ReconnectDelay, cancellationToken).ConfigureAwait(false);
                continue;
            }

            Interlocked.Increment(ref _connectCount);
            _connected = true;

            using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var stream = client.GetStream();
            var reader = DrainIncomingAsync(stream, sessionCts);
            int dropSeconds = 0;

            try
            {
                dropSeconds = await SendLoopAsync(stream, sessionCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // 앱이 연결을 끊었거나 재시작됨 → 다시 접속
            }
            finally
            {
                _connected = false;
                sessionCts.Cancel();
                client.Close();
                try { await reader.ConfigureAwait(false); } catch (Exception) { }
            }

            if (cancellationToken.IsCancellationRequested) return;
            await DelayAsync(dropSeconds > 0 ? TimeSpan.FromSeconds(dropSeconds) : ReconnectDelay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <returns>drop 명령으로 끊었으면 다시 접속하기 전까지 기다릴 초, 아니면 0</returns>
    private async Task<int> SendLoopAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            int drop = Interlocked.Exchange(ref _dropSeconds, 0);
            if (drop > 0) return drop;

            while (TryDequeueGarbage(out var junk))
            {
                await stream.WriteAsync(junk, cancellationToken).ConfigureAwait(false);
            }

            if (!Silent)
            {
                byte[] bytes = Encoding.ASCII.GetBytes(BuildFrame());
                if (Fragmented)
                {
                    await WriteFragmentedAsync(stream, bytes, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                }
                Interlocked.Increment(ref _framesSent);
            }

            await Task.Delay(_interval, cancellationToken).ConfigureAwait(false);
        }
        return 0;
    }

    private async Task WriteFragmentedAsync(NetworkStream stream, byte[] bytes, CancellationToken cancellationToken)
    {
        int position = 0;
        while (position < bytes.Length)
        {
            int length = Math.Min(bytes.Length - position, NextRandom(1, 300));
            await stream.WriteAsync(bytes.AsMemory(position, length), cancellationToken).ConfigureAwait(false);
            position += length;
            if (NextRandom(0, 4) == 0)
            {
                await Task.Delay(NextRandom(1, 40), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private bool TryDequeueGarbage(out byte[] data)
    {
        lock (_gate) return _garbage.TryDequeue(out data!);
    }

    /// <summary>앱이 보내는 데이터는 읽어 버리고, 앱이 연결을 닫으면 송신 루프도 끝낸다.</summary>
    private static async Task DrainIncomingAsync(NetworkStream stream, CancellationTokenSource sessionCts)
    {
        var buffer = new byte[1024];
        try
        {
            while (!sessionCts.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer, sessionCts.Token).ConfigureAwait(false);
                if (read <= 0) break;
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            try { sessionCts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private static async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }
}

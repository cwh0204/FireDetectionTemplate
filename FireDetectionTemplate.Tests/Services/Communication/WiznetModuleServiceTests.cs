using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using FireDetectionTemplate.Services.Communication.Modules;
using FireDetectionTemplate.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireDetectionTemplate.Tests.Services.Communication;

/// <summary>가짜 모듈로 위즈넷 명령 규격과 읽기·저장 순서를 확인합니다. 실제 네트워크는 쓰지 않습니다.</summary>
public class WiznetModuleServiceTests
{
    private const string Mac = "0008DC0D0A01"; // 줄바꿈 값(0D 0A)이 들어간 MAC
    private readonly FakeModule _module = new();

    private WiznetModuleService Service(params ModuleAdapter[] adapters) => new(
        () => adapters.Length == 0 ? [ModuleSamples.Lan] : adapters,
        address => address.ToString() == "10.0.0.1" ? throw new SocketException() : new FakeSocket(_module),
        new ModuleTiming(TimeSpan.FromMilliseconds(40), TimeSpan.Zero, TimeSpan.Zero),
        NullLogger<WiznetModuleService>.Instance);

    [Fact]
    public void 프레임은_MAC과_검색_ID_명령_순서다()
    {
        byte[] frame = WiznetProtocol.BuildFrame(Mac, "", ["LI", "RP5000"]);
        Assert.Equal("MA"u8.ToArray(), frame[..2]);
        Assert.Equal(Convert.FromHexString(Mac), frame[2..8]);
        Assert.Equal("\r\nPW \r\nLI\r\nRP5000\r\n", Encoding.ASCII.GetString(frame[8..]));
    }

    [Fact]
    public void 줄바꿈이_든_값은_보내지_않는다()
        => Assert.Throws<ArgumentException>(() => WiznetProtocol.BuildFrame(Mac, "", ["RHa\r\nRT"]));

    [Fact]
    public void MAC에_줄바꿈_값이_있어도_응답을_읽는다()
    {
        var reply = WiznetProtocol.ParseReply(WiznetProtocol.BuildFrame(Mac, "", ["LI192.168.0.5"]));
        Assert.Equal(Mac, reply!.Mac);
        Assert.Equal("192.168.0.5", reply.Get("LI"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("MA")]
    [InlineData("(0010113...)")]
    [InlineData("MA123456\r\nLI1.1.1.1\r\n")]
    public void 규격_외_응답은_버린다(string text) => Assert.Null(WiznetProtocol.ParseReply(Encoding.ASCII.GetBytes(text)));

    [Fact]
    public async Task 여러_어댑터로_답해도_한_번만_나오고_대역이_맞는_어댑터를_쓴다()
    {
        var other = new ModuleAdapter("Wi-Fi", IPAddress.Parse("172.16.0.3"), IPAddress.Parse("255.255.255.0"), true);
        var broken = new ModuleAdapter("고장", IPAddress.Parse("10.0.0.1"), IPAddress.Parse("255.0.0.0"), false);

        var found = Assert.Single(await Service(broken, other, ModuleSamples.Lan).SearchAsync(""));

        Assert.Equal(ModuleSamples.Lan, found.Adapter);
        Assert.Equal("WIZ107SR", found.Model);
        Assert.Equal("00:08:DC:0D:0A:01", found.MacText);
    }

    [Fact]
    public async Task 모르는_명령을_만나면_그것만_빼고_다시_읽는다()
    {
        _module.Values.Remove("GW");
        _module.Values.Remove("KI");

        var values = await Service().ReadAsync(ModuleSamples.Module(Mac));

        Assert.Equal(ModuleSettings.All.Count - 2, values.Count);
        Assert.False(values.ContainsKey("GW"));
        Assert.Equal("115200", ModuleSettings.All.Single(s => s.Code == "BR").Choices![int.Parse(values["BR"])]);
    }

    [Fact]
    public async Task 응답이_한_번_빠져도_다시_묻는다()
    {
        _module.DropNext = 2;
        Assert.Equal(ModuleSettings.All.Count, (await Service().ReadAsync(ModuleSamples.Module(Mac))).Count);
    }

    [Fact]
    public async Task 계속_응답이_없으면_시간_초과다()
    {
        _module.DropNext = int.MaxValue;
        await Assert.ThrowsAsync<TimeoutException>(() => Service().ReadAsync(ModuleSamples.Module(Mac)));
    }

    [Fact]
    public async Task 저장은_바뀐_값과_저장_재시작을_한_번에_보내고_다시_읽는다()
    {
        var result = await Service().SaveAsync(ModuleSamples.Module(Mac), new Dictionary<string, string> { ["RH"] = "192.168.0.10", ["RP"] = "5000" });

        Assert.Equal(["RH192.168.0.10", "RP5000", "SV", "RT"], _module.Requests[0]);
        Assert.Empty(result.Mismatched);
        Assert.Empty(result.Errors);
        Assert.Equal("5000", result.Values!["RP"]);
    }

    [Fact]
    public async Task 저장_패킷이_사라지면_반영_안_된_항목으로_알린다()
    {
        _module.DropNext = 1;
        var result = await Service().SaveAsync(ModuleSamples.Module(Mac), new Dictionary<string, string> { ["RP"] = "5000" });
        Assert.Equal(["RP"], result.Mismatched);
    }

    [Fact]
    public async Task 모듈이_거부한_명령을_알린다()
    {
        _module.Values.Remove("KA");
        var result = await Service().SaveAsync(ModuleSamples.Module(Mac), new Dictionary<string, string> { ["KA"] = "1" });
        Assert.Equal(["ERNOCOMMAND:KA"], result.Errors);
    }

    [Fact]
    public async Task 자동_IP면_모듈이_바꾼_주소를_오류로_보지_않는다()
    {
        _module.AfterReboot = v => v["LI"] = "192.168.0.200";
        var result = await Service().SaveAsync(ModuleSamples.Module(Mac), new Dictionary<string, string> { ["IM"] = "1", ["LI"] = "192.168.0.5" });
        Assert.Empty(result.Mismatched);
        Assert.Equal("192.168.0.200", result.Values!["LI"]);
    }

    [Fact]
    public async Task 재시작_뒤_응답이_없으면_확인_못_함으로_돌려준다()
    {
        _module.AfterReboot = _ => _module.DropNext = int.MaxValue;
        var result = await Service().SaveAsync(ModuleSamples.Module(Mac), new Dictionary<string, string> { ["RP"] = "5000" });
        Assert.Null(result.Values);
    }

    private sealed class FakeModule
    {
        public Dictionary<string, string> Values { get; } = new(ModuleSamples.Values())
        {
            ["MC"] = "00:08:DC:0D:0A:01", ["VR"] = "4.06", ["MN"] = "WIZ107SR", ["ST"] = "OPEN",
        };
        public List<string[]> Requests { get; } = [];
        public int DropNext { get; set; }
        public Action<Dictionary<string, string>>? AfterReboot { get; set; }

        public byte[]? Handle(byte[] frame)
        {
            lock (Values)
            {
                if (DropNext > 0)
                {
                    DropNext--;
                    return null;
                }

                string mac = Convert.ToHexString(frame, 2, 6);
                if (mac != Mac && mac != WiznetProtocol.BroadcastMac) return null;

                string[] commands = Encoding.ASCII.GetString(frame, 10, frame.Length - 10).Split("\r\n", StringSplitOptions.RemoveEmptyEntries)[1..];
                Requests.Add(commands);
                var lines = new List<string>();
                foreach (string command in commands)
                {
                    string code = command[..2];
                    if (code == "SV") continue;
                    if (code == "RT")
                    {
                        AfterReboot?.Invoke(Values);
                        break;
                    }
                    if (!Values.ContainsKey(code))
                    {
                        lines.Add("ERNOCOMMAND:" + code); // 실제 모듈처럼 여기서 멈춘다
                        break;
                    }
                    if (command.Length > 2) Values[code] = command[2..];
                    else lines.Add(code + Values[code]);
                }
                return lines.Count == 0 ? null : WiznetProtocol.BuildFrame(Mac, "", lines);
            }
        }
    }

    private sealed class FakeSocket(FakeModule module) : IModuleSocket
    {
        private readonly Channel<byte[]> _replies = Channel.CreateUnbounded<byte[]>();

        public Task SendAsync(byte[] frame, CancellationToken cancellationToken)
        {
            if (module.Handle(frame) is { } reply) _replies.Writer.TryWrite(reply);
            return Task.CompletedTask;
        }

        public Task<byte[]> ReceiveAsync(CancellationToken cancellationToken) => _replies.Reader.ReadAsync(cancellationToken).AsTask();
        public void Dispose() { }
    }
}

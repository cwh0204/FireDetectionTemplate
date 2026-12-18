using System.Globalization;
using System.Text;

namespace CrpSimulator;

/// <summary>
/// <c>run</c> 중에 콘솔로 입력한 명령을 보드에 반영합니다.
/// </summary>
public sealed class SimulatorCommands
{
    public const string HelpText = """
        명령 (구역은 1부터, 연은 1부터, 단은 0부터)
          smoke  <구역> <연> <단>          연기 감지 (상태 1)
          heat   <구역> <연> <단> <온도>   온도 고정 (상태 0)
          fault  <구역> <연> <단> [코드]   고장 (기본 6, 6~9)
          offline <구역> <연> <단>         감지기 두절 (상태 3)
          reset  <구역> <연> <단>          리셋중 (상태 5)
          code   <구역> <연> <단> <코드>   상태 코드 직접 지정 (0~9)
          clear  <구역> <연> <단> | all    정상으로 되돌리기
          drop   <보드ID> <초>             연결을 끊고 그 시간 뒤 다시 접속
          silent <보드ID> <초>             연결은 유지하고 그 시간 동안 보내지 않기
          garbage <보드ID>                 깨진 프레임·64KB 초과·찌꺼기 보내기
          status                           보드별 연결 상태
          help                             이 도움말
          quit                             종료
        """;

    private readonly SimLayout _layout;
    private readonly IReadOnlyDictionary<string, FakeCrpBoard> _boards;

    public SimulatorCommands(SimLayout layout, IEnumerable<FakeCrpBoard> boards)
    {
        _layout = layout;
        _boards = boards.ToDictionary(b => b.Board.BoardId);
    }

    /// <returns>사용자에게 보여 줄 결과</returns>
    public string Execute(string line)
    {
        string[] args = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (args.Length == 0) return string.Empty;

        string command = args[0].ToLowerInvariant();
        return command switch
        {
            "smoke" => SetPoint(args, 4, code: 1, temperature: null, "연기 감지"),
            "heat" => Heat(args),
            "fault" => Fault(args),
            "offline" => SetPoint(args, 4, code: 3, temperature: null, "감지기 두절"),
            "reset" => SetPoint(args, 4, code: 5, temperature: null, "리셋중"),
            "code" => Code(args),
            "clear" => Clear(args),
            "drop" => Drop(args),
            "silent" => SilentCommand(args),
            "garbage" => Garbage(args),
            "status" => Status(),
            "help" or "?" => HelpText,
            _ => $"알 수 없는 명령: {args[0]} (help 입력)",
        };
    }

    private string Heat(string[] args)
    {
        if (args.Length != 5 || !TryParseDouble(args[4], out double temperature))
            return "사용법: heat <구역> <연> <단> <온도>";
        if (temperature is < 0 or > CrpFrameBuilder.MaxTemperature)
            return $"온도는 0~{CrpFrameBuilder.MaxTemperature}℃입니다 (CRP 3자리).";
        return SetPoint(args, 5, code: 0, temperature, $"{temperature:0.0}℃");
    }

    private string Fault(string[] args)
    {
        int code = 6;
        if (args.Length == 5 && (!int.TryParse(args[4], out code) || code is < 6 or > 9))
            return "고장 코드는 6~9입니다.";
        return SetPoint(args, args.Length == 5 ? 5 : 4, code, temperature: null, $"고장 (코드 {code})");
    }

    private string Code(string[] args)
    {
        if (args.Length != 5 || !int.TryParse(args[4], out int code) || code is < 0 or > 9)
            return "사용법: code <구역> <연> <단> <코드 0~9>";
        return SetPoint(args, 5, code, temperature: null, $"상태 코드 {code}");
    }

    private string SetPoint(string[] args, int expectedLength, int code, double? temperature, string description)
    {
        if (args.Length != expectedLength)
            return $"사용법: {args[0]} <구역> <연> <단>{(expectedLength > 4 ? " <값>" : "")}";
        if (!TryLocate(args, out var address, out string error))
            return error;

        _boards[address.Board.BoardId].SetPoint(address.PointIndex, code, temperature);
        return $"{Describe(address)}: {description}";
    }

    private string Clear(string[] args)
    {
        if (args.Length == 2 && args[1].Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var board in _boards.Values) board.ClearAll();
            return "모든 감지기를 정상으로 되돌림";
        }

        if (args.Length != 4)
            return "사용법: clear <구역> <연> <단> 또는 clear all";
        if (!TryLocate(args, out var address, out string error))
            return error;

        _boards[address.Board.BoardId].ClearPoint(address.PointIndex);
        return $"{Describe(address)}: 정상으로 되돌림";
    }

    private string Drop(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[2], out int seconds) || seconds < 1)
            return "사용법: drop <보드ID> <초 (1 이상)>";
        if (!_boards.TryGetValue(args[1], out var board))
            return UnknownBoard(args[1]);

        board.Drop(seconds);
        return $"보드 {board.Board.BoardId}: 연결을 끊고 {seconds}초 뒤 다시 접속";
    }

    private string SilentCommand(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[2], out int seconds) || seconds < 0)
            return "사용법: silent <보드ID> <초 (0이면 바로 재개)>";
        if (!_boards.TryGetValue(args[1], out var board))
            return UnknownBoard(args[1]);

        board.SetSilent(seconds);
        return seconds == 0
            ? $"보드 {board.Board.BoardId}: 송신 재개"
            : $"보드 {board.Board.BoardId}: {seconds}초 동안 보내지 않음 (연결 유지)";
    }

    private string Garbage(string[] args)
    {
        if (args.Length != 2)
            return "사용법: garbage <보드ID>";
        if (!_boards.TryGetValue(args[1], out var board))
            return UnknownBoard(args[1]);

        var items = GarbageFrames.Create(board.BuildFrame());
        foreach (var (_, data) in items) board.EnqueueGarbage(data);
        return $"보드 {board.Board.BoardId}: 다음 송신 때 보냄 - " + string.Join(", ", items.Select(i => i.Description));
    }

    private string Status()
    {
        var sb = new StringBuilder();
        int connected = _boards.Values.Count(b => b.Connected);
        sb.AppendLine($"프로필 {_layout.Profile.Name}: 보드 {_boards.Count}대 중 {connected}대 연결, 감지기 {_layout.Profile.DetectorCount:N0}개");
        sb.AppendLine("보드  구역  연      연결  보낸프레임  접속횟수  접속실패  고정칸  비고");
        foreach (var board in _boards.Values.OrderBy(b => b.Board.BoardId, StringComparer.Ordinal))
        {
            var b = board.Board;
            string bays = $"{b.FirstBay}~{b.FirstBay + b.BayCount - 1}";
            string note = string.Join(" ", new[] { board.Fragmented ? "나눠보냄" : null, board.Silent ? "송신멈춤" : null }.Where(s => s != null));
            sb.AppendLine($"{b.BoardId}   {b.ZoneNumber,2}   {bays,-7} {(board.Connected ? "O" : "X"),2}  {board.FramesSent,10}  {board.ConnectCount,8}  {board.ConnectFailures,8}  {board.OverrideCount,6}  {note}");
        }
        return sb.ToString().TrimEnd();
    }

    private bool TryLocate(string[] args, out SimPointAddress address, out string error)
    {
        address = default;
        if (!int.TryParse(args[1], out int zone) || !int.TryParse(args[2], out int bay) || !int.TryParse(args[3], out int level))
        {
            error = "구역·연·단은 숫자로 입력하세요.";
            return false;
        }
        return _layout.TryLocate(zone, bay, level, out address, out error);
    }

    private string Describe(SimPointAddress address)
    {
        var zone = _layout.Profile.Zones[address.Board.ZoneNumber - 1];
        int bay = address.Board.FirstBay + address.LocalBay - 1;
        return $"{zone.Name} {bay}연 {address.Level}단 (보드 {address.Board.BoardId} {address.PointIndex}번 칸)";
    }

    private string UnknownBoard(string id)
        => $"보드 {id}는 없습니다 ({_boards.Keys.Order(StringComparer.Ordinal).First()}~{_boards.Keys.Order(StringComparer.Ordinal).Last()} 중 status로 확인).";

    private static bool TryParseDouble(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}

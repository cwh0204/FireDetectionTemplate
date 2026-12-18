using System.Text;
using CrpSimulator;
using FireDetectionTemplate.Services;
using FireDetectionTemplate.Services.Configuration;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

const string Usage = """
    CrpSimulator <명령> [옵션]

      seed-config   프로필 배치(채널·구역·보드)를 앱 DB에 써 넣기 (앱이 꺼져 있어야 함)
                    --profile small|scale  --port 5000  --db <app.duckdb 경로>
      run           가짜 CRP 보드를 띄워 앱에 접속 (실행 중 help로 명령 목록 확인)
                    --profile small|scale  --host 127.0.0.1  --port 5000
                    --interval <ms, 기본 4000>  --duration <분, 기본 0 = quit 입력까지>
      frame         프레임 1개를 화면에 출력 (형식 확인용)  --profile small|scale
      profiles      프로필 목록

    프로필
      small   1구역 70연×13단 (보드 5대, 감지기 910개)
      scale   6구역 감지기 5,560개 (보드 28대)

    --db를 생략하면 시뮬레이터 폴더의 Data\app.duckdb, 없으면 같은 빌드 구성의 앱 출력 폴더를 찾습니다.
    """;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine(Usage);
    return 0;
}

var options = ParseOptions(args.Skip(1).ToArray());
string Get(string key, string fallback) => options.TryGetValue(key, out var v) ? v : fallback;
int GetInt(string key, int fallback) => options.TryGetValue(key, out var v) && int.TryParse(v, out int n) ? n : fallback;

var profile = SimulatorProfile.Find(Get("profile", "small"));
if (profile == null)
{
    Console.Error.WriteLine($"알 수 없는 프로필: {Get("profile", "")} (small, scale 중 선택)");
    return 2;
}

int port = GetInt("port", 5000);
if (port is < 1 or > 65535)
{
    Console.Error.WriteLine("포트는 1~65535입니다.");
    return 2;
}

try
{
    switch (args[0].ToLowerInvariant())
    {
        case "seed-config":
            return SeedConfig(profile, port, options.GetValueOrDefault("db"));

        case "run":
            return await RunAsync(profile, Get("host", "127.0.0.1"), port,
                TimeSpan.FromMilliseconds(Math.Max(100, GetInt("interval", 4000))), GetInt("duration", 0));

        case "frame":
        {
            var layout = new SimLayout(profile);
            var board = new FakeCrpBoard(layout.Boards[0], "127.0.0.1", port, TimeSpan.FromSeconds(4), fragmented: false, seed: 1);
            string frame = board.BuildFrame();
            Console.WriteLine($"보드 {board.Board.BoardId} ({board.Board.BayCount}연×{board.Board.LevelCount}단), {frame.Length}자");
            Console.WriteLine(frame.Length <= 120 ? frame : $"{frame[..60]} ... {frame[^24..]}");
            return 0;
        }

        case "profiles":
            foreach (var p in SimulatorProfile.All)
            {
                Console.WriteLine($"{p.Name,-6} {p.Description} - 구역 {p.Zones.Count}개, 보드 {p.BoardCount}대, 감지기 {p.DetectorCount:N0}개");
            }
            return 0;

        default:
            Console.Error.WriteLine($"알 수 없는 명령: {args[0]}");
            Console.Error.WriteLine(Usage);
            return 2;
    }
}
catch (ConfigValidationException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 3;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"{args[0]} 실패: {ex}");
    return 3;
}

static int SeedConfig(SimulatorProfile profile, int port, string? databasePath)
{
    if (ConfigSeeder.IsAppRunning())
    {
        Console.Error.WriteLine("앱이 실행 중입니다. 앱을 종료한 뒤 다시 실행하세요 (실행 중에는 DB 파일이 잠겨 있음).");
        return 4;
    }

    databasePath ??= FindAppDatabase();
    if (databasePath == null)
    {
        Console.Error.WriteLine("앱 DB 위치를 찾지 못했습니다. --db <app.duckdb 경로>로 지정하세요.");
        return 2;
    }

    databasePath = Path.GetFullPath(databasePath);
    var result = ConfigSeeder.Seed(databasePath, profile, port, TimeProvider.System);

    Console.WriteLine($"앱 DB에 '{profile.Name}' 프로필을 저장했습니다: {databasePath}");
    if (result.BackupPath != null) Console.WriteLine($"기존 DB 백업: {result.BackupPath}");
    var channel = result.Saved.Channels[0];
    Console.WriteLine($"채널: {channel.Name} (TCP 서버, 포트 {channel.Port}, 두절 {channel.OfflineTimeoutSeconds}초)");
    foreach (var zone in result.Saved.Zones)
    {
        Console.WriteLine($"  {zone.Name}: {zone.BayCount}연×{zone.LevelCount}단, 보드 {string.Join(",", zone.BoardIds)}");
    }
    Console.WriteLine($"합계: 구역 {result.Saved.Zones.Count}개, 감지기 {result.Saved.TotalDetectorCount:N0}개");
    return 0;
}

static string? FindAppDatabase()
{
    if (File.Exists(AppPaths.AppDatabasePath)) return AppPaths.AppDatabasePath;

    // 개발 중: Tools\CrpSimulator\bin\<구성>\<대상 프레임워크>\ → FireDetectionTemplate\bin\<구성>\<대상 프레임워크>\
    var tfmDirectory = new DirectoryInfo(AppPaths.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
    var configurationDirectory = tfmDirectory.Parent;
    var repositoryRoot = configurationDirectory?.Parent?.Parent?.Parent?.Parent;
    if (configurationDirectory == null || repositoryRoot == null) return null;

    string appDirectory = Path.Combine(repositoryRoot.FullName, "FireDetectionTemplate", "bin", configurationDirectory.Name, tfmDirectory.Name);
    return File.Exists(Path.Combine(appDirectory, "FireDetectionTemplate.exe"))
        ? Path.Combine(appDirectory, "Data", "app.duckdb")
        : null;
}

static async Task<int> RunAsync(SimulatorProfile profile, string host, int port, TimeSpan interval, int durationMinutes)
{
    var layout = new SimLayout(profile);

    // 몇 대는 프레임을 잘게 나눠 보내 앱의 프레임 조립을 계속 확인한다.
    var boards = layout.Boards
        .Select((b, i) => new FakeCrpBoard(b, host, port, interval, fragmented: i % 7 == 3, seed: 1000 + i))
        .ToList();
    var commands = new SimulatorCommands(layout, boards);

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };
    if (durationMinutes > 0) cts.CancelAfter(TimeSpan.FromMinutes(durationMinutes));

    Console.WriteLine($"시작: 프로필 {profile.Name} ({profile.Description}), 보드 {boards.Count}대, 감지기 {profile.DetectorCount:N0}개");
    Console.WriteLine($"대상 {host}:{port}, 송신 주기 {interval.TotalMilliseconds:0}ms, 나눠 보내는 보드: {string.Join(",", boards.Where(b => b.Fragmented).Select(b => b.Board.BoardId))}");
    Console.WriteLine("명령 목록은 help, 종료는 quit 또는 Ctrl+C");

    var boardTasks = boards.Select(b => Task.Run(() => b.RunAsync(cts.Token))).ToList();
    var monitorTask = MonitorConnectionsAsync(boards, cts.Token);
    // Console.ReadLine은 취소할 수 없으므로 백그라운드 스레드에 두고 기다리지 않는다 (프로세스 종료 시 함께 끝남).
    _ = Task.Factory.StartNew(() => ReadCommands(commands, cts), TaskCreationOptions.LongRunning);

    try
    {
        await Task.Delay(Timeout.Infinite, cts.Token);
    }
    catch (OperationCanceledException)
    {
    }

    await Task.WhenAll(boardTasks);
    await monitorTask;

    long frames = boards.Sum(b => b.FramesSent);
    Console.WriteLine($"종료: 보낸 프레임 {frames:N0}건, 접속 {boards.Sum(b => b.ConnectCount):N0}회, 접속 실패 {boards.Sum(b => b.ConnectFailures):N0}회");
    return 0;
}

static void ReadCommands(SimulatorCommands commands, CancellationTokenSource cts)
{
    while (!cts.IsCancellationRequested)
    {
        string? line = Console.ReadLine();
        if (line == null) return; // 입력이 닫힘 (리디렉션 끝). --duration 또는 Ctrl+C까지 계속 보낸다.

        line = line.Trim();
        if (line.Length == 0) continue;
        if (line is "quit" or "exit" or "q")
        {
            cts.Cancel();
            return;
        }

        string output = commands.Execute(line);
        if (output.Length > 0) Console.WriteLine(output);
    }
}

/// <summary>연결된 보드 수가 바뀔 때만 한 줄 남긴다 (28대 접속 로그로 화면이 차지 않게).</summary>
static async Task MonitorConnectionsAsync(IReadOnlyList<FakeCrpBoard> boards, CancellationToken cancellationToken)
{
    int last = -1;
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
    try
    {
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            int connected = boards.Count(b => b.Connected);
            if (connected == last) continue;

            last = connected;
            string disconnected = connected == boards.Count
                ? ""
                : " - 끊김: " + string.Join(",", boards.Where(b => !b.Connected).Select(b => b.Board.BoardId).Take(10)) + (boards.Count - connected > 10 ? " …" : "");
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 연결 {connected}/{boards.Count}{disconnected}");
        }
    }
    catch (OperationCanceledException)
    {
    }
}

static Dictionary<string, string> ParseOptions(string[] a)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < a.Length; i++)
    {
        if (!a[i].StartsWith("--", StringComparison.Ordinal)) continue;
        string key = a[i][2..];
        result[key] = i + 1 < a.Length && !a[i + 1].StartsWith("--", StringComparison.Ordinal) ? a[++i] : "true";
    }
    return result;
}

using System.Text;

namespace CrpSimulator;

/// <summary>
/// 앱이 버려야 하는 데이터 묶음입니다. 보낸 뒤에도 정상 프레임은 계속 받아야 합니다.
/// </summary>
public static class GarbageFrames
{
    /// <summary>앱의 프레임 추출 버퍼 상한(64KB)보다 긴 프레임 길이</summary>
    public const int OverflowLength = 70_000;

    public static IReadOnlyList<(string Description, byte[] Data)> Create(string validFrame)
    {
        return
        [
            ("괄호 없는 찌꺼기", Encoding.ASCII.GetBytes("NOISE\r\n\0\x01\x02 no parenthesis")),
            ("닫는 괄호 없이 64KB 초과", Encoding.ASCII.GetBytes("(" + new string('9', OverflowLength))),
            ("중간이 잘린 프레임", Encoding.ASCII.GetBytes(validFrame[..(validFrame.Length / 2)] + ")")),
            ("칸 정렬이 어긋난 프레임 (1자 끼어듦)", Encoding.ASCII.GetBytes(validFrame.Insert(20, "7"))),
            ("빈 프레임", Encoding.ASCII.GetBytes("()(,)(101,)")),
        ];
    }
}

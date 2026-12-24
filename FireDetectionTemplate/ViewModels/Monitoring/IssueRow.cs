using System.Collections.ObjectModel;
using FireDetectionTemplate.Models.Monitoring;

namespace FireDetectionTemplate.ViewModels.Monitoring;

/// <summary>"확인할 곳" 목록 한 줄의 표시</summary>
/// <param name="Title">구역 이름까지 넣은 위치 (예: "구역 4, 21연 6단")</param>
/// <param name="SubText">원인과 지난 시간 (예: "고온 · 3분 전")</param>
/// <param name="IsSelected">구역 상세에서 지금 보고 있는 칸의 줄</param>
public sealed record IssueRow(ZoneIssue Issue, string Title, string SubText, bool IsSelected = false)
{
    public DetectorStatus Status => Issue.Status;

    /// <summary>지난 시간. 줄이 1초마다 바뀌지 않게 1분 단위로만 보여 준다.</summary>
    public static string AgoText(TimeSpan ago) => ago.TotalMinutes < 1 ? "방금"
        : ago.TotalHours < 1 ? $"{(int)ago.TotalMinutes}분 전"
        : ago.TotalDays < 1 ? $"{(int)ago.TotalHours}시간 전"
        : $"{(int)ago.TotalDays}일 전";

    /// <summary>바뀐 줄만 갈아 끼운다 (목록 스크롤 위치가 유지되게).</summary>
    public static void Sync(ObservableCollection<IssueRow> target, IReadOnlyList<IssueRow> source)
    {
        for (int i = 0; i < source.Count; i++)
        {
            if (i >= target.Count) target.Add(source[i]);
            else if (target[i] != source[i]) target[i] = source[i];
        }
        while (target.Count > source.Count) target.RemoveAt(target.Count - 1);
    }
}

/// <summary>상태판 위쪽 전체 현황 하나 (예: 화재 2)</summary>
public sealed record StatusTotal(DetectorStatus Status, string Name, int Count);

/// <summary>격자에서 누른 칸 (구역이 하나일 때 상태판에서 바로 칸을 엶)</summary>
public sealed record ZoneCell(ZoneMonitorViewModel Zone, int Index);
using FireDetectionTemplate.Models.Configuration;

namespace FireDetectionTemplate.Tests.Models;

public sealed class CrpLimitsTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(16, 1)]
    [InlineData(17, 2)]
    [InlineData(32, 2)]
    [InlineData(54, 4)]
    [InlineData(70, 5)]
    public void 연_수에_필요한_보드_수(int bays, int expectedBoards)
    {
        Assert.Equal(expectedBoards, CrpLimits.RequiredBoardCount(bays));
    }

    [Theory]
    [InlineData(0, 70, 1, 16)]
    [InlineData(1, 70, 17, 32)]
    [InlineData(4, 70, 65, 70)] // 마지막 보드는 구역 연 수에서 잘린다
    [InlineData(0, 5, 1, 5)]
    public void 보드가_맡는_연_범위(int boardIndex, int bays, int first, int last)
    {
        Assert.Equal((first, last), CrpLimits.BayRangeOfBoard(boardIndex, bays));
    }
}

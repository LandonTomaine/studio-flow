using BookDesk.Domain;
using Xunit;

namespace BookDesk.Tests;

public sealed class LoanPolicyTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void Policy_ShouldAllowBorrowing_WhenBelowTheActiveLimit(int activeLoans, bool expected) =>
        Assert.Equal(expected, LoanPolicy.CanBorrow(activeLoans));

    [Fact]
    public void DueDate_ShouldAddFourteenCalendarDays_WhenCrossingAMonth() =>
        Assert.Equal(new DateOnly(2027, 1, 8), LoanPolicy.DueDate(new DateOnly(2026, 12, 25)));
}

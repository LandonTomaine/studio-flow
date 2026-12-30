namespace BookDesk.Domain;

public static class LoanPolicy
{
    public const int MaximumActiveLoans = 3;

    public static bool CanBorrow(int activeLoans) => activeLoans < MaximumActiveLoans;

    public static DateOnly DueDate(DateOnly borrowedOn) => borrowedOn.AddDays(14);
}

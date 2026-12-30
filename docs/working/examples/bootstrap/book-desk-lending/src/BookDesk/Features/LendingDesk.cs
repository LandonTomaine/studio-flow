using BookDesk.Domain;
using BookDesk.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BookDesk.Features;

public sealed record Availability(string CopyId, string Title, bool OnShelf);

public sealed record LoanDecision(bool Accepted, string Message);

public sealed class LendingDesk(BookDeskDb db)
{
    public Availability[] Catalogue() =>
        db.Copies.AsNoTracking().OrderBy(copy => copy.Id)
            .Select(copy => new Availability(copy.Id, copy.Title,
                !db.Loans.Any(loan => loan.CopyId == copy.Id && loan.ReturnedOn == null)))
            .ToArray();

    public LoanDecision Borrow(string copyId, string memberId, DateOnly today)
    {
        using var transaction = db.Database.BeginTransaction();

        if (!db.Copies.Any(copy => copy.Id == copyId))
            return new(false, $"Copy {copyId} not found. Run catalogue for copy IDs.");
        if (!db.Members.Any(member => member.Id == memberId))
            return new(false, "Member not found. Use a known member ID (try demo-reader).");

        var active = db.Loans.Where(loan => loan.ReturnedOn == null);
        if (active.Any(loan => loan.CopyId == copyId))
            return new(false, "Copy is already on loan. Choose an on-shelf copy.");
        if (!LoanPolicy.CanBorrow(active.Count(loan => loan.MemberId == memberId)))
            return new(false, "Member already has three active loans. Return a copy before borrowing another.");

        var due = LoanPolicy.DueDate(today);
        db.Loans.Add(new Loan { CopyId = copyId, MemberId = memberId, BorrowedOn = today, DueOn = due });
        db.SaveChanges();
        transaction.Commit();
        return new(true, $"{copyId} checked out to {memberId}; due {due:yyyy-MM-dd}.");
    }

    public LoanDecision Return(string copyId, DateOnly today)
    {
        using var transaction = db.Database.BeginTransaction();
        var loan = db.Loans.SingleOrDefault(loan => loan.CopyId == copyId && loan.ReturnedOn == null);
        if (loan is null)
            return new(false, "No active loan for that copy. Check the copy ID in catalogue.");
        if (today < loan.BorrowedOn)
            return new(false, "The return predates this loan. Check the desk computer's date.");

        loan.ReturnedOn = today;
        db.SaveChanges();
        transaction.Commit();
        return new(true, $"{copyId} returned; now on shelf.");
    }
}

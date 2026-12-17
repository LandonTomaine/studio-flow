using BookDesk.Features;
using BookDesk.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BookDesk.Tests;

public sealed class LendingDeskTests
{
    private static readonly DateOnly Today = new(2026, 12, 13);

    [Fact]
    public void Borrow_ShouldDecline_WhenCopyIsAlreadyOnLoan() =>
        WithDb((db, desk) =>
        {
            Assert.True(desk.Borrow("ATLAS-1", "demo-reader", Today).Accepted);
            Assert.False(desk.Borrow("ATLAS-1", "other-reader", Today).Accepted);
            Assert.Single(db.Loans);
        });

    [Fact]
    public void Return_ShouldAllowNewLoan_WhenFirstLoanIsClosed() =>
        WithDb((db, desk) =>
        {
            Assert.True(desk.Borrow("ATLAS-1", "demo-reader", Today).Accepted);
            Assert.True(desk.Return("ATLAS-1", Today.AddDays(1)).Accepted);
            Assert.True(desk.Borrow("ATLAS-1", "other-reader", Today.AddDays(1)).Accepted);
            Assert.Equal(2, db.Loans.Count());
            Assert.Single(db.Loans, loan => loan.ReturnedOn == null);
        });

    [Fact]
    public void Borrow_ShouldLeaveCopyOnShelf_WhenMemberHitsTheLimit() =>
        WithDb((db, desk) =>
        {
            foreach (var id in new[] { "ATLAS-1", "ATLAS-2", "MAP-1" })
                Assert.True(desk.Borrow(id, "demo-reader", Today).Accepted);
            Assert.False(desk.Borrow("FIELD-1", "demo-reader", Today).Accepted);
            Assert.Contains(desk.Catalogue(), copy => copy.CopyId == "FIELD-1" && copy.OnShelf);
            Assert.Equal(3, db.Loans.Count());
        });

    [Fact]
    public void Database_ShouldRejectASecondActiveLoan_WhenTheHandlerIsBypassed() =>
        WithDb((db, desk) =>
        {
            Assert.True(desk.Borrow("ATLAS-1", "demo-reader", Today).Accepted);
            db.Loans.Add(new Loan
            {
                CopyId = "ATLAS-1",
                MemberId = "other-reader",
                BorrowedOn = Today,
                DueOn = Today.AddDays(14)
            });
            Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        });

    private static void WithDb(Action<BookDeskDb, LendingDesk> test)
    {
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        using var db = new BookDeskDb(new DbContextOptionsBuilder<BookDeskDb>().UseSqlite(connection).Options);
        db.Database.Migrate();
        test(db, new LendingDesk(db));
    }
}

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BookDesk.Persistence;

public sealed class BookDeskDb(DbContextOptions<BookDeskDb> options) : DbContext(options)
{
    public DbSet<BookCopy> Copies => Set<BookCopy>();
    public DbSet<Member> Members => Set<Member>();
    public DbSet<Loan> Loans => Set<Loan>();

    public static BookDeskDb Open(string path) =>
        new(new DbContextOptionsBuilder<BookDeskDb>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString())
            .Options);

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<BookCopy>().HasData(
            new BookCopy("ATLAS-1", "Ocean Atlas"), new BookCopy("ATLAS-2", "Ocean Atlas"),
            new BookCopy("MAP-1", "Map Room"), new BookCopy("FIELD-1", "Field Notes"));
        model.Entity<Member>().HasData(new Member("demo-reader"), new Member("other-reader"));

        var loan = model.Entity<Loan>();
        loan.HasOne<BookCopy>().WithMany().HasForeignKey(x => x.CopyId).OnDelete(DeleteBehavior.Restrict);
        loan.HasOne<Member>().WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
        loan.HasIndex(x => x.CopyId).IsUnique().HasFilter("ReturnedOn IS NULL");
    }
}

public sealed class BookDeskDbFactory : IDesignTimeDbContextFactory<BookDeskDb>
{
    public BookDeskDb CreateDbContext(string[] args) => BookDeskDb.Open("bookdesk.db");
}

public sealed record BookCopy(string Id, string Title);

public sealed record Member(string Id);

public sealed class Loan
{
    public long Id { get; init; }
    public required string CopyId { get; init; }
    public required string MemberId { get; init; }
    public DateOnly BorrowedOn { get; init; }
    public DateOnly DueOn { get; init; }
    public DateOnly? ReturnedOn { get; set; }
}

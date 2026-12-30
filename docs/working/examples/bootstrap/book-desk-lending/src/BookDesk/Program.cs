using BookDesk.Features;
using BookDesk.Persistence;
using Microsoft.EntityFrameworkCore;

const string Usage = "Usage: [--db FILE] catalogue | borrow COPY MEMBER | return COPY";
var remaining = args.AsSpan();
var path = "bookdesk.db";
if (remaining is ["--db", var file, ..])
{
    path = file;
    remaining = remaining[2..];
}

try
{
    return Run(remaining, path);
}
catch (Microsoft.Data.Sqlite.SqliteException exception)
{
    Console.Error.WriteLine($"Can't open or update the database. Check the file path or retry after the other desk closes it. SQLite code: {exception.SqliteErrorCode}.");
    return 2;
}
catch (DbUpdateException)
{
    Console.Error.WriteLine("The database didn't save the loan. Run catalogue and retry only if the copy is on shelf.");
    return 2;
}

static int Run(ReadOnlySpan<string> arguments, string path)
{
    if (arguments is not (["catalogue"] or ["borrow", _, _] or ["return", _]))
    {
        Console.Error.WriteLine(Usage);
        return 1;
    }

    using var db = BookDeskDb.Open(path);
    db.Database.Migrate();
    var desk = new LendingDesk(db);
    var today = DateOnly.FromDateTime(DateTime.Today);
    if (arguments is ["catalogue"])
    {
        foreach (var copy in desk.Catalogue())
            Console.WriteLine($"{copy.CopyId} | {copy.Title} | {(copy.OnShelf ? "On shelf" : "On loan")}");
        return 0;
    }

    var decision = arguments is ["borrow", var copyId, var memberId]
        ? desk.Borrow(copyId, memberId, today)
        : desk.Return(arguments[1], today);
    if (!decision.Accepted)
    {
        Console.Error.WriteLine(decision.Message);
        return 1;
    }

    Console.WriteLine(decision.Message);
    return 0;
}

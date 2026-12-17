using BookDesk.Domain;
using Xunit;

namespace BookDesk.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void Domain_ShouldNotReferencePersistence_WhenInspectingDependencies() =>
        Assert.DoesNotContain(typeof(LoanPolicy).Assembly.GetReferencedAssemblies(), name =>
            name.Name == "BookDesk" || name.Name?.StartsWith("Microsoft.EntityFrameworkCore",
                StringComparison.Ordinal) == true);
}

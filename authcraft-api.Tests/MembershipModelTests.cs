using Domain.Entities;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace authcraft_api.Tests;

public sealed class MembershipModelTests
{
    [Fact]
    public void MembershipPrimaryKeyMatchesTenantScopedDatabaseKey()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=model_test;Trusted_Connection=True")
            .Options;
        using var context = new AppDbContext(options);

        var membershipKey = context.Model.FindEntityType(typeof(Membership))!
            .FindPrimaryKey()!
            .Properties
            .Select(property => property.Name)
            .ToArray();

        Assert.Equal([nameof(Membership.IdentityId), nameof(Membership.TenantId)], membershipKey);
    }
}

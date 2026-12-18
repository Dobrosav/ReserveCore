using ReserveCore.Services;

namespace ReserveCore.Tests.Unit;

public sealed class ResourceRowLockSqlTests
{
    [Fact]
    public void GetResourceLockSql_ForMySqlProvider_ReturnsExactForUpdateStatement()
    {
        var sql = BookingService.GetResourceLockSql("MySql.EntityFrameworkCore");
        Assert.Equal("SELECT Id FROM Resources WHERE Id = @resourceId FOR UPDATE;", sql);
    }
}

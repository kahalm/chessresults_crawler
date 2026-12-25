using ChessResultsCrawler.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace ChessResultsCrawler.Tests.Migrations;

/// <summary>Die Migration darf nach einem abgebrochenen Start ein zweites Mal laufen.</summary>
public class SchachbundRegionStatesTests
{
    [Fact]
    public void Up_CreatesTheTableOnlyIfItIsMissing()
    {
        var operation = Assert.Single(new SchachbundRegionStates().UpOperations);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `SchachbundRegionStates`", Assert.IsType<SqlOperation>(operation).Sql);
    }
}

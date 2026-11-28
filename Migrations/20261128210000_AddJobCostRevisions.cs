using HamiChap_MES_ERP.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace HamiChap_MES_ERP.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261128210000_AddJobCostRevisions")]
public partial class AddJobCostRevisions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("JobCostRevisions", table => new
        {
            Id = table.Column<long>(type: "bigint", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
            SalesOrderId = table.Column<long>(type: "bigint", nullable: false),
            Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
            SourceId = table.Column<long>(type: "bigint", nullable: false),
            Revision = table.Column<int>(type: "int", nullable: false),
            Quantity = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
            UnitRate = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
            Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
            Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
            Reference = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
            RecordedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
            RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
            RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
        }, constraints: table =>
        {
            table.PrimaryKey("PK_JobCostRevisions", x => x.Id);
            table.ForeignKey("FK_JobCostRevisions_SalesOrders_SalesOrderId", x => x.SalesOrderId,
                "SalesOrders", "Id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex("IX_JobCostRevisions_SalesOrderId_Kind_SourceId_Revision", "JobCostRevisions",
            new[] { "SalesOrderId", "Kind", "SourceId", "Revision" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("JobCostRevisions");
}

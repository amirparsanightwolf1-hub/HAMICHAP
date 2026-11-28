using HamiChap_MES_ERP.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace HamiChap_MES_ERP.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261128200000_AddBillableServices")]
public partial class AddBillableServices : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("BillableServices", table => new
        {
            Id = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
            Code = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
            Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
            PersianName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
            IsActive = table.Column<bool>(type: "bit", nullable: false),
            RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
        }, constraints: table => table.PrimaryKey("PK_BillableServices", x => x.Id));
        migrationBuilder.CreateIndex("IX_BillableServices_Code", "BillableServices", "Code", unique: true);
        foreach (var table in new[] { "QuotationLines", "SalesOrderLines", "SalesInvoiceLines" })
        {
            migrationBuilder.AddColumn<int>("BillableServiceId", table, type: "int", nullable: true);
            migrationBuilder.AddColumn<string>("ServiceDescription", table, type: "nvarchar(400)", maxLength: 400, nullable: true);
        }
        migrationBuilder.CreateIndex("IX_QuotationLines_BillableServiceId", "QuotationLines", "BillableServiceId");
        migrationBuilder.AddForeignKey("FK_QuotationLines_BillableServices_BillableServiceId", "QuotationLines", "BillableServiceId", "BillableServices", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        // Internal service categories only; do not infer official tax codes, rates or prices.
        migrationBuilder.Sql("""
            INSERT INTO BillableServices (Code, Name, PersianName, IsActive) VALUES
            (N'PRINT', N'Printing service', N'خدمات چاپ', 1),
            (N'FINISH', N'Finishing service', N'خدمات تکمیلی', 1),
            (N'LAMINATION', N'Lamination service', N'خدمات سلفون', 1),
            (N'DIECUT', N'Die cutting service', N'خدمات دایکات', 1),
            (N'SLIT', N'Slitting and rewinding service', N'خدمات برش و رول‌پیچی', 1),
            (N'BUNDLE', N'Printing and finishing service bundle', N'بسته خدمات چاپ و تکمیلی', 1);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey("FK_QuotationLines_BillableServices_BillableServiceId", "QuotationLines");
        migrationBuilder.DropIndex("IX_QuotationLines_BillableServiceId", "QuotationLines");
        foreach (var table in new[] { "QuotationLines", "SalesOrderLines", "SalesInvoiceLines" })
        {
            migrationBuilder.DropColumn("BillableServiceId", table);
            migrationBuilder.DropColumn("ServiceDescription", table);
        }
        migrationBuilder.DropTable("BillableServices");
    }
}

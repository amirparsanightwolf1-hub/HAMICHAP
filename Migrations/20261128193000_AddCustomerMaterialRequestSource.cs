using HamiChap_MES_ERP.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace HamiChap_MES_ERP.Migrations;
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261128193000_AddCustomerMaterialRequestSource")]
public partial class AddCustomerMaterialRequestSource : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>("UseCustomerStock", "ProductionMaterialRequestLines", type: "bit", nullable: false, defaultValue: false);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("UseCustomerStock", "ProductionMaterialRequestLines");
    }
}

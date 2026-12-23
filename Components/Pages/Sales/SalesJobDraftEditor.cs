using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Customers;
using HamiChap_MES_ERP.Models.Sales;
using HamiChap_MES_ERP.Models.Sales.Enums;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HamiChap_MES_ERP.Components.Pages.Sales;

public abstract class SalesJobDraftEditor : ComponentBase
{
    [Inject] protected IDbContextFactory<ApplicationDbContext> DbFactory { get; set; } = default!;
    [Inject] protected AuthenticationStateProvider Auth { get; set; } = default!;
    [Inject] private ILogger<SalesJobDraftEditor> Logger { get; set; } = default!;

    // Sheet and roll share one account preference, including on read-only jobs.
    private const string PreferenceProvider = "HAMICHAP.Preferences";
    private const string LayoutName = "Sales.JobEditor.Layout.v1";
    private string? layoutUserId;
    protected bool ColumnLayout { get; private set; }
    protected bool SavingLayout { get; private set; }
    protected string? LayoutErrorKey { get; private set; }

    protected async Task LoadLayoutAsync(ApplicationDbContext db, ClaimsPrincipal principal)
    {
        ColumnLayout = false;
        LayoutErrorKey = null;
        layoutUserId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(layoutUserId)) return;

        try
        {
            ColumnLayout = await db.UserTokens.AsNoTracking()
                .AnyAsync(t => t.UserId == layoutUserId && t.LoginProvider == PreferenceProvider &&
                    t.Name == LayoutName && t.Value == "column");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not load the job editor layout");
            LayoutErrorKey = "JobEditorLayoutLoadError";
        }
    }

    protected async Task ChangeLayoutAsync(bool column)
    {
        if (SavingLayout || (ColumnLayout == column && LayoutErrorKey is null)) return;
        ColumnLayout = column;
        SavingLayout = true;
        LayoutErrorKey = null;
        try
        {
            var principal = (await Auth.GetAuthenticationStateAsync()).User;
            var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(userId) || userId != layoutUserId)
                throw new InvalidOperationException("The signed-in account changed.");

            await using var db = await DbFactory.CreateDbContextAsync();
            var token = await db.UserTokens.FindAsync(userId, PreferenceProvider, LayoutName);
            if (token is null)
            {
                token = new IdentityUserToken<string> { UserId = userId, LoginProvider = PreferenceProvider, Name = LayoutName };
                db.UserTokens.Add(token);
            }
            token.Value = column ? "column" : "table";
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not save the job editor layout");
            LayoutErrorKey = "JobEditorLayoutSaveError";
        }
        finally { SavingLayout = false; }
    }

    // The app stores private per-user settings in this table. Keep drafts in their own provider.
    private const string DraftProvider = "HAMICHAP.SalesJobDraft.v1";
    private sealed record DraftScope(string UserId, long RequestId, string Key, string Revision);
    protected sealed record DraftFields(JsonObject Specification, int CustomerId, Customer? NewCustomer,
        JobPantoneInput[] PantoneInputs, DateTime? DeliveryDate, string Notes);
    private sealed record StoredDraft(string Revision, DraftFields Fields);
    private sealed record DraftWrite(DraftScope Scope, string Value);

    private DraftScope? scope;
    private DraftWrite? pending;
    private Task writer = Task.CompletedTask;
    protected enum DraftSaveState { Ready, Saving, Saved, Failed }
    protected DraftSaveState DraftState { get; private set; }
    protected Task FlushDraftAsync() => writer;
    protected abstract DraftFields CaptureDraft();

    protected static IQueryable<SalesRequest> EditorRequests(ApplicationDbContext db) =>
        db.SalesRequests.Include(request => request.Customer)
            .Include(request => request.CreatedByUser)
            .Include(request => request.AssignedToUser)
            .Include(request => request.Lines).ThenInclude(line => line.Item)
            .Include(request => request.Lines).ThenInclude(line => line.Unit);

    protected static IQueryable<Quotation> LinkedQuotations(ApplicationDbContext db, long requestId) =>
        db.Quotations.Where(quote => quote.SalesRequestId == requestId ||
            quote.Lines.Any(line => line.SourceRequestId == requestId));

    protected static bool CanEditQuotation(QuotationStatus status) =>
        status is QuotationStatus.Draft or QuotationStatus.RevisionRequired;

    protected static async Task<SalesRequest> ReadForWriteAsync(ApplicationDbContext db, SalesRequest opened)
    {
        var current = await EditorRequests(db).SingleOrDefaultAsync(request => request.Id == opened.Id);
        if (current is null || current.JobType != opened.JobType ||
            current.Status != opened.Status || current.CustomerId != opened.CustomerId ||
            current.JobSpecificationJson != opened.JobSpecificationJson ||
            !current.RowVersion.AsSpan().SequenceEqual(opened.RowVersion))
            throw new DbUpdateConcurrencyException();
        return current;
    }

    protected async Task<DraftFields?> ReadDraftAsync(ClaimsPrincipal principal, SalesRequest? request, long? quotationId)
    {
        await FlushDraftAsync();
        scope = null;
        DraftState = DraftSaveState.Ready;
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (request is null || string.IsNullOrEmpty(userId)) return null;

        var revision = Revision(request);
        var currentScope = new DraftScope(userId, request.Id, $"job:{request.Id}:{quotationId}", revision);
        scope = currentScope;
        try
        {
            await using var db = await DbFactory.CreateDbContextAsync();
            var value = await db.UserTokens.AsNoTracking().Where(token =>
                    token.UserId == userId && token.LoginProvider == DraftProvider && token.Name == currentScope.Key)
                .Select(token => token.Value).SingleOrDefaultAsync();
            if (value is null) return null;

            var stored = JsonSerializer.Deserialize<StoredDraft>(value);
            if (scope != currentScope || stored?.Revision != revision) return null;
            DraftState = DraftSaveState.Saved;
            return stored.Fields;
        }
        catch (Exception exception)
        {
            ReportDraftFailure(exception);
            return null;
        }
    }

    private static string Revision(SalesRequest request)
    {
        JsonObject specification;
        try { specification = JsonNode.Parse(request.JobSpecificationJson) as JsonObject ?? new(); }
        catch (JsonException) { specification = new() { ["InvalidSpecification"] = request.JobSpecificationJson }; }
        // Uploads can be attached independently of the specification draft.
        specification.Remove("ArtworkFiles");
        specification.Remove("ArtworkRelativePath");
        specification.Remove("ArtworkOriginalFileName");
        var source = FormattableString.Invariant(
            $"{request.CustomerId}\n{request.Status}\n{request.RequestedDeliveryDate:O}\n{JsonSerializer.Serialize(request.Notes)}\n{specification.ToJsonString()}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    }

    protected void QueueDraft()
    {
        if (scope is null) return;

        try
        {
            pending = new DraftWrite(scope, JsonSerializer.Serialize(new StoredDraft(scope.Revision, CaptureDraft())));
            DraftState = DraftSaveState.Saving;
            if (writer.IsCompleted)
                writer = WriteDraftsAsync();
        }
        catch (Exception exception)
        {
            ReportDraftFailure(exception);
        }
    }

    private async Task WriteDraftsAsync()
    {
        while (pending is { } write)
        {
            pending = null;
            try
            {
                await SaveDraftAsync(write);
                if (scope == write.Scope && pending is null)
                    DraftState = DraftSaveState.Saved;
            }
            catch (Exception exception)
            {
                ReportDraftFailure(exception);
            }
            StateHasChanged();
        }
    }

    private async Task SaveDraftAsync(DraftWrite write)
    {
        // Other tabs can create the first draft at the same time.
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await DbFactory.CreateDbContextAsync();
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            var request = await db.SalesRequests.AsNoTracking().SingleOrDefaultAsync(job => job.Id == write.Scope.RequestId);
            if (request is null || Revision(request) != write.Scope.Revision)
                throw new DbUpdateConcurrencyException("The job changed before its draft could be updated.");

            var token = await db.UserTokens.FindAsync(write.Scope.UserId, DraftProvider, write.Scope.Key);
            if (token is null)
            {
                token = new IdentityUserToken<string> { UserId = write.Scope.UserId, LoginProvider = DraftProvider, Name = write.Scope.Key };
                db.UserTokens.Add(token);
            }
            token.Value = write.Value;
            try
            {
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
                return;
            }
            catch (DbUpdateException) when (attempt == 0) { }
        }
    }

    protected async Task DeleteDraftAsync(ApplicationDbContext db)
    {
        if (scope is null) return;
        var token = await db.UserTokens.FindAsync(scope.UserId, DraftProvider, scope.Key);
        if (token is not null) db.UserTokens.Remove(token);
    }

    protected void DraftCommitted(SalesRequest request)
    {
        if (scope is not null)
            scope = scope with { Revision = Revision(request) };
        DraftState = DraftSaveState.Ready;
    }

    protected void ReportDraftFailure(Exception exception)
    {
        Logger.LogWarning(exception, "Could not read or save the job specification draft");
        DraftState = DraftSaveState.Failed;
    }
}

public sealed class JobPantoneInput
{
    public string Code { get; set; } = "";
    public string Hex { get; set; } = "#DB2635";
    public string Stock { get; set; } = "C";
    public bool Special { get; set; }
    public string? EditingCode { get; set; }
}

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Domain.Entities;
using SedraPetrol.Api.Services;

namespace SedraPetrol.Api.Controllers;

/// <summary>
/// M-06: marks a contract (unit gas contract, AMC, villa / restaurant gas contract) as signed — by uploading the signed copy or by
/// ticking «signed». From then on its data is locked (<see cref="ContractGuard"/>).
/// Permission: the manage permission of the contract's own module (checked here because it depends on the contract type).
/// </summary>
[Route("api/contract-signing")]
public class ContractSigningController : ApiControllerBase
{
    private const long MaxBytes = 10L * 1024 * 1024;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".jpg", ".jpeg", ".png" };

    public class SignForm
    {
        /// <summary>The signed copy (PDF / JPG / PNG, 10 MB). Optional when <see cref="Confirmed"/> is true.</summary>
        public IFormFile? File { get; set; }
        /// <summary>«The contract is signed by both parties».</summary>
        public bool Confirmed { get; set; }
        public DateOnly? SignedOn { get; set; }
    }

    public record ReopenInput(string? Reason);

    /// <summary>documents.entity_type of the signed copies of a contract.</summary>
    public static string DocumentEntity(string contractType) => contractType switch { "supply" => "supply_contract", "amc" => "amc_contract", _ => "delivery_contract" };

    private async Task<Contract> Load(long id, bool write)
    {
        var c = await Db.Contracts.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("Contract", id);
        EnsureBranchAccess(c.BranchId);
        var modules = c.ContractType switch { "supply" => new[] { "contracts" }, "amc" => new[] { "amc" }, _ => new[] { "buildings", "contracts" } };
        if (!Me.IsAdmin && !modules.Any(m => Me.HasPermission($"{m}.manage") || (!write && Me.HasPermission($"{m}.view"))))
            throw new AppException($"Missing permission: {modules[0]}.{(write ? "manage" : "view")}", StatusCodes.Status403Forbidden);
        return c;
    }

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id)
    {
        var c = await Load(id, write: false);
        var entity = DocumentEntity(c.ContractType);
        var by = c.SignedMarkedBy == null ? null : await Db.AppUsers.AsNoTracking().IgnoreQueryFilters().Where(u => u.Id == c.SignedMarkedBy).Select(u => new { u.NameEn, u.NameAr }).FirstOrDefaultAsync();
        var copies = await Db.Documents.AsNoTracking().Where(d => d.EntityType == entity && d.EntityId == id).OrderByDescending(d => d.Id)
            .Select(d => new { d.Id, d.FileName, d.SizeBytes, d.CreatedAt }).ToListAsync();
        return Ok(new { c.Id, c.ContractNo, c.IsSigned, c.SignedOn, markedBy = Loc(by?.NameEn, by?.NameAr), copies, canReopen = Me.IsAdmin });
    }

    /// <summary>Sign (multipart: file and / or confirmed, signedOn). On a signed contract it only adds another signed copy.</summary>
    [HttpPost("{id:long}")]
    [RequestSizeLimit(12_000_000)]
    public async Task<IActionResult> Sign(long id, [FromForm] SignForm form)
    {
        var c = await Load(id, write: true);
        if (form.File == null && (c.IsSigned || !form.Confirmed))
            throw new AppException("Upload the signed copy or confirm that the contract is signed. ارفع النسخة الموقّعة أو أكّد أن العقد موقّع.");
        if (!c.IsSigned && c.TerminatedAt != null) throw new BusinessRuleException($"Contract {c.ContractNo} is terminated.");
        var on = form.SignedOn ?? Today;
        if (!c.IsSigned && on > Today) throw new AppException("The signing date cannot be in the future. تاريخ التوقيع لا يمكن أن يكون في المستقبل.");
        if (form.File != null)
        {
            var ext = Path.GetExtension(form.File.FileName);
            if (!Extensions.Contains(ext)) throw new AppException($"The signed copy must be a PDF, JPG or PNG file (got '{ext}').");
            if (form.File.Length == 0 || form.File.Length > MaxBytes) throw new AppException("The signed copy must be 10 MB or smaller.");
            var entity = DocumentEntity(c.ContractType);
            var (path, size) = await HttpContext.RequestServices.GetRequiredService<FileStorageService>().SaveAsync(form.File, entity);
            Db.Documents.Add(new Document
            {
                BranchId = c.BranchId, EntityType = entity, EntityId = c.Id, FileName = Path.GetFileName(form.File.FileName), FilePath = path,
                MimeType = form.File.ContentType, SizeBytes = size, DocumentTypeId = await Lk(LookupTypes.DocumentType, null, "contract", field: "documentType"),
            });
        }
        if (!c.IsSigned)
        {
            c.IsSigned = true; c.SignedOn = on; c.SignedMarkedBy = Me.UserId;
            Activity.Log(DocumentEntity(c.ContractType), c.Id, "signed", $"Contract {c.ContractNo} marked as signed ({(form.File != null ? "signed copy uploaded" : "confirmed without a copy")}) – data locked", c.BuildingId, c.BranchId);
        }
        else Activity.Log(DocumentEntity(c.ContractType), c.Id, "update", $"Signed copy added – {c.ContractNo}", c.BuildingId, c.BranchId);
        await Db.SaveChangesAsync();
        return await Get(id);
    }

    /// <summary>System administrator only: cancel the signed mark (a mistake) so the contract can be corrected. A reason is required and kept in the history.</summary>
    [HttpPost("{id:long}/reopen")]
    public async Task<IActionResult> Reopen(long id, [FromBody] ReopenInput input)
    {
        var c = await Load(id, write: true);
        if (!Me.IsAdmin) throw new AppException("Only the system administrator can reopen a signed contract. فتح العقد الموقّع لمدير النظام فقط.", StatusCodes.Status403Forbidden);
        if (!c.IsSigned) throw new BusinessRuleException($"Contract {c.ContractNo} is not signed.");
        if (string.IsNullOrWhiteSpace(input.Reason)) throw new AppException("The reason is required. السبب مطلوب.");
        c.IsSigned = false; c.SignedOn = null; c.SignedMarkedBy = null;
        Activity.Log(DocumentEntity(c.ContractType), c.Id, "reopened", $"Signed mark of {c.ContractNo} cancelled: {input.Reason.Trim()}", c.BuildingId, c.BranchId);
        await Db.SaveChangesAsync();
        return await Get(id);
    }
}

using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Data;
using SedraPetrol.Api.Domain.Entities;

namespace SedraPetrol.Api.Services;

/// <summary>
/// M-05: only users with «contracts.price» (system administrator, operations manager) change contract prices, fees and tax.
/// M-06: the data of a signed contract is locked. Lifecycle steps (activate, renew, terminate, deposit settlement) stay possible.
/// </summary>
public static class ContractGuard
{
    public const string PricePermission = "contracts.price";

    public static void EnsureNotSigned(Contract c)
    {
        if (c.IsSigned)
            throw new BusinessRuleException($"Contract {c.ContractNo} is signed: its data cannot be changed. العقد {c.ContractNo} موقّع ولا يمكن تعديل بياناته.", "contract_signed");
    }

    public static async Task EnsureNotSignedAsync(AppDbContext db, long contractId)
    {
        var c = await db.Contracts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == contractId);
        if (c != null) EnsureNotSigned(c);
    }

    public static void EnsurePrice(ICurrentUser me)
    {
        if (!me.IsAdmin && !me.HasPermission(PricePermission))
            throw new AppException("Only the system administrator or the operations manager can change contract prices, fees and tax. تعديل الأسعار والرسوم والضريبة لمدير النظام أو مدير العمليات فقط.",
                StatusCodes.Status403Forbidden, "price_permission");
    }
}

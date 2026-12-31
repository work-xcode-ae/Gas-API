using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Data;
using SedraPetrol.Api.Domain.Entities;

namespace SedraPetrol.Api.Services;

/// <summary>The opening-balance equity account, used by every opening entry (balances, meters, deposits received before the system).</summary>
public static class OpeningEquity
{
    /// <summary>From the accounting settings, else account 3301 (created under the equity group when missing).</summary>
    public static async Task<long> AccountAsync(AppDbContext db, LookupService lookups, long companyId)
    {
        var setting = await db.AccountingSettings.FirstOrDefaultAsync(s => s.CompanyId == companyId);
        if (setting?.OpeningEquityAccountId is long id) return id;
        var acc = await db.Accounts.FirstOrDefaultAsync(a => a.CompanyId == companyId && a.AccountCode == "3301");
        if (acc == null)
        {
            var equityType = await lookups.IdOrNullAsync(LookupTypes.AccountType, "equity");
            var parent = await db.Accounts.FirstOrDefaultAsync(a => a.CompanyId == companyId && a.AccountCode == "3")
                         ?? await db.Accounts.FirstOrDefaultAsync(a => a.CompanyId == companyId && a.IsGroup && a.AccountTypeId == equityType);
            acc = new Account
            {
                CompanyId = companyId, AccountCode = "3301", NameEn = "Opening balance equity", NameAr = "حقوق ملكية - أرصدة افتتاحية",
                AccountTypeId = equityType, ParentAccountId = parent?.Id, Level = (short)((parent?.Level ?? 1) + 1), IsGroup = false, IsPostable = true, IsActive = true,
                CurrencyId = await db.Currencies.Where(c => c.Code == "AED").Select(c => (long?)c.Id).FirstOrDefaultAsync(),
            };
            db.Accounts.Add(acc);
            await db.SaveChangesAsync();
        }
        if (setting == null) { setting = new AccountingSetting { CompanyId = companyId }; db.AccountingSettings.Add(setting); }
        setting.OpeningEquityAccountId = acc.Id;
        await db.SaveChangesAsync();
        return acc.Id;
    }
}

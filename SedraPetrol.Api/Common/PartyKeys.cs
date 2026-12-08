using System.Linq.Expressions;
using SedraPetrol.Api.Domain.Entities;

namespace SedraPetrol.Api.Common;

/// <summary>
/// Emirates ID and trade licence are the identity keys of a party (UAT-15): one person / company = one party.
/// Values are compared without spaces and dashes, so "784-1990-1234567-1" and "784199012345671" are the same.
/// </summary>
public static class PartyKeys
{
    /// <summary>Key form of an Emirates ID / licence number: no spaces or dashes, upper case. Null when empty.</summary>
    public static string? Norm(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var s = v.Replace("-", "").Replace(" ", "").Trim().ToUpperInvariant();
        return s.Length == 0 ? null : s;
    }

    /// <summary>Parties whose Emirates ID equals <paramref name="norm"/> (translated to SQL REPLACE; SQL Server compares case-insensitively).</summary>
    public static Expression<Func<Party, bool>> SameEid(string norm) =>
        x => x.EmiratesId != null && x.EmiratesId.Replace("-", "").Replace(" ", "") == norm;

    public static Expression<Func<Party, bool>> SameLicence(string norm) =>
        x => x.TradeLicenseNo != null && x.TradeLicenseNo.Replace("-", "").Replace(" ", "") == norm;
}

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Services;

namespace SedraPetrol.Api.Controllers;

/// <summary>
/// UAT-15: is this phone / email already used by another party? The portal shows a warning only
/// (family members and companies may share a number), it never blocks the save.
/// </summary>
[Route("api/contact-check")]
public class ContactCheckController : ApiControllerBase
{
    public record Match(long PartyId, string PartyCode, string? Name);

    [HttpGet]
    public async Task<IActionResult> Check([FromQuery] string kind, [FromQuery] string value, [FromQuery] long? excludePartyId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(value)) return Ok(Array.Empty<Match>());
        var v = value.Trim();
        var isEmail = string.Equals(kind, "email", StringComparison.OrdinalIgnoreCase);
        var emailTypes = await Lookups.IdOrNullAsync(LookupTypes.ContactType, "email");

        List<(long Id, string? Value)> rows;
        if (isEmail)
        {
            rows = (await Db.Parties.AsNoTracking().Where(p => p.Email == v).Select(p => new { p.Id, p.Email }).ToListAsync(ct)).Select(x => (x.Id, x.Email))
                .Concat((await Db.PartyContacts.AsNoTracking().Where(c => c.ContactTypeId == emailTypes && c.Value == v).Select(c => new { c.PartyId, c.Value }).ToListAsync(ct)).Select(x => (x.PartyId, (string?)x.Value)))
                .ToList();
        }
        else
        {
            // compare the last 9 digits (05X XXX XXXX, +971 5X XXX XXXX and 9715XXXXXXXX are the same number)
            var digits = new string(v.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length < 7) return Ok(Array.Empty<Match>());
            var key = digits.Length > 9 ? digits[^9..] : digits.TrimStart('0');
            var tail = digits[^4..];
            rows = (await Db.Parties.AsNoTracking().Where(p => p.Phone != null && p.Phone.Contains(tail)).Select(p => new { p.Id, p.Phone }).ToListAsync(ct)).Select(x => (x.Id, x.Phone))
                .Concat((await Db.PartyContacts.AsNoTracking().Where(c => c.ContactTypeId != emailTypes && c.Value.Contains(tail)).Select(c => new { c.PartyId, c.Value }).ToListAsync(ct)).Select(x => (x.PartyId, (string?)x.Value)))
                .Where(x => { var d = new string((x.Item2 ?? "").Where(char.IsAsciiDigit).ToArray()); return d.Length >= 7 && (d.Length > 9 ? d[^9..] : d.TrimStart('0')) == key; })
                .ToList();
        }
        var ids = rows.Select(r => r.Id).Where(id => id != excludePartyId).Distinct().Take(5).ToList();
        if (ids.Count == 0) return Ok(Array.Empty<Match>());
        var parties = await Db.Parties.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new Match(p.Id, p.PartyCode, p.NameAr ?? p.NameEn)).ToListAsync(ct);
        return Ok(parties);
    }
}

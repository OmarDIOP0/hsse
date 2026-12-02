using System.Globalization;
using HSSE.Data;
using HSSE.Domain;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Documents;

/// <summary>
/// Codification automatique DPW-DKR-{DEPT}-{TYPE}-{NNN}, séquence par département + type.
/// Le compteur est protégé par un jeton de concurrence : deux créations simultanées ne prennent jamais le même numéro.
/// </summary>
public sealed class CodificationService(AppDbContext db, ISettingsService settings)
{
    private const int MaxAttempts = 5;

    public async Task<string> NextCodeAsync(int departmentId, int documentTypeId, CancellationToken ct = default)
    {
        var department = await db.Departments.AsNoTracking().FirstAsync(d => d.Id == departmentId, ct);
        var type = await db.DocumentTypes.AsNoTracking().FirstAsync(t => t.Id == documentTypeId, ct);
        var prefix = await settings.GetStringAsync(SettingKeys.CodePrefix, "DPW-DKR", ct);
        var digits = await settings.GetIntAsync(SettingKeys.CodeDigits, 3, ct);

        for (var attempt = 1; ; attempt++)
        {
            var sequence = await db.CodeSequences
                .FirstOrDefaultAsync(s => s.DepartmentId == departmentId && s.DocumentTypeId == documentTypeId, ct);
            if (sequence is null)
            {
                sequence = new CodeSequence { DepartmentId = departmentId, DocumentTypeId = documentTypeId };
                db.CodeSequences.Add(sequence);
            }

            sequence.LastNumber++;
            try
            {
                await db.SaveChangesAsync(ct);
                return Format(prefix, department.Code, type.Code, sequence.LastNumber, digits);
            }
            catch (DbUpdateException) when (attempt < MaxAttempts)
            {
                // Un autre utilisateur a pris le numéro : on relit le compteur et on recommence.
                db.Entry(sequence).State = EntityState.Detached;
            }
        }
    }

    public static string Format(string prefix, string departmentCode, string typeCode, int number, int digits = 3) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{prefix}-{departmentCode}-{typeCode}-{number.ToString(new string('0', Math.Clamp(digits, 1, 6)), CultureInfo.InvariantCulture)}");
}

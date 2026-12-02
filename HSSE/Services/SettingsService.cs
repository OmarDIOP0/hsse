using System.Globalization;
using HSSE.Data;
using HSSE.Domain;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services;

/// <summary>Paramètres applicatifs en base (modifiables dans l'administration), lus une fois par requête.</summary>
public interface ISettingsService
{
    Task<string> GetStringAsync(string key, string fallback, CancellationToken ct = default);
    Task<int> GetIntAsync(string key, int fallback, CancellationToken ct = default);
    Task<IReadOnlyList<int>> GetIntListAsync(string key, IReadOnlyList<int> fallback, CancellationToken ct = default);
}

public sealed class SettingsService(AppDbContext db) : ISettingsService
{
    private Dictionary<string, string>? _cache;

    private async Task<Dictionary<string, string>> AllAsync(CancellationToken ct) =>
        _cache ??= await db.AppSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);

    public async Task<string> GetStringAsync(string key, string fallback, CancellationToken ct = default) =>
        (await AllAsync(ct)).TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;

    public async Task<int> GetIntAsync(string key, int fallback, CancellationToken ct = default) =>
        int.TryParse(await GetStringAsync(key, "", ct), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;

    /// <summary>Liste d'entiers séparés par des virgules (ex. « 3,1 » pour les rappels J-3 et J-1).</summary>
    public async Task<IReadOnlyList<int>> GetIntListAsync(string key, IReadOnlyList<int> fallback, CancellationToken ct = default)
    {
        var raw = await GetStringAsync(key, "", ct);
        var values = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : (int?)null)
            .Where(n => n.HasValue)
            .Select(n => n!.Value)
            .ToList();
        return values.Count > 0 ? values : fallback;
    }
}

/// <summary>Valeurs par défaut des paramètres (seedées au premier démarrage, modifiables ensuite).</summary>
public static class DefaultSettings
{
    public static readonly IReadOnlyList<AppSetting> All =
    [
        new() { Key = SettingKeys.OrganizationName, Value = "DP World Dakar — Terminal à conteneurs", Description = "Nom affiché dans les rapports et les e-mails." },
        new() { Key = SettingKeys.CodePrefix, Value = "DPW-DKR", Description = "Préfixe de codification des documents." },
        new() { Key = SettingKeys.CodeDigits, Value = "3", Description = "Nombre de chiffres du numéro de séquence." },
        new() { Key = SettingKeys.SlaLineValidationDays, Value = "3", Description = "Délai de la validation hiérarchique (jours ouvrés)." },
        new() { Key = SettingKeys.SlaHsseReviewDays, Value = "3", Description = "Délai de la revue HSSE (jours ouvrés)." },
        new() { Key = SettingKeys.SlaFinalApprovalDays, Value = "2", Description = "Délai de l'approbation finale (jours ouvrés)." },
        new() { Key = SettingKeys.ReadingDueDays, Value = "10", Description = "Délai de lecture et signature après publication (jours)." },
        new() { Key = SettingKeys.ReadingMinSeconds, Value = "30", Description = "Temps de lecture minimum avant de pouvoir signer (secondes)." },
        new() { Key = SettingKeys.ReminderDaysBefore, Value = "3,1", Description = "Rappels avant échéance (J-3, J-1)." },
        new() { Key = SettingKeys.ReminderDaysAfter, Value = "1", Description = "Rappel après échéance (J+1), puis escalade au manager." },
        new() { Key = SettingKeys.ReminderWeeklyAfterDue, Value = "7", Description = "Fréquence des rappels après échéance (jours)." },
        new() { Key = SettingKeys.ExpiryAlertDays, Value = "30,15,7", Description = "Alertes avant expiration d'un document (jours)." },
    ];
}

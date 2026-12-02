using System.ComponentModel.DataAnnotations;
using HSSE.Data.Seed;

namespace HSSE.ViewModels;

public sealed class LoginViewModel
{
    [Required(ErrorMessage = "Saisissez votre matricule ou votre e-mail.")]
    [Display(Name = "Matricule ou e-mail")]
    [StringLength(120)]
    public string Login { get; set; } = string.Empty;

    [Required(ErrorMessage = "Saisissez votre mot de passe.")]
    [DataType(DataType.Password)]
    [Display(Name = "Mot de passe")]
    [StringLength(200)]
    public string Password { get; set; } = string.Empty;

    [Display(Name = "Rester connecté sur cet appareil")]
    public bool RememberMe { get; set; }

    public string? ReturnUrl { get; set; }

    /// <summary>Comptes de démonstration (Development / Demo uniquement, sinon vide).</summary>
    public IReadOnlyList<DemoUserInfo> DemoAccounts { get; set; } = [];

    public string? DemoPassword { get; set; }
}

public sealed record FolderCard(string Code, string Name, string Icon, string Tone, int DocumentCount, int SignatureRate);

public sealed record ToSignCard(int DocumentId, string Title, string TypeCode, int VersionNumber, string Department, DateTime DueAt,
    int Signed, int Total)
{
    public int Rate => Total == 0 ? 0 : (int)Math.Round(100.0 * Signed / Total);
}

/// <summary>Tâche de l'accueil. Tone : review, danger, sign, draft (classes de badge).</summary>
public sealed record TaskItem(int DocumentId, string Title, string Label, string Tone, string? Due, string Icon, string Url);

public sealed record RecentItem(int DocumentId, string Title, string Code, string Icon, DateTime ViewedAt);

public sealed class HomeViewModel
{
    public required string Greeting { get; init; }
    public required string FirstName { get; init; }
    public required string Subtitle { get; init; }
    public required string TodayLabel { get; init; }
    public IReadOnlyList<FolderCard> Folders { get; init; } = [];
    public IReadOnlyList<ToSignCard> ToSign { get; init; } = [];
    public IReadOnlyList<TaskItem> Tasks { get; init; } = [];
    public IReadOnlyList<RecentItem> Recent { get; init; } = [];
    public DateTime Now { get; init; } = DateTime.UtcNow;
}

public sealed class ProfileViewModel
{
    public required string FullName { get; init; }
    public required string EmployeeNumber { get; init; }
    public string? Email { get; init; }
    public string? Department { get; init; }
    public string? JobFunction { get; init; }
    public string? Manager { get; init; }
    public IReadOnlyList<string> Roles { get; init; } = [];
    public required string Theme { get; init; }
    public ChangePasswordViewModel ChangePassword { get; init; } = new();
    public bool NotifyByEmail { get; init; }
    public bool NotifyByPush { get; init; }
    public bool HasPin { get; init; }
    public IReadOnlyList<HSSE.Domain.WorkflowStage> DelegableStages { get; init; } = [];
    public IReadOnlyList<HSSE.Services.Workflow.DelegationCandidate> DelegationCandidates { get; init; } = [];
    public IReadOnlyList<HSSE.Services.Workflow.DelegationRow> Delegations { get; init; } = [];
    public DateTime Now { get; init; } = DateTime.UtcNow;
}

public sealed class ChangePasswordViewModel
{
    [Required(ErrorMessage = "Saisissez votre mot de passe actuel.")]
    [DataType(DataType.Password)]
    [Display(Name = "Mot de passe actuel")]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "Choisissez un nouveau mot de passe.")]
    [DataType(DataType.Password)]
    [StringLength(200, MinimumLength = 10, ErrorMessage = "Au moins 10 caractères.")]
    [Display(Name = "Nouveau mot de passe")]
    public string NewPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "Confirmez le nouveau mot de passe.")]
    [DataType(DataType.Password)]
    [Compare(nameof(NewPassword), ErrorMessage = "Les deux mots de passe ne correspondent pas.")]
    [Display(Name = "Confirmer le nouveau mot de passe")]
    public string ConfirmPassword { get; set; } = string.Empty;
}

public sealed record ErrorPageViewModel(int StatusCode, string Title, string Message, string Icon, string? RequestId);

/// <summary>Entrée de la palette Ctrl K (sérialisée en JSON dans la page).</summary>
public sealed record PaletteEntry(string Label, string Group, string Icon, string? Url, string Keywords,
    string? Action = null, string? Value = null);

/// <summary>État vide illustré (« Rien en attente… »).</summary>
public sealed record EmptyStateModel(string Icon, string Title, string Text, string? Tone = null, bool Compact = false,
    string? ActionLabel = null, string? ActionUrl = null);

public sealed record NotificationRow(long Id, HSSE.Domain.NotificationType Type, HSSE.Domain.NotificationSeverity Severity, string Title,
    string? Body, string? Url, DateTime CreatedAt, DateTime? ReadAt)
{
    public bool IsUnread => ReadAt is null;

    public string Icon => Type switch
    {
        HSSE.Domain.NotificationType.WorkflowTask => "list-checks",
        HSSE.Domain.NotificationType.WorkflowDecision => "git-branch",
        HSSE.Domain.NotificationType.Publication => "book-open",
        HSSE.Domain.NotificationType.SignatureRequest or HSSE.Domain.NotificationType.SignatureReminder => "signature",
        HSSE.Domain.NotificationType.ExpiryAlert => "calendar-clock",
        HSSE.Domain.NotificationType.SlaOverdue => "hourglass",
        HSSE.Domain.NotificationType.Mention => "at-sign",
        _ => "bell",
    };

    public string Tone => Severity switch
    {
        HSSE.Domain.NotificationSeverity.Danger => "notif--danger",
        HSSE.Domain.NotificationSeverity.Warning => "notif--warning",
        HSSE.Domain.NotificationSeverity.Success => "notif--success",
        _ => "",
    };
}

public sealed class NotificationsViewModel
{
    public required IReadOnlyList<NotificationRow> Items { get; init; }
    public bool UnreadOnly { get; init; }
    public int UnreadCount { get; init; }
    public int TotalCount { get; init; }
    public required PageInfo Paging { get; init; }
}

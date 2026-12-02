using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Services;
using HSSE.Services.Documents;
using HSSE.Services.Reading;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HSSE.Controllers;

/// <summary>« À signer » : lecture obligatoire et signature des documents publiés.</summary>
[Authorize]
public sealed class ReadingController(ReadingService reading, DocumentAccess access, CurrentUser user, AuditService audit) : Controller
{
    [HttpGet("/a-signer")]
    public async Task<IActionResult> Index(CancellationToken ct) =>
        View(new ToSignViewModel { Items = await reading.MineAsync(ct), Now = DateTime.UtcNow });

    [HttpGet("/documents/{id:int}/lire")]
    public async Task<IActionResult> Read(int id, CancellationToken ct)
    {
        var context = await reading.OpenAsync(id, ct);
        if (context is null)
        {
            if (!await access.CanViewAsync(id, ct)) return NotFound();
            TempData["Toast"] = "Aucune lecture à signer pour vous sur ce document.";
            return Redirect($"/documents/{id}");
        }

        await audit.LogViewAsync(context.Document, context.Version.Number, ct);
        var signature = context.Signature;
        var sensitive = context.Document.Classification != Classification.Internal;
        return View(new ReadViewModel
        {
            Context = context,
            Sections = context.Version.Sections.OrderBy(s => s.SortOrder)
                .Select(s => new SectionView(s.Key, s.Title, s.Html, false)).ToList(),
            ElapsedSeconds = signature.OpenedAt is { } opened ? (int)(DateTime.UtcNow - opened).TotalSeconds : 0,
            SealValid = signature.Status == SignatureStatus.Signed && reading.VerifySeal(signature, context.Version.Id),
            Watermark = sensitive ? $"{user.Name} · {DakarTime.DateTimeText(DateTime.UtcNow)} · {Labels.Classification(context.Document.Classification)}" : null,
            Now = DateTime.UtcNow,
        });
    }

    [HttpPost("/documents/{id:int}/signer")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public async Task<IActionResult> Sign(int id, SignRequest request, CancellationToken ct)
    {
        var result = await reading.SignAsync(id, request, ct);
        if (result.Forbidden) return Forbid();
        if (!result.Ok)
        {
            TempData["ToastError"] = result.Error;
            return Redirect($"/documents/{id}/lire#signer");
        }
        TempData["Toast"] = "Signature enregistrée. Merci !";
        return Redirect($"/documents/{id}/lire");
    }

    [HttpPost("/documents/{id:int}/relancer")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Remind(int id, CancellationToken ct)
    {
        var result = await reading.RemindAsync(id, access, ct);
        if (result.Forbidden) return Forbid();
        if (result.Ok) TempData["Toast"] = $"{result.Value} personne{(result.Value > 1 ? "s" : "")} relancée{(result.Value > 1 ? "s" : "")}.";
        else TempData["ToastError"] = result.Error;
        return Redirect($"/documents/{id}?onglet=signatures");
    }
}

using HSSE.Data;
using HSSE.Services;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Controllers;

/// <summary>Centre de notifications et cloche de l'en-tête.</summary>
[Authorize]
[Route("notifications")]
public sealed class NotificationsController(AppDbContext db, CurrentUser user) : Controller
{
    private const int PageSize = 30;

    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery(Name = "filtre")] string? filter, [FromQuery] int page = 1, CancellationToken ct = default)
    {
        var unreadOnly = filter == "non-lues";
        var query = db.Notifications.AsNoTracking().Where(n => n.UserId == user.Id);
        var unread = await query.CountAsync(n => n.ReadAt == null, ct);
        var all = await query.CountAsync(ct);
        if (unreadOnly) query = query.Where(n => n.ReadAt == null);

        var total = unreadOnly ? unread : all;
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)PageSize)));
        var items = await query.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(n => new NotificationRow(n.Id, n.Type, n.Severity, n.Title, n.Body, n.Url, n.CreatedAt, n.ReadAt))
            .ToListAsync(ct);

        return View(new NotificationsViewModel
        {
            Items = items,
            UnreadOnly = unreadOnly,
            UnreadCount = unread,
            TotalCount = all,
            Paging = new PageInfo(page, PageSize, total),
        });
    }

    /// <summary>Ouvre la notification : marquée comme lue puis redirection vers l'action.</summary>
    [HttpGet("{id:long}/ouvrir")]
    public async Task<IActionResult> Open(long id, CancellationToken ct)
    {
        var notification = await db.Notifications.FirstOrDefaultAsync(n => n.Id == id && n.UserId == user.Id, ct);
        if (notification is null) return NotFound();
        notification.ReadAt ??= DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return !string.IsNullOrEmpty(notification.Url) && Url.IsLocalUrl(notification.Url)
            ? LocalRedirect(notification.Url)
            : RedirectToAction(nameof(Index));
    }

    [HttpPost("tout-lire")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        var count = await db.Notifications.Where(n => n.UserId == user.Id && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTime.UtcNow), ct);
        TempData["Toast"] = count == 0 ? "Tout était déjà lu." : $"{count} notification{(count > 1 ? "s" : "")} marquée{(count > 1 ? "s" : "")} comme lue{(count > 1 ? "s" : "")}.";
        return Request.Headers.ContainsKey("HX-Request") ? NoContent() : RedirectToAction(nameof(Index));
    }

    /// <summary>Contenu du menu de la cloche (chargé à l'ouverture).</summary>
    [HttpGet("cloche")]
    public async Task<IActionResult> Bell(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var items = await db.Notifications.AsNoTracking().Where(n => n.UserId == user.Id)
            .OrderBy(n => n.ReadAt != null).ThenByDescending(n => n.CreatedAt).Take(6)
            .Select(n => new NotificationRow(n.Id, n.Type, n.Severity, n.Title, n.Body, n.Url, n.CreatedAt, n.ReadAt))
            .ToListAsync(ct);
        return PartialView("_BellPanel", items);
    }

    /// <summary>Pastille du nombre de non lues (rafraîchie toutes les 60 s).</summary>
    [HttpGet("compteur")]
    public async Task<IActionResult> Count(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var count = await db.Notifications.CountAsync(n => n.UserId == user.Id && n.ReadAt == null, ct);
        return PartialView("_BellCount", count);
    }
}

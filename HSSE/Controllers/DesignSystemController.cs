using HSSE.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HSSE.Controllers;

/// <summary>Catalogue interne de tous les composants de l'interface.</summary>
[Authorize(Policy = Policies.DesignSystem)]
public sealed class DesignSystemController : Controller
{
    [HttpGet("/design-system")]
    public IActionResult Index() => View();
}

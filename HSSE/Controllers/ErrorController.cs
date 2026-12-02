using System.Diagnostics;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HSSE.Controllers;

[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
[IgnoreAntiforgeryToken] // ré-exécution des erreurs, y compris après un POST refusé
public sealed class ErrorController : Controller
{
    [Route("/erreur/{code:int}")]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Index(int code)
    {
        var model = code switch
        {
            403 => new ErrorPageViewModel(403, "Accès refusé",
                "Cette page est réservée à d'autres rôles. Si vous pensez devoir y accéder, contactez le gestionnaire documentaire.",
                "lock", null),
            404 => new ErrorPageViewModel(404, "Page introuvable",
                "Le lien est peut-être ancien, ou le document a été déplacé ou archivé.",
                "search", null),
            >= 500 => new ErrorPageViewModel(code, "Un problème est survenu",
                "L'incident est enregistré. Réessayez dans un instant ; si cela persiste, transmettez la référence ci-dessous au support IT.",
                "triangle-alert", Activity.Current?.Id ?? HttpContext.TraceIdentifier),
            _ => new ErrorPageViewModel(code, "Requête impossible",
                "La demande n'a pas pu être traitée.", "circle-alert", null),
        };

        // Accès direct à /erreur/403 (redirection d'Identity) : on renvoie le bon code HTTP.
        Response.StatusCode = code is >= 400 and < 600 ? code : 400;
        return View("Error", model);
    }
}

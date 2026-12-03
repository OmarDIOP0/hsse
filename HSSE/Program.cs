using System.Globalization;
using HSSE.Data;
using HSSE.Data.Seed;
using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Navigation;
using HSSE.Services;
using HSSE.Services.Auth;
using HSSE.Services.Documents;
using HSSE.Services.Files;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Render (et d'autres hébergeurs) imposent le port d'écoute via $PORT.
if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
}

builder.Host.UseSerilog((context, logger) => logger
    .ReadFrom.Configuration(context.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture));

// ---------- Base de données (Sqlite, SqlServer ou Postgres) ----------
var provider = builder.Services.AddAppDatabase(builder.Configuration);

// ---------- Identité ----------
builder.Services
    .AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.Password.RequiredLength = 10;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.AllowedForNewUsers = true;
        options.User.RequireUniqueEmail = true;
        options.SignIn.RequireConfirmedAccount = false;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders()
    .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>();

// Rôles, département et désactivation pris en compte dans la minute (claims régénérés,
// sessions d'un compte désactivé ou réinitialisé fermées).
builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(1));

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "docuflow.auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.LoginPath = "/connexion";
    options.LogoutPath = "/deconnexion";
    options.AccessDeniedPath = "/erreur/403";
    options.ExpireTimeSpan = TimeSpan.FromHours(10);
    options.SlidingExpiration = true;
});

// Clés de chiffrement des cookies en base : les sessions survivent aux redéploiements.
builder.Services.AddDataProtection()
    .SetApplicationName("DocuFlow")
    .PersistKeysToDbContext<AppDbContext>();

builder.Services.AddAuthorizationBuilder().AddDocuFlowPolicies(builder.Environment.IsDevelopment());

builder.Services.AddScoped<ISignInService, LocalSignInService>();
builder.Services.AddScoped<ISettingsService, SettingsService>();
builder.Services.AddScoped<CodificationService>();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<DocumentAccess>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddSingleton<ContentSanitizer>();
builder.Services.AddScoped<DocumentService>();
builder.Services.AddScoped<DocumentQueries>();
builder.Services.AddScoped<LibraryService>();
builder.Services.AddScoped<HSSE.Services.Workflow.WorkflowService>();
builder.Services.AddScoped<AudienceResolver>();
builder.Services.AddScoped<HSSE.Services.Workflow.DelegationService>();
builder.Services.AddScoped<HSSE.Services.Reading.ReadingService>();
builder.Services.AddScoped<HSSE.Services.Evidences.EvidenceService>();
builder.Services.AddScoped<HSSE.Services.Reports.DashboardService>();
builder.Services.AddScoped<HSSE.Services.Admin.UserAdminService>();
builder.Services.AddScoped<HSSE.Services.Reports.ReportsService>();
builder.Services.AddSingleton<HSSE.Services.Reports.IPdfExportService, HSSE.Services.Reports.QuestPdfExportService>();

// QuestPDF : licence Community (gratuite pour les petites structures, suffisante pour la démonstration).
// En production DP World : licence commerciale, ou autre implémentation d'IPdfExportService.
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
builder.Services.AddSingleton<HSSE.Services.Reading.ISignatureSealer, HSSE.Services.Reading.DataProtectionSignatureSealer>();
builder.Services.AddScoped<HSSE.BackgroundJobs.ReadingReminders>();
builder.Services.AddScoped<HSSE.BackgroundJobs.WorkflowAlerts>();

// E-mails : SMTP (MailKit) si Smtp:Host est renseigné, sinon écriture dans les journaux (développement, démonstration).
builder.Services.Configure<HSSE.Services.Email.SmtpOptions>(builder.Configuration.GetSection("Smtp"));
if (!string.IsNullOrWhiteSpace(builder.Configuration["Smtp:Host"]))
{
    builder.Services.AddScoped<HSSE.Services.Email.IEmailSender, HSSE.Services.Email.SmtpEmailSender>();
}
else
{
    builder.Services.AddScoped<HSSE.Services.Email.IEmailSender, HSSE.Services.Email.LogEmailSender>();
}

// Tâches de fond : boîte d'envoi (30 s), alertes de retard et d'expiration (10 min).
if (builder.Configuration.GetValue("BackgroundJobs:Enabled", true))
{
    builder.Services.AddHostedService<HSSE.BackgroundJobs.EmailOutboxJob>();
    builder.Services.AddHostedService<HSSE.BackgroundJobs.WorkflowAlertsJob>();
    builder.Services.AddHostedService<HSSE.BackgroundJobs.ReadingRemindersJob>();
}

// Stockage des fichiers : en base par défaut (Render : disque éphémère), sur disque en on-premise.
if (string.Equals(builder.Configuration["Storage:Provider"], "LocalDisk", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddScoped<IFileStorage, LocalDiskFileStorage>();
}
else
{
    builder.Services.AddScoped<IFileStorage, DatabaseFileStorage>();
}
builder.Services.AddScoped<DataSeeder>();
builder.Services.AddScoped<NavigationService>();
builder.Services.AddHttpContextAccessor();

builder.Services.AddControllersWithViews(options =>
{
    // Toute action POST vérifie le jeton anti-falsification.
    options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute());
});
builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");

builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database");

// Derrière un proxy (Render, IIS ARR, load balancer) : schéma et IP réels.
var trustProxy = builder.Configuration.GetValue<bool>("Proxy:TrustForwardedHeaders")
                 || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RENDER"));
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    if (trustProxy)
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    }
});

var app = builder.Build();

// ---------- Migrations + seed au démarrage ----------
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<DataSeeder>().SeedAsync();
    app.Logger.LogInformation("Base {Provider} prête", provider);
}

app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/erreur/500");
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/erreur/{0}");
app.UseMiddleware<SecurityHeadersMiddleware>();

if (!trustProxy)
{
    app.UseHttpsRedirection();
}

var french = new CultureInfo("fr-FR");
app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new RequestCulture(french),
    SupportedCultures = [french],
    SupportedUICultures = [french],
});

app.UseSerilogRequestLogging();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapHealthChecks("/health");
app.MapControllerRoute(
        name: "default",
        pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

await app.RunAsync();

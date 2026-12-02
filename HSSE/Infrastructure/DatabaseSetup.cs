using HSSE.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HSSE.Infrastructure;

public enum DatabaseProvider
{
    Sqlite,
    SqlServer,
    Postgres,
}

/// <summary>
/// Choix du fournisseur de base : <c>Database:Provider</c> (Sqlite, SqlServer, Postgres) et
/// <c>ConnectionStrings:{Provider}</c>. Si la variable <c>DATABASE_URL</c> existe (Render), PostgreSQL est imposé.
/// </summary>
public static class DatabaseSetup
{
    public static DatabaseProvider AddAppDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var (provider, connectionString) = Resolve(configuration);

        switch (provider)
        {
            case DatabaseProvider.SqlServer:
                Register<SqlServerAppDbContext>(services, o => o.UseSqlServer(connectionString,
                    sql => sql.EnableRetryOnFailure(3)));
                break;
            case DatabaseProvider.Postgres:
                Register<PostgresAppDbContext>(services, o => o.UseNpgsql(connectionString,
                    pg => pg.EnableRetryOnFailure(3)));
                break;
            default:
                Register<SqliteAppDbContext>(services, o => o.UseSqlite(connectionString));
                break;
        }

        return provider;
    }

    public static (DatabaseProvider Provider, string ConnectionString) Resolve(IConfiguration configuration)
    {
        var databaseUrl = configuration["DATABASE_URL"];
        if (!string.IsNullOrWhiteSpace(databaseUrl))
        {
            return (DatabaseProvider.Postgres, PostgresUrlToConnectionString(databaseUrl));
        }

        var name = configuration["Database:Provider"] ?? nameof(DatabaseProvider.Sqlite);
        if (!Enum.TryParse<DatabaseProvider>(name, ignoreCase: true, out var provider))
        {
            throw new InvalidOperationException(
                $"Database:Provider « {name} » inconnu. Valeurs possibles : Sqlite, SqlServer, Postgres.");
        }

        var connectionString = configuration.GetConnectionString(provider.ToString());
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"ConnectionStrings:{provider} est vide. Renseignez-la dans appsettings, les user-secrets ou une variable d'environnement.");
        }

        return (provider, connectionString);
    }

    /// <summary>
    /// Convertit une URL <c>postgres://utilisateur:motdepasse@hôte:port/base</c> (format Render / Heroku)
    /// en chaîne de connexion Npgsql.
    /// </summary>
    public static string PostgresUrlToConnectionString(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != "postgres" && uri.Scheme != "postgresql"))
        {
            throw new InvalidOperationException("DATABASE_URL doit être au format postgres://utilisateur:motdepasse@hôte:port/base.");
        }

        var userInfo = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            // Prefer : TLS dès que le serveur le propose (connexions externes Render), sans échouer sur un réseau
            // interne ou une base locale qui ne le propose pas.
            SslMode = SslMode.Prefer,
        };
        return builder.ConnectionString;
    }

    private static void Register<TContext>(IServiceCollection services, Action<DbContextOptionsBuilder> configure)
        where TContext : AppDbContext
    {
        services.AddDbContext<TContext>(configure);
        // Le reste de l'application (Identity, Data Protection, services) dépend du contexte commun.
        services.AddScoped<AppDbContext>(sp => sp.GetRequiredService<TContext>());
    }
}

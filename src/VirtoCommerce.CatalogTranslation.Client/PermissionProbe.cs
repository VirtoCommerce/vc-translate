using System.Text.Json;

namespace VirtoCommerce.CatalogTranslation.Client;

/// <summary>Who the API key belongs to and whether it may read / update catalogs.</summary>
public sealed record UserAccess(string UserName, bool IsAdministrator, IReadOnlySet<string> Permissions)
{
    public const string CatalogRead = "catalog:read";
    public const string CatalogUpdate = "catalog:update";

    public bool CanRead => IsAdministrator || Permissions.Contains(CatalogRead);

    public bool CanUpdate => IsAdministrator || Permissions.Contains(CatalogUpdate);

    public string Describe() => IsAdministrator ? $"{UserName} (administrator)" : UserName;
}

/// <summary>
/// Checks the key with <c>GET /api/platform/security/currentuser</c>. That endpoint answers 200 even for a missing or
/// wrong key, with an empty body, so a missing user name means "not signed in" (finding S4). Administrators have an
/// empty permission list and are allowed everything.
/// </summary>
/// <remarks>
/// Catalog-scoped permissions (<c>SelectedCatalogScope</c>) aren't returned by this endpoint; the platform still
/// enforces them on each call, and those 403s are reported per product.
/// </remarks>
public static class PermissionProbe
{
    public static async Task<UserAccess> GetAccessAsync(VcApiClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        CurrentUserDto? user = await client.GetAsync<CurrentUserDto>("api/platform/security/currentuser", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(user?.UserName))
        {
            throw new VcApiException(System.Net.HttpStatusCode.Unauthorized,
                $"The API key was not accepted by {client.Connection.BaseUrl}. Run 'vc-translate login' or check VC_API_KEY.");
        }

        HashSet<string> permissions = new(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement p in user.Permissions ?? [])
        {
            string? name = p.ValueKind switch
            {
                JsonValueKind.String => p.GetString(),
                JsonValueKind.Object when p.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String => n.GetString(),
                _ => null,
            };
            if (!string.IsNullOrWhiteSpace(name))
            {
                permissions.Add(name);
            }
        }

        return new UserAccess(user.UserName, user.IsAdministrator, permissions);
    }
}

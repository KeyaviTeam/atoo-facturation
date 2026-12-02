using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Atoo.Billing.DevTools;

/// <summary>
/// Fabrique des jetons au format de Spring (HS256, mêmes claims),
/// signés avec le secret de DÉVELOPPEMENT lu dans les secrets locaux.
/// </summary>
internal static class DevTokens
{
    public const string Issuer = "atoo-backend";

    /// <summary>Une journée de travail : assez pour tester, assez court si un jeton traîne.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    public static string For(DevPerson person, string secret)
    {
        var now = DateTimeOffset.UtcNow;
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer,
            ["sub"] = person.Id.ToString(),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.Add(Lifetime).ToUnixTimeSeconds(),
            ["principalType"] = person.Kind,
            ["tokenType"] = "ACCESS",
        };

        // Les claims propres à chaque type de compte, comme Spring les émet.
        switch (person.Kind)
        {
            case "CLIENT":
                claims["clientId"] = 1001L;
                break;
            case "EMPLOYEE":
                claims["employeeId"] = 2001L;
                claims["establishmentId"] = 1L;
                claims["establishmentPublicId"] = DevData.HotelId.ToString();
                claims["permissions"] = person.Permissions;
                claims["isOwner"] = person.IsOwner;
                break;
            case "BACKOFFICE":
                claims["backofficeUserId"] = 3001L;
                claims["permissions"] = person.Permissions;
                break;
        }

        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["alg"] = "HS256" }));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        return $"{header}.{payload}.{Sign($"{header}.{payload}", secret)}";
    }

    private static string Sign(string signingInput, string secret) =>
        Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes(signingInput)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

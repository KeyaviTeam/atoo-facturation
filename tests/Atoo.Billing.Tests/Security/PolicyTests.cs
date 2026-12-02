using System.Security.Claims;
using Atoo.Billing.Api.Security;
using Atoo.Billing.Tests.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Atoo.Billing.Tests.Security;

/// <summary>
/// Le voyageur, l'hôtel et les autres services ont chacun leur périmètre,
/// étanche ; ATOO n'a aucun accès ici (ses agents n'ont pas à lire l'argent
/// des hôtels).
/// </summary>
public sealed class PolicyTests(BillingApiFactory factory) : IClassFixture<BillingApiFactory>
{
    private async Task<bool> Allows(string policy, params Claim[] claims)
    {
        var authorization = factory.Services.GetRequiredService<IAuthorizationService>();
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "test"));
        return (await authorization.AuthorizeAsync(user, resource: null, policy)).Succeeded;
    }

    private static Claim Type(string principalType) => new(AtooClaims.PrincipalType, principalType);

    private static readonly Claim Hotel = new(AtooClaims.EstablishmentPublicId, TestTokens.HotelPublicId);

    private static Claim Permission(string permission) => new(AtooClaims.Permissions, permission);

    [Theory]
    [InlineData(AtooPolicies.BillingCollect, AtooPermissions.BillingCollect)]
    [InlineData(AtooPolicies.BillingAdjust, AtooPermissions.BillingAdjust)]
    public async Task L_hotel_exige_un_hotel_ET_la_permission(string policy, string permission)
    {
        Assert.True(await Allows(policy, Type(PrincipalTypes.Employee), Hotel, Permission(permission)));

        // Sans la permission (une femme de chambre, par exemple).
        Assert.False(await Allows(policy, Type(PrincipalTypes.Employee), Hotel, Permission("stay.requests")));

        // Sans hôtel (compte tout juste inscrit) : au nom de quel hôtel ?
        Assert.False(await Allows(policy, Type(PrincipalTypes.Employee), Permission(permission)));
    }

    [Fact]
    public async Task Encaisser_ne_donne_pas_le_droit_de_corriger()
    {
        // La caisse et la décision sont deux droits distincts : c'est ce qui
        // rend la règle des quatre yeux possible.
        Assert.False(await Allows(AtooPolicies.BillingAdjust,
            Type(PrincipalTypes.Employee), Hotel, Permission(AtooPermissions.BillingCollect)));
    }

    [Fact]
    public async Task Le_proprietaire_a_les_permissions_sans_qu_elles_soient_ecrites()
    {
        var owner = new Claim(AtooClaims.IsOwner, "true");
        Assert.True(await Allows(AtooPolicies.BillingCollect, Type(PrincipalTypes.Employee), Hotel, owner));
        Assert.True(await Allows(AtooPolicies.BillingAdjust, Type(PrincipalTypes.Employee), Hotel, owner));
    }

    [Fact]
    public async Task Un_identifiant_d_hotel_qui_n_est_pas_un_UUID_est_refuse()
    {
        Assert.False(await Allows(AtooPolicies.BillingCollect,
            Type(PrincipalTypes.Employee), new Claim(AtooClaims.EstablishmentPublicId, "7"), Permission(AtooPermissions.BillingCollect)));
    }

    [Fact]
    public async Task Un_voyageur_n_entre_que_dans_le_perimetre_voyageur()
    {
        Assert.True(await Allows(AtooPolicies.Client, Type(PrincipalTypes.Client)));
        // Même avec des claims d'employé ajoutés à la main : c'est le type qui compte.
        Assert.False(await Allows(AtooPolicies.BillingCollect,
            Type(PrincipalTypes.Client), Hotel, Permission(AtooPermissions.BillingCollect)));
    }

    [Fact]
    public async Task Un_employe_n_entre_pas_dans_le_perimetre_voyageur()
    {
        Assert.False(await Allows(AtooPolicies.Client, Type(PrincipalTypes.Employee), Hotel));
    }

    [Fact]
    public async Task Un_agent_ATOO_n_a_acces_a_rien_ici()
    {
        Assert.False(await Allows(AtooPolicies.BillingCollect,
            Type(PrincipalTypes.Backoffice), Hotel, Permission(AtooPermissions.BillingCollect)));
        Assert.False(await Allows(AtooPolicies.BillingAdjust,
            Type(PrincipalTypes.Backoffice), Hotel, Permission(AtooPermissions.BillingAdjust)));
        Assert.False(await Allows(AtooPolicies.Client, Type(PrincipalTypes.Backoffice)));
    }
}

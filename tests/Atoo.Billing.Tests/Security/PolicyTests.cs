using System.Net;
using Atoo.Billing.Tests.Endpoints;
using Atoo.Billing.Tests.Support;

namespace Atoo.Billing.Tests.Security;

/// <summary>
/// Les droits du personnel : le jeton dit QUI est l'employé, la copie locale
/// des droits dit ce qu'il peut faire, et dans QUEL hôtel. Ces tests passent
/// par une vraie route et une vraie base.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class PolicyTests(PostgresFixture database)
{
    private static readonly string FolioUrl = $"{BillingScenario.Prefix}/hotel/invoices";
    private static readonly string ManagerUrl = $"{BillingScenario.Prefix}/hotel/adjustments";

    private static async Task<HttpResponseMessage> Get(HttpClient client, string url, string? hotel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (hotel is not null)
        {
            request.Headers.Add("X-Establishment-Id", hotel);
        }
        return await client.SendAsync(request);
    }

    private static HttpClient Staff(BillingApi api, Guid subject) => api.ClientFor(TestTokens.Employee(hotelPublicId: null, subject: subject.ToString()));

    [Fact]
    public async Task Avec_le_droit_sur_l_hotel_de_l_en_tete_l_employe_entre()
    {
        using var api = new BillingApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["billing.collect"]);

        Assert.Equal(HttpStatusCode.OK, (await Get(Staff(api, person), FolioUrl, hotel.ToString())).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("7")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Sans_hotel_lisible_dans_l_en_tete_l_employe_est_refuse(string? header)
    {
        using var api = new BillingApi(database);
        var person = Guid.NewGuid();
        await api.GrantAsync(Guid.NewGuid(), person, ["billing.collect"]);

        Assert.Equal(HttpStatusCode.Forbidden, (await Get(Staff(api, person), FolioUrl, header)).StatusCode);
    }

    [Fact]
    public async Task Un_employe_qui_met_l_hotel_d_un_autre_dans_l_en_tete_est_refuse()
    {
        using var api = new BillingApi(database);
        var (mine, theirs, person) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(mine, person, ["billing.collect", "billing.adjust"]);

        var response = await Get(Staff(api, person), FolioUrl, theirs.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ESTABLISHMENT_ACCESS_DENIED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Sans_droits_connus_pour_lui_l_employe_est_refuse()
    {
        // Le message de droits n'est pas (encore) arrivé : fermé par défaut.
        using var api = new BillingApi(database);

        Assert.Equal(HttpStatusCode.Forbidden, (await Get(Staff(api, Guid.NewGuid()), FolioUrl, Guid.NewGuid().ToString())).StatusCode);
    }

    [Fact]
    public async Task Sans_la_permission_l_employe_est_refuse()
    {
        using var api = new BillingApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["stay.requests", "rooms.view"]);

        var response = await Get(Staff(api, person), FolioUrl, hotel.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("INSUFFICIENT_PERMISSION", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Encaisser_ne_donne_pas_le_droit_de_decider_des_corrections()
    {
        // La caisse et la décision sont deux droits distincts : c'est ce qui
        // rend la règle des quatre yeux possible.
        using var api = new BillingApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["billing.collect"]);

        Assert.Equal(HttpStatusCode.Forbidden, (await Get(Staff(api, person), ManagerUrl, hotel.ToString())).StatusCode);
    }

    [Fact]
    public async Task Le_proprietaire_a_toutes_les_permissions_sans_qu_elles_soient_ecrites()
    {
        using var api = new BillingApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, [], isOwner: true);

        Assert.Equal(HttpStatusCode.OK, (await Get(Staff(api, person), FolioUrl, hotel.ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get(Staff(api, person), ManagerUrl, hotel.ToString())).StatusCode);
    }

    [Fact]
    public async Task Un_acces_retire_ferme_la_porte_tout_de_suite()
    {
        using var api = new BillingApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["billing.collect"], isOwner: true, revision: 1);
        using var client = Staff(api, person);
        Assert.Equal(HttpStatusCode.OK, (await Get(client, FolioUrl, hotel.ToString())).StatusCode);

        await api.GrantAsync(hotel, person, ["billing.collect"], isOwner: true, revoked: true, revision: 2);

        // Même jeton, toujours valide : c'est la copie des droits qui décide.
        var response = await Get(client, FolioUrl, hotel.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ESTABLISHMENT_ACCESS_DENIED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_ancien_message_arrive_en_retard_ne_rend_pas_des_droits_retires()
    {
        using var api = new BillingApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["billing.collect"], revoked: true, revision: 5);

        // Révision 4, plus ancienne, qui donnait des droits : ignorée.
        var applied = await api.GrantAsync(hotel, person, ["billing.collect", "billing.adjust"], isOwner: true, revision: 4);

        Assert.False(applied);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(Staff(api, person), FolioUrl, hotel.ToString())).StatusCode);
    }

    [Fact]
    public async Task Le_meme_message_recu_deux_fois_ne_change_rien()
    {
        using var api = new BillingApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());

        Assert.True(await api.GrantAsync(hotel, person, ["billing.collect"], revision: 3));
        Assert.False(await api.GrantAsync(hotel, person, ["billing.collect"], revision: 3));
    }

    [Fact]
    public async Task Les_droits_d_un_hotel_ne_valent_pas_pour_un_autre()
    {
        // Même personne, deux hôtels : gérant dans l'un, rien dans l'autre.
        using var api = new BillingApi(database);
        var (first, second, person) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(first, person, ["billing.collect", "billing.adjust"]);
        await api.GrantAsync(second, person, ["rooms.view"]);
        using var client = Staff(api, person);

        Assert.Equal(HttpStatusCode.OK, (await Get(client, ManagerUrl, first.ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(client, ManagerUrl, second.ToString())).StatusCode);
    }

    [Fact]
    public async Task Un_voyageur_n_entre_pas_chez_l_hotel_meme_avec_l_en_tete()
    {
        using var api = new BillingApi(database);
        using var guest = api.ClientFor(TestTokens.Client());

        Assert.Equal(HttpStatusCode.Forbidden, (await Get(guest, FolioUrl, TestTokens.HotelPublicId)).StatusCode);
    }

    [Fact]
    public async Task Un_service_n_agit_pas_comme_un_employe()
    {
        using var api = new BillingApi(database);
        using var service = api.ServiceClient(TestTokens.Service("sejour-service"));

        Assert.Equal(HttpStatusCode.Forbidden, (await Get(service, FolioUrl, TestTokens.HotelPublicId)).StatusCode);
    }

    [Fact]
    public async Task Un_message_de_droits_incoherent_est_refuse_net()
    {
        using var api = new BillingApi(database);

        await Assert.ThrowsAsync<ArgumentException>(() => api.GrantAsync(Guid.Empty, Guid.NewGuid(), ["billing.collect"]));
        await Assert.ThrowsAsync<ArgumentException>(() => api.GrantAsync(Guid.NewGuid(), Guid.NewGuid(), ["billing.collect"], revision: -1));
        await Assert.ThrowsAsync<ArgumentException>(() => api.GrantAsync(Guid.NewGuid(), Guid.NewGuid(), [new string('x', 101)]));
    }
}

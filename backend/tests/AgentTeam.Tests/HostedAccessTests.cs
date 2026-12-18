using System.Security.Claims;
using AgentTeam.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AgentTeam.Tests;

public sealed class HostedAccessTests
{
    [Fact]
    public void Missing_Entra_Settings_Prevent_Hosted_Startup()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() =>
            services.AddHostedAccess(new ConfigurationBuilder().Build()));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("tid", false)]
    [InlineData("oid", false)]
    [InlineData("azp", false)]
    [InlineData("scp", false)]
    public async Task Hosted_Access_Requires_Owner_Tenant_Client_And_Delegated_Scope(string? wrongClaim, bool allowed)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["Entra:TenantId"] = Guid.NewGuid().ToString();
        config["Entra:ApiClientId"] = Guid.NewGuid().ToString();
        config["Entra:SpaClientId"] = Guid.NewGuid().ToString();
        config["Entra:OwnerObjectId"] = Guid.NewGuid().ToString();
        config["Entra:WebOrigin"] = "https://web.example.org";
        var services = new ServiceCollection().AddLogging();
        services.AddHostedAccess(config);
        await using var provider = services.BuildServiceProvider();
        var policy = provider.GetRequiredService<IOptions<AuthorizationOptions>>().Value.FallbackPolicy;
        Assert.NotNull(policy);
        var identity = new ClaimsIdentity("test");
        foreach (var (claim, value) in new Dictionary<string, string?>
        {
            ["tid"] = config["Entra:TenantId"],
            ["azp"] = config["Entra:SpaClientId"],
            ["oid"] = config["Entra:OwnerObjectId"],
            ["scp"] = "other access_as_user"
        })
        {
            identity.AddClaim(new Claim(claim, claim == wrongClaim ? "not_access_as_user" : value!));
        }

        var auth = provider.GetRequiredService<IAuthorizationService>();
        var result = await auth.AuthorizeAsync(new ClaimsPrincipal(identity), null, policy);
        Assert.Equal(allowed, result.Succeeded);
    }
}

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using AgentTeam.Api.Endpoints;
using Microsoft.AspNetCore.Authentication;

namespace AgentTeam.Api;

public static class HostedAccess
{
    public static void AddHostedAccess(this IServiceCollection services, IConfiguration configuration)
    {
        string RequiredId(string key) =>
            Guid.TryParse(configuration[$"Entra:{key}"], out var id) && id != Guid.Empty
                ? id.ToString()
                : throw new InvalidOperationException($"Hosted mode requires Entra:{key}.");

        var tenant = RequiredId("TenantId");
        var audience = RequiredId("ApiClientId");
        var client = RequiredId("SpaClientId");
        var owner = RequiredId("OwnerObjectId");
        if (!Uri.TryCreate(configuration["Entra:WebOrigin"], UriKind.Absolute, out var origin) ||
            origin.Scheme != Uri.UriSchemeHttps || origin.AbsolutePath != "/")
        {
            throw new InvalidOperationException("Hosted mode requires an HTTPS Entra:WebOrigin.");
        }

        services.AddCors(options => options.AddDefaultPolicy(policy =>
            policy.WithOrigins(origin.GetLeftPart(UriPartial.Authority)).AllowAnyHeader().AllowAnyMethod()));
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddScheme<AuthenticationSchemeOptions, RunnerAuthentication>("Runner", null)
            .AddJwtBearer(options =>
        {
            options.Authority = $"https://login.microsoftonline.com/{tenant}/v2.0";
            options.Audience = audience;
            options.MapInboundClaims = false;
        });
        services.AddAuthorization(options =>
        {
            options.AddPolicy("DeviceOnly", policy =>
                policy.AddAuthenticationSchemes("Runner").RequireAuthenticatedUser());
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireClaim("tid", tenant)
                .RequireClaim("azp", client)
                .RequireClaim("oid", owner)
                .RequireAssertion(context => context.User.FindAll("scp")
                    .Any(scope => scope.Value.Split(' ').Contains("access_as_user")))
                .Build();
        });
    }
}

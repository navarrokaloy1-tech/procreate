using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using ProCreateApi.Controllers;
using ProCreateApi.Models;
using ProCreateApi.Services.Auth;

namespace ProCreateApi.Tests;

/// <summary>
/// An account still on the temporary password an administrator issued may
/// change that password and do nothing else.
///
/// The console already sends such a session to the password page, but that
/// is a prompt: the token is valid and the browser is the only thing obeying
/// it. These cover the rule where it is answered instead - in the pipeline,
/// where clearing the browser's storage or skipping the browser does not
/// help.
/// </summary>
public class TemporaryPasswordGateTests : IDisposable
{
    private readonly TestClinic _clinic = new();

    public void Dispose() => _clinic.Dispose();

    // --- Who the gate turns away ----------------------------------------

    [Fact]
    public void An_ordinary_endpoint_is_shut_to_a_temporary_password_session()
    {
        Assert.True(TemporaryPasswordGate.Refuses(Request(Temporary())));
    }

    [Fact]
    public void Changing_the_password_is_the_one_thing_it_may_still_do()
    {
        Assert.False(TemporaryPasswordGate.Refuses(
            Request(Temporary(), new AllowWhilePasswordTemporaryAttribute())));
    }

    [Fact]
    public void A_public_endpoint_stays_public()
    {
        // Sign-in above all: the browser attaches the token to every call,
        // and refusing this one would leave the account unable to sign in
        // and so unable to reach the page that would release it.
        Assert.False(TemporaryPasswordGate.Refuses(
            Request(Temporary(), new AllowAnonymousAttribute())));
    }

    [Fact]
    public void A_settled_session_is_refused_nothing()
    {
        Assert.False(TemporaryPasswordGate.Refuses(Request(Settled())));
    }

    [Fact]
    public void An_unsigned_request_is_not_this_filter_s_business()
    {
        // The fallback policy turns these away; the gate has no opinion.
        Assert.False(TemporaryPasswordGate.Refuses(Request(new ClaimsPrincipal())));
    }

    [Fact]
    public void The_refusal_says_what_to_do_about_it()
    {
        var context = Request(Temporary());
        new TemporaryPasswordGate().OnAuthorization(context);

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        Assert.Contains("temporary password", result.Value!.ToString()!,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_real_change_password_endpoint_is_the_one_let_through()
    {
        // Reading the attribute off the live controller, so the exemption
        // cannot quietly go missing and shut an account out of the only
        // thing that would release it.
        var action = typeof(AuthController).GetMethod(nameof(AuthController.ChangePassword))!;

        Assert.Single(action.GetCustomAttributes(
            typeof(AllowWhilePasswordTemporaryAttribute), inherit: true));
    }

    [Fact]
    public void Nothing_else_in_the_API_is_let_through()
    {
        // An exemption is a hole in the rule, so there is exactly one.
        var exempt = typeof(AuthController).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods())
            .Where(m => m.GetCustomAttributes(
                typeof(AllowWhilePasswordTemporaryAttribute), inherit: true).Length > 0)
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}")
            .ToList();

        Assert.Equal(new[] { $"{nameof(AuthController)}.{nameof(AuthController.ChangePassword)}" },
            exempt);
    }

    // --- What the token says --------------------------------------------

    [Fact]
    public async Task A_session_started_on_a_temporary_password_says_so()
    {
        var user = Account(mustChangePassword: true);

        var claims = ClaimsOf(await Tokens().CreateStaffSessionAsync(user));

        Assert.Equal("true", claims[TokenIssuer.MustChangePasswordClaim]);
    }

    [Fact]
    public async Task An_ordinary_session_carries_nothing_extra()
    {
        var user = Account(mustChangePassword: false);

        var claims = ClaimsOf(await Tokens().CreateStaffSessionAsync(user));

        Assert.False(claims.ContainsKey(TokenIssuer.MustChangePasswordClaim));
    }

    [Fact]
    public void The_token_handed_back_after_the_change_releases_the_session()
    {
        var user = Account(mustChangePassword: true);

        // What the controller does: the flag comes down, then a fresh token.
        user.MustChangePassword = false;
        var claims = ClaimsOf(Tokens().RefreshStaffToken(user));

        Assert.False(claims.ContainsKey(TokenIssuer.MustChangePasswordClaim));
        Assert.Equal(user.Id.ToString(), Claim(claims, ClaimTypes.NameIdentifier));
        Assert.Equal(user.Username, Claim(claims, ClaimTypes.Name));
        Assert.Equal(user.Role, Claim(claims, ClaimTypes.Role));
    }

    [Fact]
    public void A_refreshed_token_does_not_pretend_they_just_signed_in()
    {
        var user = Account(mustChangePassword: true);
        user.LastLoginAt = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

        Tokens().RefreshStaffToken(user);

        Assert.Equal(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc), user.LastLoginAt);
    }

    // --- Fixtures --------------------------------------------------------

    private static ClaimsPrincipal Temporary() =>
        new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "4"),
            new Claim(ClaimTypes.Name, "jane.doe"),
            new Claim(ClaimTypes.Role, Roles.Secretary),
            new Claim(TokenIssuer.MustChangePasswordClaim, "true")
        }, "TestAuth"));

    private static ClaimsPrincipal Settled() =>
        TestClinic.Account(4, "jane.doe", Roles.Secretary);

    /// <summary>One request at an endpoint carrying the given attributes.</summary>
    private static AuthorizationFilterContext Request(ClaimsPrincipal who,
        params object[] endpointMetadata)
    {
        ActionDescriptor descriptor = new ControllerActionDescriptor
        {
            EndpointMetadata = endpointMetadata.ToList()
        };

        var actionContext = new ActionContext(
            new DefaultHttpContext { User = who }, new RouteData(), descriptor);

        return new AuthorizationFilterContext(actionContext, new List<IFilterMetadata>());
    }

    private User Account(bool mustChangePassword)
    {
        var user = new User
        {
            Username = "jane.doe",
            FullName = "Jane Doe",
            Role = Roles.Secretary,
            PasswordHash = "not-a-real-hash",
            MustChangePassword = mustChangePassword
        };
        _clinic.Db.Users.Add(user);
        _clinic.Db.SaveChanges();
        return user;
    }

    private TokenIssuer Tokens() => new(_clinic.Db, new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = "a-test-signing-key-of-at-least-32-characters",
            ["Jwt:Issuer"] = "procreate-api",
            ["Jwt:Audience"] = "procreate-ui"
        }).Build());

    /// <summary>
    /// One claim, under whichever name it was written. Writing a token maps
    /// the .NET claim-type URIs onto their short JWT names, so a test that
    /// asked for the URI alone would be asking for a name that is not there.
    /// </summary>
    private static string Claim(Dictionary<string, string> claims, string type)
    {
        if (claims.TryGetValue(type, out var direct)) return direct;

        if (JwtSecurityTokenHandler.DefaultOutboundClaimTypeMap.TryGetValue(type, out var jwtName)
            && claims.TryGetValue(jwtName, out var mapped))
            return mapped;

        throw new KeyNotFoundException($"No {type} claim; the token carries " +
                                       string.Join(", ", claims.Keys));
    }

    private static Dictionary<string, string> ClaimsOf(object session)
    {
        var token = session as string ?? Payload.Value<string>(session, "token")!;
        return new JwtSecurityTokenHandler().ReadJwtToken(token)
            .Claims.GroupBy(c => c.Type)
            .ToDictionary(g => g.Key, g => g.First().Value);
    }
}

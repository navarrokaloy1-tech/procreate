using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace ProCreateApi.Tests;

/// <summary>
/// Runs the framework's own authorization over the attributes an endpoint
/// carries.
///
/// Reading the attribute and believing it would only prove that somebody
/// typed a role name; this evaluates the policy the pipeline would build
/// from it against a real signed-in account, so a test can say that a doctor
/// is refused rather than that the source mentions "Secretary".
/// </summary>
public static class EndpointPolicy
{
    private static readonly IServiceProvider Services = Build();

    private static IServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        return services.BuildServiceProvider();
    }

    public static MethodInfo Action<T>(string name) =>
        typeof(T).GetMethod(name)
        ?? throw new InvalidOperationException($"{typeof(T).Name} has no {name}.");

    public static async Task<bool> Allows(MethodInfo action, ClaimsPrincipal who)
    {
        var attributes = action
            .GetCustomAttributes(inherit: true)
            .OfType<IAuthorizeData>()
            .Concat(action.DeclaringType!
                .GetCustomAttributes(inherit: true)
                .OfType<IAuthorizeData>())
            .ToList();

        if (attributes.Count == 0) return true;

        var policyProvider = Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var policy = await AuthorizationPolicy.CombineAsync(policyProvider, attributes);
        if (policy is null) return true;

        var authorization = Services.GetRequiredService<IAuthorizationService>();
        var result = await authorization.AuthorizeAsync(who, resource: null, policy);
        return result.Succeeded;
    }
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ProCreateApi.Services.Auth;

/// <summary>
/// Marks an endpoint that a session still holding a temporary password may
/// reach. Changing that password is the obvious one, and the point of the
/// exercise; everything else waits.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class AllowWhilePasswordTemporaryAttribute : Attribute
{
}

/// <summary>
/// Holds an account to choosing its own password before it may do anything
/// else.
///
/// The console already sends such a session to the password page and keeps
/// it there, but that is a prompt rather than a restriction: the token is a
/// valid token, and until now every endpoint took it. Somebody who cleared
/// the browser's storage, or who skipped the browser altogether, worked the
/// whole system on a password an administrator had read out over the phone.
/// This is the same rule, answered where it cannot be walked around.
///
/// Registered globally, so a new endpoint is covered by existing and has to
/// say so to opt out, rather than being forgotten into being reachable.
/// </summary>
public sealed class TemporaryPasswordGate : IAuthorizationFilter
{
    internal const string Message =
        "This account is still on the temporary password it was issued. " +
        "Choose your own password before going on.";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (!Refuses(context)) return;

        context.Result = new ObjectResult(new { message = Message })
        {
            StatusCode = StatusCodes.Status403Forbidden
        };
    }

    /// <summary>Whether this request is one the gate turns away.</summary>
    internal static bool Refuses(AuthorizationFilterContext context)
    {
        var metadata = context.ActionDescriptor.EndpointMetadata;

        // A public endpoint is public whoever happens to be holding a token,
        // and the browser attaches one to every call it makes. Sign-in is
        // among them: refusing it would strand an account that had signed
        // out, because it could then neither sign in nor change the password
        // that is the only thing standing in its way.
        if (metadata.OfType<IAllowAnonymous>().Any()) return false;

        if (metadata.OfType<AllowWhilePasswordTemporaryAttribute>().Any()) return false;

        return context.HttpContext.User.MustChangePassword();
    }
}

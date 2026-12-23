using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;

namespace AndreGoepel.Marten.Identity.Blazor.Components.Account;

/// <summary>
/// Validates the antiforgery token on a state-changing account form POST. The
/// account pages render an <c>&lt;AntiforgeryToken /&gt;</c>, but a plain minimal-API
/// <c>MapPost</c> carries no antiforgery metadata, so <c>UseAntiforgery</c> never
/// validates it (only the <c>[FromForm]</c> Logout endpoint is covered automatically).
/// <c>SameSite=Lax</c> does not stop a same-site subdomain from forging a top-level
/// POST, so each such endpoint validates the token explicitly (MIB-5, CWE-352).
/// </summary>
internal sealed class ValidateAntiforgeryEndpointFilter(IAntiforgery antiforgery) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next
    )
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context.HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest("Invalid antiforgery token.");
        }

        return await next(context);
    }
}

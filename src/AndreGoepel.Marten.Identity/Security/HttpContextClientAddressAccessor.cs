using Microsoft.AspNetCore.Http;

namespace AndreGoepel.Marten.Identity.Security;

/// <summary>
/// Default <see cref="IClientAddressAccessor"/> backed by <see cref="IHttpContextAccessor"/>.
/// Returns the connection's remote address when a request is in flight (static-SSR form posts and
/// the sign-in middleware handoff) and <see langword="null"/> mid-circuit.
/// </summary>
internal sealed class HttpContextClientAddressAccessor(IHttpContextAccessor httpContextAccessor)
    : IClientAddressAccessor
{
    public string? GetClientAddress() =>
        httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
}

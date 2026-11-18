using System.Net;

namespace RagPoc.Web.Services;

/// <summary>
/// Turns away requests that don't come from this machine, unless <see cref="SettingName"/> is true. The app has no
/// sign-in, so this is what keeps it private when it is started on a network address by mistake (<c>--urls</c>,
/// <c>ASPNETCORE_URLS</c>, a container's port binding). AllowedHosts can't do that: it compares the Host header, which
/// any client can set. Behind a reverse proxy on the same machine every request arrives from loopback, so such a proxy
/// must provide the access control itself.
/// </summary>
public static class LocalClientsOnly
{
    public const string SettingName = "Rag:AllowRemoteClients";

    public const string RejectionMessage = "This demo only accepts connections from the machine it runs on.";

    /// <summary>True for loopback addresses (IPv4, IPv6, IPv4-mapped IPv6), and for in-process callers without an address.</summary>
    public static bool IsLocal(IPAddress? address) =>
        address is null || IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);

    public static IApplicationBuilder UseLocalClientsOnly(this IApplicationBuilder app, bool allowRemoteClients)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (allowRemoteClients)
        {
            return app;
        }

        return app.Use(async (context, next) =>
        {
            if (!IsLocal(context.Connection.RemoteIpAddress))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync(RejectionMessage, context.RequestAborted);
                return;
            }

            await next(context);
        });
    }
}

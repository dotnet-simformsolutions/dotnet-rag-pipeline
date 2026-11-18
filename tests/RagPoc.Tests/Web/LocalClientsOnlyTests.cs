using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using RagPoc.Web.Services;

namespace RagPoc.Tests.Web;

/// <summary>
/// Review finding RPOC-005: AllowedHosts only compares the Host header, which any client can set, so it can't keep the
/// app private. Requests from other machines are now refused unless Rag:AllowRemoteClients is set.
/// Remote addresses below are from the documentation ranges (RFC 5737 / RFC 3849).
/// </summary>
public class LocalClientsOnlyTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.0.0.5", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("192.0.2.10", false)]
    [InlineData("::ffff:192.0.2.10", false)]
    [InlineData("2001:db8::1", false)]
    public void Only_loopback_addresses_count_as_this_machine(string address, bool expected) =>
        Assert.Equal(expected, LocalClientsOnly.IsLocal(IPAddress.Parse(address)));

    [Theory]
    [InlineData("192.0.2.10", false, StatusCodes.Status403Forbidden)]
    [InlineData("192.0.2.10", true, StatusCodes.Status200OK)]
    [InlineData("127.0.0.1", false, StatusCodes.Status200OK)]
    public async Task Requests_from_other_machines_are_refused_unless_remote_clients_are_allowed(string remote, bool allowRemote, int expected)
    {
        var app = new ApplicationBuilder(new ServiceCollection().BuildServiceProvider());
        app.UseLocalClientsOnly(allowRemote);
        app.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        context.Request.Headers.Host = "localhost"; // a client can send any Host header; it must not matter
        context.Response.Body = new MemoryStream();

        await app.Build()(context);

        Assert.Equal(expected, context.Response.StatusCode);
    }
}

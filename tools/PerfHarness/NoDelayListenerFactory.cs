using System.Net.Sockets;
using SmtpServer;
using SmtpServer.Net;

namespace GraphMailer.PerfHarness;

/// <summary>
/// Experiment (--nodelay): SmtpServer's own factory, except that the listening socket has
/// Nagle switched off, which accepted sockets inherit. SmtpServer flushes every reply on its
/// own; with Nagle on, the second reply to a pipelined MAIL/RCPT/DATA group waits for the
/// client's delayed ACK.
/// </summary>
internal sealed class NoDelayListenerFactory : IEndpointListenerFactory
{
    public IEndpointListener CreateListener(IEndpointDefinition endpointDefinition)
    {
        var tcp = new TcpListener(endpointDefinition.Endpoint);
        tcp.Server.NoDelay = true;
        tcp.Start();
        // EndpointListener's constructor is internal to SmtpServer.
        var ctor = typeof(EndpointListener).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)[0];
        return (IEndpointListener)ctor.Invoke([tcp, (Action)(() => tcp.Stop())]);
    }
}

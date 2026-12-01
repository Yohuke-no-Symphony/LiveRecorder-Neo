using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal static class LocalPorts
{
    internal static int Available(bool lan = false)
    {
        for (var attempt = 0; attempt < 64; attempt++)
        {
            var port = RandomNumberGenerator.GetInt32(10001, 65536);
            using var listener = new TcpListener(lan ? IPAddress.Any : IPAddress.Loopback, port);
            try
            {
                listener.Start();
                return port;
            }
            catch (SocketException error) when (error.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
            {
            }
        }
        throw new IOException("未找到可用的本机端口。");
    }

    internal static bool InUse(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (current is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied } ||
                current is Microsoft.AspNetCore.Connections.AddressInUseException)
            {
                return true;
            }
        }
        return false;
    }
}

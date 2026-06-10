using System.Net.Sockets;
using System.Text;

namespace GregMc;

/// <summary>
/// Minimal Source-RCON client, used to send "stop" (and other commands) to running Java servers.
/// </summary>
public sealed class RconClient : IDisposable
{
    private const int TypeAuth = 3;
    private const int TypeCommand = 2;

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private int _requestId;

    private RconClient(TcpClient tcp)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    public static async Task<RconClient> ConnectAsync(string host, int port, string password, TimeSpan timeout)
    {
        var tcp = new TcpClient();
        using var cts = new CancellationTokenSource(timeout);
        await tcp.ConnectAsync(host, port, cts.Token);

        var client = new RconClient(tcp);
        var (id, _) = await client.SendPacketAsync(TypeAuth, password, cts.Token);
        if (id == -1)
        {
            client.Dispose();
            throw new GregError("RCON authentication failed (wrong password?).");
        }
        return client;
    }

    public async Task<string> SendCommandAsync(string command, CancellationToken ct = default)
    {
        var (_, body) = await SendPacketAsync(TypeCommand, command, ct);
        return body;
    }

    private async Task<(int id, string body)> SendPacketAsync(int type, string body, CancellationToken ct)
    {
        var id = ++_requestId;
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var length = 4 + 4 + bodyBytes.Length + 2;

        var packet = new byte[4 + length];
        BitConverter.GetBytes(length).CopyTo(packet, 0);
        BitConverter.GetBytes(id).CopyTo(packet, 4);
        BitConverter.GetBytes(type).CopyTo(packet, 8);
        bodyBytes.CopyTo(packet, 12);
        // two trailing null bytes already zero-initialized

        await _stream.WriteAsync(packet, ct);

        var header = await ReadExactAsync(4, ct);
        var responseLength = BitConverter.ToInt32(header);
        var payload = await ReadExactAsync(responseLength, ct);

        var responseId = BitConverter.ToInt32(payload, 0);
        var responseBody = Encoding.UTF8.GetString(payload, 8, Math.Max(0, responseLength - 10));
        return (responseId, responseBody);
    }

    private async Task<byte[]> ReadExactAsync(int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = await _stream.ReadAsync(buffer.AsMemory(offset, count - offset), ct);
            if (read == 0)
                throw new IOException("RCON connection closed unexpectedly.");
            offset += read;
        }
        return buffer;
    }

    public void Dispose()
    {
        _stream.Dispose();
        _tcp.Dispose();
    }
}

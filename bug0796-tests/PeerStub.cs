// Loopback RFC6455 peer stub for WebSocket teardown tests: controlled handshake delay,
// controlled behavior on client close frame, live-socket and close-frame oracles.
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal enum PeerCloseMode
{
    Silent,      // never answer the close frame, keep the socket open
    RstAfter,    // answer with TCP RST after CloseAfterMs
    RespondAfter // echo the close frame after CloseAfterMs, then FIN
}

internal sealed class PeerStub : IDisposable
{
    private const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private readonly TcpListener _listener;
    private readonly List<TcpClient> _clients = new List<TcpClient>();
    private readonly object _gate = new object();
    private long _upgrades;
    private long _closeFrames;
    private long _live;
    private long _firstCloseFrameTs = -1;
    private long _firstTeardownTs = -1;
    private volatile bool _stop;

    public int HandshakeDelayMs;
    public PeerCloseMode CloseMode = PeerCloseMode.Silent;
    public int CloseAfterMs;

    public int Port { get; }
    public long Upgrades => Interlocked.Read(ref _upgrades);
    public long CloseFrames => Interlocked.Read(ref _closeFrames);
    public long Live => Interlocked.Read(ref _live);
    public long FirstCloseFrameTs => Interlocked.Read(ref _firstCloseFrameTs);
    public long FirstTeardownTs => Interlocked.Read(ref _firstTeardownTs);

    public PeerStub()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Thread accept = new Thread(AcceptLoop);
        accept.IsBackground = true;
        accept.Start();
    }

    private void AcceptLoop()
    {
        while (!_stop)
        {
            TcpClient client;
            try { client = _listener.AcceptTcpClient(); }
            catch { break; }
            lock (_gate) { _clients.Add(client); }
            Thread worker = new Thread(() => Serve(client));
            worker.IsBackground = true;
            worker.Start();
        }
    }

    private void Serve(TcpClient client)
    {
        Interlocked.Increment(ref _live);
        try
        {
            NetworkStream stream = client.GetStream();
            string headers = ReadHttpHeaders(stream);
            Match keyMatch = Regex.Match(headers ?? string.Empty, @"Sec-WebSocket-Key:\s*([^\r\n]+)", RegexOptions.IgnoreCase);
            if (HandshakeDelayMs > 0)
            {
                Thread.Sleep(HandshakeDelayMs);
            }
            if (!keyMatch.Success)
            {
                return;
            }
            Interlocked.Increment(ref _upgrades);
            string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(keyMatch.Groups[1].Value.Trim() + WsGuid)));
            byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
            stream.Write(response, 0, response.Length);
            FrameLoop(client, stream);
        }
        catch
        {
            // RST/FIN from the peer is the teardown event this stub must observe, not an error.
        }
        finally
        {
            try { client.Close(); } catch { }
            Interlocked.Decrement(ref _live);
            long now = Environment.TickCount64;
            if (Interlocked.Read(ref _firstTeardownTs) < 0)
            {
                Interlocked.CompareExchange(ref _firstTeardownTs, now, -1);
            }
        }
    }

    private void FrameLoop(TcpClient client, NetworkStream stream)
    {
        while (true)
        {
            byte[] head = new byte[2];
            if (ReadFull(stream, head, 0, 2) < 2)
            {
                return;
            }
            int opcode = head[0] & 0x0F;
            bool masked = (head[1] & 0x80) != 0;
            long length = head[1] & 0x7F;
            if (length == 126)
            {
                byte[] ext = new byte[2];
                if (ReadFull(stream, ext, 0, 2) < 2) return;
                length = (ext[0] << 8) | ext[1];
            }
            else if (length == 127)
            {
                byte[] ext = new byte[8];
                if (ReadFull(stream, ext, 0, 8) < 8) return;
                length = (ext[4] << 24) | (ext[5] << 16) | (ext[6] << 8) | ext[7];
            }
            byte[] mask = Array.Empty<byte>();
            if (masked)
            {
                mask = new byte[4];
                if (ReadFull(stream, mask, 0, 4) < 4) return;
            }
            byte[] payload = new byte[length];
            if (length > 0 && ReadFull(stream, payload, 0, (int)length) < length) return;
            if (masked)
            {
                for (int i = 0; i < payload.Length; i++)
                {
                    payload[i] ^= mask[i & 3];
                }
            }
            if (opcode == 0x8)
            {
                Interlocked.Increment(ref _closeFrames);
                long now = Environment.TickCount64;
                Interlocked.CompareExchange(ref _firstCloseFrameTs, now, -1);
                if (CloseMode == PeerCloseMode.RespondAfter)
                {
                    Thread.Sleep(CloseAfterMs);
                    byte status0 = payload.Length >= 1 ? payload[0] : (byte)0x03;
                    byte status1 = payload.Length >= 2 ? payload[1] : (byte)0xE8;
                    byte[] close = new byte[] { 0x88, 0x02, status0, status1 };
                    stream.Write(close, 0, close.Length);
                    client.Close();
                    return;
                }
                if (CloseMode == PeerCloseMode.RstAfter)
                {
                    Thread.Sleep(CloseAfterMs);
                    client.LingerState = new LingerOption(true, 0);
                    client.Close();
                    return;
                }
                // Silent: fall through to the next read, waiting for FIN/RST.
            }
            else if (opcode == 0x9)
            {
                byte[] pong = new byte[2 + payload.Length];
                pong[0] = 0x8A;
                pong[1] = (byte)payload.Length;
                Buffer.BlockCopy(payload, 0, pong, 2, payload.Length);
                stream.Write(pong, 0, pong.Length);
            }
        }
    }

    private static string ReadHttpHeaders(NetworkStream stream)
    {
        StringBuilder builder = new StringBuilder();
        int current;
        while ((current = stream.ReadByte()) >= 0)
        {
            builder.Append((char)current);
            if (current == '\n' && builder.Length >= 4 && builder.ToString().EndsWith("\r\n\r\n"))
            {
                return builder.ToString();
            }
        }
        return builder.ToString();
    }

    private static int ReadFull(NetworkStream stream, byte[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int read = stream.Read(buffer, offset + total, count - total);
            if (read <= 0)
            {
                return total;
            }
            total += read;
        }
        return total;
    }

    public void Dispose()
    {
        _stop = true;
        try { _listener.Stop(); } catch { }
        lock (_gate)
        {
            foreach (TcpClient client in _clients)
            {
                try { client.Close(); } catch { }
            }
            _clients.Clear();
        }
    }
}

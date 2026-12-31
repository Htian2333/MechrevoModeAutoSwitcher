using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using MechrevoModeSwitcher.Core;

namespace MechrevoModeSwitcher.Gcu;

/// <summary>
/// 面向 GCU 的最小 MQTT 3.1.1 客户端：CONNECT/SUBSCRIBE/PUBLISH(QoS 0/1/2)/PING/DISCONNECT。
/// 仅用于本地回环 broker，不支持 TLS/遗嘱/重传队列。
/// </summary>
public sealed class MqttConnection : IAsyncDisposable
{
    private readonly TcpClient _tcp = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<ushort, TaskCompletionSource<byte>> _pending = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<bool> _connackTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _closedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private NetworkStream? _stream;
    private Task? _readLoop;
    private int _nextPacketId;
    private int _disposed;
    private int _disconnectedRaised;

    public bool IsConnected { get; private set; }

    public event Action<string, string>? MessageReceived;
    public event Action? Disconnected;

    public async Task ConnectAsync(
        string host, int port, string clientId, string user, string password, ushort keepAliveSeconds, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));

        await _tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
        _tcp.NoDelay = true;
        _stream = _tcp.GetStream();

        using var body = new MemoryStream();
        WriteString(body, "MQTT");
        body.WriteByte(4); // protocol level 3.1.1
        body.WriteByte(0xC2); // username + password + clean session
        WriteUInt16(body, keepAliveSeconds);
        WriteString(body, clientId);
        WriteString(body, user);
        WriteString(body, password);

        _readLoop = Task.Run(() => ReadLoopAsync(_cts.Token));
        await SendPacketAsync(0x10, body.ToArray(), timeout.Token).ConfigureAwait(false);

        var ok = await _connackTcs.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        if (!ok)
        {
            throw new IOException("GCU broker 拒绝 MQTT 连接");
        }
        IsConnected = true;
    }

    public async Task<byte> SubscribeAsync(string topic, byte qos, CancellationToken ct)
    {
        if (!IsConnected || _stream == null)
        {
            throw new IOException("MQTT 未连接");
        }
        var packetId = NextPacketId();
        using var body = new MemoryStream();
        body.WriteByte((byte)(packetId >> 8));
        body.WriteByte((byte)packetId);
        WriteString(body, topic);
        body.WriteByte(qos);

        var tcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[packetId] = tcs;
        try
        {
            await SendPacketAsync(0x82, body.ToArray(), ct).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }
        catch
        {
            _pending.TryRemove(packetId, out _);
            throw;
        }
    }

    public async Task PublishAsync(string topic, string payload, byte qos, CancellationToken ct)
    {
        if (!IsConnected || _stream == null)
        {
            throw new IOException("MQTT 未连接");
        }

        var qosValue = (byte)(qos & 3);
        ushort packetId = 0;
        using var body = new MemoryStream();
        WriteString(body, topic);
        if (qosValue > 0)
        {
            packetId = NextPacketId();
            body.WriteByte((byte)(packetId >> 8));
            body.WriteByte((byte)packetId);
        }
        var payloadBytes = Encoding.UTF8.GetBytes(payload);
        body.Write(payloadBytes, 0, payloadBytes.Length);

        var header = (byte)(0x30 | (qosValue << 1));
        if (qosValue == 0)
        {
            await SendPacketAsync(header, body.ToArray(), ct).ConfigureAwait(false);
            return;
        }

        var ackTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[packetId] = ackTcs;
        try
        {
            await SendPacketAsync(header, body.ToArray(), ct).ConfigureAwait(false);
            await ackTcs.Task.WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false); // PUBACK / PUBREC

            if (qosValue == 2)
            {
                var compTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending[packetId] = compTcs;
                await SendPacketAsync(0x62, new[] { (byte)(packetId >> 8), (byte)packetId }, ct).ConfigureAwait(false); // PUBREL
                await compTcs.Task.WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false); // PUBCOMP
            }
        }
        catch
        {
            _pending.TryRemove(packetId, out _);
            throw;
        }
    }

    public Task WaitForCloseAsync(CancellationToken ct)
    {
        return _closedTcs.Task.WaitAsync(ct);
    }

    public Task PingAsync(CancellationToken ct)
    {
        return SendPacketAsync(0xC0, Array.Empty<byte>(), ct);
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var header = await ReadByteAsync(ct).ConfigureAwait(false);
                if (header < 0)
                {
                    break;
                }
                var remaining = await ReadRemainingLengthAsync(ct).ConfigureAwait(false);
                var payload = remaining > 0 ? new byte[remaining] : Array.Empty<byte>();
                if (remaining > 0)
                {
                    await ReadExactAsync(payload, ct).ConfigureAwait(false);
                }
                await DispatchAsync((byte)header, payload, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                Logger.Warn("MQTT 读取循环结束: " + ex.Message);
            }
        }
        finally
        {
            IsConnected = false;
            _connackTcs.TrySetResult(false);
            _closedTcs.TrySetResult(true);
            foreach (var kv in _pending)
            {
                kv.Value.TrySetException(new IOException("MQTT 连接已断开"));
            }
            _pending.Clear();
            if (Interlocked.Exchange(ref _disconnectedRaised, 1) == 0)
            {
                try
                {
                    Disconnected?.Invoke();
                }
                catch
                {
                    // ignore
                }
            }
        }
    }

    private async Task DispatchAsync(byte header, byte[] payload, CancellationToken ct)
    {
        var type = header >> 4;
        switch (type)
        {
            case 2: // CONNACK
                _connackTcs.TrySetResult(payload.Length >= 2 && payload[1] == 0);
                break;

            case 3: // PUBLISH
                await HandleIncomingPublishAsync(header, payload, ct).ConfigureAwait(false);
                break;

            case 4: // PUBACK
            case 5: // PUBREC
            case 7: // PUBCOMP
            case 9: // SUBACK
                if (payload.Length >= 2)
                {
                    var id = (ushort)((payload[0] << 8) | payload[1]);
                    if (_pending.TryRemove(id, out var tcs))
                    {
                        tcs.TrySetResult(type == 9 && payload.Length >= 3 ? payload[2] : (byte)0);
                    }
                }
                break;

            case 6: // PUBREL -> PUBCOMP
                if (payload.Length >= 2)
                {
                    await SendPacketAsync(0x70, new[] { payload[0], payload[1] }, ct).ConfigureAwait(false);
                }
                break;

            case 13: // PINGRESP
                break;
        }
    }

    private async Task HandleIncomingPublishAsync(byte header, byte[] payload, CancellationToken ct)
    {
        var qos = (header >> 1) & 3;
        var pos = 0;
        var topic = ReadString(payload, ref pos);
        ushort packetId = 0;
        if (qos > 0)
        {
            if (pos + 2 > payload.Length)
            {
                return;
            }
            packetId = (ushort)((payload[pos] << 8) | payload[pos + 1]);
            pos += 2;
        }
        var message = pos <= payload.Length ? Encoding.UTF8.GetString(payload, pos, payload.Length - pos) : "";

        if (qos == 1)
        {
            await SendPacketAsync(0x40, new[] { (byte)(packetId >> 8), (byte)packetId }, ct).ConfigureAwait(false);
        }
        else if (qos == 2)
        {
            await SendPacketAsync(0x50, new[] { (byte)(packetId >> 8), (byte)packetId }, ct).ConfigureAwait(false);
        }

        try
        {
            MessageReceived?.Invoke(topic, message);
        }
        catch (Exception ex)
        {
            Logger.Warn("MQTT 消息处理异常: " + ex.Message);
        }
    }

    private async Task SendPacketAsync(byte header, byte[] body, CancellationToken ct)
    {
        var stream = _stream ?? throw new IOException("MQTT 未连接");
        using var ms = new MemoryStream();
        ms.WriteByte(header);
        WriteRemainingLength(ms, body.Length);
        if (body.Length > 0)
        {
            ms.Write(body, 0, body.Length);
        }
        var packet = ms.ToArray();

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(packet, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task<int> ReadByteAsync(CancellationToken ct)
    {
        var buf = new byte[1];
        var n = await _stream!.ReadAsync(buf, ct).ConfigureAwait(false);
        return n == 0 ? -1 : buf[0];
    }

    private async Task<int> ReadRemainingLengthAsync(CancellationToken ct)
    {
        var multiplier = 1;
        var value = 0;
        for (var i = 0; i < 4; i++)
        {
            var b = await ReadByteAsync(ct).ConfigureAwait(false);
            if (b < 0)
            {
                throw new IOException("MQTT 连接提前关闭");
            }
            value += (b & 0x7F) * multiplier;
            if ((b & 0x80) == 0)
            {
                return value;
            }
            multiplier *= 128;
        }
        throw new IOException("MQTT 剩余长度非法");
    }

    private async Task ReadExactAsync(byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var n = await _stream!.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (n == 0)
            {
                throw new IOException("MQTT 连接提前关闭");
            }
            offset += n;
        }
    }

    private ushort NextPacketId()
    {
        var v = Interlocked.Increment(ref _nextPacketId);
        if (v <= 0)
        {
            v = Interlocked.Increment(ref _nextPacketId);
        }
        return (ushort)(((v - 1) % 65535) + 1);
    }

    private static string ReadString(byte[] buffer, ref int pos)
    {
        if (pos + 2 > buffer.Length)
        {
            return "";
        }
        var len = (buffer[pos] << 8) | buffer[pos + 1];
        pos += 2;
        if (pos + len > buffer.Length)
        {
            len = Math.Max(0, buffer.Length - pos);
        }
        var s = Encoding.UTF8.GetString(buffer, pos, len);
        pos += len;
        return s;
    }

    private static void WriteString(Stream s, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteUInt16(s, (ushort)bytes.Length);
        s.Write(bytes, 0, bytes.Length);
    }

    private static void WriteUInt16(Stream s, ushort value)
    {
        s.WriteByte((byte)(value >> 8));
        s.WriteByte((byte)value);
    }

    private static void WriteRemainingLength(Stream s, int length)
    {
        do
        {
            var b = (byte)(length % 128);
            length /= 128;
            if (length > 0)
            {
                b |= 0x80;
            }
            s.WriteByte(b);
        } while (length > 0);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        try
        {
            _cts.Cancel();
        }
        catch
        {
            // ignore
        }
        try
        {
            _stream?.Dispose();
        }
        catch
        {
            // ignore
        }
        try
        {
            _tcp.Dispose();
        }
        catch
        {
            // ignore
        }
        _closedTcs.TrySetResult(true);
        foreach (var kv in _pending)
        {
            kv.Value.TrySetCanceled();
        }
        _pending.Clear();
        if (_readLoop != null)
        {
            try
            {
                await _readLoop.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch
            {
                // ignore
            }
        }
        _connackTcs.TrySetResult(false);
        _cts.Dispose();
        _sendLock.Dispose();
    }
}

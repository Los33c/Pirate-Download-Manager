using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;

namespace PDM.Core;

/// <summary>
/// Length-prefixed JSON, used both for Chrome native messaging (stdin/stdout) and for the pipe into the running app.
/// </summary>
public static class Ipc
{
    private const int MaxMessage = 1024 * 1024;

    public static async Task<T?> ReadAsync<T>(Stream s, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken ct = default) where T : class
    {
        var head = new byte[4];
        if (await s.ReadAtLeastAsync(head, 4, false, ct).ConfigureAwait(false) < 4) return null;
        var len = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (len is <= 0 or > MaxMessage) throw new InvalidDataException("Bad message length.");
        var body = new byte[len];
        await s.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize(body, type);
    }

    public static async Task WriteAsync<T>(Stream s, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken ct = default)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(value, type);
        var all = new byte[body.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(all, body.Length);
        body.CopyTo(all, 4);
        await s.WriteAsync(all, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Sends to the running app; null when it is not running or does not answer.</summary>
    public static async Task<HostReply?> SendToAppAsync(DownloadRequest request, int connectTimeoutMs)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", AppPaths.InstanceKey, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(connectTimeoutMs).ConfigureAwait(false);
            using var cts = new CancellationTokenSource(5000);
            await WriteAsync(pipe, request, CoreJson.Default.DownloadRequest, cts.Token).ConfigureAwait(false);
            return await ReadAsync(pipe, CoreJson.Default.HostReply, cts.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or IOException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException or JsonException) { return null; }
    }

    /// <summary>Serves requests until cancelled. Only processes of the same Windows user can connect.</summary>
    public static async Task ServeAsync(Func<DownloadRequest, HostReply> handle, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var pipe = new NamedPipeServerStream(AppPaths.InstanceKey, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false); }
                catch { await pipe.DisposeAsync().ConfigureAwait(false); throw; }
                _ = ServeOneAsync(pipe, handle, ct);
            }
            catch (OperationCanceledException) { return; }
            catch (IOException) { await Task.Delay(200, CancellationToken.None).ConfigureAwait(false); }
        }
    }

    private static async Task ServeOneAsync(NamedPipeServerStream pipe, Func<DownloadRequest, HostReply> handle, CancellationToken ct)
    {
        await using (pipe)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(5000);
                if (await ReadAsync(pipe, CoreJson.Default.DownloadRequest, cts.Token).ConfigureAwait(false) is not { } r) return;
                await WriteAsync(pipe, handle(r), CoreJson.Default.HostReply, cts.Token).ConfigureAwait(false);
                await pipe.FlushAsync(cts.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException or JsonException) { }
        }
    }
}

using System.Net;
using System.Net.Sockets;

namespace UsbAudioBridge;

internal static class AudioProbe
{
    // Playback has a dedicated socket reader. Capture owns a connected
    // socket here, before the sender is allowed to publish any samples.
    public static async Task VerifyAsync(UdpClient socket, IPEndPoint remote, byte[] probe,
        CancellationToken ct, Task? playbackEcho = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(3000);
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                deadline.Token.ThrowIfCancellationRequested();
                if (playbackEcho is null)
                    await socket.SendAsync(probe, deadline.Token).ConfigureAwait(false);
                else
                    await socket.SendAsync(probe, remote, deadline.Token).ConfigureAwait(false);

                // Retry only the idempotent datagram at 200, 600 and 1400 ms.
                // Keep the original deadline even when stale echoes arrive.
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                if (attempt < 3) wait.CancelAfter(200 << attempt);
                try
                {
                    if (playbackEcho is not null)
                    {
                        await playbackEcho.WaitAsync(wait.Token).ConfigureAwait(false);
                        return;
                    }
                    while (true)
                    {
                        wait.Token.ThrowIfCancellationRequested();
                        var echo = await socket.ReceiveAsync(wait.Token).ConfigureAwait(false);
                        if (echo.RemoteEndPoint.Equals(remote) && echo.Buffer.AsSpan().SequenceEqual(probe)) return;
                    }
                }
                catch (OperationCanceledException) when (wait.IsCancellationRequested && !deadline.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException error) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TimeoutException($"未收到开发板 {remote} 的有效 UDP 音频探测回复，请检查网络和防火墙。", error);
        }
    }
}

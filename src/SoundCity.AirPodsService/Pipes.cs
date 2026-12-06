// Adapted from FPNDev/wpods (GPL-3.0, commit 30dc36d) for SoundCity (GPL-3.0), December 2026.
// Modified: SoundCity namespace and AAP + Status pipe servers.

using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace SoundCity.AirPodsService;

internal static class Pipes
{
    public static NamedPipeServerStream Create(string name, int maxInstances, int outBuffer)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, maxInstances, PipeTransmissionMode.Message, PipeOptions.Asynchronous, 1 << 17, outBuffer, security);
    }

    public static async Task<int> ReadMessageAsync(PipeStream pipe, byte[] buffer, CancellationToken cancel)
    {
        int total = 0;
        do
        {
            if (total == buffer.Length)
                throw new InvalidDataException("message too large");
            int n = await pipe.ReadAsync(buffer.AsMemory(total), cancel).ConfigureAwait(false);
            if (n == 0) return 0;
            total += n;
        }
        while (!pipe.IsMessageComplete);
        return total;
    }

    public static async Task AcceptAsync(string name, int maxInstances, Func<NamedPipeServerStream, Task> serve, CancellationToken stop, int outBuffer = 1 << 17)
    {
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = Create(name, maxInstances, outBuffer);
            }
            catch (IOException)
            {
                await Task.Delay(1000, stop).ConfigureAwait(false);
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                Log.Warn("pipe", $"{name}: pipe name is already in use; retrying");
                await Task.Delay(5000, stop).ConfigureAwait(false);
                continue;
            }
            try
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                if (stop.IsCancellationRequested) return;
                continue;
            }
            _ = Task.Run(async () =>
            {
                try { await serve(pipe).ConfigureAwait(false); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidDataException or OperationCanceledException or InvalidOperationException)
                {
                    Log.Info("pipe", $"{name}: client ended: {e.Message}");
                }
                finally { await pipe.DisposeAsync().ConfigureAwait(false); }
            }, CancellationToken.None);
        }
    }
}

internal sealed class AapPipeServer(HciProxy hci)
{
    public Task RunAsync(CancellationToken stop) =>
        Pipes.AcceptAsync(Protocol.AapPipe, NamedPipeServerStream.MaxAllowedServerInstances, p => ServeAsync(p, stop), stop, outBuffer: 4096);

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        var buffer = new byte[Protocol.MaxAapPacket + 16];
        int n;
        using (var hello = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            hello.CancelAfter(TimeSpan.FromSeconds(5));
            n = await Pipes.ReadMessageAsync(pipe, buffer, hello.Token).ConfigureAwait(false);
        }
        if (n != 10 || buffer[0] != (byte)'A' || buffer[1] != (byte)'P')
        {
            Log.Warn("aap", $"bad first message ({n} bytes)");
            return;
        }
        ulong address = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(2));
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task<int> next = Pipes.ReadMessageAsync(pipe, buffer, stop);
        _ = next.ContinueWith(static (t, state) =>
        {
            _ = t.Exception;
            if (t.IsFaulted || t.IsCanceled || t.Result == 0)
            {
                try { ((CancellationTokenSource)state!).Cancel(); }
                catch (ObjectDisposedException) { }
            }
        }, gone, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        (int error, AapChannel? ch) = await hci.OpenAsync(address, gone.Token).ConfigureAwait(false);
        var reply = new byte[5];
        reply[0] = Protocol.AapOpenResult;
        BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(1), error);
        try
        {
            await pipe.WriteAsync(reply, stop).ConfigureAwait(false);
        }
        catch
        {
            if (ch is not null) hci.Close(ch);
            throw;
        }
        if (ch is null) return;

        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            try
            {
                foreach (byte[] m in ch.Messages.GetConsumingEnumerable())
                {
                    pipe.Write(m);
                    ch.Sent(m);
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            pipe.Dispose();
            written.SetResult();
        }) { IsBackground = true, Name = "aap pipe", Priority = ThreadPriority.Highest }.Start();

        try
        {
            while (true)
            {
                n = await next.ConfigureAwait(false);
                if (n == 0 || n > Protocol.MaxAapPacket) break;
                if (buffer[0] is Protocol.VoiceControl or Protocol.VoiceDownlink or Protocol.VoiceSilence)
                    hci.OnVoiceMessage(ch, buffer.AsSpan(0, n));
                else if (!hci.Send(ch, buffer.AsSpan(0, n)))
                    break;
                next = Pipes.ReadMessageAsync(pipe, buffer, stop);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidDataException or OperationCanceledException) { }
        finally
        {
            hci.Close(ch);
            await written.Task.ConfigureAwait(false);
        }
    }
}

internal sealed class StatusPipeServer(Engine engine)
{
    private readonly Lock _lock = new();
    private readonly List<NamedPipeServerStream> _clients = [];

    public Task RunAsync(CancellationToken stop) =>
        Pipes.AcceptAsync(Protocol.StatusPipe, NamedPipeServerStream.MaxAllowedServerInstances, p => ServeAsync(p, stop), stop);

    public void Broadcast(ServiceState state, string detail)
    {
        var m = Message(state, detail);
        lock (_lock)
        {
            foreach (NamedPipeServerStream c in _clients) TrySend(c, m);
        }
    }

    private static byte[] Message(ServiceState state, string detail)
    {
        var m = new byte[2 + Encoding.UTF8.GetByteCount(detail)];
        m[0] = Protocol.Status;
        m[1] = (byte)state;
        Encoding.UTF8.GetBytes(detail, m.AsSpan(2));
        return m;
    }

    private static void TrySend(NamedPipeServerStream pipe, byte[] m)
    {
        try { pipe.Write(m); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        lock (_lock)
        {
            _clients.Add(pipe);
            (ServiceState state, string detail) = engine.State;
            TrySend(pipe, Message(state, detail));
        }
        try
        {
            var buffer = new byte[64];
            while (true)
            {
                int n = await Pipes.ReadMessageAsync(pipe, buffer, stop).ConfigureAwait(false);
                if (n == 0) break;
                if (buffer[0] == Protocol.Retry)
                    engine.Retry();
            }
        }
        finally
        {
            lock (_lock) { _clients.Remove(pipe); }
        }
    }
}

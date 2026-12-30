#nullable enable
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Terraria;
using Terraria.ModLoader;

namespace TerraMcpBridge;

public class BridgeSystem : ModSystem
{
    public static TileUndoStack UndoStack { get; } = new();
    public static string? ActiveUrl => _server?.Url;

    private static readonly ConcurrentQueue<Action> PendingMainThread = new();
    private static BridgeServer? _server;

    public static async Task<T> RunOnMainThreadAsync<T>(Func<T> func, TimeSpan timeout)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        int ran = 0;

        void Runner()
        {
            if (Interlocked.Exchange(ref ran, 1) != 0)
                return;

            try
            {
                tcs.TrySetResult(func());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }

        PendingMainThread.Enqueue(Runner);
        Main.QueueMainThreadAction(Runner);

        var delayTask = Task.Delay(timeout);
        var completed = await Task.WhenAny(tcs.Task, delayTask).ConfigureAwait(false);
        if (completed != tcs.Task)
        {
            // Prevent late execution after timeout.
            Interlocked.Exchange(ref ran, 1);
            throw new TimeoutException();
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    public override void OnWorldLoad()
    {
        UndoStack.Clear();
        ClearPendingQueue();
        _server = new BridgeServer(
            msg => Mod.Logger.Info(msg),
            msg => Mod.Logger.Warn(msg));
        _server.Start();
    }

    public override void OnWorldUnload()
    {
        StopServer();
    }

    public override void Unload()
    {
        StopServer();
    }

    public override void PostUpdateEverything()
    {
        while (PendingMainThread.TryDequeue(out var action))
        {
            action();
        }
    }

    private static void StopServer()
    {
        AiControllerPlayer.ResetGlobal();
        _server?.Stop();
        _server = null;
        UndoStack.Clear();
        ClearPendingQueue();
    }

    private static void ClearPendingQueue()
    {
        while (PendingMainThread.TryDequeue(out _)) { }
    }
}

public class BridgePlayer : ModPlayer
{
    public override void OnEnterWorld()
    {
        if (BridgeSystem.ActiveUrl != null)
        {
            Main.NewText($"[TerraMcpBridge] Live bridge active ({BridgeSystem.ActiveUrl})", 120, 220, 180);
        }
    }
}

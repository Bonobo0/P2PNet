using System.Collections.Concurrent;

namespace P2PNet.LoadTest;

/// <summary>A thread that owns a set of peers: runs posted actions and polls every peer about once a millisecond.</summary>
public sealed class Worker
{
    private readonly ConcurrentQueue<Action> _actions = new();
    private readonly List<LoadPeer> _peers = [];
    private readonly Thread _thread;
    private volatile bool _stop;

    public Worker(int index)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = $"load-worker-{index}" };
        _thread.Start();
    }

    /// <summary>Runs <paramref name="action"/> on this worker's thread.</summary>
    public void Post(Action action) => _actions.Enqueue(action);

    public void Add(LoadPeer peer) => Post(() => _peers.Add(peer));

    public void Stop()
    {
        _stop = true;
        _thread.Join(TimeSpan.FromSeconds(5));
    }

    private void Run()
    {
        long nextSample = 0;
        while (!_stop)
        {
            while (_actions.TryDequeue(out var action))
            {
                try { action(); }
                catch (Exception ex) { Console.Error.WriteLine($"[worker] {ex.GetType().Name}: {ex.Message}"); }
            }
            foreach (var peer in _peers) peer.Update();
            long now = Environment.TickCount64;
            if (now >= nextSample)
            {
                foreach (var peer in _peers) peer.Sample();
                nextSample = now + 250;
            }
            Thread.Sleep(1);
        }
    }
}

using System.Diagnostics;
using System.Globalization;

namespace GraphMailer.PerfHarness;

/// <summary>Writes one CSV row of process, GC and queue figures per interval.</summary>
internal sealed class Sampler : IAsyncDisposable
{
    private readonly StreamWriter _csv;
    private readonly string _queueDir;
    private readonly FakeGraphHandler _graph;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _cts = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Task? _loop;
    private TimeSpan _lastCpu;
    private TimeSpan _lastWall;

    public double PeakWorkingSetMb { get; private set; }
    public double PeakPrivateMb { get; private set; }
    public double PeakGcHeapMb { get; private set; }
    public int PeakHandles { get; private set; }
    public int PeakThreads { get; private set; }
    public int PeakQueue { get; private set; }

    public Sampler(string csvPath, string queueDir, FakeGraphHandler graph, TimeSpan interval)
    {
        _csv = new StreamWriter(csvPath) { AutoFlush = true };
        _queueDir = queueDir;
        _graph = graph;
        _interval = interval;
        _csv.WriteLine("elapsed_s,cpu_pct_total,cpu_pct_one_core,working_set_mb,private_mb,gc_heap_mb,gc_committed_mb,allocated_mb_total,gen0,gen1,gen2,handles,threads,threadpool_threads,queue_files,graph_delivered,graph_throttled,graph_request_mb");
    }

    public void Start()
    {
        using var p = Process.GetCurrentProcess();
        _lastCpu = p.TotalProcessorTime;
        _lastWall = _clock.Elapsed;
        _loop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(_interval);
            try
            {
                while (await timer.WaitForNextTickAsync(_cts.Token)) Sample();
            }
            catch (OperationCanceledException) { }
        });
    }

    public void Sample()
    {
        using var p = Process.GetCurrentProcess();
        var wall = _clock.Elapsed;
        var cpu = p.TotalProcessorTime;
        var wallMs = (wall - _lastWall).TotalMilliseconds;
        var cpuMs = (cpu - _lastCpu).TotalMilliseconds;
        _lastWall = wall;
        _lastCpu = cpu;
        var cpuOneCore = wallMs > 0 ? cpuMs / wallMs * 100 : 0;
        var cpuTotal = cpuOneCore / Environment.ProcessorCount;

        var gc = GC.GetGCMemoryInfo();
        var ws = p.WorkingSet64 / 1048576.0;
        var priv = p.PrivateMemorySize64 / 1048576.0;
        var heap = GC.GetTotalMemory(false) / 1048576.0;
        var handles = p.HandleCount;
        var threads = p.Threads.Count;
        int queue;
        try { queue = Directory.EnumerateFiles(_queueDir, "*.meta.json").Count(); }
        catch { queue = -1; }

        PeakWorkingSetMb = Math.Max(PeakWorkingSetMb, ws);
        PeakPrivateMb = Math.Max(PeakPrivateMb, priv);
        PeakGcHeapMb = Math.Max(PeakGcHeapMb, heap);
        PeakHandles = Math.Max(PeakHandles, handles);
        PeakThreads = Math.Max(PeakThreads, threads);
        PeakQueue = Math.Max(PeakQueue, queue);

        var ci = CultureInfo.InvariantCulture;
        _csv.WriteLine(string.Join(",",
            wall.TotalSeconds.ToString("F1", ci),
            cpuTotal.ToString("F1", ci),
            cpuOneCore.ToString("F1", ci),
            ws.ToString("F1", ci),
            priv.ToString("F1", ci),
            heap.ToString("F1", ci),
            (gc.TotalCommittedBytes / 1048576.0).ToString("F1", ci),
            (GC.GetTotalAllocatedBytes() / 1048576.0).ToString("F0", ci),
            GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
            handles, threads, ThreadPool.ThreadCount, queue,
            _graph.Delivered, Interlocked.Read(ref _graph.Throttled),
            (Interlocked.Read(ref _graph.RequestBytes) / 1048576.0).ToString("F1", ci)));
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        if (_loop is not null) await _loop;
        Sample();
        await _csv.DisposeAsync();
        _cts.Dispose();
    }
}

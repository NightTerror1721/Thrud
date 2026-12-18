using System.Diagnostics.Tracing;

namespace Thrud.Benchmarks.Compiler;

/// <summary>Counts the collections of the runtime by generation and reason, to find what starts them.</summary>
internal sealed class GcReasons : EventListener
{
    private readonly Dictionary<string, int> _counts = [];

    /// <summary>With THRUD_ALLOC set, also samples allocations by type, about one every 100 KB.</summary>
    public static readonly bool Sample = Environment.GetEnvironmentVariable("THRUD_ALLOC") is not null;

    /// <summary>The stage that is running, to tag the samples.</summary>
    public static volatile string Stage = "";

    public Dictionary<string, int> Allocations { get; } = [];

    public IReadOnlyDictionary<string, int> Counts
    {
        get
        {
            lock (_counts)
            {
                return new Dictionary<string, int>(_counts);
            }
        }
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
        {
            EnableEvents(source, Sample ? EventLevel.Verbose : EventLevel.Informational, (EventKeywords)0x1);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.Payload is null)
        {
            return;
        }

        if (e.EventName?.StartsWith("GCAllocationTick", StringComparison.Ordinal) == true)
        {
            string type = e.Payload[e.PayloadNames!.IndexOf("TypeName")]?.ToString() ?? "?";
            string tick = $"{Stage.Trim(),-10} {type}";
            lock (_counts)
            {
                Allocations[tick] = Allocations.GetValueOrDefault(tick) + 1;
            }

            return;
        }

        if (e.EventName != "GCStart_V2")
        {
            return;
        }

        int index = e.PayloadNames!.IndexOf("Reason");
        int depth = e.PayloadNames.IndexOf("Depth");
        string key = $"gen{e.Payload[depth]} {ReasonName(Convert.ToInt32(e.Payload[index]))}";
        lock (_counts)
        {
            _counts[key] = _counts.GetValueOrDefault(key) + 1;
        }
    }

    private static string ReasonName(int reason) => reason switch
    {
        0 => "small allocation",
        1 => "induced",
        2 => "low memory",
        4 => "large allocation",
        5 => "out of space (small heap)",
        6 => "out of space (large heap)",
        _ => $"reason {reason}",
    };
}

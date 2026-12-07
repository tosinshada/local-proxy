using LocalApiProxy.Core;

namespace LocalApiProxy.Engine;

public sealed class RequestHistory(int capacity = 1000)
{
    private readonly Queue<RequestEvent> events = new();
    private readonly object sync = new();

    public void Add(RequestEvent request)
    {
        lock (sync)
        {
            if (capacity < 1) return;
            while (events.Count >= capacity) events.Dequeue();
            events.Enqueue(request);
        }
    }

    public IReadOnlyList<RequestEvent> Snapshot()
    {
        lock (sync)
        {
            return events.ToArray();
        }
    }
}

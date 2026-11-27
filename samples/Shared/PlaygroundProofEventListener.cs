using System.Collections.Concurrent;
using System.Diagnostics.Tracing;

namespace Gubb.Playground.Shared;

internal sealed class PlaygroundProofEventListener : EventListener
{
    private readonly ConcurrentQueue<Receipt> _pending = new();

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name is "Gubb-WaylandGameWindowTrace" or "Gubb-VulkanCanvasTrace")
            EnableEvents(eventSource, EventLevel.Informational);
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        if (eventData.EventName is null || eventData.Payload is null) return;
        _pending.Enqueue(new(eventData.EventSource.Name, eventData.EventId, eventData.Payload.ToArray()));
    }

    internal void Drain(bool includeConfiguration = true)
    {
        while (_pending.TryDequeue(out Receipt? receipt))
        {
            if (receipt is null) continue;
            object?[] data = receipt.Payload;
            if (receipt.Source == "Gubb-WaylandGameWindowTrace")
            {
                switch (receipt.EventId)
                {
                    case 1:
                        Console.WriteLine($"Wayland game window frame: requested={data[0]}.");
                        break;
                    case 2 when (bool)data[4]!:
                        if (includeConfiguration)
                            Console.WriteLine($"Wayland game window frame: protocol={((bool)data[0]!).ToString().ToLowerInvariant()}; "
                                + $"configured={data[1]}; effective={data[2]}; generation={data[3]}.");
                        break;
                    case 3:
                        Console.WriteLine($"Wayland game window frame: present-queued revision={data[0]}, configure={data[1]}.");
                        break;
                }
            }
            else if (receipt.Source == "Gubb-VulkanCanvasTrace" && receipt.EventId == 1)
            {
                Console.WriteLine($"Vulkan canvas worker retired: producer submissions {data[0]}, "
                    + $"producer fence completions {data[1]}, latest ready replacements {data[2]}, "
                    + $"maximum pending producers {data[3]}, slots {data[4]}.");
            }
        }
    }

    private sealed record Receipt(string Source, int EventId, object?[] Payload);
}

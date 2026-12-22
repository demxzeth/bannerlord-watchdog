using System.Collections.Generic;
using Bannerlord.Watchdog.Shared.Models;

namespace Bannerlord.Watchdog.SubModule.CrashInterception;

public class TailLogBuffer
{
    private readonly int _capacity;
    private readonly Queue<LogMessageDto> _queue;
    private readonly object _lock = new();

    public TailLogBuffer(int capacity = 60)
    {
        _capacity = capacity;
        _queue = new Queue<LogMessageDto>(capacity);
    }

    public void Add(LogMessageDto message)
    {
        lock (_lock)
        {
            if (_queue.Count >= _capacity)
            {
                _queue.Dequeue();
            }
            _queue.Enqueue(message);
        }
    }

    public List<LogMessageDto> ToList()
    {
        lock (_lock)
        {
            return new List<LogMessageDto>(_queue);
        }
    }
}

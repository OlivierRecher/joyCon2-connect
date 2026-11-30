namespace JoyCon2Connect.Linux.Services;

/// <summary>Log to stdout (journald when run as a systemd service) plus the last lines in memory
/// for « joycon2-connect log ».</summary>
public static class AppLog
{
    private const int Capacity = 300;
    private static readonly Queue<string> Lines = new();
    private static readonly object Gate = new();
    private static readonly bool UnderJournal = StdoutIsJournal();

    /// <summary>JOURNAL_STREAM ("device:inode") is inherited by every child of a systemd service,
    /// including a terminal: only trust it when stdout really is that journal socket.</summary>
    private static bool StdoutIsJournal()
    {
        var stream = Environment.GetEnvironmentVariable("JOURNAL_STREAM");
        if (string.IsNullOrEmpty(stream) || stream.Split(':') is not [_, var inode]) return false;
        try { return new FileInfo("/proc/self/fd/1").LinkTarget == $"socket:[{inode}]"; }
        catch { return false; }
    }

    public static void Write(string message)
    {
        string stamped = $"{DateTime.Now:HH:mm:ss} {message}";
        lock (Gate)
        {
            Lines.Enqueue(stamped);
            while (Lines.Count > Capacity) Lines.Dequeue();
            // journald adds its own timestamps.
            Console.Out.WriteLine(UnderJournal ? message : stamped);
            Console.Out.Flush();
        }
    }

    public static IReadOnlyList<string> Recent()
    {
        lock (Gate) return Lines.ToList();
    }
}

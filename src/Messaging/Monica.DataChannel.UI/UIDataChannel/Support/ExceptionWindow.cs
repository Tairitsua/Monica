namespace Monica.DataChannel.UI.UIDataChannel.Support;

internal sealed record TimelineEntry(ChannelEvidence Channel, long Sequence, DateTime Timestamp, string Type, string Message)
{
    public string Key => $"{Channel.Id}::{Sequence}";
}

internal sealed class ExceptionWindow
{
    public ExceptionWindow(ChannelEvidence[] rows, DateTime capturedAt, DataChannelQuery query, int bins)
    {
        Channels = rows.Where(channel => channel.Lifetime > 0).ToArray();
        Lifetime = Channels.Sum(channel => (long)channel.Lifetime);
        var retained = Channels.SelectMany(channel => channel.RetainedErrors.Select(error =>
                new TimelineEntry(channel, error.Sequence, error.Timestamp, error.Type, error.Message)))
            .OrderBy(entry => entry.Timestamp).ThenBy(entry => entry.Sequence).ToArray();
        Retained = retained.Length;
        End = capturedAt;
        var oldest = retained.FirstOrDefault()?.Timestamp ?? End;
        var minutes = query.Minutes > 0 ? query.Minutes : Math.Max(30, Math.Ceiling((End - oldest).TotalMinutes / 30) * 30);
        Start = End.AddMinutes(-minutes);
        Bins = bins;
        Step = (End - Start) / bins;
        Entries = retained.Where(entry => entry.Timestamp >= Start).ToArray();
        Position = query.Cursor is null ? Entries.Length - 1 : Array.FindIndex(Entries, entry => entry.Key == query.Cursor);
        Outside = Position < 0 && retained.Any(entry => entry.Key == query.Cursor);
        Groups = Entries.ToLookup(entry => (entry.Channel, Bin(entry)));
        Peak = Math.Max(3, Groups.Select(group => group.Count()).DefaultIfEmpty().Max());
    }

    public ChannelEvidence[] Channels { get; }
    public long Lifetime { get; }
    public int Retained { get; }
    public DateTime Start { get; }
    public DateTime End { get; }
    public int Bins { get; }
    public int Divisions => Bins == 30 ? 5 : Bins / 5;
    public TimeSpan Step { get; }
    public TimelineEntry[] Entries { get; }
    public int Position { get; }
    public TimelineEntry? Selected => Position < 0 ? null : Entries[Position];
    public bool Outside { get; }
    public int Peak { get; }
    public ILookup<(ChannelEvidence Channel, int Bin), TimelineEntry> Groups { get; }

    public int Bin(TimelineEntry entry) => Math.Min(Bins - 1, (int)((entry.Timestamp - Start).Ticks / Step.Ticks));
    public DateTime Tick(int index) => Start + Step * index;
}

// World tiles identify observations. A track carries speech history across observations.
sealed class GhostTracker
{
    internal sealed class Track(TilePos tile, long now, bool spoken)
    {
        public TilePos Tile = tile;
        public long LastSeen = now;
        public bool Spoken = spoken;
    }

    private readonly List<Track> tracks = [];
    public HashSet<TilePos> PreviousSpeakerTiles { get; } = [];
    private long lastFrameMs = -1;
    public IReadOnlyList<Track> Tracks => tracks;

    public void Clear()
    {
        tracks.Clear();
        PreviousSpeakerTiles.Clear();
        lastFrameMs = -1;
    }

    public void RetainUnidentifiedSpeakers(HashSet<TilePos> identified) =>
        tracks.RemoveAll(t => !t.Spoken || identified.Contains(t.Tile));

    public void Update(HashSet<TilePos> observed, HashSet<TilePos> speaking, FloorSpec spec, long now)
    {
        PreviousSpeakerTiles.Clear();
        if (now < lastFrameMs) Clear();
        // Timeout measures loss of visual contact, never silence.
        tracks.RemoveAll(t => now - t.LastSeen >= 3200);
        var unassigned = new HashSet<TilePos>(observed);
        var missing = new List<Track>();
        foreach (Track track in tracks)
        {
            if (now - track.LastSeen <= 1500 && unassigned.Remove(track.Tile))
            {
                track.LastSeen = now;
                track.Spoken |= speaking.Contains(track.Tile);
            }
            else
                missing.Add(track);
        }

        // Match all ghosts together. Transfer the speech flag only when both the
        // old track and the new observation have exactly one possible partner.
        var matches = new List<(Track Track, TilePos Destination)>();
        foreach (Track track in missing)
        {
            foreach (TilePos tile in unassigned)
            {
                int dist = track.Tile.ManhattanTo(tile);
                if (dist <= 1 || (dist == 2 && now - track.LastSeen >= 400 && spec.HasClearSight(track.Tile, tile)))
                    matches.Add((track, tile));
            }
        }
        var destinations = matches.ToLookup(m => m.Track);
        var sources = matches.ToLookup(m => m.Destination);
        foreach (Track track in missing)
        {
            var candidates = destinations[track];
            if (!candidates.Any()) continue;
            TilePos next = candidates.First().Destination;
            if (candidates.Count() != 1 || sources[next].Count() != 1)
            {
                // Prefer a unique 1-tile step before treating multi-frame dist==2 overlap as ambiguous.
                var nearDests = candidates.Where(c => track.Tile.ManhattanTo(c.Destination) <= 1).ToList();
                if (nearDests.Count == 1
                    && sources[nearDests[0].Destination].Count(s => s.Track.Tile.ManhattanTo(nearDests[0].Destination) <= 1) == 1
                    && unassigned.Contains(nearDests[0].Destination))
                {
                    next = nearDests[0].Destination;
                }
                else
                {
                    tracks.Remove(track);
                    continue;
                }
            }
            if (track.Tile != next && (track.Spoken || speaking.Contains(next)))
                PreviousSpeakerTiles.Add(track.Tile);
            track.Tile = next;
            track.LastSeen = now;
            track.Spoken |= speaking.Contains(next);
            unassigned.Remove(next);
        }
        foreach (TilePos tile in unassigned)
            tracks.Add(new(tile, now, speaking.Contains(tile)));
        lastFrameMs = now;
    }
}

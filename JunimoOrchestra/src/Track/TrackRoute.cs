using System;
using System.Collections.Generic;
using System.Linq;

namespace JunimoOrchestra.Track
{
    internal readonly record struct Tile(int X, int Y)
    {
        /// <summary>Up, right, down, left.</summary>
        public IEnumerable<Tile> Neighbours()
        {
            yield return new Tile(this.X, this.Y - 1);
            yield return new Tile(this.X + 1, this.Y);
            yield return new Tile(this.X, this.Y + 1);
            yield return new Tile(this.X - 1, this.Y);
        }
    }

    internal enum RouteProblem
    {
        None,
        /// <summary>No track next to the machine.</summary>
        NoTrack,
        /// <summary>Track on several sides of the machine and no single end among them.</summary>
        SeveralStarts,
        /// <summary>The track forks, or is wider than a tile.</summary>
        Branch
    }

    internal sealed record RouteResult(IReadOnlyList<Tile> Tiles, RouteProblem Problem, Tile At);

    /// <summary>The path a track takes away from its machine: one tile wide, without forks.</summary>
    internal static class TrackRoute
    {
        public const int MaxTiles = 5000;

        public static RouteResult Follow(Tile machine, Func<Tile, bool> isTrack)
        {
            var none = Array.Empty<Tile>();
            List<Tile> starts = machine.Neighbours().Where(isTrack).ToList();
            if (starts.Count == 0)
                return new RouteResult(none, RouteProblem.NoTrack, machine);
            if (starts.Count > 1)
                starts = starts.Where(s => s.Neighbours().Count(isTrack) <= 1).ToList();
            if (starts.Count != 1)
                return new RouteResult(none, RouteProblem.SeveralStarts, machine);

            var route = new List<Tile> { starts[0] };
            var visited = new HashSet<Tile> { starts[0] };
            while (route.Count < MaxTiles)
            {
                List<Tile> next = route[^1].Neighbours().Where(t => !visited.Contains(t) && isTrack(t)).ToList();
                if (next.Count == 0)
                    break;
                if (next.Count > 1)
                    return new RouteResult(route, RouteProblem.Branch, route[^1]);
                route.Add(next[0]);
                visited.Add(next[0]);
            }
            return new RouteResult(route, RouteProblem.None, route[^1]);
        }
    }
}

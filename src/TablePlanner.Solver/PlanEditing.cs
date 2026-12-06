using TablePlanner.Core.Model;

namespace TablePlanner.Solver;

/// <summary>
/// Works out which seats a group gets when it is moved or swapped by hand. Seats are taken along the solver's
/// fill order (<see cref="SeatSequence"/>), so a moved group gets a compact block just like in a solved plan.
/// The result is applied with <see cref="Core.Editing.PlanOperations.SeatGroups"/>.
/// </summary>
public static class PlanEditing
{
    /// <summary>
    /// Seats for moving a whole group to <paramref name="start"/>: a compact block grown from the dropped seat, filling pairs
    /// across the table as the solver does (see the code), at the dropped table while it fits, then the nearest other
    /// tables on the same floor. The group never ends up on another floor than the one clicked. Null when that floor does
    /// not have enough free seats.
    /// </summary>
    public static IReadOnlyList<SeatId>? SeatsForMove(SeatingProblem problem, SeatingAssignment assignment, Guid groupId, SeatId start)
    {
        if (problem.IndexOfGroup(groupId) is not { } g || problem.Graph.IndexOf(start) is not { } startSeat)
            return null;
        var plan = problem.ToPlan(assignment);
        var seats = problem.Graph.Seats;
        var origin = seats[startSeat];
        var size = problem.Size[g];

        bool Usable(int s) => seats[s].FloorIndex == origin.FloorIndex && (plan[s] < 0 || plan[s] == g);
        static double Distance(Core.Geometry.Point a, Core.Geometry.Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        if (!Usable(startSeat) && plan[startSeat] >= 0)
            return null;

        // Grows from the dropped seat one seat at a time, like the solver's score: the next seat is the free one that sits
        // next to, across from or diagonal to the most of the seats chosen so far (weighted as in the score), so a group
        // fills pairs across the table rather than a strip along one side; at the dropped table first, then (going on)
        // other tables; ties go to the seat nearest the drop point. Never through another group's seats. If nothing
        // usable touches the chosen seats, it goes on from the nearest usable seat left (same table first).
        var p = problem.Priorities;
        var weight = new Dictionary<(int, int), double>();
        var neighbours = new List<int>[seats.Count];
        foreach (var e in problem.Graph.Edges)
        {
            (neighbours[e.A] ??= []).Add(e.B);
            (neighbours[e.B] ??= []).Add(e.A);
            var w = e.Relation switch
            {
                Core.Graph.SeatRelation.NextTo => p.NextToWeight,
                Core.Graph.SeatRelation.Across => p.AcrossWeight,
                Core.Graph.SeatRelation.Diagonal => p.DiagonalWeight,
                _ => p.BackToBackWeight,
            };
            weight[(e.A, e.B)] = weight[(e.B, e.A)] = Math.Max(w, 0.1);
        }

        var chosen = new List<int>(size) { startSeat };
        var taken = new HashSet<int> { startSeat };
        // Per candidate seat: how strongly it is tied to the chosen seats.
        var tie = new Dictionary<int, double>();
        void Add(int s)
        {
            foreach (var n in neighbours[s] ?? [])
                if (!taken.Contains(n) && Usable(n))
                    tie[n] = tie.GetValueOrDefault(n) + weight[(s, n)];
        }
        Add(startSeat);
        while (chosen.Count < size)
        {
            int next;
            if (tie.Count > 0)
                next = tie.Keys
                    .OrderBy(s => seats[s].TableIndex != origin.TableIndex)
                    .ThenByDescending(s => tie[s])
                    .ThenBy(s => Distance(seats[s].Position, origin.Position))
                    .ThenBy(s => s)
                    .First();
            else if (seats.Where(s => !taken.Contains(s.Index) && Usable(s.Index))
                         .OrderBy(s => s.TableIndex != origin.TableIndex).ThenBy(s => Distance(s.Position, origin.Position)).ThenBy(s => s.Index)
                         .Select(s => (int?)s.Index).FirstOrDefault() is { } seed)
                next = seed;
            else
                break;
            tie.Remove(next);
            taken.Add(next);
            chosen.Add(next);
            Add(next);
        }
        return chosen.Count == size ? chosen.Select(s => seats[s].Id).ToList() : null;
    }

    /// <summary>
    /// Seats for swapping two groups: <paramref name="a"/> starts where <paramref name="b"/> sat, and <paramref name="b"/>
    /// takes the rest of the two groups' seats. Groups of the same size simply trade places; otherwise the larger
    /// one ends up partly in each place.
    /// </summary>
    public static IReadOnlyDictionary<Guid, IReadOnlyList<SeatId>> SeatsForSwap(SeatingProblem problem, SeatingAssignment assignment, Guid a, Guid b)
    {
        var order = SeatSequence.FillOrder(problem.Graph);
        var position = new Dictionary<SeatId, int>();
        for (var i = 0; i < order.Count; i++)
            position[problem.Graph.Seats[order[i]].Id] = i;
        List<SeatId> InOrder(Guid group) => assignment.SeatsOf(group).Where(position.ContainsKey).OrderBy(s => position[s]).ToList();

        var pool = InOrder(b).Concat(InOrder(a)).ToList();
        var sizeA = problem.IndexOfGroup(a) is { } ga ? problem.Size[ga] : 0;
        var takeA = Math.Min(sizeA, pool.Count);
        return new Dictionary<Guid, IReadOnlyList<SeatId>>
        {
            [a] = pool.Take(takeA).ToList(),
            [b] = pool.Skip(takeA).ToList(),
        };
    }
}

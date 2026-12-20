namespace XCL2.App.Views;

internal abstract partial class HolidayRound
{
    private static bool Neighbours(int a, int b, int size) =>
        Math.Abs(a / size - b / size) + Math.Abs(a % size - b % size) == 1;

    internal sealed class SlidingTiles : HolidayRound
    {
        private readonly int[] board = {1,2,3,4,5,6,7,8,0};
        private int gap = 8;
        internal override int Goal => 9;
        internal override string Title => T("星盘归位", "Star slider");
        internal override string Prompt => T("点空位旁的数字，从左到右排成 1–8，最后留空。", "Slide a neighbour into the gap. Order 1–8 and leave the last cell blank.");
        internal override string Victory => T("星盘归位，航线已点亮。", "All stars aligned!");
        internal SlidingTiles()
        {
            // Every shuffle is a sequence of reversible moves from the goal.
            int previous = -1;
            for (int i = 0; i < 22 || Won; i++)
            {
                var moves = Enumerable.Range(0,9).Where(k => k != previous && Neighbours(gap,k,3)).ToArray();
                previous = gap;
                Pick(moves[Random.Shared.Next(moves.Length)]);
            }
        }
        internal override HolidayChoice[] Choices => board.Select((n,i) => new HolidayChoice(n == 0 ? "" : n.ToString(),
            Neighbours(gap,i,3), n == 0 ? T("空位","Gap") : n.ToString())).ToArray();
        internal override void Pick(int i)
        {
            if (!Neighbours(gap,i,3)) return;
            (board[gap], board[i]) = (board[i], board[gap]);
            gap = i;
            Progress = board.Where((n,k) => n == (k+1)%9).Count();
        }
    }

    internal sealed class StarTrail : HolidayRound
    {
        private readonly List<int> path = new();
        private readonly int mask;
        internal override int Goal => 13;
        internal override int Columns => 4;
        internal override string Title => T("每日星路", "Daily star trail");
        internal override string Prompt => T("从 ◆ 出发，上下左右走遍所有星星。点上一步可退回。", "From ◆ visit every star orthogonally. Tap the previous step to undo.");
        internal override string Victory => T("最后一颗星也接通了！", "Every star is connected!");
        internal StarTrail(int holiday)
        {
            var rng = new Random(DateOnly.FromDateTime(DateTime.Today).DayNumber * 31 + holiday);
            // Carve a guaranteed route. The player can discover any valid solution.
            bool Grow(int p)
            {
                path.Add(p);
                if (path.Count == Goal) return true;
                foreach (var n in Enumerable.Range(0,16).Where(i => Neighbours(p,i,4) && !path.Contains(i)).OrderBy(_ => rng.Next()))
                    if (Grow(n)) return true;
                path.RemoveAt(path.Count-1);
                return false;
            }
            if (!Grow(rng.Next(16))) Grow(0);
            mask = path.Aggregate(0,(bits,n) => bits | (1 << n));
            path.RemoveRange(1,path.Count-1);
            Progress = 1;
        }
        private bool CanMove(int i) => (mask & (1 << i)) != 0 && Neighbours(i,path[^1],4) && !path.Contains(i);
        private bool CanUndo(int i) => path.Count > 1 && path[^2] == i;
        internal override HolidayChoice[] Choices => Enumerable.Range(0,16).Select(i =>
        {
            string symbol = path[^1] == i ? "◆" : (mask & (1 << i)) == 0 ? "" :
                path.Contains(i) ? (path.IndexOf(i)+1).ToString() : "☆";
            return new HolidayChoice(symbol, CanMove(i) || CanUndo(i), $"{i/4+1}, {i%4+1}  {symbol}");
        }).ToArray();
        internal override void Pick(int i)
        {
            if (CanUndo(i)) path.RemoveAt(path.Count-1);
            else if (CanMove(i)) path.Add(i);
            Progress = path.Count;
            Feedback = !Won && !Enumerable.Range(0,16).Any(CanMove)
                ? T("前方无路，点上一步退回。","Dead end. Undo a step.") : "";
        }
        internal string Hint()
        {
            int left = path.Aggregate(mask, (bits,n) => bits & ~(1 << n));
            int Next(int p, int rest)
            {
                for (int i=0; i<16; i++)
                {
                    if ((rest & (1 << i)) == 0 || !Neighbours(p,i,4)) continue;
                    int after = rest & ~(1 << i);
                    if (after == 0 || Next(i,after) >= 0) return i;
                }
                return -1;
            }
            int n = Next(path[^1],left);
            return n < 0 ? T("这条路线走不通，退一步试试。","Try undoing a step.")
                : T($"试试第 {n/4+1} 行第 {n%4+1} 列。",$"Try row {n/4+1}, column {n%4+1}.");
        }
    }
}

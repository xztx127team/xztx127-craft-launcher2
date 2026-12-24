namespace XCL2.App.Views;

internal abstract partial class HolidayRound
{
    private sealed class Porridge : HolidayRound
    {
        private readonly string[] grains = { "红豆", "糯米", "桂圆", "莲子", "红枣", "花生", "黑米", "小米" };
        private readonly int[] amount = new int[8];
        private readonly int[] target = Shuffle(8).Select(i => i % 3 + 1).ToArray();
        internal override string Title => "八宝粥铺";
        internal override int Goal => 8;
        internal override string Prompt => "点击配料加一勺，超过三勺归零。按食谱调好八味。\n" +
            string.Join("  ",grains.Select((name,i) => name + target[i]));
        internal override HolidayChoice[] Choices => grains.Select((s,i) => new HolidayChoice($"{s} × {amount[i]}", Art: (FestiveItem)((int)FestiveItem.Beans+i))).ToArray();
        internal override void Pick(int i)
        {
            amount[i] = (amount[i]+1)%4;
            Progress = amount.Where((n,k) => n == target[k]).Count();
            Feedback = amount[i] == target[i] ? grains[i] + "刚刚好" : amount[i] > target[i] ? "多了，继续点可重新量取" : "再加一勺";
        }
        internal override string Victory => "八味齐全，开锅分粥！";
    }

    private sealed class Reunion : HolidayRound
    {
        private readonly string[] dishes = { "年糕", "鱼", "饺子", "汤圆", "苹果", "生菜" };
        private readonly string[] wishes = { "步步高升", "年年有余", "招财进宝", "团团圆圆", "平平安安", "生财有道" };
        private readonly int[] menu = Shuffle(6), order = Shuffle(6);
        internal override int Goal => 6;
        internal override string Title => "年夜饭 · 吉祥菜";
        internal override string Prompt => $"长辈说「{wishes[order[Math.Min(Progress,5)]]}」，该端哪道菜？";
        internal override HolidayChoice[] Choices => menu.Select(i => new HolidayChoice(dishes[i], !order.Take(Progress).Contains(i), Art: new[]{FestiveItem.RiceCake,FestiveItem.Fish,FestiveItem.Dumplings,FestiveItem.Tangyuan,FestiveItem.Apple,FestiveItem.Lettuce}[i])).ToArray();
        internal override void Pick(int i)
        {
            int selected = menu[i];
            if (selected == order[Progress]) { Feedback = dishes[selected] + "上桌！"; Progress++; }
            else Feedback = dishes[selected] + "寓意" + wishes[selected] + "，再想想。";
        }
        internal override string Victory => "六道吉祥菜上桌，围炉守岁！";
    }

    private sealed class Mountain : HolidayRound
    {
        private int height;
        private readonly int[] path = Shuffle(9).Select(k => k%3+1).ToArray();
        private readonly int goal;
        public Mountain() { goal = path.Sum(); }
        internal override int Goal => goal;
        internal override string Title => "九步登高";
        internal override string Prompt => $"第 {Math.Min(height+1,9)} 段，九步恰好到 {goal} 级。旗标还剩 " +
            string.Join("、", path.Skip(height).OrderBy(i=>i)) + "。不能连续走相同的步幅。";
        private int last;
        internal override HolidayChoice[] Choices => Enumerable.Range(1,3).Select(i => new HolidayChoice($"迈 {i} 级", i!=last && path.Skip(height).Contains(i))).ToArray();
        internal override void Pick(int i)
        {
            int j = Array.IndexOf(path,i+1,height);
            if (j<0) return;
            (path[j],path[height]) = (path[height],path[j]);
            Progress += i+1; height++; last = i+1;
            Feedback = $"已登 {Progress} 级。";
            if (!Won && !Choices.Any(c=>c.Enabled))
            {
                height = Progress = last = 0; Feedback = "最后剩下相同步幅，回到山脚重新规划。";
            }
        }
        internal override string Victory => "重阳登顶，山下菊花正盛！";
    }

    private sealed class Letters : HolidayRound
    {
        private readonly int[] order = Shuffle(6);
        private readonly string[] words = { "遇", "见", "你", "真", "幸", "运" };
        private readonly string[] english = { "S", "M", "I", "L", "E", "!" };
        private string Piece(int i) => T(words[i],english[i]);
        internal override int Goal => 6;
        internal override string Title => T("拼一封情书","Lost letters");
        internal override string Prompt => T("把打乱的六张字条拼成「遇见你真幸运」。","Reassemble the message SMILE!") +
            "\n" + string.Join("  ",Enumerable.Range(0,6).Select(i=>i<Progress ? Piece(i) : "＿"));
        internal override HolidayChoice[] Choices => order.Select(i=>new HolidayChoice(Piece(i),i>=Progress,Art: FestiveItem.Letter)).ToArray();
        internal override void Pick(int i)
        {
            if (order[i] == Progress) { Progress++; Feedback = T("贴好了！","Sealed!"); }
            else Feedback = T("下一张是 ","Look for ") + Piece(Progress);
        }
        internal override string Victory => T("遇见你真幸运。打开上方的节日邮件，写给你想念的人吧！","SMILE! Write it on your postcard.");
    }
}

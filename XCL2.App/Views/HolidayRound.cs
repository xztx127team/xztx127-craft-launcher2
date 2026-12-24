using System.Diagnostics;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal readonly record struct HolidayChoice(string Text, bool Enabled = true, string? AccessibleName = null,
    FestiveItem? Art = null, bool ArtOnly = false);

internal abstract partial class HolidayRound
{
    internal static string T(string chinese, string english) =>
        LocalizationService.CurrentLanguageCode.Split('-')[0].ToLowerInvariant() is "zh" or "yue" ? chinese : english;
    internal abstract string Title { get; }
    internal abstract string Prompt { get; }
    internal abstract HolidayChoice[] Choices { get; }
    internal abstract void Pick(int index);
    internal abstract int Goal { get; }
    internal int Progress { get; private protected set; }
    internal bool Won => Progress >= Goal;
    internal virtual bool Finished => Won;
    internal virtual int Columns => 3;
    internal string Feedback { get; private protected set; } = "";
    internal virtual string Victory => T("挑战完成！", "Challenge complete!");
    protected static HolidayChoice[] Buttons(params string[] labels) => labels.Select(s => new HolidayChoice(s)).ToArray();
    protected static int[] Shuffle(int count) => Enumerable.Range(0, count).OrderBy(_ => Random.Shared.Next()).ToArray();
    internal static HolidayRound Create(string id) => id switch
    {
        "spring-eve" => new Reunion(), "laba" => new Porridge(), "double-ninth" => new Mountain(), "valentine" => new Letters(),
        "christmas" => new TreeLights(), "new-year" => new MidnightLaunch(),
        "spring-festival" => new Couplets(), "lantern-festival" => new Riddles(),
        "dragon-boat" => new RiverRace(), "qixi" => new MagpieBridge(), "mid-autumn" => new Mooncakes(),
        "childrens-day" => new ToyPairs(), "national-day" => new FireworkScore(), "halloween" => new PumpkinHunt(),
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    private sealed class TreeLights : HolidayRound
    {
        private readonly bool[] lights = Enumerable.Repeat(true, 9).ToArray();
        internal TreeLights()
        {
            foreach (int i in Shuffle(9).Take(3)) Toggle(i);
            if (Won) Toggle(4);
        }
        internal override string Title => T("点亮圣诞树", "Christmas lights");
        internal override int Goal => 9;
        internal override string Prompt => T("点一盏灯会同时切换上下左右四盏。把整棵树点亮。", "Switching a bulb also flips its neighbours. Light the whole tree.");
        internal override HolidayChoice[] Choices => lights.Select((on,i) => new HolidayChoice(on ? T("亮","On") : T("灭","Off"), true, $"{i+1} · " + (on ? T("亮","On") : T("灭","Off")), on ? FestiveItem.Lit : FestiveItem.Unlit, true)).ToArray();
        private void Toggle(int i)
        {
            for (int k = 0; k < 9; k++)
                if (Math.Abs(k % 3 - i % 3) + Math.Abs(k / 3 - i / 3) <= 1) lights[k] = !lights[k];
            Progress = lights.Count(on => on);
        }
        internal override void Pick(int i) => Toggle(i);
        internal override string Victory => T("九盏灯都亮了，树顶的星星也亮了！", "All nine bulbs shine. The star is lit!");
    }

    internal sealed class MidnightLaunch : HolidayRound
    {
        private readonly Stopwatch clock = new();
        private static readonly int[] Targets = { 40, 70, 55 };
        internal int Dial => (int)(50 - 50 * Math.Cos(clock.Elapsed.TotalSeconds * Math.PI * .68));
        internal void SetRunning(bool play) { if (play && !Won) clock.Start(); else clock.Stop(); }
        internal override int Goal => 3;
        internal override int Columns => 1;
        internal override string Title => T("跨年礼花发射台", "Midnight launchpad");
        internal override string Prompt => T("等指针到达点火区，再发射礼花。", "Fire when the needle enters the ignition zone.") +
            $"  {Targets[Math.Min(2, Progress)]-10}–{Targets[Math.Min(2, Progress)]+10}%";
        internal override HolidayChoice[] Choices => new[] { new HolidayChoice(T("点火", "Ignite"),Art: FestiveItem.Rocket) };
        internal override void Pick(int i)
        {
            int distance = Math.Abs(Dial - Targets[Progress]);
            if (distance <= 10) { Progress++; Feedback = T("正中窗口，礼花升空！","On cue! Firework away!"); }
            else Feedback = T("错过了，等指针返回再试。","Missed it. Try on the return sweep.");
        }
        internal override string Victory => T("三束礼花齐放，新年快乐！","Three bursts light the midnight sky!");
    }

    private sealed class Couplets : HolidayRound
    {
        private readonly int variant = Random.Shared.Next(2);
        private readonly int[] order = Shuffle(3);
        internal override string Title => T("贴春联", "Hang the spring couplets");
        internal override int Goal => 3;
        internal override int Columns => 1;
        private string[] Lines => variant == 0
            ? new[]{T("爆竹一声辞旧岁","Firecrackers bid the old year farewell"),T("梅花数点报新春","Plum blossoms greet the spring"),T("万象更新","A fresh beginning")}
            : new[]{T("冬去千山留旧雪","Winter leaves snow on the peaks"),T("春来万户换新桃","Spring brings new charms to every door"),T("春满人间","Spring fills the world")};
        internal override string Prompt => new[]{T("先找辞旧、送冬的上联，贴在右边。","Choose the verse bidding winter farewell for the right side."),
            T("再找迎春的下联，贴在左边。","Choose the verse greeting spring for the left side."),
            T("最后选横批，贴在门楣。","Finish with the short inscription above the door.")}[Math.Min(2, Progress)];
        internal override HolidayChoice[] Choices => order.Select(i => new HolidayChoice(Lines[i], i >= Progress, Art: FestiveItem.Packet)).ToArray();
        internal override void Pick(int i)
        {
            if (order[i] != Progress) { Feedback = T("再读一遍，看看这句说的是辞旧还是迎新。","Read the line again. Is it a farewell or a greeting?"); return; }
            Feedback = Lines[Progress++];
        }
        internal override string Victory => T("上下联就位，开门迎春！","Both scrolls are up. Welcome, spring!");
    }

    private sealed class Riddles : HolidayRound
    {
        private readonly int[] questions = Shuffle(3);
        private int[] answers = Shuffle(3);
        private int Current => questions[Math.Min(2, Progress)];
        internal override string Title => T("上元灯谜会","Lantern riddles");
        internal override int Goal => 3;
        internal override string Prompt => Loc.T($"Str_Festive_Riddle{Current+1}", Current switch
        {
            0 => T("从云里来，往地上落，落在伞上唱着歌。","I fall from clouds and drum on umbrellas."),
            1 => T("夜幕上，一闪一闪的小眼睛。","Tiny eyes that twinkle in the night sky."),
            _ => T("有时弯如小船，有时圆似银盘。","Sometimes a crescent boat, sometimes a silver plate.")
        });
        internal override HolidayChoice[] Choices => answers.Select(i => new HolidayChoice(new[]{T("雨","Rain"),T("星星","Stars"),T("月亮","Moon")}[i],Art: new[]{FestiveItem.Rain,FestiveItem.Star,FestiveItem.Moon}[i])).ToArray();
        internal override void Pick(int i)
        {
            if (answers[i] == Current) { Progress++; answers = Shuffle(3); Feedback = T("猜中了，点亮一盏灯。","Correct! A lantern lights up."); }
            else Feedback = T("灯还没亮，再猜一次。","The lantern stays dark. Try another answer.");
        }
        internal override string Victory => T("三盏花灯齐亮，灯谜会圆满！","All three lanterns are glowing!");
    }

    private sealed class RiverRace : HolidayRound
    {
        private int energy = 3, turn;
        private readonly int[] current = Enumerable.Range(0, 14).Select(_ => Random.Shared.Next(2)).ToArray();
        internal override string Title => T("龙舟抢标","Dragon boat sprint");
        internal override int Goal => 32;
        internal override bool Finished => Won || turn == 10;
        private string Tide(int t) => current[t] == 0 ? T("顺流","following") : T("逆流","opposing");
        internal override string Prompt => T($"十桨内抵达 32 米。第 {Math.Min(10,turn+1)} 桨：{Tide(turn)}，下桨{Tide(turn+1)}。体力 {energy}/3。", $"Cover 32 m in ten strokes. Stroke {Math.Min(10,turn+1)}: {Tide(turn)} current, next {Tide(turn+1)}. Energy {energy}/3.");
        internal override HolidayChoice[] Choices => new[]{new HolidayChoice(T("平划 +3","Row +3")),new HolidayChoice(T("冲刺 −1体力","Sprint −1 energy"),energy>0),new HolidayChoice(T("蓄力 +1","Recover +1"),energy<3)};
        internal override void Pick(int i)
        {
            int meters = i switch { 1 => current[turn] == 0 ? 7 : 4, 2 => 1, _ => 3 };
            energy += i == 1 ? -1 : i == 2 ? 1 : 0; turn++; Progress = Math.Min(Goal,Progress + meters);
            Feedback = Finished && !Won ? T("鼓声停了。试试把冲刺留到顺流。","The drum fell silent. Save a sprint for the following current.")
                : T($"前进 {meters} 米！",$"Advanced {meters} metres!");
        }
        internal override string Victory => T("船头越过锦标，鼓手收槌！","Your prow crosses the finish line!");
    }

    private sealed class MagpieBridge : HolidayRound
    {
        // Edges are N,E,S,W in clockwise order. The six elbows form one winding bridge.
        private readonly int[] target = { 2, 1, 2, 0, 3, 0 };
        private readonly int[] angles = Enumerable.Range(0,6).Select(_ => Random.Shared.Next(4)).ToArray();
        internal MagpieBridge() { angles[0] = (target[0]+1)%4; Count(); }
        internal override string Title => T("七夕接鹊桥","Bridge of magpies");
        internal override int Goal => 6;
        internal override string Prompt => T("转动六段桥，从左上西岸进入，绕过全部六格，从右下向东出桥。","Rotate the bends. Enter the top-left tile from the west, visit all six, and exit east at bottom right.");
        internal override HolidayChoice[] Choices => angles.Select((v,i) => new HolidayChoice(new[]{"└","┌","┐","┘"}[v],true,$"{i+1} · "+new[]{T("上右","up/right"),T("右下","right/down"),T("下左","down/left"),T("左上","left/up")}[v])).ToArray();
        private void Count() => Progress = angles.Where((v,i) => v == target[i]).Count();
        internal override void Pick(int i) { angles[i] = (angles[i]+1)%4; Count(); }
        internal override string Victory => T("鹊桥合拢，银河两岸相会！","The magpies span the Milky Way!");
    }

    private sealed class Mooncakes : HolidayRound
    {
        private int big, small;
        internal override string Title => T("月饼分馅","Mooncake measures");
        internal override int Goal => 4;
        internal override string Prompt => T($"用五两碗和三两碗，在大碗里量出四两馅。大碗 {big}/5，小碗 {small}/3。",$"Measure four portions in the large bowl. Large {big}/5, small {small}/3.");
        internal override HolidayChoice[] Choices => new[]{new HolidayChoice(T("装满大碗","Fill large"),big<5),new HolidayChoice(T("大倒小","Large → small"),big>0 && small<3),new HolidayChoice(T("倒空大碗","Empty large"),big>0),
            new HolidayChoice(T("装满小碗","Fill small"),small<3),new HolidayChoice(T("小倒大","Small → large"),small>0 && big<5),new HolidayChoice(T("倒空小碗","Empty small"),small>0)};
        internal override void Pick(int i)
        {
            switch (i)
            {
                case 0: big = 5; break;
                case 1: int toSmall = Math.Min(big,3-small); big-=toSmall; small+=toSmall; break;
                case 2: big=0; break;
                case 3: small=3; break;
                case 4: int toBig=Math.Min(small,5-big); small-=toBig; big+=toBig; break;
                case 5: small=0; break;
            }
            Progress = big == 4 ? 4 : 0;
            Feedback = T($"馅料分量：{big} 两 / {small} 两。",$"Measured: {big} / {small} portions.");
        }
        internal override string Victory => T("四两刚好，月饼出炉！","Exactly four. Your mooncake is ready!");
    }

    private sealed class ToyPairs : HolidayRound
    {
        private readonly int[] cards = Shuffle(8).Select(i=>i/2).ToArray();
        private readonly bool[] matched = new bool[8];
        private int first=-1, second=-1;
        private readonly string[] toys={T("小熊","Bear"),T("风车","Pinwheel"),T("小火车","Train"),T("气球","Balloon")};
        private readonly FestiveItem[] pictures = { FestiveItem.Bear,FestiveItem.Pinwheel,FestiveItem.Train,FestiveItem.Balloon };
        internal override string Title => T("童年翻翻乐","Toybox pairs");
        internal override int Columns => 4;
        internal override int Goal => 4;
        internal override string Prompt => T("翻两张牌寻找相同玩具，配齐四对。","Turn two cards and match all four pairs.");
        internal override HolidayChoice[] Choices => cards.Select((v,i) =>
        {
            bool up = matched[i] || i == first || i == second;
            string name = up ? toys[v] : T("未翻开","Face down");
            return new HolidayChoice(name, !matched[i] && (second >= 0 || i != first),
                $"{i+1} · {name}",up ? pictures[v] : FestiveItem.Card,true);
        }).ToArray();
        internal override void Pick(int i)
        {
            if (second>=0) first=second=-1;
            if (first<0) { first=i; Feedback=T("再翻一张。","Choose its partner."); return; }
            second=i;
            if (cards[first]==cards[i]) { matched[i]=matched[first]=true; first=second=-1; Progress++; Feedback=T("配对成功！","A pair!"); }
            else Feedback=T("记住这两张的位置，点任意未配对的牌继续。","Remember their places. Pick an unmatched card to continue.");
        }
        internal override string Victory => T("玩具都找到伙伴了！","Every toy has its partner!");
    }

    private sealed class FireworkScore : HolidayRound
    {
        private readonly string[] colors={T("金 ★","Gold ★"),T("蓝 ◆","Blue ◆"),T("红 ●","Red ●")};
        private readonly List<int> sequence = new(){Random.Shared.Next(3),Random.Shared.Next(3),Random.Shared.Next(3)};
        private int beat;
        private bool reading=true;
        internal override string Title => T("国庆焰火编曲","Firework conductor");
        internal override int Goal => 3;
        internal override string Prompt => reading ? T("记住发射顺序：","Remember the score: ")+string.Join(" → ",sequence.Select(i=>colors[i]))
            : T($"按记忆发射第 {beat+1}/{sequence.Count} 束。",$"Launch burst {beat+1}/{sequence.Count} from memory.");
        internal override HolidayChoice[] Choices => reading ? Buttons(T("记好了，开始","Ready to launch")) : colors.Select((c,i) => new HolidayChoice(c,Art: new[]{FestiveItem.Star,FestiveItem.Bauble,FestiveItem.Rose}[i])).ToArray();
        internal override void Pick(int i)
        {
            if (reading) { reading=false; Feedback=""; return; }
            if (i!=sequence[beat]) { beat=0; reading=true; Feedback=T("再看一遍乐谱。","Take another look at the score."); return; }
            if (++beat<sequence.Count) { Feedback=colors[i]+" ✦"; return; }
            Progress++; beat=0; reading=true; sequence.Add(Random.Shared.Next(3)); Feedback=T("这一幕完成！","Act complete!");
        }
        internal override string Victory => T("三幕焰火谢幕，夜空为你喝彩！","Three acts complete. The night sky is yours!");
    }

    private sealed class PumpkinHunt : HolidayRound
    {
        private readonly int stash=Random.Shared.Next(9);
        private readonly int?[] distances=new int?[9];
        private int tries;
        internal override string Title => T("南瓜夜寻糖","Pumpkin candy hunt");
        internal override int Goal => 1;
        internal override bool Finished => Won || tries==5;
        internal override string Prompt => T($"糖果藏在九盏南瓜灯里。数字是到糖果的横竖总格数，还能找 {5-tries} 次。",$"Find the candy. Each clue counts horizontal plus vertical steps. {5-tries} guesses left.");
        internal override HolidayChoice[] Choices => distances.Select((d,i) =>
        {
            bool found = d == 0 || Finished && i == stash;
            string name = found ? T("星星糖","Star candy") : d?.ToString() ?? T("南瓜灯","Pumpkin");
            return new HolidayChoice(name,d == null,$"{i+1} · {name}",
                found ? FestiveItem.Candy : d == null ? FestiveItem.Pumpkin : null,found || d == null);
        }).ToArray();
        internal override void Pick(int i)
        {
            var d=Math.Abs(i/3-stash/3)+Math.Abs(i%3-stash%3); distances[i]=d; tries++;
            if (d==0) Progress=1;
            Feedback = Finished && !Won ? T($"糖果在第 {stash+1} 格！",$"The candy was in square {stash+1}!") : T($"离糖果还有 {d} 格。",$"{d} steps from the candy.");
        }
        internal override string Victory => T("找到了！给你一把星星糖。","Found it! A handful of star candy.");
    }
}

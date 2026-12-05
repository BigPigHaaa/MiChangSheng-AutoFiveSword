using System;
using System.Collections.Generic;

namespace AutoFiveSword
{
    /// <summary>
    /// 五行相生关系。LingQiType：金0 木1 水2 火3 土4 魔5
    /// 相生：金→水→木→火→土→金
    /// </summary>
    public static class Elem
    {
        public static readonly int[] Sheng = { 2, 3, 1, 4, 0 };

        public static int Next(int e)
        {
            return Sheng[e];
        }

        public static int Prev(int e)
        {
            for (int i = 0; i < 5; i++)
            {
                if (Sheng[i] == e)
                {
                    return i;
                }
            }
            return -1;
        }

        public static string Name(int e)
        {
            switch (e)
            {
                case 0: return "金";
                case 1: return "木";
                case 2: return "水";
                case 3: return "火";
                case 4: return "土";
                case 5: return "魔";
                default: return "?";
            }
        }
    }

    public class CastStep
    {
        public int Element;
        public int PairType;
        public CastStep(int e, int p) { Element = e; PairType = p; }
        public override string ToString() { return Elem.Name(Element) + "+" + Elem.Name(PairType); }
    }

    public class PlanResult
    {
        public List<CastStep> Steps = new List<CastStep>();
        public int Cycles;
        public int Partial;

        public int Total { get { return Steps.Count; } }
    }

    /// <summary>
    /// 五行剑灵气配比求解器。
    ///
    /// 一次剑法 = 本属性 fixedCost 点（固定）+ 同系 pairCost 点（可从任意一种属性的余额里出）。
    /// 释放顺序被相生链锁死：金虹→星河→竹山→离火→化尘→金虹…
    ///
    /// 因此「放 L 剑」的可行性条件很干净：
    ///   ① 每种属性余额 ≥ 该属性在 L 剑中的出场次数 × fixedCost
    ///   ② Σ floor((余额 - ①) / pairCost) ≥ L
    /// 直接取满足条件的最大 L，就同时得到最多循环轮数（L/5）和最多的总释放次数。
    /// 再按「优先预留后续剑法的固定消耗、补给取富余最大者」排出每一剑的配比，
    /// 保证不会提前吃光某种属性而断链。
    /// </summary>
    public static class Planner
    {
        public static PlanResult Build(int[] pool, int[] fixedCost, int pairCost, int startElement)
        {
            var result = new PlanResult();
            if (pool == null || pool.Length < 5 || fixedCost == null || pairCost <= 0)
            {
                return result;
            }
            if (startElement < 0 || startElement > 4)
            {
                return result;
            }

            int[] chain = new int[5];
            chain[0] = startElement;
            for (int i = 1; i < 5; i++)
            {
                chain[i] = Elem.Next(chain[i - 1]);
            }

            int total = 0;
            for (int e = 0; e < 5; e++)
            {
                total += pool[e];
            }
            // 每剑至少固定 2 + 补给 2，用总灵气做上界就够了
            int ub = total / Math.Max(1, MinCastCost(fixedCost, pairCost));

            for (int len = ub; len >= 0; len--)
            {
                if (!Feasible(pool, fixedCost, pairCost, chain, len))
                {
                    continue;
                }

                int[] work = (int[])pool.Clone();
                var steps = Simulate(work, fixedCost, pairCost, chain, len);
                if (steps.Count < len)
                {
                    continue;
                }

                result.Steps = steps;
                result.Cycles = steps.Count / 5;
                result.Partial = steps.Count % 5;
                return result;
            }

            return result;
        }

        private static int MinCastCost(int[] fixedCost, int pairCost)
        {
            int min = int.MaxValue;
            for (int e = 0; e < 5; e++)
            {
                if (fixedCost[e] > 0 && fixedCost[e] < min)
                {
                    min = fixedCost[e];
                }
            }
            if (min == int.MaxValue)
            {
                min = 2;
            }
            return min + pairCost;
        }

        private static void Counts(int[] chain, int len, int[] n)
        {
            for (int e = 0; e < 5; e++)
            {
                n[e] = 0;
            }
            for (int i = 0; i < len; i++)
            {
                n[chain[i % 5]]++;
            }
        }

        private static bool Feasible(int[] pool, int[] fixedCost, int pairCost, int[] chain, int len)
        {
            if (len <= 0)
            {
                return true;
            }
            var n = new int[5];
            Counts(chain, len, n);

            int pairs = 0;
            for (int e = 0; e < 5; e++)
            {
                int need = n[e] * fixedCost[e];
                if (pool[e] < need)
                {
                    return false;
                }
                pairs += (pool[e] - need) / pairCost;
            }
            return pairs >= len;
        }

        private static List<CastStep> Simulate(int[] pool, int[] fixedCost, int pairCost, int[] chain, int len)
        {
            var steps = new List<CastStep>();
            if (len <= 0)
            {
                return steps;
            }

            var n = new int[5];
            Counts(chain, len, n);

            // 先把每一剑的固定消耗全部预留出来，挑补给时不会抢走后面剑法的口粮
            var need = new int[5];
            for (int e = 0; e < 5; e++)
            {
                need[e] = n[e] * fixedCost[e];
            }

            for (int i = 0; i < len; i++)
            {
                int e = chain[i % 5];
                need[e] -= fixedCost[e];

                if (pool[e] < fixedCost[e])
                {
                    return steps;
                }

                int best = -1;
                int bestVal = int.MinValue;
                for (int p = 0; p < 5; p++)
                {
                    int afterFixed = pool[p] - ((p == e) ? fixedCost[e] : 0);
                    if (afterFixed < pairCost)
                    {
                        continue;
                    }
                    int surplus = afterFixed - need[p];
                    if (surplus > bestVal)
                    {
                        bestVal = surplus;
                        best = p;
                    }
                }
                if (best < 0)
                {
                    return steps;
                }

                pool[e] -= fixedCost[e];
                pool[best] -= pairCost;
                steps.Add(new CastStep(e, best));
            }

            return steps;
        }

        /// <summary>
        /// 同剑数下的第一顺位：这套起手方案里，最紧的那一系付完自己的固定消耗后还剩多少。
        /// 各系「余额 - 固定消耗」之和只取决于总剑数（与起手无关），所以这个值越大，
        /// 说明瓶颈系越松，实战里越不容易因为额外花销少放一剑。
        /// </summary>
        public static int Margin(PlanResult p, int[] pool, int[] fixedCost)
        {
            if (p == null || pool == null || fixedCost == null)
            {
                return 0;
            }
            var n = new int[5];
            foreach (var st in p.Steps)
            {
                n[st.Element]++;
            }
            int margin = int.MaxValue;
            for (int e = 0; e < 5; e++)
            {
                if (n[e] <= 0)
                {
                    continue;
                }
                int spare = pool[e] - fixedCost[e] * n[e];
                if (spare < margin)
                {
                    margin = spare;
                }
            }
            return margin == int.MaxValue ? 0 : margin;
        }

        /// <summary>
        /// 同剑数、同余量下的第二顺位：起手那一系自己付完固定消耗后剩多少。
        /// 灵气偏斜时（手动放神通后常见某系 10+、某系 2）由它决定从哪一系开始。
        /// </summary>
        public static int StartSpare(PlanResult p, int[] pool, int[] fixedCost, int start)
        {
            if (p == null || pool == null || fixedCost == null || start < 0 || start > 4)
            {
                return 0;
            }
            int cnt = 0;
            foreach (var st in p.Steps)
            {
                if (st.Element == start)
                {
                    cnt++;
                }
            }
            return pool[start] - fixedCost[start] * cnt;
        }

        /// <summary>某个起手的完整评价</summary>
        public class StartPick
        {
            public int Element = -1;      // 选中的起手，-1 表示五系都放不出剑
            public int Total;             // 选中方案的总剑数
            public int Margin;            // 选中方案的余量
            public int Spare;             // 选中方案的起手系余量
            public int[] Totals = new int[5];
            public int[] Margins = new int[5];
            public int[] Spares = new int[5];
            public PlanResult[] Plans = new PlanResult[5];
        }

        /// <summary>
        /// 从五个起手里挑一个。三层比较，顺序不能变：
        ///   ① 剑数最多（主目标）
        ///   ② 余量最宽（瓶颈系最松，抗意外花销）
        ///   ③ 起手系自己最富裕（先把吃不完的余量花出去）
        /// 三层全平时按金木水火土次序，保证结果确定可复现。
        /// 灵气偏斜（某系极少、某系极多）时 ②③ 才会起作用——这正是五系剑数常常打平、
        /// 但起手不该固定的场合。
        /// </summary>
        public static StartPick PickStart(int[] pool, int[] fixedCost, int pairCost, bool[] have)
        {
            var pick = new StartPick();
            if (pool == null || fixedCost == null)
            {
                return pick;
            }
            for (int e = 0; e < 5; e++)
            {
                if (have != null && (e >= have.Length || !have[e]))
                {
                    continue;
                }
                var p = Build(pool, fixedCost, pairCost, e);
                pick.Plans[e] = p;
                pick.Totals[e] = p.Total;
                pick.Margins[e] = Margin(p, pool, fixedCost);
                pick.Spares[e] = StartSpare(p, pool, fixedCost, e);
                if (p.Total <= 0)
                {
                    continue;
                }
                if (pick.Element < 0
                    || pick.Totals[e] > pick.Total
                    || (pick.Totals[e] == pick.Total && pick.Margins[e] > pick.Margin)
                    || (pick.Totals[e] == pick.Total && pick.Margins[e] == pick.Margin && pick.Spares[e] > pick.Spare))
                {
                    pick.Element = e;
                    pick.Total = pick.Totals[e];
                    pick.Margin = pick.Margins[e];
                    pick.Spare = pick.Spares[e];
                }
            }
            return pick;
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Fungus;
using GUIPackage;
using KBEngine;
using UnityEngine;
using YSGame.Fight;

namespace AutoFiveSword
{
    [BepInPlugin(Guid, "自动五行剑", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "MCS.AutoFiveSword";
        public const string Version = "1.2.3";

        internal static Plugin Instance;
        internal static ManualLogSource Log;

        /// <summary>五大门派剑法 Skill_ID -> 属性（金0 木1 水2 火3 土4）</summary>
        private static readonly Dictionary<int, int> SwordElement = new Dictionary<int, int>
        {
            { 709, 0 }, // 金虹剑法
            { 710, 1 }, // 竹山剑法
            { 711, 2 }, // 星河剑法
            { 712, 3 }, // 离火剑法
            { 713, 4 }, // 化尘剑法
        };

        private static readonly int[] FiveSwordArtIds = { 5286, 5287, 5288, 5289, 5290 };

        /// <summary>
        /// 不自动释放的战斗类型。突破战（筑基/结丹/结婴/化神/飞升）与锻体战靠专属 UI
        /// 和回合间选择推进，出招由不得插件插手，一律不接管。
        /// 注意「天劫秘术领悟」（化神后在太虚境的感悟战）**不在**此列：
        /// 它就是普通回合制战斗 + 一个只读的感应面板，判定在回合上限时按 Lua 读
        /// buff 层数 / 伤害 / 灵气，五行剑正好能把【剑气】叠上去（『斩』要求剑气 ≥200）。
        /// </summary>
        private static readonly StartFight.FightEnumType[] BanFightTypes =
        {
            StartFight.FightEnumType.JieDan,
            StartFight.FightEnumType.JieYing,
            StartFight.FightEnumType.ZhuJi,
            StartFight.FightEnumType.HuaShen,
            StartFight.FightEnumType.FeiSheng,
            StartFight.FightEnumType.煅体,
        };

        private ConfigEntry<string> _cfgHotkey;
        private ConfigEntry<bool> _cfgShowButton;
        private ConfigEntry<float> _cfgInterval;
        private ConfigEntry<bool> _cfgAutoEndRound;

        private KeyCode _keyRun = KeyCode.F5;

        private Action _toggleAction;

        private bool _running;
        private bool _cancel;
        private bool _showButton = true;
        private bool _discardArmed;
        private bool _discardHandled;
        private float _discardDeadline;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            _cfgHotkey = Config.Bind("通用", "快捷键", "F5",
                "启动 / 停止自动五行剑的按键。填 KeyCode 名称，如 F5、F6、Q、Alpha1、Mouse3");
            _cfgShowButton = Config.Bind("通用", "显示按钮", true,
                "是否在战斗界面显示「自动五行剑」实体按钮");
            _cfgInterval = Config.Bind("通用", "出招间隔", 0.32f,
                new ConfigDescription("每两次释放之间的等待秒数，太小可能导致动画错乱", new AcceptableValueRange<float>(0.1f, 1.5f)));
            _cfgAutoEndRound = Config.Bind("通用", "自动结束回合", true,
                "自动五行剑打完后自动点击回合结束（多余灵气会自动消散）");

            // 清掉已下线的配置项，否则旧 cfg 里残留的键还会显示在配置界面上
            Config.Remove(new ConfigDefinition("界面", "按钮横向偏移"));
            Config.Remove(new ConfigDefinition("界面", "按钮纵向偏移"));
            Config.Remove(new ConfigDefinition("调试", "跳过装备检查"));
            Config.Remove(new ConfigDefinition("通用", "显示按钮切换键"));
            Config.Remove(new ConfigDefinition("通用", "自动优化消散"));
            Config.Save();

            _toggleAction = ToggleRun;
            ParseKeys();
            Config.SettingChanged += (s, e) => ParseKeys();

            Log.LogInfo("自动五行剑 v" + Version + " 已加载，启动键 " + _keyRun);
        }

        private void ParseKeys()
        {
            _keyRun = ParseKey(_cfgHotkey.Value, KeyCode.F5);
            _showButton = _cfgShowButton.Value;
            if (FightButton.Exists)
            {
                FightButton.SetVisible(_showButton);
            }
        }

        private static KeyCode ParseKey(string s, KeyCode fallback)
        {
            KeyCode k;
            if (!string.IsNullOrEmpty(s) && Enum.TryParse(s.Trim(), true, out k) && k != KeyCode.None)
            {
                return k;
            }
            return fallback;
        }

        private void Update()
        {
            var panel = UIFightPanel.Inst;
            if (panel == null)
            {
                FightButton.Destroy();
                return;
            }

            FightButton.Ensure(panel, _toggleAction, 0f, 0f);
            FightButton.SetVisible(_showButton
                && panel.gameObject.activeInHierarchy
                && panel.UIFightState != UIFightState.None);

            if (Input.GetKeyDown(_keyRun))
            {
                ToggleRun();
            }

            // 手动点回合结束也会进「灵气消散」阶段。延迟半秒再接管，
            // 玩家自己选过灵气（缓存非空）就完全不碰。每次进入该阶段最多自动处理一次，
            // 万一游戏没接受（例如数值对不上），也不会每帧重试刷日志。
            if (!_running && !_discardHandled
                && panel.UIFightState == UIFightState.回合结束弃置灵气阶段)
            {
                if (!_discardArmed)
                {
                    _discardArmed = true;
                    _discardDeadline = Time.unscaledTime + 0.5f;
                }
                else if (Time.unscaledTime >= _discardDeadline)
                {
                    _discardArmed = false;
                    _discardHandled = true;
                    AutoDiscard();
                }
            }
            else
            {
                _discardArmed = false;
                if (panel.UIFightState != UIFightState.回合结束弃置灵气阶段)
                {
                    _discardHandled = false;
                }
            }
        }

        /// <summary>接管「灵气消散」阶段：算最优弃法并提交</summary>
        private void AutoDiscard()
        {
            try
            {
                var panel = UIFightPanel.Inst;
                if (panel == null || panel.UIFightState != UIFightState.回合结束弃置灵气阶段)
                {
                    return;
                }
                if (panel.CacheLingQiController.GetCacheLingQiSum() > 0)
                {
                    // 玩家已经自己挑了灵气，交给他
                    return;
                }
                var player = Tools.instance.getPlayer();
                if (player == null)
                {
                    return;
                }

                var swords = CollectSwords(player);
                int start = swords.Count >= 5 ? ContinuationElement(player, swords) : -1;
                int need = panel.NeedYiSanCount;
                if (need <= 0)
                {
                    ClickDiscard(new int[6]);
                    CheckDiscardDone(panel);
                    Log.LogInfo("回合结束（灵气未超上限，无需消散）");
                    return;
                }

                string detail;
                var take = PlanDiscard(player, swords, start, need, out detail);
                Log.LogInfo("回合结束，消散 " + need + " 点（手动结束回合）：" + detail);
                ClickDiscard(take);
                CheckDiscardDone(panel);
            }
            catch (Exception ex)
            {
                Log.LogError("AutoDiscard: " + ex);
            }
        }

        public void ToggleRun()
        {
            if (_running)
            {
                _cancel = true;
                return;
            }
            StartRun();
        }

        private void StartRun()
        {
            try
            {
                var panel = UIFightPanel.Inst;
                if (panel == null)
                {
                    return;
                }
                if (panel.FightCenterButtonController != null &&
                    panel.FightCenterButtonController.ButtonType == UIFightCenterButtonType.None)
                {
                    return;
                }
                if (panel.UIFightState == UIFightState.敌人回合)
                {
                    return;
                }
                if (panel.UIFightState == UIFightState.回合结束弃置灵气阶段)
                {
                    UIPopTip.Inst.Pop("请先处理完灵气消散");
                    return;
                }
                if (Tools.instance.monstarMag != null && Array.IndexOf(BanFightTypes, Tools.instance.monstarMag.FightType) >= 0)
                {
                    UIPopTip.Inst.Pop("该战斗不支持自动五行剑");
                    return;
                }

                var player = Tools.instance.getPlayer();
                if (player == null)
                {
                    return;
                }

                var swords = CollectSwords(player);
                if (swords.Count < 5)
                {
                    UIPopTip.Inst.Pop("未装备完整的五大门派剑法");
                    return;
                }
                if (!HasFiveSwordArt(player))
                {
                    UIPopTip.Inst.Pop("未装备五行剑诀");
                    return;
                }

                LogWuDao(player);
                LogGanYing();
                StartCoroutine(RunRoutine(player, swords));
            }
            catch (Exception ex)
            {
                Log.LogError("StartRun: " + ex);
            }
        }

        /// <summary>
        /// 化神后在太虚境的「天劫秘术领悟」感悟战：回合上限一到就按 Lua 判成功 / 失败，
        /// 判据多是 buff 层数（『斩』要【剑气】≥200，正是五行剑诀在叠的那一层）或累计伤害。
        /// 把秘术名、剩余回合与判据写进日志，方便确认自动出剑到底在帮什么。
        /// </summary>
        private static void LogGanYing()
        {
            try
            {
                if (Tools.instance.monstarMag == null ||
                    Tools.instance.monstarMag.FightType != StartFight.FightEnumType.天劫秘术领悟)
                {
                    return;
                }
                string id = TianJieMiShuLingWuFightEventProcessor.MiShuID;
                if (string.IsNullOrEmpty(id))
                {
                    Log.LogInfo("感悟战（天劫秘术领悟）：未取到秘术 id，按普通战斗处理");
                    return;
                }
                JSONClass.TianJieMiShuData data;
                if (!JSONClass.TianJieMiShuData.DataDict.TryGetValue(id, out data) || data == null)
                {
                    Log.LogInfo("感悟战：秘术「" + id + "」配表未找到，判定未知");
                    return;
                }
                int now = RoundManager.instance != null ? RoundManager.instance.StaticRoundNum : 0;
                int left = data.RoundLimit - now + 1;
                Log.LogInfo("感悟战『" + id + "』：剩余 " + left + "/" + data.RoundLimit + " 回合，判定 "
                    + data.PanDing + "（" + data.desc + "）");
            }
            catch (Exception ex)
            {
                Log.LogWarning("LogGanYing: " + ex.Message);
            }
        }

        /// <summary>把已装备的五把剑法按属性索引</summary>
        private static Dictionary<int, GUIPackage.Skill> CollectSwords(Avatar player)
        {
            var map = new Dictionary<int, GUIPackage.Skill>();
            if (player == null || player.skill == null)
            {
                return map;
            }
            foreach (var sk in player.skill)
            {
                if (sk == null)
                {
                    continue;
                }
                int elem;
                if (!SwordElement.TryGetValue(sk.SkillID, out elem))
                {
                    continue;
                }
                if (!map.ContainsKey(elem))
                {
                    map.Add(elem, sk);
                }
            }
            return map;
        }

        private static bool HasFiveSwordArt(Avatar player)
        {
            try
            {
                if (player.equipStaticSkillList != null)
                {
                    foreach (var it in player.equipStaticSkillList)
                    {
                        if (it == null)
                        {
                            continue;
                        }
                        for (int i = 0; i < FiveSwordArtIds.Length; i++)
                        {
                            if (it.itemId == FiveSwordArtIds[i])
                            {
                                return true;
                            }
                        }
                    }
                }
                if (player.buffmag != null && player.buffmag.HasBuff(9370))
                {
                    return true;
                }
                if (player.StaticSkill != null)
                {
                    foreach (var st in player.StaticSkill)
                    {
                        if (st != null && st.skill_Name != null && st.skill_Name.StartsWith("五行剑诀"))
                        {
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.LogWarning("HasFiveSwordArt: " + ex.Message);
            }
            return false;
        }

        private static Avatar GetEnemy()
        {
            try
            {
                var app = KBEngineApp.app;
                if (app != null && app.entities != null && app.entities.ContainsKey(11))
                {
                    return app.entities[11] as Avatar;
                }
            }
            catch (Exception ex)
            {
                Log.LogWarning("GetEnemy: " + ex.Message);
            }
            return null;
        }

        private static int[] ReadPool(Avatar player)
        {
            var pool = new int[5];
            for (int i = 0; i < 5; i++)
            {
                pool[i] = player.cardMag[i];
            }
            return pool;
        }

        /// <summary>UsedSkills 里存的是技能表键（7041 这一类），skill_ID 与 SkillID 都要比一遍</summary>
        private static GUIPackage.Skill FindSkillById(Avatar player, int skillId)
        {
            if (player.skill == null)
            {
                return null;
            }
            foreach (var sk in player.skill)
            {
                if (sk != null && (sk.skill_ID == skillId || sk.SkillID == skillId))
                {
                    return sk;
                }
            }
            return null;
        }

        private IEnumerator RunRoutine(Avatar player, Dictionary<int, GUIPackage.Skill> swords)
        {
            _running = true;
            _cancel = false;
            int done = 0;
            int projected = 0;

            try
            {
                int start;
                try
                {
                    start = ChooseStart(player, swords);
                }
                catch (Exception ex)
                {
                    Log.LogError("规划失败: " + ex);
                    yield break;
                }

                if (start < 0)
                {
                    UIPopTip.Inst.Pop("灵气不足，无法释放五行剑");
                    yield break;
                }

                UIFightLingQiSlot.IgnoreEffect = true;
                FightButton.SetRunning(true, 0, 0);

                var enemy = GetEnemy();
                int next = start;
                int guard = 0;
                var seq = new System.Text.StringBuilder();

                // 每放一剑都重新规划：悟道（生X 额外吸收、相生聚气）、buff 回气、灵气消散
                // 造成的灵气变化都会被立刻吃进来，不需要预先假设固定的初始池
                while (guard++ < 160)
                {
                    if (_cancel || !CanContinue(player, enemy))
                    {
                        break;
                    }

                    GUIPackage.Skill skill;
                    if (!swords.TryGetValue(next, out skill))
                    {
                        break;
                    }

                    int pairCost;
                    int[] fixedCost;
                    int[] pool;
                    PlanResult sub;
                    try
                    {
                        fixedCost = BuildCosts(player, swords, out pairCost);
                        pool = ReadPool(player);
                        sub = Planner.Build(pool, fixedCost, pairCost, next);
                    }
                    catch (Exception ex)
                    {
                        Log.LogError("重新规划失败: " + ex);
                        break;
                    }

                    if (sub.Total <= 0)
                    {
                        Log.LogInfo("灵气见底（" + PoolText(pool) + "），停");
                        break;
                    }

                    projected = Math.Max(projected, done + sub.Total);

                    if (!CastOnce(player, skill, sub.Steps[0].PairType))
                    {
                        Log.LogInfo("第 " + (done + 1) + " 剑（" + Elem.Name(next) + "）释放失败，停。剩余 " + PoolText(pool));
                        break;
                    }

                    // 逐剑明细：每轮（5 剑）之间用空格断开，轮内用 → 连起来。
                    // 这一行里没有多余空档，就说明全程相生连续、五行连击没断过。
                    if (done > 0)
                    {
                        seq.Append(done % 5 == 0 ? ' ' : '→');
                    }
                    seq.Append(Elem.Name(next));
                    done++;
                    next = Elem.Next(next);
                    FightButton.SetRunning(true, done, projected);
                    yield return new WaitForSeconds(_cfgInterval.Value);
                }

                UIPopTip.Inst.Pop(string.Format("自动五行剑结束，共释放 {0} 次", done));
                Log.LogInfo("结束，共释放 " + done + " 次：" + seq.ToString());

                if (done > 0 && _cfgAutoEndRound.Value)
                {
                    yield return new WaitForSeconds(0.2f);
                    if (CanContinue(player, enemy))
                    {
                        // next 此刻正是最后一剑的相生后继，也就是下回合该续接的起手
                        EndRound(player, swords, next);
                    }
                }
            }
            finally
            {
                UIFightLingQiSlot.IgnoreEffect = false;
                try
                {
                    var ui = UIFightPanel.Inst;
                    if (ui != null)
                    {
                        ui.CacheLingQiController.ChangeCacheSlotNumber(0);
                        ui.PlayerLingQiController.ResetPlayerLingQiCount();
                    }
                }
                catch
                {
                }
                FightButton.SetRunning(false, done, projected);
                _cancel = false;
                _running = false;
            }
        }

        private static string PoolText(int[] pool)
        {
            return pool[0] + "/" + pool[1] + "/" + pool[2] + "/" + pool[3] + "/" + pool[4];
        }

        /// <summary>
        /// 连击链的档位读数：【剑气】27 /【振剑】996 /【驭剑】999 三个 buff 的层数。
        /// 连击按等差数列累加（第 n 次连击给 n 层），所以这三个数只涨不跌才说明链没断；
        /// 一旦归零或倒退，就是中途断过。
        /// </summary>
        private static string LinkState(Avatar player)
        {
            try
            {
                var bm = player.buffmag;
                if (bm == null)
                {
                    return "";
                }
                return " | 剑气" + bm.GetBuffSum(27) + " 振剑" + bm.GetBuffSum(996)
                     + " 驭剑" + bm.GetBuffSum(999);
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 选起手属性。这是整个插件的**硬约束**，不能拿剑数去换：
        /// 五行剑诀（buff 9370）的【剑气】【驭剑】【振剑】是**等差数列累积**——
        /// 第 n 次连击给 n 层、第 n+1 次给 n+1 层，跨回合一直累加，
        /// 而「连击中断则将此加成重置」。所以断一次的损失是前面所有层数归零，
        /// 多放几剑根本补不回来。
        /// 因此起手必须永远等于「上一次最后一剑的相生后继」，哪怕本回合少放很多剑；
        /// 只有本场第一剑（没有上一剑可续，或中途放了别的神通导致链断）才自由挑。
        /// 连击链建立后，回合内由 RunRoutine 严格按相生推进，不会中途断。
        ///
        /// 首剑不能固定从某一系起手：玩家常在本回合先手动放几个神通，灵气会变成
        /// 「某系极少、某系极多」。五系起手往往都能放同样多的剑（相生链是环，
        /// 剑数只由总量和瓶颈系决定），这时要按灵气实际形状二次择优选：
        ///   ① 剑数最多（主目标，绝不妥协）
        ///   ② 余量最宽：付完固定消耗后最紧的那一系还剩多少（越高越不怕意外花灵气）
        ///   ③ 起手系自己最富裕（把吃不完的余量先花出去）
        /// 三条都一样时才按金木水火土的次序，保证结果确定可复现。
        /// </summary>
        private static int ChooseStart(Avatar player, Dictionary<int, GUIPackage.Skill> swords)
        {
            int pairCost;
            var fixedCost = BuildCosts(player, swords, out pairCost);
            var pool = ReadPool(player);
            int cont = ContinuationElement(player, swords);

            var have = new bool[5];
            for (int e = 0; e < 5; e++)
            {
                have[e] = swords.ContainsKey(e);
            }
            var pick = Planner.PickStart(pool, fixedCost, pairCost, have);
            int bestElem = pick.Element;
            int bestTotal = pick.Total;
            int contTotal = cont >= 0 ? pick.Totals[cont] : -1;

            var sb = new System.Text.StringBuilder();
            sb.Append("灵气 ").Append(PoolText(pool))
              .Append("，每剑 ").Append(fixedCost[0]).Append('+').Append(pairCost).Append(" | ");
            for (int e = 0; e < 5; e++)
            {
                if (!have[e])
                {
                    continue;
                }
                sb.Append(Elem.Name(e)).Append('=').Append(pick.Totals[e]);
                if (pick.Totals[e] > 0)
                {
                    sb.Append("(余").Append(pick.Margins[e]).Append(')');
                }
                sb.Append(' ');
            }
            Log.LogInfo(sb.ToString() + LinkState(player));

            // 有上一剑可续：无条件续接，剑数少也认。
            if (cont >= 0)
            {
                if (contTotal > 0)
                {
                    string note = contTotal < bestTotal
                        ? "；最优起手是" + Elem.Name(bestElem) + "能放 " + bestTotal + " 剑，但连击不能断"
                        : "";
                    Log.LogInfo("起手 " + Elem.Name(cont) + "（续接，本回合 " + contTotal + " 剑" + note + "）");
                }
                else
                {
                    Log.LogInfo("起手 " + Elem.Name(cont) + "（续接）——连这一剑的灵气都不够，本回合不出手，保住连击链");
                }
                return cont;
            }

            // 本场第一剑：没有可续的，按「剑数最多 → 余量最宽 → 起手系最富裕」挑，
            // 连击链从这里起步。五系剑数打平时不会再固定从金起手。
            if (bestElem >= 0)
            {
                Log.LogInfo("起手 " + Elem.Name(bestElem) + "（首剑，" + bestTotal + " 剑；同剑数择优选：余量 "
                    + pick.Margin + "、" + Elem.Name(bestElem) + "系可剩 " + pick.Spare + "）");
            }
            return bestElem;
        }

        /// <summary>
        /// 上一次释放的剑法的相生后继；没记录则 -1。
        /// 只看「最近一次能识别到的出手」：游戏判定连击用的是「上一个技能」，
        /// 所以最近一次出手若不是这五把剑（中途放了别的神通），连击其实已经断了，
        /// 这时不能假装能续接——返回 -1，让上层按「首剑」重新起步。
        /// </summary>
        private static int ContinuationElement(Avatar player, Dictionary<int, GUIPackage.Skill> swords)
        {
            if (player.UsedSkills == null || player.UsedSkills.Count == 0)
            {
                return -1;
            }
            int from = Math.Max(0, player.UsedSkills.Count - 64);
            for (int i = player.UsedSkills.Count - 1; i >= from; i--)
            {
                var sk = FindSkillById(player, player.UsedSkills[i]);
                if (sk == null)
                {
                    continue; // 查不到（已下阵等）的条目跳过，不当成一次出手
                }
                int elem;
                if (SwordElement.TryGetValue(sk.SkillID, out elem))
                {
                    int next = Elem.Next(elem);
                    return swords.ContainsKey(next) ? next : -1;
                }
                return -1; // 最近一次出手不是五剑 → 连击链已断
            }
            return -1;
        }

        // 五行悟道里与本流派相关的节点：融会贯通·生X（回合开始额外吸收 2 点该系灵气）
        // 与 道之真境·相生（该系首次连击后获得聚气*6，下回合多吸 6 点）
        private static readonly int[] ShengNode = { 121, 221, 321, 421, 521 };
        private static readonly int[] XiangShengNode = { 132, 232, 332, 432, 532 };
        private const int WuDaoWuXing = 2001;

        private static bool HasWuDao(Avatar player, int nodeId)
        {
            try
            {
                return player.checkHasStudyWuDaoSkillByID(nodeId);
            }
            catch (Exception ex)
            {
                Log.LogWarning("读悟道 " + nodeId + " 失败: " + ex.Message);
                return false;
            }
        }

        /// <summary>把本流派相关的悟道点情况写进日志，方便确认检测是否生效</summary>
        internal static void LogWuDao(Avatar player)
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("悟道：生");
                for (int e = 0; e < 5; e++)
                {
                    sb.Append(Elem.Name(e)).Append(HasWuDao(player, ShengNode[e]) ? "✓" : "✗");
                }
                sb.Append(" | 相生");
                for (int e = 0; e < 5; e++)
                {
                    sb.Append(Elem.Name(e)).Append(HasWuDao(player, XiangShengNode[e]) ? "✓" : "✗");
                }
                sb.Append(" | 五行").Append(HasWuDao(player, WuDaoWuXing) ? "✓" : "✗");
                var pool = ReadPool(player);
                int sum = 0;
                for (int i = 0; i < pool.Length; i++)
                {
                    sum += pool[i];
                }
                sb.Append(" | 灵气 ").Append(PoolText(pool)).Append(" 共 ").Append(sum).Append(" 点");
                Log.LogInfo(sb.ToString());
            }
            catch (Exception ex)
            {
                Log.LogWarning("LogWuDao: " + ex.Message);
            }
        }

        private static int[] BuildCosts(Avatar player, Dictionary<int, GUIPackage.Skill> swords, out int pairCost)
        {
            var fixedCost = new int[5];
            pairCost = 0;
            for (int e = 0; e < 5; e++)
            {
                fixedCost[e] = 2;
                GUIPackage.Skill sk;
                if (!swords.TryGetValue(e, out sk) || sk == null)
                {
                    continue;
                }
                try
                {
                    int sum = 0;
                    var cast = sk.getSkillCast(player);
                    if (cast != null)
                    {
                        foreach (var kv in cast)
                        {
                            sum += kv.Value;
                        }
                    }
                    if (sum > 0)
                    {
                        fixedCost[e] = sum;
                    }

                    int same = 0;
                    if (sk.skillSameCast != null)
                    {
                        foreach (var kv in sk.skillSameCast)
                        {
                            same += kv.Value;
                        }
                    }
                    if (same > 0)
                    {
                        pairCost = same;
                    }
                }
                catch (Exception ex)
                {
                    Log.LogWarning("BuildCosts: " + ex.Message);
                }
            }
            if (pairCost <= 0)
            {
                pairCost = 2;
            }
            return fixedCost;
        }

        private static bool CanContinue(Avatar player, Avatar enemy)
        {
            var panel = UIFightPanel.Inst;
            if (panel == null || player == null)
            {
                return false;
            }
            if (enemy != null && enemy.HP <= 0)
            {
                return false;
            }
            if (player.HP <= 0)
            {
                return false;
            }
            if (panel.UIFightState == UIFightState.敌人回合)
            {
                return false;
            }
            if (panel.FightCenterButtonController != null &&
                panel.FightCenterButtonController.ButtonType == UIFightCenterButtonType.None)
            {
                return false;
            }
            return true;
        }

        /// <summary>把指定配比塞进缓存槽，再走游戏自己的 UseSkill 结算</summary>
        private bool CastOnce(Avatar player, GUIPackage.Skill skill, int pairType)
        {
            var cc = UIFightPanel.Inst.CacheLingQiController;
            try
            {
                if (skill.CanUse(player, player.OtherAvatar, false) != SkillCanUseType.可以使用)
                {
                    return false;
                }

                var fixedCost = skill.getSkillCast(player);
                var sameCost = skill.skillSameCast;
                if (fixedCost == null || sameCost == null || sameCost.Count != 1)
                {
                    return false;
                }

                int pairCost = 0;
                foreach (var kv in sameCost)
                {
                    pairCost = kv.Value;
                }
                if (pairCost <= 0 || pairType < 0 || pairType > 4)
                {
                    return false;
                }

                // 搬运是以「玩家灵气槽 UI 计数」为基准扣减的，先把 UI 与 cardMag 对齐
                UIFightPanel.Inst.PlayerLingQiController.ResetPlayerLingQiCount();

                var pool = ReadPool(player);
                foreach (var kv in fixedCost)
                {
                    if (kv.Key < 0 || kv.Key > 4 || pool[kv.Key] < kv.Value)
                    {
                        return false;
                    }
                }
                if (pool[pairType] < pairCost)
                {
                    // 计划里的补给属性被别的机制吃掉了，退而求其次挑最富裕的一种
                    int best = -1;
                    int bestVal = 0;
                    for (int p = 0; p < 5; p++)
                    {
                        if (pool[p] >= pairCost && pool[p] > bestVal)
                        {
                            bestVal = pool[p];
                            best = p;
                        }
                    }
                    if (best < 0)
                    {
                        return false;
                    }
                    pairType = best;
                }

                int slotCount = fixedCost.Count + sameCost.Count;
                cc.ChangeCacheSlotNumber(slotCount);
                cc.SetLingQiLimit(fixedCost, sameCost);

                RoundManager.instance.MoveLingQiToCacheFromPlayer(fixedCost, LingQiCacheType.DontMove);
                var pairDict = new Dictionary<int, int>();
                pairDict.Add(pairType, pairCost);
                RoundManager.instance.MoveLingQiToCacheFromPlayer(pairDict, LingQiCacheType.None);

                RoundManager.instance.ChoiceSkill = skill;
                int before = player.cardMag.getCardNum();
                bool used = RoundManager.instance.UseSkill("", false);
                if (!used)
                {
                    cc.MoveAllLingQiToPlayer();
                    cc.ChangeCacheSlotNumber(0);
                    UIFightPanel.Inst.PlayerLingQiController.ResetPlayerLingQiCount();
                    return false;
                }
                if (player.cardMag.getCardNum() >= before)
                {
                    // 没扣掉灵气，说明游戏内部判定没过（Puting 里会再判一次 CanUse，不通过就静默跳过）
                    Log.LogWarning("释放后灵气未减少，可能被游戏内部判定拦截");
                    cc.ChangeCacheSlotNumber(0);
                    return false;
                }
                // 与游戏自己的 OK 回调保持一致：清空缓存槽，避免残留影响下一剑
                cc.ChangeCacheSlotNumber(0);
                return true;
            }
            catch (Exception ex)
            {
                Log.LogError("CastOnce: " + ex);
                try
                {
                    cc.MoveAllLingQiToPlayer();
                    cc.ChangeCacheSlotNumber(0);
                    UIFightPanel.Inst.PlayerLingQiController.ResetPlayerLingQiCount();
                }
                catch
                {
                }
                return false;
            }
        }

        /// <summary>点回合结束；若灵气超出上限，按「留下的灵气下回合能打最多剑」挑要消散的</summary>
        private void EndRound(Avatar player, Dictionary<int, GUIPackage.Skill> swords, int start)
        {
            try
            {
                var panel = UIFightPanel.Inst;
                RoundManager.instance.PlayerEndRound(false);

                if (panel == null || panel.UIFightState != UIFightState.回合结束弃置灵气阶段)
                {
                    Log.LogInfo("回合结束");
                    return;
                }

                int need = panel.NeedYiSanCount;
                if (need <= 0)
                {
                    // 已进入消散阶段但按游戏口径不需要消散：提交空缓存让回合走完
                    ClickDiscard(new int[6]);
                    Log.LogInfo("回合结束（灵气未超上限，无需消散）");
                    return;
                }

                string detail;
                var take = PlanDiscard(player, swords, start, need, out detail);
                Log.LogInfo("回合结束，消散 " + need + " 点：" + detail);
                ClickDiscard(take);
                CheckDiscardDone(panel);
            }
            catch (Exception ex)
            {
                Log.LogError("EndRound: " + ex);
            }
        }

        /// <summary>提交后若仍停在消散阶段，说明游戏没接受，明确报错而不是让战斗卡住</summary>
        private void CheckDiscardDone(UIFightPanel panel)
        {
            if (panel != null && panel.UIFightState == UIFightState.回合结束弃置灵气阶段)
            {
                Log.LogError("消散提交后仍停在消散阶段（需要 " + panel.NeedYiSanCount
                    + " 点），请手动点确定");
                UIPopTip.Inst.Pop("自动消散未通过，请手动处理");
            }
        }

        /// <summary>把要消散的灵气填进缓存槽并提交（复用游戏确定按钮的逻辑）</summary>
        private bool ClickDiscard(int[] take)
        {
            var panel = UIFightPanel.Inst;
            if (panel == null)
            {
                return false;
            }
            var cc = panel.CacheLingQiController;

            bool oldIgnore = UIFightLingQiSlot.IgnoreEffect;
            UIFightLingQiSlot.IgnoreEffect = true;
            try
            {
                if (cc.SlotList.Count < 6)
                {
                    cc.ChangeCacheSlotNumber(6);
                }
                int idx = 0;
                for (int i = 0; i < 6; i++)
                {
                    if (take[i] > 0 && idx < cc.SlotList.Count)
                    {
                        cc.SlotList[idx].LingQiType = (LingQiType)i;
                        cc.SlotList[idx].LingQiCount = take[i];
                        idx++;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.LogError("填消散槽: " + ex);
            }
            finally
            {
                UIFightLingQiSlot.IgnoreEffect = oldIgnore;
            }

            var mi = typeof(RoundManager).GetMethod("OnPlayerEndRoundQiZhiLingQiOKClick",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (mi != null)
            {
                try
                {
                    mi.Invoke(RoundManager.instance, null);
                    return true;
                }
                catch (Exception ex)
                {
                    Log.LogError("消散提交: " + ex);
                }
            }

            // 反射不可用时的退路：自己扣灵气、清缓存、结束回合
            var player = Tools.instance.getPlayer();
            if (player == null)
            {
                return false;
            }
            for (int i = 0; i < 6; i++)
            {
                if (take[i] > 0)
                {
                    player.AbandonCryStal(i, take[i]);
                }
            }
            cc.ChangeCacheSlotNumber(0);
            panel.PlayerLingQiController.ResetPlayerLingQiCount();
            RoundManager.instance.endRound(player);
            return true;
        }

        /// <summary>
        /// 最优消散。必须消散 need 点的前提下，选「留下的灵气下回合能打出最多剑」的那种弃法。
        /// 评分直接把残余池丢给求解器算一遍（起手锁定为下回合的续接属性），
        /// 所以「保住续接属性的固定消耗」是自动满足的，不需要写死规则。
        /// 魔气先全弃：同系那 2 点取不到魔气，对五行剑零贡献。
        /// </summary>
        private static int[] PlanDiscard(Avatar player, Dictionary<int, GUIPackage.Skill> swords,
            int start, int need, out string detail)
        {
            var pool = new int[6];
            int total = 0;
            for (int i = 0; i < 6; i++)
            {
                pool[i] = player.cardMag[i];
                total += pool[i];
            }

            var take = new int[6];
            if (need > total)
            {
                need = total;
            }
            if (need <= 0 || total <= 0)
            {
                detail = "无";
                return take;
            }

            // 一、魔气先弃干净
            int magic = Math.Min(need, pool[5]);
            take[5] = magic;
            need -= magic;

            int pairCost = 2;
            var fixedCost = new[] { 2, 2, 2, 2, 2 };
            try
            {
                if (swords != null && swords.Count >= 5)
                {
                    fixedCost = BuildCosts(player, swords, out pairCost);
                }
            }
            catch
            {
            }

            // 二、非魔部分逐点贪心：每一步选「弃掉后残余池评分最高」的属性。
            // 评分以「能打出几剑」为主，所以会自动优先削掉奇数余量（3→2 不损失任何可用单元），
            // 也会自动避开续接属性的固定消耗。
            if (need > 0)
            {
                var remain = new int[6];
                Array.Copy(pool, remain, 6);
                remain[5] -= take[5];
                var buf = new int[5];
                int left = need;
                while (left > 0)
                {
                    int pick = -1;
                    long bestScore = long.MinValue;
                    for (int e = 0; e < 5; e++)
                    {
                        if (remain[e] <= 0)
                        {
                            continue;
                        }
                        remain[e]--;
                        long sc = DiscardScore(remain, buf, fixedCost, pairCost, start);
                        remain[e]++;
                        if (sc > bestScore)
                        {
                            bestScore = sc;
                            pick = e;
                        }
                    }
                    if (pick < 0)
                    {
                        break;
                    }
                    remain[pick]--;
                    take[pick]++;
                    left--;
                }
            }

            var sb = new System.Text.StringBuilder();
            sb.Append("弃");
            bool any = false;
            for (int i = 0; i < 6; i++)
            {
                if (take[i] > 0)
                {
                    sb.Append(TypeName(i)).Append(take[i]).Append(' ');
                    any = true;
                }
            }
            if (!any)
            {
                sb.Append("无");
            }
            sb.Append("→ 留 ");
            for (int i = 0; i < 5; i++)
            {
                if (i > 0)
                {
                    sb.Append('/');
                }
                sb.Append(pool[i] - take[i]);
            }
            if (start >= 0 && start < 5)
            {
                sb.Append("，续接").Append(Elem.Name(start));
                sb.Append(pool[start] - take[start] >= 2 ? "可保" : "不足2点");
            }
            detail = sb.ToString();
            return take;
        }

        /// <summary>
        /// 残余池评分，多层比较（打包成一个 long，避免权重相互干扰）：
        /// 1. 以续接属性起手能打出几剑 —— 这是真正的目标；
        /// 2. 有几个属性留住了 ≥2 点 —— 链是按属性顺序走的，某个属性剩 0 点，那一节必断；
        /// 3. 可用 2 点单元数 —— 奇数余量必然浪费 1 点；
        /// 4. 续接属性的固定消耗是否够；
        /// 5. 弃掉的魔气越多越好（魔气对五行剑零贡献）。
        /// </summary>
        private static long DiscardScore(int[] remain, int[] buf, int[] fixedCost, int pairCost, int start)
        {
            for (int i = 0; i < 5; i++)
            {
                buf[i] = remain[i];
            }
            int casts = 0;
            if (start >= 0 && start < 5)
            {
                casts = Planner.Build(buf, fixedCost, pairCost, start).Total;
            }
            int cover = 0;
            int units = 0;
            for (int i = 0; i < 5; i++)
            {
                if (remain[i] >= 2)
                {
                    cover++;
                }
                units += remain[i] / 2;
            }
            int startOk = start >= 0 && start < 5 && remain[start] >= 2 ? 1 : 0;
            return PackScore(casts, cover, units, startOk, 0);
        }

        private static long PackScore(int casts, int cover, int units, int startOk, int magic)
        {
            if (casts > 1000) casts = 1000;
            if (units > 999) units = 999;
            if (magic > 999) magic = 999;
            return ((((long)casts * 6 + cover) * 1000 + units) * 2 + startOk) * 1000 + magic;
        }

        private static string TypeName(int t)
        {
            return t >= 0 && t < 5 ? Elem.Name(t) : "魔";
        }
    }
}

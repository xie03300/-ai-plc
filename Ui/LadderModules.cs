using System;
using System.Collections.Generic;

namespace TiaOpennessController.Ui
{
    /// <summary>梯形图模块库里的一项(常开触点、TON、CTU、MOVE 等)。</summary>
    internal sealed class LadderModule
    {
        public string Key { get; set; }

        /// <summary>显示名,例如「常开触点」「TON 接通延时」。</summary>
        public string Name { get; set; }

        public string Category { get; set; }

        /// <summary>contact / compare / action</summary>
        public string Kind { get; set; }

        /// <summary>action 类模块的梯级动作名(coil/set/ton/...)。</summary>
        public string Action { get; set; }

        /// <summary>悬停提示:这个模块需要填什么。</summary>
        public string Hint { get; set; }

        public bool IsContact
        {
            get { return Kind == "contact"; }
        }

        public bool IsCompare
        {
            get { return Kind == "compare"; }
        }

        /// <summary>触点/比较可以直接插进条件链;其余都挂在梯级右侧。</summary>
        public bool IsLogic
        {
            get { return IsContact || IsCompare; }
        }
    }

    /// <summary>软件内置的梯形图模块库(全部模块,按类分组)。</summary>
    internal static class LadderModuleCatalog
    {
        private static readonly List<LadderModule> All = new List<LadderModule>
        {
            new LadderModule { Key = "no", Name = "常开触点", Category = "触点", Kind = "contact", Hint = "条件为 TRUE 时导通" },
            new LadderModule { Key = "nc", Name = "常闭触点", Category = "触点", Kind = "contact", Hint = "条件为 FALSE 时导通" },
            new LadderModule { Key = "compare", Name = "比较触点", Category = "触点", Kind = "compare", Hint = "比较两个数值后给出 TRUE/FALSE" },

            new LadderModule { Key = "coil", Name = "线圈", Category = "线圈", Kind = "action", Action = "coil", Hint = "条件成立时输出为 TRUE" },
            new LadderModule { Key = "set", Name = "置位线圈", Category = "线圈", Kind = "action", Action = "set", Hint = "条件成立一次就保持 TRUE,需要复位" },
            new LadderModule { Key = "reset", Name = "复位线圈", Category = "线圈", Kind = "action", Action = "reset", Hint = "条件成立时把输出清成 FALSE" },

            new LadderModule { Key = "ton", Name = "TON 接通延时", Category = "定时器", Kind = "action", Action = "ton", Hint = "IN 持续接通 PT 后 Q 才为 TRUE" },
            new LadderModule { Key = "tof", Name = "TOF 断开延时", Category = "定时器", Kind = "action", Action = "tof", Hint = "IN 断开后继续保持 PT 时间" },
            new LadderModule { Key = "tp", Name = "TP 脉冲", Category = "定时器", Kind = "action", Action = "tp", Hint = "IN 上升沿输出一个 PT 宽的脉冲" },
            new LadderModule { Key = "tonr", Name = "TONR 保持型", Category = "定时器", Kind = "action", Action = "tonr", Hint = "累计接通时间,复位后清零" },

            new LadderModule { Key = "ctu", Name = "CTU 加计数", Category = "计数器", Kind = "action", Action = "ctu", Hint = "每个上升沿加 1,到 PV 置位" },
            new LadderModule { Key = "ctd", Name = "CTD 减计数", Category = "计数器", Kind = "action", Action = "ctd", Hint = "每个上升沿减 1,到 0 置位" },
            new LadderModule { Key = "ctud", Name = "CTUD 加减计数", Category = "计数器", Kind = "action", Action = "ctud", Hint = "同时有加、减、装载条件" },

            new LadderModule { Key = "rtrig", Name = "R_TRIG 上升沿", Category = "边沿", Kind = "action", Action = "rtrig", Hint = "检测到 FALSE→TRUE 时输出一个扫描周期" },
            new LadderModule { Key = "ftrig", Name = "F_TRIG 下降沿", Category = "边沿", Kind = "action", Action = "ftrig", Hint = "检测到 TRUE→FALSE 时输出一个扫描周期" },

            new LadderModule { Key = "move", Name = "MOVE 传送", Category = "数据", Kind = "action", Action = "move", Hint = "把 IN1 的值写到 OUT" },
            new LadderModule { Key = "add", Name = "ADD 加", Category = "数据", Kind = "action", Action = "add", Hint = "OUT = IN1 + IN2" },
            new LadderModule { Key = "sub", Name = "SUB 减", Category = "数据", Kind = "action", Action = "sub", Hint = "OUT = IN1 - IN2" },
            new LadderModule { Key = "mul", Name = "MUL 乘", Category = "数据", Kind = "action", Action = "mul", Hint = "OUT = IN1 × IN2" },
            new LadderModule { Key = "div", Name = "DIV 除", Category = "数据", Kind = "action", Action = "div", Hint = "OUT = IN1 ÷ IN2" },

            new LadderModule { Key = "norm", Name = "NORM 标准化", Category = "转换", Kind = "action", Action = "norm", Hint = "把 MIN~MAX 折算成 0~1" },
            new LadderModule { Key = "scale", Name = "SCALE 缩放", Category = "转换", Kind = "action", Action = "scale", Hint = "把 0~1 折算成 MIN~MAX" },
            new LadderModule { Key = "limit", Name = "LIMIT 限幅", Category = "转换", Kind = "action", Action = "limit", Hint = "把 OUT 夹在 MIN~MAX 之间" },
            new LadderModule { Key = "conv", Name = "CONV 类型转换", Category = "转换", Kind = "action", Action = "conv", Hint = "把 IN1 转成指定类型写入 OUT" },
            new LadderModule { Key = "round", Name = "ROUND 四舍五入", Category = "转换", Kind = "action", Action = "round", Hint = "浮点取整写入整型输出" },
            new LadderModule { Key = "trunc", Name = "TRUNC 截断取整", Category = "转换", Kind = "action", Action = "trunc", Hint = "丢掉小数部分写入整型输出" },

            new LadderModule { Key = "and", Name = "AND 按位与", Category = "位运算", Kind = "action", Action = "and", Hint = "OUT = IN1 AND IN2" },
            new LadderModule { Key = "or", Name = "OR 按位或", Category = "位运算", Kind = "action", Action = "or", Hint = "OUT = IN1 OR IN2" },
            new LadderModule { Key = "xor", Name = "XOR 按位异或", Category = "位运算", Kind = "action", Action = "xor", Hint = "OUT = IN1 XOR IN2" },
            new LadderModule { Key = "not", Name = "NOT 取反", Category = "位运算", Kind = "action", Action = "not", Hint = "OUT = NOT IN1" },
            new LadderModule { Key = "shl", Name = "SHL 左移", Category = "位运算", Kind = "action", Action = "shl", Hint = "按 IN2 位左移" },
            new LadderModule { Key = "shr", Name = "SHR 右移", Category = "位运算", Kind = "action", Action = "shr", Hint = "按 IN2 位右移" },
            new LadderModule { Key = "rol", Name = "ROL 循环左移", Category = "位运算", Kind = "action", Action = "rol", Hint = "按 IN2 位循环左移" },
            new LadderModule { Key = "ror", Name = "ROR 循环右移", Category = "位运算", Kind = "action", Action = "ror", Hint = "按 IN2 位循环右移" }
        };

        private static readonly Dictionary<string, LadderModule> ByKey = BuildIndex();

        private static Dictionary<string, LadderModule> BuildIndex()
        {
            Dictionary<string, LadderModule> map = new Dictionary<string, LadderModule>(StringComparer.OrdinalIgnoreCase);
            foreach (LadderModule module in All)
            {
                map[module.Key] = module;
            }

            return map;
        }

        public static IList<LadderModule> Modules
        {
            get { return All; }
        }

        public static LadderModule Find(string key)
        {
            LadderModule module;
            return key != null && ByKey.TryGetValue(key, out module) ? module : null;
        }

        /// <summary>按分类分组,顺序与模块库一致。</summary>
        public static List<KeyValuePair<string, List<LadderModule>>> Grouped()
        {
            List<KeyValuePair<string, List<LadderModule>>> groups = new List<KeyValuePair<string, List<LadderModule>>>();
            foreach (LadderModule module in All)
            {
                if (groups.Count == 0 || groups[groups.Count - 1].Key != module.Category)
                {
                    groups.Add(new KeyValuePair<string, List<LadderModule>>(module.Category, new List<LadderModule>()));
                }

                groups[groups.Count - 1].Value.Add(module);
            }

            return groups;
        }
    }

    /// <summary>手动编辑梯形图时的结构性操作,统一在这里改 LadderLogic 树。</summary>
    internal static class LadderEditing
    {
        public static LadderProgram CreateBlank(string title)
        {
            LadderProgram program = new LadderProgram
            {
                Title = string.IsNullOrWhiteSpace(title) ? "手动梯形图" : title,
                Description = "手动编写的梯形图"
            };
            return program;
        }

        /// <summary>把梯级的条件链统一成 series 列表;空链就新建。</summary>
        public static List<LadderLogic> EnsureSeries(LadderRung rung)
        {
            if (rung == null)
            {
                return new List<LadderLogic>();
            }

            LadderLogic logic = rung.Logic;
            if (logic != null && string.Equals(logic.Type, "series", StringComparison.OrdinalIgnoreCase))
            {
                return logic.Items;
            }

            LadderLogic series = new LadderLogic { Type = "series" };
            if (logic != null)
            {
                series.Items.Add(logic);
            }

            rung.Logic = series;
            return series.Items;
        }

        /// <summary>条件链在界面上可以安全移除到空,这时把 Logic 置空(整级直通)。</summary>
        public static void NormalizeLogic(LadderRung rung)
        {
            NormalizeTree(rung);
        }

        /// <summary>
        /// 整棵条件树规整:丢掉清空的分组、把只剩一条支路的并联组收掉,
        /// 相当于博途里删掉元素后导线自动闭合。
        /// </summary>
        public static void NormalizeTree(LadderRung rung)
        {
            if (rung == null)
            {
                return;
            }

            rung.Logic = NormalizeNode(rung.Logic);
        }

        private static LadderLogic NormalizeNode(LadderLogic node)
        {
            if (node == null)
            {
                return null;
            }

            string type = (node.Type ?? "contact").ToLowerInvariant();
            if (type != "series" && type != "parallel")
            {
                return node;
            }

            List<LadderLogic> source = new List<LadderLogic>(node.Items);
            node.Items.Clear();
            foreach (LadderLogic item in source)
            {
                LadderLogic child = NormalizeNode(item);
                if (child != null)
                {
                    node.Items.Add(child);
                }
            }

            if (type == "series")
            {
                FlattenSeries(node);
            }

            if (node.Items.Count == 0)
            {
                return null;
            }

            if (type == "parallel" && node.Items.Count == 1)
            {
                // 并联组只剩一条支路:退化成串联,导线自动接回去
                return node.Items[0];
            }

            return node;
        }

        /// <summary>串联套串联没有意义,并到同一层,免得反复编辑后层数越积越多。</summary>
        private static void FlattenSeries(LadderLogic node)
        {
            for (int i = 0; i < node.Items.Count; i++)
            {
                LadderLogic child = node.Items[i];
                if (child == null || !string.Equals(child.Type, "series", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                node.Items.RemoveAt(i);
                node.Items.InsertRange(i, child.Items);
                i--;
            }
        }

        public static bool IsParallel(LadderLogic logic)
        {
            return logic != null && string.Equals(logic.Type, "parallel", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>并联支路统一包成串联,这样支路里也能继续前后插入元素。</summary>
        public static LadderLogic AsBranch(LadderLogic logic)
        {
            if (logic == null)
            {
                return null;
            }

            if (string.Equals(logic.Type, "series", StringComparison.OrdinalIgnoreCase))
            {
                return logic;
            }

            LadderLogic series = new LadderLogic { Type = "series" };
            series.Items.Add(logic);
            return series;
        }

        /// <summary>在整棵条件树里定位某个元素所在的列表和下标。</summary>
        public static bool Locate(LadderLogic root, LadderLogic target, out List<LadderLogic> items, out int index)
        {
            items = null;
            index = -1;
            return root != null && target != null && LocateIn(root, target, out items, out index);
        }

        private static bool LocateIn(LadderLogic node, LadderLogic target, out List<LadderLogic> items, out int index)
        {
            items = null;
            index = -1;
            string type = (node.Type ?? "contact").ToLowerInvariant();
            if (type != "series" && type != "parallel")
            {
                return false;
            }

            for (int i = 0; i < node.Items.Count; i++)
            {
                if (ReferenceEquals(node.Items[i], target))
                {
                    items = node.Items;
                    index = i;
                    return true;
                }

                if (LocateIn(node.Items[i], target, out items, out index))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 在某个元素的上方/下方插一条并联支路,对应博途右键的「在上方/在下方插入输入」。
        /// </summary>
        public static bool InsertParallelAround(LadderRung rung, LadderLogic target, LadderLogic item, bool above)
        {
            if (rung == null || target == null || item == null)
            {
                return false;
            }

            List<LadderLogic> items;
            int index;
            if (!Locate(rung.Logic, target, out items, out index) || index < 0 || index >= items.Count)
            {
                return false;
            }

            LadderLogic current = items[index];
            if (IsParallel(current))
            {
                if (above)
                {
                    current.Items.Insert(0, AsBranch(item));
                }
                else
                {
                    current.Items.Add(AsBranch(item));
                }

                return true;
            }

            LadderLogic parallel = new LadderLogic { Type = "parallel" };
            if (above)
            {
                parallel.Items.Add(AsBranch(item));
                parallel.Items.Add(AsBranch(current));
            }
            else
            {
                parallel.Items.Add(AsBranch(current));
                parallel.Items.Add(AsBranch(item));
            }

            items[index] = parallel;
            return true;
        }

        /// <summary>在条件链的指定位置插入一个触点/比较/并联组。</summary>
        public static void InsertLogic(List<LadderLogic> items, int index, LadderLogic item)
        {
            if (items == null || item == null)
            {
                return;
            }

            int at = index < 0 || index > items.Count ? items.Count : index;
            items.Insert(at, item);
        }

        /// <summary>
        /// 给条件链里的第 index 个元素挂一条并联支路(与它并联的另一个条件)。
        /// 已经是 parallel 的元素直接追加一行。
        /// </summary>
        public static void AddParallel(List<LadderLogic> items, int index, LadderLogic alternate)
        {
            if (items == null || alternate == null || index < 0 || index >= items.Count)
            {
                return;
            }

            LadderLogic current = items[index];
            if (IsParallel(current))
            {
                current.Items.Add(AsBranch(alternate));
                return;
            }

            LadderLogic parallel = new LadderLogic { Type = "parallel" };
            parallel.Items.Add(AsBranch(current));
            parallel.Items.Add(AsBranch(alternate));
            items[index] = parallel;
        }

        /// <summary>从条件链里摘掉一个元素;空掉的分组由 NormalizeTree 收尾。</summary>
        public static void RemoveLogic(List<LadderLogic> items, int index)
        {
            if (items == null || index < 0 || index >= items.Count)
            {
                return;
            }

            items.RemoveAt(index);
        }

        public static void MoveLogic(List<LadderLogic> items, int index, int delta)
        {
            if (items == null || index < 0 || index >= items.Count)
            {
                return;
            }

            int target = index + delta;
            if (target < 0 || target >= items.Count)
            {
                return;
            }

            LadderLogic item = items[index];
            items.RemoveAt(index);
            items.Insert(target, item);
        }

        /// <summary>新建一级:默认给一个线圈动作,条件链留空(拖触点进去再补)。</summary>
        public static LadderRung CreateRung(string action)
        {
            return new LadderRung
            {
                Comment = string.Empty,
                Action = string.IsNullOrWhiteSpace(action) ? "coil" : action,
                Logic = null
            };
        }

        /// <summary>变量表里第一个布尔变量,用作新触点的默认变量。</summary>
        public static string FirstBoolTag(LadderProgram program)
        {
            if (program == null)
            {
                return string.Empty;
            }

            foreach (LadderTag tag in program.Tags)
            {
                if (tag.IsBool && !string.IsNullOrWhiteSpace(tag.Name))
                {
                    return tag.Name;
                }
            }

            return string.Empty;
        }

        /// <summary>变量表里第一个数值/时间变量,用作比较和运算的默认操作数。</summary>
        public static string FirstValueTag(LadderProgram program)
        {
            if (program == null)
            {
                return string.Empty;
            }

            foreach (LadderTag tag in program.Tags)
            {
                if (!tag.IsBool && !string.IsNullOrWhiteSpace(tag.Name))
                {
                    return tag.Name;
                }
            }

            return "0";
        }

        public static bool HasAction(LadderRung rung)
        {
            return rung != null && !string.IsNullOrWhiteSpace(rung.Action);
        }
    }
}

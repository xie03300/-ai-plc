using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace TiaOpennessController.Ui
{
    /// <summary>AI 生成的一张梯形图:变量表 + 若干梯级。</summary>
    internal sealed class LadderProgram
    {
        /// <summary>演练/转 SCL 已实现的动作;不在列表里的动作只显示、不参与仿真。</summary>
        private static readonly HashSet<string> SupportedActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "coil", "set", "reset", "ton", "tof", "tp", "tonr", "ctu", "ctd", "ctud",
            "rtrig", "ftrig", "move", "add", "sub", "mul", "div", "norm", "scale",
            "limit", "conv", "round", "trunc", "shl", "shr", "rol", "ror",
            "and", "or", "xor", "not"
        };

        /// <summary>需要 EN 条件、以值运算为主的指令。</summary>
        private static readonly HashSet<string> ValueActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "move", "add", "sub", "mul", "div", "norm", "scale", "limit",
            "conv", "round", "trunc", "shl", "shr", "rol", "ror", "and", "or", "xor", "not"
        };

        /// <summary>需要实例(定时器/计数器/边沿)的动作。</summary>
        private static readonly HashSet<string> InstanceActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ton", "tof", "tp", "tonr", "ctu", "ctd", "ctud", "rtrig", "ftrig"
        };

        public static bool IsSupportedAction(string action)
        {
            return action != null && SupportedActions.Contains(action.Trim());
        }

        public static bool IsValueAction(string action)
        {
            return action != null && ValueActions.Contains(action.Trim());
        }

        public static bool IsInstanceAction(string action)
        {
            return action != null && InstanceActions.Contains(action.Trim());
        }

        /// <summary>列出这张图里演练不支持的动作(去重,保持出现顺序)。</summary>
        public static List<string> UnsupportedActions(LadderProgram program)
        {
            List<string> result = new List<string>();
            if (program == null)
            {
                return result;
            }

            foreach (LadderRung rung in program.Rungs)
            {
                string action = (rung.Action ?? "coil").Trim();
                if (IsSupportedAction(action))
                {
                    continue;
                }

                string text = action.Length == 0 ? "(空动作)" : action;
                if (!result.Contains(text))
                {
                    result.Add(text);
                }
            }

            return result;
        }

        public string Title { get; set; } = "梯形图";
        public string Description { get; set; } = string.Empty;

        /// <summary>AI 给出的设计思路解说,按自然段分行,显示在梯形图下方的「思路解说」里。</summary>
        public string Explanation { get; set; } = string.Empty;
        public List<LadderTag> Tags { get; private set; } = new List<LadderTag>();
        public List<LadderRung> Rungs { get; private set; } = new List<LadderRung>();

        /// <summary>有定时器/计数器实例时,SCL 必须生成 FB(实例要放在静态 VAR 区)。</summary>
        public bool HasInstances
        {
            get
            {
                foreach (LadderRung rung in Rungs)
                {
                    string action = (rung.Action ?? string.Empty).ToLowerInvariant();
                    if (IsInstanceAction(action))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>把 AI 返回的 JSON 解析成梯形图。字段缺失时尽量容错,不要因为一个空字段整张图打不开。</summary>
        /// <param name="allowIncomplete">手动编辑的工程文件用 true:允许空梯级和空条件链。</param>
        public static LadderProgram Parse(string json, bool allowIncomplete = false)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidOperationException("AI 没有返回梯形图内容。");
            }

            string text = json.Trim();
            if (text.StartsWith("```", StringComparison.Ordinal))
            {
                int firstLine = text.IndexOf('\n');
                int lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
                text = firstLine < 0 || lastFence <= firstLine
                    ? text
                    : text.Substring(firstLine + 1, lastFence - firstLine - 1);
            }

            Dictionary<string, object> root;
            try
            {
                root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(text);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "AI 返回的梯形图不是合法 JSON,无法解析。原始返回:\n" + text, ex);
            }

            LadderProgram program = new LadderProgram
            {
                Title = GetString(root, "title", "梯形图"),
                Description = GetString(root, "description", string.Empty),
                Explanation = GetString(root, "explanation", string.Empty)
            };

            foreach (object tagObj in GetList(root, "tags"))
            {
                if (tagObj is Dictionary<string, object> tag)
                {
                    program.Tags.Add(new LadderTag
                    {
                        Name = GetString(tag, "name", string.Empty),
                        Address = GetString(tag, "address", string.Empty),
                        Type = GetString(tag, "type", "Bool"),
                        Comment = GetString(tag, "comment", string.Empty),
                        Init = GetDouble(tag, "init", 0)
                    });
                }
            }

            foreach (object rungObj in GetList(root, "rungs"))
            {
                if (!(rungObj is Dictionary<string, object> rung))
                {
                    continue;
                }

                string action = GetString(rung, "action", "coil");
                LadderLogic logic = ParseLogic(GetDict(rung, "logic"));
                if (!allowIncomplete && logic == null && !IsValueAction(action) && IsSupportedAction(action))
                {
                    // 支持的指令缺 logic 视为无效梯级;任何动作留空都保留,方便界面提示"仅显示、不参与仿真"。
                    // 手动编辑保存的工程允许空条件链(只有线圈),这时不要丢掉这一级。
                    continue;
                }

                program.Rungs.Add(new LadderRung
                {
                    Comment = GetString(rung, "comment", string.Empty),
                    Out = GetString(rung, "out", string.Empty),
                    Action = action,
                    Instance = GetString(rung, "instance", string.Empty),
                    Preset = GetString(rung, "preset", string.Empty),
                    CvOut = GetString(rung, "cv", string.Empty),
                    In1 = GetString(rung, "in1", string.Empty),
                    In2 = GetString(rung, "in2", string.Empty),
                    Min = GetString(rung, "min", string.Empty),
                    Max = GetString(rung, "max", string.Empty),
                    Out2 = GetString(rung, "qd", string.Empty),
                    ConvType = GetString(rung, "type", string.Empty),
                    DownLogic = ParseLogic(GetDict(rung, "cd")),
                    LoadLogic = ParseLogic(GetDict(rung, "ld")),
                    Logic = logic,
                    ResetLogic = ParseLogic(GetDict(rung, "reset"))
                });
            }

            if (program.Rungs.Count == 0 && !allowIncomplete)
            {
                throw new InvalidOperationException("AI 返回的梯形图里没有任何梯级(rungs)。原始返回:\n" + text);
            }

            AssignDefaultInstances(program);
            return program;
        }

        /// <summary>AI 漏写实例名时自动补 T1/C1...,保证同一张图里的实例不重名。</summary>
        private static void AssignDefaultInstances(LadderProgram program)
        {
            int timerCount = 0;
            int counterCount = 0;
            int edgeCount = 0;
            foreach (LadderRung rung in program.Rungs)
            {
                string action = (rung.Action ?? string.Empty).ToLowerInvariant();
                string instance = (rung.Instance ?? string.Empty).Replace("\"", string.Empty).Trim();
                if (action == "ton" || action == "tof" || action == "tp" || action == "tonr")
                {
                    rung.Instance = instance.Length == 0 ? "T" + (++timerCount) : instance;
                }
                else if (action == "ctu" || action == "ctd" || action == "ctud")
                {
                    rung.Instance = instance.Length == 0 ? "C" + (++counterCount) : instance;
                }
                else if (action == "rtrig" || action == "ftrig")
                {
                    rung.Instance = instance.Length == 0 ? "E" + (++edgeCount) : instance;
                }
                else
                {
                    rung.Instance = instance;
                }
            }
        }

        /// <summary>把当前梯形图序列化成 AI 用的同一套 JSON,手动编辑后仍然能走「按建议修改」等链路。</summary>
        public string ToJson()
        {
            Dictionary<string, object> root = new Dictionary<string, object>
            {
                { "title", Title },
                { "description", Description },
                { "explanation", Explanation }
            };

            List<object> tags = new List<object>();
            foreach (LadderTag tag in Tags)
            {
                tags.Add(new Dictionary<string, object>
                {
                    { "name", tag.Name ?? string.Empty },
                    { "address", tag.Address ?? string.Empty },
                    { "type", tag.Type ?? "Bool" },
                    { "comment", tag.Comment ?? string.Empty },
                    { "init", tag.Init }
                });
            }

            root["tags"] = tags.ToArray();

            List<object> rungs = new List<object>();
            foreach (LadderRung rung in Rungs)
            {
                Dictionary<string, object> item = new Dictionary<string, object>
                {
                    { "comment", rung.Comment ?? string.Empty },
                    { "out", rung.Out ?? string.Empty },
                    { "action", string.IsNullOrWhiteSpace(rung.Action) ? "coil" : rung.Action },
                    { "instance", rung.Instance ?? string.Empty },
                    { "preset", rung.Preset ?? string.Empty },
                    { "cv", rung.CvOut ?? string.Empty },
                    { "in1", rung.In1 ?? string.Empty },
                    { "in2", rung.In2 ?? string.Empty },
                    { "min", rung.Min ?? string.Empty },
                    { "max", rung.Max ?? string.Empty },
                    { "qd", rung.Out2 ?? string.Empty },
                    { "type", rung.ConvType ?? string.Empty }
                };

                Dictionary<string, object> logic = LogicToDictionary(rung.Logic);
                if (logic != null)
                {
                    item["logic"] = logic;
                }

                Dictionary<string, object> down = LogicToDictionary(rung.DownLogic);
                if (down != null)
                {
                    item["cd"] = down;
                }

                Dictionary<string, object> load = LogicToDictionary(rung.LoadLogic);
                if (load != null)
                {
                    item["ld"] = load;
                }

                Dictionary<string, object> reset = LogicToDictionary(rung.ResetLogic);
                if (reset != null)
                {
                    item["reset"] = reset;
                }

                rungs.Add(item);
            }

            root["rungs"] = rungs.ToArray();
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(root);
        }

        private static Dictionary<string, object> LogicToDictionary(LadderLogic logic)
        {
            if (logic == null)
            {
                return null;
            }

            string type = (logic.Type ?? "contact").ToLowerInvariant();
            if ((type == "series" || type == "parallel") && logic.Items.Count > 0)
            {
                List<object> items = new List<object>();
                foreach (LadderLogic child in logic.Items)
                {
                    Dictionary<string, object> item = LogicToDictionary(child);
                    if (item != null)
                    {
                        items.Add(item);
                    }
                }

                if (items.Count == 0)
                {
                    return null;
                }

                return new Dictionary<string, object>
                {
                    { "type", type },
                    { "items", items.ToArray() }
                };
            }

            if (type == "compare")
            {
                return new Dictionary<string, object>
                {
                    { "type", "compare" },
                    { "left", logic.Left ?? "0" },
                    { "op", logic.Op ?? ">=" },
                    { "right", logic.Right ?? "0" }
                };
            }

            return new Dictionary<string, object>
            {
                { "type", "contact" },
                { "tag", logic.Tag ?? string.Empty },
                { "nc", logic.Nc }
            };
        }

        /// <summary>
        /// 转成可直接导入的 SCL。只有触点和线圈时生成 FC;
        /// 有定时器/计数器时生成 FB,因为实例必须放在静态 VAR 区。
        /// 梯形图本身不能通过 Openness 直接写进博途,所以同一套逻辑转 SCL 再走原来的导入/编译链路。
        /// </summary>
        public string ToScl()
        {
            bool useFb = HasInstances;
            StringBuilder builder = new StringBuilder();
            if (useFb)
            {
                builder.AppendLine("FUNCTION_BLOCK \"FB_Ladder\"");
                builder.AppendLine("{ S7_Optimized_Access := 'TRUE' }");
                builder.AppendLine("VERSION : 0.1");
                builder.AppendLine("VAR");
                foreach (LadderRung rung in Rungs)
                {
                    string type = InstanceType(rung);
                    if (type != null)
                    {
                        builder.AppendLine("    " + InstanceName(rung) + " : " + type + ";");
                    }
                }

                builder.AppendLine("END_VAR");
                builder.AppendLine("BEGIN");
            }
            else
            {
                builder.AppendLine("FUNCTION \"FC_Ladder\" : Void");
                builder.AppendLine("{ S7_Optimized_Access := 'TRUE' }");
                builder.AppendLine("VERSION : 0.1");
                builder.AppendLine("BEGIN");
            }

            foreach (LadderRung rung in Rungs)
            {
                EmitRung(builder, rung);
            }

            builder.AppendLine(useFb ? "END_FUNCTION_BLOCK" : "END_FUNCTION");
            return builder.ToString();
        }

        private void EmitRung(StringBuilder builder, LadderRung rung)
        {
            string action = (rung.Action ?? "coil").ToLowerInvariant();
            string condition = ToSclLogic(rung.Logic);

            if (!IsSupportedAction(action))
            {
                // 不支持的动作不参与 SCL 生成,避免把未知指令错误地当成线圈输出。
                builder.AppendLine("    // 未支持的指令 " + (rung.Action ?? string.Empty) + ",已跳过");
                return;
            }

            if (action == "ton" || action == "tof" || action == "tp" || action == "tonr")
            {
                builder.AppendLine("    #" + InstanceName(rung) + "(IN := " + condition +
                    ", PT := " + PresetScl(rung, true) +
                    (action == "tonr" ? ", R := " + LogicScl(rung.ResetLogic) : string.Empty) + ");");
                if (!string.IsNullOrWhiteSpace(rung.Out))
                {
                    builder.AppendLine("    \"" + rung.Out + "\" := #" + InstanceName(rung) + ".Q;");
                }

                return;
            }

            if (action == "ctu")
            {
                string reset = rung.ResetLogic == null ? "FALSE" : ToSclLogic(rung.ResetLogic);
                builder.AppendLine("    #" + InstanceName(rung) + "(CU := " + condition +
                    ", R := " + reset + ", PV := " + PresetScl(rung, false) + ");");
                if (!string.IsNullOrWhiteSpace(rung.Out))
                {
                    builder.AppendLine("    \"" + rung.Out + "\" := #" + InstanceName(rung) + ".Q;");
                }
                if (!string.IsNullOrWhiteSpace(rung.CvOut))
                {
                    builder.AppendLine("    \"" + rung.CvOut + "\" := #" + InstanceName(rung) + ".CV;");
                }

                return;
            }

            if (action == "ctd")
            {
                builder.AppendLine("    #" + InstanceName(rung) + "(CD := " + condition +
                    ", LD := " + LogicScl(rung.LoadLogic) + ", PV := " + PresetScl(rung, false) + ");");
                if (!string.IsNullOrWhiteSpace(rung.Out))
                {
                    builder.AppendLine("    \"" + rung.Out + "\" := #" + InstanceName(rung) + ".Q;");
                }
                if (!string.IsNullOrWhiteSpace(rung.CvOut))
                {
                    builder.AppendLine("    \"" + rung.CvOut + "\" := #" + InstanceName(rung) + ".CV;");
                }

                return;
            }

            if (action == "ctud")
            {
                builder.AppendLine("    #" + InstanceName(rung) + "(CU := " + condition +
                    ", CD := " + LogicScl(rung.DownLogic) + ", R := " + LogicScl(rung.ResetLogic) +
                    ", LD := " + LogicScl(rung.LoadLogic) + ", PV := " + PresetScl(rung, false) + ");");
                if (!string.IsNullOrWhiteSpace(rung.Out))
                {
                    builder.AppendLine("    \"" + rung.Out + "\" := #" + InstanceName(rung) + ".QU;");
                }
                if (!string.IsNullOrWhiteSpace(rung.Out2))
                {
                    builder.AppendLine("    \"" + rung.Out2 + "\" := #" + InstanceName(rung) + ".QD;");
                }
                if (!string.IsNullOrWhiteSpace(rung.CvOut))
                {
                    builder.AppendLine("    \"" + rung.CvOut + "\" := #" + InstanceName(rung) + ".CV;");
                }

                return;
            }

            if (action == "rtrig" || action == "ftrig")
            {
                builder.AppendLine("    #" + InstanceName(rung) + "(CLK := " + condition + ");");
                if (!string.IsNullOrWhiteSpace(rung.Out))
                {
                    builder.AppendLine("    \"" + rung.Out + "\" := #" + InstanceName(rung) + ".Q;");
                }

                return;
            }

            if (IsValueAction(action))
            {
                EmitValueRung(builder, rung, action);
                return;
            }

            if (string.IsNullOrWhiteSpace(rung.Out))
            {
                return;
            }

            string tag = "\"" + rung.Out + "\"";
            if (action == "set")
            {
                builder.AppendLine("    IF " + condition + " THEN " + tag + " := TRUE; END_IF;");
            }
            else if (action == "reset")
            {
                builder.AppendLine("    IF " + condition + " THEN " + tag + " := FALSE; END_IF;");
            }
            else
            {
                builder.AppendLine("    " + tag + " := " + condition + ";");
            }
        }

        /// <summary>值运算指令:EN 为空表示无条件执行,否则包一层 IF。</summary>
        private void EmitValueRung(StringBuilder builder, LadderRung rung, string action)
        {
            if (string.IsNullOrWhiteSpace(rung.Out))
            {
                return;
            }

            string expression = ValueExpression(rung, action);
            if (expression == null)
            {
                return;
            }

            string statement = "\"" + rung.Out.Replace("\"", string.Empty) + "\" := " + expression + ";";
            if (rung.Logic == null)
            {
                builder.AppendLine("    " + statement);
            }
            else
            {
                builder.AppendLine("    IF " + ToSclLogic(rung.Logic) + " THEN " + statement + " END_IF;");
            }
        }

        private string ValueExpression(LadderRung rung, string action)
        {
            string in1 = OperandScl(rung.In1);
            string in2 = OperandScl(rung.In2);
            switch (action)
            {
                case "move": return in1;
                case "add": return in1 + " + " + in2;
                case "sub": return in1 + " - " + in2;
                case "mul": return in1 + " * " + in2;
                case "div": return in1 + " / " + in2;
                case "norm":
                    return "NORM_X(MIN := " + OperandScl(rung.Min) + ", VALUE := " + in1 +
                        ", MAX := " + OperandScl(rung.Max) + ")";
                case "scale":
                    return "SCALE_X(MIN := " + OperandScl(rung.Min) + ", VALUE := " + in1 +
                        ", MAX := " + OperandScl(rung.Max) + ")";
                case "limit":
                    return "LIMIT(MN := " + OperandScl(rung.Min) + ", IN := " + in1 +
                        ", MX := " + OperandScl(rung.Max) + ")";
                case "conv": return ConvExpression(rung, in1);
                case "round": return "ROUND(" + in1 + ")";
                case "trunc": return "TRUNC(" + in1 + ")";
                case "shl": return "SHL(IN := " + in1 + ", N := " + OperandScl(rung.Preset) + ")";
                case "shr": return "SHR(IN := " + in1 + ", N := " + OperandScl(rung.Preset) + ")";
                case "rol": return "ROL(IN := " + in1 + ", N := " + OperandScl(rung.Preset) + ")";
                case "ror": return "ROR(IN := " + in1 + ", N := " + OperandScl(rung.Preset) + ")";
                case "and": return in1 + " AND " + in2;
                case "or": return in1 + " OR " + in2;
                case "xor": return in1 + " XOR " + in2;
                case "not": return "NOT " + in1;
                default: return null;
            }
        }

        private string ConvExpression(LadderRung rung, string operand)
        {
            string target = NormalizeType(rung.ConvType);
            LadderTag tag = FindTagByName(rung.In1);
            string source = tag == null
                ? (operand.IndexOf('.') >= 0 ? "Real" : "Int")
                : NormalizeType(tag.Type);
            if (source == target)
            {
                return operand;
            }

            return source.ToUpperInvariant() + "_TO_" + target.ToUpperInvariant() + "(" + operand + ")";
        }

        private LadderTag FindTagByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            foreach (LadderTag tag in Tags)
            {
                if (string.Equals(tag.Name, name.Trim(), StringComparison.Ordinal))
                {
                    return tag;
                }
            }

            return null;
        }

        /// <summary>CONV 只支持 Int/DInt/Real 之间的标准转换函数,其它类型按 Int 处理,避免生成不存在的 SCL 函数名。</summary>
        private static string NormalizeType(string type)
        {
            string text = (type ?? string.Empty).Trim().ToUpperInvariant();
            switch (text)
            {
                case "DINT": return "DInt";
                case "REAL": return "Real";
                default: return "Int";
            }
        }

        private static string LogicScl(LadderLogic logic)
        {
            return logic == null ? "FALSE" : ToSclLogic(logic);
        }

        private static string InstanceType(LadderRung rung)
        {
            switch ((rung.Action ?? string.Empty).ToLowerInvariant())
            {
                case "ton": return "TON_TIME";
                case "tof": return "TOF_TIME";
                case "tp": return "TP_TIME";
                case "tonr": return "TONR_TIME";
                case "ctu": return "CTU_INT";
                case "ctd": return "CTD_INT";
                case "ctud": return "CTUD_INT";
                case "rtrig": return "R_TRIG";
                case "ftrig": return "F_TRIG";
                default: return null;
            }
        }

        private static string InstanceName(LadderRung rung)
        {
            string name = (rung.Instance ?? string.Empty).Replace("\"", string.Empty).Trim();
            return name.Length == 0 ? "T1" : name;
        }

        /// <summary>定时器/计数器的设定值:字面量直接写成 T#3S / 10,变量名按全局变量引用。</summary>
        private static string PresetScl(LadderRung rung, bool timer)
        {
            string preset = (rung.Preset ?? string.Empty).Trim();
            if (timer)
            {
                double ms;
                if (LadderSimulator.TryParseDuration(preset, out ms))
                {
                    return LadderSimulator.FormatTimeLiteral(ms);
                }
            }
            else if (IsNumberLiteral(preset))
            {
                return preset;
            }

            if (preset.Length == 0)
            {
                return timer ? "T#0S" : "0";
            }

            return "\"" + preset.Replace("\"", string.Empty) + "\"";
        }

        private static string ToSclLogic(LadderLogic logic)
        {
            if (logic == null)
            {
                return "FALSE";
            }

            string type = (logic.Type ?? "contact").ToLowerInvariant();
            if (type == "parallel")
            {
                List<string> parts = new List<string>();
                foreach (LadderLogic item in logic.Items)
                {
                    parts.Add(ToSclLogic(item));
                }

                return parts.Count == 0 ? "FALSE" : "(" + string.Join(" OR ", parts.ToArray()) + ")";
            }

            if (type == "series")
            {
                List<string> parts = new List<string>();
                foreach (LadderLogic item in logic.Items)
                {
                    parts.Add(ToSclLogic(item));
                }

                return parts.Count <= 1 ? (parts.Count == 0 ? "TRUE" : parts[0]) : "(" + string.Join(" AND ", parts.ToArray()) + ")";
            }

            if (type == "compare")
            {
                return "(" + OperandScl(logic.Left) + " " + NormalizeOp(logic.Op) + " " + OperandScl(logic.Right) + ")";
            }

            string contact = "\"" + (logic.Tag ?? string.Empty) + "\"";
            return logic.Nc ? "NOT " + contact : contact;
        }

        private static string OperandScl(string operand)
        {
            string text = (operand ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                return "0";
            }

            if (IsNumberLiteral(text) || text.Equals("TRUE", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
            {
                return text.ToUpperInvariant();
            }

            return "\"" + text.Replace("\"", string.Empty) + "\"";
        }

        private static bool IsNumberLiteral(string text)
        {
            double value;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static string NormalizeOp(string op)
        {
            string text = (op ?? ">=").Trim();
            if (text == "＝" || text == "==")
            {
                return "=";
            }
            if (text == "≤")
            {
                return "<=";
            }
            if (text == "≥")
            {
                return ">=";
            }
            if (text == "≠")
            {
                return "<>";
            }

            return text.Length == 0 ? ">=" : text;
        }

        private static LadderLogic ParseLogic(Dictionary<string, object> node)
        {
            if (node == null)
            {
                return null;
            }

            string type = GetString(node, "type", "contact").ToLowerInvariant();
            if (type == "series" || type == "parallel")
            {
                LadderLogic group = new LadderLogic { Type = type };
                foreach (object childObj in GetList(node, "items"))
                {
                    LadderLogic child = childObj is Dictionary<string, object> childDict
                        ? ParseLogic(childDict)
                        : null;
                    if (child != null)
                    {
                        group.Items.Add(child);
                    }
                }

                return group.Items.Count == 0 ? null : group;
            }

            if (type == "compare")
            {
                return new LadderLogic
                {
                    Type = "compare",
                    Left = GetString(node, "left", "0"),
                    Op = NormalizeOp(GetString(node, "op", ">=")),
                    Right = GetString(node, "right", "0")
                };
            }

            return new LadderLogic
            {
                Type = "contact",
                Tag = GetString(node, "tag", string.Empty),
                Nc = GetBool(node, "nc", false)
            };
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> source, string key)
        {
            object value = source != null && source.TryGetValue(key, out value) ? value : null;
            return value as Dictionary<string, object>;
        }

        private static List<object> GetList(Dictionary<string, object> source, string key)
        {
            object value = source != null && source.TryGetValue(key, out value) ? value : null;
            object[] array = value as object[];
            if (array != null)
            {
                return new List<object>(array);
            }

            // JavaScriptSerializer 的数组不一定是 object[],也可能给 ArrayList
            List<object> list = new List<object>();
            System.Collections.IEnumerable sequence = value as System.Collections.IEnumerable;
            if (sequence != null && !(value is string))
            {
                foreach (object item in sequence)
                {
                    list.Add(item);
                }
            }

            return list;
        }

        private static string GetString(Dictionary<string, object> source, string key, string fallback)
        {
            object value = source != null && source.TryGetValue(key, out value) ? value : null;
            return value == null ? fallback : Convert.ToString(value);
        }

        private static bool GetBool(Dictionary<string, object> source, string key, bool fallback)
        {
            object value = source != null && source.TryGetValue(key, out value) ? value : null;
            if (value is bool)
            {
                return (bool)value;
            }

            return value == null ? fallback : Convert.ToBoolean(value);
        }

        private static double GetDouble(Dictionary<string, object> source, string key, double fallback)
        {
            object value = source != null && source.TryGetValue(key, out value) ? value : null;
            if (value == null)
            {
                return fallback;
            }

            double result;
            return double.TryParse(Convert.ToString(value), NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                ? result
                : fallback;
        }
    }

    internal sealed class LadderTag
    {
        public string Name { get; set; }
        public string Address { get; set; }
        public string Type { get; set; }
        public string Comment { get; set; }

        /// <summary>初始值(计数器设定值、数值变量初值)。</summary>
        public double Init { get; set; }

        public bool IsBool
        {
            get { return (Type ?? "Bool").IndexOf("Bool", StringComparison.OrdinalIgnoreCase) >= 0; }
        }

        public bool IsTime
        {
            get { return (Type ?? string.Empty).IndexOf("Time", StringComparison.OrdinalIgnoreCase) >= 0; }
        }

        public bool IsInput
        {
            get
            {
                string address = (Address ?? string.Empty).Trim().ToUpperInvariant();
                return IsBool && (address.StartsWith("I") || address.StartsWith("%I"));
            }
        }
    }

    internal sealed class LadderRung
    {
        public string Comment { get; set; }
        public string Out { get; set; }
        /// <summary>coil / set / reset / ton / tof / tp / tonr / ctu / ctd / ctud / rtrig / ftrig /
        /// move / add / sub / mul / div / norm / scale / limit / conv / round / trunc /
        /// shl / shr / rol / ror / and / or / xor / not</summary>
        public string Action { get; set; }
        public LadderLogic Logic { get; set; }

        /// <summary>值运算的第一操作数(源值),不填表示用 logic 条件。</summary>
        public string In1 { get; set; }

        /// <summary>值运算的第二操作数。</summary>
        public string In2 { get; set; }

        /// <summary>NORM/SCALE/LIMIT 的下限。</summary>
        public string Min { get; set; }

        /// <summary>NORM/SCALE/LIMIT 的上限。</summary>
        public string Max { get; set; }

        /// <summary>CTUD 的 QD 输出变量。</summary>
        public string Out2 { get; set; }

        /// <summary>CONV 的目标类型:Int/DInt/Real/Word/DWord/Byte。</summary>
        public string ConvType { get; set; }

        /// <summary>CTUD 的 CD 条件。</summary>
        public LadderLogic DownLogic { get; set; }

        /// <summary>CTD/CTUD 的 LD 装载条件。</summary>
        public LadderLogic LoadLogic { get; set; }

        /// <summary>定时器/计数器的实例名(如 T1、C1),会声明在 FB 的静态 VAR 区。</summary>
        public string Instance { get; set; }

        /// <summary>定时器 PT(3s / 3000)或计数器 PV(10 / 变量名)。</summary>
        public string Preset { get; set; }

        /// <summary>计数器当前值 CV 输出到的 Int 变量,便于后面用比较指令。</summary>
        public string CvOut { get; set; }

        /// <summary>CTU 的复位条件 R;为空表示不接复位。</summary>
        public LadderLogic ResetLogic { get; set; }
    }

    internal sealed class LadderLogic
    {
        /// <summary>contact / series / parallel / compare</summary>
        public string Type { get; set; }
        public string Tag { get; set; }
        public bool Nc { get; set; }
        public List<LadderLogic> Items { get; private set; } = new List<LadderLogic>();

        /// <summary>比较指令:左操作数、运算符、右操作数。</summary>
        public string Left { get; set; }
        public string Op { get; set; }
        public string Right { get; set; }
    }

    /// <summary>定时器实例的当前状态(演练用)。</summary>
    internal sealed class LadderTimerState
    {
        public string Instance;
        public string Kind;
        public bool In;
        public bool Q;
        public double Pt;
        public double Et;
    }

    /// <summary>计数器实例的当前状态(演练用)。</summary>
    internal sealed class LadderCounterState
    {
        public string Instance;
        public string Kind;
        public double Pv;
        public double Cv;
        public bool Q;
        public bool Qd;
        public bool LastCondition;
        public bool LastDown;
    }

    /// <summary>边沿检测实例的当前状态(演练用)。</summary>
    internal sealed class LadderEdgeState
    {
        public string Instance;
        public string Kind;
        public bool Last;
        public bool Q;
    }

    /// <summary>
    /// 软 PLC 的变量与实例状态:布尔值、数值、TON/TOF/TP、CTU。
    /// 每次 ScanOnce 就是 PLC 的一个扫描周期,定时器按扫描间隔累加。
    /// </summary>
    internal sealed class LadderSimulator
    {
        public const int DefaultScanMs = 100;

        private readonly LadderProgram _program;
        private readonly Dictionary<string, bool> _bools = new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _numbers = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly Dictionary<string, LadderTimerState> _timers = new Dictionary<string, LadderTimerState>(StringComparer.Ordinal);
        private readonly Dictionary<string, LadderCounterState> _counters = new Dictionary<string, LadderCounterState>(StringComparer.Ordinal);
        private readonly Dictionary<string, LadderEdgeState> _edges = new Dictionary<string, LadderEdgeState>(StringComparer.Ordinal);

        public LadderSimulator(LadderProgram program)
        {
            _program = program;
            Reset();
        }

        public int ScanCount { get; private set; }

        public void Reset()
        {
            _bools.Clear();
            _numbers.Clear();
            _timers.Clear();
            _counters.Clear();
            ScanCount = 0;

            if (_program == null)
            {
                return;
            }

            InitializeTags();
            CollectUses();
            InitializeInstances();
        }

        private void InitializeTags()
        {
            foreach (LadderTag tag in _program.Tags)
            {
                if (string.IsNullOrEmpty(tag.Name))
                {
                    continue;
                }

                if (tag.IsBool)
                {
                    _bools[tag.Name] = tag.Init != 0;
                }
                else
                {
                    _numbers[tag.Name] = tag.Init;
                }
            }
        }

        /// <summary>把没写进 tags、但在梯级里实际用到的变量补上初始值。</summary>
        private void CollectUses()
        {
            foreach (LadderRung rung in _program.Rungs)
            {
                CollectLogicUses(rung.Logic);
                CollectLogicUses(rung.ResetLogic);
                CollectLogicUses(rung.DownLogic);
                CollectLogicUses(rung.LoadLogic);
                EnsureNumberUse(rung.Preset);
                EnsureNumberUse(rung.CvOut);
                EnsureNumberUse(rung.In1);
                EnsureNumberUse(rung.In2);
                EnsureNumberUse(rung.Min);
                EnsureNumberUse(rung.Max);
                EnsureNumberUse(rung.Out2);
            }
        }

        private void CollectLogicUses(LadderLogic logic)
        {
            if (logic == null)
            {
                return;
            }

            string type = (logic.Type ?? "contact").ToLowerInvariant();
            if (type == "series" || type == "parallel")
            {
                foreach (LadderLogic item in logic.Items)
                {
                    CollectLogicUses(item);
                }

                return;
            }

            if (type == "compare")
            {
                EnsureNumberUse(logic.Left);
                EnsureNumberUse(logic.Right);
                return;
            }

            if (!string.IsNullOrEmpty(logic.Tag) && !_bools.ContainsKey(logic.Tag) && !_numbers.ContainsKey(logic.Tag))
            {
                _bools[logic.Tag] = false;
            }
        }

        private void EnsureNumberUse(string name)
        {
            string text = (name ?? string.Empty).Trim();
            if (text.Length == 0 || IsLiteral(text) || _numbers.ContainsKey(text))
            {
                return;
            }

            if (!_bools.ContainsKey(text))
            {
                _numbers[text] = 0;
            }
        }

        private void InitializeInstances()
        {
            foreach (LadderRung rung in _program.Rungs)
            {
                string action = (rung.Action ?? string.Empty).ToLowerInvariant();
                string instance = InstanceOf(rung);
                if (action == "ton" || action == "tof" || action == "tp" || action == "tonr")
                {
                    LadderTimerState timer = new LadderTimerState
                    {
                        Instance = instance,
                        Kind = action.ToUpperInvariant(),
                        Pt = ResolvePreset(rung)
                    };
                    _timers[instance] = timer;
                    SetBoolIfPresent(rung.Out, false);
                }
                else if (action == "ctu" || action == "ctd" || action == "ctud")
                {
                    LadderCounterState counter = new LadderCounterState
                    {
                        Instance = instance,
                        Kind = action.ToUpperInvariant(),
                        Pv = ResolvePreset(rung)
                    };
                    _counters[instance] = counter;
                    SetBoolIfPresent(rung.Out, false);
                    SetBoolIfPresent(rung.Out2, false);
                }
                else if (action == "rtrig" || action == "ftrig")
                {
                    _edges[instance] = new LadderEdgeState
                    {
                        Instance = instance,
                        Kind = action.ToUpperInvariant()
                    };
                    SetBoolIfPresent(rung.Out, false);
                }
            }
        }

        public bool GetBool(string name)
        {
            bool value;
            return name != null && _bools.TryGetValue(name, out value) && value;
        }

        public double GetNumber(string name)
        {
            if (name == null)
            {
                return 0;
            }

            double number;
            if (_numbers.TryGetValue(name, out number))
            {
                return number;
            }

            bool flag;
            if (_bools.TryGetValue(name, out flag))
            {
                return flag ? 1 : 0;
            }

            return 0;
        }

        public void SetBool(string name, bool value)
        {
            if (!string.IsNullOrEmpty(name))
            {
                _bools[name] = value;
            }
        }

        public void SetNumber(string name, double value)
        {
            if (!string.IsNullOrEmpty(name))
            {
                _numbers[name] = value;
            }
        }

        public string KindOf(string name)
        {
            LadderTag tag = FindTag(name);
            if (tag != null)
            {
                return tag.IsBool ? "Bool" : (tag.IsTime ? "Time" : "Int");
            }

            if (_numbers.ContainsKey(name ?? string.Empty))
            {
                return "Int";
            }

            return "Bool";
        }

        public LadderTag FindTag(string name)
        {
            if (_program == null || name == null)
            {
                return null;
            }

            foreach (LadderTag tag in _program.Tags)
            {
                if (string.Equals(tag.Name, name, StringComparison.Ordinal))
                {
                    return tag;
                }
            }

            return null;
        }

        public LadderTimerState Timer(string instance)
        {
            LadderTimerState state;
            return instance != null && _timers.TryGetValue(instance, out state) ? state : null;
        }

        public LadderCounterState Counter(string instance)
        {
            LadderCounterState state;
            return instance != null && _counters.TryGetValue(instance, out state) ? state : null;
        }

        /// <summary>当前扫描周期内,某条逻辑(触点/串并联/比较)是否条件成立。</summary>
        public bool Evaluate(LadderLogic logic)
        {
            if (logic == null)
            {
                return false;
            }

            string type = (logic.Type ?? "contact").ToLowerInvariant();
            if (type == "parallel")
            {
                foreach (LadderLogic item in logic.Items)
                {
                    if (Evaluate(item))
                    {
                        return true;
                    }
                }

                return false;
            }

            if (type == "series")
            {
                foreach (LadderLogic item in logic.Items)
                {
                    if (!Evaluate(item))
                    {
                        return false;
                    }
                }

                return true;
            }

            if (type == "compare")
            {
                return EvaluateCompare(logic);
            }

            bool value = GetBool(logic.Tag);
            return logic.Nc ? !value : value;
        }

        private bool EvaluateCompare(LadderLogic logic)
        {
            string op = (logic.Op ?? ">=").Trim();
            bool leftBool;
            bool rightBool;
            if (IsBoolOperand(logic.Left, out leftBool) & IsBoolOperand(logic.Right, out rightBool))
            {
                if (op == "=" || op == "==")
                {
                    return leftBool == rightBool;
                }
                if (op == "<>" || op == "!=")
                {
                    return leftBool != rightBool;
                }
            }

            double left = OperandNumber(logic.Left);
            double right = OperandNumber(logic.Right);
            switch (op)
            {
                case "=":
                case "==": return Math.Abs(left - right) < 0.000001;
                case "<>":
                case "!=": return Math.Abs(left - right) >= 0.000001;
                case "<": return left < right;
                case "<=": return left <= right;
                case ">": return left > right;
                case ">=": return left >= right;
                default: return false;
            }
        }

        private bool IsBoolOperand(string operand, out bool value)
        {
            string text = (operand ?? string.Empty).Trim();
            if (text.Equals("TRUE", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                return true;
            }
            if (text.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                return true;
            }
            if (_bools.ContainsKey(text) && !_numbers.ContainsKey(text))
            {
                value = _bools[text];
                return true;
            }

            value = false;
            return false;
        }

        private double OperandNumber(string operand)
        {
            string text = (operand ?? string.Empty).Trim();
            if (text.Equals("TRUE", StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }
            if (text.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }
            double literal;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out literal))
            {
                return literal;
            }

            return GetNumber(text);
        }

        /// <summary>完整扫描一遍(和 PLC 的一个扫描周期一样)。</summary>
        public void ScanOnce()
        {
            if (_program == null)
            {
                return;
            }

            ScanOnce(DefaultScanMs);
        }

        public void ScanOnce(int deltaMs)
        {
            if (_program == null)
            {
                return;
            }

            ScanCount++;
            double delta = deltaMs < 0 ? 0 : deltaMs;
            foreach (LadderRung rung in _program.Rungs)
            {
                string action = (rung.Action ?? "coil").ToLowerInvariant();
                // 手动编辑时条件链可以是空的(只有线圈/指令框),按 TIA 的语义视为一直导通
                bool condition = rung.Logic == null || Evaluate(rung.Logic);
                if (!LadderProgram.IsSupportedAction(action))
                {
                    // 不支持的指令只显示,不参与扫描,避免给出错误结果。
                    continue;
                }

                if (action == "ton" || action == "tof" || action == "tp" || action == "tonr")
                {
                    UpdateTimer(rung, action, condition, delta);
                }
                else if (action == "ctu" || action == "ctd" || action == "ctud")
                {
                    UpdateCounter(rung, action, condition);
                }
                else if (action == "rtrig" || action == "ftrig")
                {
                    UpdateEdge(rung, action, condition);
                }
                else if (LadderProgram.IsValueAction(action))
                {
                    UpdateValue(rung, action);
                }
                else if (action == "set")
                {
                    if (condition)
                    {
                        SetBoolIfPresent(rung.Out, true);
                    }
                }
                else if (action == "reset")
                {
                    if (condition)
                    {
                        SetBoolIfPresent(rung.Out, false);
                    }
                }
                else
                {
                    SetBoolIfPresent(rung.Out, condition);
                }
            }
        }

        private void UpdateTimer(LadderRung rung, string action, bool inValue, double delta)
        {
            LadderTimerState timer = Timer(InstanceOf(rung));
            if (timer == null)
            {
                timer = new LadderTimerState { Instance = InstanceOf(rung), Kind = action.ToUpperInvariant() };
                _timers[timer.Instance] = timer;
            }

            timer.Pt = ResolvePreset(rung);
            if (action == "tonr")
            {
                bool reset = Evaluate(rung.ResetLogic);
                if (reset)
                {
                    timer.Et = 0;
                    timer.Q = false;
                }
                else if (inValue)
                {
                    timer.Et += delta;
                    if (timer.Et >= timer.Pt)
                    {
                        timer.Et = timer.Pt;
                        timer.Q = true;
                    }
                }
                else
                {
                    timer.Q = timer.Et >= timer.Pt;
                }
            }
            else if (action == "tof")
            {
                if (inValue)
                {
                    timer.Q = true;
                    timer.Et = 0;
                }
                else if (timer.Q)
                {
                    timer.Et += delta;
                    if (timer.Et >= timer.Pt)
                    {
                        timer.Et = timer.Pt;
                        timer.Q = false;
                    }
                }
            }
            else if (action == "tp")
            {
                // TP:IN 的上升沿输出一个固定宽度脉冲,脉冲期间 ET 走时间
                bool rising = inValue && !timer.In;
                if (rising)
                {
                    timer.Q = true;
                    timer.Et = 0;
                }

                if (timer.Q)
                {
                    timer.Et += delta;
                    if (timer.Et >= timer.Pt)
                    {
                        timer.Et = timer.Pt;
                        timer.Q = false;
                    }
                }
            }
            else
            {
                if (inValue)
                {
                    timer.Et += delta;
                    if (timer.Et >= timer.Pt)
                    {
                        timer.Et = timer.Pt;
                        timer.Q = true;
                    }
                }
                else
                {
                    timer.Et = 0;
                    timer.Q = false;
                }
            }

            timer.In = inValue;
            SetBoolIfPresent(rung.Out, timer.Q);
        }

        private void UpdateCounter(LadderRung rung, string action, bool up)
        {
            LadderCounterState counter = Counter(InstanceOf(rung));
            if (counter == null)
            {
                counter = new LadderCounterState
                {
                    Instance = InstanceOf(rung),
                    Kind = action.ToUpperInvariant()
                };
                _counters[counter.Instance] = counter;
            }

            counter.Kind = action.ToUpperInvariant();
            counter.Pv = ResolvePreset(rung);
            bool reset = Evaluate(rung.ResetLogic);

            if (action == "ctd")
            {
                bool load = Evaluate(rung.LoadLogic);
                if (load)
                {
                    counter.Cv = counter.Pv;
                }
                else if (reset)
                {
                    counter.Cv = 0;
                }
                else if (up && !counter.LastCondition)
                {
                    counter.Cv = Math.Max(0, counter.Cv - 1);
                }

                counter.LastCondition = up;
                counter.Q = counter.Cv <= 0;
                counter.Qd = counter.Q;
            }
            else if (action == "ctud")
            {
                bool down = Evaluate(rung.DownLogic);
                bool load = Evaluate(rung.LoadLogic);
                if (reset)
                {
                    counter.Cv = 0;
                }
                else if (load)
                {
                    counter.Cv = counter.Pv;
                }
                else
                {
                    if (up && !counter.LastCondition)
                    {
                        counter.Cv += 1;
                    }
                    if (down && !counter.LastDown)
                    {
                        counter.Cv -= 1;
                    }
                }

                counter.LastCondition = up;
                counter.LastDown = down;
                counter.Q = counter.Cv >= counter.Pv;
                counter.Qd = counter.Cv <= 0;
            }
            else
            {
                if (reset)
                {
                    counter.Cv = 0;
                }
                else if (up && !counter.LastCondition)
                {
                    counter.Cv += 1;
                }

                counter.LastCondition = up;
                counter.Q = counter.Cv >= counter.Pv;
                counter.Qd = false;
            }

            SetBoolIfPresent(rung.Out, counter.Q);
            SetBoolIfPresent(rung.Out2, counter.Qd);
            if (!string.IsNullOrEmpty(rung.CvOut))
            {
                _numbers[rung.CvOut] = counter.Cv;
            }
        }

        private void UpdateEdge(LadderRung rung, string action, bool input)
        {
            string instance = InstanceOf(rung);
            LadderEdgeState edge = _edges.ContainsKey(instance) ? _edges[instance] : null;
            if (edge == null)
            {
                edge = new LadderEdgeState { Instance = instance, Kind = action.ToUpperInvariant() };
                _edges[instance] = edge;
            }

            bool q = action == "rtrig" ? (input && !edge.Last) : (!input && edge.Last);
            edge.Q = q;
            edge.Last = input;
            SetBoolIfPresent(rung.Out, q);
        }

        /// <summary>值运算指令:logic 作为 EN 条件,为空表示无条件执行。</summary>
        private void UpdateValue(LadderRung rung, string action)
        {
            if (rung.Logic != null && !Evaluate(rung.Logic))
            {
                return;
            }

            double a = OperandNumber(rung.In1);
            double b = OperandNumber(rung.In2);
            double c;
            switch (action)
            {
                case "move":
                    c = a;
                    break;
                case "add":
                    c = a + b;
                    break;
                case "sub":
                    c = a - b;
                    break;
                case "mul":
                    c = a * b;
                    break;
                case "div":
                    c = Math.Abs(b) < 0.000001 ? 0 : a / b;
                    break;
                case "norm":
                {
                    double min = OperandNumber(rung.Min);
                    double max = OperandNumber(rung.Max);
                    c = Math.Abs(max - min) < 0.000001 ? 0 : (a - min) / (max - min);
                    break;
                }
                case "scale":
                    c = OperandNumber(rung.Min) +
                        (OperandNumber(rung.Max) - OperandNumber(rung.Min)) * a;
                    break;
                case "limit":
                {
                    double min = OperandNumber(rung.Min);
                    double max = OperandNumber(rung.Max);
                    c = a < min ? min : (a > max ? max : a);
                    break;
                }
                case "conv":
                    c = (rung.ConvType ?? string.Empty).IndexOf("Real", StringComparison.OrdinalIgnoreCase) >= 0
                        ? a
                        : Math.Truncate(a);
                    break;
                case "round":
                    c = Math.Round(a, MidpointRounding.AwayFromZero);
                    break;
                case "trunc":
                    c = Math.Truncate(a);
                    break;
                case "shl":
                    c = (long)a << (int)OperandNumber(rung.Preset);
                    break;
                case "shr":
                    c = (long)a >> (int)OperandNumber(rung.Preset);
                    break;
                case "rol":
                    c = Rotate((long)a, (int)OperandNumber(rung.Preset), 16, true);
                    break;
                case "ror":
                    c = Rotate((long)a, (int)OperandNumber(rung.Preset), 16, false);
                    break;
                case "and":
                    c = (long)a & (long)b;
                    break;
                case "or":
                    c = (long)a | (long)b;
                    break;
                case "xor":
                    c = (long)a ^ (long)b;
                    break;
                case "not":
                    c = ~(long)a & 0xFFFF;
                    break;
                default:
                    return;
            }

            SetValueIfPresent(rung.Out, c);
        }

        private static long Rotate(long value, int bits, int width, bool left)
        {
            int shift = bits % width;
            if (shift < 0)
            {
                shift += width;
            }

            long mask = (1L << width) - 1;
            value &= mask;
            if (shift == 0)
            {
                return value;
            }

            if (left)
            {
                return ((value << shift) | (value >> (width - shift))) & mask;
            }

            return ((value >> shift) | (value << (width - shift))) & mask;
        }

        private void SetValueIfPresent(string name, double value)
        {
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            if (_bools.ContainsKey(name) && !_numbers.ContainsKey(name))
            {
                _bools[name] = value != 0;
                return;
            }

            _numbers[name] = value;
        }

        private void SetBoolIfPresent(string name, bool value)
        {
            if (!string.IsNullOrEmpty(name))
            {
                _bools[name] = value;
            }
        }

        private static string InstanceOf(LadderRung rung)
        {
            string instance = (rung.Instance ?? string.Empty).Replace("\"", string.Empty).Trim();
            return instance.Length == 0 ? "T1" : instance;
        }

        /// <summary>定时器 PT 的毫秒数 / 计数器 PV 的整数设定值。</summary>
        public double PresetValue(LadderRung rung)
        {
            return ResolvePreset(rung);
        }

        private double ResolvePreset(LadderRung rung)
        {
            string preset = (rung.Preset ?? string.Empty).Trim();
            string action = (rung.Action ?? string.Empty).ToLowerInvariant();
            if (action == "ton" || action == "tof" || action == "tp" || action == "tonr")
            {
                double ms;
                if (TryParseDuration(preset, out ms))
                {
                    return ms;
                }
            }
            else
            {
                double count;
                if (double.TryParse(preset, NumberStyles.Float, CultureInfo.InvariantCulture, out count))
                {
                    return count;
                }
            }

            return preset.Length == 0 ? 0 : GetNumber(preset);
        }

        /// <summary>定时器 PT 的显示文本(T#3S)。</summary>
        public string PresetText(LadderRung rung)
        {
            string action = (rung.Action ?? string.Empty).ToLowerInvariant();
            if (action == "ton" || action == "tof" || action == "tp" || action == "tonr")
            {
                return FormatTimeLiteral(ResolvePreset(rung));
            }

            double value = ResolvePreset(rung);
            return ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        }

        public string Describe(string name)
        {
            LadderTag tag = FindTag(name);
            if (tag != null && !tag.IsBool)
            {
                return tag.IsTime ? FormatDuration(GetNumber(name)) : FormatCount(GetNumber(name));
            }

            return GetBool(name) ? "TRUE" : "FALSE";
        }

        public static string FormatCount(double value)
        {
            return ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        }

        public static string FormatDuration(double ms)
        {
            if (ms < 1000)
            {
                return ((long)Math.Round(ms)).ToString(CultureInfo.InvariantCulture) + " ms";
            }
            if (ms < 60000)
            {
                return (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s";
            }
            return (ms / 60000.0).ToString("0.0", CultureInfo.InvariantCulture) + " min";
        }

        public static string FormatTimeLiteral(double ms)
        {
            long value = (long)Math.Round(ms);
            if (value >= 1000 && value % 1000 == 0)
            {
                return "T#" + (value / 1000) + "S";
            }

            return "T#" + value + "MS";
        }

        internal static bool IsLiteral(string text)
        {
            string value = (text ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return false;
            }

            if (value.Equals("TRUE", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            double number;
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
            {
                return true;
            }

            return new Regex(@"^(T#)?\s*\d+(\.\d+)?\s*(ms|s|m|h)$", RegexOptions.IgnoreCase).IsMatch(value);
        }

        /// <summary>解析 3s / 500ms / 1.5s / T#3S / 3000(毫秒)。</summary>
        public static bool TryParseDuration(string text, out double ms)
        {
            ms = 0;
            string value = (text ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return false;
            }

            if (value.StartsWith("T#", StringComparison.OrdinalIgnoreCase))
            {
                value = value.Substring(2).Trim();
            }

            Match match = Regex.Match(value, @"^(\d+(?:\.\d+)?)\s*(ms|s|m|h)?$", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                return false;
            }

            double number = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            string unit = match.Groups[2].Value.ToLowerInvariant();
            switch (unit)
            {
                case "s":
                    ms = number * 1000;
                    break;
                case "m":
                    ms = number * 60000;
                    break;
                case "h":
                    ms = number * 3600000;
                    break;
                default:
                    ms = number;
                    break;
            }

            return true;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 按 TIA Portal LAD 的样子画梯形图:左侧电源轨、常开/常闭触点、并联分支、
    /// 比较指令框、线圈/置位/复位,以及 TON/TOF/TP/CTU 指令框。
    /// 能流导通时导线和符号变绿;每级右侧标出条件成立/不成立。
    /// </summary>
    internal sealed class LadderView : FrameworkElement
    {
        private const double WireGap = 18;
        private const double BranchGap = 8;
        private const double RailX = 34;
        private const double SymbolHalf = 11;
        private const double ContactHeight = 58;
        private const double ContactMid = 29;
        private const double CommentHeight = 17;
        private const double RowGap = 18;
        private const double InstructionWidth = 178;
        private const double InstructionHeight = 96;
        private const double InstructionHalf = InstructionHeight / 2;
        private const double LeqBoxHeight = 48;

        private static readonly Brush Ink = NewBrush(0x1F, 0x23, 0x28);
        private static readonly Brush Muted = NewBrush(0x7A, 0x81, 0x8B);
        private static readonly Brush WireOff = NewBrush(0x9C, 0xA5, 0xB2);
        private static readonly Brush On = NewBrush(0x2E, 0x9E, 0x4F);
        private static readonly Brush Rail = NewBrush(0x5A, 0x60, 0x68);
        private static readonly Brush Panel = NewBrush(0xFA, 0xFB, 0xFC);
        private static readonly Brush PanelOn = NewBrush(0xEE, 0xF8, 0xF1);
        private static readonly Brush Warn = NewBrush(0xC0, 0x39, 0x2B);
        private static readonly Typeface Font = new Typeface("Microsoft YaHei UI");

        private LadderProgram _program;
        private LadderSimulator _simulator;
        private readonly Dictionary<string, string> _addresses = new Dictionary<string, string>();

        public void SetData(LadderProgram program, LadderSimulator simulator)
        {
            bool changed = _program != program;
            _program = program;
            _simulator = simulator;

            if (changed)
            {
                _addresses.Clear();
                if (program != null)
                {
                    foreach (LadderTag tag in program.Tags)
                    {
                        if (!string.IsNullOrEmpty(tag.Name))
                        {
                            _addresses[tag.Name] = tag.Address ?? string.Empty;
                        }
                    }
                }

                InvalidateMeasure();
            }

            InvalidateVisual();
        }

        public void Refresh()
        {
            InvalidateVisual();
        }

        /// <summary>手动编辑就地改了同一张图对象时,强制重算布局和地址缓存。</summary>
        public void RefreshProgram()
        {
            _addresses.Clear();
            if (_program != null)
            {
                foreach (LadderTag tag in _program.Tags)
                {
                    if (!string.IsNullOrEmpty(tag.Name))
                    {
                        _addresses[tag.Name] = tag.Address ?? string.Empty;
                    }
                }
            }

            InvalidateMeasure();
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width;
            double height;
            BuildLayout(out width, out height);
            return new Size(width, height);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (this.ActualWidth <= 0 || this.ActualHeight <= 0)
            {
                return;
            }

            double width;
            double height;
            List<RungBox> boxes = BuildLayout(out width, out height);
            if (boxes.Count == 0)
            {
                return;
            }

            // 左侧电源轨:从第一条梯级中线连到最后一条
            dc.DrawLine(NewPen(Rail, 2), new Point(RailX, boxes[0].Mid), new Point(RailX, boxes[boxes.Count - 1].Mid));

            for (int i = 0; i < boxes.Count; i++)
            {
                RungBox box = boxes[i];
                DrawText(dc, (i + 1).ToString(), 8, box.Mid - 8, 10, Muted, 0);

                if (!string.IsNullOrWhiteSpace(box.Rung.Comment))
                {
                    DrawText(dc, box.Rung.Comment, box.LogicX, box.BoxTop, 10.5, Muted, 0);
                }

                // 电源轨到第一个符号
                dc.DrawLine(NewPen(On, 1.5), new Point(RailX, box.Mid), new Point(box.LogicX, box.Mid));

                bool flow = DrawNode(dc, box.Logic, box.LogicX, box.Mid - box.Logic.Mid, true);

                // 逻辑最后一段到线圈/指令框
                dc.DrawLine(NewPen(flow ? On : WireOff, 1.5),
                    new Point(box.LogicX + box.Logic.W, box.Mid), new Point(box.ActionX, box.Mid));

                DrawAction(dc, box, flow);

                string action = (box.Rung.Action ?? string.Empty).ToLowerInvariant();
                string status;
                bool warn = false;
                if (!LadderProgram.IsSupportedAction(action))
                {
                    status = UnsupportedStatus(box.Rung);
                    warn = true;
                }
                else if (IsInstruction(box.Rung))
                {
                    if (action == "rtrig" || action == "ftrig")
                    {
                        status = flow ? "CLK 通" : "CLK 断";
                    }
                    else if (action == "ctu")
                    {
                        status = flow ? "CU 通" : "CU 断";
                    }
                    else if (LadderProgram.IsValueAction(action))
                    {
                        status = flow ? "EN 通" : "EN 断";
                    }
                    else
                    {
                        status = flow ? "IN 通" : "IN 断";
                    }
                }
                else
                {
                    status = flow ? "条件成立" : "不成立";
                }

                DrawText(dc, status, box.StatusX, box.Mid - 8, 10.5, warn ? Warn : (flow ? On : Muted), 0);
            }
        }

        // ===== 布局 =====

        private sealed class Node
        {
            public string Kind;
            public LadderLogic Logic;
            public List<Node> Children = new List<Node>();
            public double W;
            public double H;
            public double Mid;
            public double X;
            public double Y;
        }

        private sealed class RungBox
        {
            public LadderRung Rung;
            public Node Logic;
            public double BoxTop;
            public double Mid;
            public double CommentHeight;
            public double LogicX;
            public double ActionX;
            public double ActionW;
            public double StatusX;
            public double Width;
        }

        private List<RungBox> BuildLayout(out double width, out double height)
        {
            List<RungBox> boxes = new List<RungBox>();
            width = 220;
            height = 20;

            if (_program == null || _program.Rungs.Count == 0)
            {
                return boxes;
            }

            double y = 8;
            foreach (LadderRung rung in _program.Rungs)
            {
                Node logic = BuildNode(rung.Logic);
                double commentHeight = string.IsNullOrWhiteSpace(rung.Comment) ? 0 : CommentHeight;
                double actionWidth = ActionWidth(rung);
                bool instruction = IsInstruction(rung) || !LadderProgram.IsSupportedAction(rung.Action);
                double innerMid = instruction ? Math.Max(logic.Mid, InstructionHalf + 18) : logic.Mid;
                double innerBelow = instruction ? Math.Max(logic.H - logic.Mid, InstructionHalf + 18) : logic.H - logic.Mid;
                double mid = y + commentHeight + innerMid;
                double actionX = RailX + 18 + logic.W + WireGap;
                double statusX = actionX + actionWidth + 12;

                RungBox box = new RungBox
                {
                    Rung = rung,
                    Logic = logic,
                    BoxTop = y,
                    CommentHeight = commentHeight,
                    Mid = mid,
                    LogicX = RailX + 18,
                    ActionX = actionX,
                    ActionW = actionWidth,
                    StatusX = statusX,
                    Width = statusX + (LadderProgram.IsSupportedAction(rung.Action)
                        ? 58
                        : Math.Max(190, Measure(UnsupportedStatus(rung), 10.5) + 12))
                };

                if (commentHeight > 0)
                {
                    box.Width = Math.Max(box.Width, box.LogicX + Measure(rung.Comment, 10.5) + 10);
                }

                boxes.Add(box);
                width = Math.Max(width, box.Width + 10);
                y = mid + innerBelow + RowGap;
                height = y;
            }

            return boxes;
        }

        /// <summary>
        /// 指令框比触点高,两侧各留 18px,用来放实例名和输出变量名。
        /// </summary>
        private static bool IsInstruction(LadderRung rung)
        {
            string action = (rung.Action ?? string.Empty).ToLowerInvariant();
            return LadderProgram.IsInstanceAction(action) || LadderProgram.IsValueAction(action);
        }

        private Node BuildNode(LadderLogic logic)
        {
            string type = logic == null ? "contact" : (logic.Type ?? "contact").ToLowerInvariant();

            if ((type == "series" || type == "parallel") && logic.Items.Count > 0)
            {
                Node node = new Node { Kind = type, Logic = logic };
                foreach (LadderLogic item in logic.Items)
                {
                    node.Children.Add(BuildNode(item));
                }

                if (type == "series")
                {
                    double maxMid = 0;
                    double below = 0;
                    double totalWidth = 0;
                    for (int i = 0; i < node.Children.Count; i++)
                    {
                        Node child = node.Children[i];
                        if (i > 0)
                        {
                            totalWidth += WireGap;
                        }

                        totalWidth += child.W;
                        maxMid = Math.Max(maxMid, child.Mid);
                        below = Math.Max(below, child.H - child.Mid);
                    }

                    node.W = totalWidth;
                    node.Mid = maxMid;
                    node.H = maxMid + below;
                }
                else
                {
                    double maxWidth = 0;
                    double totalHeight = 0;
                    for (int i = 0; i < node.Children.Count; i++)
                    {
                        Node child = node.Children[i];
                        if (i > 0)
                        {
                            totalHeight += BranchGap;
                        }

                        totalHeight += child.H;
                        maxWidth = Math.Max(maxWidth, child.W);
                    }

                    node.W = maxWidth;
                    node.H = totalHeight;
                    node.Mid = totalHeight / 2;
                }

                return node;
            }

            if (type == "compare")
            {
                double compareWidth = Math.Max(96, Math.Max(Measure(CompareText(logic), 10.5), Measure("CMP", 9)) + 26);
                return new Node
                {
                    Kind = "compare",
                    Logic = logic,
                    W = compareWidth,
                    H = ContactHeight,
                    Mid = ContactMid
                };
            }

            if (logic == null)
            {
                // 值运算指令可以没有 EN 条件,画成一段直通导线。
                return new Node
                {
                    Kind = "always",
                    W = 0,
                    H = ContactHeight,
                    Mid = ContactMid
                };
            }

            string tag = logic == null ? "?" : (logic.Tag ?? "?");
            double contactWidth = Math.Max(38, Math.Max(Measure(tag, 11.5), Measure(AddressOf(tag), 9.5)) + 12);
            return new Node
            {
                Kind = "contact",
                Logic = logic,
                W = contactWidth,
                H = ContactHeight,
                Mid = ContactMid
            };
        }

        private double ActionWidth(LadderRung rung)
        {
            if (IsInstruction(rung) || !LadderProgram.IsSupportedAction(rung.Action))
            {
                return InstructionWidth;
            }

            string action = (rung.Action ?? "coil").ToLowerInvariant();
            string name = rung.Out ?? string.Empty;
            double baseWidth = action == "coil" ? 52 : 62;
            return Math.Max(baseWidth, Math.Max(Measure(name, 11.5), Measure(AddressOf(name), 9.5)) + 14);
        }

        private string AddressOf(string tag)
        {
            string address = string.Empty;
            return tag != null && _addresses.TryGetValue(tag, out address) ? address : string.Empty;
        }

        private static string CompareText(LadderLogic logic)
        {
            if (logic == null)
            {
                return "? >= ?";
            }

            return (logic.Left ?? "?") + " " + (logic.Op ?? ">=") + " " + (logic.Right ?? "?");
        }

        // ===== 绘制 =====

        private bool DrawNode(DrawingContext dc, Node node, double x, double y, bool incoming)
        {
            node.X = x;
            node.Y = y;

            if (node.Kind == "series")
            {
                bool flow = incoming;
                double cursor = x;
                for (int i = 0; i < node.Children.Count; i++)
                {
                    Node child = node.Children[i];
                    if (i > 0)
                    {
                        dc.DrawLine(NewPen(flow ? On : WireOff, 1.5),
                            new Point(cursor - WireGap, node.Y + node.Mid),
                            new Point(cursor, node.Y + node.Mid));
                    }

                    bool childFlow = DrawNode(dc, child, cursor, node.Y + node.Mid - child.Mid, flow);
                    flow = flow && childFlow;
                    cursor += child.W + WireGap;
                }

                return flow;
            }

            if (node.Kind == "parallel")
            {
                double cursor = y;
                bool any = false;
                double leftMid = double.MaxValue;
                double rightMid = 0;

                for (int i = 0; i < node.Children.Count; i++)
                {
                    Node child = node.Children[i];
                    if (i > 0)
                    {
                        cursor += BranchGap;
                    }

                    double childMid = cursor + child.Mid;
                    leftMid = Math.Min(leftMid, childMid);
                    rightMid = Math.Max(rightMid, childMid);

                    bool branchFlow = DrawNode(dc, child, x, cursor, incoming);

                    // 分支入口/出口的小横线,让并联看上去和主线相连
                    dc.DrawLine(NewPen(incoming ? On : WireOff, 1.5),
                        new Point(x, childMid), new Point(child.X, childMid));
                    dc.DrawLine(NewPen(branchFlow ? On : WireOff, 1.5),
                        new Point(child.X + child.W, childMid), new Point(x + node.W, childMid));

                    any = any || branchFlow;
                    cursor += child.H;
                }

                // 并联两侧的竖线(前接点/后接点)
                dc.DrawLine(NewPen(incoming ? On : WireOff, 1.5), new Point(x, leftMid), new Point(x, rightMid));
                dc.DrawLine(NewPen(any ? On : WireOff, 1.5), new Point(x + node.W, leftMid), new Point(x + node.W, rightMid));
                return incoming && any;
            }

            if (node.Kind == "compare")
            {
                return DrawCompare(dc, node, x, y, incoming);
            }

            // 触点
            if (node.Kind == "always")
            {
                return incoming;
            }

            LadderLogic contact = node.Logic;
            bool conducting = _simulator != null && contact != null && _simulator.Evaluate(contact);
            double centerX = x + node.W / 2;
            double mid = y + node.Mid;
            bool outFlow = incoming && conducting;

            dc.DrawLine(NewPen(incoming ? On : WireOff, 1.5), new Point(x, mid), new Point(centerX - 7, mid));
            dc.DrawLine(NewPen(outFlow ? On : WireOff, 1.5), new Point(centerX + 7, mid), new Point(x + node.W, mid));

            Brush symbol = conducting ? On : Ink;
            Pen symbolPen = NewPen(symbol, 1.5);
            dc.DrawLine(symbolPen, new Point(centerX - 7, mid - SymbolHalf), new Point(centerX - 7, mid + SymbolHalf));
            dc.DrawLine(symbolPen, new Point(centerX + 7, mid - SymbolHalf), new Point(centerX + 7, mid + SymbolHalf));
            if (contact != null && contact.Nc)
            {
                dc.DrawLine(symbolPen, new Point(centerX, mid + 9), new Point(centerX + 13, mid - 9));
            }

            DrawText(dc, contact == null ? "?" : (contact.Tag ?? "?"), x, mid - SymbolHalf - 16, 11.5, Ink, node.W);
            DrawText(dc, AddressOf(contact == null ? null : contact.Tag), x, mid + SymbolHalf + 2, 9.5, Muted, node.W);
            return outFlow;
        }

        /// <summary>比较指令:画成博途里的 CMP 方框,条件成立时边框变绿。</summary>
        private bool DrawCompare(DrawingContext dc, Node node, double x, double y, bool incoming)
        {
            LadderLogic logic = node.Logic;
            bool result = _simulator != null && _simulator.Evaluate(logic);
            double mid = y + node.Mid;
            Rect rect = new Rect(x + 2, mid - LeqBoxHeight / 2, node.W - 4, LeqBoxHeight);

            Brush border = result ? On : Ink;
            dc.DrawRoundedRectangle(result ? PanelOn : Panel, NewPen(border, result ? 1.6 : 1.2), rect, 7, 7);
            DrawText(dc, "CMP", x + 8, mid - LeqBoxHeight / 2 + 4, 8.5, Muted, 0);
            DrawText(dc, CompareText(logic), x + 6, mid - 8, 10.5, result ? On : Ink, node.W - 12);

            dc.DrawLine(NewPen(incoming ? On : WireOff, 1.5), new Point(x, mid), new Point(x + 2, mid));
            dc.DrawLine(NewPen(incoming && result ? On : WireOff, 1.5),
                new Point(x + node.W - 2, mid), new Point(x + node.W, mid));
            return incoming && result;
        }

        private void DrawAction(DrawingContext dc, RungBox box, bool flow)
        {
            if (!LadderProgram.IsSupportedAction(box.Rung.Action))
            {
                DrawUnsupported(dc, box);
                return;
            }

            if (IsInstruction(box.Rung))
            {
                DrawInstruction(dc, box);
                return;
            }

            DrawCoil(dc, box, flow);
        }

        /// <summary>演练不支持的指令:虚线灰框 + 红字提醒,只显示不参与仿真。</summary>
        private void DrawUnsupported(DrawingContext dc, RungBox box)
        {
            double x = box.ActionX;
            double top = box.Mid - InstructionHalf;
            Rect rect = new Rect(x, top, InstructionWidth, InstructionHeight);
            Pen dashed = new Pen(Warn, 1.2);
            dashed.DashStyle = DashStyles.Dash;
            dc.DrawRoundedRectangle(Panel, dashed, rect, 8, 8);
            DrawText(dc, (box.Rung.Action ?? "?").ToUpperInvariant(), x + 10, top + 6, 10.5, Warn, InstructionWidth - 20);
            DrawText(dc, "演练不支持此指令", x + 10, top + 34, 10, Warn, InstructionWidth - 20);
            DrawText(dc, "仅显示,不参与仿真", x + 10, top + 54, 10, Muted, InstructionWidth - 20);
            DrawText(dc, box.Rung.Out ?? string.Empty, x, top + InstructionHeight + 2, 10, Ink, InstructionWidth);
        }

        private void DrawCoil(DrawingContext dc, RungBox box, bool active)
        {
            string action = (box.Rung.Action ?? "coil").ToLowerInvariant();
            bool isSet = action == "set";
            bool isReset = action == "reset";
            string name = box.Rung.Out ?? string.Empty;
            double centerX = box.ActionX + box.ActionW / 2;
            double mid = box.Mid;

            Pen wirePen = NewPen(active ? On : WireOff, 1.5);
            Pen symbolPen = NewPen(active ? On : Ink, 2);

            dc.DrawLine(wirePen, new Point(box.ActionX, mid), new Point(centerX - 8, mid));
            dc.DrawLine(wirePen, new Point(centerX + 8, mid), new Point(box.ActionX + box.ActionW, mid));

            DrawParen(dc, symbolPen, centerX - 8, mid, true);
            DrawParen(dc, symbolPen, centerX + 8, mid, false);

            if (isSet || isReset)
            {
                DrawText(dc, isSet ? "S" : "R", centerX - 4, mid - 7, 11, active ? On : Ink, 8);
            }

            DrawText(dc, name, box.ActionX, mid - SymbolHalf - 16, 11.5, Ink, box.ActionW);
            DrawText(dc, AddressOf(name), box.ActionX, mid + SymbolHalf + 2, 9.5, Muted, box.ActionW);
        }

        /// <summary>指令框:标题、引脚、当前值。定时器/计数器/边沿/值运算分别显示。</summary>
        private void DrawInstruction(DrawingContext dc, RungBox box)
        {
            LadderRung rung = box.Rung;
            string action = (rung.Action ?? string.Empty).ToLowerInvariant();
            bool isTimer = action == "ton" || action == "tof" || action == "tp" || action == "tonr";
            bool isCounter = action == "ctu" || action == "ctd" || action == "ctud";
            bool isEdge = action == "rtrig" || action == "ftrig";
            double x = box.ActionX;
            double top = box.Mid - InstructionHalf;
            bool q = _simulator != null && _simulator.GetBool(rung.Out);
            Rect rect = new Rect(x, top, InstructionWidth, InstructionHeight);

            dc.DrawRoundedRectangle(q ? PanelOn : Panel, NewPen(q ? On : Ink, q ? 1.6 : 1.2), rect, 8, 8);
            DrawText(dc, action.ToUpperInvariant(), x + 10, top + 6, 10.5, Ink, InstructionWidth - 20);
            if (LadderProgram.IsInstanceAction(action))
            {
                DrawText(dc, InstanceOf(rung), x, top - 16, 9.5, Muted, InstructionWidth);
            }

            double leftLabel = x + 12;
            double leftValue = x + 44;
            double rightLabel = x + InstructionWidth / 2 + 10;
            double rightValue = x + InstructionWidth / 2 + 44;

            if (isTimer)
            {
                LadderTimerState timer = _simulator == null ? null : _simulator.Timer(InstanceOf(rung));
                double pt = _simulator == null ? 0 : _simulator.PresetValue(rung);
                double et = timer == null ? 0 : timer.Et;
                double row1 = top + 30;
                double row2 = top + 58;

                DrawText(dc, "IN", leftLabel, row1, 9.5, Muted, 0);
                DrawText(dc, BoolText(timer != null && timer.In), leftValue, row1, 10, Ink, 0);
                DrawText(dc, "Q", rightLabel, row1, 9.5, Muted, 0);
                DrawText(dc, BoolText(q), rightValue, row1, 10, q ? On : Ink, 0);
                DrawText(dc, "PT", leftLabel, row2, 9.5, Muted, 0);
                DrawText(dc, LadderSimulator.FormatTimeLiteral(pt), leftValue, row2, 10, Ink, 0);
                DrawText(dc, "ET", rightLabel, row2, 9.5, Muted, 0);
                DrawText(dc, LadderSimulator.FormatDuration(et), rightValue, row2, 10, Ink, 0);
            }
            else if (isCounter)
            {
                LadderCounterState counter = _simulator == null ? null : _simulator.Counter(InstanceOf(rung));
                double pv = _simulator == null ? 0 : _simulator.PresetValue(rung);
                double cv = counter == null ? 0 : counter.Cv;
                bool in1 = _simulator != null && _simulator.Evaluate(rung.Logic);
                bool reset = _simulator != null && _simulator.Evaluate(rung.ResetLogic);
                bool load = _simulator != null && _simulator.Evaluate(rung.LoadLogic);
                bool down = _simulator != null && _simulator.Evaluate(rung.DownLogic);
                bool qd = counter != null && counter.Qd;

                if (action == "ctud")
                {
                    DrawText(dc, "CU", leftLabel, top + 24, 9.5, Muted, 0);
                    DrawText(dc, BoolText(in1), leftValue, top + 24, 9.5, Ink, 0);
                    DrawText(dc, "QU", rightLabel, top + 24, 9.5, Muted, 0);
                    DrawText(dc, BoolText(q), rightValue, top + 24, 9.5, q ? On : Ink, 0);
                    DrawText(dc, "CD", leftLabel, top + 40, 9.5, Muted, 0);
                    DrawText(dc, BoolText(down), leftValue, top + 40, 9.5, Ink, 0);
                    DrawText(dc, "QD", rightLabel, top + 40, 9.5, Muted, 0);
                    DrawText(dc, BoolText(qd), rightValue, top + 40, 9.5, qd ? On : Ink, 0);
                    DrawText(dc, "R", leftLabel, top + 56, 9.5, Muted, 0);
                    DrawText(dc, BoolText(reset), leftValue, top + 56, 9.5, reset ? On : Ink, 0);
                    DrawText(dc, "CV", rightLabel, top + 56, 9.5, Muted, 0);
                    DrawText(dc, LadderSimulator.FormatCount(cv), rightValue, top + 56, 9.5, Ink, 0);
                    DrawText(dc, "LD", leftLabel, top + 72, 9.5, Muted, 0);
                    DrawText(dc, BoolText(load), leftValue, top + 72, 9.5, load ? On : Ink, 0);
                    DrawText(dc, "PV", rightLabel, top + 72, 9.5, Muted, 0);
                    DrawText(dc, LadderSimulator.FormatCount(pv), rightValue, top + 72, 9.5, Ink, 0);
                }
                else if (action == "ctd")
                {
                    DrawText(dc, "CD", leftLabel, top + 30, 9.5, Muted, 0);
                    DrawText(dc, BoolText(in1), leftValue, top + 30, 10, Ink, 0);
                    DrawText(dc, "Q", rightLabel, top + 30, 9.5, Muted, 0);
                    DrawText(dc, BoolText(q), rightValue, top + 30, 10, q ? On : Ink, 0);
                    DrawText(dc, "LD", leftLabel, top + 56, 9.5, Muted, 0);
                    DrawText(dc, BoolText(load), leftValue, top + 56, 10, Ink, 0);
                    DrawText(dc, "CV", rightLabel, top + 56, 9.5, Muted, 0);
                    DrawText(dc, LadderSimulator.FormatCount(cv), rightValue, top + 56, 10, Ink, 0);
                    DrawText(dc, "PV", leftLabel, top + 78, 9.5, Muted, 0);
                    DrawText(dc, LadderSimulator.FormatCount(pv), leftValue, top + 78, 10, Ink, 0);
                }
                else
                {
                    DrawText(dc, "CU", leftLabel, top + 30, 9.5, Muted, 0);
                    DrawText(dc, BoolText(in1), leftValue, top + 30, 10, Ink, 0);
                    DrawText(dc, "Q", rightLabel, top + 30, 9.5, Muted, 0);
                    DrawText(dc, BoolText(q), rightValue, top + 30, 10, q ? On : Ink, 0);
                    DrawText(dc, "R", leftLabel, top + 56, 9.5, Muted, 0);
                    DrawText(dc, BoolText(reset), leftValue, top + 56, 10, reset ? On : Ink, 0);
                    DrawText(dc, "CV", rightLabel, top + 56, 9.5, Muted, 0);
                    DrawText(dc, LadderSimulator.FormatCount(cv), rightValue, top + 56, 10, Ink, 0);
                    DrawText(dc, "PV", leftLabel, top + 78, 9.5, Muted, 0);
                    DrawText(dc, LadderSimulator.FormatCount(pv), leftValue, top + 78, 10, Ink, 0);
                }
            }
            else if (isEdge)
            {
                bool clk = _simulator != null && _simulator.Evaluate(rung.Logic);
                DrawText(dc, "CLK", leftLabel, top + 34, 9.5, Muted, 0);
                DrawText(dc, BoolText(clk), leftValue, top + 34, 10, clk ? On : Ink, 0);
                DrawText(dc, "Q", leftLabel, top + 62, 9.5, Muted, 0);
                DrawText(dc, BoolText(q), leftValue, top + 62, 10, q ? On : Ink, 0);
            }
            else
            {
                bool en = rung.Logic == null || (_simulator != null && _simulator.Evaluate(rung.Logic));
                DrawText(dc, "EN", leftLabel, top + 26, 9.5, Muted, 0);
                DrawText(dc, BoolText(en), leftValue, top + 26, 9.5, en ? On : Ink, 0);
                DrawText(dc, "IN1", leftLabel, top + 44, 9.5, Muted, 0);
                DrawText(dc, ValueText(rung.In1), leftValue, top + 44, 9.5, Ink, InstructionWidth - 58);
                if (!string.IsNullOrWhiteSpace(rung.In2))
                {
                    DrawText(dc, "IN2", leftLabel, top + 62, 9.5, Muted, 0);
                    DrawText(dc, ValueText(rung.In2), leftValue, top + 62, 9.5, Ink, InstructionWidth - 58);
                }
                DrawText(dc, "OUT", leftLabel, top + 80, 9.5, Muted, 0);
                DrawText(dc, ValueText(rung.Out), leftValue, top + 80, 9.5, q ? On : Ink, InstructionWidth - 58);
            }

            // 指令框下面的输出变量,和博途线圈标注一致
            DrawText(dc, rung.Out ?? string.Empty, x, top + InstructionHeight + 2, 10, Ink, InstructionWidth);
        }

        private static string UnsupportedStatus(LadderRung rung)
        {
            string action = (rung.Action ?? string.Empty).Trim().ToLowerInvariant();
            return "未支持:" + (action.Length == 0 ? "(空)" : action) + "(仅显示,不参与仿真)";
        }

        private static string BoolText(bool value)
        {
            return value ? "TRUE" : "FALSE";
        }

        private string ValueText(string operand)
        {
            string text = (operand ?? string.Empty).Trim();
            if (text.Length == 0 || _simulator == null || LadderSimulator.IsLiteral(text))
            {
                return text;
            }

            return _simulator.Describe(text);
        }

        private static string InstanceOf(LadderRung rung)
        {
            string instance = (rung.Instance ?? string.Empty).Replace("\"", string.Empty).Trim();
            return instance.Length == 0 ? "T1" : instance;
        }

        /// <summary>画一个括号 "( )" 中的一半。</summary>
        private static void DrawParen(DrawingContext dc, Pen pen, double x, double mid, bool left)
        {
            StreamGeometry geometry = new StreamGeometry();
            using (StreamGeometryContext ctx = geometry.Open())
            {
                double direction = left ? -1 : 1;
                ctx.BeginFigure(new Point(x - direction * 5, mid - 12), false, false);
                ctx.QuadraticBezierTo(new Point(x + direction * 5, mid), new Point(x - direction * 5, mid + 12), true, false);
            }

            geometry.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }

        private void DrawText(DrawingContext dc, string text, double x, double y, double size, Brush brush, double width)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            FormattedText formatted = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                Font,
                size,
                brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);

            if (width > 0)
            {
                formatted.MaxTextWidth = width;
                formatted.TextAlignment = TextAlignment.Center;
            }

            dc.DrawText(formatted, new Point(x, y));
        }

        private double Measure(string text, double size)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            FormattedText formatted = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                Font,
                size,
                Ink,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            return formatted.Width;
        }

        private static Pen NewPen(Brush brush, double thickness)
        {
            Pen pen = new Pen(brush, thickness);
            pen.Freeze();
            return pen;
        }

        private static SolidColorBrush NewBrush(byte r, byte g, byte b)
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}

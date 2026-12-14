using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 可编辑的梯形图画布:把模块库里的触点/比较拖到插槽里,双击改参数,
    /// 右键删改、并联、左右移动;线圈/定时器/计数器拖到某一级上直接换输出动作。
    /// 画布只改 model(LadderProgram),改完抛 ProgramChanged 让主窗口刷新演练和 SCL。
    /// </summary>
    internal sealed class LadderEditorView : FrameworkElement
    {
        public const string ModuleFormat = "LogicVerse.LadderModule";

        /// <summary>画布上已有元素拖动换位置时的数据格式。</summary>
        public const string MoveFormat = "LogicVerse.LadderMove";

        private const double WireGap = 18;
        private const double BranchGap = 8;
        private const double RailX = 34;
        private const double ContactHeight = 58;
        private const double ContactMid = 29;
        private const double CommentHeight = 17;
        private const double RowGap = 22;
        private const double ActionHeight = 52;
        private const double ActionWidth = 168;
        private const double SlotRadius = 8;

        private static readonly Brush Ink = NewBrush(0x1F, 0x23, 0x28);
        private static readonly Brush Muted = NewBrush(0x7A, 0x81, 0x8B);
        private static readonly Brush Wire = NewBrush(0x9C, 0xA5, 0xB2);
        private static readonly Brush Rail = NewBrush(0x5A, 0x60, 0x68);
        private static readonly Brush Panel = NewBrush(0xF7, 0xF8, 0xFA);
        private static readonly Brush Border = NewBrush(0xC9, 0xD0, 0xDA);
        private static readonly Brush Accent = NewBrush(0x1F, 0x6F, 0xEB);
        private static readonly Brush AccentFill = NewBrush(0xE8, 0xF0, 0xFE);
        private static readonly Brush On = NewBrush(0x2E, 0x9E, 0x4F);
        private static readonly Brush PanelOn = NewBrush(0xEE, 0xF8, 0xF1);
        private static readonly Brush SlotFill = NewBrush(0xFF, 0xFF, 0xFF);
        private static readonly Brush SlotHover = NewBrush(0x2E, 0x9E, 0x4F);
        private static readonly Typeface Font = new Typeface("Microsoft YaHei UI");

        private LadderProgram _program;
        private LadderSimulator _simulator;
        private bool _editing = true;
        private readonly List<RungLayout> _rungs = new List<RungLayout>();
        private readonly List<DropSlot> _slots = new List<DropSlot>();
        private readonly List<ElBox> _elements = new List<ElBox>();
        private readonly Dictionary<string, string> _addresses = new Dictionary<string, string>();

        private ElBox _selected;
        private LadderRung _selectedAction;
        private DropSlot _hoverSlot;
        private ElBox _hoverElement;
        private bool _hoverAbove;
        private Point _pressPoint;
        private bool _pressValid;
        private bool _movingElement;
        private double _totalWidth = 220;
        private double _totalHeight = 40;

        /// <summary>画布改了梯形图,调用方要重建仿真、刷新演练面板和 _ladderJson。</summary>
        public event EventHandler ProgramChanged;

        public LadderEditorView()
        {
            AllowDrop = true;
            ClipToBounds = false;
            ContextMenu = null;
        }

        public LadderProgram Program
        {
            get { return _program; }
        }

        public void SetProgram(LadderProgram program, bool editing)
        {
            bool changed = _program != program;
            _program = program;
            _editing = editing;
            _selected = null;
            _selectedAction = null;
            _hoverSlot = null;
            _hoverElement = null;
            _hoverAbove = false;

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

        /// <summary>编辑模式也要能看到能流:把演练的软 PLC 交给画布上色。</summary>
        public void SetSimulator(LadderSimulator simulator)
        {
            _simulator = simulator;
            InvalidateVisual();
        }

        public bool HasSelection
        {
            get { return _selected != null || _selectedAction != null; }
        }

        public bool CanMoveLeft
        {
            get { return _selected != null && _selected.Items != null && _selected.Index > 0; }
        }

        public bool CanMoveRight
        {
            get
            {
                return _selected != null && _selected.Items != null &&
                       _selected.Index >= 0 && _selected.Index < _selected.Items.Count - 1;
            }
        }

        public string SelectionText
        {
            get
            {
                if (_selected != null)
                {
                    LadderLogic logic = _selected.Logic;
                    if (logic == null)
                    {
                        return "空槽";
                    }

                    if (string.Equals(logic.Type, "compare", StringComparison.OrdinalIgnoreCase))
                    {
                        return "比较 " + (logic.Left ?? "?") + " " + (logic.Op ?? ">=") + " " + (logic.Right ?? "?");
                    }

                    if (string.Equals(logic.Type, "parallel", StringComparison.OrdinalIgnoreCase))
                    {
                        return "并联组(" + logic.Items.Count + " 条支路)";
                    }

                    return (logic.Nc ? "常闭 " : "常开 ") + (logic.Tag ?? "?");
                }

                if (_selectedAction != null)
                {
                    return "输出:" + ActionDisplay(_selectedAction);
                }

                return string.Empty;
            }
        }

        // ===== 对外操作 =====

        /// <summary>新增一级(默认线圈),并选中它的输出动作。</summary>
        public void AddRung()
        {
            if (_program == null)
            {
                return;
            }

            LadderRung rung = LadderEditing.CreateRung("coil");
            _program.Rungs.Add(rung);
            NotifyChanged();
        }

        /// <summary>往里拖模块时用:把模块库的一项插到当前选中位置后面。</summary>
        public void InsertModule(LadderModule module, LadderRung rung, int index)
        {
            if (_program == null || module == null)
            {
                return;
            }

            if (module.IsLogic)
            {
                LadderLogic logic = CreateLogic(module);
                List<LadderLogic> items = LadderEditing.EnsureSeries(rung);
                LadderEditing.InsertLogic(items, index, logic);
                LadderEditing.NormalizeTree(rung);
                _selected = null;
                _selectedAction = null;
                NotifyChanged();
                return;
            }

            ApplyActionToRung(rung, module);
        }

        public void MoveSelected(int delta)
        {
            if (_selected != null && _selected.Items != null)
            {
                LadderEditing.MoveLogic(_selected.Items, _selected.Index, delta);
                NotifyChanged();
            }
        }

        public void DeleteSelected()
        {
            if (_selected != null && _selected.Items != null)
            {
                LadderRung rung = _selected.Rung;
                LadderEditing.RemoveLogic(_selected.Items, _selected.Index);
                LadderEditing.NormalizeTree(rung);
                _selected = null;
                NotifyChanged();
                return;
            }

            if (_selectedAction != null && _program != null)
            {
                _program.Rungs.Remove(_selectedAction);
                _selectedAction = null;
                NotifyChanged();
            }
        }

        public void ToggleSelectedContact()
        {
            if (_selected == null || _selected.Logic == null)
            {
                return;
            }

            LadderLogic logic = _selected.Logic;
            if (string.Equals(logic.Type, "contact", StringComparison.OrdinalIgnoreCase))
            {
                logic.Nc = !logic.Nc;
                NotifyChanged();
            }
        }

        /// <summary>给当前选中元素在上方/下方加一条并联支路(默认常开触点)。</summary>
        public void AddParallelToSelected(bool above)
        {
            if (_selected == null || _selected.Logic == null || _selected.Rung == null)
            {
                return;
            }

            LadderLogic alternate = new LadderLogic
            {
                Type = "contact",
                Tag = LadderEditing.FirstBoolTag(_program),
                Nc = false
            };

            if (string.IsNullOrWhiteSpace(alternate.Tag))
            {
                alternate.Tag = "?";
            }

            if (!LadderEditing.InsertParallelAround(_selected.Rung, _selected.Logic, alternate, above))
            {
                return;
            }

            LadderEditing.NormalizeTree(_selected.Rung);
            _selected = null;
            NotifyChanged();
        }

        /// <summary>双击或右键「编辑」:打开模块属性窗口。</summary>
        public void EditSelected()
        {
            if (_program == null)
            {
                return;
            }

            Window owner = Window.GetWindow(this);
            if (_selected != null)
            {
                LadderLogic logic = _selected.Logic;
                if (logic == null)
                {
                    return;
                }

                string type = (logic.Type ?? "contact").ToLowerInvariant();
                LadderModule module = type == "compare"
                    ? LadderModuleCatalog.Find("compare")
                    : (logic.Nc ? LadderModuleCatalog.Find("nc") : LadderModuleCatalog.Find("no"));
                if (module == null)
                {
                    return;
                }

                if (LadderModuleWindow.EditLogic(owner, module, logic, _program))
                {
                    NotifyChanged();
                }

                return;
            }

            if (_selectedAction != null)
            {
                LadderModule module = ModuleOfAction(_selectedAction.Action);
                if (LadderModuleWindow.EditRung(owner, module, _selectedAction, _program))
                {
                    NotifyChanged();
                }
            }
        }

        /// <summary>从模块库点一下(非拖拽)时,插到末尾并立即填参数。</summary>
        public void AppendModule(LadderModule module)
        {
            if (_program == null || module == null)
            {
                return;
            }

            if (module.IsLogic)
            {
                LadderRung target = _selected != null
                    ? _selected.Rung
                    : (_program.Rungs.Count > 0 ? _program.Rungs[_program.Rungs.Count - 1] : null);
                if (target == null)
                {
                    target = LadderEditing.CreateRung("coil");
                    _program.Rungs.Add(target);
                }

                List<LadderLogic> items = LadderEditing.EnsureSeries(target);
                LadderLogic logic = CreateLogic(module);
                LadderEditing.InsertLogic(items, items.Count, logic);
                LadderEditing.NormalizeTree(target);
                NotifyChanged();
                return;
            }

            LadderRung rung = new LadderRung
            {
                Action = module.Action,
                Out = string.Empty,
                Comment = string.Empty
            };
            if (LadderProgram.IsInstanceAction(module.Action ?? string.Empty))
            {
                rung.Instance = string.Empty;
            }

            _program.Rungs.Add(rung);
            NotifyChanged();

            // 新加的动作需要填输出/参数,直接把属性窗口弹出来
            LadderRung added = _program.Rungs[_program.Rungs.Count - 1];
            ApplyActionToRung(added, module);
        }

        private void ApplyActionToRung(LadderRung rung, LadderModule module)
        {
            if (rung == null || module == null)
            {
                return;
            }

            string oldAction = rung.Action;
            string oldOut = rung.Out;
            string oldInstance = rung.Instance;
            string oldPreset = rung.Preset;
            string oldCv = rung.CvOut;
            string oldIn1 = rung.In1;
            string oldIn2 = rung.In2;
            string oldMin = rung.Min;
            string oldMax = rung.Max;
            string oldConv = rung.ConvType;
            string oldComment = rung.Comment;
            LadderLogic oldReset = rung.ResetLogic;
            bool freshRung = string.IsNullOrWhiteSpace(oldOut) && string.IsNullOrWhiteSpace(oldInstance) &&
                             rung.Logic == null;

            rung.Action = module.Action;
            if (!LadderProgram.IsValueAction(module.Action ?? string.Empty))
            {
                rung.In1 = string.Empty;
                rung.In2 = string.Empty;
                rung.Min = string.Empty;
                rung.Max = string.Empty;
                rung.ConvType = string.Empty;
            }

            Window owner = Window.GetWindow(this);
            bool ok = LadderModuleWindow.EditRung(owner, module, rung, _program);
            if (!ok)
            {
                // 用户取消了:把这一级恢复原样;刚新建的空一级直接丢掉
                rung.Action = oldAction;
                rung.Out = oldOut;
                rung.Instance = oldInstance;
                rung.Preset = oldPreset;
                rung.CvOut = oldCv;
                rung.In1 = oldIn1;
                rung.In2 = oldIn2;
                rung.Min = oldMin;
                rung.Max = oldMax;
                rung.ConvType = oldConv;
                rung.Comment = oldComment;
                rung.ResetLogic = oldReset;

                if (freshRung && _program != null && _program.Rungs.Contains(rung))
                {
                    _program.Rungs.Remove(rung);
                }

                NotifyChanged();
                return;
            }

            _selected = null;
            _selectedAction = rung;
            NotifyChanged();
        }

        private LadderLogic CreateLogic(LadderModule module)
        {
            if (module.IsCompare)
            {
                return new LadderLogic
                {
                    Type = "compare",
                    Left = LadderEditing.FirstValueTag(_program),
                    Op = ">=",
                    Right = "0"
                };
            }

            string tag = LadderEditing.FirstBoolTag(_program);
            return new LadderLogic
            {
                Type = "contact",
                Tag = string.IsNullOrWhiteSpace(tag) ? "?" : tag,
                Nc = string.Equals(module.Key, "nc", StringComparison.OrdinalIgnoreCase)
            };
        }

        private static LadderModule ModuleOfAction(string action)
        {
            string key = (action ?? "coil").ToLowerInvariant();
            LadderModule module = LadderModuleCatalog.Find(key);
            if (module != null)
            {
                return module;
            }

            return new LadderModule
            {
                Key = key,
                Name = key.ToUpperInvariant(),
                Category = "指令",
                Kind = "action",
                Action = key,
                Hint = "这条指令原有的参数"
            };
        }

        // ===== 布局 =====

        private sealed class LNode
        {
            public string Kind;
            public LadderLogic Logic;
            public List<LNode> Children = new List<LNode>();
            public List<LadderLogic> ParentItems;
            public int Index = -1;
            public double W;
            public double H;
            public double Mid;
            public double X;
            public double Y;
        }

        private sealed class RungLayout
        {
            public LadderRung Rung;
            public LNode Root;
            public double BoxTop;
            public double Mid;
            public double Height;
            public double LogicX;
            public double ActionX;
            public double ActionW;
            public double Bottom;
        }

        private sealed class DropSlot
        {
            public LadderRung Rung;

            /// <summary>落点所在的条件链;null 表示这一级还没包成 series,落点时要先包一层。</summary>
            public List<LadderLogic> Items;

            public int Index;
            public Point Center;
        }

        /// <summary>一次拖放解析出来的落点:要么插进条件链,要么在某元素上下方生成并联支路。</summary>
        private sealed class DropPlan
        {
            public DropSlot Slot;
            public ElBox Branch;
            public bool Above;
        }

        /// <summary>拖动画布上已有元素时携带的来源信息。</summary>
        private sealed class MovePayload
        {
            public LadderLogic Logic;
            public List<LadderLogic> Items;
            public int Index;
            public LadderRung Rung;
        }

        private sealed class ElBox
        {
            public LadderLogic Logic;
            public LadderRung Rung;
            public List<LadderLogic> Items;
            public int Index;
            public Rect Bounds;
            public Rect ActionBounds;
            public bool IsAction;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            BuildLayout();
            return new Size(Math.Max(220, _totalWidth), Math.Max(60, _totalHeight));
        }

        private void BuildLayout()
        {
            _rungs.Clear();
            _slots.Clear();
            _elements.Clear();
            _totalWidth = 240;
            _totalHeight = 24;

            if (_program == null || _program.Rungs.Count == 0)
            {
                return;
            }

            double y = 10;
            foreach (LadderRung rung in _program.Rungs)
            {
                // 编辑时把孤零零的一枚触点包成串联,这样它也能拖、能删、能前后插
                if (_editing && rung.Logic != null)
                {
                    string rootType = (rung.Logic.Type ?? "contact").ToLowerInvariant();
                    if (rootType != "series" && rootType != "parallel")
                    {
                        LadderEditing.EnsureSeries(rung);
                    }
                }

                double commentHeight = string.IsNullOrWhiteSpace(rung.Comment) ? 0 : CommentHeight;
                LNode root = BuildNode(rung.Logic);
                _currentRung = rung;
                double logicX = RailX + 20;
                double actionWidth = MeasureAction(rung);
                double innerMid = Math.Max(root.Mid, ActionHeight / 2 + 6);
                double innerBelow = Math.Max(root.H - root.Mid, ActionHeight / 2 + 6);
                double mid = y + commentHeight + innerMid;
                double actionX = logicX + root.W + WireGap;
                RungLayout layout = new RungLayout
                {
                    Rung = rung,
                    Root = root,
                    BoxTop = y,
                    Mid = mid,
                    LogicX = logicX,
                    ActionX = actionX,
                    ActionW = actionWidth,
                    Height = commentHeight + innerMid + innerBelow,
                    Bottom = mid + innerBelow + RowGap
                };

                Position(root, logicX, mid - root.Mid);
                layout.Bottom = mid + innerBelow + RowGap;
                _rungs.Add(layout);

                double width = actionX + actionWidth + 16;
                if (commentHeight > 0)
                {
                    width = Math.Max(width, logicX + Measure(rung.Comment, 10.5) + 12);
                }

                _totalWidth = Math.Max(_totalWidth, width);
                _totalHeight = layout.Bottom + 6;

                // 插入位置:主链和每条并联支路里的每个元素前后各一个
                CollectSlots(rung, root, logicX, mid);

                _elements.Add(new ElBox
                {
                    Rung = rung,
                    IsAction = true,
                    Bounds = new Rect(actionX, mid - ActionHeight / 2, actionWidth, ActionHeight),
                    ActionBounds = new Rect(actionX, mid - ActionHeight / 2, actionWidth, ActionHeight)
                });

                y = layout.Bottom;
            }
        }

        /// <summary>
        /// 递归收集插入点:每一层串联(主链、并联支路里的串联)的每个元素前后都是落点,
        /// 位置取两元素之间的缝隙中心,指针在哪一半就插到哪一边。
        /// </summary>
        private void CollectSlots(LadderRung rung, LNode node, double logicX, double mid)
        {
            if (node == null)
            {
                return;
            }

            if (node.Kind == "series" && node.Logic != null)
            {
                double wireY = node.Y + node.Mid;
                if (node.Children.Count == 0)
                {
                    AddSlot(rung, node.Logic.Items, 0, node.X, wireY);
                }
                else
                {
                    for (int i = 0; i < node.Children.Count; i++)
                    {
                        AddSlot(rung, node.Logic.Items, i, node.Children[i].X - WireGap / 2, wireY);
                    }

                    LNode last = node.Children[node.Children.Count - 1];
                    AddSlot(rung, node.Logic.Items, node.Children.Count, last.X + last.W + WireGap / 2, wireY);
                }

                foreach (LNode child in node.Children)
                {
                    CollectSlots(rung, child, logicX, mid);
                }

                return;
            }

            if (node.Kind == "parallel")
            {
                foreach (LNode child in node.Children)
                {
                    CollectSlots(rung, child, logicX, mid);
                }

                return;
            }

            // 这一级还只是一枚孤立触点(没有 series 包裹):前后各一个落点
            if (node.Kind == "contact" || node.Kind == "compare")
            {
                AddSlot(rung, null, 0, node.X - WireGap / 2, mid);
                AddSlot(rung, null, 1, node.X + node.W + WireGap / 2, mid);
            }
            else if (node.Kind == "always")
            {
                AddSlot(rung, null, 0, logicX, mid);
            }
        }

        private void AddSlot(LadderRung rung, List<LadderLogic> items, int index, double x, double y)
        {
            _slots.Add(new DropSlot
            {
                Rung = rung,
                Items = items,
                Index = index,
                Center = new Point(x, y)
            });
        }

        private static List<LadderLogic> RootItems(LadderRung rung)
        {
            LadderLogic logic = rung == null ? null : rung.Logic;
            if (logic == null)
            {
                return new List<LadderLogic>();
            }

            if (string.Equals(logic.Type, "series", StringComparison.OrdinalIgnoreCase))
            {
                return logic.Items;
            }

            return new List<LadderLogic> { logic };
        }

        private LNode BuildNode(LadderLogic logic)
        {
            string type = logic == null ? "always" : (logic.Type ?? "contact").ToLowerInvariant();
            if ((type == "series" || type == "parallel") && logic.Items.Count > 0)
            {
                LNode node = new LNode { Kind = type, Logic = logic };
                for (int i = 0; i < logic.Items.Count; i++)
                {
                    LNode child = BuildNode(logic.Items[i]);
                    child.ParentItems = logic.Items;
                    child.Index = i;
                    node.Children.Add(child);
                }

                if (type == "series")
                {
                    double totalWidth = 0;
                    double maxMid = 0;
                    double below = 0;
                    for (int i = 0; i < node.Children.Count; i++)
                    {
                        LNode child = node.Children[i];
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
                        LNode child = node.Children[i];
                        if (i > 0)
                        {
                            totalHeight += BranchGap;
                        }

                        totalHeight += child.H;
                        maxWidth = Math.Max(maxWidth, child.W);
                    }

                    node.W = maxWidth;
                    node.H = totalHeight;
                    // 博途里并联合的连接点在最上面那条支路上,其余支路往下展开
                    node.Mid = node.Children.Count > 0 ? node.Children[0].Mid : totalHeight / 2;
                }

                return node;
            }

            if (type == "compare")
            {
                double compareWidth = Math.Max(104, Measure(CompareText(logic), 10.5) + 30);
                return new LNode { Kind = "compare", Logic = logic, W = compareWidth, H = ContactHeight, Mid = ContactMid };
            }

            if (logic == null)
            {
                return new LNode { Kind = "always", W = 0, H = ContactHeight, Mid = ContactMid };
            }

            string tag = logic.Tag ?? "?";
            double contactWidth = Math.Max(44, Math.Max(Measure(tag, 11.5), Measure(AddressOf(tag), 9.5)) + 16);
            return new LNode { Kind = "contact", Logic = logic, W = contactWidth, H = ContactHeight, Mid = ContactMid };
        }

        private void Position(LNode node, double x, double y)
        {
            node.X = x;
            node.Y = y;
            if (node.Kind == "series")
            {
                double cx = x;
                foreach (LNode child in node.Children)
                {
                    Position(child, cx, y + node.Mid - child.Mid);
                    cx += child.W + WireGap;
                }

                return;
            }

            if (node.Kind == "parallel")
            {
                double cy = y;
                foreach (LNode child in node.Children)
                {
                    // 博途里并联支路左对齐,元素都从同一条竖线起头
                    Position(child, x, cy);
                    cy += child.H + BranchGap;
                }

                return;
            }

            if (node.Kind == "always")
            {
                return;
            }

            // 叶子元素记录命中矩形,双击/右键就用它
            _elements.Add(new ElBox
            {
                Logic = node.Logic,
                Rung = FindRungOf(node),
                Items = node.ParentItems,
                Index = node.Index,
                Bounds = new Rect(x, y, Math.Max(20, node.W), node.H)
            });
        }

        private LadderRung FindRungOf(LNode node)
        {
            // Position 是递归进来的,当前 rung 用字段传递最稳
            return _currentRung;
        }

        private LadderRung _currentRung;

        private double MeasureAction(LadderRung rung)
        {
            string text = ActionDisplay(rung);
            if (LadderProgram.IsValueAction(rung.Action ?? string.Empty) ||
                LadderProgram.IsInstanceAction(rung.Action ?? string.Empty))
            {
                return ActionWidth;
            }

            return Math.Max(72, Measure(text, 11.5) + 26);
        }

        private static string ActionDisplay(LadderRung rung)
        {
            string action = (rung == null ? "coil" : rung.Action ?? "coil").ToLowerInvariant();
            string name;
            switch (action)
            {
                case "coil": name = "( )"; break;
                case "set": name = "(S)"; break;
                case "reset": name = "(R)"; break;
                default: name = action.ToUpperInvariant(); break;
            }

            string output = rung == null ? string.Empty : (rung.Out ?? string.Empty);
            if (name.Length <= 3)
            {
                return name + " " + output;
            }

            return name + (string.IsNullOrWhiteSpace(output) ? string.Empty : " → " + output);
        }

        private static string CompareText(LadderLogic logic)
        {
            if (logic == null)
            {
                return "? >= ?";
            }

            return (logic.Left ?? "?") + " " + (logic.Op ?? ">=") + " " + (logic.Right ?? "?");
        }

        private string AddressOf(string tag)
        {
            string address;
            return tag != null && _addresses.TryGetValue(tag, out address) ? address : string.Empty;
        }

        // ===== 绘制 =====

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            BuildLayout();
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, Math.Max(1, _totalWidth), Math.Max(1, _totalHeight)));
            if (_program == null || _rungs.Count == 0)
            {
                return;
            }

            dc.DrawLine(NewPen(Rail, 2), new Point(RailX, _rungs[0].Mid),
                new Point(RailX, _rungs[_rungs.Count - 1].Mid));

            for (int i = 0; i < _rungs.Count; i++)
            {
                RungLayout layout = _rungs[i];
                DrawText(dc, (i + 1).ToString(CultureInfo.InvariantCulture), 8, layout.Mid - 8, 10, Muted);
                if (!string.IsNullOrWhiteSpace(layout.Rung.Comment))
                {
                    DrawText(dc, layout.Rung.Comment, layout.LogicX, layout.BoxTop, 10.5, Muted);
                }

                dc.DrawLine(NewPen(Wire, 1.5), new Point(RailX, layout.Mid), new Point(layout.LogicX, layout.Mid));
                bool flow = DrawNode(dc, layout.Root, layout.LogicX, layout.Mid - layout.Root.Mid, true);
                dc.DrawLine(NewPen(flow ? On : Wire, 1.5),
                    new Point(layout.LogicX + layout.Root.W, layout.Mid), new Point(layout.ActionX, layout.Mid));
                DrawAction(dc, layout, flow);
            }

            // 选中态
            if (_selected != null)
            {
                dc.DrawRoundedRectangle(AccentFill, NewPen(Accent, 1.4),
                    new Rect(_selected.Bounds.X - 3, _selected.Bounds.Y - 3, _selected.Bounds.Width + 6,
                        _selected.Bounds.Height + 6), 6, 6);
            }
            else if (_selectedAction != null)
            {
                ElBox actionBox = FindActionBox(_selectedAction);
                if (actionBox != null)
                {
                    dc.DrawRoundedRectangle(AccentFill, NewPen(Accent, 1.4),
                        new Rect(actionBox.Bounds.X - 2, actionBox.Bounds.Y - 2, actionBox.Bounds.Width + 4,
                            actionBox.Bounds.Height + 4), 7, 7);
                }
            }

            if (_editing)
            {
                bool branchHover = _hoverElement != null;
                foreach (DropSlot slot in _slots)
                {
                    bool hover = !branchHover && ReferenceEquals(slot, _hoverSlot);
                    Brush fill = hover ? SlotHover : SlotFill;
                    Brush pen = hover ? SlotHover : Border;
                    dc.DrawEllipse(fill, NewPen(pen, 1.2), slot.Center, SlotRadius, SlotRadius);
                    DrawText(dc, "+", slot.Center.X - 4, slot.Center.Y - 7.5, 12,
                        hover ? Brushes.White : Muted);
                }

                // 拖拽预览:插进条件链时在缝隙上竖一根绿条
                if (!branchHover && _hoverSlot != null)
                {
                    dc.DrawRoundedRectangle(SlotHover, null,
                        new Rect(_hoverSlot.Center.X - 3, _hoverSlot.Center.Y - ContactHeight / 2, 6,
                            ContactHeight), 3, 3);
                }

                // 拖拽预览:落到元素上下方时横一根绿条,表示要生成并联支路
                if (branchHover)
                {
                    Rect bounds = _hoverElement.Bounds;
                    double barY = _hoverAbove ? bounds.Top - 8 : bounds.Bottom + 4;
                    dc.DrawRoundedRectangle(SlotHover, null,
                        new Rect(bounds.Left, barY, Math.Max(20, bounds.Width), 4), 2, 2);
                }
            }
        }

        private ElBox FindActionBox(LadderRung rung)
        {
            foreach (ElBox box in _elements)
            {
                if (box.IsAction && ReferenceEquals(box.Rung, rung))
                {
                    return box;
                }
            }

            return null;
        }

        private bool DrawNode(DrawingContext dc, LNode node, double x, double y, bool incoming)
        {
            node.X = x;
            node.Y = y;

            if (node.Kind == "series")
            {
                double cx = x;
                bool flow = incoming;
                for (int i = 0; i < node.Children.Count; i++)
                {
                    LNode child = node.Children[i];
                    bool childFlow = DrawNode(dc, child, cx, y + node.Mid - child.Mid, flow);
                    if (i > 0)
                    {
                        double py = y + node.Mid;
                        dc.DrawLine(NewPen(flow ? On : Wire, 1.5), new Point(cx - WireGap, py), new Point(cx, py));
                    }

                    flow = childFlow;
                    cx += child.W + WireGap;
                }

                return flow;
            }

            if (node.Kind == "parallel")
            {
                double cy = y;
                double left = x;
                double right = x + node.W;
                double firstMid = 0;
                double lastMid = 0;
                bool firstDone = false;
                bool anyFlow = false;
                foreach (LNode child in node.Children)
                {
                    double childMid = cy + child.Mid;
                    if (!firstDone)
                    {
                        firstMid = childMid;
                        firstDone = true;
                    }

                    lastMid = childMid;
                    anyFlow |= DrawNode(dc, child, x, cy, incoming);
                    cy += child.H + BranchGap;
                }

                // 竖连接线:两端各一条,把并联支路接起来;只要有一条支路通,整组就通
                Brush branchBrush = anyFlow ? On : Wire;
                dc.DrawLine(NewPen(branchBrush, 1.5), new Point(left, firstMid), new Point(left, lastMid));
                dc.DrawLine(NewPen(branchBrush, 1.5), new Point(right, firstMid), new Point(right, lastMid));
                return incoming && anyFlow;
            }

            double mid = y + node.Mid;
            if (node.Kind == "always")
            {
                return incoming;
            }

            if (node.Kind == "compare")
            {
                bool compareOn = incoming && _simulator != null && _simulator.Evaluate(node.Logic);
                Rect box = new Rect(x, y + node.Mid - ContactHeight / 2, node.W, ContactHeight);
                dc.DrawRoundedRectangle(compareOn ? PanelOn : Panel, NewPen(compareOn ? On : Border, 1.2), box, 4, 4);
                DrawText(dc, CompareText(node.Logic), x + 8, mid - 8, 10.5, compareOn ? On : Ink, node.W - 16);
                DrawText(dc, "CMP", x + 8, box.Top + 5, 8.5, Muted);
                return compareOn;
            }

            // 触点
            bool conducting = _simulator != null && node.Logic != null && _simulator.Evaluate(node.Logic);
            bool contactFlow = incoming && conducting;
            Brush wireBrush = contactFlow ? On : Wire;
            Brush symbolBrush = conducting ? On : Ink;
            double contactX = x + node.W / 2;
            dc.DrawLine(NewPen(wireBrush, 1.5), new Point(x, mid), new Point(contactX - 5, mid));
            dc.DrawLine(NewPen(wireBrush, 1.5), new Point(contactX + 5, mid), new Point(x + node.W, mid));
            dc.DrawLine(NewPen(symbolBrush, 1.8), new Point(contactX - 5, mid - 10), new Point(contactX - 5, mid + 10));
            dc.DrawLine(NewPen(symbolBrush, 1.8), new Point(contactX + 5, mid - 10), new Point(contactX + 5, mid + 10));
            if (node.Logic != null && node.Logic.Nc)
            {
                dc.DrawLine(NewPen(symbolBrush, 1.4), new Point(contactX - 9, mid + 11), new Point(contactX + 9, mid - 11));
            }

            string tag = node.Logic == null ? "?" : (node.Logic.Tag ?? "?");
            string address = AddressOf(tag);
            DrawText(dc, tag, x, mid - 26, 10.5, conducting ? On : Ink, node.W);
            if (address.Length > 0)
            {
                DrawText(dc, address, x, mid + 14, 9, Muted, node.W);
            }

            return contactFlow;
        }

        private void DrawAction(DrawingContext dc, RungLayout layout, bool flow)
        {
            LadderRung rung = layout.Rung;
            string action = (rung.Action ?? "coil").ToLowerInvariant();
            double w = layout.ActionW;
            Rect box = new Rect(layout.ActionX, layout.Mid - ActionHeight / 2, w, ActionHeight);
            dc.DrawRoundedRectangle(flow ? PanelOn : Panel, NewPen(flow ? On : Border, 1.2), box, 5, 5);
            double w2 = w;

            if (action == "coil" || action == "set" || action == "reset")
            {
                string mark = action == "set" ? "(S)" : (action == "reset" ? "(R)" : "( )");
                DrawText(dc, mark, box.Left + 6, box.Top + 5, 11, flow ? On : Accent);
                DrawText(dc, rung.Out ?? string.Empty, box.Left + 30, box.Top + 6, 11.5, Ink, w2 - 36);
                string address = AddressOf(rung.Out);
                if (address.Length > 0)
                {
                    DrawText(dc, address, box.Left + 30, box.Top + 24, 9, Muted, w2 - 36);
                }

                return;
            }

            DrawText(dc, action.ToUpperInvariant(), box.Left + 8, box.Top + 5, 10, flow ? On : Accent);
            DrawText(dc, rung.Out ?? string.Empty, box.Left + 8, box.Top + 20, 11, Ink, w2 - 16);

            string line2 = string.Empty;
            if (rung.Instance != null && rung.Instance.Length > 0)
            {
                line2 = "实例 " + rung.Instance;
            }

            if (!string.IsNullOrWhiteSpace(rung.Preset))
            {
                line2 += (line2.Length > 0 ? " · " : string.Empty) + "设定 " + rung.Preset;
            }

            if (line2.Length > 0)
            {
                DrawText(dc, line2, box.Left + 8, box.Top + 36, 9, Muted, w2 - 16);
            }
        }

        private void DrawText(DrawingContext dc, string text, double x, double y, double size, Brush brush,
            double width = 0)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            FormattedText formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                Font, size, brush, 1.0);
            if (width > 0 && formatted.Width > width)
            {
                formatted.MaxTextWidth = width;
                formatted.Trimming = TextTrimming.CharacterEllipsis;
            }

            dc.DrawText(formatted, new Point(x, y));
        }

        private double Measure(string text, double size)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            return new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                Font, size, Ink, 1.0).Width;
        }

        private static Brush NewBrush(byte r, byte g, byte b)
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static Pen NewPen(Brush brush, double thickness)
        {
            return new Pen(brush, thickness);
        }

        // ===== 交互 =====

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            Point point = e.GetPosition(this);
            if (SelectAt(point))
            {
                if (e.ClickCount >= 2)
                {
                    EditSelected();
                    _pressValid = false;
                }
                else
                {
                    _pressPoint = point;
                    // 博途里任何一级、任何并联支路里的元素都能拖
                    _pressValid = _selected != null && _selected.Items != null;
                }

                InvalidateVisual();
                e.Handled = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_editing || !_pressValid || _movingElement || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            Point now = e.GetPosition(this);
            if (Math.Abs(now.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            if (_selected == null || _selected.Items == null)
            {
                _pressValid = false;
                return;
            }

            MovePayload payload = new MovePayload
            {
                Logic = _selected.Logic,
                Items = _selected.Items,
                Index = _selected.Index,
                Rung = _selected.Rung
            };

            _movingElement = true;
            _pressValid = false;
            try
            {
                DragDrop.DoDragDrop(this, new DataObject(MoveFormat, payload), DragDropEffects.Move);
            }
            finally
            {
                _movingElement = false;
                _hoverSlot = null;
                _hoverElement = null;
                InvalidateVisual();
            }
        }

        private bool SelectAt(Point point)
        {
            _selected = null;
            _selectedAction = null;

            ElBox actionHit = null;
            foreach (ElBox box in _elements)
            {
                if (!box.IsAction && box.Bounds.Contains(point))
                {
                    _selected = box;
                    return true;
                }

                if (box.IsAction && box.Bounds.Contains(point))
                {
                    actionHit = box;
                }
            }

            if (actionHit != null)
            {
                _selectedAction = actionHit.Rung;
                return true;
            }

            return false;
        }

        protected override void OnPreviewMouseRightButtonDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseRightButtonDown(e);
            if (!SelectAt(e.GetPosition(this)))
            {
                _selected = null;
                _selectedAction = null;
            }

            InvalidateVisual();
            ShowContextMenu();
            e.Handled = true;
        }

        private void ShowContextMenu()
        {
            ContextMenu menu = new ContextMenu();
            if (_selected != null)
            {
                menu.Items.Add(MenuItem("编辑属性…", (s, e) => EditSelected()));
                LadderLogic logic = _selected.Logic;
                if (logic != null && string.Equals(logic.Type, "contact", StringComparison.OrdinalIgnoreCase))
                {
                    menu.Items.Add(MenuItem(logic.Nc ? "改为常开触点" : "改为常闭触点",
                        (s, e) => ToggleSelectedContact()));
                }

                menu.Items.Add(MenuItem("在上方插入并联支路…", (s, e) => AddParallelToSelected(true)));
                menu.Items.Add(MenuItem("在下方插入并联支路…", (s, e) => AddParallelToSelected(false)));
                menu.Items.Add(new Separator());
                menu.Items.Add(MenuItem("左移", (s, e) => MoveSelected(-1), CanMoveLeft));
                menu.Items.Add(MenuItem("右移", (s, e) => MoveSelected(1), CanMoveRight));
                menu.Items.Add(MenuItem("删除这个条件", (s, e) => DeleteSelected()));
            }
            else if (_selectedAction != null)
            {
                menu.Items.Add(MenuItem("编辑输出动作…", (s, e) => EditSelected()));
                menu.Items.Add(MenuItem("删除这一级", (s, e) => DeleteSelected()));
            }
            else
            {
                menu.Items.Add(MenuItem("新增梯级", (s, e) => AddRung()));
            }

            menu.PlacementTarget = this;
            menu.IsOpen = true;
        }

        private static MenuItem MenuItem(string header, RoutedEventHandler click, bool enabled = true)
        {
            MenuItem item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += click;
            return item;
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            if (!_editing)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            bool isMove = e.Data.GetDataPresent(MoveFormat);
            LadderModule module = null;
            bool hasModule = !isMove && TryGetModule(e, out module);
            if (!isMove && !hasModule)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            e.Effects = isMove ? DragDropEffects.Move : DragDropEffects.Copy;

            // 动作类模块只换输出,不参与条件链落点预览
            DropPlan plan = new DropPlan();
            if (isMove)
            {
                plan = ResolveDrop(e.GetPosition(this), DragLogic(e));
            }
            else if (module.IsLogic)
            {
                plan = ResolveDrop(e.GetPosition(this), null);
            }

            bool changed = !ReferenceEquals(plan.Slot, _hoverSlot) ||
                           !ReferenceEquals(plan.Branch, _hoverElement) ||
                           plan.Above != _hoverAbove;
            _hoverSlot = plan.Slot;
            _hoverElement = plan.Branch;
            _hoverAbove = plan.Above;
            if (changed)
            {
                InvalidateVisual();
            }

            e.Handled = true;
        }

        protected override void OnDragLeave(DragEventArgs e)
        {
            base.OnDragLeave(e);
            if (_hoverSlot != null || _hoverElement != null)
            {
                _hoverSlot = null;
                _hoverElement = null;
                InvalidateVisual();
            }
        }

        protected override void OnDrop(DragEventArgs e)
        {
            base.OnDrop(e);
            _hoverSlot = null;
            _hoverElement = null;
            if (!_editing || _program == null)
            {
                InvalidateVisual();
                return;
            }

            Point point = e.GetPosition(this);

            // 先把画布上已有的元素挪到别的位置
            object moveData = e.Data.GetData(MoveFormat);
            if (moveData is MovePayload payload)
            {
                DropMove(payload, point);
                return;
            }

            if (!TryGetModule(e, out LadderModule module))
            {
                InvalidateVisual();
                return;
            }

            if (module.IsLogic)
            {
                DropPlan plan = ResolveDrop(point, null);
                if (plan.Branch != null)
                {
                    // 落在某个触点正上方/正下方:生成一条并联支路
                    if (LadderEditing.InsertParallelAround(plan.Branch.Rung, plan.Branch.Logic,
                        CreateLogic(module), plan.Above))
                    {
                        LadderEditing.NormalizeTree(plan.Branch.Rung);
                        NotifyChanged();
                        return;
                    }

                    InvalidateVisual();
                    return;
                }

                DropSlot slot = plan.Slot;
                if (slot == null)
                {
                    InvalidateVisual();
                    return;
                }

                List<LadderLogic> items = slot.Items ?? LadderEditing.EnsureSeries(slot.Rung);
                LadderLogic logic = CreateLogic(module);
                LadderEditing.InsertLogic(items, slot.Index, logic);
                LadderEditing.NormalizeTree(slot.Rung);
                NotifyChanged();
                return;
            }

            // 动作类:落在哪一级就换哪一级的输出,落在空白处就新增一级
            LadderRung target = FindRungAt(point);
            if (target == null)
            {
                target = LadderEditing.CreateRung(module.Action);
                _program.Rungs.Add(target);
                NotifyChanged();
            }

            ApplyActionToRung(target, module);
            InvalidateVisual();
        }

        /// <summary>把条件链里的元素挪到别的位置:可跨级、可进出并联支路。</summary>
        private void DropMove(MovePayload payload, Point point)
        {
            if (payload == null || payload.Logic == null || payload.Items == null)
            {
                InvalidateVisual();
                return;
            }

            DropPlan plan = ResolveDrop(point, payload.Logic);
            bool moved = plan.Branch != null
                ? MoveIntoParallel(payload, plan.Branch, plan.Above)
                : MoveIntoSlot(payload, plan.Slot);

            if (!moved)
            {
                InvalidateVisual();
                return;
            }

            _selected = null;
            NotifyChanged();
        }

        /// <summary>把元素插到某个落点(按指针在元素前后的位置)。</summary>
        private bool MoveIntoSlot(MovePayload payload, DropSlot slot)
        {
            if (slot == null || slot.Rung == null)
            {
                return false;
            }

            if (payload.Index < 0 || payload.Index >= payload.Items.Count)
            {
                return false;
            }

            List<LadderLogic> targetItems = slot.Items ?? LadderEditing.EnsureSeries(slot.Rung);
            int index = slot.Index;
            if (ReferenceEquals(targetItems, payload.Items))
            {
                if (index > payload.Index)
                {
                    index--;
                }

                if (index == payload.Index)
                {
                    return false;
                }
            }

            payload.Items.RemoveAt(payload.Index);
            LadderEditing.InsertLogic(targetItems, index, payload.Logic);
            LadderEditing.NormalizeTree(payload.Rung);
            if (!ReferenceEquals(slot.Rung, payload.Rung))
            {
                LadderEditing.NormalizeTree(slot.Rung);
            }

            return true;
        }

        /// <summary>把元素拖成某个触点的并联支路(在它上方或下方)。</summary>
        private bool MoveIntoParallel(MovePayload payload, ElBox target, bool above)
        {
            if (target == null || target.Logic == null || target.Rung == null ||
                ReferenceEquals(target.Logic, payload.Logic))
            {
                return false;
            }

            if (payload.Index < 0 || payload.Index >= payload.Items.Count)
            {
                return false;
            }

            LadderRung targetRung = target.Rung;
            LadderLogic element = target.Logic;
            payload.Items.RemoveAt(payload.Index);
            LadderEditing.NormalizeTree(payload.Rung);

            if (!LadderEditing.InsertParallelAround(targetRung, element, payload.Logic, above))
            {
                // 目标元素被规整收掉了:退回追加到这一级末尾,不能把元素弄丢
                List<LadderLogic> rootItems = LadderEditing.EnsureSeries(targetRung);
                LadderEditing.InsertLogic(rootItems, rootItems.Count, payload.Logic);
            }

            LadderEditing.NormalizeTree(targetRung);
            return true;
        }

        private static LadderLogic DragLogic(DragEventArgs e)
        {
            object data = e.Data.GetData(MoveFormat);
            MovePayload payload = data as MovePayload;
            return payload == null ? null : payload.Logic;
        }

        /// <summary>
        /// 解析落点:先在触点正上方/正下方的空白处判断是否要生成并联支路,
        /// 否则按指针离哪个缝隙最近决定插到哪个元素前面。
        /// </summary>
        private DropPlan ResolveDrop(Point point, LadderLogic exclude)
        {
            DropPlan plan = new DropPlan();

            double slotScore;
            plan.Slot = FindSlot(point, out slotScore);

            double branchScore;
            ElBox branch = BranchTargetAt(point, exclude, out branchScore);
            if (branch != null && branchScore < slotScore)
            {
                plan.Branch = branch;
                plan.Slot = null;
                plan.Above = point.Y < branch.Bounds.Top;
            }

            return plan;
        }

        /// <summary>指针落在某个触点正上方/正下方的空白带里(博途里这是插并联支路的位置)。</summary>
        private ElBox BranchTargetAt(Point point, LadderLogic exclude, out double score)
        {
            ElBox best = null;
            double bestScore = double.MaxValue;
            score = double.MaxValue;
            foreach (ElBox box in _elements)
            {
                if (box.IsAction || box.Logic == null)
                {
                    continue;
                }

                if (exclude != null && ReferenceEquals(box.Logic, exclude))
                {
                    continue;
                }

                Rect bounds = box.Bounds;
                if (point.Y >= bounds.Top && point.Y <= bounds.Bottom)
                {
                    continue;
                }

                double dy = point.Y < bounds.Top ? bounds.Top - point.Y : point.Y - bounds.Bottom;
                if (dy > 60)
                {
                    continue;
                }

                double dx = point.X < bounds.Left ? bounds.Left - point.X
                    : (point.X > bounds.Right ? point.X - bounds.Right : 0);
                if (dx > 40)
                {
                    continue;
                }

                double candidate = dy * 8 + dx;
                if (candidate < bestScore)
                {
                    bestScore = candidate;
                    best = box;
                }
            }

            score = bestScore;
            return best;
        }

        private static bool TryGetModule(DragEventArgs e, out LadderModule module)
        {
            module = null;
            object data = e.Data.GetData(ModuleFormat);
            string key = data as string;
            if (string.IsNullOrEmpty(key) && e.Data.GetDataPresent(DataFormats.Text))
            {
                key = e.Data.GetData(DataFormats.Text) as string;
            }

            module = LadderModuleCatalog.Find(key);
            return module != null;
        }

        private LadderRung FindRungAt(Point point)
        {
            foreach (RungLayout layout in _rungs)
            {
                if (point.Y >= layout.BoxTop - RowGap / 2 && point.Y <= layout.Bottom)
                {
                    return layout.Rung;
                }
            }

            return null;
        }

        /// <summary>离鼠标最近的插入缝隙(先按行,再按横向距离)。</summary>
        private DropSlot FindSlot(Point point)
        {
            double score;
            return FindSlot(point, out score);
        }

        private DropSlot FindSlot(Point point, out double score)
        {
            DropSlot best = null;
            double bestScore = double.MaxValue;
            foreach (DropSlot slot in _slots)
            {
                double dy = Math.Abs(slot.Center.Y - point.Y);
                if (dy > 110)
                {
                    continue;
                }

                // 行距优先:先选中指针所在那一行(主链或某条支路),再比横向距离
                double candidate = dy * 8 + Math.Abs(slot.Center.X - point.X);
                if (candidate < bestScore)
                {
                    bestScore = candidate;
                    best = slot;
                }
            }

            score = bestScore;
            return best;
        }

        private void NotifyChanged()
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
            EventHandler handler = ProgramChanged;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }
    }
}

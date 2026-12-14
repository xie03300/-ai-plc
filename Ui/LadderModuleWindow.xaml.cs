using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 模块属性窗口:触点/比较改变量,线圈/定时器/计数器/运算改输出和参数。
    /// 只修改传进来的 LadderLogic / LadderRung,取消时由调用方丢弃。
    /// </summary>
    public partial class LadderModuleWindow : Window
    {
        private static readonly string[] CompareOps = { "=", "<>", ">", ">=", "<", "<=" };
        private static readonly string[] ConvTypes = { "Int", "DInt", "Real", "Word", "DWord", "Byte" };

        private readonly LadderModule _module;
        private readonly LadderLogic _logic;
        private readonly LadderRung _rung;
        private readonly LadderProgram _program;

        private LadderModuleWindow(LadderModule module, LadderLogic logic, LadderRung rung, LadderProgram program)
        {
            InitializeComponent();
            _module = module;
            _logic = logic;
            _rung = rung;
            _program = program;

            HeaderText.Text = "模块:" + module.Name;
            HintText.Text = module.Hint ?? string.Empty;
            FillTagChoices();
            BuildForm();
        }

        /// <summary>编辑一个触点或比较元素。</summary>
        internal static bool EditLogic(Window owner, LadderModule module, LadderLogic logic, LadderProgram program)
        {
            LadderModuleWindow window = new LadderModuleWindow(module, logic, null, program) { Owner = owner };
            return window.ShowDialog() == true;
        }

        /// <summary>编辑一级的输出动作(线圈/定时器/计数器/运算)。</summary>
        internal static bool EditRung(Window owner, LadderModule module, LadderRung rung, LadderProgram program)
        {
            LadderModuleWindow window = new LadderModuleWindow(module, null, rung, program) { Owner = owner };
            return window.ShowDialog() == true;
        }

        private void FillTagChoices()
        {
            List<string> boolTags = new List<string>();
            List<string> valueTags = new List<string>();
            if (_program != null)
            {
                foreach (LadderTag tag in _program.Tags)
                {
                    if (string.IsNullOrWhiteSpace(tag.Name))
                    {
                        continue;
                    }

                    if (tag.IsBool)
                    {
                        boolTags.Add(tag.Name);
                    }
                    else
                    {
                        valueTags.Add(tag.Name);
                    }
                }
            }

            foreach (string name in boolTags)
            {
                TagBox.Items.Add(name);
                OutBox.Items.Add(name);
                CvBox.Items.Add(name);
                ResetTagBox.Items.Add(name);
            }

            foreach (string name in valueTags)
            {
                LeftBox.Items.Add(name);
                RightBox.Items.Add(name);
                In1Box.Items.Add(name);
                In2Box.Items.Add(name);
                OutBox.Items.Add(name);
                CvBox.Items.Add(name);
            }

            foreach (string op in CompareOps)
            {
                OpBox.Items.Add(op);
            }

            foreach (string type in ConvTypes)
            {
                ConvBox.Items.Add(type);
            }
        }

        private void BuildForm()
        {
            if (_module.IsContact)
            {
                ContactPanel.Visibility = Visibility.Visible;
                TagBox.Text = _logic.Tag ?? string.Empty;
                NoRadio.IsChecked = !_logic.Nc;
                NcRadio.IsChecked = _logic.Nc;
                return;
            }

            if (_module.IsCompare)
            {
                ComparePanel.Visibility = Visibility.Visible;
                LeftBox.Text = string.IsNullOrWhiteSpace(_logic.Left) ? "0" : _logic.Left;
                OpBox.SelectedItem = string.IsNullOrWhiteSpace(_logic.Op) ? ">=" : _logic.Op;
                RightBox.Text = string.IsNullOrWhiteSpace(_logic.Right) ? "0" : _logic.Right;
                return;
            }

            ActionPanel.Visibility = Visibility.Visible;
            string action = (_module.Action ?? "coil").ToLowerInvariant();
            OutLabel.Text = LadderProgram.IsValueAction(action) ? "OUT 目标变量" : "输出变量";
            OutBox.Text = _rung.Out ?? string.Empty;
            CommentBox.Text = _rung.Comment ?? string.Empty;

            bool instance = LadderProgram.IsInstanceAction(action);
            InstanceRow.Visibility = instance ? Visibility.Visible : Visibility.Collapsed;
            InstanceBox.Text = _rung.Instance ?? string.Empty;

            bool timer = action == "ton" || action == "tof" || action == "tp" || action == "tonr";
            bool counter = action == "ctu" || action == "ctd" || action == "ctud";
            PresetRow.Visibility = timer || counter ? Visibility.Visible : Visibility.Collapsed;
            PresetLabel.Text = timer ? "PT 延时设定" : "PV 计数设定";
            PresetHint.Text = timer
                ? "定时器写 3s 或 3000(毫秒)。"
                : "计数器写次数,例如 10;也可以写变量名。";
            PresetBox.Text = _rung.Preset ?? string.Empty;

            CvRow.Visibility = counter ? Visibility.Visible : Visibility.Collapsed;
            CvBox.Text = _rung.CvOut ?? string.Empty;

            bool valueAction = LadderProgram.IsValueAction(action);
            InRow.Visibility = valueAction ? Visibility.Visible : Visibility.Collapsed;
            In1Box.Text = _rung.In1 ?? string.Empty;
            In2Box.Text = _rung.In2 ?? string.Empty;
            In2Panel.Visibility = action == "not" || action == "round" || action == "trunc"
                ? Visibility.Collapsed
                : Visibility.Visible;

            MinMaxRow.Visibility = action == "norm" || action == "scale" ? Visibility.Visible : Visibility.Collapsed;
            MinBox.Text = _rung.Min ?? string.Empty;
            MaxBox.Text = _rung.Max ?? string.Empty;

            ConvRow.Visibility = action == "conv" ? Visibility.Visible : Visibility.Collapsed;
            ConvBox.SelectedItem = string.IsNullOrWhiteSpace(_rung.ConvType) ? "Int" : _rung.ConvType;

            ResetRow.Visibility = counter ? Visibility.Visible : Visibility.Collapsed;
            ResetTagBox.Text = _rung.ResetLogic == null ? string.Empty : (_rung.ResetLogic.Tag ?? string.Empty);
            ResetNcCheck.IsChecked = _rung.ResetLogic != null && _rung.ResetLogic.Nc;
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            if (_module.IsContact)
            {
                string tag = (TagBox.Text ?? string.Empty).Trim();
                if (tag.Length == 0)
                {
                    MessageBox.Show(this, "请选择或输入触点变量。", "缺少变量",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                _logic.Type = "contact";
                _logic.Tag = tag;
                _logic.Nc = NcRadio.IsChecked == true;
                DialogResult = true;
                return;
            }

            if (_module.IsCompare)
            {
                string left = (LeftBox.Text ?? string.Empty).Trim();
                string right = (RightBox.Text ?? string.Empty).Trim();
                if (left.Length == 0 || right.Length == 0)
                {
                    MessageBox.Show(this, "比较指令的左右操作数都要填。", "缺少操作数",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                _logic.Type = "compare";
                _logic.Left = left;
                _logic.Op = OpBox.SelectedItem as string ?? ">=";
                _logic.Right = right;
                DialogResult = true;
                return;
            }

            string action = (_module.Action ?? "coil").ToLowerInvariant();
            string output = (OutBox.Text ?? string.Empty).Trim();
            if (output.Length == 0)
            {
                MessageBox.Show(this, "请选择或输入输出变量。", "缺少输出",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (LadderProgram.IsInstanceAction(action))
            {
                string instance = (InstanceBox.Text ?? string.Empty).Trim();
                if (instance.Length == 0)
                {
                    instance = DefaultInstance(action);
                }

                _rung.Instance = instance;
            }

            if (LadderProgram.IsValueAction(action))
            {
                _rung.In1 = (In1Box.Text ?? string.Empty).Trim();
                _rung.In2 = (In2Box.Text ?? string.Empty).Trim();
                _rung.Min = (MinBox.Text ?? string.Empty).Trim();
                _rung.Max = (MaxBox.Text ?? string.Empty).Trim();
                _rung.ConvType = (ConvBox.SelectedItem as string ?? string.Empty).Trim();
            }

            if (action == "ctu" || action == "ctd" || action == "ctud")
            {
                _rung.Preset = (PresetBox.Text ?? string.Empty).Trim();
                _rung.CvOut = (CvBox.Text ?? string.Empty).Trim();
                string resetTag = (ResetTagBox.Text ?? string.Empty).Trim();
                _rung.ResetLogic = resetTag.Length == 0
                    ? null
                    : new LadderLogic { Type = "contact", Tag = resetTag, Nc = ResetNcCheck.IsChecked == true };
            }
            else if (action == "ton" || action == "tof" || action == "tp" || action == "tonr")
            {
                _rung.Preset = (PresetBox.Text ?? string.Empty).Trim();
                _rung.CvOut = string.Empty;
                _rung.ResetLogic = null;
            }
            else
            {
                _rung.Preset = string.Empty;
                _rung.CvOut = string.Empty;
                _rung.ResetLogic = null;
            }

            _rung.Action = action;
            _rung.Out = output;
            _rung.Comment = (CommentBox.Text ?? string.Empty).Trim();
            DialogResult = true;
        }

        /// <summary>实例名留空时按类型自动取 T1/C1/E1,避免同一张图里重名。</summary>
        private string DefaultInstance(string action)
        {
            string prefix = action == "ctu" || action == "ctd" || action == "ctud"
                ? "C"
                : (action == "rtrig" || action == "ftrig" ? "E" : "T");
            int index = 1;
            if (_program != null)
            {
                while (HasInstance(_program, prefix + index.ToString(CultureInfo.InvariantCulture)))
                {
                    index++;
                }
            }

            return prefix + index.ToString(CultureInfo.InvariantCulture);
        }

        private static bool HasInstance(LadderProgram program, string instance)
        {
            foreach (LadderRung rung in program.Rungs)
            {
                if (string.Equals(rung.Instance, instance, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}

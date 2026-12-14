using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 演练页:把当前 SCL 放进一个很小的软件 PLC 里运行,
    /// 输入用开关、输出用指示灯,单步时把执行到的行高亮出来。
    /// </summary>
    public partial class SimPage : UserControl
    {
        public sealed class SimLineVm : INotifyPropertyChanged
        {
            private bool _isCurrent;

            public int Number { get; set; }
            public string Text { get; set; }

            public bool IsCurrent
            {
                get { return _isCurrent; }
                set
                {
                    if (_isCurrent == value)
                    {
                        return;
                    }
                    _isCurrent = value;
                    PropertyChangedEventHandler handler = PropertyChanged;
                    if (handler != null)
                    {
                        handler(this, new PropertyChangedEventArgs("IsCurrent"));
                    }
                }
            }

            public event PropertyChangedEventHandler PropertyChanged;
        }

        private static readonly Color LampOffColor = Color.FromRgb(0xE8, 0xEB, 0xF0);
        private static readonly Color LampOnColor = Color.FromRgb(0x16, 0xA3, 0x4A);
        private static readonly Color LampOnBorder = Color.FromRgb(0x15, 0x80, 0x3D);
        private static readonly Color LampOffBorder = Color.FromRgb(0xDF, 0xE3, 0xE8);

        private static readonly string[] ExampleTitles =
        {
            "示例:启保停",
            "示例:正反转互锁",
            "示例:延时启动 (TON)",
            "示例:按钮计数 (R_TRIG)",
            "示例:三档选择 (CASE + Int)"
        };

        private static readonly string[] ExampleCodes =
        {
            "FUNCTION_BLOCK FB_启保停\n" +
            "VAR_INPUT\n" +
            "    启动 : Bool;\n" +
            "    停止 : Bool;\n" +
            "END_VAR\n" +
            "VAR_OUTPUT\n" +
            "    电机 : Bool;\n" +
            "END_VAR\n" +
            "BEGIN\n" +
            "    电机 := (启动 OR 电机) AND NOT 停止;\n" +
            "END_FUNCTION_BLOCK",

            "FUNCTION_BLOCK FB_正反转\n" +
            "VAR_INPUT\n" +
            "    正转 : Bool;\n" +
            "    反转 : Bool;\n" +
            "    停止 : Bool;\n" +
            "END_VAR\n" +
            "VAR_OUTPUT\n" +
            "    正转输出 : Bool;\n" +
            "    反转输出 : Bool;\n" +
            "END_VAR\n" +
            "BEGIN\n" +
            "    正转输出 := 正转 AND NOT 反转 AND NOT 停止;\n" +
            "    反转输出 := 反转 AND NOT 正转 AND NOT 停止;\n" +
            "END_FUNCTION_BLOCK",

            "FUNCTION_BLOCK FB_延时启动\n" +
            "VAR_INPUT\n" +
            "    启动 : Bool;\n" +
            "    停止 : Bool;\n" +
            "END_VAR\n" +
            "VAR_OUTPUT\n" +
            "    风机 : Bool;\n" +
            "END_VAR\n" +
            "VAR\n" +
            "    延时 : TON;\n" +
            "END_VAR\n" +
            "BEGIN\n" +
            "    延时(IN := 启动 AND NOT 停止, PT := T#2S);\n" +
            "    风机 := 延时.Q;\n" +
            "END_FUNCTION_BLOCK",

            "FUNCTION_BLOCK FB_计数\n" +
            "VAR_INPUT\n" +
            "    按钮 : Bool;\n" +
            "END_VAR\n" +
            "VAR_OUTPUT\n" +
            "    计数 : Int;\n" +
            "END_VAR\n" +
            "VAR\n" +
            "    上升沿 : R_TRIG;\n" +
            "END_VAR\n" +
            "BEGIN\n" +
            "    上升沿(CLK := 按钮);\n" +
            "    IF 上升沿.Q THEN\n" +
            "        计数 := 计数 + 1;\n" +
            "    END_IF;\n" +
            "END_FUNCTION_BLOCK",

            "FUNCTION_BLOCK FB_三档\n" +
            "VAR_INPUT\n" +
            "    档位 : Int;\n" +
            "END_VAR\n" +
            "VAR_OUTPUT\n" +
            "    低速 : Bool;\n" +
            "    中速 : Bool;\n" +
            "    高速 : Bool;\n" +
            "END_VAR\n" +
            "BEGIN\n" +
            "    低速 := FALSE;\n" +
            "    中速 := FALSE;\n" +
            "    高速 := FALSE;\n" +
            "    CASE 档位 OF\n" +
            "        1:\n" +
            "            低速 := TRUE;\n" +
            "        2:\n" +
            "            中速 := TRUE;\n" +
            "        3:\n" +
            "            高速 := TRUE;\n" +
            "    ELSE\n" +
            "        低速 := FALSE;\n" +
            "        中速 := FALSE;\n" +
            "        高速 := FALSE;\n" +
            "    END_CASE;\n" +
            "END_FUNCTION_BLOCK"
        };

        private readonly ObservableCollection<SimLineVm> _lineItems = new ObservableCollection<SimLineVm>();
        private readonly Dictionary<string, Border> _lamps = new Dictionary<string, Border>();
        private readonly Dictionary<string, DropShadowEffect> _glows = new Dictionary<string, DropShadowEffect>();
        private readonly Dictionary<string, TextBlock> _valueTexts = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, TextBlock> _stateTexts = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, bool> _lastBool = new Dictionary<string, bool>();
        private readonly List<ToggleButton> _inputToggles = new List<ToggleButton>();
        private readonly List<TextBox> _inputBoxes = new List<TextBox>();
        private readonly Queue<int> _playback = new Queue<int>();
        private readonly DispatcherTimer _cycleTimer;
        private readonly DispatcherTimer _playbackTimer;

        private SclProgram _program;
        private SimEngine _engine;
        private int _currentLine = -1;
        private bool _running;
        private bool _suppress;
        private bool _editing;
        private double _intervalMs = 200;
        private string _source = string.Empty;

        public event Action ReloadRequested;

        public SimPage()
        {
            InitializeComponent();

            SimCodeList.ItemsSource = _lineItems;

            _cycleTimer = new DispatcherTimer();
            _cycleTimer.Tick += CycleTimer_Tick;

            _playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            _playbackTimer.Tick += PlaybackTimer_Tick;

            _suppress = true;
            SpeedBox.Items.Add("0.2 秒 / 次");
            SpeedBox.Items.Add("0.5 秒 / 次");
            SpeedBox.Items.Add("1 秒 / 次");
            SpeedBox.Items.Add("2 秒 / 次");
            SpeedBox.SelectedIndex = 0;

            ExampleBox.Items.Add("选择示例代码 ...");
            foreach (string title in ExampleTitles)
            {
                ExampleBox.Items.Add(title);
            }
            ExampleBox.SelectedIndex = 0;
            _suppress = false;
        }

        /// <summary>由主界面调用。force=false 时只在还没有程序时装载,避免覆盖学员选的示例。</summary>
        public void SetSource(string code, bool force)
        {
            // 学员正在自己写代码时不要被外面的代码覆盖
            if (_editing)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(code))
            {
                if (_program == null)
                {
                    ShowEmpty();
                }
                return;
            }

            if (!force && _program != null)
            {
                return;
            }

            LoadProgram(code);
        }

        private void ShowEmpty()
        {
            StopRunning();
            _program = null;
            _engine = null;
            _source = string.Empty;
            SimCodeEditor.Text = string.Empty;
            _lineItems.Clear();
            _lamps.Clear();
            _glows.Clear();
            _valueTexts.Clear();
            _stateTexts.Clear();
            _lastBool.Clear();
            _inputToggles.Clear();
            _inputBoxes.Clear();
            SimInputPanel.Children.Clear();
            SimOutputPanel.Children.Clear();
            SimStatePanel.Children.Clear();
            EmptyHint.Visibility = Visibility.Visible;
            SimHeaderText.Text = "还没有装载代码";
            SetStatus("装载代码后这里会显示解析结果。", false);
        }

        private void LoadProgram(string code)
        {
            StopRunning();
            _source = code;
            _currentLine = -1;
            _playback.Clear();
            _playbackTimer.Stop();

            try
            {
                _program = SclProgram.Parse(code);
            }
            catch (SclParseException ex)
            {
                _program = null;
                _engine = null;
                ShowRawCode(code);
                SimInputPanel.Children.Clear();
                SimOutputPanel.Children.Clear();
                SimStatePanel.Children.Clear();
                _lamps.Clear();
                _glows.Clear();
                _valueTexts.Clear();
                _stateTexts.Clear();
                EmptyHint.Visibility = Visibility.Collapsed;
                SimHeaderText.Text = "解析失败";
                SetStatus("第 " + ex.Line + " 行:" + ex.Message +
                          "\n演练暂不支持复杂语法;可以先把这一行改简单,或直接写入 PLC 让博途编译。", true);
                return;
            }
            catch (Exception ex)
            {
                _program = null;
                _engine = null;
                ShowRawCode(code);
                EmptyHint.Visibility = Visibility.Collapsed;
                SetStatus("这段代码读不懂:" + ex.Message, true);
                return;
            }

            _engine = new SimEngine(_program);

            _lineItems.Clear();
            for (int i = 0; i < _program.Lines.Length; i++)
            {
                _lineItems.Add(new SimLineVm { Number = i + 1, Text = _program.Lines[i] });
            }

            EmptyHint.Visibility = Visibility.Collapsed;
            BuildIo();
            RefreshUi(true);

            string name = _program.Declarations.BlockName ?? "未命名块";
            string type = _program.Declarations.BlockType ?? "块";
            string summary = type + " \"" + name + "\" · 输入 " + _engine.Inputs.Count +
                             " · 输出 " + _engine.Outputs.Count;
            if (_program.Warnings.Count > 0)
            {
                summary += "\n注意:" + _program.Warnings[0];
            }
            summary += "\n点「运行」按扫描周期执行,点「单步」一次只走一个循环。";
            SetStatus(summary, false);
        }

        private void ShowRawCode(string code)
        {
            _lineItems.Clear();
            string[] lines = SclProgram.SplitLines(code);
            for (int i = 0; i < lines.Length; i++)
            {
                _lineItems.Add(new SimLineVm { Number = i + 1, Text = lines[i] });
            }
            EmptyHint.Visibility = Visibility.Collapsed;
        }

        // ------------------------------------------------------------ 右侧面板

        private void BuildIo()
        {
            SimInputPanel.Children.Clear();
            SimOutputPanel.Children.Clear();
            SimStatePanel.Children.Clear();
            _lamps.Clear();
            _glows.Clear();
            _valueTexts.Clear();
            _stateTexts.Clear();
            _lastBool.Clear();
            _inputToggles.Clear();
            _inputBoxes.Clear();

            List<SclVarDecl> inputs = _engine.Inputs;
            if (inputs.Count == 0)
            {
                SimInputPanel.Children.Add(Hint("这段代码没有输入变量。"));
            }
            else
            {
                foreach (SclVarDecl decl in inputs)
                {
                    SimInputPanel.Children.Add(BuildInputRow(decl));
                }
            }

            List<SclVarDecl> outputs = _engine.Outputs;
            if (outputs.Count == 0)
            {
                SimOutputPanel.Children.Add(Hint("这段代码没有输出变量。"));
            }
            else
            {
                foreach (SclVarDecl decl in outputs)
                {
                    SimOutputPanel.Children.Add(BuildOutputTile(decl));
                }
            }

            List<string> others = _engine.OtherNames;
            if (others.Count == 0)
            {
                SimStatePanel.Children.Add(Hint("没有内部变量。"));
            }
            else
            {
                foreach (string name in others)
                {
                    SimStatePanel.Children.Add(BuildStateRow(name));
                }
            }
        }

        private static TextBlock Hint(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x93, 0x9D)),
                Margin = new Thickness(0, 2, 0, 2)
            };
        }

        /// <summary>数字输入旁的 −/+ 按钮要记住给哪个变量加减多少。</summary>
        private sealed class NudgeTag
        {
            public string Name;
            public double Delta;
            public SclValueKind Kind;
        }

        private FrameworkElement BuildInputRow(SclVarDecl decl)
        {
            Grid row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock label = new TextBlock
            {
                Text = decl.Name,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x38, 0x3F)),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(label, 0);
            row.Children.Add(label);

            if (decl.Kind == SclValueKind.Bool)
            {
                ToggleButton toggle = new ToggleButton
                {
                    Style = (Style)Resources["SimSwitch"],
                    IsChecked = _engine.GetBool(decl.Name),
                    Tag = decl.Name,
                    VerticalAlignment = VerticalAlignment.Center
                };
                toggle.Checked += InputToggle_Changed;
                toggle.Unchecked += InputToggle_Changed;
                Grid.SetColumn(toggle, 1);
                row.Children.Add(toggle);
                _inputToggles.Add(toggle);
            }
            else
            {
                StackPanel group = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                group.Children.Add(BuildNudgeButton(decl, -1));

                TextBox box = new TextBox
                {
                    Width = decl.Kind == SclValueKind.Int ? 56 : 78,
                    Height = 28,
                    Padding = new Thickness(4, 3, 4, 3),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    HorizontalContentAlignment = HorizontalAlignment.Right,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 4, 0),
                    Tag = decl.Name,
                    Text = decl.Kind == SclValueKind.Int
                        ? ((long)Math.Round(_engine.GetNumber(decl.Name))).ToString(CultureInfo.InvariantCulture)
                        : _engine.GetNumber(decl.Name).ToString("0.###", CultureInfo.InvariantCulture)
                };
                box.TextChanged += InputNumber_Changed;
                group.Children.Add(box);

                group.Children.Add(BuildNudgeButton(decl, 1));

                Grid.SetColumn(group, 1);
                row.Children.Add(group);
                _inputBoxes.Add(box);
            }

            return row;
        }

        private Button BuildNudgeButton(SclVarDecl decl, int delta)
        {
            Button button = new Button
            {
                Width = 24,
                Height = 28,
                Padding = new Thickness(0),
                FontSize = 14,
                Content = delta < 0 ? "−" : "+",
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = new NudgeTag
                {
                    Name = decl.Name,
                    Kind = decl.Kind,
                    Delta = decl.Kind == SclValueKind.Int ? delta : delta * 0.1
                },
                ToolTip = decl.Kind == SclValueKind.Int
                    ? "点一下" + (delta < 0 ? "减" : "加") + " 1"
                    : "点一下" + (delta < 0 ? "减" : "加") + " 0.1"
            };
            button.Click += NudgeButton_Click;
            return button;
        }

        private void NudgeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_engine == null)
            {
                return;
            }

            Button button = sender as Button;
            NudgeTag tag = button == null ? null : button.Tag as NudgeTag;
            if (tag == null)
            {
                return;
            }

            TextBox target = null;
            foreach (TextBox box in _inputBoxes)
            {
                if (string.Equals((string)box.Tag, tag.Name, StringComparison.Ordinal))
                {
                    target = box;
                    break;
                }
            }
            if (target == null)
            {
                return;
            }

            double value;
            if (!double.TryParse(target.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                value = 0;
            }
            value += tag.Delta;

            SclValueKind kind = tag.Kind;
            string text = kind == SclValueKind.Int
                ? ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture)
                : value.ToString("0.###", CultureInfo.InvariantCulture);

            _suppress = true;
            target.Text = text;
            _suppress = false;

            _engine.SetNumberInput(tag.Name, kind == SclValueKind.Int
                ? Math.Round(value)
                : value);
            if (!_running)
            {
                ScanOnce(180);
            }
        }

        private FrameworkElement BuildOutputTile(SclVarDecl decl)
        {
            StackPanel tile = new StackPanel
            {
                Width = 88,
                Margin = new Thickness(0, 0, 8, 10)
            };

            if (decl.Kind == SclValueKind.Bool)
            {
                Border lamp = new Border
                {
                    Width = 38,
                    Height = 38,
                    CornerRadius = new CornerRadius(19),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Background = new SolidColorBrush(LampOffColor),
                    BorderBrush = new SolidColorBrush(LampOffBorder),
                    BorderThickness = new Thickness(1)
                };
                DropShadowEffect glow = new DropShadowEffect
                {
                    Color = LampOnColor,
                    ShadowDepth = 0,
                    BlurRadius = 0,
                    Opacity = 0.45
                };
                lamp.Effect = glow;
                _lamps[decl.Name] = lamp;
                _glows[decl.Name] = glow;
                tile.Children.Add(lamp);
            }
            else
            {
                Border box = new Border
                {
                    Width = 56,
                    Height = 32,
                    CornerRadius = new CornerRadius(7),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Background = new SolidColorBrush(Color.FromRgb(0xF7, 0xF8, 0xFA)),
                    BorderBrush = new SolidColorBrush(LampOffBorder),
                    BorderThickness = new Thickness(1)
                };
                TextBlock value = new TextBlock
                {
                    Text = "0",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x28))
                };
                box.Child = value;
                _valueTexts[decl.Name] = value;
                tile.Children.Add(box);
            }

            TextBlock name = new TextBlock
            {
                Text = decl.Name,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x38, 0x3F)),
                Margin = new Thickness(0, 6, 0, 0)
            };
            tile.Children.Add(name);
            return tile;
        }

        private FrameworkElement BuildStateRow(string name)
        {
            Grid row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock label = new TextBlock
            {
                Text = name,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(label, 0);
            row.Children.Add(label);

            TextBlock value = new TextBlock
            {
                Text = "—",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x28))
            };
            Grid.SetColumn(value, 1);
            row.Children.Add(value);

            _stateTexts[name] = value;
            return row;
        }

        private void RefreshUi(bool force)
        {
            if (_engine == null)
            {
                return;
            }

            foreach (SclVarDecl decl in _engine.Outputs)
            {
                Border lamp = null;
                if (_lamps.TryGetValue(decl.Name, out lamp))
                {
                    bool on = _engine.GetBool(decl.Name);
                    bool last = false;
                    bool known = _lastBool.TryGetValue(decl.Name, out last);
                    if (force || !known || on != last)
                    {
                        SetLamp(lamp, _glows[decl.Name], on);
                        _lastBool[decl.Name] = on;
                    }
                }

                TextBlock text = null;
                if (_valueTexts.TryGetValue(decl.Name, out text))
                {
                    text.Text = _engine.Describe(decl.Name);
                }
            }

            foreach (KeyValuePair<string, TextBlock> pair in _stateTexts)
            {
                pair.Value.Text = _engine.Describe(pair.Key);
            }

            string state = _running ? "运行中" : "已暂停";
            SimHeaderText.Text = state + " · 第 " + _engine.ScanCount + " 次扫描 · " +
                                 SimEngine.FormatSeconds((long)_engine.ElapsedMs);
        }

        private void SetLamp(Border lamp, DropShadowEffect glow, bool on)
        {
            SolidColorBrush brush = lamp.Background as SolidColorBrush;
            if (brush != null)
            {
                brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation
                {
                    To = on ? LampOnColor : LampOffColor,
                    Duration = TimeSpan.FromMilliseconds(180)
                });
            }

            lamp.BorderBrush = new SolidColorBrush(on ? LampOnBorder : LampOffBorder);

            if (on)
            {
                glow.BlurRadius = 8;
                DoubleAnimation pulse = new DoubleAnimation
                {
                    From = 8,
                    To = 22,
                    Duration = TimeSpan.FromMilliseconds(650),
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, pulse);
            }
            else
            {
                glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, null);
                glow.BlurRadius = 0;
            }
        }

        // ------------------------------------------------------------ 交互

        private void EditToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_editing)
            {
                LeaveEditMode(true);
            }
            else
            {
                EnterEditMode();
            }
        }

        private void EnterEditMode()
        {
            StopRunning();
            _editing = true;
            SimCodeEditor.Text = _source;
            SimCodeEditor.Visibility = Visibility.Visible;
            SimCodeList.Visibility = Visibility.Collapsed;
            EmptyHint.Visibility = Visibility.Collapsed;
            SimCodeHint.Visibility = Visibility.Collapsed;
            EditToggleButton.Content = "完成";
            SetStatus("在左边直接写 SCL,块结构(BLOCK / VAR_INPUT / BEGIN / END)都可以写。" +
                      "\n写完点「完成」,右边就会生成输入开关和输出指示灯。", false);
            SimCodeEditor.Focus();
            SimCodeEditor.CaretIndex = SimCodeEditor.Text.Length;
        }

        /// <summary>apply=true 时把编辑器里的代码装进软件 PLC 演练;false 只是收起编辑器。</summary>
        private void LeaveEditMode(bool apply)
        {
            if (!_editing)
            {
                return;
            }

            string code = SimCodeEditor.Text;
            _editing = false;
            SimCodeEditor.Visibility = Visibility.Collapsed;
            SimCodeList.Visibility = Visibility.Visible;
            SimCodeHint.Visibility = Visibility.Visible;
            EditToggleButton.Content = "自己写";

            if (!apply)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(code))
            {
                ShowEmpty();
                return;
            }

            LoadProgram(code);
        }

        private void RunButton_Click(object sender, RoutedEventArgs e)
        {
            if (_editing)
            {
                LeaveEditMode(true);
                if (_engine == null)
                {
                    return;
                }
            }

            if (_engine == null)
            {
                return;
            }

            if (_running)
            {
                StopRunning();
                RefreshUi(false);
                return;
            }

            _running = true;
            RunButton.Content = "暂停";
            _cycleTimer.Interval = TimeSpan.FromMilliseconds(_intervalMs);
            _cycleTimer.Start();
            Cycle();
        }

        private void StepButton_Click(object sender, RoutedEventArgs e)
        {
            if (_editing)
            {
                LeaveEditMode(true);
                if (_engine == null)
                {
                    return;
                }
            }

            if (_engine == null)
            {
                return;
            }

            StopRunning();
            ScanOnce(220);
        }

        private void ResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (_engine == null)
            {
                return;
            }

            StopRunning();
            _engine.Reset();
            _playback.Clear();
            _playbackTimer.Stop();
            Highlight(-1);

            _suppress = true;
            foreach (ToggleButton toggle in _inputToggles)
            {
                toggle.IsChecked = false;
            }
            foreach (TextBox box in _inputBoxes)
            {
                box.Text = "0";
            }
            _suppress = false;

            RefreshUi(true);
        }

        private void ReloadButton_Click(object sender, RoutedEventArgs e)
        {
            LeaveEditMode(false);

            Action handler = ReloadRequested;
            if (handler != null)
            {
                handler();
            }
        }

        private void SpeedBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress)
            {
                return;
            }

            switch (SpeedBox.SelectedIndex)
            {
                case 1: _intervalMs = 500; break;
                case 2: _intervalMs = 1000; break;
                case 3: _intervalMs = 2000; break;
                default: _intervalMs = 200; break;
            }

            if (_running)
            {
                _cycleTimer.Interval = TimeSpan.FromMilliseconds(_intervalMs);
            }
        }

        private void ExampleBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress)
            {
                return;
            }

            int index = ExampleBox.SelectedIndex - 1;
            if (index < 0 || index >= ExampleCodes.Length)
            {
                return;
            }

            LeaveEditMode(false);
            LoadProgram(ExampleCodes[index]);
        }

        private void InputToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppress || _engine == null)
            {
                return;
            }

            ToggleButton toggle = sender as ToggleButton;
            if (toggle == null)
            {
                return;
            }

            _engine.SetBoolInput((string)toggle.Tag, toggle.IsChecked == true);
            if (!_running)
            {
                ScanOnce(180);
            }
        }

        private void InputNumber_Changed(object sender, TextChangedEventArgs e)
        {
            if (_suppress || _engine == null)
            {
                return;
            }

            TextBox box = sender as TextBox;
            if (box == null)
            {
                return;
            }

            string text = box.Text.Trim();
            if (text.Length == 0)
            {
                return;
            }

            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return;
            }

            _engine.SetNumberInput((string)box.Tag, value);
            if (!_running)
            {
                ScanOnce(180);
            }
        }

        private void CycleTimer_Tick(object sender, EventArgs e)
        {
            Cycle();
        }

        private void Cycle()
        {
            if (_engine == null)
            {
                return;
            }

            try
            {
                List<int> trace = _engine.Scan(_intervalMs);
                RefreshUi(false);
                PlayTrace(trace, 50);
            }
            catch (Exception ex)
            {
                StopRunning();
                SetStatus("执行时出错:" + ex.Message, true);
            }
        }

        private void ScanOnce(int perLineMs)
        {
            if (_engine == null)
            {
                return;
            }

            try
            {
                List<int> trace = _engine.Scan(_intervalMs);
                RefreshUi(false);
                PlayTrace(trace, perLineMs);
            }
            catch (Exception ex)
            {
                SetStatus("执行时出错:" + ex.Message, true);
            }
        }

        private void StopRunning()
        {
            _running = false;
            _cycleTimer.Stop();
            RunButton.Content = "运行";
        }

        // ------------------------------------------------------------ 行高亮动画

        private void PlayTrace(List<int> trace, int perLineMs)
        {
            _playback.Clear();
            foreach (int line in trace)
            {
                if (line > 0 && line <= _lineItems.Count)
                {
                    _playback.Enqueue(line);
                }
            }

            if (_playback.Count == 0)
            {
                return;
            }

            _playbackTimer.Stop();
            _playbackTimer.Interval = TimeSpan.FromMilliseconds(perLineMs);
            _playbackTimer.Start();
        }

        private void PlaybackTimer_Tick(object sender, EventArgs e)
        {
            if (_playback.Count == 0)
            {
                _playbackTimer.Stop();
                return;
            }

            Highlight(_playback.Dequeue());
        }

        private void Highlight(int line)
        {
            if (_currentLine == line)
            {
                return;
            }

            if (_currentLine >= 1 && _currentLine <= _lineItems.Count)
            {
                _lineItems[_currentLine - 1].IsCurrent = false;
            }

            _currentLine = line;

            if (line >= 1 && line <= _lineItems.Count)
            {
                SimLineVm item = _lineItems[line - 1];
                item.IsCurrent = true;
                SimCodeList.ScrollIntoView(item);
            }
        }

        private void SetStatus(string text, bool isError)
        {
            SimStatusText.Text = text;
            SimStatusText.Foreground = new SolidColorBrush(isError
                ? Color.FromRgb(0xB4, 0x23, 0x18)
                : Color.FromRgb(0x6B, 0x72, 0x80));
        }
    }
}

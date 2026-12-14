using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using TiaOpennessController;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 「全能 AI」页:把软件里已有的能力包装成工具,由模型通过 function calling 直接执行。
    /// 这一页不是聊天建议,而是真的会生成代码、建变量表、写入并编译、建 OB1、画梯形图。
    /// </summary>
    public partial class MainWindow
    {
        private const string AgentSystemPrompt =
            "你是桌面软件「LogicVerse 逻域」里的全能 AI 助手。你不只是回答问题,你可以直接调用软件提供的工具把事情做完。\n" +
            "工作方式:\n" +
            "1. 能动手就动手:用户要生成/修改/写入代码、建变量表、建 OB1、画梯形图、跑演练时,直接调用对应工具,不要只给步骤。\n" +
            "2. 工具调用前软件会自动向用户确认写入类操作;用户拒绝时,你再说明被拒绝,不要重复硬闯。\n" +
            "3. 生成代码后先检查;写入编译失败时,根据工具返回的编译错误修正代码,再重试一次;仍失败就如实报告错误。\n" +
            "4. 只使用真实存在的工具,不要编造工具名、参数或执行结果;不要把没执行的操作说成已经完成。\n" +
            "5. 最终答复用中文,先说做完了什么、结果如何,再说下一步;不要贴大段完整代码,代码已经在软件里了。\n" +
            "6. 下载到真机、在线监控、强制变量这类 Openness 做不到的事,明确说需要在博途里手动做。\n" +
            "7. 你也可以操控整台 Windows 电脑:启动程序、打开文件/网址、输入文字、快捷键、鼠标、窗口切换、\n" +
            "   读前台窗口文本、截图、剪贴板、文件读写、PowerShell、结束进程。\n" +
            "8. 操作电脑时先 list_windows 找目标窗口。窗口参数(activate_window 的 title、type_text/read_screen 的 window)\n" +
            "   可以写标题片段、进程名(如 notepad)或 PID,匹配不到时会返回当前可见窗口列表。\n" +
            "   输入中文或长文本用 type_text 并带上 window(会先切到该窗口),不要靠 mouse_click 抢焦点;坐标点错会点到别的窗口。\n" +
            "9. 你看不到截图的图像内容,截图只是给用户看/存档;你的眼睛是 read_screen(带 window 可读指定窗口,包括记事本正文)和 list_windows。\n" +
            "10. 命令、覆盖写文件、删除、杀进程会弹窗确认;用户拒绝就停止,不要换个命令硬闯。\n" +
            "    禁止提权/绕过 UAC/修改系统安全设置;不做用户没要求的删除、关机、重装类操作。\n" +
            "11. 目标达成后立刻用文字总结并结束本轮,不要为了“再确认一下”反复调用工具;\n" +
            "    工具已经返回成功就说明做完了,最多再做一次必要的读取验证。\n" +
            "12. 运行权限:任务需要管理员权限(安装软件、改服务/注册表、访问受保护目录)而当前是普通权限时,\n" +
            "    先告诉用户点击「全能AI」页右侧「以管理员重启」并在 UAC 中允许,重启后再继续;\n" +
            "    不要尝试在 PowerShell 里自行提权或绕开该按钮。已经是管理员时可直接执行这些操作。\n" +
            "13. 每轮消息里的【梯形图页当前梯形图】就是用户刚生成的那张图(含要求、变量表、梯级说明、等效 SCL)。\n" +
            "    用户说“看不懂”“帮我讲讲”“解说一下刚刚生成的梯形图”时,直接按梯级逐级解释:\n" +
            "    先说整体做什么,再讲每一级里触点怎么接通、定时器/计数器/置位复位怎么动作,最后点出输出条件;\n" +
            "    这种讲解请求不要重新调用 generate_ladder,也不要重画。\n" +
            "14. 用户发来图片或 PDF 时,先读懂图里的设备、I/O 点位和动作要求再回答或动手;看不清的地方明确说出假设。";

        /// <summary>当前会话的工具调用循环。</summary>
        private AgentRunner _agentRunner;

        /// <summary>当前会话(消息、执行记录、token 统计),自动保存到 sessions 目录。</summary>
        private AgentSession _agentSession;
        private readonly StringBuilder _agentSteps = new StringBuilder();
        private bool _loadingAgentSession;
        private bool _agentHasPlaceholder;
        private DateTime _agentTurnStart;

        /// <summary>停止按钮用;每次发送新建一个。</summary>
        private CancellationTokenSource _agentCancellation;

        private readonly object _agentToolsJsonLock = new object();
        private string _agentToolsJson;

        /// <summary>「正在思考」三个小圆点的循环动画。</summary>
        private Storyboard _agentThinkingStoryboard;

        // ============================================================ 界面事件

        /// <summary>本轮是否在执行;发送/停止共用一个按钮。</summary>
        private bool _agentBusy;

        private static readonly SolidColorBrush AgentStopBrush =
            new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));

        private void AgentInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                StopAgentTurn();
                return;
            }

            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                NewAgentSession();
                return;
            }

            if (e.Key != Key.Enter || Keyboard.Modifiers == ModifierKeys.Shift)
            {
                return;
            }

            e.Handled = true;
            AgentSendButton_Click(sender, e);
        }

        private async void AgentSendButton_Click(object sender, RoutedEventArgs e)
        {
            if (_agentBusy)
            {
                StopAgentTurn();
                return;
            }

            string question = AgentInputBox.Text.Trim();
            List<string> attachmentPaths = AttachmentPaths(_agentAttachments);
            if (question.Length == 0 && attachmentPaths.Count == 0)
            {
                return;
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            // 附件在发送前统一转成图片(照片原样压缩,PDF 逐页渲染)
            List<string> images;
            try
            {
                if (attachmentPaths.Count > 0)
                {
                    AgentStatusText.Text = "正在读取附件…";
                }

                images = await Task.Run(() => AttachmentSupport.BuildDataUrls(attachmentPaths));
            }
            catch (Exception ex)
            {
                AgentStatusText.Text = "附件读取失败。";
                MessageBox.Show(this, "附件读取失败 —— " + ex.Message, "附件读取失败",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 只发附件、不写字时,给模型一句默认交代
            if (question.Length == 0)
            {
                question = "看看我发的附件,先说明里面是什么内容,再按需要帮我处理。";
            }

            EnsureAgentSession();
            _agentCancellation = new CancellationTokenSource();
            if (_agentRunner == null)
            {
                _agentRunner = new AgentRunner(config, AgentSystemPrompt, BuildAgentContext(), BuildAgentToolsJson(),
                    ExecuteAgentToolAsync, AppendAgentStep, _agentCancellation.Token);
                SeedAgentRunnerHistory(_agentRunner);
            }
            else
            {
                _agentRunner.ResetCancellation(_agentCancellation.Token, config);
            }

            // 每轮把最新的软件状态附在用户消息里,模型不用猜当前项目/代码/编译结果
            string questionForModel = "【当前软件状态】\n" + BuildAgentContext() +
                                     "\n\n【用户需求】\n" + AttachmentSupport.AppendAttachmentNote(question, images.Count);

            AgentInputBox.Clear();
            AppendAgentChat("user", question);
            _agentTurnStart = DateTime.Now;
            SetAgentBusyUi(true);
            AgentStatusText.Text = "AI 正在思考并执行,过程中会调用软件功能...";
            StartAgentThinking("AI 正在思考");

            try
            {
                string answer = await _agentRunner.SendAsync(questionForModel, images);
                AppendAgentChat("assistant", string.IsNullOrWhiteSpace(answer) ? "(没有返回文字)" : answer);
                _agentSession.PromptTokens += _agentRunner.LastPromptTokens;
                _agentSession.CompletionTokens += _agentRunner.LastCompletionTokens;
                _agentSession.ToolCalls += _agentRunner.LastToolCalls;
                AgentStatusText.Text = "本轮完成" + BuildAgentStatsText();
                Log("全能 AI 完成一轮: " + question);
            }
            catch (OperationCanceledException)
            {
                AppendAgentChat("assistant", "已按你的要求停止。");
                AgentStatusText.Text = "已停止。";
                Log("全能 AI 本轮被用户停止。");
            }
            catch (Exception ex)
            {
                AppendAgentChat("assistant", "执行失败 —— " + ex.Message);
                AgentStatusText.Text = "执行失败。";
                Log("全能 AI 执行失败: " + ex.Message);
            }
            finally
            {
                StopAgentThinking();
                SetAgentBusyUi(false);
                ClearAgentAttachments();
                SaveCurrentAgentSession();
                RefreshAgentContextText();
                AgentInputBox.Focus();
                FlashAgentWindowIfInactive();
            }
        }

        /// <summary>发送完清空附件列表,避免下一轮重复带上同一批图。</summary>
        private void ClearAgentAttachments()
        {
            if (_agentAttachments.Count == 0)
            {
                return;
            }

            _agentAttachments.Clear();
            AgentAttachmentsList.Visibility = Visibility.Collapsed;
            AgentAttachHint.Text = "可以直接发照片或图纸 PDF,例:照这张图把程序写出来";
        }

        /// <summary>发送按钮的唯一状态切换:发送 ↔ 停止。</summary>
        private void SetAgentBusyUi(bool busy)
        {
            _agentBusy = busy;
            AgentSendButton.Content = busy ? "停止" : "发送";
            AgentSendButton.IsEnabled = true;
            AgentSendButton.ToolTip = busy ? "点一下停止当前执行(Esc)" : "Enter 发送";
            if (busy)
            {
                AgentSendButton.Background = AgentStopBrush;
                AgentSendButton.Foreground = Brushes.White;
            }
            else
            {
                AgentSendButton.ClearValue(Control.BackgroundProperty);
                AgentSendButton.ClearValue(Control.ForegroundProperty);
            }
        }

        private void StopAgentTurn()
        {
            if (!_agentBusy || _agentCancellation == null)
            {
                return;
            }

            _agentCancellation.Cancel();
            // 同时中断正在进行的接口请求,不必等它自然超时
            LlmClient.CancelActiveRequest();
            AgentStatusText.Text = "正在停止…";
            AgentThinkingText.Text = "正在停止…";
            AgentSendButton.Content = "停止中";
            AgentSendButton.IsEnabled = false;
        }

        // ============================================================ 顶部余额

        private bool _balanceLoading;
        private bool _balanceFailureLogged;
        private DispatcherTimer _balanceTimer;
        private int _balanceFailures;

        /// <summary>启动时加载余额;未配置只显示状态,不发起请求。</summary>
        private void LoadApiBalance()
        {
            if (BalanceText == null)
            {
                return;
            }

            if (_settings == null || !_settings.IsConfigured)
            {
                ApplyBalanceResult(new ApiBalanceResult
                {
                    Ok = false,
                    Supported = false,
                    Text = "未配置 Key",
                    Detail = "点「AI 设置」填写接口地址和 Key 后可查询余额。"
                });
                return;
            }

            RefreshApiBalance();

            if (_balanceTimer == null)
            {
                _balanceTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
                _balanceTimer.Tick += delegate { RefreshApiBalance(); };
                _balanceTimer.Start();
            }
        }

        /// <summary>后台查询余额,不阻塞界面;不记录 Key。</summary>
        private async void RefreshApiBalance()
        {
            if (_balanceLoading || BalanceText == null || _settings == null || !_settings.IsConfigured)
            {
                return;
            }

            _balanceLoading = true;
            BalanceText.Text = "查询中…";
            BalanceDot.Fill = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));

            LlmSettings snapshot = _settings.Clone();
            ApiBalanceResult result = await Task.Run(() => ApiBalance.Query(snapshot));

            _balanceLoading = false;
            ApplyBalanceResult(result);
        }

        private void ApplyBalanceResult(ApiBalanceResult result)
        {
            if (BalanceText == null || result == null)
            {
                return;
            }

            BalanceText.Text = result.Text;
            BalanceDot.Fill = new SolidColorBrush(result.Ok
                ? Color.FromRgb(0x22, 0xC5, 0x5E)
                : result.Supported ? Color.FromRgb(0xF5, 0x9E, 0x0B) : Color.FromRgb(0x94, 0xA3, 0xB8));

            string detail = string.IsNullOrWhiteSpace(result.Detail) ? "余额状态" : result.Detail;
            BalanceChip.ToolTip = detail + Environment.NewLine + "点击刷新。";
            System.Windows.Automation.AutomationProperties.SetHelpText(BalanceChip, detail);

            if (!result.Ok && !_balanceFailureLogged)
            {
                _balanceFailureLogged = true;
                Log("余额查询失败: " + result.Text + " " + detail);
            }

            // 连续失败时逐步拉长轮询间隔(10→20→40→最多 60 分钟),避免反复打无效请求
            if (result.Ok)
            {
                _balanceFailures = 0;
                if (_balanceTimer != null)
                {
                    _balanceTimer.Interval = TimeSpan.FromMinutes(10);
                }
            }
            else if (_balanceFailures < 3)
            {
                _balanceFailures++;
                if (_balanceTimer != null)
                {
                    _balanceTimer.Interval = TimeSpan.FromMinutes(10 * Math.Pow(2, _balanceFailures));
                }
            }
            else if (_balanceTimer != null)
            {
                _balanceTimer.Interval = TimeSpan.FromMinutes(60);
            }
        }

        private void BalanceChip_Click(object sender, MouseButtonEventArgs e)
        {
            RefreshApiBalance();
        }

        // ============================================================ 运行权限

        /// <summary>显示当前是否以管理员身份运行,并提供手动提权入口。</summary>
        private void LoadAgentElevation()
        {
            if (AgentAdminStateText == null)
            {
                return;
            }

            bool elevated = AgentElevation.IsElevated;
            AgentAdminStateText.Text = AgentElevation.StateText;
            AgentAdminStateText.Foreground = new SolidColorBrush(elevated
                ? Color.FromRgb(0x15, 0x80, 0x3D)
                : Color.FromRgb(0x47, 0x55, 0x69));
            AgentAdminDot.Fill = new SolidColorBrush(elevated
                ? Color.FromRgb(0x22, 0xC5, 0x5E)
                : Color.FromRgb(0xF5, 0x9E, 0x0B));
            AgentElevateButton.Visibility = elevated ? Visibility.Collapsed : Visibility.Visible;
        }

        private void AgentElevateButton_Click(object sender, RoutedEventArgs e)
        {
            if (AgentElevation.IsElevated)
            {
                MessageBox.Show(this, "当前已经是管理员权限。", "运行权限",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                LoadAgentElevation();
                return;
            }

            string message;
            if (!AgentElevation.TryRestartElevated(out message))
            {
                MessageBox.Show(this, message, "提权未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AgentStatusText.Text = "正在以管理员身份重启,请在 UAC 弹窗中允许...";
            AgentElevateButton.IsEnabled = false;
            Log("用户请求以管理员身份重启");
            AgentSafetyGate.Audit("allow", "用户手动请求管理员重启");

            DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            timer.Tick += delegate
            {
                timer.Stop();
                Application.Current.Shutdown();
            };
            timer.Start();
        }

        private void AgentResetSafetyButton_Click(object sender, RoutedEventArgs e)
        {
            AgentSafetyGate.ClearSessionApprovals();
            AgentStatusText.Text = "已恢复每次确认,本次运行内记住的授权已清除。";
        }

        // ============================================================ 思考动效

        private void StartAgentThinking(string text)
        {
            if (AgentThinkingPanel == null)
            {
                return;
            }

            AgentThinkingText.Text = string.IsNullOrEmpty(text) ? "AI 正在思考" : text;
            AgentThinkingPanel.Visibility = Visibility.Visible;

            if (_agentThinkingStoryboard == null)
            {
                Storyboard storyboard = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
                FrameworkElement[] dots = { AgentDot1, AgentDot2, AgentDot3 };
                for (int i = 0; i < dots.Length; i++)
                {
                    DoubleAnimation animation = new DoubleAnimation(0.2, 1.0, TimeSpan.FromMilliseconds(520));
                    animation.AutoReverse = true;
                    animation.RepeatBehavior = RepeatBehavior.Forever;
                    animation.BeginTime = TimeSpan.FromMilliseconds(i * 170);
                    Storyboard.SetTarget(animation, dots[i]);
                    Storyboard.SetTargetProperty(animation, new PropertyPath("Opacity"));
                    storyboard.Children.Add(animation);
                }

                _agentThinkingStoryboard = storyboard;
            }

            _agentThinkingStoryboard.Begin();
        }

        private void StopAgentThinking()
        {
            if (_agentThinkingStoryboard != null)
            {
                _agentThinkingStoryboard.Stop();
            }

            if (AgentThinkingPanel != null)
            {
                AgentThinkingPanel.Visibility = Visibility.Collapsed;
            }

            if (AgentDot1 != null)
            {
                AgentDot1.Opacity = 1.0;
                AgentDot2.Opacity = 1.0;
                AgentDot3.Opacity = 1.0;
            }
        }

        private void AgentInputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (AgentInputHint == null)
            {
                return;
            }

            AgentInputHint.Visibility = string.IsNullOrEmpty(AgentInputBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void AgentInputBox_FocusChanged(object sender, RoutedEventArgs e)
        {
            if (AgentInputBorder == null)
            {
                return;
            }

            bool focused = AgentInputBox.IsKeyboardFocusWithin;
            AgentInputBorder.BorderBrush = new SolidColorBrush(focused
                ? Color.FromRgb(0x25, 0x63, 0xEB)
                : Color.FromRgb(0xD7, 0xDE, 0xE8));
        }

        // ============================================================ 会话管理

        /// <summary>启动时恢复最近的会话;没有就新建一个空白会话。</summary>
        private void InitializeAgentSessions()
        {
            if (AgentSessionCombo == null || AgentChatPanel == null)
            {
                return;
            }

            List<AgentSessionInfo> sessions = AgentSessionStore.List();
            if (sessions.Count > 0)
            {
                LoadAgentSession(sessions[0].Id);
            }
            else
            {
                NewAgentSession();
            }

            RefreshAgentSessionCombo();
        }

        private void AgentSessionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingAgentSession || AgentSessionCombo == null)
            {
                return;
            }

            AgentSessionInfo info = AgentSessionCombo.SelectedItem as AgentSessionInfo;
            if (info == null || string.IsNullOrEmpty(info.Id))
            {
                return;
            }

            if (_agentSession != null && info.Id == _agentSession.Id)
            {
                return;
            }

            LoadAgentSession(info.Id);
        }

        private void AgentNewSessionButton_Click(object sender, RoutedEventArgs e)
        {
            NewAgentSession();
        }

        private void AgentDeleteSessionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_agentSession == null)
            {
                return;
            }

            if (_agentSession.Messages.Count > 0 &&
                MessageBox.Show(this, "删除当前会话?会话内容会从磁盘移除,无法恢复。", "删除会话",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            CancelAgentRun();
            AgentSessionStore.Delete(_agentSession.Id);
            _agentSession = null;
            NewAgentSession();
            AgentStatusText.Text = "会话已删除。";
        }

        /// <summary>停止正在跑的这一轮;清空会话时复用。</summary>
        private void CancelAgentRun()
        {
            if (_agentCancellation != null)
            {
                _agentCancellation.Cancel();
            }
        }

        private void NewAgentSession()
        {
            CancelAgentRun();
            _agentRunner = null;
            _agentSteps.Length = 0;
            _agentSession = new AgentSession
            {
                Id = AgentSessionStore.NewId(),
                Title = "新会话",
                Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };

            StopAgentThinking();
            SetAgentBusyUi(false);
            RenderAgentSession();
            RefreshAgentSessionCombo();
            RefreshAgentContextText();
            AgentStatusText.Text = "新会话已开始。";
            if (AgentInputBox != null)
            {
                AgentInputBox.Focus();
            }
        }

        private void LoadAgentSession(string id)
        {
            AgentSession loaded = AgentSessionStore.Load(id);
            if (loaded == null)
            {
                return;
            }

            CancelAgentRun();
            _agentRunner = null;
            _agentSession = loaded;
            _agentSteps.Length = 0;
            if (!string.IsNullOrEmpty(loaded.Steps))
            {
                _agentSteps.Append(loaded.Steps);
                if (!loaded.Steps.EndsWith(Environment.NewLine, StringComparison.Ordinal))
                {
                    _agentSteps.Append(Environment.NewLine);
                }
            }

            StopAgentThinking();
            SetAgentBusyUi(false);
            RenderAgentSession();
            RefreshAgentContextText();
            AgentStatusText.Text = string.Format("已载入会话「{0}」,共 {1} 条消息。",
                loaded.Title, loaded.Messages.Count);
        }

        private void EnsureAgentSession()
        {
            if (_agentSession == null)
            {
                _agentSession = new AgentSession
                {
                    Id = AgentSessionStore.NewId(),
                    Title = "新会话",
                    Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                };
            }
        }

        /// <summary>新建的 runner 带上当前会话的历史,切换会话后能接着聊。</summary>
        private void SeedAgentRunnerHistory(AgentRunner runner)
        {
            if (runner == null || _agentSession == null || _agentSession.Messages.Count == 0)
            {
                return;
            }

            List<KeyValuePair<string, string>> history = new List<KeyValuePair<string, string>>();
            foreach (AgentChatMessage message in _agentSession.Messages)
            {
                history.Add(new KeyValuePair<string, string>(message.Role, message.Text));
            }

            runner.SeedHistory(history);
        }

        /// <summary>保存当前会话;没有内容就不落盘,避免产生一堆空文件。</summary>
        private void SaveCurrentAgentSession()
        {
            if (_agentSession == null || _agentSession.Messages.Count == 0)
            {
                return;
            }

            _agentSession.Steps = _agentSteps.ToString();
            AgentSessionStore.Save(_agentSession);
            RefreshAgentSessionCombo();
        }

        private void RefreshAgentSessionCombo()
        {
            if (AgentSessionCombo == null)
            {
                return;
            }

            _loadingAgentSession = true;
            try
            {
                AgentSessionCombo.Items.Clear();
                List<AgentSessionInfo> sessions = AgentSessionStore.List();
                AgentSessionInfo current = null;

                // 当前会话还没保存过(空会话或刚发第一条),先放进列表里,避免选中项丢失
                if (_agentSession != null && _agentSession.Messages.Count > 0)
                {
                    bool exists = false;
                    foreach (AgentSessionInfo item in sessions)
                    {
                        if (item.Id == _agentSession.Id)
                        {
                            exists = true;
                            break;
                        }
                    }

                    if (!exists)
                    {
                        sessions.Insert(0, new AgentSessionInfo
                        {
                            Id = _agentSession.Id,
                            Title = _agentSession.Title,
                            Updated = _agentSession.Updated
                        });
                    }
                }

                foreach (AgentSessionInfo item in sessions)
                {
                    AgentSessionCombo.Items.Add(item);
                    if (_agentSession != null && item.Id == _agentSession.Id)
                    {
                        current = item;
                    }
                }

                AgentSessionCombo.SelectedItem = current;
                AgentSessionCombo.IsEnabled = sessions.Count > 0;
            }
            finally
            {
                _loadingAgentSession = false;
            }
        }

        /// <summary>标题取第一句用户需求,太长的截断。</summary>
        private static string MakeSessionTitle(string text)
        {
            string title = (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            if (title.Length == 0)
            {
                return "新会话";
            }

            return title.Length > 24 ? title.Substring(0, 24) + "…" : title;
        }

        // ============================================================ 消息渲染

        private void RenderAgentSession()
        {
            if (AgentChatPanel == null)
            {
                return;
            }

            AgentChatPanel.Children.Clear();
            _agentHasPlaceholder = false;

            if (_agentSession == null || _agentSession.Messages.Count == 0)
            {
                ShowAgentChatEmptyState();
            }
            else
            {
                foreach (AgentChatMessage message in _agentSession.Messages)
                {
                    AddAgentMessageBubble(message.Role, message.Text, message.Time);
                }
            }

            if (AgentStepsBox != null)
            {
                AgentStepsBox.Text = string.IsNullOrEmpty(_agentSession == null ? null : _agentSession.Steps)
                    ? "执行记录会显示在这里:调用了哪个工具、参数是什么、返回了什么。"
                    : _agentSession.Steps;
                AgentStepsBox.ScrollToEnd();
            }

            ScrollAgentChatToEnd();
        }

        private void ShowAgentChatEmptyState()
        {
            if (AgentChatPanel == null)
            {
                return;
            }

            AgentChatPanel.Children.Clear();

            StackPanel panel = new StackPanel { Margin = new Thickness(8, 22, 8, 22) };
            panel.Children.Add(new TextBlock
            {
                Text = "还没有对话",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69)),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            panel.Children.Add(new TextBlock
            {
                Text = "在下面描述你要做的事,我会直接执行,并把每一步工具调用记在右侧。",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = 420
            });

            AgentChatPanel.Children.Add(panel);
            _agentHasPlaceholder = true;
        }

        /// <summary>追加一条消息到界面和当前会话。</summary>
        private void AppendAgentChat(string role, string text)
        {
            EnsureAgentSession();

            bool user = string.Equals(role, "user", StringComparison.OrdinalIgnoreCase);
            string time = DateTime.Now.ToString("HH:mm");
            string content = text ?? string.Empty;

            _agentSession.Messages.Add(new AgentChatMessage
            {
                Role = user ? "user" : "assistant",
                Text = content,
                Time = time
            });

            if (user && (string.IsNullOrEmpty(_agentSession.Title) || _agentSession.Title == "新会话"))
            {
                _agentSession.Title = MakeSessionTitle(content);
            }

            AddAgentMessageBubble(_agentSession.Messages[_agentSession.Messages.Count - 1].Role, content, time);
            RefreshAgentContextText();
        }

        private void AddAgentMessageBubble(string role, string text, string time)
        {
            if (AgentChatPanel == null)
            {
                return;
            }

            if (_agentHasPlaceholder)
            {
                AgentChatPanel.Children.Clear();
                _agentHasPlaceholder = false;
            }

            bool user = string.Equals(role, "user", StringComparison.OrdinalIgnoreCase);
            double available = AgentChatScroll != null && AgentChatScroll.ActualWidth > 200
                ? AgentChatScroll.ActualWidth
                : 820;

            Border bubble = new Border
            {
                Background = user
                    ? new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB))
                    : new SolidColorBrush(Colors.White),
                BorderBrush = user
                    ? new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB))
                    : new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
                BorderThickness = new Thickness(user ? 0 : 1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 8, 11, 7),
                MaxWidth = Math.Max(300, available - 110),
                HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 4)
            };

            StackPanel content = new StackPanel();

            if (!user)
            {
                StackPanel head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(new TextBlock
                {
                    Text = "AI 助手",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8))
                });
                head.Children.Add(new TextBlock
                {
                    Text = time,
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                    Margin = new Thickness(7, 0, 0, 0)
                });
                content.Children.Add(head);
            }

            content.Children.Add(AgentMarkdown.Build(text, user));

            StackPanel actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 5, 0, 0),
                HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left
            };

            actions.Children.Add(CreateBubbleAction("复制", delegate { CopyAgentText(text); }, user));

            if (user)
            {
                actions.Children.Add(new TextBlock
                {
                    Text = time,
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xBF, 0xDB, 0xFE)),
                    Margin = new Thickness(8, 1, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                actions.Children.Add(CreateBubbleAction("重发", delegate { ResendAgentQuestion(text); }, user));
            }

            content.Children.Add(actions);
            bubble.Child = content;
            AgentChatPanel.Children.Add(bubble);

            ScrollAgentChatToEnd();
        }

        private TextBlock CreateBubbleAction(string label, MouseButtonEventHandler handler, bool user)
        {
            TextBlock action = new TextBlock
            {
                Text = label,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(user
                    ? Color.FromRgb(0xBF, 0xDB, 0xFE)
                    : Color.FromRgb(0x64, 0x74, 0x8B)),
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 1, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            action.MouseLeftButtonUp += handler;
            return action;
        }

        private void CopyAgentText(string text)
        {
            try
            {
                Clipboard.SetText(text ?? string.Empty);
                AgentStatusText.Text = "已复制到剪贴板。";
            }
            catch (Exception ex)
            {
                AgentStatusText.Text = "复制失败: " + ex.Message;
            }
        }

        private void ResendAgentQuestion(string text)
        {
            if (_agentBusy)
            {
                AgentStatusText.Text = "上一轮还在执行,结束后再重发。";
                return;
            }

            AgentInputBox.Text = text;
            AgentInputBox.Focus();
            AgentSendButton_Click(AgentSendButton, new RoutedEventArgs());
        }

        private void ScrollAgentChatToEnd()
        {
            if (AgentChatScroll == null)
            {
                return;
            }

            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (AgentChatScroll != null)
                {
                    AgentChatScroll.ScrollToEnd();
                }
            }), DispatcherPriority.Background);
        }

        /// <summary>右上角显示上下文规模,提醒用户什么时候该开新会话。</summary>
        private void RefreshAgentContextText()
        {
            if (AgentContextText == null)
            {
                return;
            }

            int count = _agentSession == null ? 0 : _agentSession.Messages.Count;
            int chars = 0;
            if (_agentSession != null)
            {
                foreach (AgentChatMessage message in _agentSession.Messages)
                {
                    chars += (message.Text ?? string.Empty).Length;
                }
            }

            AgentContextText.Text = count == 0
                ? "上下文 0"
                : string.Format("上下文 {0} 条 · {1}", count,
                    chars >= 1000 ? (chars / 1000.0).ToString("0.0") + "k 字" : chars + " 字");

            if (_agentSession != null)
            {
                AgentContextText.ToolTip = string.Format(
                    "会话累计: {0} tokens / {1} 次工具调用。\r\n上下文过大时发消息会自动丢弃最早的整轮对话。",
                    _agentSession.TotalTokens, _agentSession.ToolCalls);
            }
        }

        /// <summary>本轮统计,拼在状态栏文字后面。</summary>
        private string BuildAgentStatsText()
        {
            StringBuilder builder = new StringBuilder();

            if (_agentRunner != null)
            {
                builder.AppendFormat(" · {0} 轮 / {1} 次工具", _agentRunner.LastRounds, _agentRunner.LastToolCalls);
                int turnTokens = _agentRunner.LastPromptTokens + _agentRunner.LastCompletionTokens;
                if (turnTokens > 0)
                {
                    builder.AppendFormat(" · 本轮 {0} tokens", turnTokens);
                }
            }

            if (_agentSession != null && _agentSession.TotalTokens > 0)
            {
                builder.AppendFormat(" · 会话累计 {0} tokens", _agentSession.TotalTokens);
            }

            return builder.ToString();
        }

        /// <summary>窗口不在前台时闪任务栏,提醒用户这一轮跑完了。</summary>
        private void FlashAgentWindowIfInactive()
        {
            if (!IsActive)
            {
                IntPtr handle = new WindowInteropHelper(this).Handle;
                if (handle == IntPtr.Zero)
                {
                    return;
                }

                FLASHWINFO info = new FLASHWINFO
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(FLASHWINFO)),
                    hwnd = handle,
                    dwFlags = FLASHW_TRAY | FLASHW_TIMERNOFG,
                    uCount = 3,
                    dwTimeout = 0
                };
                FlashWindowEx(ref info);
            }
        }

        private const uint FLASHW_TRAY = 0x00000002;
        private const uint FLASHW_TIMERNOFG = 0x0000000C;

        [StructLayout(LayoutKind.Sequential)]
        private struct FLASHWINFO
        {
            public uint cbSize;
            public IntPtr hwnd;
            public uint dwFlags;
            public uint uCount;
            public uint dwTimeout;
        }

        [DllImport("user32.dll")]
        private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

        /// <summary>打开全能 AI 页时,刷新一下状态提示。</summary>
        private void RefreshAgentStatus()
        {
            if (AgentStatusText == null)
            {
                return;
            }

            AgentStatusText.Text = _settings.IsConfigured
                ? "就绪,直接下指令。"
                : "未配置 AI 接口,请点右上角「AI 设置」。";
        }

        private void AppendAgentStep(string text)
        {
            if (text == null)
            {
                return;
            }

            _agentSteps.AppendLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text);

            if (AgentThinkingPanel != null && AgentThinkingPanel.Visibility == Visibility.Visible)
            {
                if (text.StartsWith("→ 执行: ", StringComparison.Ordinal))
                {
                    string name = text.Substring(6);
                    int cut = name.IndexOf('(');
                    if (cut > 0)
                    {
                        name = name.Substring(0, cut);
                    }

                    AgentThinkingText.Text = "正在执行 " + name.Trim();
                }
                else if (text.StartsWith("← 结果", StringComparison.Ordinal))
                {
                    AgentThinkingText.Text = "AI 正在思考";
                }
            }

            if (AgentStepsBox.Text.StartsWith("执行记录会显示", StringComparison.Ordinal))
            {
                AgentStepsBox.Text = string.Empty;
            }
            else if (AgentStepsBox.Text.Length > 0)
            {
                AgentStepsBox.AppendText(Environment.NewLine);
            }

            AgentStepsBox.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text);
            AgentStepsBox.ScrollToEnd();
        }

        // ============================================================ 工具注册

        /// <summary>当前软件的完整状态,作为系统提示的一部分交给模型。</summary>
        private string BuildAgentContext()
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine(BuildAppContext());
            builder.AppendLine("【全能 AI 可用能力】");
            builder.AppendLine("- 打开项目(open_project)、查看状态/代码/日志/块列表");
            builder.AppendLine("- 生成或改写 SCL(generate_scl / set_scl)");
            builder.AppendLine("- 按 SCL 的接口变量建 PLC 变量表(generate_tags)");
            builder.AppendLine("- 写入当前代码并编译(write_and_compile,可选保存项目)");
            builder.AppendLine("- 项目里没有 OB1 时新建并加入调用(create_ob1_call)");
            builder.AppendLine("- 生成梯形图(generate_ladder)、把梯形图变量写进变量表(write_ladder_tags)、跑梯形图演练(simulate_ladder)");
            builder.AppendLine("- 上线检查(run_check)");
            builder.AppendLine("【电脑操控能力(已开启)】");
            builder.AppendLine("- 启动程序/打开文件/打开网址(open_app / open_path / open_url)");
            builder.AppendLine("- 输入文字、发送快捷键、移动/点击鼠标(type_text / press_keys / mouse_move / mouse_click)");
            builder.AppendLine("- 列窗口/切窗口/读前台窗口文本(list_windows / activate_window / read_screen)");
            builder.AppendLine("- 截图、读/写剪贴板(screenshot / clipboard_get / clipboard_set)");
            builder.AppendLine("- 文件浏览/读取/写入/删除(file_list / file_read_text / file_write_text / file_delete)");
            builder.AppendLine("- 执行 PowerShell(run_powershell)、结束进程(kill_process)、等待(wait)");
            builder.AppendLine("危险操作会弹窗确认,不可撤销操作二次确认;审计日志在 %APPDATA%\\LogicVerse\\agent-audit.log。");
            builder.AppendLine("运行权限: " + AgentElevation.StateText +
                (AgentElevation.IsElevated
                    ? "(AI 的命令、文件、注册表、服务操作以管理员身份执行)"
                    : "(需要管理员时,提示用户点「全能AI」页右侧的「以管理员重启」,不要自行提权)"));
            return builder.ToString();
        }

        private string BuildAgentToolsJson()
        {
            lock (_agentToolsJsonLock)
            {
                if (_agentToolsJson != null)
                {
                    return _agentToolsJson;
                }

                _agentToolsJson = @"[
  {""type"":""function"",""function"":{""name"":""get_status"",""description"":""读取当前软件状态:项目、PLC、当前代码、编译/变量表/检查结果。"",""parameters"":{""type"":""object"",""properties"":{}}}},
  {""type"":""function"",""function"":{""name"":""get_current_scl"",""description"":""读取编写页当前完整的 SCL 代码。"",""parameters"":{""type"":""object"",""properties"":{}}}},
  {""type"":""function"",""function"":{""name"":""read_log"",""description"":""读取最近日志,用于排查写入/编译问题。"",""parameters"":{""type"":""object"",""properties"":{""lines"":{""type"":""integer"",""description"":""读取最后多少行,默认 30"",""minimum"":5,""maximum"":200}},""required"":[]}}},
  {""type"":""function"",""function"":{""name"":""list_blocks"",""description"":""列出当前项目里的设备和所有程序块。"",""parameters"":{""type"":""object"",""properties"":{}}}},
  {""type"":""function"",""function"":{""name"":""run_check"",""description"":""对当前 SCL 做一次上线检查,返回逐条问题与修改建议。"",""parameters"":{""type"":""object"",""properties"":{}}}},
  {""type"":""function"",""function"":{""name"":""generate_scl"",""description"":""按需求生成一段 SCL 并放进编写页预览框,不写入 PLC。"",""parameters"":{""type"":""object"",""properties"":{""requirement"":{""type"":""string"",""description"":""功能需求,写清输入/输出和动作""},""block_type"":{""type"":""string"",""description"":""块类型: AUTO / FB / FC / OB1 / OB100 / OB30 / DB"",""enum"":[""AUTO"",""FB"",""FC"",""OB1"",""OB100"",""OB30"",""DB""]}},""required"":[""requirement""]}}},
  {""type"":""function"",""function"":{""name"":""set_scl"",""description"":""用给定 SCL 替换编写页当前代码(只改预览,不写入 PLC)。"",""parameters"":{""type"":""object"",""properties"":{""code"":{""type"":""string"",""description"":""完整 SCL 源码,必须含 FUNCTION/FUNCTION_BLOCK/OB/DB 声明""}},""required"":[""code""]}}},
  {""type"":""function"",""function"":{""name"":""generate_tags"",""description"":""按当前 SCL 的 VAR_INPUT/VAR_OUTPUT 建 PLC 变量表;梯形图转出的 SCL 则写梯形图变量。"",""parameters"":{""type"":""object"",""properties"":{}}}},
  {""type"":""function"",""function"":{""name"":""write_and_compile"",""description"":""把编写页当前代码导入博途项目并编译;会先让用户确认。返回编译结果。"",""parameters"":{""type"":""object"",""properties"":{""save"":{""type"":""boolean"",""description"":""编译通过后是否保存项目,默认 false""}},""required"":[]}}},
  {""type"":""function"",""function"":{""name"":""create_ob1_call"",""description"":""项目里没有 OB1 时新建 OB1 并调用当前块;已有 OB1 时只返回调用代码,不改用户程序。"",""parameters"":{""type"":""object"",""properties"":{}}}},
  {""type"":""function"",""function"":{""name"":""generate_ladder"",""description"":""按控制要求生成一张梯形图,放在梯形图页供演练和转 SCL。"",""parameters"":{""type"":""object"",""properties"":{""requirement"":{""type"":""string"",""description"":""控制要求,含输入/输出地址和动作""}},""required"":[""requirement""]}}},
  {""type"":""function"",""function"":{""name"":""write_ladder_tags"",""description"":""把当前梯形图的 tags 写进 PLC 变量表;会先让用户确认。"",""parameters"":{""type"":""object"",""properties"":{}}}},
  {""type"":""function"",""function"":{""name"":""simulate_ladder"",""description"":""在本地软 PLC 上跑当前梯形图:可重置、给输入赋值、执行若干扫描周期,返回变量状态。"",""parameters"":{""type"":""object"",""properties"":{""reset"":{""type"":""boolean"",""description"":""是否先复位""},""inputs"":{""type"":""object"",""description"":""输入变量名到值的映射,布尔值写 true/false,数值写数字"",""additionalProperties"":true},""steps"":{""type"":""integer"",""description"":""扫描周期数,默认 1,最大 50"",""minimum"":1,""maximum"":50}},""required"":[]}}},
  {""type"":""function"",""function"":{""name"":""open_project"",""description"":""打开/接入一个 TIA 项目并选中第一个 PLC。"",""parameters"":{""type"":""object"",""properties"":{""path"":{""type"":""string"",""description"":""项目文件完整路径,如 C:\\项目\\项目1.ap15""}},""required"":[""path""]}}},
  {""type"":""function"",""function"":{""name"":""open_app"",""description"":""启动程序(如 notepad、calc、C:\\路径\\程序.exe),可带参数和工作目录。"",""parameters"":{""type"":""object"",""properties"":{""target"":{""type"":""string"",""description"":""程序名或完整路径""},""arguments"":{""type"":""string"",""description"":""启动参数,可空""},""working_directory"":{""type"":""string"",""description"":""工作目录,可空""}},""required"":[""target""]}}},
  {""type"":""function"",""function"":{""name"":""open_path"",""description"":""用默认程序打开文件、文件夹或盘符路径。"",""parameters"":{""type"":""object"",""properties"":{""path"":{""type"":""string"",""description"":""文件或文件夹路径""}},""required"":[""path""]}}},
  {""type"":""function"",""function"":{""name"":""open_url"",""description"":""用默认浏览器打开 http/https 网址。"",""parameters"":{""type"":""object"",""properties"":{""url"":{""type"":""string"",""description"":""完整网址""}},""required"":[""url""]}}},
  {""type"":""function"",""function"":{""name"":""type_text"",""description"":""向窗口输入文字,支持中文和长文本(经剪贴板粘贴)。window 可指定目标窗口(标题片段/进程名/PID),会先把该窗口切到前台;不填则输入到当前焦点窗口。"",""parameters"":{""type"":""object"",""properties"":{""text"":{""type"":""string"",""description"":""要输入的文字""},""window"":{""type"":""string"",""description"":""目标窗口:标题片段、进程名(如 notepad)或 PID,可空""}},""required"":[""text""]}}},
  {""type"":""function"",""function"":{""name"":""press_keys"",""description"":""向当前焦点窗口发送按键。用 SendKeys 语法:^c 表示 Ctrl+C,%{F4} 表示 Alt+F4,{ENTER} 回车;也接受 ctrl+c、alt+f4、ctrl+shift+s。不支持 Win 键和 Ctrl+Alt+Del。"",""parameters"":{""type"":""object"",""properties"":{""keys"":{""type"":""string"",""description"":""按键组合""}},""required"":[""keys""]}}},
  {""type"":""function"",""function"":{""name"":""mouse_move"",""description"":""把鼠标移动到屏幕坐标 (x,y),原点在左上角。"",""parameters"":{""type"":""object"",""properties"":{""x"":{""type"":""integer""},""y"":{""type"":""integer""}},""required"":[""x"",""y""]}}},
  {""type"":""function"",""function"":{""name"":""mouse_click"",""description"":""在屏幕坐标 (x,y) 单击或双击鼠标键。点击前通常先用 activate_window 让目标窗口在前台。"",""parameters"":{""type"":""object"",""properties"":{""x"":{""type"":""integer""},""y"":{""type"":""integer""},""button"":{""type"":""string"",""description"":""left/right/middle,默认 left"",""enum"":[""left"",""right"",""middle""]},""double"":{""type"":""boolean"",""description"":""是否双击,默认 false""}},""required"":[""x"",""y""]}}},
  {""type"":""function"",""function"":{""name"":""list_windows"",""description"":""列出当前所有可见窗口的 PID、进程名和标题,用于找目标窗口。"",""parameters"":{""type"":""object"",""properties"":{}}}},
  {""type"":""function"",""function"":{""name"":""activate_window"",""description"":""把窗口切换到前台(最小化的会先还原)。title 可以写窗口标题片段、进程名(如 notepad/notepad.exe)或 PID;匹配不到时返回当前可见窗口列表。"",""parameters"":{""type"":""object"",""properties"":{""title"":{""type"":""string"",""description"":""窗口标题片段、进程名或 PID""}},""required"":[""title""]}}},
  {""type"":""function"",""function"":{""name"":""read_screen"",""description"":""读取窗口的 UI 自动化文本(控件类型、名称、输入值、文本编辑器正文)。window 可指定窗口(标题片段/进程名/PID),不填则读前台窗口。看不到纯图像内容。"",""parameters"":{""type"":""object"",""properties"":{""window"":{""type"":""string"",""description"":""目标窗口:标题片段、进程名或 PID,可空""}},""required"":[]}}},
  {""type"":""function"",""function"":{""name"":""screenshot"",""description"":""截取整个屏幕保存为 PNG,返回路径给用户查看;模型本身看不到图像内容。"",""parameters"":{""type"":""object"",""properties"":{""path"":{""type"":""string"",""description"":""保存路径,可空;空则存到图片\\AI Agent""}},""required"":[]}}},
  {""type"":""function"",""function"":{""name"":""clipboard_get"",""description"":""读取剪贴板文本。"",""parameters"":{""type"":""object"",""properties"":{}}}},
  {""type"":""function"",""function"":{""name"":""clipboard_set"",""description"":""把文字写入剪贴板。"",""parameters"":{""type"":""object"",""properties"":{""text"":{""type"":""string""}},""required"":[""text""]}}},
  {""type"":""function"",""function"":{""name"":""wait"",""description"":""等待指定毫秒数(100~15000),用于等窗口加载。"",""parameters"":{""type"":""object"",""properties"":{""milliseconds"":{""type"":""integer"",""minimum"":100,""maximum"":15000}},""required"":[""milliseconds""]}}},
  {""type"":""function"",""function"":{""name"":""file_list"",""description"":""列出目录下的子目录和文件(最多 200 项)。"",""parameters"":{""type"":""object"",""properties"":{""path"":{""type"":""string""},""pattern"":{""type"":""string"",""description"":""通配符,如 *.txt,默认 *""}},""required"":[""path""]}}},
  {""type"":""function"",""function"":{""name"":""file_read_text"",""description"":""读取文本文件内容(最多 20000 字符,文件限 5MB)。"",""parameters"":{""type"":""object"",""properties"":{""path"":{""type"":""string""},""max_chars"":{""type"":""integer"",""description"":""最多读多少字符,默认 5000""}},""required"":[""path""]}}},
  {""type"":""function"",""function"":{""name"":""file_write_text"",""description"":""把文字写入文件,自动建目录;覆盖已有文件前会二次确认。"",""parameters"":{""type"":""object"",""properties"":{""path"":{""type"":""string""},""content"":{""type"":""string""},""overwrite"":{""type"":""boolean"",""description"":""是否允许覆盖已有文件,默认 false""}},""required"":[""path"",""content""]}}},
  {""type"":""function"",""function"":{""name"":""file_delete"",""description"":""删除文件或目录,不可撤销,会二次确认。"",""parameters"":{""type"":""object"",""properties"":{""path"":{""type"":""string""},""recursive"":{""type"":""boolean"",""description"":""目录是否递归删除,默认 false""}},""required"":[""path""]}}},
  {""type"":""function"",""function"":{""name"":""run_powershell"",""description"":""执行 PowerShell 命令,返回退出码和输出。不能提权;提权/格式化/磁盘分区等命令会被拦截。执行前会确认完整命令。"",""parameters"":{""type"":""object"",""properties"":{""command"":{""type"":""string""},""timeout_seconds"":{""type"":""integer"",""description"":""超时 5~300 秒,默认 30"",""minimum"":5,""maximum"":300},""working_directory"":{""type"":""string"",""description"":""工作目录,可空""}},""required"":[""command""]}}},
  {""type"":""function"",""function"":{""name"":""kill_process"",""description"":""按进程名或 PID 结束进程,会确认;系统关键进程会被拒绝。"",""parameters"":{""type"":""object"",""properties"":{""name_or_pid"":{""type"":""string"",""description"":""进程名(可带 .exe)或 PID""}},""required"":[""name_or_pid""]}}}
]";
                return _agentToolsJson;
            }
        }

        // ============================================================ 工具执行

        private async Task<string> ExecuteAgentToolAsync(string name, Dictionary<string, object> args)
        {
            switch ((name ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "get_status":
                    return AgentStatus();

                case "get_current_scl":
                    return string.IsNullOrWhiteSpace(SclPreviewBox.Text)
                        ? "编写页当前没有 SCL 代码。"
                        : SclPreviewBox.Text;

                case "read_log":
                    return AgentReadLog(GetAgentInt(args, "lines", 30));

                case "list_blocks":
                    return await AgentListBlocksAsync();

                case "run_check":
                    return AgentRunCheck();

                case "generate_scl":
                    return await AgentGenerateSclAsync(GetAgentString(args, "requirement"),
                        GetAgentString(args, "block_type"));

                case "set_scl":
                    return AgentSetScl(GetAgentString(args, "code"));

                case "generate_tags":
                    return await AgentGenerateTagsAsync();

                case "write_and_compile":
                    return await AgentWriteAndCompileAsync(GetAgentBool(args, "save", false));

                case "create_ob1_call":
                    return await AgentCreateOb1Async();

                case "generate_ladder":
                    return await AgentGenerateLadderAsync(GetAgentString(args, "requirement"));

                case "write_ladder_tags":
                    return await AgentWriteLadderTagsAsync();

                case "simulate_ladder":
                    return AgentSimulateLadder(args);

                case "open_project":
                    return await AgentOpenProjectAsync(GetAgentString(args, "path"));

                case "open_app":
                case "open_path":
                case "open_url":
                case "type_text":
                case "press_keys":
                case "mouse_move":
                case "mouse_click":
                case "list_windows":
                case "activate_window":
                case "read_screen":
                case "screenshot":
                case "clipboard_get":
                case "clipboard_set":
                case "wait":
                case "file_list":
                case "file_read_text":
                case "file_write_text":
                case "file_delete":
                case "run_powershell":
                case "kill_process":
                    return await ExecuteComputerToolAsync(name, args);

                default:
                    return "没有这个工具: " + name + "。可用工具见工具列表。";
            }
        }

        /// <summary>
        /// 电脑操控工具的统一入口:先按工具风险生成人类可读的操作说明,
        /// 再由 AgentSafetyGate 确认/二次确认并签发凭证,最后才允许执行。
        /// </summary>
        private async Task<string> ExecuteComputerToolAsync(string name, Dictionary<string, object> args)
        {
            string tool = (name ?? string.Empty).Trim().ToLowerInvariant();
            string detail;
            bool forceDestructive = false;
            bool forceConfirm = false;

            switch (tool)
            {
                case "open_app":
                    detail = "启动程序: " + GetAgentString(args, "target") +
                             (GetAgentString(args, "arguments").Length == 0
                                 ? string.Empty
                                 : "\n参数: " + GetAgentString(args, "arguments")) +
                             (GetAgentString(args, "working_directory").Length == 0
                                 ? string.Empty
                                 : "\n工作目录: " + GetAgentString(args, "working_directory"));
                    break;

                case "open_path":
                    detail = "用默认程序打开: " + GetAgentString(args, "path");
                    break;

                case "open_url":
                    detail = "用默认浏览器打开网址: " + GetAgentString(args, "url");
                    break;

                case "type_text":
                    string typing = GetAgentString(args, "text");
                    string windowName = GetAgentString(args, "window");
                    // 没指定窗口时会粘到当前焦点窗口,可能粘错地方,需用户确认
                    forceConfirm = windowName.Length == 0;
                    detail = "向窗口输入 " + typing.Length + " 个字符" +
                             (windowName.Length == 0
                                 ? "(当前焦点窗口)"
                                 : "(先切到 " + windowName + ")") +
                             ":\n" + ShortenText(typing, 200);
                    break;

                case "press_keys":
                    detail = "向当前焦点窗口发送按键: " + GetAgentString(args, "keys");
                    break;

                case "mouse_move":
                    detail = "移动鼠标到 (" + GetAgentInt(args, "x", 0) + ", " + GetAgentInt(args, "y", 0) + ")";
                    break;

                case "mouse_click":
                    detail = "鼠标" + (GetAgentBool(args, "double", false) ? "双击" : "单击") + " (" +
                             GetAgentInt(args, "x", 0) + ", " + GetAgentInt(args, "y", 0) + ") " +
                             GetAgentString(args, "button") + " 键";
                    break;

                case "list_windows":
                    detail = "列出当前所有可见窗口";
                    break;

                case "activate_window":
                    detail = "切换到窗口(标题/进程名/PID): " + GetAgentString(args, "title");
                    break;

                case "read_screen":
                    detail = "读取" +
                             (GetAgentString(args, "window").Length == 0
                                 ? "当前前台窗口"
                                 : "\"" + GetAgentString(args, "window") + "\" 窗口") +
                             "的可访问性文本";
                    break;

                case "screenshot":
                    detail = "截取整个屏幕并保存 PNG" +
                             (GetAgentString(args, "path").Length == 0
                                 ? "(默认保存到 图片\\AI Agent)"
                                 : "到 " + GetAgentString(args, "path"));
                    break;

                case "clipboard_get":
                    detail = "读取剪贴板文本";
                    break;

                case "clipboard_set":
                    detail = "写入剪贴板(" + GetAgentString(args, "text").Length + " 字符)";
                    break;

                case "wait":
                    detail = "等待 " + GetAgentInt(args, "milliseconds", 1000) + " 毫秒";
                    break;

                case "file_list":
                    detail = "列出目录: " + GetAgentString(args, "path");
                    break;

                case "file_read_text":
                    detail = "读取文件: " + GetAgentString(args, "path");
                    break;

                case "file_write_text":
                    string writePath = GetAgentString(args, "path");
                    string content = GetAgentString(args, "content");
                    bool overwrite = GetAgentBool(args, "overwrite", false);
                    try
                    {
                        string expanded = Environment.ExpandEnvironmentVariables(writePath.Trim().Trim('"'));
                        forceDestructive = overwrite && File.Exists(expanded);
                    }
                    catch (Exception)
                    {
                    }

                    detail = "写入文件: " + writePath + "\n内容长度: " + content.Length + " 字符" +
                             (overwrite ? "\n允许覆盖已有文件" : "\n不覆盖已有文件");
                    break;

                case "file_delete":
                    detail = "删除" + (GetAgentBool(args, "recursive", false) ? "(递归)" : string.Empty) +
                             ": " + GetAgentString(args, "path");
                    break;

                case "run_powershell":
                    // PowerShell 能间接完成删除/改注册表等不可逆操作,统一按 Destructive 走二次确认
                    forceDestructive = true;
                    detail = "执行 PowerShell 命令(不提权):\n" +
                             ShortenText(GetAgentString(args, "command"), 1500);
                    break;

                case "kill_process":
                    detail = "结束进程: " + GetAgentString(args, "name_or_pid");
                    break;

                default:
                    return "没有这个电脑工具: " + tool;
            }

            bool destructive = forceDestructive || AgentSafetyGate.RiskOf(tool) == AgentRiskLevel.Destructive;
            string scope = destructive ? string.Empty : tool;
            AgentSafetyGate.Ticket ticket = AgentSafetyGate.Authorize(
                tool, detail,
                (title, text) => ConfirmAgentAction(scope, title, text, !destructive),
                forceDestructive, forceConfirm);
            if (ticket == null)
            {
                return "用户拒绝了这次电脑操作,已停止。不要重复执行,先问用户想怎么做。";
            }

            string result;
            try
            {
                switch (tool)
                {
                    case "open_app":
                        result = AgentComputer.Open(ticket, GetAgentString(args, "target"),
                            GetAgentString(args, "arguments"), GetAgentString(args, "working_directory"));
                        break;
                    case "open_path":
                        result = AgentComputer.Open(ticket, GetAgentString(args, "path"), string.Empty, string.Empty);
                        break;
                    case "open_url":
                        result = AgentComputer.OpenUrl(ticket, GetAgentString(args, "url"));
                        break;
                    case "type_text":
                        result = AgentComputer.TypeText(ticket, GetAgentString(args, "text"),
                            GetAgentString(args, "window"));
                        break;
                    case "press_keys":
                        result = AgentComputer.PressKeys(ticket, GetAgentString(args, "keys"));
                        break;
                    case "mouse_move":
                        result = AgentComputer.MouseMove(ticket, GetAgentInt(args, "x", 0), GetAgentInt(args, "y", 0));
                        break;
                    case "mouse_click":
                        result = AgentComputer.MouseClick(ticket, GetAgentInt(args, "x", 0), GetAgentInt(args, "y", 0),
                            GetAgentString(args, "button"), GetAgentBool(args, "double", false));
                        break;
                    case "list_windows":
                        result = AgentComputer.ListWindows(ticket);
                        break;
                    case "activate_window":
                        result = AgentComputer.ActivateWindow(ticket, GetAgentString(args, "title"));
                        break;
                    case "read_screen":
                        result = AgentComputer.ReadScreenText(ticket, GetAgentString(args, "window"));
                        break;
                    case "screenshot":
                        result = AgentComputer.Screenshot(ticket, GetAgentString(args, "path"));
                        break;
                    case "clipboard_get":
                        result = AgentComputer.ClipboardGet(ticket);
                        break;
                    case "clipboard_set":
                        result = AgentComputer.ClipboardSet(ticket, GetAgentString(args, "text"));
                        break;
                    case "wait":
                        int delay = GetAgentInt(args, "milliseconds", 1000);
                        await Task.Delay(Math.Max(100, Math.Min(15000, delay)));
                        result = "已等待 " + delay + " 毫秒。";
                        break;
                    case "file_list":
                        result = await Task.Run(() => AgentComputer.FileList(ticket,
                            GetAgentString(args, "path"), GetAgentString(args, "pattern")));
                        break;
                    case "file_read_text":
                        result = await Task.Run(() => AgentComputer.FileReadText(ticket,
                            GetAgentString(args, "path"), GetAgentInt(args, "max_chars", 5000)));
                        break;
                    case "file_write_text":
                        result = await Task.Run(() => AgentComputer.FileWriteText(ticket,
                            GetAgentString(args, "path"), GetAgentString(args, "content"),
                            GetAgentBool(args, "overwrite", false)));
                        break;
                    case "file_delete":
                        result = await Task.Run(() => AgentComputer.FileDelete(ticket,
                            GetAgentString(args, "path"), GetAgentBool(args, "recursive", false)));
                        break;
                    case "run_powershell":
                        result = await Task.Run(() => AgentComputer.RunPowerShell(ticket,
                            GetAgentString(args, "command"), GetAgentInt(args, "timeout_seconds", 30),
                            GetAgentString(args, "working_directory")));
                        break;
                    case "kill_process":
                        result = await Task.Run(() => AgentComputer.KillProcess(ticket,
                            GetAgentString(args, "name_or_pid")));
                        break;
                    default:
                        result = "没有这个电脑工具: " + tool;
                        break;
                }
            }
            catch (Exception ex)
            {
                result = "电脑操作失败: " + ex.Message;
            }

            AgentSafetyGate.AuditResult(ticket, result);
            Log("全能 AI 电脑操作: " + ShortenText(detail, 300).Replace("\n", " ") +
                " => " + ShortenText(result, 200).Replace("\n", " "));
            return result;
        }

        private static string ShortenText(string text, int max)
        {
            string value = text ?? string.Empty;
            return value.Length <= max ? value : value.Substring(0, max) + "…";
        }

        private string AgentStatus()
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("项目连接: " + (_sessionHolder == null ? "未连接" : "已连接"));
            if (_sessionHolder != null)
            {
                builder.AppendLine("项目名: " + Session.ProjectName);
                builder.AppendLine("项目文件: " + Session.ProjectPath);
            }

            builder.AppendLine("当前 PLC: " + ((PlcBox.SelectedItem as string) ?? "(未选)"));
            builder.AppendLine("已生成变量表: " + (_tagTableCreated ? "是" : "否"));
            builder.AppendLine("最近一次编译: " + (_lastCompileOk ? "通过" : "未通过或还没写入"));
            builder.AppendLine("编写页块类型: " + GetSelectedBlockKind());
            builder.AppendLine("当前代码: " + (string.IsNullOrWhiteSpace(SclPreviewBox.Text)
                ? "(空)"
                : SclPreviewBox.Text.Length + " 字符"));
            builder.AppendLine("梯形图: " + (_ladder == null
                ? "(还没生成)"
                : _ladder.Title + " · " + _ladder.Rungs.Count + " 个梯级 · 变量已写表:" +
                  (_ladderTagsWritten ? "是" : "否")));
            builder.AppendLine("最近一次上线检查: " + (string.IsNullOrWhiteSpace(_lastCheckReport)
                ? "(还没做过)"
                : _lastCheckReport.Replace("\r", string.Empty).Replace("\n", " | ")));
            builder.AppendLine("AI 接口: " + (_settings.IsConfigured
                ? "已配置(" + _settings.Model + ")"
                : "未配置"));
            builder.AppendLine("电脑操控: 已开启(危险操作确认,不可撤销操作二次确认)");
            builder.AppendLine("运行权限: " + AgentElevation.StateText);
            return builder.ToString();
        }

        private string AgentReadLog(int lines)
        {
            string text = LogBox.Text;
            string[] rows = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int count = Math.Max(5, Math.Min(200, lines <= 0 ? 30 : lines));
            int start = Math.Max(0, rows.Length - count);
            StringBuilder builder = new StringBuilder();
            for (int i = start; i < rows.Length; i++)
            {
                builder.AppendLine(rows[i]);
            }

            return builder.Length == 0 ? "日志还是空的。" : builder.ToString().TrimEnd();
        }

        private async Task<string> AgentListBlocksAsync()
        {
            if (_sessionHolder == null)
            {
                return "还没有连接项目。先用 open_project 打开项目,或在「项目」页打开。";
            }

            ProjectOverview overview = await Task.Run(() => Session.GetOverview(Log));
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("项目: " + overview.ProjectName);
            builder.AppendLine("设备:");
            foreach (ProjectDeviceInfo device in overview.Devices)
            {
                builder.AppendLine("  - " + device.Summary);
            }

            builder.AppendLine("程序块:");
            foreach (ProjectBlockInfo block in overview.Blocks)
            {
                builder.AppendLine("  - [" + block.Kind + "] " + block.Name + " · " + block.PlcName +
                                   " · " + (block.Consistent == null
                                       ? "状态读不到"
                                       : (block.Consistent.Value ? "已编译" : "有改动未编译")));
            }

            return builder.ToString().TrimEnd();
        }

        private string AgentRunCheck()
        {
            string report = BuildCheckReport(out bool hasProblem);
            _lastCheckReport = report;
            FixByAiButton.IsEnabled = hasProblem;
            ShowCheckList(report);
            return report;
        }

        private async Task<string> AgentGenerateSclAsync(string requirement, string blockType)
        {
            if (string.IsNullOrWhiteSpace(requirement))
            {
                return "缺少 requirement 参数。请把控制要求写清楚,包括输入/输出变量。";
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return "AI 接口还没配置,用户取消了设置。";
            }

            string request = requirement.Trim();
            string requirementText = AgentBlockRequirement(blockType);
            if (requirementText.Length > 0)
            {
                request += "\n\n【块类型要求】" + requirementText;
            }

            try
            {
                string path = await Task.Run(() => LlmClient.GenerateScl(request, null, _outputDir, config));
                string scl = File.ReadAllText(path);
                SclPreviewBox.Text = scl;
                SyncTutorCode(true);
                _lastCompileOk = false;
                _tagTableCreated = false;
                SetHint("全能 AI 已生成:" + Path.GetFileName(path) + " · 待写入编译。");
                return "已生成并放进编写页: " + Path.GetFileName(path) + "\n块名: " +
                       (LlmClient.DetectBlockName(scl) ?? "未识别") + "\n\n" + scl;
            }
            catch (Exception ex)
            {
                return "生成 SCL 失败: " + ex.Message;
            }
        }

        private static string AgentBlockRequirement(string blockType)
        {
            switch ((blockType ?? string.Empty).Trim().ToUpperInvariant())
            {
                case "FB":
                    return "块类型必须是 FUNCTION_BLOCK(FB 功能块),可以有 VAR 静态区,以 END_FUNCTION_BLOCK 结尾。";
                case "FC":
                    return "块类型必须是 FUNCTION \"FC名\" : Void(FC 函数),只能用 VAR_INPUT / VAR_OUTPUT / VAR_IN_OUT / VAR_TEMP,不能有静态 VAR 区,不能声明 TON / R_TRIG,以 END_FUNCTION 结尾。";
                case "OB1":
                    return "块类型必须是 ORGANIZATION_BLOCK \"Main\"(OB1 循环组织块),逻辑写在 BEGIN 之后,以 END_ORGANIZATION_BLOCK 结尾。";
                case "OB100":
                    return "块类型必须是 ORGANIZATION_BLOCK \"Startup\"(OB100 启动组织块),只在上电时执行一次,以 END_ORGANIZATION_BLOCK 结尾。";
                case "OB30":
                    return "块类型必须是 ORGANIZATION_BLOCK \"CyclicInterrupt10ms\"(OB30 循环中断,10ms 周期),以 END_ORGANIZATION_BLOCK 结尾。";
                case "DB":
                    return "块类型必须是 DATA_BLOCK \"DB名\",按 DATA_BLOCK + { S7_Optimized_Access := 'TRUE' } + VERSION : 0.1 + STRUCT ... END_STRUCT; + BEGIN + END_DATA_BLOCK 写,只放数据,不写逻辑。";
                default:
                    return string.Empty;
            }
        }

        private string AgentSetScl(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return "缺少 code 参数。";
            }

            string clean = LlmClient.ExtractSclCode(code);
            if (string.IsNullOrWhiteSpace(LlmClient.DetectBlockName(clean)))
            {
                return "这段内容里没有识别到块声明(FUNCTION_BLOCK / FUNCTION / ORGANIZATION_BLOCK / DATA_BLOCK),没有替换。";
            }

            SclPreviewBox.Text = clean;
            SyncTutorCode(true);
            _lastCompileOk = false;
            _tagTableCreated = false;
            SetHint("全能 AI 已替换编写页代码,待写入编译。");
            return "已替换编写页代码,块名 " + LlmClient.DetectBlockName(clean) + "。";
        }

        private async Task<string> AgentGenerateTagsAsync()
        {
            string plcName = PlcBox.SelectedItem as string;
            if (_sessionHolder == null || string.IsNullOrEmpty(plcName))
            {
                return "还没有连接项目或没有选 PLC。先调用 open_project,或在「项目」页连接并选择 PLC。";
            }

            string scl = SclPreviewBox.Text;
            if (string.IsNullOrWhiteSpace(scl))
            {
                return "编写页没有 SCL 代码,无法生成变量表。";
            }

            SclProgram program;
            try
            {
                program = SclProgram.Parse(scl);
            }
            catch (SclParseException ex)
            {
                return "代码解析失败,无法建变量表。第 " + ex.Line + " 行: " + ex.Message;
            }

            if (IsObOrDb(program.Declarations.BlockType))
            {
                return "当前是 OB/DB,不需要 PLC 变量表。";
            }

            List<SclVarDecl> inputs = program.Declarations.InSection("Input");
            List<SclVarDecl> outputs = program.Declarations.InSection("Output");
            if (inputs.Count == 0 && outputs.Count == 0)
            {
                if (_ladder != null &&
                    string.Equals(scl.Trim(), _ladder.ToScl().Trim(), StringComparison.Ordinal))
                {
                    if (!ConfirmAgentAction("确认写入梯形图变量", "AI 要把当前梯形图的变量写进 PLC 变量表。是否继续?"))
                    {
                        return "用户拒绝了写入变量表。";
                    }

                    return await AgentWriteLadderTagsCoreAsync(false);
                }

                return "这段代码没有 VAR_INPUT / VAR_OUTPUT 变量,不需要生成变量表。";
            }

            AddressAllocator inputAllocator = new AddressAllocator(InputAddrBox.Text, "I");
            AddressAllocator outputAllocator = new AddressAllocator(OutputAddrBox.Text, "Q");
            List<PlcTagSpec> specs = new List<PlcTagSpec>();
            List<string> skipped = new List<string>();
            foreach (SclVarDecl decl in inputs)
            {
                PlcTagSpec spec = BuildTagSpec(decl, inputAllocator);
                if (spec == null)
                {
                    skipped.Add(decl.Name);
                }
                else
                {
                    specs.Add(spec);
                }
            }

            foreach (SclVarDecl decl in outputs)
            {
                PlcTagSpec spec = BuildTagSpec(decl, outputAllocator);
                if (spec == null)
                {
                    skipped.Add(decl.Name);
                }
                else
                {
                    specs.Add(spec);
                }
            }

            if (specs.Count == 0)
            {
                return "这些变量的类型暂时不支持自动建表:" + string.Join(", ", skipped.ToArray());
            }

            if (!ConfirmAgentAction("确认生成 PLC 变量表", "AI 要在 PLC \"" + plcName + "\" 的变量表里新建 " +
                                                             specs.Count + " 个变量。是否继续?"))
            {
                return "用户拒绝了生成变量表。";
            }

            try
            {
                int created = await Task.Run(() => Session.CreateTags(plcName, "PLC变量", specs, Log));
                _tagTableCreated = true;
                StringBuilder builder = new StringBuilder();
                builder.AppendLine("PLC 变量表:本次新增 " + created + " 个(共 " + specs.Count + " 个)。");
                foreach (PlcTagSpec spec in specs)
                {
                    builder.AppendLine("  " + spec.Name + " : " + spec.DataType + " @ " + spec.Address);
                }
                if (skipped.Count > 0)
                {
                    builder.AppendLine("未处理(类型不支持): " + string.Join(", ", skipped.ToArray()));
                }
                SetHint("PLC 变量表已生成。");
                return builder.ToString().TrimEnd();
            }
            catch (Exception ex)
            {
                Log("错误: " + ex.Message);
                return "生成变量表失败: " + ex.Message;
            }
        }

        private async Task<string> AgentWriteAndCompileAsync(bool save)
        {
            string plcName = PlcBox.SelectedItem as string;
            if (_sessionHolder == null || string.IsNullOrEmpty(plcName))
            {
                return "还没有连接项目或没有选 PLC。先调用 open_project 或在「项目」页连接。";
            }

            string scl = SclPreviewBox.Text;
            if (string.IsNullOrWhiteSpace(scl))
            {
                return "编写页没有 SCL 代码,先调用 generate_scl 或 set_scl。";
            }

            string blockName = LlmClient.DetectBlockName(scl);
            string detail = "AI 要把代码写入当前项目并编译。\n\n项目: " + Session.ProjectName +
                            "\nPLC: " + plcName +
                            "\n块: " + (blockName ?? "未识别") +
                            "\n保存项目: " + (save ? "是(保存后无法撤销)" : "否") +
                            "\n\n是否继续?";
            if (!ConfirmAgentAction("确认写入博途项目", detail))
            {
                return "用户拒绝了这次写入。请说明没有写入,并询问用户想怎么调整。";
            }

            SetHint("全能 AI 正在写入 PLC 并编译...");
            try
            {
                string sclPath = WritePreviewToDisk(scl);
                CompileReport result = await Task.Run(() =>
                {
                    Session.ImportAndGenerate(sclPath, plcName, Log);
                    return Session.Compile(plcName, Log);
                });

                _lastCompileOk = result.ErrorCount == 0;
                if (_lastCompileOk && save)
                {
                    await Task.Run(() => Session.Save(Log));
                }

                RefreshOverview();
                StringBuilder builder = new StringBuilder();
                builder.AppendLine("写入并编译完成: " + result.State + " · 错误 " + result.ErrorCount +
                                   " · 警告 " + result.WarningCount +
                                   (save && _lastCompileOk ? " · 项目已保存" : " · 项目未保存"));
                if (result.ErrorCount > 0)
                {
                    builder.AppendLine("编译错误:");
                    foreach (CompileMessage message in result.Messages)
                    {
                        if (string.Equals(message.State, "Error", StringComparison.OrdinalIgnoreCase))
                        {
                            builder.AppendLine("  " + (string.IsNullOrEmpty(message.Path) ? string.Empty : message.Path + ": ") +
                                               message.Description);
                        }
                    }
                }

                SetHint(_lastCompileOk ? "全能 AI 已写入并编译通过。" : "全能 AI 写入后编译未通过,详见日志。");
                return builder.ToString().TrimEnd();
            }
            catch (Exception ex)
            {
                _lastCompileOk = false;
                Log("错误: " + ex.Message);
                return "写入失败: " + ex.Message;
            }
        }

        private async Task<string> AgentCreateOb1Async()
        {
            string plcName = PlcBox.SelectedItem as string;
            if (_sessionHolder == null || string.IsNullOrEmpty(plcName))
            {
                return "还没有连接项目或没有选 PLC。";
            }

            string scl = SclPreviewBox.Text;
            if (string.IsNullOrWhiteSpace(scl))
            {
                return "编写页没有 SCL 代码。";
            }

            SclDeclarations decls;
            try
            {
                decls = SclProgram.Parse(scl).Declarations;
            }
            catch (SclParseException ex)
            {
                return "代码解析失败。第 " + ex.Line + " 行: " + ex.Message;
            }

            if (string.IsNullOrWhiteSpace(decls.BlockName))
            {
                return "没有识别到块名。";
            }

            if (IsObOrDb(decls.BlockType))
            {
                return "当前是组织块/数据块,不需要 OB1 调用。";
            }

            try
            {
                string existing = await Task.Run(() => Session.FindMainOb(plcName, Log));
                if (existing != null)
                {
                    return BuildManualOb1Text(decls, existing);
                }

                if (!ConfirmAgentAction("确认新建 OB1", "项目里没有 OB1。AI 将新建 OB1 并加入对 \"" +
                                                         decls.BlockName + "\" 的调用,然后编译。是否继续?"))
                {
                    return "用户拒绝了新建 OB1。请说明没有修改项目。";
                }

                string source = BuildOb1Source(decls);
                string sclPath = await Task.Run(() => WriteSclFile("OB1_AI调用", source));
                await Task.Run(() => Session.ImportAndGenerate(sclPath, plcName, Log));
                CompileReport result = await Task.Run(() => Session.Compile(plcName, Log));
                _lastCompileOk = result.ErrorCount == 0;
                if (_lastCompileOk && SaveCheckBox.IsChecked == true)
                {
                    await Task.Run(() => Session.Save(Log));
                }

                RefreshOverview();
                return "已新建 OB1 并加入调用,编译结果: " + result.State + " · 错误 " + result.ErrorCount +
                       " · 警告 " + result.WarningCount + "\n\n" + source;
            }
            catch (Exception ex)
            {
                Log("错误: " + ex.Message);
                return "新建 OB1 失败: " + ex.Message;
            }
        }

        private async Task<string> AgentGenerateLadderAsync(string requirement)
        {
            if (string.IsNullOrWhiteSpace(requirement))
            {
                return "缺少 requirement 参数。请写清输入/输出地址和动作。";
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return "AI 接口还没配置,用户取消了设置。";
            }

            try
            {
                string json = await Task.Run(() => LlmClient.GenerateLadder(requirement.Trim(), config));
                LadderProgram program = LadderProgram.Parse(json);
                _ladder = program;
                _ladderSim = new LadderSimulator(program);
                _ladderTagsWritten = false;
                _tagTableCreated = false;

                LadderTitleText.Text = program.Title;
                LadderDescText.Text = program.Description;
                LadderTagList.ItemsSource = program.Tags;
                StopLadderScan();
                _ladderScanCount = 0;
                RefreshLadderInputs();
                RefreshLadderUi();
                LadderStatusText.Text = "已生成 " + program.Rungs.Count + " 个梯级。" +
                    (LadderProgram.UnsupportedActions(program).Count == 0
                        ? string.Empty
                        : " 注意:本图含演练不支持的指令(" +
                          string.Join("、", LadderProgram.UnsupportedActions(program)) +
                          "),这些梯级只显示、不参与仿真。");
                Log("梯形图已生成:" + program.Title + "," + program.Rungs.Count + " 个梯级");
                return "已生成梯形图: " + program.Title + " · " + program.Rungs.Count + " 个梯级 · " +
                       program.Tags.Count + " 个变量。\n" +
                       (string.IsNullOrEmpty(program.Description) ? string.Empty : program.Description + "\n") +
                       "可继续调用 write_ladder_tags 写变量表,或 simulate_ladder 跑演练。";
            }
            catch (Exception ex)
            {
                Log("错误: " + ex.Message);
                return "生成梯形图失败: " + ex.Message;
            }
        }

        private async Task<string> AgentWriteLadderTagsAsync()
        {
            if (_ladder == null)
            {
                return "还没有梯形图,先调用 generate_ladder。";
            }

            if (_sessionHolder == null || !(PlcBox.SelectedItem is string))
            {
                return "还没有连接项目或没有选 PLC。";
            }

            if (!ConfirmAgentAction("确认写入梯形图变量", "AI 要把当前梯形图的 " + _ladder.Tags.Count +
                                                         " 个变量写进 PLC 变量表(已存在的同名变量会跳过)。是否继续?"))
            {
                return "用户拒绝了写入变量表。";
            }

            return await AgentWriteLadderTagsCoreAsync(true);
        }

        private async Task<string> AgentWriteLadderTagsCoreAsync(bool notifyHint)
        {
            string plcName = PlcBox.SelectedItem as string;
            LadderTagPlan plan = BuildLadderTagPlan();
            if (plan.Specs.Count == 0)
            {
                StringBuilder none = new StringBuilder();
                none.AppendLine("这张梯形图没有能写进变量表的变量。");
                AppendLadderTagIssues(none, plan);
                return none.ToString().TrimEnd();
            }

            try
            {
                int created = await Task.Run(() => Session.CreateTags(plcName, "PLC变量", plan.Specs, Log));
                _ladderTagsWritten = true;
                _tagTableCreated = true;

                StringBuilder builder = new StringBuilder();
                builder.AppendLine("PLC 变量表:本次新增 " + created + " 个(共 " + plan.Specs.Count + " 个)。");
                foreach (PlcTagSpec spec in plan.Specs)
                {
                    builder.AppendLine("  " + spec.Name + " : " + spec.DataType + " @ " + spec.Address);
                }
                AppendLadderTagIssues(builder, plan);
                if (notifyHint)
                {
                    SetHint("梯形图变量已写入 PLC 变量表。");
                }
                return builder.ToString().TrimEnd();
            }
            catch (Exception ex)
            {
                Log("错误: " + ex.Message);
                return "写入梯形图变量失败: " + ex.Message;
            }
        }

        private string AgentSimulateLadder(Dictionary<string, object> args)
        {
            if (_ladder == null || _ladderSim == null)
            {
                return "还没有梯形图,先调用 generate_ladder。";
            }

            if (GetAgentBool(args, "reset", false))
            {
                _ladderSim.Reset();
                _ladderScanCount = 0;
            }

            object inputsObj;
            if (args.TryGetValue("inputs", out inputsObj) && inputsObj is Dictionary<string, object> inputs)
            {
                foreach (KeyValuePair<string, object> pair in inputs)
                {
                    string name = (pair.Key ?? string.Empty).Trim().Trim('"');
                    if (name.Length == 0)
                    {
                        continue;
                    }

                    string value = pair.Value == null ? string.Empty : pair.Value.ToString();
                    if (string.Equals(_ladderSim.KindOf(name), "Bool", StringComparison.OrdinalIgnoreCase))
                    {
                        _ladderSim.SetBool(name, value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1");
                    }
                    else
                    {
                        double number;
                        if (double.TryParse(value, out number))
                        {
                            _ladderSim.SetNumber(name, number);
                        }
                    }
                }
            }

            int steps = Math.Max(1, Math.Min(50, GetAgentInt(args, "steps", 1)));
            for (int i = 0; i < steps; i++)
            {
                _ladderSim.ScanOnce();
            }

            RefreshLadderUi();
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("已执行 " + steps + " 个扫描周期,当前变量:");
            foreach (LadderTag tag in _ladder.Tags)
            {
                builder.AppendLine("  " + tag.Name + " (" + tag.Address + ") = " + _ladderSim.Describe(tag.Name));
            }

            return builder.ToString().TrimEnd();
        }

        private async Task<string> AgentOpenProjectAsync(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return "缺少 path 参数。";
            }

            if (!PublicApiLocator.IsAvailable)
            {
                return "本机 Openness 不可用: " + PublicApiLocator.ErrorMessage;
            }

            string fullPath = path.Trim().Trim('"');
            if (!File.Exists(fullPath))
            {
                return "项目文件不存在: " + fullPath;
            }

            try
            {
                if (_sessionHolder == null)
                {
                    _sessionHolder = new UiSession();
                }

                await Task.Run(() => Session.OpenProject(fullPath, Log));
                ProjectPathBox.Text = Session.ProjectPath;
                RefreshPlcList();
                RefreshOverview();
                StatusText.Text = "已连接:" + Session.ProjectName +
                                  (PlcBox.Items.Count > 0 ? " · PLC:" + PlcBox.SelectedItem : " · 未找到 PLC");
                return "已打开项目: " + Session.ProjectName + "\n当前 PLC: " +
                       ((PlcBox.SelectedItem as string) ?? "未找到") + "\n块数量见 list_blocks。";
            }
            catch (Exception ex)
            {
                if (IsDisposedError(ex))
                {
                    DropBrokenSession();
                }

                Log("错误: " + ex.Message);
                return "打开项目失败: " + ex.Message;
            }
        }

        // ============================================================ 小工具

        /// <summary>PLC 写入类操作统一用 plc_write 这个范围,一次勾选可覆盖后续的建变量表/写块/建 OB1。</summary>
        private bool ConfirmAgentAction(string title, string detail)
        {
            return ConfirmAgentAction("plc_write", title, detail, true);
        }

        private bool ConfirmAgentAction(string scope, string title, string detail, bool allowRemember)
        {
            if (allowRemember && AgentSafetyGate.IsSessionApproved(scope))
            {
                return true;
            }

            AgentConfirmWindow dialog = new AgentConfirmWindow(title, detail, allowRemember);
            dialog.Owner = this;
            bool approved = dialog.ShowDialog() == true;
            if (approved && allowRemember && dialog.Remember)
            {
                AgentSafetyGate.ApproveSession(scope, detail);
            }

            return approved;
        }

        private static string GetAgentString(Dictionary<string, object> args, string key)
        {
            if (args == null)
            {
                return string.Empty;
            }

            object value;
            return args.TryGetValue(key, out value) && value != null ? value.ToString().Trim() : string.Empty;
        }

        private static bool GetAgentBool(Dictionary<string, object> args, string key, bool fallback)
        {
            string text = GetAgentString(args, key);
            if (text.Length == 0)
            {
                return fallback;
            }

            return text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1";
        }

        private static int GetAgentInt(Dictionary<string, object> args, string key, int fallback)
        {
            string text = GetAgentString(args, key);
            int value;
            return int.TryParse(text, out value) ? value : fallback;
        }
    }
}

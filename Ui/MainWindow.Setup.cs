using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace TiaOpennessController.Ui
{
    public partial class MainWindow
    {
        /// <summary>刷新「AI 辅助安装」页:诊断文本和按检测结果生成的步骤。</summary>
        private void RefreshSetupPage()
        {
            if (SetupDiagBox == null)
            {
                return;
            }

            SetupDiagBox.Text = PublicApiLocator.DiagnosisReport();
            SetupStepsText.Text = BuildSetupSteps();
        }

        /// <summary>根据本机检测结果拼出补齐步骤,不依赖 AI,断网也能看。</summary>
        private string BuildSetupSteps()
        {
            StringBuilder steps = new StringBuilder();
            int index = 1;

            if (!PublicApiLocator.AnyTiaInstalled)
            {
                steps.AppendLine(index++ + ". 安装 TIA Portal V15.1(或 V16~V21 任意一个版本)。安装向导里务必勾选 Openness 组件,没勾就没有 PublicAPI 目录,软件无法写入博途。V21 的 Openness 在 PublicAPI\\V21\\net48 下。");
                steps.AppendLine(index++ + ". 装完后从开始菜单启动一次博途,确认授权正常、能新建项目。");
            }
            else if (!PublicApiLocator.AnyOpennessComponent)
            {
                steps.AppendLine(index++ + ". 本机已有 TIA Portal,但缺少 Openness 组件。打开「应用和功能」找到 TIA Portal,选择「修改安装」,在组件列表里勾选 Openness,完成后重启电脑。");
            }

            if (!PublicApiLocator.InOpennessGroup)
            {
                steps.AppendLine(index++ + ". 点本页的「一键自动修复(推荐)」,会自动把当前账户加入 \"Siemens TIA Openness\" 组并登记白名单;自动修复失败时,再以管理员身份运行安装目录下的「配置环境.ps1」。");
                steps.AppendLine(index++ + ". 注销并重新登录 Windows,组权限才会生效(只重启软件不够)。");
            }
            else if (PublicApiLocator.AnyTiaInstalled)
            {
                steps.AppendLine(index++ + ". 当前账户已在 \"Siemens TIA Openness\" 组中,不需要重复配置。");
            }

            steps.AppendLine(index + ". 回到本页点「重新检测」。通过后「AI 安装」会自动从导航里消失,就可以打开/新建项目并写入 PLC 了。");
            return steps.ToString().TrimEnd();
        }

        private async void SetupRecheckButton_Click(object sender, RoutedEventArgs e)
        {
            SetupRecheckButton.IsEnabled = false;
            SetupRecheckButton.Content = "检测中…";
            try
            {
                // 环境检测会扫多块磁盘和注册表,放到后台线程避免界面卡住
                await Task.Run(() => PublicApiLocator.Reload());
                RefreshEnvironment();

                bool available = PublicApiLocator.IsAvailable;
                if (available)
                {
                    _envAutoFixed = false;
                    SetupLogoffButton.Visibility = Visibility.Collapsed;
                }

                SetHint(available
                    ? "环境已就绪,可以直连 TIA Portal 了。"
                    : (_envAutoFixed
                        ? "权限已写入,但当前登录会话仍是旧权限。请先注销并重新登录 Windows,再点「重新检测」。"
                        : "重新检测完成,环境仍不完整,按步骤补齐后再试一次。"));
                Log(available
                    ? "环境重新检测:通过(" + PublicApiLocator.SelectedVersionLabel + ")"
                    : "环境重新检测:未通过 —— " + PublicApiLocator.ErrorMessage);
            }
            finally
            {
                SetupRecheckButton.Content = "重新检测";
                SetupRecheckButton.IsEnabled = true;
            }
        }

        private void SetupCopyDiagButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(PublicApiLocator.DiagnosisReport());
                SetHint("诊断信息已复制,可以贴到工单里,或粘贴到下面「问 AI」的输入框。");
            }
            catch (Exception ex)
            {
                Log("错误: 复制诊断信息失败 - " + ex.Message);
                SetHint("复制失败,可以手动选中诊断框里的文字复制。");
            }
        }

        private void SetupCopyAnswerButton_Click(object sender, RoutedEventArgs e)
        {
            string answer = SetupAnswerBox.Text;
            if (string.IsNullOrWhiteSpace(answer))
            {
                SetHint("还没有 AI 回答,先点「让 AI 分析」或「生成安装方案」。");
                return;
            }

            try
            {
                Clipboard.SetText(answer);
                SetHint("AI 回答已复制到剪贴板。");
            }
            catch (Exception ex)
            {
                Log("错误: 复制回答失败 - " + ex.Message);
                SetHint("复制失败,可以手动选中回答框里的文字复制。");
            }
        }

        private void SetupRunConfigButton_Click(object sender, RoutedEventArgs e)
        {
            string script = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "配置环境.ps1");
            if (!File.Exists(script))
            {
                MessageBox.Show(this,
                    "没找到 \"配置环境.ps1\"。\n\n" +
                    "请从安装包目录把它复制到程序目录,或手动把当前账户加入 \"Siemens TIA Openness\" 组。",
                    "缺少配置脚本", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"",
                    Verb = "runas",
                    UseShellExecute = true
                });
                SetHint("已请求管理员权限运行配置脚本。脚本结束后请注销并重新登录 Windows,再点「重新检测」。");
            }
            catch (Exception ex)
            {
                Log("错误: 启动配置脚本失败 - " + ex.Message);
                SetHint("启动配置脚本失败:" + ex.Message + " 可以右键 \"配置环境.ps1\",选择\"以管理员身份运行\"。");
            }
        }

        private void SetupOpenInstallerButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(AppDomain.CurrentDomain.BaseDirectory);
            }
            catch (Exception ex)
            {
                Log("错误: 打开安装目录失败 - " + ex.Message);
                SetHint("打开安装目录失败:" + ex.Message);
            }
        }

        private async void SetupFixButton_Click(object sender, RoutedEventArgs e)
        {
            await RunEnvironmentFixAsync();
        }

        /// <summary>
        /// 一键修复:非管理员时用 UAC 重新拉起自身(--fix-env),由子进程改权限组和注册表白名单;
        /// 子进程把逐条结果写进临时文件,主界面读回来展示。
        /// </summary>
        private async System.Threading.Tasks.Task RunEnvironmentFixAsync()
        {
            if (!SetupFixButton.IsEnabled)
            {
                return;
            }

            SetupFixButton.IsEnabled = false;
            SetupFixButton.Content = "正在修复…";
            SetupFixResultBox.Visibility = Visibility.Visible;
            SetupFixResultBox.Text = "正在请求管理员权限…";
            SetupLogoffButton.Visibility = Visibility.Collapsed;
            _envAutoFixed = false;

            try
            {
                List<FixStep> steps;
                if (PublicApiLocator.IsAdministrator)
                {
                    steps = await Task.Run(() => EnvironmentFixer.Run(EnvironmentFixer.CurrentExePath()));
                }
                else
                {
                    string resultPath = Path.Combine(Path.GetTempPath(),
                        "LogicVerseFix-" + Guid.NewGuid().ToString("N") + ".txt");
                    System.Diagnostics.ProcessStartInfo start = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = EnvironmentFixer.CurrentExePath(),
                        Arguments = EnvironmentFixer.FixArgument + " " +
                                    EnvironmentFixer.ResultArgument + " \"" + resultPath + "\"",
                        Verb = "runas",
                        UseShellExecute = true,
                        WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                    };

                    using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(start))
                    {
                        if (process == null)
                        {
                            throw new InvalidOperationException("没有启动管理员进程。");
                        }

                        bool exited = await Task.Run(() => process.WaitForExit(120000));
                        if (!exited)
                        {
                            try { process.Kill(); }
                            catch (Exception) { }
                            SetupFixResultBox.Text = "修复超时,请重试。";
                            SetHint("自动修复超时,可以点「一键自动修复」重试。");
                            return;
                        }
                    }

                    steps = EnvironmentFixer.ReadResult(resultPath);
                    try { File.Delete(resultPath); }
                    catch (Exception) { }
                }

                RenderFixSteps(steps);

                bool failed = false;
                bool anyOk = false;
                foreach (FixStep step in steps)
                {
                    if (step.Status == "FAIL")
                    {
                        failed = true;
                    }
                    else if (step.Status == "OK")
                    {
                        anyOk = true;
                    }
                }

                if (failed)
                {
                    SetHint("自动修复有失败项,按结果里的提示处理后点「重新检测」。");
                    Log("AI 安装:自动修复结束,存在失败项");
                }
                else
                {
                    _envAutoFixed = anyOk;
                    SetupLogoffButton.Visibility = anyOk ? Visibility.Visible : Visibility.Collapsed;
                    SetHint("自动修复完成。权限组要注销并重新登录 Windows 才生效,生效后「AI 安装」会自动消失。");
                    Log("AI 安装:自动修复完成");
                }
            }
            catch (Exception ex)
            {
                // 用户在 UAC 弹窗里点"否"时也会走到这里
                SetupFixResultBox.Text = "无法完成自动修复 —— " + ex.Message;
                SetHint("需要管理员授权才能修改权限组和注册表。可以点「一键自动修复」重试。");
                Log("错误: 自动修复失败 - " + ex.Message);
            }
            finally
            {
                SetupFixButton.Content = "一键自动修复(推荐)";
                SetupFixButton.IsEnabled = true;
            }
        }

        private void RenderFixSteps(List<FixStep> steps)
        {
            StringBuilder text = new StringBuilder();
            foreach (FixStep step in steps)
            {
                string mark = step.Status == "OK" ? "✓ " : (step.Status == "FAIL" ? "✗ " : "· ");
                text.AppendLine(mark + step.Title + ":" + step.Detail);
            }

            SetupFixResultBox.Text = text.ToString().TrimEnd();
        }

        private void SetupLogoffButton_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult answer = MessageBox.Show(this,
                "注销会关闭所有程序并返回登录界面,未保存的工作会丢失。\n\n确认现在注销并重新登录吗?",
                "注销 Windows", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                System.Diagnostics.Process.Start("shutdown.exe", "/l");
            }
            catch (Exception ex)
            {
                Log("错误: 注销失败 - " + ex.Message);
                SetHint("注销失败,可以手动从开始菜单注销 Windows。");
            }
        }

        private async void SetupAskButton_Click(object sender, RoutedEventArgs e)
        {
            await AskInstallerAiAsync(SetupQuestionBox.Text.Trim(), false);
        }

        private async void SetupPlanButton_Click(object sender, RoutedEventArgs e)
        {
            await AskInstallerAiAsync(string.Empty, true);
        }

        /// <summary>安装页的 AI 问答:把本机诊断结果一起发给模型,让建议落在真实版本上。</summary>
        private async System.Threading.Tasks.Task AskInstallerAiAsync(string question, bool plan)
        {
            if (!SetupAskButton.IsEnabled)
            {
                return;
            }

            if (!plan && question.Length == 0)
            {
                SetHint("先把安装时的报错原文写进输入框,或直接点「生成安装方案」。");
                return;
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            string environment = PublicApiLocator.DiagnosisReport() + Environment.NewLine +
                                 "软件目录:" + AppDomain.CurrentDomain.BaseDirectory + Environment.NewLine +
                                 "配置文件:配置环境.ps1(与程序同目录)";
            string prompt = plan
                ? "请根据上面的本机环境检测结果,给出一份按顺序执行的安装/修复方案。每一步写清做什么、在哪里点、装完怎么验证;涉及博途组件时说明具体勾选项。最后用一句话说明哪一步最可能卡住。"
                : question;

            SetupAskButton.IsEnabled = false;
            SetupPlanButton.IsEnabled = false;
            SetupAskButton.Content = "分析中…";
            SetupAnswerBox.Text = plan ? "正在生成安装方案…" : "正在分析…";
            try
            {
                string reply = await Task.Run(() => LlmClient.AskInstaller(prompt, environment, config));
                SetupAnswerBox.Text = reply;
                Log("AI 安装助手:" + (plan ? "生成安装方案" : question));
            }
            catch (Exception ex)
            {
                SetupAnswerBox.Text = "请求失败 —— " + ex.Message;
                Log("错误: AI 安装助手请求失败 - " + ex.Message);
            }
            finally
            {
                SetupAskButton.Content = "让 AI 分析";
                SetupAskButton.IsEnabled = true;
                SetupPlanButton.IsEnabled = true;
            }
        }
    }
}

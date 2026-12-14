using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using AgentTicket = TiaOpennessController.Ui.AgentSafetyGate.Ticket;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 「全能 AI」的电脑操控执行层。所有方法都要求 AgentSafetyGate 签发的 Ticket,
    /// 没有经过风险分级 + 用户确认(危险/不可撤销操作)就拿不到 Ticket,也就无法执行。
    /// </summary>
    internal static class AgentComputer
    {
        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

        private const uint MouseLeftDown = 0x0002;
        private const uint MouseLeftUp = 0x0004;
        private const uint MouseRightDown = 0x0008;
        private const uint MouseRightUp = 0x0010;
        private const uint MouseMiddleDown = 0x0020;
        private const uint MouseMiddleUp = 0x0040;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int command);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

        private const byte VkControl = 0x11;
        private const byte VkV = 0x56;
        private const uint KeyEventKeyUp = 0x0002;

        /// <summary>
        /// 强行把窗口切到前台并拿到键盘焦点。只用 SetForegroundWindow 会被 Windows 前台锁挡住,
        /// 这里先 AttachThreadInput 借用前台线程的输入队列,切完再断开。
        /// </summary>
        private static void ForceForeground(IntPtr handle)
        {
            if (IsIconic(handle))
            {
                ShowWindow(handle, 9);
            }

            IntPtr foreground = GetForegroundWindow();
            uint ignored;
            uint foregroundThread = foreground == IntPtr.Zero
                ? 0
                : GetWindowThreadProcessId(foreground, out ignored);
            uint targetThread = GetWindowThreadProcessId(handle, out ignored);

            bool attached = false;
            if (foregroundThread != 0 && targetThread != 0 && foregroundThread != targetThread)
            {
                attached = AttachThreadInput(foregroundThread, targetThread, true);
            }

            try
            {
                SetForegroundWindow(handle);
                SetFocus(handle);
                Thread.Sleep(150);
            }
            finally
            {
                if (attached)
                {
                    AttachThreadInput(foregroundThread, targetThread, false);
                }
            }
        }

        /// <summary>用全局按键发送 Ctrl+V。比 SendKeys 更少受消息队列/焦点状态影响。</summary>
        private static void SendPaste()
        {
            keybd_event(VkControl, 0, 0, UIntPtr.Zero);
            keybd_event(VkV, 0, 0, UIntPtr.Zero);
            keybd_event(VkV, 0, KeyEventKeyUp, UIntPtr.Zero);
            keybd_event(VkControl, 0, KeyEventKeyUp, UIntPtr.Zero);
        }

        private static void Require(AgentTicket ticket)
        {
            if (ticket == null)
            {
                throw new InvalidOperationException("电脑操作没有获得授权凭证,已拒绝执行。");
            }
        }

        // ---------------------------------------------------------- 启动/打开

        public static string Open(AgentTicket ticket, string target, string arguments, string workingDirectory)
        {
            Require(ticket);
            if (string.IsNullOrWhiteSpace(target))
            {
                return "缺少要打开的目标。";
            }

            ProcessStartInfo info = new ProcessStartInfo
            {
                FileName = target.Trim().Trim('"'),
                Arguments = arguments ?? string.Empty,
                UseShellExecute = true
            };
            if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
            {
                info.WorkingDirectory = workingDirectory;
            }

            using (Process process = Process.Start(info))
            {
                return "已启动: " + target +
                       (process == null ? string.Empty : "(PID " + process.Id + ")");
            }
        }

        public static string OpenUrl(AgentTicket ticket, string url)
        {
            Require(ticket);
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                !(uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return "只支持 http/https 网址。";
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });
            return "已用默认浏览器打开: " + uri.AbsoluteUri;
        }

        // ---------------------------------------------------------- 键盘/鼠标

        public static string TypeText(AgentTicket ticket, string text, string windowPart)
        {
            Require(ticket);
            if (string.IsNullOrEmpty(text))
            {
                return "没有要输入的文字。";
            }

            if (!string.IsNullOrWhiteSpace(windowPart))
            {
                WindowRow target = FindWindow(CollectWindows(), windowPart);
                if (target == null)
                {
                    return "没有找到窗口: " + windowPart.Trim() + ",先用 list_windows 看看。";
                }

                if (IsIconic(target.Handle))
                {
                    ShowWindow(target.Handle, 9);
                }

                ForceForeground(target.Handle);
                FocusEditableControl(target.Handle);
            }

            // 粘贴会占用用户剪贴板,先备份,粘完再还原
            System.Windows.Forms.IDataObject backup = null;
            try
            {
                backup = Clipboard.GetDataObject();
            }
            catch (Exception)
            {
                // 读不到就只保证本次输入成功
            }

            try
            {
                SetClipboardText(text);
                SendPaste();
                Thread.Sleep(150);
            }
            finally
            {
                if (backup != null)
                {
                    try
                    {
                        Clipboard.SetDataObject(backup, true);
                    }
                    catch (Exception)
                    {
                        // 还原失败不影响输入结果
                    }
                }
            }

            return "已输入 " + text.Length + " 个字符(经剪贴板粘贴)" +
                   (string.IsNullOrWhiteSpace(windowPart) ? "。" : "到窗口: " + windowPart.Trim() + "。");
        }

        /// <summary>写剪贴板;被其他程序占用时短暂重试,避免输入/复制直接失败。</summary>
        private static void SetClipboardText(string text)
        {
            Exception last = null;
            for (int i = 0; i < 3; i++)
            {
                try
                {
                    Clipboard.SetText(text ?? string.Empty);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    Thread.Sleep(80);
                }
            }

            throw new InvalidOperationException("剪贴板正被其他程序占用,请稍后重试。", last);
        }

        /// <summary>
        /// 只把窗口切到前台不够:记事本多标签、IDE 等窗口恢复后键盘焦点可能停在标签栏而不是正文,
        /// 这里再用 UI Automation 把焦点落到可见的 Document/Edit 控件上,避免粘贴到空处。
        /// </summary>
        private static void FocusEditableControl(IntPtr handle)
        {
            try
            {
                AutomationElement root = AutomationElement.FromHandle(handle);
                Condition condition = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
                AutomationElementCollection candidates = root.FindAll(TreeScope.Descendants, condition);
                foreach (AutomationElement item in candidates)
                {
                    if (item.Current.IsOffscreen)
                    {
                        continue;
                    }

                    try
                    {
                        item.SetFocus();
                        Thread.Sleep(120);
                        return;
                    }
                    catch (Exception)
                    {
                        // 这个控件不支持 SetFocus,继续找下一个
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        public static string PressKeys(AgentTicket ticket, string keys)
        {
            Require(ticket);
            if (string.IsNullOrWhiteSpace(keys))
            {
                return "缺少按键组合。";
            }

            string normalized = NormalizeKeys(keys);
            if (normalized.IndexOf("(WIN)", StringComparison.Ordinal) >= 0)
            {
                return "SendKeys 不支持 Win 键,请改用 PowerShell 的 keybd_event 或直接操作菜单。";
            }

            SendKeys.SendWait(normalized);
            Thread.Sleep(80);
            return "已发送按键: " + keys;
        }

        private static string NormalizeKeys(string keys)
        {
            string text = keys.Trim();
            if (text.IndexOf('^') >= 0 || text.IndexOf('%') >= 0 || text.IndexOf('{') >= 0)
            {
                return text;
            }

            string[] parts = text.Split('+');
            if (parts.Length < 2)
            {
                return text;
            }

            StringBuilder builder = new StringBuilder();
            foreach (string raw in parts)
            {
                string part = raw.Trim().ToLowerInvariant();
                if (part == "ctrl" || part == "control")
                {
                    builder.Append('^');
                }
                else if (part == "shift")
                {
                    builder.Append('+');
                }
                else if (part == "alt")
                {
                    builder.Append('%');
                }
                else if (part == "enter")
                {
                    builder.Append("{ENTER}");
                }
                else if (part == "esc" || part == "escape")
                {
                    builder.Append("{ESC}");
                }
                else if (part == "tab")
                {
                    builder.Append("{TAB}");
                }
                else if (part == "win" || part == "windows")
                {
                    builder.Append("(WIN)");
                }
                else
                {
                    builder.Append(part.Length == 1 ? part : "{" + part.ToUpperInvariant() + "}");
                }
            }

            return builder.ToString();
        }

        public static string MouseMove(AgentTicket ticket, int x, int y)
        {
            Require(ticket);
            SetCursorPos(x, y);
            return "鼠标已移动到 (" + x + ", " + y + ")。";
        }

        public static string MouseClick(AgentTicket ticket, int x, int y, string button, bool doubleClick)
        {
            Require(ticket);
            SetCursorPos(x, y);
            Thread.Sleep(60);

            string kind = (button ?? "left").Trim().ToLowerInvariant();
            uint down = kind == "right" ? MouseRightDown : kind == "middle" ? MouseMiddleDown : MouseLeftDown;
            uint up = kind == "right" ? MouseRightUp : kind == "middle" ? MouseMiddleUp : MouseLeftUp;

            mouse_event(down, 0, 0, 0, UIntPtr.Zero);
            mouse_event(up, 0, 0, 0, UIntPtr.Zero);
            if (doubleClick)
            {
                Thread.Sleep(60);
                mouse_event(down, 0, 0, 0, UIntPtr.Zero);
                mouse_event(up, 0, 0, 0, UIntPtr.Zero);
            }

            return (doubleClick ? "已双击" : "已单击") + " (" + x + ", " + y + ") " + kind + " 键。";
        }

        // ---------------------------------------------------------- 窗口

        private sealed class WindowRow
        {
            public IntPtr Handle;
            public string Title;
            public string ProcessName;
            public uint ProcessId;
        }

        private static List<WindowRow> CollectWindows()
        {
            List<WindowRow> rows = new List<WindowRow>();
            EnumWindows((handle, _) =>
            {
                if (!IsWindowVisible(handle))
                {
                    return true;
                }

                StringBuilder title = new StringBuilder(512);
                GetWindowText(handle, title, title.Capacity);
                string name = title.ToString().Trim();
                if (name.Length == 0)
                {
                    return true;
                }

                uint processId;
                GetWindowThreadProcessId(handle, out processId);
                string processName = string.Empty;
                try
                {
                    processName = Process.GetProcessById((int)processId).ProcessName;
                }
                catch (Exception)
                {
                }

                rows.Add(new WindowRow
                {
                    Handle = handle,
                    Title = name,
                    ProcessName = processName,
                    ProcessId = processId
                });
                return true;
            }, IntPtr.Zero);

            return rows;
        }

        public static string ListWindows(AgentTicket ticket)
        {
            Require(ticket);
            List<WindowRow> windows = CollectWindows();
            if (windows.Count == 0)
            {
                return "没有找到可见窗口。";
            }

            StringBuilder builder = new StringBuilder("可见窗口:\n");
            foreach (WindowRow window in windows)
            {
                builder.AppendLine("pid " + window.ProcessId + " | " +
                                   (window.ProcessName.Length == 0 ? "?" : window.ProcessName) + " | " +
                                   window.Title + (IsIconic(window.Handle) ? " (最小化)" : string.Empty));
            }

            return builder.ToString().TrimEnd();
        }

        /// <summary>按 标题 → PID → 进程名 的顺序匹配一个可见窗口。</summary>
        private static WindowRow FindWindow(List<WindowRow> windows, string titlePart)
        {
            string wanted = (titlePart ?? string.Empty).Trim();
            if (wanted.Length == 0)
            {
                return null;
            }

            foreach (WindowRow window in windows)
            {
                if (window.Title.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return window;
                }
            }

            int wantedPid;
            if (int.TryParse(wanted, out wantedPid))
            {
                foreach (WindowRow window in windows)
                {
                    if ((int)window.ProcessId == wantedPid)
                    {
                        return window;
                    }
                }
            }

            string processKey = wanted.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? wanted.Substring(0, wanted.Length - 4)
                : wanted;
            foreach (WindowRow window in windows)
            {
                if (window.ProcessName.Length > 0 &&
                    window.ProcessName.Equals(processKey, StringComparison.OrdinalIgnoreCase))
                {
                    return window;
                }
            }

            return null;
        }

        /// <summary>
        /// 切窗口。参数可以写标题片段、进程名(notepad/notepad.exe)或 PID,
        /// 依次按 标题 → PID → 进程名 匹配,避免中文标题和英文进程名对不上时反复试探。
        /// </summary>
        public static string ActivateWindow(AgentTicket ticket, string titlePart)
        {
            Require(ticket);
            if (string.IsNullOrWhiteSpace(titlePart))
            {
                return "缺少窗口标题或进程名。";
            }

            List<WindowRow> windows = CollectWindows();
            WindowRow target = FindWindow(windows, titlePart);

            if (target == null)
            {
                StringBuilder builder = new StringBuilder();
                builder.AppendLine("没有找到标题/进程名包含 \"" + titlePart.Trim() + "\" 的窗口。当前可见窗口:");
                int shown = 0;
                foreach (WindowRow window in windows)
                {
                    if (shown >= 10)
                    {
                        break;
                    }

                    builder.AppendLine("- " + window.ProcessName + " | " + window.Title);
                    shown++;
                }

                return builder.ToString().TrimEnd();
            }

            if (IsIconic(target.Handle))
            {
                ShowWindow(target.Handle, 9);
            }

            ForceForeground(target.Handle);
            Thread.Sleep(200);
            return "已切换到窗口: " + target.Title + " (进程 " + target.ProcessName +
                   ", PID " + target.ProcessId + ")";
        }

        /// <summary>
        /// 读取窗口的 UI 自动化文本。windowPart 为空时读前台窗口;填标题/进程名/PID 时读指定窗口,
        /// 这样不用先抢焦点也能“看”目标窗口,并支持文本编辑器的 Document 文本(如记事本正文)。
        /// </summary>
        public static string ReadScreenText(AgentTicket ticket, string windowPart)
        {
            Require(ticket);
            try
            {
                AutomationElement top = null;
                if (!string.IsNullOrWhiteSpace(windowPart))
                {
                    WindowRow target = FindWindow(CollectWindows(), windowPart);
                    if (target == null)
                    {
                        return "没有找到窗口: " + windowPart.Trim() + ",先用 list_windows 看看。";
                    }

                    top = AutomationElement.FromHandle(target.Handle);
                }
                else
                {
                    AutomationElement element = AutomationElement.FocusedElement;
                    if (element == null)
                    {
                        return "没有读取到前台窗口。";
                    }

                    top = element;
                    while (true)
                    {
                        AutomationElement parent = TreeWalker.ControlViewWalker.GetParent(top);
                        if (parent == null || parent == AutomationElement.RootElement)
                        {
                            break;
                        }

                        top = parent;
                    }
                }

                StringBuilder builder = new StringBuilder();
                builder.AppendLine("窗口: " + top.Current.Name + " (PID " + top.Current.ProcessId + ")");
                // 正文/输入框优先输出,避免被一长串标签、菜单项挤到截断之外
                StringBuilder important = new StringBuilder();
                StringBuilder others = new StringBuilder();
                AutomationElementCollection all = top.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                int count = 0;
                foreach (AutomationElement item in all)
                {
                    if (count >= 120 || important.Length + others.Length > 6000)
                    {
                        break;
                    }

                    string type = item.Current.ControlType.ProgrammaticName.Replace("ControlType.", string.Empty);
                    string name = item.Current.Name;
                    string value = string.Empty;
                    try
                    {
                        object pattern;
                        if (item.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
                        {
                            value = ((ValuePattern)pattern).Current.Value;
                        }
                    }
                    catch (Exception)
                    {
                    }

                    // 文本编辑器(记事本/WPS 等)正文往往只暴露 TextPattern,没有 ValuePattern
                    if (string.IsNullOrWhiteSpace(value) &&
                        (type == "Document" || type == "Edit"))
                    {
                        try
                        {
                            object textPattern;
                            if (item.TryGetCurrentPattern(TextPattern.Pattern, out textPattern))
                            {
                                value = Trim(((TextPattern)textPattern).DocumentRange.GetText(2000), 800);
                            }
                        }
                        catch (Exception)
                        {
                        }
                    }

                    if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(value))
                    {
                        continue;
                    }

                    string line = type + " | " + name +
                                  (string.IsNullOrEmpty(value) ? string.Empty : " = " + value);
                    if (type == "Document" || type == "Edit")
                    {
                        important.AppendLine(line);
                    }
                    else
                    {
                        others.AppendLine(line);
                    }

                    count++;
                }

                builder.Append(important).Append(others);

                if (count == 0)
                {
                    builder.AppendLine("(这个窗口没有可读的 UI 文本,可改用 screenshot 让用户自己看)");
                }

                return builder.ToString().TrimEnd();
            }
            catch (Exception ex)
            {
                return "读取屏幕文本失败: " + ex.Message;
            }
        }

        // ---------------------------------------------------------- 截图/剪贴板

        public static string Screenshot(AgentTicket ticket, string savePath)
        {
            Require(ticket);
            Rectangle bounds = SystemInformation.VirtualScreen;
            string path = savePath;
            if (string.IsNullOrWhiteSpace(path))
            {
                string directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AI Agent");
                Directory.CreateDirectory(directory);
                path = Path.Combine(directory, "screen_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png");
            }
            else
            {
                path = path.Trim().Trim('"');
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }
            }

            using (Bitmap bitmap = new Bitmap(bounds.Width, bounds.Height))
            {
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size);
                }

                bitmap.Save(path, ImageFormat.Png);
            }

            return "截图已保存: " + path + " (" + bounds.Width + "x" + bounds.Height + ")";
        }

        public static string ClipboardGet(AgentTicket ticket)
        {
            Require(ticket);
            string text = Clipboard.GetText();
            return string.IsNullOrEmpty(text) ? "剪贴板里没有文本。" : text;
        }

        public static string ClipboardSet(AgentTicket ticket, string text)
        {
            Require(ticket);
            SetClipboardText(text);
            return "已写入剪贴板(" + (text ?? string.Empty).Length + " 字符)。";
        }

        // ---------------------------------------------------------- PowerShell

        public static string RunPowerShell(AgentTicket ticket, string command, int timeoutSeconds,
            string workingDirectory)
        {
            Require(ticket);
            if (string.IsNullOrWhiteSpace(command))
            {
                return "缺少要执行的命令。";
            }

            // 第一层:拦截“作为独立命令出现”的提权/破坏性命令,避免误伤 Format-Table、Select-String 之类正常 cmdlet。
            // 第二层:拦截编码命令、Invoke-Expression、反射调用进程等常见绕过写法(这类写法可以把危险动作藏起来)。
            if (Regex.IsMatch(command,
                    @"(?:^|[;&|]|\r|\n)\s*(?:runas|format|diskpart|bcdedit|Set-ExecutionPolicy)(?:\.(?:com|exe))?(?=\s|$|[;&|])" +
                    @"|Start-Process\b[^\r\n]*-Verb\s+" +
                    @"|(?:^|[;&|]|\r|\n)\s*reg(?:\.exe)?\s+delete\b" +
                    @"|-EncodedCommand|\bInvoke-Expression\b|\biex\b" +
                    @"|DownloadString|DownloadFile" +
                    @"|New-Object\s+System\.Diagnostics\.Process" +
                    @"|\[System\.Diagnostics\.Process\]::Start",
                    RegexOptions.IgnoreCase))
            {
                return "命令包含提权、系统级高风险操作或绕过写法(-EncodedCommand / Invoke-Expression / Start-Process -Verb / runas / format / diskpart / bcdedit / reg delete / 动态启动进程),已被拦截。";
            }

            string encoded = Convert.ToBase64String(
                Encoding.Unicode.GetBytes("$OutputEncoding=[Console]::OutputEncoding=[Text.Encoding]::UTF8;\r\n" + command));
            ProcessStartInfo info = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + encoded,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
            {
                info.WorkingDirectory = workingDirectory;
            }

            int timeout = Math.Max(5, Math.Min(300, timeoutSeconds <= 0 ? 30 : timeoutSeconds));
            using (Process process = new Process { StartInfo = info })
            {
                process.Start();
                Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
                Task<string> errorTask = process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit(timeout * 1000))
                {
                    try
                    {
                        process.Kill();
                    }
                    catch (Exception)
                    {
                    }

                    return "命令超过 " + timeout + " 秒,已终止。";
                }

                string output = outputTask.GetAwaiter().GetResult();
                string error = errorTask.GetAwaiter().GetResult();
                StringBuilder builder = new StringBuilder();
                builder.AppendLine("退出码: " + process.ExitCode);
                if (!string.IsNullOrWhiteSpace(output))
                {
                    builder.AppendLine("输出:");
                    builder.AppendLine(output.TrimEnd());
                }

                if (!string.IsNullOrWhiteSpace(error))
                {
                    builder.AppendLine("错误:");
                    builder.AppendLine(error.TrimEnd());
                }

                return Trim(builder.ToString(), 4000);
            }
        }

        // ---------------------------------------------------------- 文件

        public static string FileList(AgentTicket ticket, string path, string pattern)
        {
            Require(ticket);
            string directory = ExpandPath(path);
            if (!Directory.Exists(directory))
            {
                return "目录不存在: " + directory;
            }

            string search = string.IsNullOrWhiteSpace(pattern) ? "*" : pattern.Trim();
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("目录: " + directory);

            DirectoryInfo info = new DirectoryInfo(directory);
            List<string> rows = new List<string>();
            foreach (DirectoryInfo child in info.GetDirectories())
            {
                if (rows.Count >= 100)
                {
                    break;
                }

                rows.Add("[目录] " + child.Name);
            }

            foreach (FileInfo child in info.GetFiles(search))
            {
                if (rows.Count >= 200)
                {
                    break;
                }

                rows.Add("[文件] " + child.Name + " · " + child.Length + " 字节 · " +
                         child.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
            }

            builder.Append(rows.Count == 0 ? "(空目录或没有匹配文件)" : string.Join("\n", rows.ToArray()));
            return builder.ToString();
        }

        public static string FileReadText(AgentTicket ticket, string path, int maxChars)
        {
            Require(ticket);
            string file = ExpandPath(path);
            if (!File.Exists(file))
            {
                return "文件不存在: " + file;
            }

            FileInfo info = new FileInfo(file);
            if (info.Length > 5 * 1024 * 1024)
            {
                return "文件超过 5MB,不自动读取。请改用 PowerShell 处理。";
            }

            string text = File.ReadAllText(file);
            int limit = Math.Max(200, Math.Min(20000, maxChars <= 0 ? 5000 : maxChars));
            return text.Length <= limit
                ? text
                : text.Substring(0, limit) + "\n…(已截断,共 " + text.Length + " 字符)";
        }

        public static string FileWriteText(AgentTicket ticket, string path, string content, bool overwrite)
        {
            Require(ticket);
            string file = ExpandPath(path);
            if (File.Exists(file) && !overwrite)
            {
                return "文件已存在,没有覆盖: " + file;
            }

            string directory = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(file, content ?? string.Empty, new UTF8Encoding(false));
            return "已写入文件: " + file + " (" + (content ?? string.Empty).Length + " 字符)";
        }

        public static string FileDelete(AgentTicket ticket, string path, bool recursive)
        {
            Require(ticket);
            string target = ExpandPath(path);
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive);
                return "已删除目录: " + target;
            }

            if (File.Exists(target))
            {
                File.Delete(target);
                return "已删除文件: " + target;
            }

            return "路径不存在: " + target;
        }

        private static string ExpandPath(string path)
        {
            string expanded = Environment.ExpandEnvironmentVariables((path ?? string.Empty).Trim().Trim('"'));
            return expanded.Length == 0 ? string.Empty : Path.GetFullPath(expanded);
        }

        // ---------------------------------------------------------- 进程

        public static string KillProcess(AgentTicket ticket, string nameOrPid)
        {
            Require(ticket);
            string value = (nameOrPid ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return "缺少进程名或 PID。";
            }

            int pid;
            if (int.TryParse(value, out pid))
            {
                Process process = Process.GetProcessById(pid);
                string name = process.ProcessName;
                process.Kill();
                return "已结束进程 " + name + " (PID " + pid + ")。";
            }

            string processName = value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? value.Substring(0, value.Length - 4)
                : value;
            if (processName.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
                processName.Equals("winlogon", StringComparison.OrdinalIgnoreCase) ||
                processName.Equals("csrss", StringComparison.OrdinalIgnoreCase) ||
                processName.Equals("lsass", StringComparison.OrdinalIgnoreCase))
            {
                return "系统关键进程不允许结束: " + processName;
            }

            Process[] processes = Process.GetProcessesByName(processName);
            if (processes.Length == 0)
            {
                return "没有找到进程: " + processName;
            }

            StringBuilder builder = new StringBuilder();
            foreach (Process process in processes)
            {
                try
                {
                    process.Kill();
                    builder.AppendLine("已结束 " + process.ProcessName + " (PID " + process.Id + ")");
                }
                catch (Exception ex)
                {
                    builder.AppendLine("结束 " + process.ProcessName + " 失败: " + ex.Message);
                }
                finally
                {
                    process.Dispose();
                }
            }

            return builder.ToString().TrimEnd();
        }

        public static string Wait(AgentTicket ticket, int milliseconds)
        {
            Require(ticket);
            int delay = Math.Max(100, Math.Min(15000, milliseconds <= 0 ? 1000 : milliseconds));
            Thread.Sleep(delay);
            return "已等待 " + delay + " 毫秒。";
        }

        private static string Trim(string text, int max)
        {
            string value = text ?? string.Empty;
            return value.Length <= max ? value : value.Substring(0, max) + "…(已截断)";
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.DirectoryServices.AccountManagement;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace TiaOpennessController.Ui
{
    /// <summary>一条自动修复结果,用于在「AI 安装」页里逐条展示。</summary>
    internal sealed class FixStep
    {
        public FixStep(string status, string title, string detail)
        {
            Status = status;
            Title = title;
            Detail = detail;
        }

        /// <summary>OK / FAIL / INFO。</summary>
        public string Status { get; private set; }

        public string Title { get; private set; }

        public string Detail { get; private set; }
    }

    /// <summary>
    /// 内置的环境自动修复:把当前账户加入 "Siemens TIA Openness" 组,
    /// 并把本程序登记进本机所有 Openness 版本的白名单。
    /// 需要管理员权限;主界面通过 UAC 重新拉起自身(--fix-env)来执行,
    /// 因此用户不需要再右键 .ps1 找"以管理员身份运行"。
    /// </summary>
    internal static class EnvironmentFixer
    {
        public const string FixArgument = "--fix-env";
        public const string ResultArgument = "--result";

        private const string GroupName = "Siemens TIA Openness";

        /// <summary>白名单注册表里允许的版本号,与博途 V15.1~V21 一一对应。</summary>
        private static readonly Regex WhitelistVersion = new Regex(@"^(15\.1|1[6-9]\.0|2[0-1]\.0)$", RegexOptions.Compiled);

        public static string CurrentExePath()
        {
            try
            {
                return Process.GetCurrentProcess().MainModule.FileName;
            }
            catch (Exception)
            {
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LogicVerse.exe");
            }
        }

        /// <summary>修复并写结果文件;resultPath 为空时只执行不写文件(安装包静默调用)。返回进程退出码。</summary>
        public static int Execute(string resultPath)
        {
            List<FixStep> steps;
            int exitCode = 0;

            try
            {
                if (!PublicApiLocator.IsAdministrator)
                {
                    steps = new List<FixStep>
                    {
                        new FixStep("FAIL", "管理员权限", "当前进程不是管理员,无法修改权限组和注册表。")
                    };
                    exitCode = 2;
                }
                else
                {
                    steps = Run(CurrentExePath());
                    foreach (FixStep step in steps)
                    {
                        if (step.Status == "FAIL")
                        {
                            exitCode = 1;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                steps = new List<FixStep>
                {
                    new FixStep("FAIL", "自动修复", ex.Message)
                };
                exitCode = 1;
            }

            // 只允许写主界面约定的临时结果文件,避免被当成"以管理员身份任意写文件"
            if (!string.IsNullOrEmpty(resultPath) && IsSafeResultPath(resultPath))
            {
                try
                {
                    File.WriteAllText(resultPath, Format(steps), new UTF8Encoding(false));
                }
                catch (Exception)
                {
                    // 结果文件写不出来时主界面会走"未获取到结果"的提示
                }
            }

            return exitCode;
        }

        /// <summary>
        /// 结果文件只允许放在 %TEMP% 且文件名以 LogicVerseFix- 开头的 .txt,
        /// 防止有人用 --fix-env --result 参数借管理员进程写任意文件。
        /// </summary>
        public static bool IsSafeResultPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                string full = Path.GetFullPath(path);
                string temp = Path.GetFullPath(Path.GetTempPath());
                string fileName = Path.GetFileName(full);
                return full.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
                       && fileName.StartsWith("LogicVerseFix-", StringComparison.OrdinalIgnoreCase)
                       && fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>真实查询本地组成员(而不是看登录令牌),返回 null 表示查询不了。</summary>
        private static bool? RealGroupMembership()
        {
            try
            {
                using (PrincipalContext context = new PrincipalContext(ContextType.Machine))
                using (GroupPrincipal group = GroupPrincipal.FindByIdentity(context, GroupName))
                {
                    if (group == null)
                    {
                        return false;
                    }

                    string sid = WindowsIdentity.GetCurrent().User.Value;
                    foreach (Principal member in group.GetMembers(false))
                    {
                        try
                        {
                            if (member.Sid != null &&
                                string.Equals(member.Sid.Value, sid, StringComparison.OrdinalIgnoreCase))
                            {
                                return true;
                            }
                        }
                        catch (Exception)
                        {
                            // 个别成员账户解析失败时跳过
                        }
                    }

                    return false;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>执行全部修复步骤;调用方需保证当前进程是管理员。</summary>
        public static List<FixStep> Run(string exePath)
        {
            List<FixStep> steps = new List<FixStep>();
            steps.Add(AddCurrentUserToGroup());
            steps.Add(WriteWhitelist(exePath));
            return steps;
        }

        /// <summary>读取 elevated 子进程写出的结果文件。</summary>
        public static List<FixStep> ReadResult(string resultPath)
        {
            List<FixStep> steps = new List<FixStep>();
            try
            {
                if (!File.Exists(resultPath))
                {
                    steps.Add(new FixStep("FAIL", "修复结果",
                        "没有收到管理员进程的结果,可能是取消了权限授权,或被安全软件拦截。"));
                    return steps;
                }

                foreach (string raw in File.ReadAllLines(resultPath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    string[] parts = line.Split(new[] { '|' }, 3);
                    if (parts.Length < 2)
                    {
                        continue;
                    }

                    steps.Add(new FixStep(parts[0], parts[1], parts.Length > 2 ? parts[2] : string.Empty));
                }
            }
            catch (Exception ex)
            {
                steps.Add(new FixStep("FAIL", "读取修复结果", ex.Message));
            }

            return steps;
        }

        private static string Format(IEnumerable<FixStep> steps)
        {
            StringBuilder sb = new StringBuilder();
            foreach (FixStep step in steps)
            {
                sb.AppendLine(step.Status + "|" + Clean(step.Title) + "|" + Clean(step.Detail));
            }

            return sb.ToString();
        }

        private static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            return text.Replace("\r\n", " ").Replace("\n", " ").Replace("|", "/").Trim();
        }

        /// <summary>用 net localgroup 加组,不依赖 PowerShell 执行策略。</summary>
        private static FixStep AddCurrentUserToGroup()
        {
            // 用本地组的真实成员列表判断:只看登录令牌的话,刚被移出组时仍会误报"已在组中"
            bool? realMember = RealGroupMembership();
            if (realMember == true)
            {
                return new FixStep("OK", "加入权限组", "当前账户已在 \"" + GroupName + "\" 组中。");
            }

            if (realMember == null)
            {
                // 组成员查询不可用时退回登录令牌判断
                try
                {
                    if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(GroupName))
                    {
                        return new FixStep("OK", "加入权限组", "当前账户已在 \"" + GroupName + "\" 组中。");
                    }
                }
                catch (Exception)
                {
                    // 判断失败就照常尝试添加
                }
            }

            string identity;
            try
            {
                identity = WindowsIdentity.GetCurrent().Name;
            }
            catch (Exception ex)
            {
                return new FixStep("FAIL", "加入权限组", "取当前账户名失败:" + ex.Message);
            }

            try
            {
                ProcessStartInfo start = new ProcessStartInfo("net.exe",
                    "localgroup \"" + GroupName + "\" \"" + identity + "\" /add")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    // net.exe 输出用的是控制台代码页,中文系统按默认编码读会乱码
                    StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
                    StandardErrorEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)
                };

                using (Process process = new Process { StartInfo = start })
                {
                    process.Start();

                    // 先把输出读空再等退出:先 ReadToEnd 再 WaitForExit 会让超时判断失效
                    Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
                    Task<string> errorTask = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(15000))
                    {
                        try { process.Kill(); }
                        catch (Exception) { }
                        return new FixStep("FAIL", "加入权限组", "系统命令超时,请稍后重试。");
                    }

                    string output = outputTask.GetAwaiter().GetResult() + errorTask.GetAwaiter().GetResult();
                    int code = process.ExitCode;
                    if (code == 0)
                    {
                        return new FixStep("OK", "加入权限组",
                            "已把 " + identity + " 加入 \"" + GroupName + "\",注销并重新登录后生效。");
                    }

                    if (code == 1378 || output.Contains("1378") ||
                        output.IndexOf("already", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return new FixStep("OK", "加入权限组", "账户已经是 \"" + GroupName + "\" 组成员。");
                    }

                    if (code == 1376 || output.Contains("1376") ||
                        output.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        output.Contains("找不到"))
                    {
                        return new FixStep("FAIL", "加入权限组",
                            "本机没有 \"" + GroupName + "\" 组。请先安装 TIA Portal(V15.1~V21)并勾选 Openness 组件," +
                            "装好后本页点「重新检测」。");
                    }

                    return new FixStep("FAIL", "加入权限组",
                        "加入组失败(错误码 " + code + ")。" + Shorten(output));
                }
            }
            catch (Exception ex)
            {
                return new FixStep("FAIL", "加入权限组", ex.Message);
            }
        }

        /// <summary>按 HKCU/HKLM 的 Openness 版本写入白名单条目(Path/DateModified/FileHash)。</summary>
        private static FixStep WriteWhitelist(string exePath)
        {
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            {
                return new FixStep("INFO", "登记白名单", "没有找到程序文件,已跳过。");
            }

            try
            {
                string fullPath = Path.GetFullPath(exePath);
                string fileName = Path.GetFileName(fullPath);
                string modified = File.GetLastWriteTime(fullPath).ToString("yyyy/M/d HH:mm:ss.fff");
                string hash;
                using (SHA256 sha = SHA256.Create())
                using (FileStream stream = File.OpenRead(fullPath))
                {
                    hash = Convert.ToBase64String(sha.ComputeHash(stream));
                }

                List<string> registered = new List<string>();
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (RegistryKey openness = baseKey.OpenSubKey(@"SOFTWARE\Siemens\Automation\Openness", true))
                    {
                        if (openness == null)
                        {
                            continue;
                        }

                        foreach (string version in openness.GetSubKeyNames())
                        {
                            if (!WhitelistVersion.IsMatch(version))
                            {
                                continue;
                            }

                            using (RegistryKey whitelist = openness.CreateSubKey(version + @"\Whitelist"))
                            {
                                if (whitelist == null)
                                {
                                    continue;
                                }

                                using (RegistryKey appKey = whitelist.CreateSubKey(fileName))
                                {
                                    if (appKey == null)
                                    {
                                        continue;
                                    }

                                    string entryName = null;
                                    List<string> duplicates = new List<string>();
                                    foreach (string child in appKey.GetSubKeyNames())
                                    {
                                        using (RegistryKey entry = appKey.OpenSubKey(child))
                                        {
                                            string existing = entry == null ? null : Convert.ToString(entry.GetValue("Path"));
                                            if (string.IsNullOrEmpty(existing) ||
                                                !string.Equals(existing, fullPath, StringComparison.OrdinalIgnoreCase))
                                            {
                                                continue;
                                            }

                                            if (entryName == null)
                                            {
                                                entryName = child;
                                            }
                                            else
                                            {
                                                duplicates.Add(child);
                                            }
                                        }
                                    }

                                    foreach (string duplicate in duplicates)
                                    {
                                        try { appKey.DeleteSubKeyTree(duplicate, false); }
                                        catch (Exception) { }
                                    }

                                    if (entryName == null)
                                    {
                                        entryName = "Entry";
                                        int index = 0;
                                        while (appKey.OpenSubKey(entryName) != null)
                                        {
                                            index++;
                                            entryName = "Entry (" + index + ")";
                                        }
                                    }

                                    using (RegistryKey entry = appKey.CreateSubKey(entryName))
                                    {
                                        if (entry == null)
                                        {
                                            continue;
                                        }

                                        entry.SetValue("Path", fullPath, RegistryValueKind.String);
                                        entry.SetValue("DateModified", modified, RegistryValueKind.String);
                                        entry.SetValue("FileHash", hash, RegistryValueKind.String);
                                    }

                                    if (!registered.Contains(version))
                                    {
                                        registered.Add(version);
                                    }
                                }
                            }
                        }
                    }
                }

                if (registered.Count == 0)
                {
                    return new FixStep("INFO", "登记白名单",
                        "本机没有 Openness 白名单注册表项,可能没装博途或安装时未勾选 Openness 组件。");
                }

                return new FixStep("OK", "登记白名单",
                    "已登记 Openness 版本:" + string.Join("、", registered.ToArray()) + "。");
            }
            catch (Exception ex)
            {
                return new FixStep("FAIL", "登记白名单", ex.Message);
            }
        }

        private static string Shorten(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            text = Clean(text);
            return text.Length <= 120 ? text : text.Substring(0, 120) + "…";
        }
    }
}

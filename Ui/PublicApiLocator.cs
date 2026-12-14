using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 自动定位本机 TIA Portal V15.1~V21 的 PublicAPI 目录,并检查账户是否具备 Openness 权限。
    /// 不写死任何盘符,也不要求编译时引用某个固定版本的 Siemens.Engineering.dll。
    /// 多个版本同时安装时,默认用已安装的最高版本;打开具体项目时按工程扩展名
    /// (.ap17 / .ap21 等)自动匹配对应版本,避免旧工程被新版博途无声升级。
    ///
    /// 版本目录约定:
    ///   V15.1 的安装目录是 "Portal V15_1",Openness 在 "PublicAPI\V15.1";
    ///   V16~V20 的安装目录是 "Portal V16"~"Portal V20",Openness 在 "PublicAPI\V16"~"V20";
    ///   V21 起 Openness 改为模块化程序集,放在 "PublicAPI\V21\net48"。
    /// </summary>
    internal static class PublicApiLocator
    {
        private const string OpennessGroup = "Siemens TIA Openness";

        /// <summary>V15.1 是当前适配的最低版本;V15.0 的 Openness 接口与后续版本差异过大,不纳入。</summary>
        private static readonly string[] SupportedVersions = { "15.1", "16", "17", "18", "19", "20", "21" };

        private static readonly object Sync = new object();
        private static bool _resolved;
        private static string _path;
        private static string _error;
        private static string _version = string.Empty;
        private static string _preferredVersion = string.Empty;
        private static readonly List<string> _installed = new List<string>();
        private static readonly List<string> _withApi = new List<string>();

        public static bool IsAvailable
        {
            get
            {
                EnsureResolved();
                return _path != null;
            }
        }

        /// <summary>真正包含 Siemens.Engineering*.dll 的目录(V21 一般是 ...\PublicAPI\V21\net48);不可用时返回 null。</summary>
        public static string PublicApiPath
        {
            get
            {
                EnsureResolved();
                return _path;
            }
        }

        /// <summary>实际选用的 TIA Portal 版本号,例如 "15.1" / "17";不可用时返回空字符串。</summary>
        public static string SelectedVersion
        {
            get
            {
                EnsureResolved();
                return _version;
            }
        }

        /// <summary>带 V 前缀的版本号,例如 "V15.1";不可用时返回空字符串。</summary>
        public static string SelectedVersionLabel
        {
            get
            {
                EnsureResolved();
                return _version.Length == 0 ? string.Empty : "V" + _version;
            }
        }

        /// <summary>本机检测到的 TIA Portal 版本,例如 "V15.1、V20";一个都没有时返回 "(无)"。</summary>
        public static string InstalledSummary
        {
            get
            {
                EnsureResolved();
                if (_installed.Count == 0)
                {
                    return "(无)";
                }

                return string.Join("、", _installed.ToArray());
            }
        }

        /// <summary>是否检测到任意版本的博途安装目录(不要求含 Openness)。</summary>
        public static bool AnyTiaInstalled
        {
            get
            {
                EnsureResolved();
                return _installed.Count > 0;
            }
        }

        /// <summary>是否检测到任意版本的 Openness 程序集。</summary>
        public static bool AnyOpennessComponent
        {
            get
            {
                EnsureResolved();
                return _withApi.Count > 0;
            }
        }

        /// <summary>当前 Windows 账户是否已在 "Siemens TIA Openness" 组中。</summary>
        public static bool InOpennessGroup
        {
            get { return IsInOpennessGroup(); }
        }

        /// <summary>当前进程是否以管理员身份运行。</summary>
        public static bool IsAdministrator
        {
            get
            {
                try
                {
                    WindowsPrincipal principal = new WindowsPrincipal(WindowsIdentity.GetCurrent());
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        /// <summary>不可用时的中文原因说明。</summary>
        public static string ErrorMessage
        {
            get
            {
                EnsureResolved();
                return _error;
            }
        }

        /// <summary>
        /// 指定本次要用的博途版本(打开项目时按工程扩展名匹配会调用)。
        /// 必须在 Openness 程序集真正加载之前调用;返回 true 表示精确匹配到该版本,
        /// 返回 false 表示本机没有该版本的 Openness,已回退到其他可用版本。
        /// </summary>
        public static bool SelectVersion(string version)
        {
            lock (Sync)
            {
                _preferredVersion = string.IsNullOrEmpty(version) ? string.Empty : version;
                ResetState();
                EnsureResolved();
                return _path != null &&
                       string.Equals(_version, _preferredVersion, StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// 按工程文件扩展名推断需要的博途版本:.ap17 → "17",.ap21 → "21",.ap15_1 → "15.1"。
        /// 识别不了时返回空字符串(此时保持默认的最高版本)。
        /// </summary>
        public static string VersionFromProjectPath(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath))
            {
                return string.Empty;
            }

            string extension = Path.GetExtension(projectPath);
            if (string.IsNullOrEmpty(extension))
            {
                return string.Empty;
            }

            Match match = Regex.Match(extension, @"^\.ap(?<major>\d+)(?:_(?<minor>\d+))?$",
                RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                return string.Empty;
            }

            string version = match.Groups["major"].Value;
            if (match.Groups["minor"].Success)
            {
                version += "." + match.Groups["minor"].Value;
            }
            else if (version == "15")
            {
                // V15.1 的工程有时仍写作 .ap15
                version = "15.1";
            }

            return Array.IndexOf(SupportedVersions, version) >= 0 ? version : string.Empty;
        }

        /// <summary>
        /// 从正在运行的博途进程推断版本(不加载 Openness,毫秒级)。
        /// 用于「自动检测」:先确定用户开的是哪个版本的博途,再加载对应 Openness。
        /// 没有运行中的博途或读不到进程路径时返回空字符串。
        /// </summary>
        public static string DetectRunningVersion()
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName("Siemens.Automation.Portal");
            }
            catch (Exception)
            {
                return string.Empty;
            }

            string best = string.Empty;
            foreach (Process process in processes)
            {
                try
                {
                    string file = process.MainModule == null ? string.Empty : process.MainModule.FileName;
                    string version = ParsePortalVersion(file);
                    if (version.Length > 0 && (best.Length == 0 || CompareVersion(version, best) > 0))
                    {
                        best = version;
                    }
                }
                catch (Exception)
                {
                    // 权限不足读不到进程路径时忽略这个进程
                }
                finally
                {
                    process.Dispose();
                }
            }

            return best;
        }

        private static string ParsePortalVersion(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }

            Match match = Regex.Match(path, @"Portal V(?<v>\d+(?:_\d+)?)", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                return string.Empty;
            }

            string version = match.Groups["v"].Value.Replace('_', '.');
            return Array.IndexOf(SupportedVersions, version) >= 0 ? version : string.Empty;
        }

        /// <summary>当前是否有博途进程在运行(不要求能读到进程路径)。</summary>
        public static bool IsPortalRunning()
        {
            try
            {
                Process[] processes = Process.GetProcessesByName("Siemens.Automation.Portal");
                bool running = processes.Length > 0;
                foreach (Process process in processes)
                {
                    process.Dispose();
                }

                return running;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>给「AI 辅助安装」页用的完整诊断报告。</summary>
        public static string DiagnosisReport()
        {
            EnsureResolved();

            StringBuilder report = new StringBuilder();
            report.AppendLine("支持的博途版本:V15.1、V16、V17、V18、V19、V20、V21");
            report.AppendLine("版本选择策略:" +
                              (string.IsNullOrEmpty(_preferredVersion)
                                  ? "自动(已安装的最高版本)"
                                  : "按当前工程指定 V" + _preferredVersion +
                                    (_path != null && !string.Equals(_version, _preferredVersion, StringComparison.Ordinal)
                                        ? "(本机不可用,已回退到 V" + _version + ")"
                                        : string.Empty)));
            if (_installed.Count == 0)
            {
                report.AppendLine("已安装的博途:未检测到");
            }
            else
            {
                List<string> names = new List<string>();
                foreach (string version in _installed)
                {
                    names.Add("V" + version + (_withApi.Contains(version) ? "(含 Openness)" : "(缺少 Openness)"));
                }

                report.AppendLine("已安装的博途:" + string.Join("、", names.ToArray()));
            }

            report.AppendLine("当前选用:" + (_path == null ? "无" : "V" + _version));
            if (_path != null)
            {
                report.AppendLine("Openness 目录:" + _path);
            }

            report.AppendLine("Openness 权限组 \"" + OpennessGroup + "\":" +
                              (IsInOpennessGroup() ? "已加入" : "未加入(需要管理员配置后注销重新登录)"));
            report.AppendLine("当前进程管理员权限:" + (IsAdministrator ? "是" : "否"));

            if (_path == null)
            {
                report.AppendLine();
                report.AppendLine("不可用原因:");
                report.Append(_error ?? "未知原因");
            }
            else
            {
                report.AppendLine("环境检查:通过,可以直接连接博途。");
            }

            return report.ToString().TrimEnd();
        }

        /// <summary>重装/新装博途后重新探测(界面上「重新检测」会用到)。</summary>
        public static void Reload()
        {
            lock (Sync)
            {
                ResetState();
            }
        }

        private static void ResetState()
        {
            _resolved = false;
            _path = null;
            _error = null;
            _version = string.Empty;
            _installed.Clear();
            _withApi.Clear();
        }

        private static void EnsureResolved()
        {
            lock (Sync)
            {
                if (_resolved)
                {
                    return;
                }

                _resolved = true;
                string version;
                string error;
                _path = Locate(out version, out error);
                _version = version;
                _error = error;
            }
        }

        private static string Locate(out string version, out string error)
        {
            version = string.Empty;

            Dictionary<string, string> roots = FindInstallRoots();
            _installed.Clear();
            _withApi.Clear();
            foreach (KeyValuePair<string, string> pair in roots)
            {
                _installed.Add(pair.Key);
            }

            _installed.Sort(CompareVersion);

            if (roots.Count == 0)
            {
                error = "未检测到 TIA Portal V15.1~V21。请先安装其中任意一个版本," +
                        "并在安装时勾选 Openness 组件。";
                return null;
            }

            // 装了博途但没勾 Openness 的机器也算"已安装",只是不能调用接口。
            // 这里先挑出真正带 Siemens.Engineering*.dll 的版本,一个都没有时给出补装提示。
            foreach (KeyValuePair<string, string> pair in roots)
            {
                if (FindApiDirectory(pair.Value, pair.Key) != null)
                {
                    _withApi.Add(pair.Key);
                }
            }

            if (_withApi.Count == 0)
            {
                error = "检测到 TIA Portal " + VersionNames(roots.Keys) +
                        ",但没有找到 Openness 组件。\n\n" +
                        "V21 的 Openness 位于 PublicAPI\\V21\\net48(里面应有 Siemens.Engineering.Base.dll 等文件)," +
                        "该目录为空说明安装时没勾 Openness。\n" +
                        "请用 TIA Portal 安装程序做\"修改安装/添加组件\",勾选 Openness," +
                        "装完重跑一次 \"配置环境.ps1\"。";
                return null;
            }

            // 打开具体工程时按工程版本精确匹配;没有指定或本机没装该版本时用最高版本。
            string chosen = !string.IsNullOrEmpty(_preferredVersion) && _withApi.Contains(_preferredVersion)
                ? _preferredVersion
                : Highest(_withApi);

            string publicApi = FindApiDirectory(roots[chosen], chosen);
            if (publicApi == null)
            {
                error = "已安装 TIA Portal V" + chosen + ",但没有找到 Openness 组件(\n" +
                        Path.Combine(roots[chosen], "PublicAPI", "V" + chosen) +
                        "\n)。请用 TIA Portal 安装程序补装 Openness。";
                return null;
            }

            if (!IsInOpennessGroup())
            {
                error = "当前 Windows 账户不在 \"" + OpennessGroup + "\" 组中,无法调用 Openness。\n\n" +
                        "请右键以管理员身份运行安装目录下的 \"配置环境.ps1\",完成后注销并重新登录 Windows。";
                return null;
            }

            version = chosen;
            error = null;
            return publicApi;
        }

        /// <summary>
        /// 找出版本目录下真正存放 Openness 程序集的子目录。
        /// V15.1~V20 是 PublicAPI\Vxx;V21 起是 PublicAPI\Vxx\net48(模块化程序集)。
        /// </summary>
        private static string FindApiDirectory(string installRoot, string version)
        {
            string baseDir = Path.Combine(installRoot, "PublicAPI", "V" + version);

            // V21 起优先用 net48 子目录
            string net48 = Path.Combine(baseDir, "net48");
            if (HasEngineeringAssembly(net48))
            {
                return net48;
            }

            if (HasEngineeringAssembly(baseDir))
            {
                return baseDir;
            }

            // 以后若再换目标框架目录名,只接受 net4x,避免误加载 net8.0 等不兼容程序集
            try
            {
                foreach (string child in Directory.GetDirectories(baseDir))
                {
                    string name = Path.GetFileName(child);
                    if (name.StartsWith("net4", StringComparison.OrdinalIgnoreCase) &&
                        HasEngineeringAssembly(child))
                    {
                        return child;
                    }
                }
            }
            catch (Exception)
            {
                // 目录不可读时按"没有 Openness"处理
            }

            return null;
        }

        /// <summary>目录里是否有 Openness 程序集(单文件版或多模块版的 Base/Step7 等)。</summary>
        private static bool HasEngineeringAssembly(string directory)
        {
            try
            {
                return !string.IsNullOrEmpty(directory) &&
                       Directory.Exists(directory) &&
                       Directory.GetFiles(directory, "Siemens.Engineering*.dll").Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Highest(IEnumerable<string> versions)
        {
            string highest = null;
            foreach (string version in versions)
            {
                if (highest == null || CompareVersion(version, highest) > 0)
                {
                    highest = version;
                }
            }

            return highest ?? string.Empty;
        }

        private static int CompareVersion(string left, string right)
        {
            double leftValue = ParseVersionValue(left);
            double rightValue = ParseVersionValue(right);
            return leftValue < rightValue ? -1 : (leftValue > rightValue ? 1 : 0);
        }

        private static double ParseVersionValue(string version)
        {
            double value;
            return double.TryParse(version, NumberStyles.Number, CultureInfo.InvariantCulture, out value)
                ? value
                : 0;
        }

        /// <summary>把版本号拼成 "V15.1、V17" 这样的中文列表。</summary>
        private static string VersionNames(IEnumerable<string> versions)
        {
            List<string> sorted = new List<string>(versions);
            sorted.Sort(CompareVersion);
            List<string> names = new List<string>();
            foreach (string version in sorted)
            {
                names.Add("V" + version);
            }

            return string.Join("、", names.ToArray());
        }

        /// <summary>读注册表 _InstalledSW\TIAPxx\Global\Path,再回退到常见安装路径。</summary>
        private static Dictionary<string, string> FindInstallRoots()
        {
            Dictionary<string, string> roots = new Dictionary<string, string>();

            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (RegistryKey products = baseKey.OpenSubKey(@"SOFTWARE\Siemens\Automation\_InstalledSW"))
                    {
                        if (products == null)
                        {
                            continue;
                        }

                        foreach (string name in products.GetSubKeyNames())
                        {
                            if (!name.StartsWith("TIAP", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            string version;
                            if (!TryParseVersion(name.Substring(4), out version))
                            {
                                continue;
                            }

                            using (RegistryKey global = products.OpenSubKey(name + @"\Global"))
                            {
                                string path = global == null ? null : Convert.ToString(global.GetValue("Path"));
                                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                                {
                                    roots[version] = path;
                                }
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // 注册表不可读时继续用路径探测兜底
                }
            }

            if (roots.Count > 0)
            {
                return roots;
            }

            foreach (string candidate in CandidateRoots())
            {
                foreach (string version in SupportedVersions)
                {
                    if (roots.ContainsKey(version))
                    {
                        continue;
                    }

                    string root = candidate.Replace("{v}", InstallFolderName(version));
                    if (Directory.Exists(root))
                    {
                        roots[version] = root;
                    }
                }
            }

            return roots;
        }

        /// <summary>注册表里叫 TIAP15_1 / TIAP16 / TIAP17_1,转换成 "15.1" / "16" / "17.1"。</summary>
        private static bool TryParseVersion(string text, out string version)
        {
            version = string.Empty;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            string candidate;
            int underscore = text.IndexOf('_');
            if (underscore > 0)
            {
                candidate = text.Substring(0, underscore) + "." + text.Substring(underscore + 1);
            }
            else
            {
                candidate = text;
            }

            // 注册表里偶有 TIAP21_0 这种写法,统一归一成主版本号 "21"
            if (candidate.EndsWith(".0", StringComparison.Ordinal))
            {
                candidate = candidate.Substring(0, candidate.Length - 2);
            }

            if (Array.IndexOf(SupportedVersions, candidate) < 0)
            {
                return false;
            }

            version = candidate;
            return true;
        }

        /// <summary>安装根目录里 "Portal " 后面的名字:V15.1 是 V15_1,其余是 V16~V21。</summary>
        private static string InstallFolderName(string version)
        {
            return version == "15.1" ? "V15_1" : "V" + version;
        }

        private static IEnumerable<string> CandidateRoots()
        {
            string[] relative =
            {
                @"Siemens\Automation\Portal {v}",
                @"Portal {v}"
            };

            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                {
                    continue;
                }

                foreach (string suffix in relative)
                {
                    yield return Path.Combine(drive.RootDirectory.FullName, suffix);
                }
            }
        }

        private static bool IsInOpennessGroup()
        {
            try
            {
                WindowsPrincipal principal = new WindowsPrincipal(WindowsIdentity.GetCurrent());
                return principal.IsInRole(OpennessGroup);
            }
            catch (Exception)
            {
                // 判断不了就放行,交给博途自己报权限错误
                return true;
            }
        }
    }
}

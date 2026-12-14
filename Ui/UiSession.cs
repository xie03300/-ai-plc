using System;
using System.Collections.Generic;
using System.IO;

namespace TiaOpennessController.Ui
{
    /// <summary>要写进 PLC 变量表的一条变量。</summary>
    internal sealed class PlcTagSpec
    {
        public string Name { get; set; }
        public string DataType { get; set; }
        public string Address { get; set; }
    }

    /// <summary>PLC 变量表里的一条变量(只读展示用)。</summary>
    internal sealed class PlcTagInfo
    {
        public string Table { get; set; }
        public string Name { get; set; }
        public string DataType { get; set; }
        public bool? Accessible { get; set; }
        public bool? Writable { get; set; }
        public string Comment { get; set; }
    }

    /// <summary>一条编译消息(不再直接暴露 Siemens 的类型,便于多版本运行)。</summary>
    internal sealed class CompileMessage
    {
        public string State { get; set; }
        public string Path { get; set; }
        public string Description { get; set; }
    }

    /// <summary>一次编译的结果摘要。</summary>
    internal sealed class CompileReport
    {
        public string State { get; set; }
        public int ErrorCount { get; set; }
        public int WarningCount { get; set; }
        public List<CompileMessage> Messages { get; private set; } = new List<CompileMessage>();
    }

    /// <summary>项目里的一个设备(一般就是 CPU)。</summary>
    internal sealed class ProjectDeviceInfo
    {
        public string Name { get; set; }
        public string TypeId { get; set; }
        public List<string> PlcNames { get; private set; } = new List<string>();

        /// <summary>列表里一行显示的内容:设备名 · 订货号/固件 · PLC 软件名。</summary>
        public string Summary
        {
            get
            {
                string text = Name;
                if (!string.IsNullOrEmpty(TypeId))
                {
                    text += " · " + TypeId;
                }

                if (PlcNames.Count > 0)
                {
                    text += " · PLC " + string.Join("、", PlcNames.ToArray());
                }

                return text;
            }
        }
    }

    /// <summary>项目里的一个程序块及其编译状态。</summary>
    internal sealed class ProjectBlockInfo
    {
        public string PlcName { get; set; }
        public string Kind { get; set; }
        public string Name { get; set; }
        public int Number { get; set; }
        public string Language { get; set; }
        // null 表示当前 Openness 版本读不到该属性
        public bool? Consistent { get; set; }
        public DateTime? CompileDate { get; set; }
    }

    /// <summary>项目页"项目概览"要显示的全部信息。</summary>
    internal sealed class ProjectOverview
    {
        public string ProjectName { get; set; }
        public DateTime LoadedAt { get; set; }
        public List<ProjectDeviceInfo> Devices { get; private set; } = new List<ProjectDeviceInfo>();
        public List<ProjectBlockInfo> Blocks { get; private set; } = new List<ProjectBlockInfo>();
    }

    /// <summary>
    /// 界面用的 Openness 会话:持有 TiaPortal / Project,提供打开项目、导入 SCL、生成块、编译、保存。
    /// 所有 Openness 对象都用 object + dynamic 访问,运行时才按本机已安装的版本加载 DLL,
    /// 所以同一个安装包可以对接 TIA Portal V15.1~V21。
    /// 所有方法都在后台线程调用,日志通过回调抛给界面。
    /// </summary>
    internal sealed class UiSession : IDisposable
    {
        private object _portal;
        private object _project;
        // 项目是不是由本程序打开/新建的。自动接管博途里已有的项目时为 false,
        // 退出时不能去 Close 它,否则会把用户正在编辑的项目一起关掉。
        private bool _closeOnDispose;

        private readonly List<object> _plcs = new List<object>();
        private readonly List<string> _plcNames = new List<string>();

        public string ProjectName
        {
            get
            {
                if (_project == null)
                {
                    return string.Empty;
                }

                return OpennessRuntime.Text(((dynamic)_project).Name);
            }
        }

        /// <summary>当前项目文件的真实路径(让界面不要自己猜目录结构)。</summary>
        public string ProjectPath
        {
            get
            {
                return _project == null ? string.Empty : (ReadProjectPath(_project) ?? string.Empty);
            }
        }

        /// <summary>当前项目里所有 PLC 的名称,给界面下拉框用。</summary>
        public IList<string> PlcNames
        {
            get { return _plcNames; }
        }

        public void OpenProject(string projectPath, Action<string> log)
        {
            if (!File.Exists(projectPath))
            {
                throw new FileNotFoundException("项目文件不存在。", projectPath);
            }

            string fullPath = Path.GetFullPath(projectPath);

            // 博途里已经开着这个项目时必须"挂上去"。new TiaPortal(WithUserInterface) 会再起一个
            // 新实例,新实例去 Open 同一个项目就会报"它已在计算机…被用户打开"。
            if (TryAttachToOpenInstance(fullPath, log))
            {
                log("项目已打开(接管博途里正在编辑的那个): " + ProjectName);
                LoadPlcs(log);
                return;
            }

            // 已经开着但挂接失败时,别再起新实例去 Open:新实例会报
            // "存储区域为只读"这种看不懂的错误。直接给一句人能看懂的提示。
            if (IsProjectOpenElsewhere(fullPath, log))
            {
                throw new InvalidOperationException(
                    "这个项目已经在另一个博途窗口里打开,但本软件没能挂接上去。" +
                    "请先关闭那个博途窗口(或在博途里关掉这个项目)后,再点\"打开项目\"。");
            }

            EnsurePortal(log);

            object target = FindOpened(fullPath, log);
            bool openedByUs = false;
            if (target == null)
            {
                log("正在打开项目: " + fullPath);
                dynamic projects = ((dynamic)_portal).Projects;
                try
                {
                    target = projects.Open(new FileInfo(fullPath));
                }
                catch (Exception ex)
                {
                    if (ex.Message.IndexOf("存储区域", StringComparison.Ordinal) >= 0 ||
                        ex.Message.IndexOf("read-only", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        throw new InvalidOperationException(
                            "博途打不开这个项目:存储区域为只读。常见原因:" +
                            "1) 项目已经在另一个博途窗口里打开;" +
                            "2) 项目所在文件夹博途没有写权限;" +
                            "3) 项目放在只读的 U 盘/网络盘上。" +
                            "处理:先关闭所有博途窗口再试;仍然不行就把项目文件夹复制到" +
                            " C:\\Users\\你的用户名\\Documents\\Automation 下再打开。", ex);
                    }

                    throw;
                }

                openedByUs = true;
            }

            _project = target;
            _closeOnDispose = openedByUs;
            log("项目已打开: " + ProjectName);
            LoadPlcs(log);
        }

        /// <summary>已经挂在当前会话里的项目里找:先按路径,再退化到按名字。</summary>
        private object FindOpened(string fullPath, Action<string> log)
        {
            string projectName = Path.GetFileNameWithoutExtension(fullPath);
            foreach (object openedObj in OpennessRuntime.Enumerate(((dynamic)_portal).Projects))
            {
                dynamic opened = openedObj;
                string openedPath = ReadProjectPath(openedObj);
                string openedName = OpennessRuntime.Text(opened.Name);

                if (openedPath != null &&
                    string.Equals(openedPath, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    log("这个项目已经在博途里打开,直接接管: " + openedName);
                    return openedObj;
                }

                if ((openedPath == null || openedPath.Length == 0) &&
                    string.Equals(openedName, projectName, StringComparison.OrdinalIgnoreCase))
                {
                    log("这个项目已经在博途里打开,直接接管: " + openedName);
                    return openedObj;
                }
            }

            return null;
        }

        private static string ReadProjectPath(object openedObj)
        {
            try
            {
                dynamic opened = openedObj;
                object path = opened.Path;
                if (path == null)
                {
                    return null;
                }

                return OpennessRuntime.Text(((dynamic)path).FullName);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 如果某个正在运行的博途实例里已经打开了这个项目,就用 TiaPortalProcess.Attach()
        /// 挂到那个实例,并把会话换过去(不新建实例、不再 Open)。
        /// </summary>
        private bool TryAttachToOpenInstance(string fullPath, Action<string> log)
        {
            object processes;
            try
            {
                processes = OpennessRuntime.InvokeStatic("TiaPortal", "GetProcesses");
            }
            catch (Exception ex)
            {
                log("无法枚举博途进程: " + ex.Message);
                return false;
            }

            foreach (object processObj in OpennessRuntime.Enumerate(processes))
            {
                dynamic process = processObj;
                FileInfo path;
                try
                {
                    path = (FileInfo)process.ProjectPath;
                }
                catch (Exception)
                {
                    // 这个实例里没有项目
                    continue;
                }

                if (path == null || !string.Equals(path.FullName, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                log("博途里已经打开了这个项目,直接挂到这个实例...");
                object attached;
                try
                {
                    attached = process.Attach();
                }
                catch (Exception ex)
                {
                    log("挂接博途实例失败: " + ex.Message);
                    continue;
                }

                object found = PickProject(attached, fullPath);
                if (found == null)
                {
                    log("挂接成功,但这个实例里没找到项目 " + Path.GetFileNameWithoutExtension(fullPath) + "。");
                    continue;
                }

                if (_portal != null && !ReferenceEquals(_portal, attached))
                {
                    try
                    {
                        ((dynamic)_portal).Dispose();
                    }
                    catch (Exception)
                    {
                        // 旧会话可能连的是空实例,放不掉也无所谓
                    }
                }

                _portal = attached;
                _project = found;
                _closeOnDispose = false;
                ClearPlcs();
                return true;
            }

            return false;
        }

        /// <summary>有没有哪个正在运行的博途实例已经开着这个项目(不 Attach,只读路径)。</summary>
        private static bool IsProjectOpenElsewhere(string fullPath, Action<string> log)
        {
            object processes;
            try
            {
                processes = OpennessRuntime.InvokeStatic("TiaPortal", "GetProcesses");
            }
            catch (Exception)
            {
                return false;
            }

            foreach (object processObj in OpennessRuntime.Enumerate(processes))
            {
                try
                {
                    dynamic process = processObj;
                    FileInfo path = (FileInfo)process.ProjectPath;
                    if (path != null && string.Equals(path.FullName, fullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        log("博途里已经有这个项目,但没能挂接上去。");
                        return true;
                    }
                }
                catch (Exception)
                {
                    // 这个实例里没有项目,跳过
                }
            }

            return false;
        }

        private static object PickProject(object portalObj, string fullPath)
        {
            object first = null;
            dynamic portal = portalObj;
            foreach (object openedObj in OpennessRuntime.Enumerate(portal.Projects))
            {
                if (first == null)
                {
                    first = openedObj;
                }

                dynamic opened = openedObj;
                string openedPath = ReadProjectPath(openedObj);
                if (openedPath != null && string.Equals(openedPath, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    return openedObj;
                }
            }

            return first;
        }

        /// <summary>
        /// 只读取"正在运行的博途里当前打开的项目路径",不建立 Openness 会话。
        /// 走 TiaPortalProcess.ProjectPath,不调用 Attach,所以不会把界面卡住。
        /// </summary>
        public static bool TryFindOpenProject(out string projectPath, out string projectName,
            Action<string> log)
        {
            projectPath = string.Empty;
            projectName = string.Empty;

            object processesObj;
            try
            {
                processesObj = OpennessRuntime.InvokeStatic("TiaPortal", "GetProcesses");
            }
            catch (Exception ex)
            {
                log("无法枚举博途进程: " + ex.Message);
                return false;
            }

            List<object> processes = new List<object>();
            foreach (object process in OpennessRuntime.Enumerate(processesObj))
            {
                processes.Add(process);
            }

            log("检测到 " + processes.Count + " 个正在运行的博途实例。");
            foreach (object processObj in processes)
            {
                dynamic process = processObj;
                FileInfo path;
                try
                {
                    path = (FileInfo)process.ProjectPath;
                }
                catch (Exception)
                {
                    // 这个实例里还没有打开项目
                    continue;
                }

                if (path == null)
                {
                    continue;
                }

                projectPath = path.FullName;
                projectName = Path.GetFileNameWithoutExtension(path.Name);
                log("博途里当前打开的项目: " + projectPath);
                return true;
            }

            log("正在运行的博途里没有已打开的项目。");
            return false;
        }

        /// <summary>
        /// 新建一个空项目并插入一个 CPU。deviceTypeIds 按优先级排列,逐个尝试,
        /// 因为不同机器安装的 HSP/固件版本不同,型号标识必须与实际硬件目录匹配。
        /// </summary>
        public void CreateProject(string directory, string projectName, IList<string> deviceTypeIds,
            string deviceName, string modelKey, Action<string> log)
        {
            EnsurePortal(log);

            DirectoryInfo target = new DirectoryInfo(directory);
            if (!target.Exists)
            {
                target.Create();
            }

            log("正在新建项目: " + Path.Combine(target.FullName, projectName));
            dynamic projects = ((dynamic)_portal).Projects;
            try
            {
                _project = projects.Create(target, projectName);
            }
            catch (Exception ex)
            {
                if (ex.Message.IndexOf("非空", StringComparison.Ordinal) >= 0 ||
                    ex.Message.IndexOf("not empty", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    throw new InvalidOperationException(
                        "博途要求新建项目的文件夹必须是空的,但 " + target.FullName +
                        " 里已经有文件。请换一个空文件夹,或在这个目录下新建一个子文件夹再选它。", ex);
                }

                throw;
            }
            _closeOnDispose = true;
            log("项目已创建: " + ProjectName);

            bool added = false;
            int attempts = 0;

            // 先试上次成功过的标识,命中就不用再按列表遍历(9 组型号最坏要试上百次)
            string cachedId;
            if (PlcProbeCache.TryGet(modelKey, out cachedId))
            {
                attempts++;
                try
                {
                    dynamic devices = ((dynamic)_project).Devices;
                    object device = devices.CreateWithItem(cachedId, deviceName, deviceName);
                    log("已添加设备: " + OpennessRuntime.Text(((dynamic)device).Name) + "  (" + cachedId + ",缓存命中)");
                    added = true;
                }
                catch (Exception)
                {
                    // 换过博途版本后这个标识可能已失效:删掉缓存,退回逐个探测
                    PlcProbeCache.Forget(modelKey);
                    log("缓存的 CPU 型号标识已失效,重新逐个探测固件版本...");
                }
            }

            if (!added)
            {
                foreach (string typeId in deviceTypeIds)
                {
                    attempts++;
                    try
                    {
                        dynamic devices = ((dynamic)_project).Devices;
                        object device = devices.CreateWithItem(typeId, deviceName, deviceName);
                        log("已添加设备: " + OpennessRuntime.Text(((dynamic)device).Name) + "  (" + typeId + ")");
                        added = true;
                        PlcProbeCache.Remember(modelKey, typeId);
                        break;
                    }
                    catch (Exception)
                    {
                        // 该固件版本在本机硬件目录里不存在,安静地换下一个
                    }
                }
            }

            if (!added)
            {
                throw new InvalidOperationException(
                    "项目已创建,但尝试了 " + attempts + " 个固件版本都没有找到可用的 CPU 型号。" +
                    "请在博途里更新该系列的硬件支持包(HSP),或手动添加设备后再打开该项目。");
            }

            ((dynamic)_project).Save();
            log("项目已保存。");
            LoadPlcs(log);
        }

        private void EnsurePortal(Action<string> log)
        {
            if (_portal != null && !PortalAlive())
            {
                // 博途被关掉/项目被断开后,原来那个 TiaPortal 对象会变成"已释放",
                // 再调用就报 Access to a disposed object。这里直接重建连接。
                log("之前的博途连接已经失效(博途被关闭或项目已断开),重新连接...");
                try
                {
                    ((dynamic)_portal).Dispose();
                }
                catch (Exception)
                {
                    // 已经释放过了,忽略
                }

                _portal = null;
                _project = null;
                _closeOnDispose = false;
                ClearPlcs();
            }

            if (_portal != null)
            {
                return;
            }

            log("正在启动/连接博途 V" + PublicApiLocator.SelectedVersion + "(WithUserInterface)...");
            _portal = OpennessRuntime.CreatePortal();
            log("博途已就绪。");
        }

        /// <summary>用一个很便宜的读取来试探会话是否还活着;博途退出后这里会抛异常。</summary>
        private bool PortalAlive()
        {
            try
            {
                foreach (object project in OpennessRuntime.Enumerate(((dynamic)_portal).Projects))
                {
                    break;
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void LoadPlcs(Action<string> log)
        {
            ClearPlcs();
            foreach (object deviceObj in OpennessRuntime.Enumerate(((dynamic)_project).Devices))
            {
                dynamic device = deviceObj;
                log("设备: " + OpennessRuntime.Text(device.Name));
                foreach (object itemObj in OpennessRuntime.Enumerate(device.DeviceItems))
                {
                    object container;
                    try
                    {
                        container = OpennessRuntime.GetService(itemObj, "SoftwareContainer");
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    if (container == null)
                    {
                        continue;
                    }

                    object software = ((dynamic)container).Software;
                    if (software == null || !LooksLikePlcSoftware(software))
                    {
                        continue;
                    }

                    _plcs.Add(software);
                    string name = OpennessRuntime.Text(((dynamic)software).Name);
                    _plcNames.Add(name);
                    log("  PLC 软件: " + name);
                }
            }
        }

        private static bool LooksLikePlcSoftware(object software)
        {
            if (OpennessRuntime.IsOfType(software, "PlcSoftware"))
            {
                return true;
            }

            // 某些版本返回的是远程代理,IsInstanceOfType 判断不出来,退化成看有没有 BlockGroup
            try
            {
                object blockGroup = ((dynamic)software).BlockGroup;
                return blockGroup != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void ClearPlcs()
        {
            _plcs.Clear();
            _plcNames.Clear();
        }

        /// <summary>
        /// 读出项目里的设备(CPU)和所有程序块,以及每个块是不是已编译。
        /// 只在界面线程调用一次,项目不大时耗时很短。
        /// </summary>
        public ProjectOverview GetOverview(Action<string> log)
        {
            ProjectOverview overview = new ProjectOverview
            {
                ProjectName = ProjectName,
                LoadedAt = DateTime.Now
            };

            foreach (object deviceObj in OpennessRuntime.Enumerate(((dynamic)_project).Devices))
            {
                ProjectDeviceInfo device = new ProjectDeviceInfo
                {
                    Name = OpennessRuntime.Text(OpennessRuntime.GetProperty(deviceObj, "Name")),
                    TypeId = CleanOrderNumber(OpennessRuntime.Text(OpennessRuntime.GetProperty(deviceObj, "TypeIdentifier")))
                };

                foreach (object itemObj in OpennessRuntime.Enumerate(OpennessRuntime.GetProperty(deviceObj, "DeviceItems")))
                {
                    if (string.IsNullOrEmpty(device.TypeId))
                    {
                        device.TypeId = CleanOrderNumber(
                            OpennessRuntime.Text(OpennessRuntime.GetProperty(itemObj, "TypeIdentifier")));
                    }

                    string plcName = TryReadPlcName(itemObj);
                    if (plcName != null && !device.PlcNames.Contains(plcName))
                    {
                        device.PlcNames.Add(plcName);
                    }
                }

                overview.Devices.Add(device);
            }

            for (int i = 0; i < _plcs.Count; i++)
            {
                string plcName = i < _plcNames.Count ? _plcNames[i] : string.Empty;
                CollectBlocks(OpennessRuntime.GetProperty(_plcs[i], "BlockGroup"), plcName, overview.Blocks);
            }

            log("已从博途读取项目概览:" + overview.Devices.Count + " 个设备、" +
                overview.Blocks.Count + " 个程序块。");
            return overview;
        }

        /// <summary>同一个设备下可能有多个 PLC 软件(例如一个 CPU 里跑多个),这里返回 PLC 软件名。</summary>
        private static string TryReadPlcName(object deviceItem)
        {
            try
            {
                object container = OpennessRuntime.GetService(deviceItem, "SoftwareContainer");
                if (container == null)
                {
                    return null;
                }

                object software = ((dynamic)container).Software;
                return software == null ? null : OpennessRuntime.Text(OpennessRuntime.GetProperty(software, "Name"));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void CollectBlocks(object groupObj, string plcName, List<ProjectBlockInfo> blocks)
        {
            if (groupObj == null)
            {
                return;
            }

            foreach (object blockObj in OpennessRuntime.Enumerate(OpennessRuntime.GetProperty(groupObj, "Blocks")))
            {
                blocks.Add(ReadBlock(blockObj, plcName));
            }

            // 程序块可以放在用户组里,逐层往下找
            foreach (object childObj in OpennessRuntime.Enumerate(OpennessRuntime.GetProperty(groupObj, "Groups")))
            {
                CollectBlocks(childObj, plcName, blocks);
            }
        }

        private static ProjectBlockInfo ReadBlock(object blockObj, string plcName)
        {
            ProjectBlockInfo info = new ProjectBlockInfo
            {
                PlcName = plcName,
                Name = OpennessRuntime.Text(OpennessRuntime.GetProperty(blockObj, "Name")),
                Kind = BlockKind(blockObj)
            };

            object number = OpennessRuntime.GetProperty(blockObj, "Number");
            if (number != null)
            {
                info.Number = Convert.ToInt32(number);
            }

            info.Language = OpennessRuntime.Text(OpennessRuntime.GetProperty(blockObj, "ProgrammingLanguage"));

            object consistent = OpennessRuntime.GetProperty(blockObj, "IsConsistent");
            if (consistent is bool)
            {
                info.Consistent = (bool)consistent;
            }

            object compileDate = OpennessRuntime.GetProperty(blockObj, "CompileDate");
            if (compileDate is DateTime && ((DateTime)compileDate).Year > 1990)
            {
                info.CompileDate = (DateTime)compileDate;
            }

            return info;
        }

        /// <summary>判断块是 OB/FB/FC 还是 DB:先按运行时类型,类型判断不出来再按类名兜底。</summary>
        private static string BlockKind(object blockObj)
        {
            if (OpennessRuntime.IsOfType(blockObj, "OB"))
            {
                return "OB";
            }

            if (OpennessRuntime.IsOfType(blockObj, "FB"))
            {
                return "FB";
            }

            if (OpennessRuntime.IsOfType(blockObj, "FC"))
            {
                return "FC";
            }

            if (OpennessRuntime.IsOfType(blockObj, "GlobalDB") ||
                OpennessRuntime.IsOfType(blockObj, "InstanceDB") ||
                OpennessRuntime.IsOfType(blockObj, "ArrayDB"))
            {
                return "DB";
            }

            string typeName = blockObj.GetType().Name;
            if (typeName.IndexOf("GlobalDB", StringComparison.Ordinal) >= 0 ||
                typeName.IndexOf("InstanceDB", StringComparison.Ordinal) >= 0 ||
                typeName.IndexOf("ArrayDB", StringComparison.Ordinal) >= 0)
            {
                return "DB";
            }

            if (typeName.StartsWith("FB", StringComparison.Ordinal))
            {
                return "FB";
            }

            if (typeName.StartsWith("FC", StringComparison.Ordinal))
            {
                return "FC";
            }

            if (typeName.StartsWith("OB", StringComparison.Ordinal))
            {
                return "OB";
            }

            return "块";
        }

        /// <summary>把 "OrderNumber:6ES7 214-1AG40-0XB0/V4.5" 显示成 "6ES7 214-1AG40-0XB0 / V4.5"。</summary>
        private static string CleanOrderNumber(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return string.Empty;
            }

            string text = raw.StartsWith("OrderNumber:", StringComparison.OrdinalIgnoreCase)
                ? raw.Substring("OrderNumber:".Length)
                : raw;
            return text.Replace("/V", " / V").Trim();
        }

        /// <summary>自动修正重试前,删掉上一次生成的同名块,避免块名冲突;块不存在时静默跳过。</summary>
        public void DeleteBlock(string blockName, string plcName, Action<string> log)
        {
            object plc = ResolvePlc(plcName);
            object existing = ((dynamic)plc).BlockGroup.Blocks.Find(blockName);
            if (existing == null)
            {
                return;
            }

            log("删除上一次生成的块 '" + blockName + "',准备重新导入。");
            ((dynamic)existing).Delete();
        }

        public int ImportAndGenerate(string sclPath, string plcName, Action<string> log)
        {
            object plc = ResolvePlc(plcName);
            dynamic software = plc;
            string sourceName = Path.GetFileNameWithoutExtension(sclPath);
            dynamic sources = software.ExternalSourceGroup.ExternalSources;

            object existing = sources.Find(sourceName);
            if (existing != null)
            {
                log("已存在同名外部源 '" + sourceName + "',先删除再导入。");
                ((dynamic)existing).Delete();
            }

            log("导入外部源 '" + sourceName + "' 到 " + OpennessRuntime.Text(software.Name) + " ...");
            sources.CreateFromFile(sourceName, sclPath);

            log("从源生成块 ...");
            object generated = OpennessRuntime.InvokeInstance(
                OpennessRuntime.InvokeInstance(sources, "Find", sourceName),
                "GenerateBlocksFromSource",
                OpennessRuntime.EnumValue("GenerateBlockOption", "None"));

            int count = 0;
            foreach (object item in OpennessRuntime.Enumerate(generated))
            {
                count++;
                object blockName = OpennessRuntime.GetProperty(item, "Name");
                log("  生成: " + (blockName == null ? OpennessRuntime.Text(item) : OpennessRuntime.Text(blockName)));
            }

            return count;
        }

        public CompileReport Compile(string plcName, Action<string> log)
        {
            object plc = ResolvePlc(plcName);
            dynamic software = plc;
            log("编译 " + OpennessRuntime.Text(software.Name) + " 的程序块 ...");

            CompileReport report = new CompileReport { State = "Success" };
            object blockGroup = OpennessRuntime.GetProperty(software, "BlockGroup");
            object blocks = blockGroup == null ? null : OpennessRuntime.GetProperty(blockGroup, "Blocks");
            int compiled = 0;

            if (blocks != null)
            {
                foreach (object block in OpennessRuntime.Enumerate(blocks))
                {
                    object service = OpennessRuntime.GetService(block, "ICompilable");
                    if (service == null) continue;

                    object resultObj = OpennessRuntime.InvokeInterface(service, "ICompilable", "Compile");
                    if (resultObj == null) continue;

                    compiled++;
                    int errors = Convert.ToInt32(OpennessRuntime.GetProperty(resultObj, "ErrorCount"));
                    int warnings = Convert.ToInt32(OpennessRuntime.GetProperty(resultObj, "WarningCount"));
                    string state = OpennessRuntime.Text(OpennessRuntime.GetProperty(resultObj, "State"));

                    if (errors > 0) report.State = "Error";
                    report.ErrorCount += errors;
                    report.WarningCount += warnings;

                    log("  " + OpennessRuntime.Text(OpennessRuntime.GetProperty(block, "Name")) + ": " + state
                        + " (错误 " + errors + ", 警告 " + warnings + ")");

                    foreach (object messageObj in OpennessRuntime.Enumerate(OpennessRuntime.GetProperty(resultObj, "Messages")))
                    {
                        CompileMessage item = new CompileMessage
                        {
                            State = OpennessRuntime.Text(OpennessRuntime.GetProperty(messageObj, "State")),
                            Path = OpennessRuntime.Text(OpennessRuntime.GetProperty(messageObj, "Path")),
                            Description = OpennessRuntime.Text(OpennessRuntime.GetProperty(messageObj, "Description"))
                        };
                        report.Messages.Add(item);
                    }
                }
            }

            if (compiled == 0)
            {
                log("没有找到可编译的程序块。");
            }

            log("结果: " + report.State + " (错误 " + report.ErrorCount + ", 警告 " + report.WarningCount + ")");

            foreach (CompileMessage item in report.Messages)
            {
                string location = string.IsNullOrEmpty(item.Path) ? string.Empty : item.Path + ": ";
                log("  [" + item.State + "] " + location + item.Description);
            }

            return report;
        }

        public void Save(Action<string> log)
        {
            ((dynamic)_project).Save();
            log("项目已保存。");
        }

        /// <summary>
        /// 把变量写进 PLC 变量表。表不存在时新建,已存在的同名变量跳过,
        /// 单条添加失败也只记录日志,不中断整个流程。
        /// </summary>
        public int CreateTags(string plcName, string tableName, IList<PlcTagSpec> tags, Action<string> log)
        {
            object plc = ResolvePlc(plcName);
            dynamic software = plc;
            dynamic tables = software.TagTableGroup.TagTables;

            object tableObj = tables.Find(tableName);
            if (tableObj == null)
            {
                tableObj = tables.Create(tableName);
                log("已新建 PLC 变量表: " + tableName);
            }
            else
            {
                log("沿用已有的 PLC 变量表: " + tableName);
            }

            dynamic table = tableObj;
            int created = 0;
            foreach (PlcTagSpec spec in tags)
            {
                object existing = table.Tags.Find(spec.Name);
                if (existing != null)
                {
                    log("  跳过 " + spec.Name + "(变量表里已有同名变量)");
                    continue;
                }

                try
                {
                    table.Tags.Create(spec.Name, spec.DataType, spec.Address);
                    created++;
                    log("  " + spec.Name + " : " + spec.DataType + " @ " + spec.Address);
                }
                catch (Exception ex)
                {
                    log("  跳过 " + spec.Name + "(" + spec.Address + "):" + ex.Message);
                }
            }

            log("变量表完成:新增 " + created + " 个。");
            return created;
        }

        /// <summary>读取指定 PLC 的全部 PLC 变量表(只读,不改工程)。</summary>
        public List<PlcTagInfo> ReadTags(string plcName, Action<string> log)
        {
            object plc = ResolvePlc(plcName);
            List<PlcTagInfo> result = new List<PlcTagInfo>();
            object tableGroup = OpennessRuntime.GetProperty(plc, "TagTableGroup");
            if (tableGroup == null)
            {
                log("当前 PLC 没有可读取的变量表。");
                return result;
            }

            foreach (object tableObj in OpennessRuntime.Enumerate(OpennessRuntime.GetProperty(tableGroup, "TagTables")))
            {
                string tableName = OpennessRuntime.Text(OpennessRuntime.GetProperty(tableObj, "Name"));
                foreach (object tagObj in OpennessRuntime.Enumerate(OpennessRuntime.GetProperty(tableObj, "Tags")))
                {
                    result.Add(new PlcTagInfo
                    {
                        Table = tableName,
                        Name = OpennessRuntime.Text(OpennessRuntime.GetProperty(tagObj, "Name")),
                        DataType = OpennessRuntime.Text(OpennessRuntime.GetProperty(tagObj, "DataTypeName")),
                        Accessible = ReadBoolProperty(tagObj, "ExternalAccessible"),
                        Writable = ReadBoolProperty(tagObj, "ExternalWritable"),
                        Comment = OpennessRuntime.Text(OpennessRuntime.GetProperty(tagObj, "Comment"))
                    });
                }
            }

            log("已读取变量表:" + result.Count + " 个变量。");
            return result;
        }

        private static bool? ReadBoolProperty(object target, string propertyName)
        {
            object value = OpennessRuntime.GetProperty(target, propertyName);
            return value is bool ? (bool?)value : null;
        }

        public bool BlockExists(string plcName, string blockName)
        {
            if (string.IsNullOrWhiteSpace(blockName))
            {
                return false;
            }

            object plc = ResolvePlc(plcName);
            return FindBlock(((dynamic)plc).BlockGroup, blockName) != null;
        }

        private static object FindBlock(object groupObj, string blockName)
        {
            dynamic group = groupObj;
            foreach (object blockObj in OpennessRuntime.Enumerate(group.Blocks))
            {
                if (string.Equals(OpennessRuntime.Text(((dynamic)blockObj).Name), blockName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return blockObj;
                }
            }

            foreach (object childObj in OpennessRuntime.Enumerate(group.Groups))
            {
                object found = FindBlock(childObj, blockName);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        /// <summary>找一个已经存在的 OB1(常见名字 Main / OB1);没有就返回 null。</summary>
        public string FindMainOb(string plcName, Action<string> log)
        {
            object plc = ResolvePlc(plcName);
            string found = FindMainObInGroup(((dynamic)plc).BlockGroup);
            if (found != null)
            {
                log("找到已有的 OB1: " + found);
            }

            return found;
        }

        private static string FindMainObInGroup(object groupObj)
        {
            dynamic group = groupObj;
            foreach (object blockObj in OpennessRuntime.Enumerate(group.Blocks))
            {
                string name = OpennessRuntime.Text(((dynamic)blockObj).Name);
                string upper = name.ToUpperInvariant();
                if (upper == "MAIN" || upper == "OB1" || upper.StartsWith("OB1_") || upper.EndsWith("_OB1"))
                {
                    return name;
                }
            }

            foreach (object childObj in OpennessRuntime.Enumerate(group.Groups))
            {
                string found = FindMainObInGroup(childObj);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        public void ListBlocks(string plcName, Action<string> log)
        {
            object plc = ResolvePlc(plcName);
            log("块列表(" + OpennessRuntime.Text(((dynamic)plc).Name) + "):");
            ListBlocksInGroup(((dynamic)plc).BlockGroup, "  ", log);
        }

        private static void ListBlocksInGroup(object groupObj, string indent, Action<string> log)
        {
            dynamic group = groupObj;
            foreach (object blockObj in OpennessRuntime.Enumerate(group.Blocks))
            {
                log(indent + "- " + OpennessRuntime.Text(((dynamic)blockObj).Name));
            }

            foreach (object childObj in OpennessRuntime.Enumerate(group.Groups))
            {
                log(indent + "[" + OpennessRuntime.Text(((dynamic)childObj).Name) + "]");
                ListBlocksInGroup(childObj, indent + "  ", log);
            }
        }

        private object ResolvePlc(string plcName)
        {
            if (string.IsNullOrWhiteSpace(plcName))
            {
                if (_plcs.Count == 0)
                {
                    throw new InvalidOperationException("项目里没有找到 PLC 软件。");
                }

                return _plcs[0];
            }

            foreach (object plc in _plcs)
            {
                if (string.Equals(OpennessRuntime.Text(((dynamic)plc).Name), plcName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return plc;
                }
            }

            throw new InvalidOperationException("找不到名为 '" + plcName + "' 的 PLC 软件。");
        }

        public void Dispose()
        {
            if (_project != null)
            {
                if (_closeOnDispose)
                {
                    try
                    {
                        ((dynamic)_project).Close();
                    }
                    catch (Exception)
                    {
                        // 博途已经退出时这里会抛,退出阶段不再关心
                    }
                }

                _project = null;
            }

            if (_portal != null)
            {
                try
                {
                    ((dynamic)_portal).Dispose();
                }
                catch (Exception)
                {
                    // 对象可能已经被博途释放,忽略
                }

                _portal = null;
            }

            ClearPlcs();
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 运行时才加载本机已安装版本的 Siemens.Engineering.dll(V15.1~V21),
    /// 之后所有 Openness 调用都走 dynamic,因此同一个安装包可以对接不同版本的博途。
    /// 编译阶段不引用任何 Siemens 程序集,本机没装博途也能正常打包。
    /// </summary>
    internal static class OpennessRuntime
    {
        private static readonly object Sync = new object();
        private static readonly List<Assembly> _assemblies = new List<Assembly>();
        private static string _version = string.Empty;

        /// <summary>Openness 程序集是否已加载;加载后本进程内不能再切换博途版本。</summary>
        public static bool IsLoaded
        {
            get { return _assemblies.Count != 0; }
        }

        /// <summary>实际加载的博途版本号(V15.1~V21);还没加载时返回空字符串。</summary>
        public static string LoadedVersion
        {
            get
            {
                EnsureLoaded();
                return _version;
            }
        }

        public static void EnsureLoaded()
        {
            if (_assemblies.Count != 0)
            {
                return;
            }

            lock (Sync)
            {
                if (_assemblies.Count != 0)
                {
                    return;
                }

                string publicApiPath = PublicApiLocator.PublicApiPath;
                if (string.IsNullOrEmpty(publicApiPath))
                {
                    throw new InvalidOperationException(PublicApiLocator.ErrorMessage);
                }

                // V15.1~V20 是一个完整的 Siemens.Engineering.dll。
                string monolithic = Path.Combine(publicApiPath, "Siemens.Engineering.dll");
                if (File.Exists(monolithic))
                {
                    _assemblies.Add(Assembly.LoadFrom(monolithic));
                    _version = PublicApiLocator.SelectedVersion;
                    return;
                }

                // V21 起拆成 Siemens.Engineering.Base.dll / Step7.dll 等模块,
                // 先加载 Base(TiaPortal 在这里),再把其余模块一起加载,类型查找跨程序集进行。
                string baseLibrary = Path.Combine(publicApiPath, "Siemens.Engineering.Base.dll");
                if (File.Exists(baseLibrary))
                {
                    _assemblies.Add(Assembly.LoadFrom(baseLibrary));
                }

                LoadSiblingAssemblies(publicApiPath);

                if (_assemblies.Count == 0)
                {
                    throw new FileNotFoundException(
                        "没有找到 Openness 程序集(Siemens.Engineering*.dll)。",
                        Path.Combine(publicApiPath, "Siemens.Engineering.Base.dll"));
                }

                _version = PublicApiLocator.SelectedVersion;
            }
        }

        /// <summary>把同一目录下的 Openness 模块都加载进来;个别模块依赖未安装的选件时跳过。</summary>
        private static void LoadSiblingAssemblies(string directory)
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "Siemens.Engineering*.dll");
            }
            catch (Exception)
            {
                return;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                if (IsAssemblyLoaded(file))
                {
                    continue;
                }

                try
                {
                    _assemblies.Add(Assembly.LoadFrom(file));
                }
                catch (Exception)
                {
                    // 例如 WinCC / Safety 模块依赖本机没装的选件,加载失败不影响 PLC 相关接口
                }
            }
        }

        private static bool IsAssemblyLoaded(string file)
        {
            foreach (Assembly assembly in _assemblies)
            {
                try
                {
                    if (string.Equals(assembly.Location, file, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch (Exception)
                {
                    // 动态程序集没有 Location
                }
            }

            return false;
        }

        /// <summary>按类型全名在已加载的 Openness 模块里找类型(V21 拆模块后类型不在同一个程序集)。</summary>
        private static Type FindLoadedType(string fullName)
        {
            foreach (Assembly assembly in _assemblies)
            {
                Type type = assembly.GetType(fullName, false);
                if (type != null)
                {
                    return type;
                }
            }

            return null;
        }

        /// <summary>按类型全名找类型(找不到直接报错,错误信息带版本提示)。</summary>
        public static Type FindType(string fullName)
        {
            EnsureLoaded();
            Type type = FindLoadedType(fullName);
            if (type == null)
            {
                throw new NotSupportedException(
                    "当前安装的 TIA Portal V" + _version + " 的 Openness 里没有类型 " + fullName +
                    ",请把博途升级到较新的版本。");
            }

            return type;
        }

        /// <summary>按类型短名找类型。各版本命名空间基本一致,用固定映射避免遍历全部类型
        /// (遍历在缺少可选依赖时会抛 ReflectionTypeLoadException)。</summary>
        public static Type FindTypeBySimpleName(string simpleName)
        {
            EnsureLoaded();

            string fullName = ExpandName(simpleName);
            Type type = FindLoadedType(fullName);
            if (type == null)
            {
                throw new NotSupportedException(
                    "当前安装的 TIA Portal V" + _version + " 的 Openness 里没有类型 " + simpleName +
                    "(应为 " + fullName + "),请把博途升级到较新的版本。");
            }

            return type;
        }

        private static string ExpandName(string name)
        {
            switch (name)
            {
                case "TiaPortal":
                    return "Siemens.Engineering.TiaPortal";
                case "TiaPortalMode":
                    return "Siemens.Engineering.TiaPortalMode";
                case "IEngineeringServiceProvider":
                    return "Siemens.Engineering.IEngineeringServiceProvider";
                case "ICompilable":
                    return "Siemens.Engineering.Compiler.ICompilable";
                case "SoftwareContainer":
                    return "Siemens.Engineering.HW.Features.SoftwareContainer";
                case "PlcSoftware":
                    return "Siemens.Engineering.SW.PlcSoftware";
                case "GenerateBlockOption":
                    return "Siemens.Engineering.SW.ExternalSources.GenerateBlockOption";
                // 程序块的几种具体类型:判断块是 OB/FB/FC/DB 用
                case "OB":
                    return "Siemens.Engineering.SW.Blocks.OB";
                case "FB":
                    return "Siemens.Engineering.SW.Blocks.FB";
                case "FC":
                    return "Siemens.Engineering.SW.Blocks.FC";
                case "GlobalDB":
                    return "Siemens.Engineering.SW.Blocks.GlobalDB";
                case "InstanceDB":
                    return "Siemens.Engineering.SW.Blocks.InstanceDB";
                case "ArrayDB":
                    return "Siemens.Engineering.SW.Blocks.ArrayDB";
                default:
                    return name;
            }
        }

        public static object EnumValue(string enumTypeSimpleName, string member)
        {
            return Enum.Parse(FindTypeBySimpleName(enumTypeSimpleName), member, true);
        }

        /// <summary>new TiaPortal(TiaPortalMode.WithUserInterface)</summary>
        public static object CreatePortal()
        {
            object mode = EnumValue("TiaPortalMode", "WithUserInterface");
            return Activator.CreateInstance(FindTypeBySimpleName("TiaPortal"), mode);
        }

        public static object InvokeStatic(string typeSimpleName, string methodName, params object[] args)
        {
            Type type = FindTypeBySimpleName(typeSimpleName);
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (string.Equals(method.Name, methodName, StringComparison.Ordinal) &&
                    method.GetParameters().Length == args.Length)
                {
                    return method.Invoke(null, args);
                }
            }

            throw new NotSupportedException(
                "当前安装的 TIA Portal V" + _version + " 的 Openness 里没有 " + typeSimpleName + "." + methodName + "。");
        }

        /// <summary>
        /// 调用 obj.GetService&lt;T&gt;()。T 用短名指定,例如 SoftwareContainer / ICompilable。
        /// </summary>
        public static object GetService(object target, string serviceTypeSimpleName)
        {
            if (target == null)
            {
                return null;
            }

            Type provider = FindTypeBySimpleName("IEngineeringServiceProvider");
            Type serviceType = FindTypeBySimpleName(serviceTypeSimpleName);

            foreach (MethodInfo method in provider.GetMethods())
            {
                if (!string.Equals(method.Name, "GetService", StringComparison.Ordinal) ||
                    !method.IsGenericMethodDefinition ||
                    method.GetParameters().Length != 0)
                {
                    continue;
                }

                return method.MakeGenericMethod(serviceType).Invoke(target, null);
            }

            throw new NotSupportedException(
                "当前安装的 TIA Portal V" + _version + " 的 Openness 不支持 GetService<" + serviceTypeSimpleName + ">。");
        }

        /// <summary>
        /// 按方法名调用实例方法。dynamic 直接调用带枚举参数的重载时,运行时绑定器可能
        /// 认为参数类型不匹配(不同版本枚举类型来自不同程序集),这里改为按参数类型精确挑重载再反射调用。
        /// </summary>
        public static object InvokeInstance(object target, string methodName, params object[] args)
        {
            if (target == null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            Type type = target.GetType();
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!string.Equals(method.Name, methodName, StringComparison.Ordinal) ||
                    method.GetParameters().Length != args.Length ||
                    !ArgumentsMatch(method, args))
                {
                    continue;
                }

                return InvokeMethod(method, target, args);
            }

            throw new NotSupportedException(
                "当前安装的 TIA Portal V" + _version + " 不支持 " + type.Name + "." + methodName + "。");
        }

        /// <summary>
        /// 反射调用。MethodInfo.Invoke 会把目标方法抛出的异常再包一层 TargetInvocationException,
        /// 它的默认消息是"调用的目标发生了异常。"这种废话,博途真正的报错(比如 SCL 语法错误在第几行)
        /// 全在 InnerException 里。这里剥掉这层壳再抛,日志和 AI 修正才能看到真实原因。
        /// </summary>
        private static object InvokeMethod(MethodInfo method, object target, object[] args)
        {
            try
            {
                return method.Invoke(target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// 在接口上调用方法(例如 ICompilable.Compile)。有些服务对象是显式实现接口的,
        /// 动态绑定找不到公开方法,直接按接口方法反射调用最稳。
        /// </summary>
        public static object InvokeInterface(object target, string interfaceSimpleName, string methodName, params object[] args)
        {
            if (target == null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            Type interfaceType = FindTypeBySimpleName(interfaceSimpleName);
            foreach (MethodInfo method in interfaceType.GetMethods())
            {
                if (!string.Equals(method.Name, methodName, StringComparison.Ordinal) ||
                    method.GetParameters().Length != args.Length ||
                    !ArgumentsMatch(method, args))
                {
                    continue;
                }

                return InvokeMethod(method, target, args);
            }

            throw new NotSupportedException(
                "当前安装的 TIA Portal V" + _version + " 的 " + interfaceSimpleName + " 里没有方法 " + methodName + "。");
        }

        /// <summary>读取对象属性,找不到返回 null(Openness 各版本属性基本一致)。</summary>
        public static object GetProperty(object target, string propertyName)
        {
            if (target == null)
            {
                return null;
            }

            PropertyInfo property = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
            return property == null ? null : property.GetValue(target, null);
        }

        private static bool ArgumentsMatch(MethodInfo method, object[] args)
        {
            ParameterInfo[] parameters = method.GetParameters();
            for (int i = 0; i < parameters.Length; i++)
            {
                Type parameterType = parameters[i].ParameterType;
                if (args[i] == null)
                {
                    if (parameterType.IsValueType)
                    {
                        return false;
                    }

                    continue;
                }

                if (!parameterType.IsInstanceOfType(args[i]))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>按短名判断对象类型(PlcSoftware 等),避免依赖接口的命名空间。</summary>
        public static bool IsOfType(object value, string typeSimpleName)
        {
            if (value == null)
            {
                return false;
            }

            try
            {
                return FindTypeBySimpleName(typeSimpleName).IsInstanceOfType(value);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>把一个可能为 null 的对象转成字符串。</summary>
        public static string Text(object value)
        {
            return value == null ? string.Empty : Convert.ToString(value);
        }

        /// <summary>遍历任意 Openness 集合(IList / Composition 等)。</summary>
        public static IEnumerable<object> Enumerate(object collection)
        {
            System.Collections.IEnumerable enumerable = collection as System.Collections.IEnumerable;
            if (enumerable == null)
            {
                yield break;
            }

            foreach (object item in enumerable)
            {
                yield return item;
            }
        }
    }
}

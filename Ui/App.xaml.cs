using System;
using System.IO;
using System.Reflection;
using System.Windows;

namespace TiaOpennessController.Ui
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // 安装包或用「AI 安装」页以管理员重新拉起自身时,只做环境修复,不进主界面。
            // 这样用户不需要右键 .ps1 找"以管理员身份运行"。
            if (IsFixMode(e.Args))
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                int exitCode = EnvironmentFixer.Execute(GetArgument(e.Args, EnvironmentFixer.ResultArgument));
                Shutdown(exitCode);
                return;
            }

            // Siemens.Engineering.dll 不随程序打包,运行时按本机 PublicAPI 目录解析
            AppDomain.CurrentDomain.AssemblyResolve += ResolveEngineeringAssembly;
            MigrateUserDataFromLegacy();

            // 开源版无任何授权校验,直接进主界面。
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            MainWindow window = new MainWindow();
            MainWindow = window;
            window.Show();
        }

        private static bool IsFixMode(string[] args)
        {
            foreach (string arg in args)
            {
                if (string.Equals(arg, EnvironmentFixer.FixArgument, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string GetArgument(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }

            return null;
        }

        /// <summary>
        /// 改名为 LogicVerse 后用户数据目录同步变更。首次启动时把旧版目录整体搬过来,
        /// API 地址、模型、Key、会话记录都还在,用户不用重填。
        /// </summary>
        private static void MigrateUserDataFromLegacy()
        {
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string target = Path.Combine(appData, "LogicVerse");
                string legacy = Path.Combine(appData, "TiaOpennessAi-Pro");
                if (Directory.Exists(target) || !Directory.Exists(legacy))
                {
                    return;
                }

                CopyDirectory(legacy, target);
            }
            catch
            {
                // 迁移失败不影响启动,用户重新填一次配置即可
            }
        }

        private static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            }

            foreach (string dir in Directory.GetDirectories(source))
            {
                CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
            }
        }

        private static Assembly ResolveEngineeringAssembly(object sender, ResolveEventArgs args)
        {
            string assemblyName = new AssemblyName(args.Name).Name;
            if (!assemblyName.StartsWith("Siemens.Engineering", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string publicApiPath = PublicApiLocator.PublicApiPath;
            if (string.IsNullOrEmpty(publicApiPath))
            {
                return null;
            }

            string path = Path.Combine(publicApiPath, assemblyName + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }
    }
}

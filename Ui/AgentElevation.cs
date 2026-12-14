using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 运行权限检测与自动提权。软件本身保持普通启动;需要系统级能力时,
    /// 由用户确认后以管理员身份重新启动一份实例。
    /// </summary>
    internal static class AgentElevation
    {
        internal static bool IsElevated
        {
            get
            {
                try
                {
                    using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                    {
                        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                    }
                }
                catch
                {
                    return false;
                }
            }
        }

        internal static string StateText
        {
            get { return IsElevated ? "管理员权限" : "普通权限"; }
        }

        /// <summary>以管理员身份重新启动当前程序;返回是否已成功拉起新实例。</summary>
        internal static bool TryRestartElevated(out string message)
        {
            message = string.Empty;
            if (IsElevated)
            {
                message = "当前已经是管理员权限,无需重启。";
                return false;
            }

            string exePath;
            try
            {
                exePath = Process.GetCurrentProcess().MainModule.FileName;
            }
            catch (Exception ex)
            {
                message = "无法定位当前程序路径: " + ex.Message;
                return false;
            }

            ProcessStartInfo startInfo = new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(exePath)
            };

            try
            {
                Process.Start(startInfo);
                message = "已请求管理员权限。请在 UAC 弹窗中允许;新窗口启动后当前窗口会自动关闭。";
                return true;
            }
            catch (Win32Exception ex)
            {
                message = "提权被取消或失败: " + ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                message = "提权失败: " + ex.Message;
                return false;
            }
        }
    }
}

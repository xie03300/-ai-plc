using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TiaOpennessController.Ui
{
    /// <summary>电脑操控工具的风险级别。</summary>
    internal enum AgentRiskLevel
    {
        Low,
        Dangerous,
        Destructive
    }

    /// <summary>
    /// 电脑操控的安全闸门:
    /// 1) 每个工具都有明确的风险分级,未知工具按 Dangerous 处理;
    /// 2) Dangerous 必须经过用户确认,Destructive 必须二次确认;
    /// 3) 只有通过闸门才会返回 Ticket,AgentComputer 的高危方法都要求 Ticket;
    /// 4) 批准/拒绝/执行结果全部写入审计日志。
    /// </summary>
    internal static class AgentSafetyGate
    {
        /// <summary>一次已获授权的操作凭证。构造函数私有,外部无法伪造。</summary>
        internal sealed class Ticket
        {
            private Ticket(string tool, AgentRiskLevel risk)
            {
                Tool = tool;
                Risk = risk;
            }

            /// <summary>只能由 AgentSafetyGate 在完成风险判断与确认后调用。</summary>
            internal static Ticket CreateAuthorized(string tool, AgentRiskLevel risk)
            {
                return new Ticket(tool, risk);
            }

            internal string Tool { get; private set; }
            internal AgentRiskLevel Risk { get; private set; }
        }

        private static readonly HashSet<string> LowRiskTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "open", "open_url", "open_path", "type_text", "press_keys",
            "mouse_move", "mouse_click", "list_windows", "activate_window",
            "read_screen", "screenshot", "clipboard_get", "clipboard_set",
            "wait", "file_list", "file_read_text"
        };

        private static readonly HashSet<string> DestructiveTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "file_delete", "system_power"
        };

        /// <summary>本次运行内用户勾选过“不再询问”的操作类别。进程重启即清空。</summary>
        private static readonly HashSet<string> SessionApprovals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly object SessionLock = new object();

        public static bool IsSessionApproved(string scope)
        {
            if (string.IsNullOrWhiteSpace(scope))
            {
                return false;
            }

            lock (SessionLock)
            {
                return SessionApprovals.Contains(scope);
            }
        }

        public static void ApproveSession(string scope, string detail)
        {
            if (string.IsNullOrWhiteSpace(scope))
            {
                return;
            }

            lock (SessionLock)
            {
                SessionApprovals.Add(scope);
            }

            Audit("记住本次授权", scope + " | " + (detail ?? string.Empty));
        }

        public static int SessionApprovalCount
        {
            get
            {
                lock (SessionLock)
                {
                    return SessionApprovals.Count;
                }
            }
        }

        public static void ClearSessionApprovals()
        {
            int count;
            lock (SessionLock)
            {
                count = SessionApprovals.Count;
                SessionApprovals.Clear();
            }

            Audit("清除本次授权", count + " 类");
        }

        private static readonly string AuditDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LogicVerse");

        private static readonly string AuditFile = Path.Combine(AuditDirectory, "agent-audit.log");

        public static AgentRiskLevel RiskOf(string tool)
        {
            string name = (tool ?? string.Empty).Trim();
            if (LowRiskTools.Contains(name))
            {
                return AgentRiskLevel.Low;
            }

            if (DestructiveTools.Contains(name))
            {
                return AgentRiskLevel.Destructive;
            }

            // 未登记的工具按危险处理,避免新工具绕过确认
            return AgentRiskLevel.Dangerous;
        }

        /// <summary>
        /// 为一次电脑操作申请凭证。ask(title, detail) 返回 true 表示用户同意。
        /// 拒绝或异常时返回 null,调用方必须停止执行。
        /// </summary>
        public static Ticket Authorize(string tool, string detail, Func<string, string, bool> ask,
            bool forceDestructive, bool forceConfirm)
        {
            AgentRiskLevel risk = RiskOf(tool);
            // 低风险工具在特定参数下也要确认,例如没指定窗口的 type_text 会粘到当前焦点窗口
            if (forceConfirm && risk == AgentRiskLevel.Low)
            {
                risk = AgentRiskLevel.Dangerous;
            }

            if (forceDestructive && risk == AgentRiskLevel.Dangerous)
            {
                risk = AgentRiskLevel.Destructive;
            }

            string summary = tool + " | " + (detail ?? string.Empty);

            if (risk == AgentRiskLevel.Low)
            {
                Audit("批准(低风险直接执行)", summary);
                return Ticket.CreateAuthorized(tool, risk);
            }

            try
            {
                bool approved = ask != null &&
                                ask("确认电脑操作", detail + "\n\n操作: " + tool);
                if (!approved)
                {
                    Audit("拒绝", summary);
                    return null;
                }

                if (risk == AgentRiskLevel.Destructive)
                {
                    bool second = ask != null &&
                                  ask("二次确认(不可撤销)",
                                      "这个操作可能无法撤销,请再确认一次:\n\n" + detail +
                                      "\n\n操作: " + tool);
                    if (!second)
                    {
                        Audit("拒绝(二次确认)", summary);
                        return null;
                    }
                }
            }
            catch (Exception ex)
            {
                Audit("确认异常: " + ex.Message, summary);
                return null;
            }

            Audit("批准", summary);
            return Ticket.CreateAuthorized(tool, risk);
        }

        /// <summary>把执行结果补进审计日志。</summary>
        public static void AuditResult(Ticket ticket, string result)
        {
            if (ticket == null)
            {
                return;
            }

            string text = result ?? string.Empty;
            if (text.Length > 500)
            {
                text = text.Substring(0, 500) + "…";
            }

            Audit("结果", ticket.Tool + " | " + text);
        }

        public static void Audit(string decision, string detail)
        {
            try
            {
                Directory.CreateDirectory(AuditDirectory);
                string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + decision +
                              " | " + detail + Environment.NewLine;
                File.AppendAllText(AuditFile, line, new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // 审计写不进去不能影响主流程
            }
        }
    }
}

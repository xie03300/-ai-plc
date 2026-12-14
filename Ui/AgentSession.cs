using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace TiaOpennessController.Ui
{
    /// <summary>一条聊天消息,用于界面渲染与会话持久化。</summary>
    internal sealed class AgentChatMessage
    {
        public string Role = "assistant";
        public string Text = string.Empty;
        public string Time = string.Empty;
    }

    /// <summary>一次完整会话:消息、执行记录和 token 统计。</summary>
    internal sealed class AgentSession
    {
        public string Id = string.Empty;
        public string Title = "新会话";
        public string Created = string.Empty;
        public string Updated = string.Empty;
        public List<AgentChatMessage> Messages = new List<AgentChatMessage>();
        public string Steps = string.Empty;
        public int PromptTokens;
        public int CompletionTokens;
        public int ToolCalls;

        public int TotalTokens
        {
            get { return PromptTokens + CompletionTokens; }
        }
    }

    /// <summary>会话列表里显示的一项。</summary>
    internal sealed class AgentSessionInfo
    {
        public string Id;
        public string Title;
        public string Updated;

        public override string ToString()
        {
            return Title;
        }
    }

    /// <summary>会话文件存放在 %APPDATA%\LogicVerse\sessions,最多保留 50 个。</summary>
    internal static class AgentSessionStore
    {
        private const int MaxSessions = 50;

        private static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LogicVerse", "sessions");

        public static string NewId()
        {
            return DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        }

        public static List<AgentSessionInfo> List()
        {
            List<AgentSessionInfo> result = new List<AgentSessionInfo>();
            try
            {
                if (!Directory.Exists(DirectoryPath))
                {
                    return result;
                }

                List<FileInfo> files = new List<FileInfo>();
                foreach (string path in Directory.GetFiles(DirectoryPath, "*.json"))
                {
                    files.Add(new FileInfo(path));
                }
                files.Sort(delegate(FileInfo a, FileInfo b)
                {
                    return b.LastWriteTime.CompareTo(a.LastWriteTime);
                });

                foreach (FileInfo file in files)
                {
                    AgentSession session = Read(file.FullName);
                    if (session == null)
                    {
                        continue;
                    }

                    result.Add(new AgentSessionInfo
                    {
                        Id = session.Id,
                        Title = string.IsNullOrWhiteSpace(session.Title) ? "未命名会话" : session.Title,
                        Updated = session.Updated
                    });

                    if (result.Count >= MaxSessions)
                    {
                        break;
                    }
                }
            }
            catch (Exception)
            {
                // 会话目录不可读时按空列表处理
            }

            return result;
        }

        public static AgentSession Load(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return null;
            }

            try
            {
                string path = Path.Combine(DirectoryPath, id + ".json");
                return File.Exists(path) ? Read(path) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static void Save(AgentSession session)
        {
            if (session == null || string.IsNullOrWhiteSpace(session.Id))
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(DirectoryPath);
                session.Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = int.MaxValue;
                string json = serializer.Serialize(session);
                File.WriteAllText(Path.Combine(DirectoryPath, session.Id + ".json"), json, new UTF8Encoding(false));
                TrimOldFiles();
            }
            catch (Exception)
            {
                // 会话保存失败不影响对话
            }
        }

        public static void Delete(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return;
            }

            try
            {
                string path = Path.Combine(DirectoryPath, id + ".json");
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
                // 删除失败时保留文件
            }
        }

        private static AgentSession Read(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                string json = File.ReadAllText(path, Encoding.UTF8);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = int.MaxValue;
                object parsed = serializer.DeserializeObject(json);
                if (!(parsed is Dictionary<string, object> root))
                {
                    return null;
                }

                AgentSession session = new AgentSession();
                session.Id = Text(root, "Id");
                session.Title = Text(root, "Title");
                session.Created = Text(root, "Created");
                session.Updated = Text(root, "Updated");
                session.Steps = Text(root, "Steps");
                session.PromptTokens = Number(root, "PromptTokens");
                session.CompletionTokens = Number(root, "CompletionTokens");
                session.ToolCalls = Number(root, "ToolCalls");

                object messagesObject = root.ContainsKey("Messages") ? root["Messages"] : null;
                if (messagesObject is System.Collections.IEnumerable messages &&
                    !(messagesObject is string))
                {
                    foreach (object item in messages)
                    {
                        if (!(item is Dictionary<string, object> map))
                        {
                            continue;
                        }

                        session.Messages.Add(new AgentChatMessage
                        {
                            Role = Text(map, "Role"),
                            Text = Text(map, "Text"),
                            Time = Text(map, "Time")
                        });
                    }
                }

                return session;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void TrimOldFiles()
        {
            try
            {
                List<FileInfo> files = new List<FileInfo>();
                foreach (string path in Directory.GetFiles(DirectoryPath, "*.json"))
                {
                    files.Add(new FileInfo(path));
                }
                if (files.Count <= MaxSessions)
                {
                    return;
                }

                files.Sort(delegate(FileInfo a, FileInfo b)
                {
                    return a.LastWriteTime.CompareTo(b.LastWriteTime);
                });

                for (int i = 0; i < files.Count - MaxSessions; i++)
                {
                    try
                    {
                        files[i].Delete();
                    }
                    catch (Exception)
                    {
                        // 单个文件删除失败不影响其它
                    }
                }
            }
            catch (Exception)
            {
                // 清理失败不影响保存
            }
        }

        private static string Text(Dictionary<string, object> map, string key)
        {
            if (map == null || !map.ContainsKey(key) || map[key] == null)
            {
                return string.Empty;
            }

            return Convert.ToString(map[key]);
        }

        private static int Number(Dictionary<string, object> map, string key)
        {
            if (map == null || !map.ContainsKey(key) || map[key] == null)
            {
                return 0;
            }

            int value;
            return int.TryParse(Convert.ToString(map[key]), out value) ? value : 0;
        }
    }
}

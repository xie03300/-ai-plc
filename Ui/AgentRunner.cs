using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using TiaOpennessController;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 「全能 AI」的工具调用循环:模型可以连续调用软件里的操作,直到给出最终答复。
    /// 优先用接口原生的 tools/function calling;接口不支持时自动退回纯文本 JSON 指令。
    /// </summary>
    internal sealed class AgentRunner
    {
        private const int MaxRounds = 24;
        private const int MaxToolResultChars = 5000;

        private LlmConfig _config;
        private readonly Func<string, Dictionary<string, object>, Task<string>> _executeTool;
        private readonly Action<string> _event;
        private CancellationToken _token;
        private readonly string _toolsJson;
        private readonly string _appContext;

        private readonly List<Dictionary<string, object>> _messages = new List<Dictionary<string, object>>();
        private bool _plainMode;
        private string _lastUserText = string.Empty;

        public AgentRunner(LlmConfig config, string systemPrompt, string appContext, string toolsJson,
            Func<string, Dictionary<string, object>, Task<string>> executeTool, Action<string> eventLog,
            CancellationToken token)
        {
            _config = config;
            _executeTool = executeTool;
            _event = eventLog;
            _token = token;
            _toolsJson = toolsJson;
            _appContext = appContext;

            Dictionary<string, object> system = Message("system", systemPrompt);
            _messages.Add(system);
        }

        public int MessageCount
        {
            get { return _messages.Count; }
        }

        /// <summary>每次发送前换一个取消令牌,同时跟上最新的接口配置。</summary>
        public void ResetCancellation(CancellationToken token, LlmConfig config)
        {
            _token = token;
            if (config != null)
            {
                _config = config;
            }
        }

        public bool PlainMode
        {
            get { return _plainMode; }
        }

        public IList<Dictionary<string, object>> Messages
        {
            get { return _messages; }
        }

        /// <summary>载入历史会话时回填对话,让模型接着之前的上下文聊。</summary>
        public void SeedHistory(IEnumerable<KeyValuePair<string, string>> history)
        {
            if (history == null)
            {
                return;
            }

            foreach (KeyValuePair<string, string> item in history)
            {
                if (string.IsNullOrWhiteSpace(item.Value))
                {
                    continue;
                }

                _messages.Add(Message(string.Equals(item.Key, "user", StringComparison.Ordinal) ? "user" : "assistant",
                    item.Value));
            }

            TrimHistory();
        }

        /// <summary>最近一轮的统计:工具模式下的轮数、工具次数和接口返回的 token 用量。</summary>
        public int LastRounds { get; set; }
        public int LastToolCalls { get; set; }
        public int LastPromptTokens { get; set; }
        public int LastCompletionTokens { get; set; }

        /// <summary>粗略估算当前上下文 token(中文约 2 字符 1 token)。</summary>
        public int EstimatedTokens
        {
            get
            {
                int total = 0;
                foreach (Dictionary<string, object> message in _messages)
                {
                    object text;
                    if (message.TryGetValue("content", out text) && text != null)
                    {
                        total += Convert.ToString(text).Length;
                    }
                }

                return total / 2;
            }
        }

        private int HistoryChars()
        {
            int total = 0;
            foreach (Dictionary<string, object> message in _messages)
            {
                object text;
                if (message.TryGetValue("content", out text) && text != null)
                {
                    total += Convert.ToString(text).Length;
                }
            }

            return total;
        }

        /// <summary>上下文过长时整轮删除最早对话,避免把工具调用和结果拆散。</summary>
        private void TrimHistory()
        {
            int total = HistoryChars();
            while (total > 60000 && _messages.Count > 10)
            {
                int firstUser = -1;
                int secondUser = -1;
                for (int i = 1; i < _messages.Count; i++)
                {
                    if (!string.Equals(Convert.ToString(_messages[i]["role"]), "user", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (firstUser < 0)
                    {
                        firstUser = i;
                    }
                    else
                    {
                        secondUser = i;
                        break;
                    }
                }

                if (firstUser < 0 || secondUser < 0)
                {
                    break;
                }

                int removed = 0;
                for (int i = secondUser - 1; i >= firstUser; i--)
                {
                    removed += Convert.ToString(_messages[i]["content"]).Length;
                    _messages.RemoveAt(i);
                }

                total -= removed;
            }
        }

        /// <summary>发送一条用户消息并跑完整个工具调用循环,返回模型的最终答复。</summary>
        public async Task<string> SendAsync(string userText, IList<string> images = null)
        {
            _lastUserText = userText;
            LastRounds = 0;
            LastToolCalls = 0;
            LastPromptTokens = 0;
            LastCompletionTokens = 0;
            _messages.Add(LlmClient.MessageWithImages(userText, images));
            TrimHistory();

            if (_plainMode)
            {
                return await RunPlainLoopAsync(false);
            }

            for (int round = 0; round < MaxRounds; round++)
            {
                ThrowIfCancelled();
                LastRounds = round + 1;

                LlmChatReply reply;
                try
                {
                    reply = await Task.Run(() => LlmClient.ChatWithTools(_config, _messages, _toolsJson));
                }
                catch (LlmToolsUnsupportedException)
                {
                    _plainMode = true;
                    _event("当前 AI 接口不支持 tools/function calling,已自动切换到 JSON 指令模式。");
                    return await RunPlainLoopAsync(true);
                }

                LastPromptTokens += reply.PromptTokens;
                LastCompletionTokens += reply.CompletionTokens;

                if (!reply.HasToolCalls)
                {
                    string content = reply.Content ?? string.Empty;
                    if (reply.Message != null)
                    {
                        _messages.Add(reply.Message);
                    }

                    return content;
                }

                if (reply.Message != null)
                {
                    _messages.Add(reply.Message);
                }
                else
                {
                    _messages.Add(BuildAssistantMessage(reply.Content, reply.ToolCalls));
                }

                foreach (LlmToolCall call in reply.ToolCalls)
                {
                    ThrowIfCancelled();
                    LastToolCalls++;
                    string result = await ExecuteCallAsync(call);
                    Dictionary<string, object> toolMessage = Message("tool", result);
                    toolMessage["tool_call_id"] = call.Id;
                    toolMessage["name"] = call.Name;
                    _messages.Add(toolMessage);
                    TrimHistory();
                }
            }

            return "已经连续执行 " + MaxRounds + " 轮工具调用,先停在这里。请把上面的执行记录发给开发,或换个更具体的说法再试。";
        }

        private async Task<string> RunPlainLoopAsync(bool rebuild)
        {
            // 从工具模式切过来时重建对话:系统提示 + 当前软件状态 + 用户需求
            if (rebuild)
            {
                _messages.Clear();
                _messages.Add(Message("system", BuildPlainSystemPrompt()));
                _messages.Add(Message("user", "【当前软件状态】\n" + _appContext + "\n\n【用户需求】\n" + _lastUserText));
            }

            for (int round = 0; round < MaxRounds; round++)
            {
                ThrowIfCancelled();
                string reply = await Task.Run(() => LlmClient.ChatPlainMessages(_config, _messages));
                _messages.Add(Message("assistant", reply));

                string toolName;
                Dictionary<string, object> args;
                string answer;
                if (!TryParsePlainReply(reply, out toolName, out args, out answer))
                {
                    return reply;
                }

                if (toolName.Length == 0)
                {
                    return answer.Length == 0 ? reply : answer;
                }

                ThrowIfCancelled();
                string result = await ExecuteToolByNameAsync(toolName, args);
                _messages.Add(Message("user", "工具 " + toolName + " 的返回:\n" + result + "\n请继续。"));
            }

            return "已经连续执行 " + MaxRounds + " 轮工具调用,先停在这里。";
        }

        private async Task<string> ExecuteCallAsync(LlmToolCall call)
        {
            Dictionary<string, object> args = ParseArguments(call.Arguments);
            _event("→ 执行: " + call.Name + FormatArgs(args));
            string result;
            try
            {
                result = await ExecuteToolByNameAsync(call.Name, args);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = "工具执行失败:" + ex.Message;
            }

            _event("← 结果: " + Shorten(result, 600));
            return Shorten(result, MaxToolResultChars);
        }

        private async Task<string> ExecuteToolByNameAsync(string name, Dictionary<string, object> args)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "没有给出工具名。";
            }

            return await _executeTool(name.Trim(), args ?? new Dictionary<string, object>());
        }

        private static Dictionary<string, object> ParseArguments(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return new Dictionary<string, object>();
            }

            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                object parsed = serializer.DeserializeObject(text);
                if (parsed is Dictionary<string, object> dict)
                {
                    return dict;
                }
            }
            catch (Exception)
            {
                // 参数不是合法 JSON,按空参数处理,具体工具会返回缺参提示
            }

            return new Dictionary<string, object>();
        }

        private static bool TryParsePlainReply(string reply, out string toolName,
            out Dictionary<string, object> args, out string answer)
        {
            toolName = string.Empty;
            args = new Dictionary<string, object>();
            answer = string.Empty;

            string json = ExtractJsonObject(reply);
            if (json.Length == 0)
            {
                return false;
            }

            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                object parsed = serializer.DeserializeObject(json);
                if (!(parsed is Dictionary<string, object> dict))
                {
                    return false;
                }

                object value;
                if (dict.TryGetValue("answer", out value) || dict.TryGetValue("final", out value))
                {
                    answer = value == null ? string.Empty : value.ToString();
                    return true;
                }

                if (!dict.TryGetValue("tool", out value) && !dict.TryGetValue("action", out value) &&
                    !dict.TryGetValue("name", out value))
                {
                    return false;
                }

                toolName = value == null ? string.Empty : value.ToString();
                object rawArgs;
                if ((dict.TryGetValue("args", out rawArgs) || dict.TryGetValue("arguments", out rawArgs)) &&
                    rawArgs is Dictionary<string, object>)
                {
                    args = (Dictionary<string, object>)rawArgs;
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string ExtractJsonObject(string text)
        {
            string content = (text ?? string.Empty).Trim();
            int fence = content.IndexOf("```", StringComparison.Ordinal);
            if (fence >= 0)
            {
                int start = content.IndexOf('\n', fence);
                int end = content.IndexOf("```", fence + 3, StringComparison.Ordinal);
                if (start >= 0 && end > start)
                {
                    content = content.Substring(start + 1, end - start - 1).Trim();
                }
            }

            int first = content.IndexOf('{');
            int last = content.LastIndexOf('}');
            return first >= 0 && last > first ? content.Substring(first, last - first + 1) : string.Empty;
        }

        private string BuildPlainSystemPrompt()
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("你现在不能直接调用接口工具,只能通过纯文本 JSON 指挥软件执行操作。");
            builder.AppendLine("每轮只输出一个 JSON 对象,不要写解释、不要用代码块:调用工具写 {\"tool\":\"工具名\",\"args\":{...}};任务结束时写 {\"answer\":\"给用户的最终答复\"}。");
            builder.AppendLine("可用工具:");
            builder.AppendLine(BuildToolCatalog());
            builder.AppendLine("能动手就动手:用户要求生成/写入/建变量表时,直接调用工具,不要只给步骤。");
            builder.AppendLine("用中文回答;不要编造工具结果。");
            return builder.ToString();
        }

        private string BuildToolCatalog()
        {
            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                object parsed = serializer.DeserializeObject(_toolsJson);
                if (!(parsed is System.Collections.IList list))
                {
                    return _toolsJson;
                }

                StringBuilder builder = new StringBuilder();
                foreach (object itemObj in list)
                {
                    if (!(itemObj is Dictionary<string, object> item) ||
                        !item.TryGetValue("function", out object functionObj) ||
                        !(functionObj is Dictionary<string, object> function))
                    {
                        continue;
                    }

                    string name = function.TryGetValue("name", out object nameObj) ? nameObj.ToString() : "?";
                    string description = function.TryGetValue("description", out object descObj)
                        ? descObj.ToString()
                        : string.Empty;
                    builder.AppendLine("- " + name + " : " + description);
                    if (function.TryGetValue("parameters", out object parameters) &&
                        parameters is Dictionary<string, object> parameterDict)
                    {
                        builder.AppendLine("  参数: " + DescribeParameters(parameterDict));
                    }
                }

                return builder.ToString();
            }
            catch (Exception)
            {
                return _toolsJson;
            }
        }

        private static string DescribeParameters(Dictionary<string, object> parameters)
        {
            object propertiesObj;
            if (!parameters.TryGetValue("properties", out propertiesObj) ||
                !(propertiesObj is Dictionary<string, object> properties) || properties.Count == 0)
            {
                return "(无)";
            }

            List<string> parts = new List<string>();
            foreach (KeyValuePair<string, object> pair in properties)
            {
                string type = string.Empty;
                if (pair.Value is Dictionary<string, object> info && info.TryGetValue("type", out object typeObj))
                {
                    type = typeObj.ToString();
                }

                parts.Add(pair.Key + ":" + type);
            }

            return string.Join(", ", parts.ToArray());
        }

        private static Dictionary<string, object> Message(string role, string content)
        {
            return new Dictionary<string, object>
            {
                { "role", role },
                { "content", content }
            };
        }

        private static Dictionary<string, object> BuildAssistantMessage(string content, List<LlmToolCall> calls)
        {
            List<Dictionary<string, object>> toolCalls = new List<Dictionary<string, object>>();
            foreach (LlmToolCall call in calls)
            {
                toolCalls.Add(new Dictionary<string, object>
                {
                    { "id", call.Id },
                    { "type", "function" },
                    {
                        "function", new Dictionary<string, object>
                        {
                            { "name", call.Name },
                            { "arguments", call.Arguments ?? "{}" }
                        }
                    }
                });
            }

            return new Dictionary<string, object>
            {
                { "role", "assistant" },
                { "content", content ?? string.Empty },
                { "tool_calls", toolCalls }
            };
        }

        private static string FormatArgs(Dictionary<string, object> args)
        {
            if (args == null || args.Count == 0)
            {
                return string.Empty;
            }

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            string json = serializer.Serialize(args);
            return " " + Shorten(json, 300);
        }

        private static string Shorten(string text, int max)
        {
            string value = text ?? string.Empty;
            return value.Length <= max ? value : value.Substring(0, max) + "…(已截断)";
        }

        private void ThrowIfCancelled()
        {
            if (_token.IsCancellationRequested)
            {
                throw new OperationCanceledException(_token);
            }
        }
    }
}

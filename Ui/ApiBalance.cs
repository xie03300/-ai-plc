using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace TiaOpennessController.Ui
{
    internal sealed class ApiBalanceResult
    {
        public bool Ok;
        public bool Supported = true;
        public string Text = "—";
        public string Detail = string.Empty;
    }

    /// <summary>
    /// 查询当前 API Key 的账户余额。只调用各厂商公开的余额接口,不消耗模型额度。
    /// 支持的厂商按域名识别:DeepSeek、OpenRouter、Moonshot、SiliconFlow。
    /// </summary>
    internal static class ApiBalance
    {
        public static ApiBalanceResult Query(LlmSettings settings)
        {
            if (settings == null || string.IsNullOrWhiteSpace(settings.ApiKey))
            {
                return new ApiBalanceResult
                {
                    Ok = false,
                    Supported = false,
                    Text = "未配置 Key",
                    Detail = "填写 API Key 后即可查询余额。"
                };
            }

            Uri uri;
            try
            {
                uri = new Uri(settings.BaseUrl);
            }
            catch
            {
                return new ApiBalanceResult
                {
                    Ok = false,
                    Text = "地址无效",
                    Detail = "接口地址不是合法的 URL。"
                };
            }

            string host = uri.Host.ToLowerInvariant();
            string origin = uri.GetLeftPart(UriPartial.Authority);

            if (host.EndsWith("deepseek.com", StringComparison.Ordinal))
            {
                return QueryDeepSeek(origin + "/user/balance", settings.ApiKey);
            }

            if (host.EndsWith("openrouter.ai", StringComparison.Ordinal))
            {
                return QueryOpenRouter(origin + "/api/v1/credits", settings.ApiKey);
            }

            if (host.EndsWith("moonshot.cn", StringComparison.Ordinal))
            {
                return QueryMoonshot(origin + "/v1/users/me/balance", settings.ApiKey);
            }

            if (host.EndsWith("siliconflow.cn", StringComparison.Ordinal))
            {
                return QuerySiliconFlow(origin + "/v1/user/info", settings.ApiKey);
            }

            return new ApiBalanceResult
            {
                Ok = false,
                Supported = false,
                Text = "该接口不支持查询",
                Detail = "当前接口没有公开的余额查询地址,不影响正常调用。"
            };
        }

        private static ApiBalanceResult QueryDeepSeek(string url, string apiKey)
        {
            Dictionary<string, object> root = GetJson(url, apiKey, out string error);
            if (root == null)
            {
                return Fail(error);
            }

            object infosObject = root.ContainsKey("balance_infos") ? root["balance_infos"] : null;
            if (infosObject == null || infosObject is string)
            {
                return Fail("返回里没有余额信息。");
            }

            System.Collections.IEnumerable infos = infosObject as System.Collections.IEnumerable;
            if (infos == null)
            {
                return Fail("返回里没有余额信息。");
            }

            StringBuilder text = new StringBuilder();
            StringBuilder detail = new StringBuilder();
            int count = 0;
            foreach (object item in infos)
            {
                Dictionary<string, object> info = item as Dictionary<string, object>;
                if (info == null)
                {
                    continue;
                }

                count++;
                string currency = AsText(info, "currency");
                string total = AsText(info, "total_balance");
                string granted = AsText(info, "granted_balance");
                string toppedUp = AsText(info, "topped_up_balance");
                if (text.Length > 0)
                {
                    text.Append(" / ");
                }

                text.Append(FormatMoney(currency, total));
                detail.Append(currency + " 可用 " + total
                    + ",赠送 " + granted + ",充值 " + toppedUp + "。");
            }

            if (count == 0)
            {
                return Fail("返回里没有余额信息。");
            }

            return new ApiBalanceResult
            {
                Ok = true,
                Text = text.ToString(),
                Detail = detail.ToString()
            };
        }

        private static ApiBalanceResult QueryOpenRouter(string url, string apiKey)
        {
            Dictionary<string, object> root = GetJson(url, apiKey, out string error);
            if (root == null)
            {
                return Fail(error);
            }

            Dictionary<string, object> data = root.ContainsKey("data") ? root["data"] as Dictionary<string, object> : null;
            if (data == null)
            {
                return Fail("返回里没有余额信息。");
            }

            double total = AsDouble(data, "total_credits");
            double used = AsDouble(data, "total_usage");
            return new ApiBalanceResult
            {
                Ok = true,
                Text = "$" + (total - used).ToString("0.00"),
                Detail = "总额 $" + total.ToString("0.00") + ",已用 $" + used.ToString("0.00") + "。"
            };
        }

        private static ApiBalanceResult QueryMoonshot(string url, string apiKey)
        {
            Dictionary<string, object> root = GetJson(url, apiKey, out string error);
            if (root == null)
            {
                return Fail(error);
            }

            Dictionary<string, object> data = root.ContainsKey("data") ? root["data"] as Dictionary<string, object> : null;
            if (data == null)
            {
                return Fail("返回里没有余额信息。");
            }

            string available = AsText(data, "available_balance");
            if (string.IsNullOrEmpty(available))
            {
                available = AsText(data, "balance");
            }

            return new ApiBalanceResult
            {
                Ok = true,
                Text = "¥" + available,
                Detail = "可用余额 ¥" + available + "。"
            };
        }

        private static ApiBalanceResult QuerySiliconFlow(string url, string apiKey)
        {
            Dictionary<string, object> root = GetJson(url, apiKey, out string error);
            if (root == null)
            {
                return Fail(error);
            }

            Dictionary<string, object> data = root.ContainsKey("data") ? root["data"] as Dictionary<string, object> : null;
            if (data == null)
            {
                return Fail("返回里没有余额信息。");
            }

            string balance = AsText(data, "totalBalance");
            if (string.IsNullOrEmpty(balance))
            {
                balance = AsText(data, "balance");
            }

            return new ApiBalanceResult
            {
                Ok = true,
                Text = "¥" + balance,
                Detail = "账户余额 ¥" + balance + "。"
            };
        }

        private static Dictionary<string, object> GetJson(string url, string apiKey, out string error)
        {
            error = string.Empty;
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Headers["Authorization"] = "Bearer " + apiKey;
                request.Accept = "application/json";
                request.UserAgent = "LogicVerse/Balance";
                request.Timeout = 8000;
                request.ReadWriteTimeout = 8000;

                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream stream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string body = reader.ReadToEnd();
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    return serializer.DeserializeObject(body) as Dictionary<string, object>;
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null)
                {
                    using (response)
                    using (Stream stream = response.GetResponseStream())
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string body = reader.ReadToEnd();
                        error = "HTTP " + (int)response.StatusCode + " " +
                            (string.IsNullOrWhiteSpace(body) ? ex.Message : body.Trim());
                    }
                }
                else
                {
                    error = ex.Message;
                }

                return null;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private static ApiBalanceResult Fail(string error)
        {
            return new ApiBalanceResult
            {
                Ok = false,
                Text = "查询失败",
                Detail = string.IsNullOrWhiteSpace(error) ? "请检查网络或 Key。" : error
            };
        }

        private static string FormatMoney(string currency, string amount)
        {
            if (string.IsNullOrEmpty(amount))
            {
                return currency;
            }

            string symbol = string.Equals(currency, "CNY", StringComparison.OrdinalIgnoreCase)
                ? "¥"
                : string.Equals(currency, "USD", StringComparison.OrdinalIgnoreCase) ? "$" : currency + " ";
            return symbol + amount;
        }

        private static string AsText(Dictionary<string, object> dictionary, string key)
        {
            if (dictionary == null || !dictionary.ContainsKey(key) || dictionary[key] == null)
            {
                return string.Empty;
            }

            return Convert.ToString(dictionary[key]);
        }

        private static double AsDouble(Dictionary<string, object> dictionary, string key)
        {
            if (dictionary == null || !dictionary.ContainsKey(key) || dictionary[key] == null)
            {
                return 0;
            }

            double value;
            return double.TryParse(Convert.ToString(dictionary[key]), out value) ? value : 0;
        }
    }
}

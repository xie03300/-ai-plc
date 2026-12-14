using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// AI 接口配置。每个使用者填自己的接口地址 / 模型 / API Key,不内置任何人的 Key。
    /// 配置文件在 %APPDATA%\LogicVerse\settings.json,Key 用 Windows DPAPI 加密后存放。
    /// </summary>
    internal sealed class LlmSettings
    {
        public string BaseUrl = SettingsStore.DefaultBaseUrl;
        public string Model = SettingsStore.DefaultModel;
        public string ApiKey = string.Empty;

        public bool IsConfigured
        {
            get
            {
                return !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(ApiKey);
            }
        }

        public LlmSettings Clone()
        {
            return new LlmSettings { BaseUrl = BaseUrl, Model = Model, ApiKey = ApiKey };
        }
    }

    internal static class SettingsStore
    {
        public const string DefaultBaseUrl = "https://api.deepseek.com/v1";
        public const string DefaultModel = "deepseek-chat";

        public static string SettingsPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "LogicVerse",
                    "settings.json");
            }
        }

        public static LlmSettings Load()
        {
            LlmSettings settings = new LlmSettings();
            try
            {
                if (!File.Exists(SettingsPath))
                {
                    return settings;
                }

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                var root = serializer.DeserializeObject(File.ReadAllText(SettingsPath, Encoding.UTF8))
                    as System.Collections.Generic.Dictionary<string, object>;
                if (root == null)
                {
                    return settings;
                }

                object value;
                if (root.TryGetValue("baseUrl", out value) && value is string baseUrl && !string.IsNullOrWhiteSpace(baseUrl))
                {
                    settings.BaseUrl = baseUrl.Trim();
                }

                if (root.TryGetValue("model", out value) && value is string model && !string.IsNullOrWhiteSpace(model))
                {
                    settings.Model = model.Trim();
                }

                if (root.TryGetValue("apiKey", out value) && value is string apiKey && !string.IsNullOrWhiteSpace(apiKey))
                {
                    settings.ApiKey = Unprotect(apiKey);
                }
            }
            catch (Exception)
            {
                // 配置损坏时回退到默认值,让用户重新填写
            }

            return settings;
        }

        /// <summary>保存配置;返回 null 表示成功,否则返回错误说明。</summary>
        public static string Save(LlmSettings settings)
        {
            try
            {
                string directory = Path.GetDirectoryName(SettingsPath);
                Directory.CreateDirectory(directory);

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                string json = serializer.Serialize(new
                {
                    baseUrl = settings.BaseUrl.Trim(),
                    model = settings.Model.Trim(),
                    apiKey = Protect(settings.ApiKey),
                    note = "apiKey 已用当前 Windows 账户加密,换电脑需重新填写。"
                });

                // 先写临时文件再替换,避免断电/崩溃时把 settings.json 写成半截
                string tempPath = SettingsPath + ".tmp";
                File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                if (File.Exists(SettingsPath))
                {
                    File.Replace(tempPath, SettingsPath, null);
                }
                else
                {
                    File.Move(tempPath, SettingsPath);
                }

                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static string Protect(string plainText)
        {
            if (string.IsNullOrEmpty(plainText))
            {
                return string.Empty;
            }

            byte[] encrypted = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(plainText), null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(encrypted);
        }

        private static string Unprotect(string cipherText)
        {
            if (string.IsNullOrEmpty(cipherText))
            {
                return string.Empty;
            }

            byte[] decrypted = ProtectedData.Unprotect(
                Convert.FromBase64String(cipherText), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decrypted);
        }
    }
}

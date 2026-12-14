using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 缓存「PLC 型号 → 可用的 TypeIdentifier」的探测结果。
    /// 建项目时逐个试固件版本很慢,命中过的型号直接复用上次成功的标识;
    /// 换博途版本导致标识失效时删掉该条,退回原来的顺序探测。
    /// 文件损坏或没有写权限时全部静默忽略,不影响建项目。
    /// </summary>
    internal static class PlcProbeCache
    {
        private const string FileName = "plc-probe-cache.json";
        private static readonly object Sync = new object();

        private static string CachePath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "LogicVerse", FileName);
            }
        }

        /// <summary>取某型号上次成功创建用过的 TypeIdentifier。</summary>
        internal static bool TryGet(string modelKey, out string identifier)
        {
            identifier = null;
            if (string.IsNullOrEmpty(modelKey))
            {
                return false;
            }

            lock (Sync)
            {
                Dictionary<string, object> root = Load();
                object rawEntry = root.ContainsKey(modelKey) ? root[modelKey] : null;
                Dictionary<string, object> entry = rawEntry as Dictionary<string, object>;
                if (entry == null)
                {
                    return false;
                }

                object rawId = entry.ContainsKey("identifier") ? entry["identifier"] : null;
                string value = rawId == null ? null : Convert.ToString(rawId, CultureInfo.InvariantCulture);
                if (string.IsNullOrWhiteSpace(value))
                {
                    return false;
                }

                identifier = value.Trim();
                return true;
            }
        }

        /// <summary>记录某型号本次成功的 TypeIdentifier。</summary>
        internal static void Remember(string modelKey, string identifier)
        {
            if (string.IsNullOrEmpty(modelKey) || string.IsNullOrEmpty(identifier))
            {
                return;
            }

            lock (Sync)
            {
                Dictionary<string, object> root = Load();
                Dictionary<string, object> entry = new Dictionary<string, object>();
                entry["identifier"] = identifier;
                entry["tia"] = CurrentTiaVersion();
                entry["savedAt"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                root[modelKey] = entry;
                Save(root);
            }
        }

        /// <summary>缓存的标识已失效时删掉该型号。</summary>
        internal static void Forget(string modelKey)
        {
            if (string.IsNullOrEmpty(modelKey))
            {
                return;
            }

            lock (Sync)
            {
                Dictionary<string, object> root = Load();
                if (root.Remove(modelKey))
                {
                    Save(root);
                }
            }
        }

        private static string CurrentTiaVersion()
        {
            string version = PublicApiLocator.SelectedVersion;
            return version.Length > 0 ? "V" + version : string.Empty;
        }

        private static Dictionary<string, object> Load()
        {
            Dictionary<string, object> root = new Dictionary<string, object>();
            try
            {
                string path = CachePath;
                if (!File.Exists(path))
                {
                    return root;
                }

                string text = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return root;
                }

                Dictionary<string, object> parsed =
                    new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
                if (parsed != null)
                {
                    root = parsed;
                }
            }
            catch (Exception)
            {
                // 文件损坏/被占用:当作没有缓存
                return new Dictionary<string, object>();
            }

            return root;
        }

        private static void Save(Dictionary<string, object> root)
        {
            try
            {
                string path = CachePath;
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string text = new JavaScriptSerializer().Serialize(root);
                File.WriteAllText(path, text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // 没权限/磁盘只读:忽略,下次再探测一次即可
            }
        }
    }
}

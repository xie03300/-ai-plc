using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace TiaOpennessController.Ui
{
    public partial class SettingsWindow : Window
    {
        private readonly LlmSettings _settings;
        private bool _applyingPreset;

        internal LlmSettings Result { get; private set; }

        internal SettingsWindow(LlmSettings current, bool firstRun)
        {
            InitializeComponent();

            _settings = current == null ? new LlmSettings() : current.Clone();
            if (firstRun)
            {
                FirstRunHint.Visibility = Visibility.Visible;
            }

            BaseUrlBox.Text = _settings.BaseUrl;
            ModelBox.Text = _settings.Model;
            KeyBox.Password = _settings.ApiKey;
            SelectPresetByValue();
        }

        private void SelectPresetByValue()
        {
            _applyingPreset = true;
            string baseUrl = BaseUrlBox.Text.Trim();
            string model = ModelBox.Text.Trim();
            PresetBox.SelectedIndex = 4; // 自定义

            foreach (Preset preset in Presets)
            {
                if (string.Equals(preset.BaseUrl, baseUrl, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(preset.Model, model, StringComparison.OrdinalIgnoreCase))
                {
                    PresetBox.SelectedIndex = preset.Index;
                    break;
                }
            }

            _applyingPreset = false;
        }

        private static readonly Preset[] Presets =
        {
            new Preset(0, "https://api.deepseek.com/v1", "deepseek-chat"),
            new Preset(1, "https://api.openai.com/v1", "gpt-4o-mini"),
            new Preset(2, "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus"),
            new Preset(3, "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash")
        };

        private sealed class Preset
        {
            public readonly int Index;
            public readonly string BaseUrl;
            public readonly string Model;

            public Preset(int index, string baseUrl, string model)
            {
                Index = index;
                BaseUrl = baseUrl;
                Model = model;
            }
        }

        private void PresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_applyingPreset)
            {
                return;
            }

            ComboBoxItem item = PresetBox.SelectedItem as ComboBoxItem;
            if (item == null)
            {
                return;
            }

            string tag = Convert.ToString(item.Tag);
            foreach (Preset preset in Presets)
            {
                if (preset.Index == PresetBox.SelectedIndex)
                {
                    BaseUrlBox.Text = preset.BaseUrl;
                    ModelBox.Text = preset.Model;
                    return;
                }
            }

            if (tag == "custom")
            {
                BaseUrlBox.Focus();
                BaseUrlBox.SelectAll();
            }
        }

        private LlmConfig BuildConfig()
        {
            return new LlmConfig
            {
                BaseUrl = BaseUrlBox.Text.Trim(),
                Model = ModelBox.Text.Trim(),
                ApiKey = KeyBox.Password.Trim()
            };
        }

        private async void TestButton_Click(object sender, RoutedEventArgs e)
        {
            LlmConfig config = BuildConfig();
            if (string.IsNullOrWhiteSpace(config.BaseUrl) || string.IsNullOrWhiteSpace(config.ApiKey))
            {
                TestResultText.Foreground = System.Windows.Media.Brushes.Firebrick;
                TestResultText.Text = "请先填写接口地址和 API Key。";
                return;
            }

            TestButton.IsEnabled = false;
            TestResultText.Foreground = System.Windows.Media.Brushes.Gray;
            TestResultText.Text = "正在测试...";
            try
            {
                await Task.Run(() => LlmClient.TestConnection(config));
                TestResultText.Foreground = System.Windows.Media.Brushes.SeaGreen;
                TestResultText.Text = "连接成功,可以正常生成 SCL。";
            }
            catch (Exception ex)
            {
                TestResultText.Foreground = System.Windows.Media.Brushes.Firebrick;
                TestResultText.Text = ex.Message;
            }
            finally
            {
                TestButton.IsEnabled = true;
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            LlmSettings updated = BuildConfig().ToSettings();
            if (string.IsNullOrWhiteSpace(updated.BaseUrl) || string.IsNullOrWhiteSpace(updated.ApiKey))
            {
                MessageBox.Show(this, "接口地址和 API Key 都不能为空。", "还没填完", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string error = SettingsStore.Save(updated);
            if (error != null)
            {
                MessageBox.Show(this, "保存失败:" + error, "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            Result = updated;
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }

    internal static class LlmConfigExtensions
    {
        public static LlmSettings ToSettings(this LlmConfig config)
        {
            return new LlmSettings
            {
                BaseUrl = config.BaseUrl,
                Model = string.IsNullOrWhiteSpace(config.Model) ? SettingsStore.DefaultModel : config.Model,
                ApiKey = config.ApiKey
            };
        }
    }
}

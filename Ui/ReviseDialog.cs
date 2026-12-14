using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 「按建议修改」前的对话确认窗口:先把要改的地方聊清楚,确认后再回原页面执行修改。
    /// 只做需求确认,不在这里生成代码。
    /// </summary>
    public partial class ReviseDialog : Window
    {
        private static readonly Brush UserBubble = new SolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xEB));
        private static readonly Brush AiBubble = new SolidColorBrush(Color.FromRgb(0xF1, 0xF3, 0xF7));
        private static readonly Brush UserText = Brushes.White;
        private static readonly Brush AiText = new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x28));

        private readonly ObservableCollection<ChatLine> _lines = new ObservableCollection<ChatLine>();
        private readonly List<KeyValuePair<string, string>> _history = new List<KeyValuePair<string, string>>();
        private readonly List<string> _confirmed = new List<string>();
        private readonly string _context;
        private readonly LlmConfig _config;
        private bool _busy;

        /// <summary>对话里确认过的全部要求,由调用方拿去执行修改。</summary>
        public string FinalInstruction { get; private set; } = string.Empty;

        internal ReviseDialog(string targetName, string context, string initialSuggestion, LlmConfig config)
        {
            InitializeComponent();
            TargetText.Text = "正在修改:" + targetName;
            _context = context;
            _config = config;
            ChatList.ItemsSource = _lines;

            AddAi("说一下你想改哪里、改成什么,我确认一下再动手。");

            if (!string.IsNullOrWhiteSpace(initialSuggestion))
            {
                InputBox.Text = initialSuggestion;
                Loaded += async (sender, args) => await SendAsync();
            }
            else
            {
                InputBox.Focus();
            }
        }

        private void AddAi(string text)
        {
            _lines.Add(new ChatLine(text, false));
            ScrollToEnd();
        }

        private void AddUser(string text)
        {
            _lines.Add(new ChatLine(text, true));
            ScrollToEnd();
        }

        private void ScrollToEnd()
        {
            Dispatcher.BeginInvoke(new Action(() => ChatScroll.ScrollToEnd()));
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            ApplyButton.IsEnabled = !busy;
            InputBox.IsEnabled = !busy;
            DialogStatus.Text = busy ? "AI 正在确认…" : string.Empty;
            if (!busy)
            {
                InputBox.Focus();
            }
        }

        private async Task SendAsync()
        {
            string text = InputBox.Text.Trim();
            if (text.Length == 0 || _busy)
            {
                return;
            }

            InputBox.Clear();
            AddUser(text);
            _confirmed.Add(text);
            SetBusy(true);

            try
            {
                List<KeyValuePair<string, string>> history =
                    new List<KeyValuePair<string, string>>(_history);
                string answer = await Task.Run(() => LlmClient.Chat(_context, history, text, _config));
                _history.Add(new KeyValuePair<string, string>("user", text));
                _history.Add(new KeyValuePair<string, string>("assistant", answer));

                string reply = (answer ?? string.Empty).Trim();
                AddAi(reply.Length == 0 ? "我没收到回复,你可以再说一次要改什么。" : reply);
            }
            catch (Exception ex)
            {
                AddAi("确认对话连不上模型:" + ex.Message +
                      "\n你可以继续补充要求,或直接点「开始修改」。");
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void SendButton_Click(object sender, RoutedEventArgs e)
        {
            await SendAsync();
        }

        private async void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                await SendAsync();
            }
        }

        private async void ApplyButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }

            string extra = InputBox.Text.Trim();
            if (extra.Length > 0)
            {
                _confirmed.Add(extra);
            }

            if (_confirmed.Count == 0)
            {
                DialogStatus.Text = "请先写下要改什么。";
                return;
            }

            FinalInstruction = string.Join("\n", _confirmed);
            AddAi("好的,正在按照建议修改,结果会显示在下面。");
            ApplyButton.IsEnabled = false;
            DialogStatus.Text = "开始修改…";
            await Task.Delay(450);
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        /// <summary>对话框里的聊天气泡。</summary>
        internal sealed class ChatLine
        {
            private readonly bool _isUser;

            public ChatLine(string text, bool isUser)
            {
                Text = text;
                _isUser = isUser;
            }

            public string Text { get; }

            public Brush BubbleBrush => _isUser ? UserBubble : AiBubble;

            public Brush TextBrush => _isUser ? UserText : AiText;

            public HorizontalAlignment BubbleAlignment =>
                _isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
    }
}

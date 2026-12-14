using System.Windows;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 电脑操作的确认窗口。比 MessageBox 多一个"本次运行内不再询问"的选项,
    /// 避免连续任务里每一次 PowerShell/写文件/写项目都要点一遍。
    /// </summary>
    public partial class AgentConfirmWindow : Window
    {
        internal bool Remember { get; private set; }

        internal AgentConfirmWindow(string title, string detail, bool allowRemember)
        {
            InitializeComponent();
            Title = title ?? "确认电脑操作";
            HeaderText.Text = Title;
            DetailText.Text = detail ?? string.Empty;
            RememberBox.Visibility = allowRemember ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Allow_Click(object sender, RoutedEventArgs e)
        {
            Remember = RememberBox.IsChecked == true;
            DialogResult = true;
        }

        private void Reject_Click(object sender, RoutedEventArgs e)
        {
            Remember = false;
            DialogResult = false;
        }
    }
}

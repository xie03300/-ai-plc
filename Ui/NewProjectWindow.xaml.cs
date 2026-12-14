using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using Forms = System.Windows.Forms;

namespace TiaOpennessController.Ui
{
    public partial class NewProjectWindow : Window
    {
        internal string ProjectName { get; private set; }
        internal string TargetDirectory { get; private set; }
        internal IList<string> TypeIdentifiers { get; private set; }

        /// <summary>型号稳定标识(即下拉框显示的名称),用作探测缓存键。</summary>
        internal string ModelKey { get; private set; }

        internal NewProjectWindow()
        {
            InitializeComponent();

            NameBox.Text = "PLC_Project";
            FolderBox.Text = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Automation");

            foreach (PlcModelOption option in PlcModelCatalog.GetOptions())
            {
                ModelBox.Items.Add(option);
            }

            ModelBox.SelectedIndex = 0;
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            using (Forms.FolderBrowserDialog dialog = new Forms.FolderBrowserDialog())
            {
                dialog.Description = "选择项目的保存位置";
                dialog.ShowNewFolderButton = true;
                if (Directory.Exists(FolderBox.Text))
                {
                    dialog.SelectedPath = FolderBox.Text;
                }

                if (dialog.ShowDialog() == Forms.DialogResult.OK)
                {
                    FolderBox.Text = dialog.SelectedPath;
                }
            }
        }

        private void CreateButton_Click(object sender, RoutedEventArgs e)
        {
            string name = NameBox.Text.Trim();
            if (name.Length == 0)
            {
                MessageBox.Show(this, "请填写项目名称。", "缺少名称", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                MessageBox.Show(this, "项目名称不能包含 \\ / : * ? \" < > | 等字符。", "名称不合法",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string folder = FolderBox.Text.Trim();
            if (folder.Length == 0 || !Directory.Exists(folder))
            {
                MessageBox.Show(this, "保存位置不存在,请重新选择。", "位置无效", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 博途/Openness 要求项目文件夹必须是空的。用户选的往往是 Automation 这种
            // 已经放着别的项目的目录,直接传进去就会报"文件夹非空"。
            // 所以:选中的目录是空的就直接用,否则在它下面建一个"项目名"的空文件夹;
            // 同名文件夹已经存在且不空时,依次加 _2、_3。
            string target = folder;
            if (!IsEmptyDirectory(target))
            {
                target = Path.Combine(folder, name);
                int suffix = 1;
                while (Directory.Exists(target) && !IsEmptyDirectory(target))
                {
                    suffix++;
                    target = Path.Combine(folder, name + "_" + suffix);
                }
            }

            PlcModelOption option = ModelBox.SelectedItem as PlcModelOption;
            if (option == null)
            {
                return;
            }

            ProjectName = name;
            TargetDirectory = target;
            ModelKey = option.Display;
            TypeIdentifiers = option.BuildTypeIdentifiers();
            DialogResult = true;
        }

        /// <summary>目录不存在也算空;忽略 Windows 自动生成的 desktop.ini。</summary>
        private static bool IsEmptyDirectory(string path)
        {
            if (!Directory.Exists(path))
            {
                return true;
            }

            foreach (string entry in Directory.EnumerateFileSystemEntries(path))
            {
                if (!string.Equals(Path.GetFileName(entry), "desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }
    }
}

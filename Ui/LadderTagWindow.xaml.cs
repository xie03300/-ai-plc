using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 梯形图变量表编辑窗口:手动写梯形图时自己定义变量名/地址/类型。
    /// 确定后把结果写回 program.Tags。
    /// </summary>
    public partial class LadderTagWindow : Window
    {
        private readonly LadderProgram _program;
        private readonly ObservableCollection<LadderTag> _rows = new ObservableCollection<LadderTag>();

        private LadderTagWindow(LadderProgram program)
        {
            InitializeComponent();
            _program = program;
            if (program != null)
            {
                foreach (LadderTag tag in program.Tags)
                {
                    _rows.Add(new LadderTag
                    {
                        Name = tag.Name,
                        Address = tag.Address,
                        Type = tag.Type,
                        Comment = tag.Comment,
                        Init = tag.Init
                    });
                }
            }

            TagGrid.ItemsSource = _rows;
        }

        /// <summary>编辑变量表;返回 true 表示用户点了确定(结果已写回 program)。</summary>
        internal static bool Edit(Window owner, LadderProgram program)
        {
            if (program == null)
            {
                return false;
            }

            LadderTagWindow window = new LadderTagWindow(program) { Owner = owner };
            return window.ShowDialog() == true;
        }

        private void AddRow_Click(object sender, RoutedEventArgs e)
        {
            string name = NextTagName();
            _rows.Add(new LadderTag
            {
                Name = name,
                Address = string.Empty,
                Type = "Bool",
                Comment = string.Empty
            });
            StatusText.Text = string.Empty;
        }

        private string NextTagName()
        {
            int index = 1;
            while (_rows.Any(tag => string.Equals(tag.Name, "Tag" + index, StringComparison.OrdinalIgnoreCase)))
            {
                index++;
            }

            return "Tag" + index;
        }

        private void RemoveRow_Click(object sender, RoutedEventArgs e)
        {
            List<LadderTag> selected = TagGrid.SelectedItems.Cast<LadderTag>().ToList();
            foreach (LadderTag tag in selected)
            {
                _rows.Remove(tag);
            }
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            TagGrid.CommitEdit();
            TagGrid.CommitEdit();

            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LadderTag tag in _rows)
            {
                string name = (tag.Name ?? string.Empty).Trim();
                if (name.Length == 0)
                {
                    StatusText.Text = "有变量的名称为空,请先补上。";
                    return;
                }

                if (!names.Add(name))
                {
                    StatusText.Text = "变量名重复:" + name + "。";
                    return;
                }

                tag.Name = name;
                tag.Address = (tag.Address ?? string.Empty).Trim();
                tag.Type = string.IsNullOrWhiteSpace(tag.Type) ? "Bool" : tag.Type.Trim();
                tag.Comment = (tag.Comment ?? string.Empty).Trim();
            }

            if (_program != null)
            {
                _program.Tags.Clear();
                foreach (LadderTag tag in _rows)
                {
                    _program.Tags.Add(tag);
                }
            }

            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}

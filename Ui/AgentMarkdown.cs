using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 轻量 Markdown 渲染:代码块、标题、列表、粗体和行内代码。
    /// 不引入第三方库,输出 WPF 控件直接放进消息气泡。
    /// </summary>
    internal static class AgentMarkdown
    {
        private static readonly Brush NormalBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x28));
        private static readonly Brush UserBrush = new SolidColorBrush(Colors.White);
        private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
        private static readonly Brush CodeBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
        private static readonly Brush InlineCodeBg = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF7));

        public static UIElement Build(string text, bool user)
        {
            StackPanel host = new StackPanel();
            string content = (text ?? string.Empty).Replace("\r\n", "\n");
            string[] lines = content.Split('\n');

            StringBuilder normal = new StringBuilder();
            bool inCode = false;
            string codeLanguage = string.Empty;
            StringBuilder code = new StringBuilder();

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.TrimStart();

                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    if (!inCode)
                    {
                        FlushText(host, normal, user);
                        inCode = true;
                        codeLanguage = trimmed.Substring(3).Trim();
                        code.Length = 0;
                    }
                    else
                    {
                        AddCodeBlock(host, code.ToString(), codeLanguage);
                        inCode = false;
                        codeLanguage = string.Empty;
                    }

                    continue;
                }

                if (inCode)
                {
                    if (code.Length > 0)
                    {
                        code.Append('\n');
                    }

                    code.Append(line);
                }
                else
                {
                    if (normal.Length > 0)
                    {
                        normal.Append('\n');
                    }

                    normal.Append(line);
                }
            }

            if (inCode && code.Length > 0)
            {
                AddCodeBlock(host, code.ToString(), codeLanguage);
            }

            FlushText(host, normal, user);
            return host;
        }

        private static void FlushText(StackPanel host, StringBuilder buffer, bool user)
        {
            if (buffer.Length == 0)
            {
                return;
            }

            string[] lines = buffer.ToString().Split('\n');
            buffer.Length = 0;
            bool first = true;

            foreach (string rawLine in lines)
            {
                string line = rawLine.TrimEnd();
                if (line.Trim().Length == 0)
                {
                    first = true;
                    continue;
                }

                TextBlock block = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12.5,
                    Foreground = user ? UserBrush : NormalBrush,
                    LineHeight = 19,
                    Margin = new Thickness(0, first ? 0 : 3, 0, 0)
                };

                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("###", StringComparison.Ordinal))
                {
                    block.FontWeight = FontWeights.SemiBold;
                    block.FontSize = 12.5;
                    AddInlineRuns(block, trimmed.TrimStart('#').Trim(), user);
                }
                else if (trimmed.StartsWith("##", StringComparison.Ordinal))
                {
                    block.FontWeight = FontWeights.SemiBold;
                    block.FontSize = 13.5;
                    AddInlineRuns(block, trimmed.TrimStart('#').Trim(), user);
                }
                else if (trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    block.FontWeight = FontWeights.Bold;
                    block.FontSize = 14.5;
                    block.Margin = new Thickness(0, first ? 0 : 8, 0, 0);
                    AddInlineRuns(block, trimmed.TrimStart('#').Trim(), user);
                }
                else if (trimmed.StartsWith("- ", StringComparison.Ordinal) ||
                         trimmed.StartsWith("* ", StringComparison.Ordinal))
                {
                    block.Margin = new Thickness(2, first ? 0 : 2, 0, 0);
                    InlineParse(block, "•  " + trimmed.Substring(2), user);
                }
                else
                {
                    AddInlineRuns(block, line, user);
                }

                host.Children.Add(block);
                first = false;
            }
        }

        private static void AddInlineRuns(TextBlock block, string text, bool user)
        {
            block.Text = string.Empty;
            InlineParse(block, text, user);
        }

        /// <summary>处理 **加粗** 和 `行内代码`,其余按普通文字。</summary>
        private static void InlineParse(TextBlock block, string text, bool user)
        {
            int index = 0;
            StringBuilder plain = new StringBuilder();
            while (index < text.Length)
            {
                int bold = text.IndexOf("**", index, StringComparison.Ordinal);
                int code = text.IndexOf('`', index);

                if (bold < 0 && code < 0)
                {
                    plain.Append(text.Substring(index));
                    break;
                }

                if (bold >= 0 && (code < 0 || bold <= code))
                {
                    int end = text.IndexOf("**", bold + 2, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        plain.Append(text.Substring(index));
                        break;
                    }

                    plain.Append(text.Substring(index, bold - index));
                    FlushPlain(block, plain, user);
                    Run boldRun = new Run(text.Substring(bold + 2, end - bold - 2))
                    {
                        FontWeight = FontWeights.SemiBold,
                        Foreground = user ? UserBrush : NormalBrush
                    };
                    block.Inlines.Add(boldRun);
                    index = end + 2;
                    continue;
                }

                int close = text.IndexOf('`', code + 1);
                if (close < 0)
                {
                    plain.Append(text.Substring(index));
                    break;
                }

                plain.Append(text.Substring(index, code - index));
                FlushPlain(block, plain, user);
                Run codeRun = new Run(text.Substring(code + 1, close - code - 1))
                {
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    Foreground = user ? new SolidColorBrush(Color.FromRgb(0xDB, 0xEA, 0xFE)) : MutedBrush,
                    Background = user ? new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8)) : InlineCodeBg
                };
                block.Inlines.Add(codeRun);
                index = close + 1;
            }

            FlushPlain(block, plain, user);
        }

        private static void FlushPlain(TextBlock block, StringBuilder buffer, bool user)
        {
            if (buffer.Length == 0)
            {
                return;
            }

            block.Inlines.Add(new Run(buffer.ToString()) { Foreground = user ? UserBrush : NormalBrush });
            buffer.Length = 0;
        }

        private static void AddCodeBlock(StackPanel host, string code, string language)
        {
            Border border = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A)),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 7, 0, 4)
            };

            StackPanel content = new StackPanel();
            if (!string.IsNullOrWhiteSpace(language))
            {
                TextBlock label = new TextBlock
                {
                    Text = language.ToUpperInvariant(),
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)),
                    Margin = new Thickness(0, 0, 0, 4)
                };
                content.Children.Add(label);
            }

            TextBox box = new TextBox
            {
                Text = code,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = CodeBrush,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(2, 0, 0, 0),
                MaxHeight = 200,
                IsReadOnlyCaretVisible = false
            };
            content.Children.Add(box);
            border.Child = content;
            host.Children.Add(border);
        }
    }
}

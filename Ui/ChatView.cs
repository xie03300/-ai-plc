using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 编写页「问 AI」和陪学页「对话与讲解」共用的气泡界面,
    /// 与全能 AI 页保持同一套视觉和交互:用户靠右蓝底、AI 靠左白底、支持 Markdown 和复制。
    /// </summary>
    internal static class ChatView
    {
        private static readonly SolidColorBrush UserBubble = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
        private static readonly SolidColorBrush AiBubble = new SolidColorBrush(Colors.White);
        private static readonly SolidColorBrush AiBorder = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
        private static readonly SolidColorBrush AiTitle = new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8));
        private static readonly SolidColorBrush Muted = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
        private static readonly SolidColorBrush UserMeta = new SolidColorBrush(Color.FromRgb(0xBF, 0xDB, 0xFE));
        private static readonly SolidColorBrush ActionText = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
        private static readonly SolidColorBrush EmptyTitle = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));

        private const string EmptyTag = "chat-empty";

        /// <summary>空状态:还没对话时的居中提示。</summary>
        internal static void ShowEmpty(StackPanel panel, string title, string hint)
        {
            if (panel == null)
            {
                return;
            }

            panel.Children.Clear();
            StackPanel box = new StackPanel { Margin = new Thickness(8, 20, 8, 20) };
            box.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = EmptyTitle,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            box.Children.Add(new TextBlock
            {
                Text = hint,
                FontSize = 11.5,
                Foreground = Muted,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = 380
            });

            panel.Children.Add(box);
            panel.Tag = EmptyTag;
        }

        /// <summary>追加一条消息气泡。onResend 为 null 时不显示「重发」。</summary>
        internal static void AddMessage(StackPanel panel, ScrollViewer scroll, string role, string text,
            string time, Action<string> onCopy, Action<string> onResend)
        {
            if (panel == null)
            {
                return;
            }

            if (Equals(panel.Tag, EmptyTag))
            {
                panel.Children.Clear();
                panel.Tag = null;
            }

            bool user = string.Equals(role, "user", StringComparison.OrdinalIgnoreCase);
            double available = scroll != null && scroll.ActualWidth > 180 ? scroll.ActualWidth : 560;

            Border bubble = new Border
            {
                Background = user ? UserBubble : AiBubble,
                BorderBrush = user ? UserBubble : AiBorder,
                BorderThickness = new Thickness(user ? 0 : 1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 8, 11, 7),
                MaxWidth = Math.Max(260, available - 70),
                HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 4)
            };

            StackPanel content = new StackPanel();

            if (!user)
            {
                StackPanel head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(new TextBlock
                {
                    Text = "AI 助手",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = AiTitle
                });
                head.Children.Add(new TextBlock
                {
                    Text = time,
                    FontSize = 10,
                    Foreground = Muted,
                    Margin = new Thickness(7, 0, 0, 0)
                });
                content.Children.Add(head);
            }

            content.Children.Add(AgentMarkdown.Build(text, user));

            StackPanel actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 5, 0, 0),
                HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left
            };

            actions.Children.Add(Link("复制", user, delegate { onCopy(text ?? string.Empty); }));

            if (user)
            {
                actions.Children.Add(new TextBlock
                {
                    Text = time,
                    FontSize = 10,
                    Foreground = UserMeta,
                    Margin = new Thickness(2, 1, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                if (onResend != null)
                {
                    actions.Children.Add(Link("重发", true, delegate { onResend(text ?? string.Empty); }));
                }
            }

            content.Children.Add(actions);
            bubble.Child = content;
            panel.Children.Add(bubble);

            ScrollToEnd(scroll);
        }

        internal static void ScrollToEnd(ScrollViewer scroll)
        {
            if (scroll == null)
            {
                return;
            }

            scroll.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (scroll != null)
                {
                    scroll.ScrollToEnd();
                }
            }), DispatcherPriority.Background);
        }

        private static TextBlock Link(string label, bool user, MouseButtonEventHandler handler)
        {
            TextBlock link = new TextBlock
            {
                Text = label,
                FontSize = 10.5,
                Foreground = user ? UserMeta : ActionText,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 1, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            link.MouseLeftButtonUp += handler;
            return link;
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MoveWithSymlinkWPF.Views;

/// <summary>
/// 消息类型枚举
/// </summary>
public enum MessageType
{
    /// <summary>信息</summary>
    Information,
    /// <summary>警告</summary>
    Warning,
    /// <summary>错误</summary>
    Error,
    /// <summary>确认</summary>
    Question,
    /// <summary>成功</summary>
    Success
}

/// <summary>
/// 按钮配置枚举
/// </summary>
public enum MessageButtons
{
    /// <summary>确定</summary>
    OK,
    /// <summary>确定和取消</summary>
    OKCancel,
    /// <summary>是和否</summary>
    YesNo,
    /// <summary>是、否和取消</summary>
    YesNoCancel
}

/// <summary>
/// 对话框结果枚举
/// </summary>
public enum MessageResult
{
    None,
    OK,
    Cancel,
    Yes,
    No
}

/// <summary>
/// 通用消息对话框窗口
/// </summary>
public partial class MessageWindow : Window
{
    private static readonly SolidColorBrush PrimarySoftBrush = FreezeBrush("#EBF5FF");
    private static readonly SolidColorBrush PrimaryBorderBrush = FreezeBrush("#BFDBFE");
    private static readonly SolidColorBrush PrimaryAccentBrush = FreezeBrush("#0078D4");

    private static readonly SolidColorBrush AmberSoftBrush = FreezeBrush("#FFFBEB");
    private static readonly SolidColorBrush AmberBorderBrush = FreezeBrush("#FDE68A");
    private static readonly SolidColorBrush AmberAccentBrush = FreezeBrush("#B45309");
    private static readonly SolidColorBrush AmberDotBrush = FreezeBrush("#D97706");

    private static readonly SolidColorBrush RedSoftBrush = FreezeBrush("#FEF2F2");
    private static readonly SolidColorBrush RedBorderBrush = FreezeBrush("#FECACA");
    private static readonly SolidColorBrush RedAccentBrush = FreezeBrush("#C42B1C");

    private static readonly SolidColorBrush GreenSoftBrush = FreezeBrush("#ECFDF5");
    private static readonly SolidColorBrush GreenBorderBrush = FreezeBrush("#A7F3D0");
    private static readonly SolidColorBrush GreenAccentBrush = FreezeBrush("#0F7B4B");
    private static readonly SolidColorBrush GreenDotBrush = FreezeBrush("#10B981");

    private static readonly SolidColorBrush InkTextBrush = FreezeBrush("#0F172A");
    private static readonly SolidColorBrush BodyTextBrush = FreezeBrush("#334155");
    private static readonly SolidColorBrush MutedTextBrush = FreezeBrush("#475569");
    private static readonly SolidColorBrush ListCardBgBrush = FreezeBrush("#F8FAFC");
    private static readonly SolidColorBrush ListCardBorderBrush = FreezeBrush("#E2E8F0");

    public MessageResult Result { get; private set; } = MessageResult.None;
    private Button? _defaultButton;

    private MessageWindow(
        string title,
        string message,
        MessageType type,
        MessageButtons buttons,
        MessageResult defaultResult,
        string? yesText,
        string? noText)
    {
        InitializeComponent();

        Title = title;
        if (!string.IsNullOrWhiteSpace(yesText)) YesButton.Content = yesText;
        if (!string.IsNullOrWhiteSpace(noText)) NoButton.Content = noText;

        // 设置图标和语义配色
        SolidColorBrush bulletDotBrush = ConfigureMessageType(type);

        // 按主文案与要点列表自动分层渲染正文（不增删任何数据）
        RenderMessageContent(message, bulletDotBrush);

        // 配置按钮与默认高亮
        ConfigureButtons(buttons, defaultResult);

        Loaded += (_, _) =>
        {
            if (_defaultButton is null) return;
            FocusManager.SetFocusedElement(this, _defaultButton);
            _defaultButton.Focus();
            Keyboard.Focus(_defaultButton);
        };

        DataContext = this;
    }

    /// <summary>
    /// 显示消息对话框（静态方法）
    /// </summary>
    public static MessageResult Show(
        string message,
        string title = "提示",
        MessageType type = MessageType.Information,
        MessageButtons buttons = MessageButtons.OK,
        Window? owner = null,
        MessageResult defaultResult = MessageResult.None,
        string? yesText = null,
        string? noText = null)
    {
        var window = new MessageWindow(title, message, type, buttons, defaultResult, yesText, noText);

        var resolvedOwner = owner ?? Application.Current?.MainWindow;
        if (resolvedOwner is not null && resolvedOwner != window && resolvedOwner.IsLoaded)
        {
            window.Owner = resolvedOwner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        window.ShowDialog();
        return window.Result;
    }

    private SolidColorBrush ConfigureMessageType(MessageType type)
    {
        switch (type)
        {
            case MessageType.Warning:
                IconBadgeBorder.Background = AmberSoftBrush;
                IconBadgeBorder.BorderBrush = AmberBorderBrush;
                IconPath.Stroke = AmberAccentBrush;
                IconPath.Data = (Geometry)FindResource("IconTriangleAlert");
                return AmberDotBrush;

            case MessageType.Error:
                IconBadgeBorder.Background = RedSoftBrush;
                IconBadgeBorder.BorderBrush = RedBorderBrush;
                IconPath.Stroke = RedAccentBrush;
                IconPath.Data = (Geometry)FindResource("DialogIconXCircle");
                return RedAccentBrush;

            case MessageType.Question:
                IconBadgeBorder.Background = PrimarySoftBrush;
                IconBadgeBorder.BorderBrush = PrimaryBorderBrush;
                IconPath.Stroke = PrimaryAccentBrush;
                IconPath.Data = (Geometry)FindResource("DialogIconHelpCircle");
                return PrimaryAccentBrush;

            case MessageType.Success:
                IconBadgeBorder.Background = GreenSoftBrush;
                IconBadgeBorder.BorderBrush = GreenBorderBrush;
                IconPath.Stroke = GreenAccentBrush;
                IconPath.Data = (Geometry)FindResource("IconCheckCircle");
                return GreenDotBrush;

            case MessageType.Information:
            default:
                IconBadgeBorder.Background = PrimarySoftBrush;
                IconBadgeBorder.BorderBrush = PrimaryBorderBrush;
                IconPath.Stroke = PrimaryAccentBrush;
                IconPath.Data = (Geometry)FindResource("IconInfo");
                return PrimaryAccentBrush;
        }
    }

    private void RenderMessageContent(string message, SolidColorBrush bulletDotBrush)
    {
        MessageBodyPanel.Children.Clear();
        if (string.IsNullOrEmpty(message)) return;

        var blocks = ParseMessageBlocks(message);
        if (blocks.Count == 0)
        {
            MessageBodyPanel.Children.Add(new TextBlock
            {
                Text = message,
                FontSize = 13.5,
                Foreground = BodyTextBrush,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 22
            });
            return;
        }

        bool hasMultipleBlocks = blocks.Count > 1;
        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            if (block.IsBulletList)
            {
                MessageBodyPanel.Children.Add(BuildBulletCard(block.Lines, bulletDotBrush, isFirst: i == 0));
            }
            else
            {
                bool isLead = i == 0 && hasMultipleBlocks;
                bool isFollowingParagraph = i > 0;
                double topMargin = i == 0 ? 0 : (blocks[i - 1].IsBulletList ? 12 : 10);

                MessageBodyPanel.Children.Add(new TextBlock
                {
                    Text = string.Join(Environment.NewLine, block.Lines),
                    FontSize = isLead ? 14 : (isFollowingParagraph ? 12.5 : 13.5),
                    FontWeight = isLead ? FontWeights.Medium : FontWeights.Normal,
                    Foreground = isLead ? InkTextBrush : (isFollowingParagraph ? MutedTextBrush : BodyTextBrush),
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = isFollowingParagraph ? 20 : 22,
                    Margin = new Thickness(0, topMargin, 0, 0)
                });
            }
        }
    }

    private static List<MessageBlock> ParseMessageBlocks(string message)
    {
        var blocks = new List<MessageBlock>();
        string normalized = message.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] rawLines = normalized.Split('\n');

        List<string>? currentLines = null;
        bool currentIsBullets = false;

        foreach (string rawLine in rawLines)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                FlushBlock();
                continue;
            }

            if (TryExtractBulletText(rawLine, out string bulletText))
            {
                if (currentLines is not null && !currentIsBullets)
                {
                    FlushBlock();
                }

                currentLines ??= new List<string>();
                currentIsBullets = true;
                currentLines.Add(bulletText);
            }
            else
            {
                if (currentLines is not null && currentIsBullets)
                {
                    FlushBlock();
                }

                currentLines ??= new List<string>();
                currentIsBullets = false;
                currentLines.Add(rawLine.TrimEnd());
            }
        }

        FlushBlock();
        return blocks;

        void FlushBlock()
        {
            if (currentLines is { Count: > 0 })
            {
                blocks.Add(new MessageBlock(currentIsBullets, currentLines));
            }

            currentLines = null;
            currentIsBullets = false;
        }
    }

    private static bool TryExtractBulletText(string line, out string bulletText)
    {
        ReadOnlySpan<char> trimmed = line.AsSpan().TrimStart();
        if (trimmed.Length > 1 && trimmed[0] == '•')
        {
            bulletText = trimmed[1..].TrimStart().ToString();
            return bulletText.Length > 0;
        }

        if (trimmed.Length > 2 && trimmed[0] == '-' && trimmed[1] == ' ')
        {
            bulletText = trimmed[2..].TrimStart().ToString();
            return bulletText.Length > 0;
        }

        bulletText = string.Empty;
        return false;
    }

    private static Border BuildBulletCard(List<string> items, SolidColorBrush bulletDotBrush, bool isFirst)
    {
        var listPanel = new StackPanel();
        for (int i = 0; i < items.Count; i++)
        {
            var row = new Grid
            {
                Margin = i == items.Count - 1 ? new Thickness(0) : new Thickness(0, 0, 0, 8)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var dot = new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = bulletDotBrush,
                Opacity = 0.85,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(1, 7.5, 0, 0)
            };
            Grid.SetColumn(dot, 0);
            row.Children.Add(dot);

            var textBlock = BuildBulletTextBlock(items[i]);
            Grid.SetColumn(textBlock, 1);
            row.Children.Add(textBlock);

            listPanel.Children.Add(row);
        }

        return new Border
        {
            Background = ListCardBgBrush,
            BorderBrush = ListCardBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = isFirst ? new Thickness(0) : new Thickness(0, 12, 0, 0),
            Child = listPanel
        };
    }

    private static TextBlock BuildBulletTextBlock(string itemText)
    {
        var textBlock = new TextBlock
        {
            FontSize = 12.5,
            Foreground = BodyTextBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20
        };

        int colonIndex = itemText.IndexOf('：');
        if (colonIndex > 0 && colonIndex <= 10 && colonIndex < itemText.Length - 1)
        {
            ReadOnlySpan<char> labelSpan = itemText.AsSpan(0, colonIndex);
            if (!labelSpan.ContainsAny("，、；。()（）:/\\"))
            {
                textBlock.Inlines.Add(new Run(itemText[..(colonIndex + 1)])
                {
                    FontWeight = FontWeights.SemiBold,
                    Foreground = InkTextBrush
                });
                textBlock.Inlines.Add(new Run(itemText[(colonIndex + 1)..]));
                return textBlock;
            }
        }

        textBlock.Text = itemText;
        return textBlock;
    }

    private static SolidColorBrush FreezeBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private sealed record MessageBlock(bool IsBulletList, List<string> Lines);

    private void ConfigureButtons(MessageButtons buttons, MessageResult defaultResult)
    {
        var primaryStyle = (Style)FindResource("PrimaryButtonStyle");
        var secondaryStyle = (Style)FindResource("SecondaryButtonStyle");

        // 隐藏并重置所有按钮
        foreach (var button in new[] { OKButton, CancelButton, YesButton, NoButton })
        {
            button.Visibility = Visibility.Collapsed;
            button.IsDefault = false;
            button.IsCancel = false;
            button.Style = secondaryStyle;
        }

        switch (buttons)
        {
            case MessageButtons.OK:
                OKButton.Visibility = Visibility.Visible;
                SetDefaultButton(OKButton, primaryStyle);
                OKButton.IsCancel = true;
                break;
            case MessageButtons.OKCancel:
                OKButton.Visibility = Visibility.Visible;
                CancelButton.Visibility = Visibility.Visible;
                CancelButton.IsCancel = true;
                SetDefaultButton(defaultResult == MessageResult.Cancel ? CancelButton : OKButton, primaryStyle);
                break;
            case MessageButtons.YesNo:
                YesButton.Visibility = Visibility.Visible;
                NoButton.Visibility = Visibility.Visible;
                NoButton.IsCancel = true;
                SetDefaultButton(defaultResult == MessageResult.No ? NoButton : YesButton, primaryStyle);
                break;
            case MessageButtons.YesNoCancel:
                YesButton.Visibility = Visibility.Visible;
                NoButton.Visibility = Visibility.Visible;
                CancelButton.Visibility = Visibility.Visible;
                CancelButton.IsCancel = true;
                var target = defaultResult switch
                {
                    MessageResult.No => NoButton,
                    MessageResult.Cancel => CancelButton,
                    _ => YesButton
                };
                SetDefaultButton(target, primaryStyle);
                break;
        }
    }

    private void SetDefaultButton(Button button, Style primaryStyle)
    {
        button.Style = primaryStyle;
        button.IsDefault = true;
        _defaultButton = button;
    }

    private void OKButton_Click(object sender, RoutedEventArgs e)
    {
        Result = MessageResult.OK;
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        Result = MessageResult.Cancel;
        DialogResult = false;
        Close();
    }

    private void YesButton_Click(object sender, RoutedEventArgs e)
    {
        Result = MessageResult.Yes;
        DialogResult = true;
        Close();
    }

    private void NoButton_Click(object sender, RoutedEventArgs e)
    {
        Result = MessageResult.No;
        DialogResult = false;
        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Result = MessageResult.Cancel;
        DialogResult = false;
        Close();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            DragMove();
        }
    }
}

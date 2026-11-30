using System.Text;
using System.Windows;
using MigrationCore.Models;
using MoveWithSymlinkWPF.Services;

namespace MoveWithSymlinkWPF.Views;

public partial class VerificationDiagnosticsWindow : Window
{
    public VerificationDiagnosticsWindow(MigrationTransactionRecord record)
    {
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        MaxWidth = Math.Max(1, area.Width);
        MaxHeight = Math.Max(1, area.Height);
        MinWidth = Math.Min(MinWidth, MaxWidth);
        MinHeight = Math.Min(MinHeight, MaxHeight);
        var text = new StringBuilder()
            .AppendLine($"事务：{record.TransactionId:D}")
            .AppendLine($"记录时间：{record.UpdatedAtUtc:O}")
            .AppendLine($"阶段：{record.Stage}；核对模式：{record.VerificationMode}")
            .AppendLine($"源目录：{record.SourcePath}")
            .AppendLine($"目标目录：{record.TargetPath}")
            .AppendLine($"复制临时目录：{record.StagingPath ?? "（无）"}")
            .AppendLine().AppendLine("当时的错误：").AppendLine(record.LastError ?? "（无）")
            .AppendLine().AppendLine("核对差异：");
        string[] mismatches = record.VerificationSummary?.Mismatches ?? [];
        if (mismatches.Length == 0) text.AppendLine("此记录未保存字段差异。");
        foreach (string mismatch in mismatches) text.AppendLine(mismatch).AppendLine();
        DetailsText.Text = text.ToString();
    }

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        var result = await SafeClipboardHelper.TrySetTextAsync(DetailsText.Text);
        CopyStatus.Text = result.Succeeded ? "已复制" : result.ErrorMessage;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

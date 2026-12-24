using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Yuyi.Core.Memory;
using Yuyi.Core.Pipeline;

namespace Yuyi.App.Views;

public sealed class MemoryCandidateVm
{
    public string Source { get; init; } = "";
    public string Translation { get; set; } = "";
    public int Count { get; init; }
    public string SourceLabel { get; init; } = "";
    public string CountText => string.IsNullOrWhiteSpace(SourceLabel) ? $"出现 {Count} 次" : $"{SourceLabel} · 出现 {Count} 次";
}

public sealed class SavedMemoryRowVm
{
    public TranslationMemoryEntry Entry { get; init; } = new();
    public string Source => Entry.Source;
    public string Translation => Entry.Translation;
    public string LanguageLabel => $"{Entry.SourceLanguage} → {Entry.TargetLanguage}";
    public string TypeLabel => Entry.Type switch
    {
        RememberedTypes.Correction => "手动纠错",
        RememberedTypes.Term => "术语",
        _ => "常用记忆",
    };
}

public partial class LocalMemoryPage : UserControl
{
    public static readonly ObservableCollection<MemoryCandidateVm> Pending = new();
    private readonly ObservableCollection<SavedMemoryRowVm> _saved = new();
    private bool _loading;

    public LocalMemoryPage()
    {
        InitializeComponent();
        PendingList.ItemsSource = Pending;
        SavedList.ItemsSource = _saved;
    }

    public static void ReplacePending(IEnumerable<MemoryCandidateVm> candidates)
    {
        Pending.Clear();
        foreach (var candidate in candidates) Pending.Add(candidate);
    }

    public void OnActivated()
    {
        _loading = true;
        try
        {
            MemoryEnabledToggle.IsChecked = AppServices.Settings.Subtitle.TranslationMemoryEnabled;
        }
        finally { _loading = false; }
        if (Pending.Count == 0 && AppServices.Settings.Subtitle.TranslationMemoryEnabled)
            RefreshPendingFromHistory();
        RefreshUi();
        RefreshSaved();
    }

    /// <summary>Builds pending candidates from the unified last-session history (all sources).</summary>
    public static void RefreshPendingFromHistory(IEnumerable<CaptionEntry>? history = null)
    {
        if (!AppServices.Settings.Subtitle.TranslationMemoryEnabled)
        {
            Pending.Clear();
            return;
        }
        var events = history ?? LanguageHistoryStore.Load();
        var completed = events
            .Where(x => x.Stage == CaptionStage.Completed &&
                        !string.IsNullOrWhiteSpace(x.Original) &&
                        !string.IsNullOrWhiteSpace(x.Translation) &&
                        x.MetaOverride?.Contains("本地记忆") != true &&
                        x.MetaOverride?.Contains("手动纠错") != true)
            .ToList();
        var candidates = new List<MemoryCandidateVm>();
        foreach (var group in completed.GroupBy(x => TranslationMemoryStore.NormalizeSource(x.Original)))
        {
            if (string.IsNullOrEmpty(group.Key)) continue;
            var mostFrequentTranslation = group.GroupBy(x => x.Translation.Trim())
                .OrderByDescending(x => x.Count())
                .ThenBy(x => x.Key, StringComparer.Ordinal)
                .First();
            var latest = group.OrderByDescending(x => x.Timestamp).First();
            candidates.Add(new MemoryCandidateVm
            {
                Source = latest.Original.Trim(),
                Translation = mostFrequentTranslation.Key,
                Count = group.Count(),
                SourceLabel = string.Join(" / ", group.Select(x => x.SourceLabel).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct()),
            });
        }
        ReplacePending(candidates.OrderByDescending(x => x.Count).ThenBy(x => x.Source).Take(12));
    }

    private void RefreshUi()
    {
        var enabled = AppServices.Settings.Subtitle.TranslationMemoryEnabled;
        MemoryEnabledHint.Text = enabled
            ? "已开启：会列出最近记录中的翻译候选；保存为手动纠错或常用记忆后，相同原文在翻译前直接使用，不再调用翻译引擎。"
            : "已关闭：不收集候选、不保存手动纠错或记忆；已有条目保留，但翻译时不会使用。";
        PendingCard.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        PendingEmptyText.Visibility = Pending.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DiscardPendingButton.IsEnabled = Pending.Count > 0;
    }

    private void RefreshSaved()
    {
        var entries = TranslationMemoryStore.Load();
        _saved.Clear();
        foreach (var entry in entries.OrderBy(x => x.Type, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.SourceLanguage, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Source, StringComparer.OrdinalIgnoreCase))
            _saved.Add(new SavedMemoryRowVm { Entry = entry });
        var corrections = entries.Count(x => x.Type == RememberedTypes.Correction);
        var memories = entries.Count(x => x.Type == RememberedTypes.Memory);
        var terms = entries.Count(x => x.Type == RememberedTypes.Term);
        MemoryCountText.Text = entries.Count == 0
            ? "还没有已保存的记忆。"
            : $"已保存 {entries.Count} 条：手动纠错 {corrections}、常用记忆 {memories}、术语 {terms}。纠错优先于整句记忆；术语只用于 LLM 翻译提示。";
        SavedExpander.Header = $"查看已保存记忆（{entries.Count}）";
        var conflicts = TranslationMemoryStore.FindConflicts();
        ConflictText.Text = conflicts.Count == 0
            ? ""
            : "冲突提醒：\n" + string.Join("\n", conflicts.Take(8).Select(x => x.Message)) + (conflicts.Count > 8 ? $"\n另有 {conflicts.Count - 8} 处冲突。" : "");
        ConflictText.Visibility = conflicts.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void MemoryEnabledToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var enabled = MemoryEnabledToggle.IsChecked == true;
        AppServices.Settings.Subtitle.TranslationMemoryEnabled = enabled;
        if (!enabled) Pending.Clear();
        AppServices.Save();
        RefreshUi();
        MemoryMessage.Text = enabled ? "已开启本地记忆与手动纠错。" : "已关闭本地记忆与手动纠错；已有条目保留，但暂时不会使用。";
        MemoryMessage.Foreground = (Brush)FindResource(enabled ? "SuccessBrush" : "TextSecondaryBrush");
    }

    private void SaveCorrection_Click(object sender, RoutedEventArgs e) => AcceptCandidate(sender, RememberedTypes.Correction);

    private void SaveMemory_Click(object sender, RoutedEventArgs e) => AcceptCandidate(sender, RememberedTypes.Memory);

    private void AcceptCandidate(object sender, string type)
    {
        if (sender is not Button { DataContext: MemoryCandidateVm candidate }) return;
        if (!AppServices.Settings.Subtitle.TranslationMemoryEnabled)
        {
            ShowMessage("请先打开“启用本地记忆与手动纠错”。", true);
            return;
        }

        var translation = (candidate.Translation ?? "").Trim();
        if (translation.Length == 0)
        {
            ShowMessage("译文不能为空。", true);
            return;
        }

        var s = AppServices.Settings.Subtitle;
        var entries = TranslationMemoryStore.Load().ToList();
        var normalized = TranslationMemoryStore.NormalizeSource(candidate.Source);
        var existing = entries.FirstOrDefault(x =>
            RememberedTypes.Normalize(x.Type) == type &&
            TranslationMemoryStore.NormalizeSource(x.Source).Equals(normalized, StringComparison.Ordinal) &&
            string.Equals(x.SourceLanguage, s.SourceLanguage, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.TargetLanguage, s.TargetLanguage, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) entries.Remove(existing);

        var conflicts = entries.Where(x =>
            TranslationMemoryStore.NormalizeSource(x.Source).Equals(normalized, StringComparison.Ordinal) &&
            string.Equals(x.SourceLanguage, s.SourceLanguage, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.TargetLanguage, s.TargetLanguage, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(x.Translation, translation, StringComparison.Ordinal)).ToList();
        if (conflicts.Count > 0)
        {
            var detail = string.Join("\n", conflicts.Take(6).Select(x =>
                $"{(x.Type == RememberedTypes.Correction ? "纠错" : x.Type == RememberedTypes.Term ? "术语" : "记忆")}：{x.Translation}"));
            var answer = MessageBox.Show(
                $"《{candidate.Source.Trim()}》有冲突翻译内容\n\n{detail}\n\n仍然保存这条{(type == RememberedTypes.Correction ? "手动纠错" : "常用记忆")}吗？",
                "本地记忆冲突", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }

        var now = DateTimeOffset.Now;
        entries.Add(new TranslationMemoryEntry
        {
            Type = type,
            Source = candidate.Source.Trim(),
            Translation = translation,
            SourceLanguage = s.SourceLanguage,
            TargetLanguage = s.TargetLanguage,
            CreatedAt = existing?.CreatedAt ?? now,
            UpdatedAt = now,
        });

        try
        {
            TranslationMemoryStore.Save(entries);
            Pending.Remove(candidate);
            RefreshUi();
            RefreshSaved();
            ShowMessage(type == RememberedTypes.Correction
                ? "已保存为手动纠错；以后相同原文会直接使用这条译文。"
                : "已记住为常用翻译记忆。", false);
        }
        catch (Exception ex)
        {
            ShowMessage("保存本地记忆失败：" + ex.Message, true);
        }
    }

    private void RejectCandidate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MemoryCandidateVm candidate }) return;
        Pending.Remove(candidate);
        RefreshUi();
        DiscardPendingButton.IsEnabled = Pending.Count > 0;
    }

    private void DiscardPending_Click(object sender, RoutedEventArgs e)
    {
        Pending.Clear();
        RefreshUi();
        ShowMessage("已拒绝本次全部候选，没有保存。", false);
    }

    private void DeleteSaved_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SavedMemoryRowVm row }) return;
        var entries = TranslationMemoryStore.Load().ToList();
        var match = entries.FirstOrDefault(x => string.Equals(x.Id, row.Entry.Id, StringComparison.Ordinal))
                    ?? entries.FirstOrDefault(x =>
                        string.Equals(TranslationMemoryStore.NormalizeSource(x.Source), TranslationMemoryStore.NormalizeSource(row.Source), StringComparison.Ordinal) &&
                        string.Equals(RememberedTypes.Normalize(x.Type), RememberedTypes.Normalize(row.Entry.Type), StringComparison.Ordinal) &&
                        string.Equals(x.SourceLanguage, row.Entry.SourceLanguage, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.TargetLanguage, row.Entry.TargetLanguage, StringComparison.OrdinalIgnoreCase));
        if (match is null) return;
        entries.Remove(match);
        try
        {
            TranslationMemoryStore.Save(entries);
            RefreshSaved();
            ShowMessage("已删除这条本地记忆。", false);
        }
        catch (Exception ex) { ShowMessage("删除失败：" + ex.Message, true); }
    }

    private void OpenMemoryFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TranslationMemoryStore.FilePath)!);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Path.GetDirectoryName(TranslationMemoryStore.FilePath) + "\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) { ShowMessage("无法打开记忆文件夹：" + ex.Message, true); }
    }

    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        var entries = TranslationMemoryStore.Load();
        if (entries.Count == 0)
        {
            ShowMessage("还没有已生效记忆可导出。", false);
            return;
        }
        var s = AppServices.Settings.Subtitle;
        var dialog = new SaveFileDialog
        {
            Title = "导出语译翻译记忆",
            Filter = "语译翻译记忆 (*.json)|*.json|所有文件 (*.*)|*.*",
            FileName = $"语译翻译记忆-{s.SourceLanguage}-{s.TargetLanguage}.json",
            DefaultExt = ".json",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, TranslationMemoryStore.ExportJson(entries), new UTF8Encoding(false));
            ShowMessage($"已导出 {entries.Count} 条记忆到：{dialog.FileName}。文件不含 API Key、设置或日志。", false);
        }
        catch (Exception ex) { ShowMessage("导出失败：" + ex.Message, true); }
    }

    private void ExportMarkdown_Click(object sender, RoutedEventArgs e)
    {
        var entries = TranslationMemoryStore.Load();
        if (entries.Count == 0)
        {
            ShowMessage("还没有已生效记忆可导出。", false);
            return;
        }
        var s = AppServices.Settings.Subtitle;
        var dialog = new SaveFileDialog
        {
            Title = "导出语译翻译记忆纪要",
            Filter = "Markdown 文档 (*.md)|*.md|所有文件 (*.*)|*.*",
            FileName = $"语译翻译记忆-{s.SourceLanguage}-{s.TargetLanguage}.md",
            DefaultExt = ".md",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 语译本地翻译记忆");
            sb.AppendLine();
            sb.AppendLine("以下内容是用户确认并接受的整句翻译记忆，用于相同原文的整句复用。");
            foreach (var group in entries.GroupBy(x => $"{x.SourceLanguage} → {x.TargetLanguage}"))
            {
                sb.AppendLine();
                sb.AppendLine($"## {group.Key}");
                sb.AppendLine();
                foreach (var entry in group)
                {
                    var source = entry.Source.Replace("\r", " ").Replace("\n", " ");
                    var translation = entry.Translation.Replace("\r", " ").Replace("\n", " ");
                    var type = entry.Type == RememberedTypes.Correction ? "手动纠错" : entry.Type == RememberedTypes.Term ? "术语" : "常用记忆";
                    sb.AppendLine($"- [{type}] {source} → {translation}");
                }
            }
            File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(false));
            ShowMessage($"已导出 {entries.Count} 条记忆到：{dialog.FileName}。", false);
        }
        catch (Exception ex) { ShowMessage("导出失败：" + ex.Message, true); }
    }

    private void ImportMemory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入语译翻译记忆",
            Filter = "语译翻译记忆 (*.json)|*.json|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;
        List<TranslationMemoryEntry> imported;
        try { imported = TranslationMemoryStore.ParseJson(File.ReadAllText(dialog.FileName)); }
        catch (Exception ex)
        {
            ShowMessage("导入失败：" + ex.Message, true);
            return;
        }
        if (imported.Count == 0)
        {
            ShowMessage("文件里没有可导入的有效翻译记忆。", false);
            return;
        }

        var local = TranslationMemoryStore.Load().ToList();
        var conflicts = new List<(TranslationMemoryEntry Incoming, TranslationMemoryEntry Existing)>();
        foreach (var incoming in imported)
        {
            var existing = local.FirstOrDefault(x =>
                string.Equals(RememberedTypes.Normalize(x.Type), RememberedTypes.Normalize(incoming.Type), StringComparison.Ordinal) &&
                string.Equals(TranslationMemoryStore.NormalizeSource(x.Source), TranslationMemoryStore.NormalizeSource(incoming.Source), StringComparison.Ordinal) &&
                string.Equals(x.SourceLanguage, incoming.SourceLanguage, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.TargetLanguage, incoming.TargetLanguage, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && !string.Equals(existing.Translation, incoming.Translation, StringComparison.Ordinal))
                conflicts.Add((incoming, existing));
        }

        var overwrite = false;
        if (conflicts.Count > 0)
        {
            var answer = MessageBox.Show(
                $"文件有 {imported.Count} 条记忆，其中 {conflicts.Count} 条与本地译文不同。\n\n“是”：用文件里的译文覆盖本地；\n“否”：保留本地译文，只导入新增的条目；\n“取消”：什么都不改。",
                "导入本地翻译记忆", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            overwrite = answer == MessageBoxResult.Yes;
        }
        else
        {
            var answer = MessageBox.Show($"将导入 {imported.Count} 条记忆，是否继续？", "导入本地翻译记忆",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
        }

        var added = 0;
        var updated = 0;
        var skipped = 0;
        foreach (var incoming in imported)
        {
            var existing = local.FirstOrDefault(x =>
                string.Equals(RememberedTypes.Normalize(x.Type), RememberedTypes.Normalize(incoming.Type), StringComparison.Ordinal) &&
                string.Equals(TranslationMemoryStore.NormalizeSource(x.Source), TranslationMemoryStore.NormalizeSource(incoming.Source), StringComparison.Ordinal) &&
                string.Equals(x.SourceLanguage, incoming.SourceLanguage, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.TargetLanguage, incoming.TargetLanguage, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                local.Add(incoming);
                added++;
            }
            else if (string.Equals(existing.Translation, incoming.Translation, StringComparison.Ordinal))
            {
                skipped++;
            }
            else if (overwrite)
            {
                existing.Translation = incoming.Translation;
                updated++;
            }
            else
            {
                skipped++;
            }
        }
        try
        {
            TranslationMemoryStore.Save(local);
            RefreshSaved();
            ShowMessage($"导入完成：新增 {added} 条，更新 {updated} 条，跳过 {skipped} 条。", false);
        }
        catch (Exception ex) { ShowMessage("保存导入的记忆失败：" + ex.Message, true); }
    }

    private void ShowMessage(string message, bool error)
    {
        MemoryMessage.Text = message;
        MemoryMessage.Foreground = (Brush)FindResource(error ? "DangerBrush" : "TextSecondaryBrush");
    }
}

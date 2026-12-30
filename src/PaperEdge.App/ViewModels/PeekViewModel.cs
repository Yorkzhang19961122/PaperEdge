using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Threading;
using PaperEdge.App.Infrastructure;
using PaperEdge.Core;

namespace PaperEdge.App.ViewModels;

/// <summary>Small hover preview: the five most urgent open tasks with direct complete toggles.</summary>
public sealed class PeekViewModel : ObservableObject
{
    private const int MaxPreviewItems = 5;
    private readonly TodoStore _store;
    private readonly Func<DateTimeOffset> _clock;
    private int _total;
    private int _overdueCount;
    private int _todayCount;
    private string _summaryText = "";
    private string _footerText = "";
    private readonly DispatcherTimer _noticeTimer;

    public PeekViewModel(TodoStore store, Func<DateTimeOffset> clock)
    {
        _store = store;
        _clock = clock;
        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            UpdateFooterText();
        };
        _store.Changed += (_, _) => Refresh();
        Refresh();
    }

    public ObservableCollection<TaskItemVm> Items { get; } = new();

    public int Total
    {
        get => _total;
        private set
        {
            if (SetProperty(ref _total, value)) OnPropertyChanged(nameof(HasItems));
        }
    }

    public bool HasItems => _total > 0;

    public string SummaryText
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
    }

    public string FooterText
    {
        get => _footerText;
        private set => SetProperty(ref _footerText, value);
    }

    public void Refresh()
    {
        var now = _clock();
        var projectLookup = _store.Projects.ToDictionary(p => p.Id, p => p);
        var all = TaskRules.BuildOpenSections(_store.Tasks, null, SortMode.Smart, now)
            .SelectMany(section => section.Tasks)
            .ToList();
        var counts = TaskRules.CountCapsule(_store.Tasks, now);

        Items.Clear();
        foreach (var task in all.Take(MaxPreviewItems))
        {
            projectLookup.TryGetValue(task.ProjectId ?? "", out var project);
            var vm = new TaskItemVm(task, project, now, allowSubtaskExpansion: false);
            vm.ToggleCompletedRequested = item =>
            {
                var current = _store.FindTask(item.Id);
                if (current is null) return false;
                var accepted = _store.SetCompleted(item.Id, item.IsCompleted);
                if (!accepted && item.IsCompleted) ShowCompletionBlockedNotice(current);
                return accepted;
            };
            Items.Add(vm);
        }

        Total = all.Count;
        _overdueCount = counts.Overdue;
        _todayCount = counts.Today;
        SummaryText = BuildSummary();
        UpdateFooterText();
    }

    public void ToggleTask(string taskId)
    {
        var task = _store.FindTask(taskId);
        if (task is null) return;
        var target = !task.IsCompleted;
        var accepted = _store.SetCompleted(taskId, target);
        if (!accepted && target) ShowCompletionBlockedNotice(task);
    }

    private void ShowCompletionBlockedNotice(TodoItem task)
    {
        var remaining = task.Subtasks.Count(s => !s.IsDone);
        if (remaining == 0) return;
        FooterText = $"还有 {remaining} 个子任务未完成，请先完成子任务";
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private void UpdateFooterText()
        => FooterText = _total == 0 ? "点击记录第一条" : _total <= MaxPreviewItems ? "点击查看全部" : $"还有 {_total - MaxPreviewItems} 项 · 点击查看全部";

    private string BuildSummary()
    {
        if (_total == 0) return "轻装上路";
        var parts = "";
        if (_overdueCount > 0) parts += $"逾期 {_overdueCount}";
        if (_todayCount > 0)
        {
            if (parts.Length > 0) parts += " · ";
            parts += $"今天 {_todayCount}";
        }
        return parts.Length > 0 ? parts : $"共 {_total} 项待办";
    }
}

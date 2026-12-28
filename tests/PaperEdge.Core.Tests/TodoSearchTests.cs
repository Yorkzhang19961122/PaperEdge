using PaperEdge.Core;
using Xunit;

namespace PaperEdge.Core.Tests;

public class TodoSearchTests
{
    private static readonly DateTimeOffset Now = TestTime.Now;
    private static readonly DateOnly Today = new(2026, 12, 21);

    private static Dictionary<string, string> Projects(params (string Id, string Name)[] items)
        => items.ToDictionary(i => i.Id, i => i.Name);

    private static TodoItem WithSubtask(TodoItem task, string title, bool done = false)
    {
        task.Subtasks.Add(new Subtask { Title = title, IsDone = done });
        return task;
    }

    [Fact]
    public void Search_MatchesTitleNotesProjectAndSubtask()
    {
        var byTitle = TestTime.Task("修复支付回调超时");
        var byNotes = TestTime.Task("联调");
        byNotes.Notes = "等张三确认 接口返回 500";
        var bySubtask = WithSubtask(TestTime.Task("发版准备"), "更新发布说明");
        var byProject = TestTime.Task("整理压测脚本", projectId: "p1");
        var unrelated = TestTime.Task("买咖啡");
        var tasks = new[] { byTitle, byNotes, bySubtask, byProject, unrelated };
        var projects = Projects(("p1", "星火计划"));

        Assert.Contains(byTitle, TodoSearch.Search(tasks, projects, "支付", Now).Open);
        Assert.Contains(byNotes, TodoSearch.Search(tasks, projects, "张三", Now).Open);
        Assert.Contains(byNotes, TodoSearch.Search(tasks, projects, "500", Now).Open);
        Assert.Contains(bySubtask, TodoSearch.Search(tasks, projects, "发布说明", Now).Open);
        Assert.Contains(byProject, TodoSearch.Search(tasks, projects, "星火", Now).Open);
        Assert.Empty(TodoSearch.Search(tasks, projects, "不存在", Now).Open);
    }

    [Fact]
    public void Search_RequiresAllWhitespaceSeparatedTerms()
    {
        var task = TestTime.Task("修复支付回调超时", projectId: "p1");
        task.Notes = "等张三确认";
        var tasks = new[] { task };
        var projects = Projects(("p1", "星火计划"));

        Assert.Single(TodoSearch.Search(tasks, projects, "支付 张三", Now).Open);
        Assert.Single(TodoSearch.Search(tasks, projects, "星火 支付", Now).Open);
        Assert.Empty(TodoSearch.Search(tasks, projects, "支付 不存在", Now).Open);
    }

    [Fact]
    public void Search_IsCaseInsensitiveForLatinText()
    {
        var task = TestTime.Task("Fix JPEG encoder");
        var results = TodoSearch.Search(new[] { task }, Projects(), "jpeg", Now);
        Assert.Single(results.Open);
    }

    [Fact]
    public void Search_BlankQuery_ReturnsEmpty()
    {
        var tasks = new[] { TestTime.Task("a") };
        Assert.Equal(0, TodoSearch.Search(tasks, Projects(), "   ", Now).Total);
        Assert.Equal(0, TodoSearch.Search(tasks, Projects(), null, Now).Total);
    }

    [Fact]
    public void Search_ReturnsOpenInSmartOrderAndCompletedByCompletionTime()
    {
        var openLater = TestTime.Task("支付 之后", Priority.P0, dueDate: Today.AddDays(1));
        var openToday = TestTime.Task("支付 今天 P2", Priority.P2, dueDate: Today);
        var openOverdue = TestTime.Task("支付 逾期 P3", Priority.P3, dueDate: Today.AddDays(-1));
        var completedOld = TestTime.Task("支付 已完成旧", completed: true, completedAt: Now.AddDays(-1));
        var completedRecent = TestTime.Task("支付 已完成新", completed: true, completedAt: Now.AddMinutes(-1));
        var tasks = new[] { openLater, openToday, openOverdue, completedOld, completedRecent };

        var results = TodoSearch.Search(tasks, Projects(), "支付", Now);

        Assert.Equal(new[] { openOverdue.Title, openToday.Title, openLater.Title }, results.Open.Select(t => t.Title));
        Assert.Equal(new[] { completedRecent.Title, completedOld.Title }, results.Completed.Select(t => t.Title));
        Assert.Equal(5, results.Total);
    }

    [Fact]
    public void Matches_WorksWithEmptyProjectName()
    {
        var task = TestTime.Task("写周报");
        Assert.True(TodoSearch.Matches(task, null, new[] { "周报" }));
        Assert.False(TodoSearch.Matches(task, null, Array.Empty<string>()));
    }
}

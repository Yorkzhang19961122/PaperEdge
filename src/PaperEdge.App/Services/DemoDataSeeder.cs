using System;
using PaperEdge.Core;

namespace PaperEdge.App.Services;

/// <summary>Seeds a realistic small work queue for UI smoke tests (`--seed-demo`).</summary>
public static class DemoDataSeeder
{
    public static void Seed(TodoStore store, DateTimeOffset? clockNow = null)
    {
        if (store.Tasks.Count > 0) return;

        var now = clockNow ?? DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(now.DateTime);

        var pay = store.GetOrCreateProject("支付重构").Id;
        var spark = store.GetOrCreateProject("星火计划").Id;
        var team = store.GetOrCreateProject("团队事务").Id;

        store.AddTask(new TaskDraft
        {
            Title = "修复导出报表偶发超时",
            Notes = "数据量超过 50 万行时导出接口 30s 超时，先看查询计划与索引。",
            Priority = Priority.P1,
            DueDate = today.AddDays(-1),
            ReminderMinutesBefore = null,
            ProjectId = pay,
        });

        store.AddTask(new TaskDraft
        {
            Title = "确认灰度发布窗口",
            Notes = "和运维确认周四凌晨的变更单。",
            Priority = Priority.P0,
            DueDate = today.AddDays(-1),
            DueTime = new TimeOnly(18, 0),
            ReminderMinutesBefore = null,
            ProjectId = spark,
        });

        store.AddTask(new TaskDraft
        {
            Title = "评审支付回调重试方案",
            Notes = "重点看幂等键设计和失败补偿队列。",
            Priority = Priority.P0,
            DueDate = today,
            DueTime = new TimeOnly(14, 30),
            ReminderMinutesBefore = 30,
            ProjectId = spark,
            Subtasks =
            {
                new Subtask { Title = "整理现有重试逻辑", IsDone = true },
                new Subtask { Title = "补充幂等键冲突用例", IsDone = true },
                new Subtask { Title = "和测试确认补偿脚本", IsDone = false },
                new Subtask { Title = "输出评审结论", IsDone = false },
            },
        });

        store.AddTask(new TaskDraft
        {
            Title = "同步测试环境进度",
            Priority = Priority.P2,
            DueDate = today,
            DueTime = new TimeOnly(17, 0),
            ReminderMinutesBefore = 0,
            ProjectId = team,
        });

        store.AddTask(new TaskDraft
        {
            Title = "梳理 Q1 招聘需求",
            Notes = "和两个组长过一遍 HC 与岗位画像。",
            DueDate = today,
            ProjectId = team,
        });

        store.AddTask(new TaskDraft
        {
            Title = "整理本周风险与阻塞项",
            Priority = Priority.P1,
            IsStarred = true,
            ProjectId = team,
        });

        store.AddTask(new TaskDraft
        {
            Title = "优化本地构建脚本",
            Notes = "把前端资源构建从全量改成增量。",
            Priority = Priority.P3,
            ProjectId = spark,
        });

        store.AddTask(new TaskDraft
        {
            Title = "读完《持续交付》第 6 章",
        });

        store.AddTask(new TaskDraft
        {
            Title = "准备月度项目复盘",
            Priority = Priority.P1,
            DueDate = today.AddDays(3),
            ReminderMinutesBefore = 0,
            ProjectId = team,
        });

        store.AddTask(new TaskDraft
        {
            Title = "确认供应商报价",
            Priority = Priority.P2,
            DueDate = today.AddDays(5),
            ReminderMinutesBefore = 0,
            ProjectId = pay,
        });

        var loginTask = store.AddTask(new TaskDraft
        {
            Title = "完成登录超时排查",
            Priority = Priority.P1,
            ProjectId = pay,
        });
        store.SetCompleted(loginTask.Id, true);

        var minutesTask = store.AddTask(new TaskDraft
        {
            Title = "整理周会纪要",
            ProjectId = team,
        });
        store.SetCompleted(minutesTask.Id, true);

        var releaseNotes = store.AddTask(new TaskDraft
        {
            Title = "更新发布说明",
            ProjectId = spark,
        });
        store.SetCompleted(releaseNotes.Id, true);
    }
}

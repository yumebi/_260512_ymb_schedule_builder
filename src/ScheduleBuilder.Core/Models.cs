using System.Text.Json.Serialization;

namespace ScheduleBuilder.Core;

/// <summary>担当。</summary>
public sealed class Assignee
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Color { get; set; } = "#888888";
}

/// <summary>グループ(フェーズ)。</summary>
public sealed class Group
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Collapsed { get; set; }
}

/// <summary>祝日・休暇。</summary>
public sealed class Holiday
{
    public string Date { get; set; } = "";
    public string Label { get; set; } = "";
}

/// <summary>マイルストーン。</summary>
public sealed class Milestone
{
    public string Date { get; set; } = "";
    public string Label { get; set; } = "";
}

/// <summary>工程。日付は "yyyy-MM-dd" の文字列で持つ(Electron 版のファイルと同じ形式)。</summary>
public sealed class TaskItem
{
    public string Name { get; set; } = "";
    public string? AssigneeId { get; set; }
    public int Days { get; set; } = 1;
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
    public string? Color { get; set; }
    public int Progress { get; set; }
    public string? PredecessorId { get; set; }
    public string? GroupId { get; set; }

    [JsonPropertyName("_uid")]
    public string? Uid { get; set; }
}

/// <summary>テンプレートの中の工程(日付と前工程は持たない)。</summary>
public sealed class TemplateTask
{
    public string Name { get; set; } = "";
    public string? AssigneeId { get; set; }
    public int Days { get; set; } = 1;
    public string? Color { get; set; }
    public int Progress { get; set; }
    public string? GroupId { get; set; }
}

/// <summary>テンプレート(よく使う工程の並び)。</summary>
public sealed class Template
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<TemplateTask> Tasks { get; set; } = new();
    public List<Group> Groups { get; set; } = new();
}

/// <summary>プロジェクト(1つのスケジュール)。</summary>
public sealed class ProjectData
{
    public string ProjectName { get; set; } = "";
    public string StartDate { get; set; } = "";
    public string TargetDate { get; set; } = "";
    public string Note { get; set; } = "";
    public List<Holiday> Holidays { get; set; } = new();
    public List<Assignee> Assignees { get; set; } = new();
    public List<TaskItem> Tasks { get; set; } = new();
    public List<Milestone> Milestones { get; set; } = new();
    public List<Group> Groups { get; set; } = new();
}

/// <summary>画面の好み(プロジェクトではなく、この画面ごとの設定)。</summary>
public sealed class UiSettings
{
    public string Theme { get; set; } = "light";
    public bool ShowMoveButtons { get; set; }
}

/// <summary>ウインドウの位置・大きさ(Electron 版の windowState.json と同じ形式)。</summary>
public sealed class WindowState
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool IsMaximized { get; set; }
}

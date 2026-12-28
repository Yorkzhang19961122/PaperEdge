using System;
using System.Collections.Generic;
using System.Linq;
using PaperEdge.App.Infrastructure;
using PaperEdge.Core;

namespace PaperEdge.App.ViewModels;

/// <summary>
/// Project filter chips: at most two rows are shown by default. Projects with the most open
/// todos come first; an arrow chip at the end expands the full list, and flips to a collapse
/// chip afterwards. The currently selected project always remains visible while collapsed.
/// </summary>
public sealed partial class PanelViewModel
{
    private const double DefaultProjectChipWidth = 400;
    private const double ProjectChipExtraWidth = 40;   // border + padding + dot + margins + safety
    private const double OverflowChipWidth = 40;

    private List<ProjectChipVm> _allProjectChips = new();
    private double _projectChipAvailableWidth = DefaultProjectChipWidth;
    private bool _hasProjectChipOverflow;
    private bool _isProjectChipsExpanded;

    public bool HasProjectChipOverflow
    {
        get => _hasProjectChipOverflow;
        private set => SetProperty(ref _hasProjectChipOverflow, value);
    }

    public bool IsProjectChipsExpanded
    {
        get => _isProjectChipsExpanded;
        private set => SetProperty(ref _isProjectChipsExpanded, value);
    }

    /// <summary>Called by the panel view so the chip budget follows the actual strip width.</summary>
    public void UpdateProjectChipLayoutWidth(double width)
    {
        if (double.IsNaN(width) || width <= 0) return;
        width = Math.Max(120, width);
        if (Math.Abs(width - _projectChipAvailableWidth) < 0.5) return;
        _projectChipAvailableWidth = width;
        UpdateProjectChipDisplay();
    }

    public void ToggleProjectChipsExpanded()
    {
        if (!HasProjectChipOverflow) return;
        IsProjectChipsExpanded = !IsProjectChipsExpanded;
        UpdateProjectChipDisplay();
    }

    private void RebuildProjectChips()
    {
        _allProjectChips = new List<ProjectChipVm>
        {
            new(null, "全部", true, _selectedProjectId is null, UiBrushes.Resource("TextMuted")),
        };

        var ordered = _store.Projects
            .Select((project, index) => new
            {
                Project = project,
                Index = index,
                OpenCount = _store.Tasks.Count(t => !t.IsCompleted && t.ProjectId == project.Id),
            })
            .OrderByDescending(x => x.OpenCount)
            .ThenBy(x => x.Index)
            .Select(x => x.Project);

        foreach (var project in ordered)
        {
            _allProjectChips.Add(new ProjectChipVm(
                project.Id,
                project.Name,
                isAll: false,
                isSelected: _selectedProjectId == project.Id,
                UiBrushes.FromHex(project.Color)));
        }

        UpdateProjectChipDisplay();
    }

    private void UpdateProjectChipDisplay()
    {
        ProjectChips.Clear();
        if (_allProjectChips.Count == 0) return;

        if (FitsInTwoRows(_allProjectChips))
        {
            HasProjectChipOverflow = false;
            IsProjectChipsExpanded = false;
            foreach (var chip in _allProjectChips) ProjectChips.Add(chip);
            return;
        }

        HasProjectChipOverflow = true;
        if (IsProjectChipsExpanded)
        {
            foreach (var chip in _allProjectChips) ProjectChips.Add(chip);
            ProjectChips.Add(CreateOverflowChip(expanded: true));
            return;
        }

        var arrow = CreateOverflowChip(expanded: false);
        for (var visibleCount = _allProjectChips.Count - 1; visibleCount >= 1; visibleCount--)
        {
            var visible = BuildCollapsedProjectChips(visibleCount);
            var candidate = new List<ProjectChipVm>(visible.Count + 1);
            candidate.AddRange(visible);
            candidate.Add(arrow);
            if (!FitsInTwoRows(candidate)) continue;

            foreach (var chip in visible) ProjectChips.Add(chip);
            ProjectChips.Add(arrow);
            return;
        }

        // Extremely narrow strips: keep "全部" and the arrow if they fit.
        ProjectChips.Add(_allProjectChips[0]);
        if (FitsInTwoRows(new[] { _allProjectChips[0], arrow })) ProjectChips.Add(arrow);
    }

    private List<ProjectChipVm> BuildCollapsedProjectChips(int visibleCount)
    {
        var visible = _allProjectChips.Take(visibleCount).ToList();
        if (_selectedProjectId is null || visibleCount < 2 ||
            visible.Any(c => string.Equals(c.Id, _selectedProjectId, StringComparison.Ordinal)))
        {
            return visible;
        }

        var selected = _allProjectChips.FirstOrDefault(c => string.Equals(c.Id, _selectedProjectId, StringComparison.Ordinal));
        if (selected is not null) visible[visible.Count - 1] = selected;
        return visible;
    }

    private ProjectChipVm CreateOverflowChip(bool expanded)
        => new(
            null,
            expanded ? "收起" : "展开全部",
            isAll: false,
            isSelected: false,
            UiBrushes.Resource("TextMuted"),
            isOverflow: true,
            isOverflowExpanded: expanded);

    private bool FitsInTwoRows(IReadOnlyList<ProjectChipVm> chips)
    {
        if (chips.Count == 0) return true;
        var rows = 1;
        double rowWidth = 0;
        foreach (var chip in chips)
        {
            var width = ProjectChipWidth(chip);
            if (rowWidth > 0 && rowWidth + width > _projectChipAvailableWidth + 0.5)
            {
                rows++;
                rowWidth = 0;
                if (rows > 2) return false;
            }
            rowWidth += width;
        }
        return rows <= 2;
    }

    private static double ProjectChipWidth(ProjectChipVm chip)
        => chip.IsOverflow
            ? OverflowChipWidth
            : ProjectChipExtraWidth + UiTextMeasure.TextWidth(chip.Name, 11.5);
}

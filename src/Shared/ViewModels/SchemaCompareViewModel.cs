#if !SSMS
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using DacFXToolLib.Common;
using DiffPlex;
using DiffPlex.DiffBuilder;

namespace SqlProjectsPowerTools;

internal sealed class SchemaCompareViewModel : INotifyPropertyChanged
{
    private readonly SideBySideDiffBuilder diffBuilder = new(new Differ());
    private string sourceDisplay = string.Empty;
    private string targetDisplay = string.Empty;
    private string status = "Run a Visual Schema Compare to see results.";
    private string deploymentScript = string.Empty;
    private bool isBusy;
    private bool hasProjectPreview;
    private bool canApplyProject;
    private SchemaDifferenceModel selectedDifference;

    public SchemaCompareViewModel()
    {
        ProjectFiles = new ObservableCollection<ProjectUpdateFile>();
        Differences = new ObservableCollection<SchemaDifferenceModel>();
        SourceDiffLines = new ObservableCollection<DiffLineViewModel>();
        TargetDiffLines = new ObservableCollection<DiffLineViewModel>();
    }

    public ObservableCollection<SchemaDifferenceModel> Differences { get; }

    public ObservableCollection<ProjectUpdateFile> ProjectFiles { get; }

    public ObservableCollection<DiffLineViewModel> SourceDiffLines { get; }

    public ObservableCollection<DiffLineViewModel> TargetDiffLines { get; }

    public bool HasProjectPreview => hasProjectPreview;

    public bool CanApplyProject => canApplyProject && !isBusy;

    public string SourceDisplay
    {
        get => sourceDisplay;
        private set
        {
            sourceDisplay = value;
            OnPropertyChanged();
        }
    }

    public string TargetDisplay
    {
        get => targetDisplay;
        private set
        {
            targetDisplay = value;
            OnPropertyChanged();
        }
    }

    public string Status
    {
        get => status;
        set
        {
            status = value;
            OnPropertyChanged();
        }
    }

    public string DeploymentScript
    {
        get => deploymentScript;
        private set
        {
            deploymentScript = value;
            OnPropertyChanged();
        }
    }

    public bool IsBusy
    {
        get => isBusy;
        set
        {
            isBusy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanApplyProject));
        }
    }

    public SchemaDifferenceModel SelectedDifference
    {
        get => selectedDifference;
        set
        {
            selectedDifference = value;
            OnPropertyChanged();
            UpdateDiffView();
        }
    }

    public void LoadResult(VisualCompareResult result, string projectName, string targetName)
    {
        ClearProjectPreview();
        SourceDisplay = projectName;
        TargetDisplay = targetName;

        Differences.Clear();
        SourceDiffLines.Clear();
        TargetDiffLines.Clear();
        SelectedDifference = null;

        var diffs = result?.Differences ?? new List<SchemaDifferenceModel>();
        foreach (var diff in diffs)
        {
            Differences.Add(diff);
        }

        DeploymentScript = result?.DeploymentScript ?? string.Empty;

        Status = diffs.Count == 0
            ? "No differences found."
            : $"{diffs.Count} difference(s) found.";
    }

    public void LoadProjectPreview(ProjectUpdatePreview preview, string sourceName, string targetName)
    {
        LoadResult(new VisualCompareResult
        {
            Differences = preview.Differences,
            DeploymentScript = "-- Project updates use the Project Files preview, not a deployment script.",
        }, sourceName, targetName);
        foreach (var file in preview.Files)
        {
            ProjectFiles.Add(file);
        }

        hasProjectPreview = true;
        canApplyProject = preview.Files.Count > 0 && preview.Differences.Count > 0;
        OnPropertyChanged(nameof(HasProjectPreview));
        OnPropertyChanged(nameof(CanApplyProject));
    }

    public void ClearProjectPreview()
    {
        hasProjectPreview = false;
        canApplyProject = false;
        ProjectFiles.Clear();
        OnPropertyChanged(nameof(HasProjectPreview));
        OnPropertyChanged(nameof(CanApplyProject));
    }

    public void InvalidateApply()
    {
        canApplyProject = false;
        OnPropertyChanged(nameof(CanApplyProject));
    }

    private void UpdateDiffView()
    {
        SourceDiffLines.Clear();
        TargetDiffLines.Clear();

        if (selectedDifference == null)
        {
            return;
        }

        var sourceText = selectedDifference.SourceScript ?? string.Empty;
        var targetText = selectedDifference.TargetScript ?? string.Empty;

        var diffResult = diffBuilder.BuildDiffModel(sourceText, targetText);

        foreach (var line in diffResult.OldText.Lines)
        {
            SourceDiffLines.Add(new DiffLineViewModel(line));
        }

        foreach (var line in diffResult.NewText.Lines)
        {
            TargetDiffLines.Add(new DiffLineViewModel(line));
        }
    }

    public event PropertyChangedEventHandler PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string propertyName = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
#endif
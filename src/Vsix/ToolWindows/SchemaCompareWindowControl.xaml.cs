using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using DacFXToolLib.Common;

namespace SqlProjectsPowerTools;

public partial class SchemaCompareWindowControl : UserControl
{
    private string previewPath;
    private Func<Task> applyProject;

    public SchemaCompareWindowControl()
    {
        InitializeComponent();
        DataContext = new SchemaCompareViewModel();
        Unloaded += OnUnloaded;
    }

    public void SetResult(VisualCompareResult result, string projectName, string targetName)
    {
        if (DataContext is SchemaCompareViewModel vm)
        {
            vm.LoadResult(result, projectName, targetName);
        }
    }

    internal void SetProjectPreview(ProjectUpdatePreview preview, string path, string sourceName, string targetName, Func<Task> apply)
    {
        previewPath = path;
        applyProject = apply;
        if (DataContext is SchemaCompareViewModel vm)
        {
            vm.LoadProjectPreview(preview, sourceName, targetName);
        }
    }

    internal void ClearProjectPreview()
    {
        InvalidateProjectPreview();
        if (DataContext is SchemaCompareViewModel vm)
        {
            vm.ClearProjectPreview();
        }
    }

    internal void InvalidateProjectPreview()
    {
        applyProject = null;
        if (DataContext is SchemaCompareViewModel vm)
        {
            vm.InvalidateApply();
        }

        if (!string.IsNullOrEmpty(previewPath))
        {
            File.Delete(previewPath);
            previewPath = null;
        }
    }

    private async void ApplyProject_Click(object sender, RoutedEventArgs e)
    {
        if (applyProject != null)
        {
            await applyProject();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        try
        {
            ClearProjectPreview();
        }
        catch (IOException exception)
        {
            VSHelper.ShowError($"Unable to remove the project preview: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            VSHelper.ShowError($"Unable to remove the project preview: {exception.Message}");
        }
    }

    private void CopyDeploymentScript_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is SchemaCompareViewModel vm && !string.IsNullOrEmpty(vm.DeploymentScript))
        {
            Clipboard.SetText(vm.DeploymentScript);
        }
    }
}

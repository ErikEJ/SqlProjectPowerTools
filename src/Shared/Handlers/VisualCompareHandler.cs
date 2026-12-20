#if !SSMS
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DacFXToolLib.Common;
using DacFXToolLib.Dab;

namespace SqlProjectsPowerTools;

internal static class VisualCompareHandler
{
    public static async Task RunAsync(Project project)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

        try
        {
            if (await VSHelper.IsDebugModeAsync())
            {
                VSHelper.ShowError("Cannot run schema compare while debugging");
                return;
            }

            var options = new DataApiBuilderOptions();

            var (databaseModel, databaseIsSource) = await ChooseDataBaseConnectionAsync(options);

            if (databaseModel == null)
            {
                return;
            }

            var dbInfo = await GetDatabaseInfoAsync(options);

            if (dbInfo == null)
            {
                return;
            }

            if (databaseIsSource && project.IsMsBuildSdkSqlDatabaseProject())
            {
                try
                {
                    await RunProjectPreviewAsync(project, dbInfo.ConnectionString);
                    return;
                }
                catch (UnsupportedSqlProjectException)
                {
                }
            }

            var dacOptions = new DataApiBuilderOptions
            {
                Dacpac = project.FullPath,
                ConnectionString = dbInfo.ConnectionString,
                DatabaseType = DatabaseType.SQLServerDacpac,
            };

            var dacpacInfo = await HandlerHelper.GetDatabaseInfoAsync(dacOptions);

            if (dacpacInfo == null)
            {
                return;
            }

            var pane = await SchemaCompareToolWindow.ShowAsync();
            var control = pane?.Content as SchemaCompareWindowControl;
            if (control?.DataContext is SchemaCompareViewModel existing && existing.IsBusy)
            {
                throw new InvalidOperationException("A schema comparison or project update is already running.");
            }

            control?.ClearProjectPreview();
            if (control?.DataContext is SchemaCompareViewModel vm)
            {
                vm.IsBusy = true;
                vm.Status = "Comparing database schemas...";
            }

            await VS.StatusBar.ShowMessageAsync("Comparing database schemas...");

            string jsonResultPath = null;

            try
            {
                jsonResultPath = await RunVisualCompareAsync(databaseIsSource, dacOptions.Dacpac, dbInfo.ConnectionString);

                if (!string.IsNullOrEmpty(jsonResultPath))
                {
                    var result = await Task.Run(() => ResultDeserializer.BuildVisualCompareResult(jsonResultPath));

                    var databaseName = GetDatabaseName(dbInfo.ConnectionString);
                    var projectName = project.Name;

                    string sourceName;
                    string targetName;

                    if (databaseIsSource)
                    {
                        sourceName = databaseName;
                        targetName = projectName;
                    }
                    else
                    {
                        sourceName = projectName;
                        targetName = databaseName;
                    }

                    control?.SetResult(result, sourceName, targetName);

                    TryDeleteFile(jsonResultPath);
                }
            }
            finally
            {
                if (control?.DataContext is SchemaCompareViewModel vmDone)
                {
                    vmDone.IsBusy = false;
                }
            }
        }
        catch (AggregateException ae)
        {
            foreach (var innerException in ae.Flatten().InnerExceptions)
            {
                await VS.MessageBox.ShowErrorAsync("SQL Database Project Power Tools", innerException.Message);
            }
        }
        catch (Exception exception)
        {
            await VS.MessageBox.ShowErrorAsync("SQL Database Project Power Tools", exception.Message);
        }
        finally
        {
            await VS.StatusBar.ClearAsync();
        }
    }

    private static async Task RunProjectPreviewAsync(Project project, string connectionString)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (!await SaveProjectDocumentsAsync(project))
        {
            return;
        }

        var (configuration, platform) = GetActiveProjectConfiguration(project);

        var pane = await SchemaCompareToolWindow.ShowAsync();
        var control = pane?.Content as SchemaCompareWindowControl
            ?? throw new InvalidOperationException("Unable to open the schema comparison window.");
        var vm = control.DataContext as SchemaCompareViewModel
            ?? throw new InvalidOperationException("Unable to initialize the schema comparison window.");
        if (vm.IsBusy)
        {
            throw new InvalidOperationException("A schema comparison or project update is already running.");
        }

        control.ClearProjectPreview();
        vm.IsBusy = true;
        vm.Status = "Comparing database to project sources...";
        var unloaded = false;
        System.Windows.RoutedEventHandler onUnloaded = (_, _) => unloaded = true;
        control.Unloaded += onUnloaded;
        string previewPath = null;
        try
        {
            var launcher = new ProcessLauncher();
            previewPath = await launcher.GetProjectUpdatePreviewAsync(project.FullPath, configuration, platform, connectionString);
            var preview = await Task.Run(() => ResultDeserializer.BuildProjectUpdatePreview(previewPath));
            if (unloaded)
            {
                return;
            }

            var capturedPath = previewPath;
            control.SetProjectPreview(preview, capturedPath, GetDatabaseName(connectionString), project.Name,
                () => ApplyProjectUpdateAsync(project, preview, capturedPath, connectionString, control));
            previewPath = null;
        }
        finally
        {
            control.Unloaded -= onUnloaded;
            if (previewPath != null)
            {
                TryDeleteFile(previewPath);
            }

            vm.IsBusy = false;
        }
    }

    private static async Task ApplyProjectUpdateAsync(Project project, ProjectUpdatePreview preview, string previewPath, string connectionString, SchemaCompareWindowControl control)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var vm = (SchemaCompareViewModel)control.DataContext;
        if (vm.IsBusy || !vm.CanApplyProject)
        {
            return;
        }

        vm.IsBusy = true;
        var invalidate = false;
        string appliedBackup = null;
        try
        {
            if (!await VS.MessageBox.ShowConfirmAsync("Apply all changes to the project?",
                "All displayed additions, changes, and deletions will be applied. Local project changes can be overwritten or deleted. This is not a three-way merge. Continue?"))
            {
                return;
            }

            if (!project.IsLoaded || await VSHelper.IsDebugModeAsync())
            {
                throw new InvalidOperationException("The project must be loaded and Visual Studio must not be debugging.");
            }

            var (configuration, platform) = GetActiveProjectConfiguration(project);
            if (!string.Equals(configuration, preview.Configuration, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(platform, preview.Platform, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The active project configuration changed. Run the comparison again.");
            }

            var dialogFactory = await VS.GetServiceAsync<Microsoft.VisualStudio.Shell.Interop.SVsThreadedWaitDialogFactory, Microsoft.VisualStudio.Shell.Interop.IVsThreadedWaitDialogFactory>()
                ?? throw new InvalidOperationException("Unable to prevent editor changes during the project update.");
            Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(dialogFactory.CreateInstance(out var dialog));
            if (dialog == null)
            {
                throw new InvalidOperationException("Unable to prevent editor changes during the project update.");
            }

            if (!await SaveProjectDocumentsAsync(project))
            {
                return;
            }

            var (savedConfiguration, savedPlatform) = GetActiveProjectConfiguration(project);
            if (!string.Equals(savedConfiguration, preview.Configuration, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(savedPlatform, preview.Platform, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The active project configuration changed. Run the comparison again.");
            }

            invalidate = true;
            vm.InvalidateApply();
            vm.Status = "Verifying and applying project changes...";
            Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(dialog.StartWaitDialog(
                "SQL Database Project Power Tools", "Verifying and applying project changes...", null, null,
                "Updating project...", 0, false, true));
            string resultPath = null;
            ProjectUpdateResult result;
            try
            {
                var launcher = new ProcessLauncher();
                resultPath = await launcher.ApplyProjectUpdateAsync(previewPath, connectionString);
                result = await Task.Run(() => ResultDeserializer.BuildProjectUpdateResult(resultPath));
                appliedBackup = result.BackupDirectory;
            }
            finally
            {
                try
                {
                    var endResult = dialog.EndWaitDialog(out var _);
                    if (Microsoft.VisualStudio.ErrorHandler.Failed(endResult))
                    {
                        System.Diagnostics.Debug.WriteLine($"Unable to end the project update wait dialog: 0x{endResult:X8}");
                    }
                }
                catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.InvalidComObjectException)
                {
                    System.Diagnostics.Debug.WriteLine(exception);
                }

                if (resultPath != null)
                {
                    TryDeleteFile(resultPath);
                }
            }

            vm.Status = $"Project files updated. Backup: {result.BackupDirectory}";
            var built = await VS.Build.BuildProjectAsync(project, BuildAction.Rebuild);
            if (!built)
            {
                await VS.MessageBox.ShowErrorAsync("Project updated, but rebuild failed", $"The file changes were applied. Backup: {result.BackupDirectory}");
                vm.Status = $"Project updated; rebuild failed. Backup: {result.BackupDirectory}";
                return;
            }

            await VS.MessageBox.ShowAsync("Project updated", $"Project files were updated and rebuilt. Backup: {result.BackupDirectory}");
        }
        catch (Exception exception)
        {
            invalidate = true;
            vm.Status = "Project update did not complete. Check project files and backups.";
            var detail = appliedBackup == null
                ? "The update outcome may be incomplete; check project files and the backup folder."
                : $"Project files were updated. Backup: {appliedBackup}";
            await VS.MessageBox.ShowErrorAsync("Project update did not complete", detail + Environment.NewLine + exception.Message);
        }
        finally
        {
            vm.IsBusy = false;
            if (invalidate)
            {
                try
                {
                    control.InvalidateProjectPreview();
                }
                catch (IOException exception)
                {
                    await VS.MessageBox.ShowErrorAsync("Unable to remove the project preview", exception.Message);
                }
                catch (UnauthorizedAccessException exception)
                {
                    await VS.MessageBox.ShowErrorAsync("Unable to remove the project preview", exception.Message);
                }
            }
        }
    }

    private static (string Configuration, string Platform) GetActiveProjectConfiguration(Project project)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        project.GetItemInfo(out var hierarchy, out var itemId, out var _);
        Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(hierarchy.GetProperty(
            itemId, (int)Microsoft.VisualStudio.Shell.Interop.__VSHPROPID.VSHPROPID_ExtObject, out var value));
        var active = (value as EnvDTE.Project)?.ConfigurationManager?.ActiveConfiguration;
        if (active == null || string.IsNullOrWhiteSpace(active.ConfigurationName) || string.IsNullOrWhiteSpace(active.PlatformName))
        {
            throw new InvalidOperationException("Unable to determine the active project configuration and platform.");
        }

        return (active.ConfigurationName, active.PlatformName);
    }

    private static async Task<bool> SaveProjectDocumentsAsync(Project project)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var dte = await VS.GetServiceAsync<Microsoft.VisualStudio.Shell.Interop.SDTE, EnvDTE.DTE>()
            ?? throw new InvalidOperationException("Unable to inspect open documents.");
        var directory = Path.GetDirectoryName(project.FullPath) + Path.DirectorySeparatorChar;
        var dirtyDocuments = new List<EnvDTE.Document>();
        foreach (EnvDTE.Document document in dte.Documents)
        {
            if (document.Saved || (!document.Name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
                && !document.Name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var path = Path.GetFullPath(document.FullName);
            if (path.Equals(project.FullPath, StringComparison.OrdinalIgnoreCase)
                || (path.StartsWith(directory, StringComparison.OrdinalIgnoreCase) && path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)))
            {
                dirtyDocuments.Add(document);
            }
        }

        if (!await VS.MessageBox.ShowConfirmAsync("Save project files?", "Save the project and its open SQL files before continuing?"))
        {
            return false;
        }

        await project.SaveAsync();
        foreach (var document in dirtyDocuments)
        {
            document.Save();
            if (!document.Saved)
            {
                throw new InvalidOperationException($"Unable to save {document.FullName}.");
            }
        }

        foreach (EnvDTE.Document document in dte.Documents)
        {
            if (document.Saved || (!document.Name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
                && !document.Name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var path = Path.GetFullPath(document.FullName);
            if (path.Equals(project.FullPath, StringComparison.OrdinalIgnoreCase)
                || (path.StartsWith(directory, StringComparison.OrdinalIgnoreCase) && path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"The document changed while saving: {path}. Save it and try again.");
            }
        }

        return true;
    }

    private static string GetDatabaseName(string connectionString)
    {
        try
        {
            return SqlConnectionStringBuilderHelper.GetBuilder(connectionString).InitialCatalog;
        }
        catch
        {
            return "(Unknown database)";
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private static async Task<string> RunVisualCompareAsync(bool databaseIsSource, string dacpacPath, string connectionString)
    {
        var launcher = new ProcessLauncher();
        return await launcher.GetVisualCompareAsync(databaseIsSource, dacpacPath, connectionString);
    }

    private static async Task<DatabaseConnectionModel> GetDatabaseInfoAsync(DataApiBuilderOptions options)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

        var dbInfo = new DatabaseConnectionModel();

        if (!string.IsNullOrEmpty(options.ConnectionString))
        {
            dbInfo.ConnectionString = options.ConnectionString;
            dbInfo.DatabaseType = options.DatabaseType;
        }

        if (dbInfo.DatabaseType == DatabaseType.Undefined)
        {
            VSHelper.ShowError("Unsupported provider");
            return null;
        }

        return dbInfo;
    }

    private static async Task<(DatabaseConnectionModel DatabaseModel, bool DatabaseIsSource)> ChooseDataBaseConnectionAsync(DataApiBuilderOptions options)
    {
#if !SSMS
        var vsDataHelper = new VsDataHelper();
        var databaseList = await vsDataHelper.GetDataConnectionsAsync();
#else
        var databaseList = await SsmsDataHelper.GetDataConnectionsAsync();
#endif

        var psd = PackageManager.Package.GetView<IPickServerDatabaseDialog>();

        if (databaseList != null && databaseList.Any())
        {
            psd.PublishConnections(databaseList.Select(m => new DatabaseConnectionModel
            {
                ConnectionName = m.Value.ConnectionName,
                ConnectionString = m.Value.ConnectionString,
                DatabaseType = m.Value.DatabaseType,
                IsFromServerExplorer = m.Value.IsFromServerExplorer,
            }));
        }

        psd.PublishFileGenerationMode(GetCodeGenerationModes());

        var (closedByOk, payload) = psd.ShowAndAwaitUserResponse(true);
        if (!closedByOk)
        {
            return (null, false);
        }

        if (payload.Connection != null)
        {
            options.ConnectionString = payload.Connection.ConnectionString;
            options.DatabaseType = payload.Connection.DatabaseType;
        }

        return (payload.Connection,
            payload.GetDatabaseOptions);
    }

    private static List<CodeGenerationItem> GetCodeGenerationModes() => new()
    {
        new CodeGenerationItem { Key = 0, Value = "Compare" },
    };
}
#endif

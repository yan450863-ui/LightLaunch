namespace LightLaunch;

internal sealed partial class MainForm
{
    private void ShowAddMenu()
    {
        if (scanning || processingAction) return;
        var menu = new ContextMenuStrip();
        menu.Items.Add("选择软件文件夹", null, async (_, _) => await AddLocationAsync(false));
        menu.Items.Add("选择 EXE", null, async (_, _) => await AddLocationAsync(true));
        menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
        menu.Show(addSoftware, new Point(0, addSoftware.Height));
    }

    private string? PickLocation(bool singleFile, string? current = null)
    {
        if (singleFile)
        {
            using var dialog = new OpenFileDialog { Title = "选择软件启动程序", Filter = "程序 (*.exe)|*.exe", CheckFileExists = true,
                InitialDirectory = current is null ? "" : Path.GetDirectoryName(current) };
            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
        }
        using var folder = new FolderBrowserDialog { Description = "选择这款软件所在的文件夹", UseDescriptionForTitle = true,
            ShowNewFolderButton = false, SelectedPath = current ?? "" };
        return folder.ShowDialog(this) == DialogResult.OK ? folder.SelectedPath : null;
    }

    private async Task AddLocationAsync(bool singleFile)
    {
        if (scanning || processingAction) return;
        processingAction = true; UpdateSelection();
        SoftwareItem? added = null;
        try
        {
            string? path = PickLocation(singleFile); if (path is null) return;
            added = await Task.Run(() => library.AddLocation(path, singleFile, lifetime.Token));
            Save();
            if (added.EntryPath is null) ChooseEntry(added);
        }
        catch (Exception ex) { ShowError(ex); }
        finally { processingAction = false; UpdateSelection(); }
        if (added is not null) { await ScanAsync(); SelectLocation(added.Id); SetStatus("已添加 · " + added.DisplayName); }
    }

    private void SelectLocation(string id)
    {
        search.Clear(); categories.SelectedIndex = 0; RenderRows();
        var row = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => (r.Tag as SoftwareItem)?.Id == id);
        if (row is not null) { grid.ClearSelection(); row.Selected = true; grid.CurrentCell = row.Cells[1]; }
    }

    private async Task RelocateAsync()
    {
        if (Selected is not { } app || scanning || processingAction) return;
        processingAction = true; UpdateSelection();
        try
        {
            var state = await Task.Run(() => processes.GetState(app.Id));
            if (state.IsRunning || state.IsUncertain) throw new IOException("请先停止软件，再重新定位。");
            string? path = PickLocation(app.IsSingleFile, app.StoragePath); if (path is null) return;
            await Task.Run(() => library.Relocate(app.Id, path, lifetime.Token)); Save();
            sizes.Remove(app.StoragePath);
            foreach (var icon in icons.Values) icon.Dispose(); icons.Clear();
        }
        catch (Exception ex) { ShowError(ex); }
        finally { processingAction = false; UpdateSelection(); }
        await ScanAsync(); SelectLocation(app.Id);
    }

    private async Task RemoveFromListAsync()
    {
        if (Selected is not { } app || scanning || processingAction) return;
        processingAction = true; UpdateSelection();
        try
        {
            var state = await Task.Run(() => processes.GetState(app.Id));
            if (state.IsRunning || state.IsUncertain) throw new IOException("请先停止软件，再移出列表。");
            if (MessageBox.Show(this, $"将“{app.DisplayName}”移出轻启列表？\r\n软件文件保留在原位置。", "移出列表",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            library.RemoveLocation(app.Id); Save();
        }
        catch (Exception ex) { ShowError(ex); }
        finally { processingAction = false; UpdateSelection(); }
        await ScanAsync();
    }

    private void ValidateFolderRemoval(SoftwareItem app)
    {
        bool Contains(string path) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
            Path.TrimEndingDirectorySeparator(app.FolderPath), StringComparison.OrdinalIgnoreCase) || LibraryService.IsPathInside(app.FolderPath, path);
        if (Contains(dataDirectory) || Contains(AppContext.BaseDirectory)
            || store.Settings.Locations.Any(p => p.Key != app.Id && Contains(p.Value.Path)))
            throw new IOException("该文件夹还包含轻启数据或其他已管理软件，不能整体回收。可使用“移出列表”。");
    }

    private async Task UninstallExecutableAsync(SoftwareItem app, UninstallRegistration registration)
    {
        // Selecting an EXE never grants ownership of its parent folder for residue cleanup.
        migrationUninstallBusy = true;
        try
        {
            using var tracked = uninstaller.BeginTrackedUninstall(registration);
            int code = await tracked.WaitForCompletionAsync(lifetime.Token);
            var records = await Task.Run(() => uninstaller.GetRegistrations());
            bool removed = code is 0 or 3010 or 1641 && records is UninstallRegistrationList { ReadComplete: true }
                && !records.Any(r => UninstallService.SameRegistrationId(r.Id, registration.Id)) && !File.Exists(app.SingleFilePath);
            if (removed) { library.RemoveLocation(app.Id); Save(); }
            MessageBox.Show(this, (removed ? "正规卸载已完成。" : "卸载流程已结束，请核对软件是否已移除。")
                + "\r\n此项通过 EXE 添加，未扫描或清理它所在文件夹的残留。", "卸载结果", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally { migrationUninstallBusy = false; }
    }
}

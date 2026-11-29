namespace LightLaunch;

internal sealed class LibraryFolderDialog : Form
{
    private readonly TextBox path = new() { Dock = DockStyle.Fill };
    private readonly CheckBox enabled = new() { Text = "自动发现集中目录中的软件", AutoSize = true };
    private readonly ComboBox layout = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    public string? ChosenRoot => string.IsNullOrWhiteSpace(path.Text) ? null : Path.GetFullPath(path.Text.Trim());
    public bool ScanEnabled => enabled.Checked;
    public LibraryLayout ChosenLayout => layout.SelectedIndex == 0 ? LibraryLayout.Direct : LibraryLayout.Categorized;

    public LibraryFolderDialog(LauncherSettings settings)
    {
        Palette.Style(this, "集中目录（可选）", new Size(660, 300));
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), RowCount = 5, ColumnCount = 1 };
        foreach (int height in new[] { 36, 48, 44, 60, 52 }) body.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        enabled.Checked = settings.ScanLibrary; body.Controls.Add(enabled);
        var locationRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        locationRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); locationRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        path.Text = settings.LibraryRoot ?? ""; locationRow.Controls.Add(path, 0, 0);
        var browse = Palette.Button("选择目录", false, 94); browse.Click += (_, _) => {
            using var dialog = new FolderBrowserDialog { Description = "选择集中存放软件的目录", UseDescriptionForTitle = true, SelectedPath = path.Text };
            if (dialog.ShowDialog(this) == DialogResult.OK) { path.Text = dialog.SelectedPath; enabled.Checked = true; }
        };
        locationRow.Controls.Add(browse, 1, 0); body.Controls.Add(locationRow);
        layout.Items.AddRange(new object[] { "目录 / 软件", "目录 / 分类 / 软件" });
        layout.SelectedIndex = settings.Layout == LibraryLayout.Categorized ? 1 : 0; body.Controls.Add(layout);
        body.Controls.Add(new Label { Text = "只导入含启动程序的文件夹或 EXE。关闭扫描后，已添加的软件仍会保留。", ForeColor = Palette.Muted, Dock = DockStyle.Fill });
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var save = Palette.Button("保存", true); save.Click += (_, _) => {
            try {
                if (ScanEnabled && (ChosenRoot is null || LibraryService.LibraryRootProblem(ChosenRoot) is not null || !Directory.Exists(ChosenRoot)))
                    throw new IOException("请选择可读取的软件专用目录。");
                DialogResult = DialogResult.OK;
            } catch (Exception ex) { MessageBox.Show(this, ex.Message, "目录设置"); }
        };
        var cancel = Palette.Button("取消"); cancel.DialogResult = DialogResult.Cancel;
        buttons.Controls.AddRange(new Control[] { save, cancel }); body.Controls.Add(buttons);
        Controls.Add(body); AcceptButton = save; CancelButton = cancel; Palette.FinishDialog(this);
    }
}

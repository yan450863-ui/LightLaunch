using System.Reflection;
using System.Text.Json;
using LightLaunch;

internal static class Program
{
    static readonly List<string> passed = new();
    static readonly string output = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../记录"));
    static void Check(bool value, string description) { if (!value) throw new Exception(description); passed.Add(description); Console.WriteLine("PASS " + description); }
    static object Field(object obj, string name) => obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(obj)!;
    static T Invoke<T>(object obj, string name, params object[] args) => (T)obj.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(obj, args)!;
    static string Put(string folder, string name, string content = "fixture") { Directory.CreateDirectory(folder); string path = Path.Combine(folder, name); File.WriteAllText(path, content); return path; }
    static void Throws(Action action, string text) { bool threw = false; try { action(); } catch { threw = true; } Check(threw, text); }

    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length == 2 && args[0] == "--inspect-settings")
        {
            Directory.CreateDirectory(output);
            var originalSettings = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllBytes(args[1]), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            string before = JsonSerializer.Serialize(originalSettings.Apps.ToDictionary(p => p.Key, p => new { p.Value.DisplayName, p.Value.Description, p.Value.Picture1, p.Value.Picture2, p.Value.LastLaunchedAt }));
            var inspectLibrary = new LibraryService(originalSettings);
            inspectLibrary.InitializeLocations(default); var inspected = inspectLibrary.ScanLocations();
            string after = JsonSerializer.Serialize(originalSettings.Apps.Where(p => JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllBytes(args[1]))!.Apps.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => new { p.Value.DisplayName, p.Value.Description, p.Value.Picture1, p.Value.Picture2, p.Value.LastLaunchedAt }));
            Check(before == after, "本机配置内存转换保留已有显示资料与使用记录");
            Console.WriteLine($"Read-only inspection: {inspected.Items.Count} entries; {inspected.Items.Count(i => i.DiscoveryWarning is not null)} need location review.");
            File.WriteAllText(Path.Combine(output, "本机配置只读检查.json"), JsonSerializer.Serialize(new { Total = inspected.Items.Count, NeedsReview = inspected.Items.Count(i => i.DiscoveryWarning is not null), PreservedMetadata = before == after }));
            return;
        }
        if (args.Contains("--fixture")) {
            using var fixtureForm = new Form { Text = "轻启隔离启动样本", ShowInTaskbar = true,
                StartPosition = FormStartPosition.Manual, Location = new Point(Screen.PrimaryScreen!.Bounds.Right + 100, 100) };
            fixtureForm.Shown += (_, _) => File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "ready.txt"), "ready");
            Application.Run(fixtureForm); return;
        }
        Directory.CreateDirectory(output);
        string fixture = Path.Combine(output, "样本", Guid.NewGuid().ToString("N"));
        string root = Path.Combine(fixture, "集中目录"), outside = Path.Combine(fixture, "外部安装", "Editor"), data = Path.Combine(fixture, "数据");
        Put(Path.Combine(root, "App"), "App.exe"); Put(Path.Combine(root, "Docs"), "readme.md");
        Put(Path.Combine(root, "Runtime"), "java.exe"); Put(Path.Combine(root, "Uninstaller"), "unins000.exe"); Put(root, "setup.exe");
        string externalExe = Put(outside, "editor.exe");
        var store = new SettingsStore(data); var settings = store.Settings;
        settings.LibraryRoot = root; settings.Layout = LibraryLayout.Direct;
        var lib = new LibraryService(settings);
        var old = lib.Scan(root, default).Items.Single();
        old.Preference.DisplayName = "已有别名"; old.Preference.Description = "已有简介"; old.Preference.Picture1 = "saved.png"; old.Preference.LastLaunchedAt = DateTimeOffset.UtcNow;
        store.Save(); byte[] original = File.ReadAllBytes(Path.Combine(data, "settings.json"));
        store.BackupBeforeLocationUpgrade(); lib.InitializeLocations(default); store.Save();
        Check(settings.Locations.Count == 1 && settings.ScanLibrary, "旧配置转为位置记录，跳过文档、运行库、安装与卸载工具目录");
        Check(File.ReadAllBytes(Directory.GetFiles(Path.Combine(data, "升级备份", "位置管理")).Single()).SequenceEqual(original), "转换前保留完整原配置备份");
        var migrated = lib.ScanLocations().Items.Single();
        Check(migrated.DisplayName == "已有别名" && migrated.Preference.Picture1 == "saved.png" && migrated.Preference.LastLaunchedAt == old.Preference.LastLaunchedAt, "转换保留别名、简介、图片引用与最近使用时间");
        var external = lib.AddLocation(outside, false); external.Preference.UserCategory = "办公";
        Check(external.EntryPath == externalExe && lib.ScanLocations().Items.Count == 2, "添加库外软件文件夹并识别主入口");
        Check(lib.AddLocation(externalExe, true).Id == external.Id && settings.Locations.Count == 2, "已管理文件夹的主 EXE 不重复添加");
        string multi = Path.Combine(fixture, "Multi"); Put(multi, "one.exe"); Put(multi, "two.exe");
        Check(lib.AddLocation(multi, false).EntryPath is null, "多个主程序保留人工选择");
        Throws(() => lib.AddLocation(Path.Combine(root, "Docs"), false), "手动添加无软件目录也拒绝空项目");
        Throws(() => lib.AddLocation(Path.GetPathRoot(root)!, false), "拒绝将整个磁盘作为软件文件夹");
        Check(!LibraryService.IsSafeSoftwareFolder(root, root, LibraryLayout.Direct), "旧目录模式仍禁止回收软件库本身");
        Check(!LibraryService.IsSafeSoftwareFolder(root, outside, LibraryLayout.Located), "位置模式回收必须限定为明确的软件目录");
        Check(LibraryService.IsSafeSoftwareFolder(outside, outside, LibraryLayout.Located), "独立软件目录可精确限定回收范围");
        settings.LibraryRoot = Path.Combine(fixture, "离线目录");
        var offline = lib.ScanLocations();
        Check(offline.RootAvailable && offline.Warnings.Count > 0 && offline.Items.Any(i => i.Id == external.Id && i.DiscoveryWarning is null), "集中目录离线不影响外部软件");
        settings.LibraryRoot = root; settings.ScanLibrary = false;
        Check(lib.ScanLocations().Items.Count == 3, "关闭集中扫描保留已导入的软件");
        string rename = Path.Combine(fixture, "外部安装", "编辑器改名");
        Check(Path.GetFullPath(outside).StartsWith(fixture + Path.DirectorySeparatorChar) && Path.GetFullPath(rename).StartsWith(fixture + Path.DirectorySeparatorChar), "测试改名路径位于隔离样本范围");
        Directory.Move(outside, rename);
        external = lib.ScanLocations().Items.Single(i => i.Id == external.Id);
        Check(external.FolderPath == rename && external.Category == "办公", "同父目录改名自动定位并保留分类");
        string newLocation = Path.Combine(fixture, "其他盘模拟副本", "编辑器"); Put(newLocation, "editor.exe");
        lib.Relocate(external.Id, newLocation);
        var relocated = lib.GetLocation(external.Id);
        Check(relocated.Id == external.Id && relocated.FileIdentity != external.FileIdentity && LibraryService.IsCurrentSoftwareItem(newLocation, relocated), "显式重新定位允许新文件身份且保留资料 ID");
        var sibling = lib.AddLocation(Put(Path.Combine(fixture, "Single"), "tool.exe"), true);
        Check(sibling.IsSingleFile && lib.CalculateItemSize(sibling, default).Bytes == 7, "单 EXE 大小只统计文件自身");
        Throws(() => lib.AddLocation(sibling.FolderPath, false), "先添加 EXE 后添加其文件夹不产生重叠项目");
        string oldExe = sibling.SingleFilePath!;
        File.Move(oldExe, oldExe + ".saved"); Put(Path.GetDirectoryName(oldExe)!, Path.GetFileName(oldExe), "replacement");
        Check(!LibraryService.IsCurrentSoftwareItem(sibling.FolderPath, sibling), "原路径文件被替换时拒绝沿用旧操作授权");
        Throws(() => new UninstallService().RecycleSingleFile(sibling.FolderPath, sibling), "替换 EXE 不能用旧身份回收");
        Check(File.Exists(oldExe) && File.Exists(oldExe + ".saved"), "拒绝回收后两个测试文件都保留");
        lib.Relocate(sibling.Id, oldExe); Check(LibraryService.IsCurrentSoftwareItem(sibling.FolderPath, lib.GetLocation(sibling.Id)), "明确重新定位可确认替换后的 EXE");
        string absent = Path.Combine(fixture, "Missing"); Put(absent, "missing.exe"); var missing = lib.AddLocation(absent, false); missing.Preference.DisplayName = "失联资料";
        Check(Path.GetFullPath(absent).StartsWith(fixture + Path.DirectorySeparatorChar), "测试失联目录限于隔离范围");
        string movedParent = Path.Combine(fixture, "不同父目录"); Directory.CreateDirectory(movedParent); Directory.Move(absent, Path.Combine(movedParent, "Missing"));
        Check(lib.GetLocation(missing.Id).DisplayName == "失联资料" && lib.GetLocation(missing.Id).DiscoveryWarning is not null, "失联软件保留资料并标记位置异常");
        settings.ScanLibrary = true; lib.RemoveLocation(old.Id); store.Save();
        Check(!lib.ScanLocations().Items.Any(i => i.Id == old.Id) && Directory.Exists(old.FolderPath), "移出列表保留原文件且集中扫描不会重新添加");
        Check(lib.AddLocation(old.FolderPath, false).DisplayName == "已有别名", "主动重新添加可恢复已有资料");
        string relocatedCentral = Path.Combine(fixture, "中央项目新位置"); Put(relocatedCentral, "renamed-entry.exe");
        lib.Relocate(old.Id, relocatedCentral);
        Check(lib.ScanLocations().Items.Single(i => i.Id == old.Id).EntryPath == Path.Combine(relocatedCentral, "renamed-entry.exe"), "集中目录仍有旧副本时扫描不覆盖重新定位后的入口");
        store.Save(); var reload = new SettingsStore(data);
        Check(new LibraryService(reload.Settings).ScanLocations().Items.Any(i => i.Id == relocated.Id && i.Category == "办公"), "位置、身份、分类在重启后保持");
        string installed = Path.Combine(fixture, "Installed"); string installedExe = Put(installed, "viewer.exe");
        var exeItem = lib.AddLocation(installedExe, true);
        var registration = new UninstallRegistration("CurrentUser|Registry64|LocationFixture", "Viewer", installed, "\"" + installedExe + "\"", null, installedExe);
        var detection = new SoftwareDetectionService((_, _) => null).Detect(exeItem, new UninstallRegistrationList(new[] { registration }, true));
        Check(detection.Proposal.Kind == AppKind.Installed, "通过 EXE 添加的安装版仍优先识别正规卸载记录");
        var otherRegistration = registration with { InstallLocation = exeItem.FolderPath, DisplayIcon = Path.Combine(exeItem.FolderPath, "other.exe") };
        Check(UninstallService.ProposeDefault(exeItem, new UninstallRegistrationList(new[] { registration, otherRegistration }, true)).Kind == AppKind.Unknown, "共享安装目录存在多个产品时不会猜测卸载对象");
        string centralDuplicate = Path.Combine(root, "ManualExe"); string centralExe = Put(centralDuplicate, "manual.exe");
        var directExe = lib.AddLocation(centralExe, true);
        var afterImport = lib.ScanLocations();
        Check(afterImport.Items.Count(i => i.StoragePath == centralDuplicate || i.StoragePath == centralExe) == 1
            && afterImport.Items.Any(i => i.Id == directExe.Id), "集中扫描不会为手动添加的主 EXE 再创建文件夹项目");
        var broadItem = new SoftwareItem { SingleFilePath = Path.Combine(Path.GetPathRoot(fixture)!, "Loose.exe"), FolderPath = Path.GetPathRoot(fixture)!, Name = "Loose" };
        Check(new UninstallService().FindCandidates(broadItem, new[] { registration }).Count == 0, "根目录单 EXE 不把整个磁盘上的安装版当成卸载候选");
        var replaceSettings = new LauncherSettings { LibraryRoot = root, Layout = LibraryLayout.Direct,
            LibraryRootIdentity = "fs:wrong", FolderIdentities = new(StringComparer.OrdinalIgnoreCase) { [old.FolderPath] = "fs:old" },
            Apps = new(StringComparer.OrdinalIgnoreCase) { ["fs:old"] = new() { EntryRelativePath = "App.exe", DisplayName = "原资料" } } };
        var replacedLibrary = new LibraryService(replaceSettings); replacedLibrary.InitializeLocations(default);
        Check(replaceSettings.Locations.Count == 1 && replaceSettings.Locations.ContainsKey("fs:old"), "升级遇到被替换的集中目录时保留原记录而不导入新身份");

        // Real start/stop only for this test executable; no installed software is touched.
        string runner = Path.Combine(fixture, "进程样本"); Directory.CreateDirectory(runner);
        foreach (string name in new[] { "LocatedChecks.exe", "LocatedChecks.dll", "LocatedChecks.deps.json", "LocatedChecks.runtimeconfig.json", "LightLaunch.dll" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, name), Path.Combine(runner, name));
        var processItem = lib.AddLocation(runner, false); processItem.Preference.Arguments = "--fixture";
        using (var processes = new ProcessService())
        {
            processes.Launch(processItem);
            for (int wait = 0; wait < 100 && !File.Exists(Path.Combine(runner, "ready.txt")); wait++) Thread.Sleep(100);
            Check(processes.GetState(processItem.Id).IsRunning, "新位置模式可真实启动隔离程序");
            var stopped = processes.RequestStopAsync(processItem.Id, default).GetAwaiter().GetResult();
            Check(stopped.Completed, "新位置模式可正常停止自己启动的隔离程序");
        }
        settings.ScanLibrary = false; store.Save();
        CheckUi(data, missing.Id);
        File.WriteAllText(Path.Combine(output, "验证结果.json"), JsonSerializer.Serialize(new { Passed = passed.Count, Checks = passed, Fixture = fixture }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Location checks: {passed.Count} passed.");
    }

    static void CheckUi(string data, string missingId)
    {
        using var form = (Form)Activator.CreateInstance(typeof(SettingsStore).Assembly.GetType("LightLaunch.MainForm", true)!, data)!;
        using var host = new Host { ClientSize = form.ClientSize, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(Screen.PrimaryScreen!.Bounds.Right + 100, 100) };
        form.TopLevel = false; form.FormBorderStyle = FormBorderStyle.None; form.MinimumSize = Size.Empty; form.Dock = DockStyle.Fill;
        host.Controls.Add(form); form.Show();
        Exception? failure = null;
        using var timer = new System.Windows.Forms.Timer { Interval = 250 };
        int tries = 0;
        timer.Tick += (_, _) => {
            if ((bool)Field(form, "scanning") && ++tries < 120) return;
            timer.Stop();
            try
            {
                var grid = (DataGridView)Field(form, "grid");
                Check(grid.Rows.Count >= 6, "主界面展示多个独立位置的软件");
                var add = (Button)Field(form, "addSoftware"); var central = (Button)Field(form, "chooseRoot");
                Check(add.Text == "添加软件" && central.Text == "集中目录" && add.Enabled, "添加软件为主入口，集中目录为次要按钮");
                Check(add.Parent!.ClientRectangle.Contains(add.Bounds) && central.Parent!.ClientRectangle.Contains(central.Bounds) && !add.Bounds.IntersectsWith(central.Bounds), "主入口按钮无重叠和越界");
                var row = grid.Rows.Cast<DataGridViewRow>().Single(r => (r.Tag as SoftwareItem)?.Id == missingId); grid.CurrentCell = row.Cells[1];
                Check(((Button)Field(form, "relocate")).Enabled && ((Button)Field(form, "rename")).Enabled && ((Button)Field(form, "remove")).Enabled, "失联项目仍可重新定位、编辑和移出列表");
                Check(!((Button)Field(form, "launch")).Enabled && !((Button)Field(form, "uninstall")).Enabled, "失联项目禁用启动和卸载");
                foreach (string field in new[] { "launch", "open", "entry", "rename", "relocate", "measure", "remove", "uninstall" }) {
                    var button = (Button)Field(form, field); Check(button.Parent!.ClientRectangle.Contains(button.Bounds), "操作按钮在布局范围内：" + button.Text);
                }
                using var bitmap = new Bitmap(form.Width, form.Height); form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size)); bitmap.Save(Path.Combine(output, "位置管理主界面.png"));
                var settings = ((SettingsStore)Field(form, "store")).Settings;
                using var centralDialog = (Form)Activator.CreateInstance(typeof(SettingsStore).Assembly.GetType("LightLaunch.LibraryFolderDialog", true)!, settings)!;
                centralDialog.CreateControl(); centralDialog.PerformLayout();
                Check(centralDialog.AcceptButton is Button && centralDialog.CancelButton is Button, "集中目录设置保留保存和取消入口");
            }
            catch (Exception ex) { failure = ex; }
            finally { host.Close(); }
        };
        host.Shown += (_, _) => timer.Start(); Application.Run(host);
        if (failure is not null) throw failure;
    }
    sealed class Host : Form { protected override bool ShowWithoutActivation => true; }
}

namespace LightLaunch;

public sealed partial class LibraryService
{
    public SoftwareItem GetLocation(string id, CancellationToken token = default)
    {
        lock (_scanLock) return ReadLocation(id, _settings.Locations[id], true, token);
    }
    // IDs retain user metadata; FileIdentity separately protects operations after explicit relocation.
    public void InitializeLocations(CancellationToken token)
    {
        lock (_scanLock)
        {
            if (_settings.LocationsVersion >= 1) return;
            if (_settings.LibraryRoot is string root && !string.IsNullOrWhiteSpace(root))
            {
                bool replaced = _settings.LibraryRootIdentity is string expected && Directory.Exists(root)
                    && TryGetDirectoryId(root) is string actual && expected != actual;
                var known = GetKnownItems(root, "位置需要重新确认。");
                var old = replaced ? known : ScanCore(root, token).Items;
                foreach (var item in old.Concat(known.Where(i => i.Preference.EntryRelativePath is not null || i.IsSingleFile)).DistinctBy(i => i.Id))
                    RememberLocation(item, root);
                _settings.ScanLibrary = true;
            }
            _settings.LocationsVersion = 1;
        }
    }

    private void RememberLocation(SoftwareItem item, string? oldRoot = null)
    {
        if (_settings.Locations.Values.Any(value => Paths.Equals(value.Path, item.StoragePath))
            || _settings.Locations.ContainsKey(item.Id)) return;
        if (_settings.Locations.Any(p => p.Value.SingleFile
                ? Paths.Equals(p.Value.Path, item.EntryPath)
                : item.IsSingleFile && GetPreference(p.Key).EntryRelativePath is string saved
                    && Paths.Equals(ResolveRelativeInside(p.Value.Path, saved, false), item.SingleFilePath))) return;
        _settings.Locations[item.Id] = new SoftwareLocation {
            Path = item.StoragePath, SingleFile = item.IsSingleFile,
            FileIdentity = item.Id.StartsWith("fs:", StringComparison.OrdinalIgnoreCase) ? item.Id : TryGetDirectoryId(item.StoragePath),
            LegacyLibraryRoot = oldRoot
        };
        var preference = GetPreference(item.Id);
        preference.SingleFile = item.IsSingleFile;
        preference.EntryRelativePath ??= item.Preference.EntryRelativePath;
        preference.UserCategory ??= item.Category;
        _settings.FolderIdentities[item.StoragePath] = item.Id;
    }

    public SoftwareItem AddLocation(string path, bool singleFile, CancellationToken token = default)
    {
        lock (_scanLock)
        {
            InitializeLocations(token);
            path = ValidateLocation(path, singleFile);
            string identity = TryGetDirectoryId(path) ?? throw new IOException("无法核对软件位置，请选择本地可读取的程序。");
            var duplicate = _settings.Locations.FirstOrDefault(p => Paths.Equals(p.Value.Path, path) || p.Value.FileIdentity == identity);
            if (duplicate.Value is not null)
                return ReadLocation(duplicate.Key, duplicate.Value, true, token);
            if (!singleFile && _settings.Locations.Any(p => p.Value.SingleFile
                && Paths.Equals(Path.GetDirectoryName(p.Value.Path), path)))
                throw new IOException("此文件夹中已有单独添加的 EXE。请先移出对应条目，再添加整个软件文件夹。");
            // Picking a folder's already-managed main EXE must not create a second tile.
            if (singleFile)
            {
                foreach (var pair in _settings.Locations.Where(p => !p.Value.SingleFile))
                {
                    var pref = GetPreference(pair.Key);
                    if (!string.IsNullOrWhiteSpace(pref.EntryRelativePath)
                        && Paths.Equals(ResolveRelativeInside(pair.Value.Path, pref.EntryRelativePath, false), path))
                        return ReadLocation(pair.Key, pair.Value, true, token);
                }
            }
            var candidates = singleFile ? new List<string> { path } : FindEntries(path, new WarningList(), token, out _);
            if (!singleFile && !candidates.Any(IsMainCandidate))
                throw new IOException("这个文件夹没有可用的启动程序，请选择软件文件夹或直接选择 EXE。");
            string id = _settings.Locations.ContainsKey(identity) ? "location:" + Guid.NewGuid().ToString("N") : identity;
            var preference = GetPreference(id);
            preference.SingleFile = singleFile;
            if (singleFile) preference.EntryRelativePath = Path.GetFileName(path);
            else if (preference.EntryRelativePath is null && RecommendEntry(path, candidates) is string entry)
                preference.EntryRelativePath = Path.GetRelativePath(path, entry);
            var location = new SoftwareLocation { Path = path, SingleFile = singleFile, FileIdentity = identity };
            _settings.Locations[id] = location;
            _settings.FolderIdentities[path] = id;
            _settings.IgnoredLocations.RemoveAll(p => Paths.Equals(p, path) || Paths.Equals(p, identity));
            return ReadLocation(id, location, true, token);
        }
    }

    public void RemoveLocation(string id)
    {
        lock (_scanLock)
        {
            if (!_settings.Locations.Remove(id, out var location)) return;
            // Keep metadata and image files available for an explicit re-add.
            foreach (string value in new[] { location.Path, location.FileIdentity ?? id })
                if (!_settings.IgnoredLocations.Contains(value, Paths)) _settings.IgnoredLocations.Add(value);
        }
    }

    public void Relocate(string id, string newPath, CancellationToken token = default)
    {
        lock (_scanLock)
        {
            if (!_settings.Locations.TryGetValue(id, out var location)) throw new IOException("软件记录不存在。");
            newPath = ValidateLocation(newPath, location.SingleFile);
            string identity = TryGetDirectoryId(newPath) ?? throw new IOException("无法核对新位置。");
            if (_settings.Locations.Any(p => p.Key != id && (Paths.Equals(p.Value.Path, newPath) || p.Value.FileIdentity == identity)))
                throw new IOException("该位置已由另一条软件记录管理。");
            var preference = GetPreference(id);
            var candidates = location.SingleFile ? new List<string> { newPath } : FindEntries(newPath, new WarningList(), token, out _);
            if (!location.SingleFile && !candidates.Any(IsMainCandidate)) throw new IOException("新文件夹中没有启动程序。");
            _settings.PreviousLocations[location.Path] = id;
            location.Path = newPath; location.FileIdentity = identity;
            _settings.FolderIdentities[newPath] = id;
            if (location.SingleFile) preference.EntryRelativePath = Path.GetFileName(newPath);
            else if (preference.EntryRelativePath is string saved && !candidates.Contains(ResolveRelativeInside(newPath, saved, false) ?? "", Paths))
                preference.EntryRelativePath = null;
            if (!location.SingleFile && preference.EntryRelativePath is null && RecommendEntry(newPath, candidates) is string entry)
                preference.EntryRelativePath = Path.GetRelativePath(newPath, entry);
            _settings.IgnoredLocations.RemoveAll(p => Paths.Equals(p, newPath) || Paths.Equals(p, identity));
        }
    }

    public LibraryScanResult ScanLocations(CancellationToken token = default, bool discoverEntries = true)
    {
        lock (_scanLock)
        {
            InitializeLocations(token);
            var warnings = new List<string>();
            if (discoverEntries && _settings.ScanLibrary && _settings.LibraryRoot is string root)
            {
                if (_settings.LibraryRootIdentity is string expected && Directory.Exists(root)
                    && TryGetDirectoryId(root) is string actual && expected != actual)
                    warnings.Add("集中目录已被替换，请在集中目录设置中重新确认。");
                else
                {
                    // Discovery must not sanitize/reset preferences belonging to independently relocated items.
                    var discoverySettings = new LauncherSettings { Layout = _settings.Layout };
                    var imported = new LibraryService(discoverySettings).Scan(root, token);
                    if (!imported.RootAvailable) warnings.Add("集中目录暂不可用；已添加的软件仍可独立管理。");
                    foreach (var item in imported.Items)
                    {
                        if (_settings.IgnoredLocations.Contains(item.StoragePath, Paths) || _settings.IgnoredLocations.Contains(item.Id, Paths)) continue;
                        RememberLocation(item, root);
                    }
                }
            }
            var result = new List<SoftwareItem>();
            foreach (var pair in _settings.Locations.ToArray())
            {
                token.ThrowIfCancellationRequested();
                try { result.Add(ReadLocation(pair.Key, pair.Value, discoverEntries, token)); }
                catch (Exception ex) when (IsFileFailure(ex))
                {
                    result.Add(new SoftwareItem { Id = pair.Key, Layout = LibraryLayout.Located,
                        SingleFilePath = pair.Value.SingleFile ? pair.Value.Path : null,
                        Name = "位置需检查", FolderPath = pair.Value.SingleFile ? Path.GetDirectoryName(pair.Value.Path) ?? "" : pair.Value.Path, Preference = GetPreference(pair.Key),
                        DiscoveryWarning = "位置无法读取，请重新定位。" });
                }
            }
            return new(true, result, warnings);
        }
    }

    private SoftwareItem ReadLocation(string id, SoftwareLocation location, bool discover, CancellationToken token)
    {
        string path = Path.GetFullPath(location.Path);
        var preference = GetPreference(id);
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            // Limited search only: the same parent, or the recovered optional library. Never scan a whole disk.
            var candidates = new HashSet<string>(Paths);
            if (location.LegacyLibraryRoot is string oldRoot && _settings.LibraryRoot is string newRoot
                && !Paths.Equals(oldRoot, newRoot) && IsPathInside(oldRoot, path))
                candidates.Add(Path.Combine(newRoot, Path.GetRelativePath(oldRoot, path)));
            string? parent = Path.GetDirectoryName(path);
            if (parent is not null && LibraryRootProblem(parent) is null && HasNoReparseAncestors(parent, true))
            {
                try { foreach (string candidate in Directory.EnumerateFileSystemEntries(parent).Take(1000)) { token.ThrowIfCancellationRequested(); candidates.Add(candidate); } }
                catch (Exception ex) when (IsFileFailure(ex)) { /* Keep the known title/path even if sibling search is denied. */ }
            }
            var matches = candidates.Where(p => location.FileIdentity is not null && TryGetDirectoryId(p) == location.FileIdentity).Take(2).ToArray();
            if (matches.Length == 1) { _settings.PreviousLocations[path] = id; location.Path = path = matches[0]; _settings.FolderIdentities[path] = id; }
        }
        var item = new SoftwareItem {
            Id = id, FileIdentity = location.FileIdentity, Layout = LibraryLayout.Located,
            FolderPath = location.SingleFile ? Path.GetDirectoryName(path)! : path,
            SingleFilePath = location.SingleFile ? path : null,
            Name = location.SingleFile ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path),
            Category = string.IsNullOrWhiteSpace(preference.UserCategory) ? "未分类" : preference.UserCategory,
            Preference = preference
        };
        if (!IsCurrentSoftwareItem(item.FolderPath, item))
        { item.DiscoveryWarning = "位置失效或文件身份已变化，请重新定位。"; return item; }
        if (location.SingleFile) { preference.EntryRelativePath = Path.GetFileName(path); item.CandidateEntries.Add(path); }
        else if (discover || item.EntryPath is null)
        {
            var warnings = new WarningList();
            item.CandidateEntries = FindEntries(path, warnings, token, out bool complete);
            if (warnings.Items.Count > 0) item.DiscoveryWarning = string.Join("；", warnings.Items);
            if (preference.EntryRelativePath is null && complete && RecommendEntry(path, item.CandidateEntries) is string main)
                preference.EntryRelativePath = Path.GetRelativePath(path, main);
        }
        else if (item.EntryPath is string main && IsSafeEntryPath(item.FolderPath, main)) item.CandidateEntries.Add(main);
        if (item.EntryPath is string selected && !IsSafeEntryPath(item.FolderPath, selected))
            item.DiscoveryWarning = "启动入口失效，请设置入口或重新定位。";
        return item;
    }

    private static string ValidateLocation(string path, bool singleFile)
    {
        if (!TryNormalize(path, out var normalized)) throw new IOException("请选择有效的绝对路径。");
        if (singleFile)
        {
            if (!Path.GetExtension(normalized).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                || !IsSafeEntryPath(Path.GetDirectoryName(normalized)!, normalized)) throw new IOException("请选择本地可读取的 EXE 文件。");
        }
        else if (LibraryRootProblem(normalized) is string problem) throw new IOException(problem);
        else if (!HasNoReparseAncestors(normalized, true)) throw new IOException("文件夹无法读取或经过目录链接。");
        return normalized;
    }
}

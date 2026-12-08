using System.Diagnostics;
using System.Reflection;
using ZHIMulToolkit.Core.Maps;
using ZHIMulToolkit.Core.Settings;
using ZHIMulToolkit.Core.Updates;

namespace ZHIMulToolkit;

internal sealed class MainForm : Form
{
    private readonly SettingsStore _settingsStore = new();
    private readonly GitHubReleaseClient _releaseClient = new();
    private readonly UpdateChecker _updateChecker;
    private readonly TextBox _originalDirectory = CreatePathBox();
    private readonly TextBox _modifiedDirectory = CreatePathBox();
    private readonly TextBox _diffDirectory = CreatePathBox();
    private readonly TextBox _outputDirectory = CreatePathBox();
    private readonly ComboBox _mapSelector = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
    private readonly ComboBox _dimensionsSelector = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 225 };
    private readonly CheckBox _terrainCheckBox = new() { Text = "Terrain", Checked = true, AutoSize = true };
    private readonly CheckBox _staticsCheckBox = new() { Text = "Statics", Checked = true, AutoSize = true };
    private readonly CheckBox _replaceOriginalCheckBox = new() { Text = "Replace original files (create backup)", AutoSize = true };
    private readonly Button[] _operationButtons = new Button[5];
    private readonly Button _cancelButton = new() { Text = "Cancel operation", Enabled = false, AutoSize = true };
    private readonly Button _restartWorkflowButton = new() { Text = "Restart workflow", Enabled = false, AutoSize = true };
    private readonly RichTextBox _log = new()
    {
        ReadOnly = true,
        DetectUrls = false,
        Dock = DockStyle.Fill,
        BackColor = SystemColors.Window,
        WordWrap = false
    };
    private readonly Label _workflowNote = new() { AutoSize = true, Padding = new Padding(4, 10, 4, 2) };
    private readonly ToolStripStatusLabel _statusLabel = new() { Text = "Ready" };
    private readonly ProgressBar _progressBar = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Continuous };
    private readonly string? _githubRepository;
    private ApplicationSettings _settings = new();
    private bool _initializing = true;
    private bool _loadingDimensions;
    private bool _isBusy;
    private int _workflowStage;
    private MapDimensions? _selectedDimensions;
    private CancellationTokenSource? _operationCancellation;

    public MainForm()
    {
        _updateChecker = new UpdateChecker(_releaseClient);
        _githubRepository = ReadGitHubRepository();

        Text = $"ZHI MUL Toolkit {GetApplicationVersion()}";
        if (System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath) is { } applicationIcon)
        {
            Icon = applicationIcon;
        }
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(760, 560);
        Size = new Size(980, 700);

        Controls.Add(BuildLayout());
        MainMenuStrip = BuildMenu();
        Controls.Add(MainMenuStrip);
        Load += async (_, _) => await InitializeAsync();
        Shown += async (_, _) => await CheckForUpdatesAtStartupAsync();
        FormClosing += (_, _) => _operationCancellation?.Cancel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _operationCancellation?.Cancel();
            _releaseClient.Dispose();
        }
        base.Dispose(disposing);
    }

    private Control BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 1,
            RowCount = 4
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(BuildDirectoriesPanel(), 0, 0);
        root.Controls.Add(BuildOperationsPanel(), 0, 1);

        var logGroup = new GroupBox { Text = "Processing log", Dock = DockStyle.Fill, Padding = new Padding(8) };
        logGroup.Controls.Add(_log);
        root.Controls.Add(logGroup, 0, 2);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        var statusStrip = new StatusStrip { Dock = DockStyle.Fill, SizingGrip = false };
        statusStrip.Items.Add(_statusLabel);
        bottom.Controls.Add(statusStrip, 0, 0);
        bottom.Controls.Add(_progressBar, 1, 0);
        root.Controls.Add(bottom, 0, 3);
        return root;
    }

    private Control BuildDirectoriesPanel()
    {
        var group = new GroupBox { Text = "Map files and output", Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10) };
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 5,
            GrowStyle = TableLayoutPanelGrowStyle.FixedSize
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        AddPathRow(table, 0, "Original MUL directory", _originalDirectory, "Select the original map files.");
        AddPathRow(table, 1, "Modified MUL directory", _modifiedDirectory, "Select the edited map files.");
        AddPathRow(table, 2, "DIF directory", _diffDirectory, "Select an existing DIF patch directory.");
        AddPathRow(table, 3, "Output directory", _outputDirectory, "Select where future operation results will be written.");

        var mapRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, AutoSize = true };
        mapRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        mapRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        mapRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        mapRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 225));
        mapRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        mapRow.Controls.Add(new Label { Text = "Discovered map", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        _mapSelector.Anchor = AnchorStyles.Left;
        _mapSelector.SelectedIndexChanged += async (_, _) =>
        {
            if (_initializing || _mapSelector.SelectedItem is not MapOption option) return;
            _settings.SelectedMapId = option.MapId;
            LoadDimensionsForMap(option.MapId);
            ResetWorkflow();
            await SaveSettingsAsync();
        };
        _dimensionsSelector.SelectedIndexChanged += async (_, _) => await SelectDimensionsAsync();
        _terrainCheckBox.CheckedChanged += (_, _) => ResetWorkflow();
        _staticsCheckBox.CheckedChanged += (_, _) => ResetWorkflow();
        mapRow.Controls.Add(_mapSelector, 1, 0);
        mapRow.Controls.Add(new Label { Text = "Dimensions", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 0);
        mapRow.Controls.Add(_dimensionsSelector, 3, 0);
        var options = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false };
        options.Controls.Add(_terrainCheckBox);
        options.Controls.Add(_staticsCheckBox);
        mapRow.Controls.Add(options, 4, 0);
        table.Controls.Add(mapRow, 0, 4);
        table.SetColumnSpan(mapRow, 3);
        group.Controls.Add(table);
        return group;
    }

    private Control BuildOperationsPanel()
    {
        var group = new GroupBox { Text = "Operations — complete each step in order", Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        var operations = new[] { "1. Generate DIF", "2. Inspect DIF", "3. Verify DIF", "4. Apply DIF", "5. Rebase DIF" };
        for (var index = 0; index < operations.Length; index++)
        {
            var stepIndex = index;
            var button = new Button { Text = operations[index], Enabled = false, AutoSize = true, Height = 34, Margin = new Padding(4) };
            _operationButtons[index] = button;
            button.Click += async (_, _) => await RunWorkflowStepAsync(stepIndex);
            buttons.Controls.Add(button);
        }

        _cancelButton.Click += (_, _) => _operationCancellation?.Cancel();
        _restartWorkflowButton.Click += (_, _) => RestartWorkflow();
        var options = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(2, 4, 2, 0) };
        options.Controls.Add(_replaceOriginalCheckBox);
        options.Controls.Add(_cancelButton);
        options.Controls.Add(_restartWorkflowButton);
        _workflowNote.Text = "Each successful step unlocks the next one. Rebase creates a new patch and returns the workflow to inspection.";
        group.Controls.Add(_workflowNote);
        group.Controls.Add(options);
        group.Controls.Add(buttons);
        return group;
    }

    private MenuStrip BuildMenu()
    {
        var menu = new MenuStrip();
        var settingsMenu = new ToolStripMenuItem("Settings");
        settingsMenu.Click += async (_, _) => await ShowSettingsAsync();
        var helpMenu = new ToolStripMenuItem("Help");
        var checkUpdates = new ToolStripMenuItem("Check for Updates");
        checkUpdates.Click += async (_, _) => await CheckForUpdatesAsync(showCurrentVersion: true);
        var about = new ToolStripMenuItem("About");
        about.Click += (_, _) => ShowAbout();
        helpMenu.DropDownItems.Add(checkUpdates);
        helpMenu.DropDownItems.Add(new ToolStripSeparator());
        helpMenu.DropDownItems.Add(about);
        menu.Items.Add(settingsMenu);
        menu.Items.Add(helpMenu);
        return menu;
    }

    private void AddPathRow(TableLayoutPanel table, int row, string label, TextBox textBox, string description)
    {
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        textBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        textBox.Margin = new Padding(3, 6, 3, 6);
        textBox.AccessibleDescription = description;
        table.Controls.Add(textBox, 1, row);
        var button = new Button { Text = "Browse...", Dock = DockStyle.Fill, Tag = textBox, AccessibleDescription = description };
        button.Click += async (_, _) => await BrowseDirectoryAsync((TextBox)button.Tag!);
        table.Controls.Add(button, 2, row);
    }

    private async Task InitializeAsync()
    {
        try
        {
            _settings = await _settingsStore.LoadAsync();
            _originalDirectory.Text = _settings.OriginalDirectory;
            _modifiedDirectory.Text = _settings.ModifiedDirectory;
            _diffDirectory.Text = _settings.DiffDirectory;
            _outputDirectory.Text = _settings.OutputDirectory;
            RefreshMapList();
            AppendLog("Application ready. Select a directory to discover map files.");
        }
        catch (Exception exception)
        {
            AppendLog($"Settings could not be loaded: {exception.Message}");
        }
        finally
        {
            _initializing = false;
        }
    }

    private async Task BrowseDirectoryAsync(TextBox target)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = target.AccessibleDescription ?? string.Empty,
            UseDescriptionForTitle = true,
            ShowNewFolderButton = target == _outputDirectory,
            SelectedPath = Directory.Exists(target.Text) ? target.Text : string.Empty
        };

        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        target.Text = dialog.SelectedPath;
        switch (target)
        {
            case var _ when target == _originalDirectory:
                _settings.OriginalDirectory = target.Text;
                break;
            case var _ when target == _modifiedDirectory:
                _settings.ModifiedDirectory = target.Text;
                break;
            case var _ when target == _diffDirectory:
                _settings.DiffDirectory = target.Text;
                break;
            case var _ when target == _outputDirectory:
                _settings.OutputDirectory = target.Text;
                break;
        }

        await SaveSettingsAsync();
        if (target != _outputDirectory) RefreshMapList(target.Text);
        ResetWorkflow();
    }

    private void RefreshMapList(string? preferredDirectory = null)
    {
        var directories = new[]
        {
            preferredDirectory,
            _originalDirectory.Text,
            _modifiedDirectory.Text,
            _diffDirectory.Text
        };

        var discoveredById = new SortedDictionary<int, Dictionary<MapFileKind, string>>();
        foreach (var directory in directories.OfType<string>().Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(directory)) continue;
            try
            {
                foreach (var map in MapDiscovery.Discover(directory))
                {
                    if (!discoveredById.TryGetValue(map.MapId, out var files))
                        discoveredById.Add(map.MapId, files = new Dictionary<MapFileKind, string>());
                    foreach (var (kind, path) in map.Files) files.TryAdd(kind, path);
                }
            }
            catch (IOException exception)
            {
                AppendLog($"Map discovery failed: {exception.Message}");
            }

        }
        var discovered = discoveredById.Select(pair => new DiscoveredMap(pair.Key, pair.Value)).ToArray();

        var previouslySelected = _mapSelector.SelectedItem is MapOption selected ? selected.MapId : _settings.SelectedMapId;
        _mapSelector.BeginUpdate();
        _mapSelector.Items.Clear();
        foreach (var map in discovered)
        {
            _mapSelector.Items.Add(new MapOption(map.MapId, map.Files.Count));
        }
        _mapSelector.EndUpdate();

        var matchingIndex = previouslySelected is null
            ? -1
            : _mapSelector.Items.Cast<MapOption>().ToList().FindIndex(option => option.MapId == previouslySelected);
        if (matchingIndex >= 0) _mapSelector.SelectedIndex = matchingIndex;
        else if (_mapSelector.Items.Count > 0) _mapSelector.SelectedIndex = 0;

        if (discovered.Length == 0)
        {
            _statusLabel.Text = "No map files discovered";
            AppendLog("No supported MUL or DIF filenames were found in the selected directories.");
        }
        else
        {
            _statusLabel.Text = $"Discovered {discovered.Length} map identifier(s)";
            AppendLog($"Discovered map identifiers: {string.Join(", ", discovered.Select(map => map.MapId))}.");
        }
        if (_mapSelector.SelectedItem is MapOption option) LoadDimensionsForMap(option.MapId);
        RefreshOperationState();
    }

    private async Task SelectDimensionsAsync()
    {
        if (_loadingDimensions || _mapSelector.SelectedItem is not MapOption map || _dimensionsSelector.SelectedItem is not MapDimensionOption option) return;
        if (option.IsCustom && option.Dimensions is null)
        {
            using var dialog = new MapDimensionsDialog(_selectedDimensions);
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                LoadDimensionsForMap(map.MapId);
                return;
            }
            option = new MapDimensionOption($"Custom — {dialog.Dimensions.WidthTiles} x {dialog.Dimensions.HeightTiles}", dialog.Dimensions, true);
            _loadingDimensions = true;
            _dimensionsSelector.Items.Insert(_dimensionsSelector.Items.Count - 1, option);
            _dimensionsSelector.SelectedItem = option;
            _loadingDimensions = false;
        }

        _selectedDimensions = option.Dimensions;
        if (_selectedDimensions is not null)
        {
            _settings.MapSizes ??= [];
            _settings.MapSizes[map.MapId] = new SavedMapSize
            {
                WidthTiles = _selectedDimensions.WidthTiles,
                HeightTiles = _selectedDimensions.HeightTiles
            };
            await SaveSettingsAsync();
        }
        ResetWorkflow();
    }

    private void LoadDimensionsForMap(int mapId)
    {
        _loadingDimensions = true;
        _dimensionsSelector.BeginUpdate();
        _dimensionsSelector.Items.Clear();
        _dimensionsSelector.Items.Add(new MapDimensionOption("Select map size...", null));
        foreach (var preset in MapSizePreset.Standard)
            _dimensionsSelector.Items.Add(new MapDimensionOption($"{preset.Name} — {preset.WidthTiles} x {preset.HeightTiles}", preset.Dimensions));
        _dimensionsSelector.Items.Add(new MapDimensionOption("Custom dimensions...", null, true));

        _selectedDimensions = null;
        MapDimensions? saved = null;
        _settings.MapSizes ??= [];
        if (_settings.MapSizes.TryGetValue(mapId, out var savedSize) && savedSize.WidthTiles > 0 && savedSize.HeightTiles > 0)
        {
            try { saved = MapDimensions.Create(savedSize.WidthTiles, savedSize.HeightTiles); }
            catch (ArgumentException) { AppendLog($"Saved map dimensions for map {mapId} are invalid and were ignored."); }
        }
        saved ??= DetectTerrainDimensions(mapId);
        if (saved is not null)
        {
            var matching = _dimensionsSelector.Items.Cast<MapDimensionOption>()
                .FirstOrDefault(candidate => candidate.Dimensions == saved);
            if (matching is null)
            {
                matching = new MapDimensionOption($"Custom — {saved.WidthTiles} x {saved.HeightTiles}", saved, true);
                _dimensionsSelector.Items.Insert(_dimensionsSelector.Items.Count - 1, matching);
            }
            _dimensionsSelector.SelectedItem = matching;
            _selectedDimensions = saved;
        }
        else
        {
            _dimensionsSelector.SelectedIndex = 0;
        }
        _dimensionsSelector.EndUpdate();
        _loadingDimensions = false;
        RefreshOperationState();
    }

    private MapDimensions? DetectTerrainDimensions(int mapId)
    {
        foreach (var directory in new[] { _originalDirectory.Text, _modifiedDirectory.Text })
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            var path = Path.Combine(directory, $"map{mapId}.mul");
            if (!File.Exists(path)) continue;

            long fileLength;
            try
            {
                fileLength = new FileInfo(path).Length;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var dimensions in StandardDimensionsForMap(mapId))
            {
                var expectedLength = checked(dimensions.BlockCount * TerrainMapReader.BlockSize);
                if (fileLength == expectedLength) return dimensions;
            }
        }

        return null;
    }

    private static IReadOnlyList<MapDimensions> StandardDimensionsForMap(int mapId) => mapId switch
    {
        0 or 1 => [MapDimensions.Create(6144, 4096), MapDimensions.Create(7168, 4096)],
        2 => [MapDimensions.Create(2304, 1600)],
        3 => [MapDimensions.Create(2560, 2048)],
        4 => [MapDimensions.Create(1448, 1448)],
        5 => [MapDimensions.Create(1280, 4096)],
        _ => []
    };

    private void ResetWorkflow()
    {
        _workflowStage = 0;
        RefreshOperationState();
    }

    private void RestartWorkflow()
    {
        if (_isBusy || _workflowStage == 0) return;
        _workflowStage = 0;
        AppendLog("Workflow restarted from step 1. Existing DIF and output files were not changed.");
        RefreshOperationState();
    }

    private void RefreshOperationState()
    {
        if (_isBusy)
        {
            foreach (var button in _operationButtons) button.Enabled = false;
            _restartWorkflowButton.Enabled = false;
            return;
        }

        var patchTypes = SelectedPatchTypes();
        var mapId = (_mapSelector.SelectedItem as MapOption)?.MapId;
        var dimensions = _selectedDimensions;
        var originalReady = mapId.HasValue && dimensions is not null && Directory.Exists(_originalDirectory.Text);
        var modifiedReady = mapId.HasValue && dimensions is not null && Directory.Exists(_modifiedDirectory.Text);
        var diffReady = !string.IsNullOrWhiteSpace(_diffDirectory.Text);
        var outputIsSeparate = !string.IsNullOrWhiteSpace(_outputDirectory.Text) && !SameDirectory(_outputDirectory.Text, _originalDirectory.Text);
        _operationButtons[0].Enabled = _workflowStage == 0 && patchTypes != MapPatchTypes.None && originalReady && modifiedReady && diffReady && CanGenerateInputs(mapId!.Value, dimensions!, patchTypes);
        _operationButtons[1].Enabled = _workflowStage == 1 && mapId.HasValue && dimensions is not null && Directory.Exists(_diffDirectory.Text) && HasSelectedPatchFiles(mapId.Value, patchTypes);
        _operationButtons[2].Enabled = _workflowStage == 2 && mapId.HasValue && dimensions is not null && Directory.Exists(_originalDirectory.Text) && Directory.Exists(_diffDirectory.Text);
        _operationButtons[3].Enabled = _workflowStage == 3 && mapId.HasValue && dimensions is not null && Directory.Exists(_originalDirectory.Text) && Directory.Exists(_diffDirectory.Text) &&
                                         (_replaceOriginalCheckBox.Checked || outputIsSeparate);
        _operationButtons[4].Enabled = _workflowStage == 4 && patchTypes != MapPatchTypes.None && originalReady && modifiedReady && diffReady;
        _restartWorkflowButton.Enabled = _workflowStage > 0;
        _restartWorkflowButton.AccessibleDescription = _restartWorkflowButton.Enabled
            ? "Return to step 1 without changing existing DIF or output files."
            : "Available after a workflow step completes.";
        _operationButtons[0].AccessibleDescription = _operationButtons[0].Enabled ? "Compare the original and modified maps and generate DIF files." : "Select valid map folders, map size, and at least one patch type.";
        _operationButtons[1].AccessibleDescription = _operationButtons[1].Enabled ? "Inspect the generated DIF files." : "Available after DIF generation succeeds.";
        _operationButtons[2].AccessibleDescription = _operationButtons[2].Enabled ? "Validate the patch and compare it with the modified map." : "Available after inspection succeeds.";
        _operationButtons[3].AccessibleDescription = _operationButtons[3].Enabled ? "Apply the verified patch to a separate output directory or replace the originals with a backup." : "Available after verification succeeds.";
        _operationButtons[4].AccessibleDescription = _operationButtons[4].Enabled ? "Create an incremental or consolidated DIF from a validated baseline." : "Available after applying the patch.";
        _workflowNote.Text = _workflowStage switch
        {
            0 when mapId is null => "Select an available map identifier.",
            0 when dimensions is null => "Select standard or custom map dimensions before processing.",
            0 when patchTypes == MapPatchTypes.None => "Select Terrain, Statics, or both.",
            0 when !originalReady || !modifiedReady || !diffReady => "Select valid original, modified, and DIF directories.",
            0 when !CanGenerateInputs(mapId!.Value, dimensions!, patchTypes) => "The selected MUL files are missing or their lengths do not match these dimensions.",
            3 when !_replaceOriginalCheckBox.Checked && !outputIsSeparate => "Choose a separate output directory or enable explicit replacement of the original files.",
            0 => "Step 1 is ready: generate the DIF files.",
            1 => "Step 1 completed: inspect the generated DIF files.",
            2 => "Step 2 completed: verify the patch structure and content.",
            3 => "Step 3 completed: apply the verified patch.",
            _ => "Step 4 completed: rebase incrementally or create a consolidated patch."
        };
    }

    private bool CanGenerateInputs(int mapId, MapDimensions dimensions, MapPatchTypes patchTypes)
    {
        try
        {
            if (patchTypes.HasFlag(MapPatchTypes.Terrain))
            {
                DifGenerator.ValidateTerrainLength(Path.Combine(_originalDirectory.Text, $"map{mapId}.mul"), dimensions);
                DifGenerator.ValidateTerrainLength(Path.Combine(_modifiedDirectory.Text, $"map{mapId}.mul"), dimensions);
            }
            if (patchTypes.HasFlag(MapPatchTypes.Statics))
            {
                foreach (var directory in new[] { _originalDirectory.Text, _modifiedDirectory.Text })
                {
                    if (!File.Exists(Path.Combine(directory, $"staidx{mapId}.mul")) || !File.Exists(Path.Combine(directory, $"statics{mapId}.mul"))) return false;
                }
            }
            return true;
        }
        catch (InvalidDataException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private bool HasSelectedPatchFiles(int mapId, MapPatchTypes patchTypes)
    {
        var terrain = File.Exists(Path.Combine(_diffDirectory.Text, $"mapdif{mapId}.mul")) || File.Exists(Path.Combine(_diffDirectory.Text, $"mapdifl{mapId}.mul"));
        var statics = File.Exists(Path.Combine(_diffDirectory.Text, $"stadif{mapId}.mul")) || File.Exists(Path.Combine(_diffDirectory.Text, $"stadifi{mapId}.mul")) || File.Exists(Path.Combine(_diffDirectory.Text, $"stadifl{mapId}.mul"));
        return (patchTypes.HasFlag(MapPatchTypes.Terrain) && terrain) || (patchTypes.HasFlag(MapPatchTypes.Statics) && statics);
    }

    private MapPatchTypes SelectedPatchTypes() =>
        (_terrainCheckBox.Checked ? MapPatchTypes.Terrain : MapPatchTypes.None) |
        (_staticsCheckBox.Checked ? MapPatchTypes.Statics : MapPatchTypes.None);

    private static bool SameDirectory(string left, string right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        try
        {
            var leftFull = Path.GetFullPath(left);
            var rightFull = Path.GetFullPath(right);
            var leftRoot = Path.GetPathRoot(leftFull);
            var rightRoot = Path.GetPathRoot(rightFull);
            if (leftRoot is not null && leftFull.Length > leftRoot.Length) leftFull = leftFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (rightRoot is not null && rightFull.Length > rightRoot.Length) rightFull = rightFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return leftFull.Equals(rightFull, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private MapPatchRequest CurrentRequest(string? originalDirectory = null) => new(
        originalDirectory ?? _originalDirectory.Text,
        _modifiedDirectory.Text,
        _diffDirectory.Text,
        ((MapOption)_mapSelector.SelectedItem!).MapId,
        _selectedDimensions ?? throw new InvalidOperationException("Select map dimensions first."),
        SelectedPatchTypes());

    private async Task RunWorkflowStepAsync(int step)
    {
        if (_isBusy || step != _workflowStage) return;
        var request = CurrentRequest();
        switch (step)
        {
            case 0:
            {
                var existing = PatchOutputNames(request).Where(name => File.Exists(Path.Combine(request.DiffDirectory, name))).ToArray();
                var overwrite = existing.Length > 0;
                if (overwrite && MessageBox.Show(this,
                        $"These generated patch files already exist and will be replaced after staging and validation:\n\n{string.Join("\n", existing)}\n\nContinue?",
                        "Replace existing DIF files", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                await RunLongOperationAsync("Generating DIF...",
                    (progress, token) => DifGenerator.Generate(request, overwriteExisting: overwrite, progress: progress, cancellationToken: token),
                    result =>
                    {
                        AppendOperationResult(result);
                        _workflowStage = 1;
                    });
                break;
            }
            case 1:
                await InspectWorkflowAsync(request);
                break;
            case 2:
                await VerifyWorkflowAsync(request);
                break;
            case 3:
                await ApplyWorkflowAsync(request);
                break;
            case 4:
                await RebaseWorkflowAsync(request);
                break;
        }
        RefreshOperationState();
    }

    private async Task InspectWorkflowAsync(MapPatchRequest request)
    {
        await RunLongOperationAsync("Inspecting DIF...",
            (progress, token) =>
            {
                token.ThrowIfCancellationRequested();
                return DifInspector.Inspect(request.DiffDirectory, request.MapId, request.Dimensions, request.PatchTypes, token, progress);
            },
            report =>
            {
                foreach (var validation in report.ValidationResults) AppendLog(validation);
                foreach (var file in report.Files) AppendLog(file);
                AppendLog($"Inspection found {report.Entries.Count:N0} patch block(s), including {report.Entries.Count(entry => entry.IsEmpty):N0} emptied static block(s).");
                foreach (var entry in report.Entries.Take(500))
                    AppendLog($"{entry.PatchType} block {entry.BlockIndex} — block {entry.BlockX},{entry.BlockY} — approx. map tile {entry.MapTileX},{entry.MapTileY} — static records {entry.StaticRecordCount}{(entry.IsEmpty ? " (empty)" : string.Empty)}.");
                if (report.Entries.Count > 500) AppendLog("The log shows the first 500 entries; the exported report contains every patch block.");
                _workflowStage = 2;
                OfferInspectionExport(report);
            });
    }

    private void OfferInspectionExport(MapInspectionReport report)
    {
        var choice = MessageBox.Show(this, "Save the inspection report? Yes: CSV, No: plain text, Cancel: keep it in the processing log.",
            "Export inspection report", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (choice == DialogResult.Cancel) return;
        using var dialog = new SaveFileDialog
        {
            Filter = choice == DialogResult.Yes ? "CSV report (*.csv)|*.csv" : "Text report (*.txt)|*.txt",
            FileName = $"map{report.MapId}-dif-inspection.{(choice == DialogResult.Yes ? "csv" : "txt")}",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (choice == DialogResult.Yes) DifInspector.ExportCsv(report, dialog.FileName);
        else DifInspector.ExportText(report, dialog.FileName);
        AppendLog($"Inspection report saved to {dialog.FileName}.");
    }

    private async Task VerifyWorkflowAsync(MapPatchRequest request)
    {
        var expectedDirectory = ExpectedModifiedMapAvailable(request) ? request.ModifiedDirectory : null;
        await RunLongOperationAsync("Verifying DIF...",
            (progress, token) => DifVerifier.Verify(request.OriginalDirectory, request.DiffDirectory, expectedDirectory,
                request.MapId, request.Dimensions, request.PatchTypes, token, progress),
            result =>
            {
                foreach (var validation in result.ValidationResults) AppendLog(validation);
                foreach (var warning in result.Warnings) AppendLog($"Warning: {warning}");
                if (result.TerrainMismatches > 0 || result.StaticMismatches > 0)
                {
                    AppendLog($"Verification failed: terrain mismatches {result.TerrainMismatches:N0}; static mismatches {result.StaticMismatches:N0}.");
                    MessageBox.Show(this, "Verification found content mismatches. Apply DIF remains locked until the inputs are corrected and verification succeeds.",
                        "DIF verification failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                AppendLog("Verification succeeded.");
                _workflowStage = 3;
            });
    }

    private async Task ApplyWorkflowAsync(MapPatchRequest request)
    {
        IReadOnlyList<string>? baselineWarnings = null;
        await RunLongOperationAsync("Checking DIF baseline...",
            (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                return DifApplier.GetBaselineWarnings(request.OriginalDirectory, request.DiffDirectory, request.MapId, request.PatchTypes, token);
            },
            warnings => baselineWarnings = warnings);
        if (baselineWarnings is null) return;
        if (baselineWarnings.Count > 0 && MessageBox.Show(this,
                "Baseline validation returned warnings:\n\n" + string.Join("\n", baselineWarnings) + "\n\nContinue only if this source map is the intended base.",
                "Confirm DIF baseline", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

        var replacement = _replaceOriginalCheckBox.Checked;
        if (replacement && MessageBox.Show(this,
                $"Replace the original map files in:\n{request.OriginalDirectory}\n\nA dated backup folder will be kept in the same directory. Continue?",
                "Replace original map files", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var destination = replacement ? request.OriginalDirectory : _outputDirectory.Text;
        var existing = AppliedOutputNames(request).Where(name => File.Exists(Path.Combine(destination, name))).ToArray();
        var overwrite = replacement || existing.Length > 0;
        if (!replacement && existing.Length > 0 && MessageBox.Show(this,
                $"Merged output files already exist and will be replaced after validation:\n\n{string.Join("\n", existing)}\n\nContinue?",
                "Replace merged output", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

        await RunLongOperationAsync("Applying DIF...",
            (progress, token) => DifApplier.Apply(request, destination, overwriteExisting: overwrite, replaceOriginalFiles: replacement,
                allowBaselineMismatch: baselineWarnings.Count > 0, progress: progress, cancellationToken: token),
            result =>
            {
                AppendOperationResult(result);
                _workflowStage = 4;
            });
    }

    private async Task RebaseWorkflowAsync(MapPatchRequest request)
    {
        var choice = MessageBox.Show(this,
            "Choose the rebase type. Yes: incremental patch from an intermediate map (B → C). No: consolidated patch from the original map (A → C). Cancel: stop.",
            "Rebase DIF", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (choice == DialogResult.Cancel) return;
        var mode = choice == DialogResult.Yes ? DifRebaseMode.Incremental : DifRebaseMode.Consolidated;
        var baselineDirectory = request.OriginalDirectory;
        if (mode == DifRebaseMode.Incremental)
        {
            using var folder = new FolderBrowserDialog
            {
                Description = "Select the intermediate map B that the existing incremental DIF was generated from.",
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(request.ModifiedDirectory) ? request.ModifiedDirectory : request.OriginalDirectory
            };
            if (folder.ShowDialog(this) != DialogResult.OK) return;
            baselineDirectory = folder.SelectedPath;
        }
        request = CurrentRequest(baselineDirectory);
        IReadOnlyList<string>? conflicts = null;
        await RunLongOperationAsync("Checking rebase ancestry...",
            (_, token) => DifRebaser.FindConflicts(request, mode, token),
            result => conflicts = result);
        if (conflicts is null) return;
        if (conflicts.Count > 0 && MessageBox.Show(this,
                "Rebase ancestry checks found conflicts or missing metadata:\n\n" + string.Join("\n", conflicts) + "\n\nContinue and replace the patch set?",
                "Confirm rebase", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var existing = PatchOutputNames(request).Where(name => File.Exists(Path.Combine(request.DiffDirectory, name))).ToArray();
        var overwrite = existing.Length > 0;
        if (overwrite && MessageBox.Show(this, "Rebase will replace the current DIF files after staging and validation. Continue?",
                "Replace current DIF files", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        await RunLongOperationAsync(mode == DifRebaseMode.Incremental ? "Rebasing incremental DIF..." : "Rebasing consolidated DIF...",
            (progress, token) => DifRebaser.Rebase(request, mode, overwriteExisting: overwrite, allowConflicts: conflicts.Count > 0,
                progress: progress, cancellationToken: token),
            result =>
            {
                AppendOperationResult(result);
                AppendLog($"Patch type: {mode.ToString().ToLowerInvariant()}.");
                _workflowStage = 1;
            });
        if (mode == DifRebaseMode.Incremental && _workflowStage == 1)
        {
            _originalDirectory.Text = baselineDirectory;
            _settings.OriginalDirectory = baselineDirectory;
            await SaveSettingsAsync();
            RefreshOperationState();
        }
    }

    private async Task RunLongOperationAsync<T>(string status,
        Func<IProgress<MapOperationProgress>, CancellationToken, T> operation, Action<T> onSuccess)
    {
        if (_isBusy) return;
        var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        var cancellationToken = cancellation.Token;
        SetBusy(true, status);
        var progress = new Progress<MapOperationProgress>(value =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            _statusLabel.Text = value.Message;
            _workflowNote.Text = value.Message;
            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.Maximum = 1000;
            _progressBar.Value = value.Total <= 0 ? 0 : (int)Math.Clamp(value.Completed * 1000 / value.Total, 0, 1000);
        });
        try
        {
            var result = await Task.Run(() => operation(progress, cancellationToken), cancellationToken);
            if (!IsDisposed && IsHandleCreated) onSuccess(result);
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed) AppendLog("Operation cancelled. Temporary output was discarded.");
        }
        catch (Exception exception)
        {
            if (!IsDisposed)
            {
                AppendLog($"Operation failed: {exception.Message}");
                MessageBox.Show(this, exception.Message, "Operation failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            cancellation.Dispose();
            if (ReferenceEquals(_operationCancellation, cancellation)) _operationCancellation = null;
            if (!IsDisposed && IsHandleCreated) SetBusy(false, "Ready");
        }
    }

    private void AppendOperationResult(MapOperationResult result)
    {
        AppendLog($"Map {result.MapId}: examined {result.ExaminedBlocks:N0} block(s), changed terrain {result.ChangedTerrainBlocks:N0}, changed statics {result.ChangedStaticBlocks:N0}, emptied static blocks {result.EmptiedStaticBlocks:N0}.");
        AppendLog($"Processing time: {result.Duration.TotalSeconds:F1} seconds.");
        foreach (var file in result.OutputFiles) AppendLog($"Output: {file} ({new FileInfo(file).Length:N0} bytes)");
        foreach (var warning in result.Warnings) AppendLog($"Warning: {warning}");
    }

    private bool ExpectedModifiedMapAvailable(MapPatchRequest request)
    {
        if (!Directory.Exists(request.ModifiedDirectory)) return false;
        if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain) && !File.Exists(Path.Combine(request.ModifiedDirectory, $"map{request.MapId}.mul"))) return false;
        if (request.PatchTypes.HasFlag(MapPatchTypes.Statics) &&
            (!File.Exists(Path.Combine(request.ModifiedDirectory, $"staidx{request.MapId}.mul")) || !File.Exists(Path.Combine(request.ModifiedDirectory, $"statics{request.MapId}.mul")))) return false;
        return true;
    }

    private static IReadOnlyList<string> PatchOutputNames(MapPatchRequest request)
    {
        var files = new List<string>();
        if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain))
        {
            files.Add($"mapdif{request.MapId}.mul");
            files.Add($"mapdifl{request.MapId}.mul");
            files.Add($"zhimultoolkit-map{request.MapId}-terrain.json");
        }
        if (request.PatchTypes.HasFlag(MapPatchTypes.Statics))
        {
            files.Add($"stadif{request.MapId}.mul");
            files.Add($"stadifi{request.MapId}.mul");
            files.Add($"stadifl{request.MapId}.mul");
            files.Add($"zhimultoolkit-map{request.MapId}-statics.json");
        }
        return files;
    }

    private static IReadOnlyList<string> AppliedOutputNames(MapPatchRequest request)
    {
        var files = new List<string>();
        if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain)) files.Add($"map{request.MapId}.mul");
        if (request.PatchTypes.HasFlag(MapPatchTypes.Statics))
        {
            files.Add($"staidx{request.MapId}.mul");
            files.Add($"statics{request.MapId}.mul");
        }
        return files;
    }

    private async Task SaveSettingsAsync()
    {
        try
        {
            await _settingsStore.SaveAsync(_settings);
        }
        catch (Exception exception)
        {
            AppendLog($"Settings could not be saved: {exception.Message}");
        }
    }

    private async Task ShowSettingsAsync()
    {
        using var dialog = new SettingsForm(_settings.CheckForUpdatesAtStartup);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _settings.CheckForUpdatesAtStartup = dialog.CheckForUpdatesAtStartup;
        await SaveSettingsAsync();
    }

    private async Task CheckForUpdatesAtStartupAsync()
    {
        if (!_settings.CheckForUpdatesAtStartup) return;
        await CheckForUpdatesAsync(showCurrentVersion: false);
    }

    private async Task CheckForUpdatesAsync(bool showCurrentVersion)
    {
        if (!GitHubReleaseClient.IsRepositoryName(_githubRepository))
        {
            if (showCurrentVersion)
            {
                MessageBox.Show(this,
                    "Update checks are not configured for this build. Set GitHubRepository=OWNER/REPOSITORY when building the application.",
                    "Check for Updates", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return;
        }

        SetBusy(true, "Checking for updates...");
        try
        {
            var update = await _updateChecker.CheckAsync(_githubRepository!, GetApplicationVersion());
            if (update is not null)
            {
                var answer = MessageBox.Show(this,
                    $"Version {update.Version} is available.\n\nThe signed release manifest was verified.\nSHA-256: {update.Sha256}\n\nOpen the release page? This build does not download or install updates automatically.",
                    "Update Available", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (answer == DialogResult.Yes)
                {
                    Process.Start(new ProcessStartInfo(update.ReleaseUri.AbsoluteUri) { UseShellExecute = true });
                }
            }
            else if (showCurrentVersion)
            {
                MessageBox.Show(this, "You are using the latest stable version.", "Check for Updates",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidDataException or FormatException)
        {
            AppendLog($"Update check failed; the application will continue normally: {exception.Message}");
            if (showCurrentVersion)
            {
                MessageBox.Show(this, $"The update check failed.\n\n{exception.Message}", "Check for Updates",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            SetBusy(false, "Ready");
        }
    }

    private void ShowAbout()
    {
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? Application.ProductVersion;
        MessageBox.Show(this, $"ZHI MUL Toolkit\nVersion {version}\n\nCopyright (c) 2026 DemonRokZHI\nLicensed under the MIT License.",
            "About ZHI MUL Toolkit", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void AppendLog(string message)
    {
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        _log.SelectionStart = _log.TextLength;
        _log.ScrollToCaret();
    }

    private void SetBusy(bool busy, string status)
    {
        _isBusy = busy;
        _statusLabel.Text = status;
        if (busy) _workflowNote.Text = status;
        _progressBar.Style = busy ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
        _progressBar.Maximum = 1000;
        _progressBar.Value = 0;
        _cancelButton.Enabled = busy && _operationCancellation is not null;
        if (busy)
        {
            foreach (var button in _operationButtons) button.Enabled = false;
        }
        else
        {
            RefreshOperationState();
        }
    }

    private static TextBox CreatePathBox() => new() { ReadOnly = true, Dock = DockStyle.Fill };

    private static string GetApplicationVersion()
    {
        var version = Assembly.GetExecutingAssembly()
                          .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? Application.ProductVersion;
        var metadataSeparator = version.IndexOf('+');
        if (metadataSeparator >= 0) version = version[..metadataSeparator];

        if (System.Version.TryParse(version, out var numericVersion) && numericVersion.Revision >= 0)
        {
            version = $"{numericVersion.Major}.{numericVersion.Minor}.{numericVersion.Build}";
        }

        return version;
    }

    private static string? ReadGitHubRepository() => Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == "GitHubRepository")?.Value;

    private sealed record MapOption(int MapId, int FileCount)
    {
        public override string ToString() => $"Map {MapId} ({FileCount} files)";
    }

    private sealed record MapDimensionOption(string Name, MapDimensions? Dimensions, bool IsCustom = false)
    {
        public override string ToString() => Name;
    }
}

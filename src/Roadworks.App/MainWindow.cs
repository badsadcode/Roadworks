using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Roadworks.Editing;
using Roadworks.Export;
using Roadworks.Osm;
using Roadworks.Recipes;

namespace Roadworks.App;

/// <summary>The editor's window: tools on the left, the map in the middle, what is selected on the right.</summary>
public sealed class MainWindow : Window
{
    public MapView Map { get; } = new();
    private readonly StackPanel _properties = new() { Spacing = 6, Margin = new Thickness(12) };
    private readonly TextBlock _status = new() { Margin = new Thickness(10, 5), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _place = new() { Margin = new Thickness(10, 5), HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Dictionary<Tool, ToggleButton> _tools = [];
    private readonly ComboBox _roadType = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 500 };
    private Document _document = new();
    private int _built = -1;
    private bool _building;
    /// <summary>Set once the map shows the document as it is now.</summary>
    public bool UpToDate => !_building && _built == _document.Version;

    public MainWindow()
    {
        Width = 1360; Height = 820;
        Background = new SolidColorBrush(Color.FromRgb(24, 32, 28));
        var left = new StackPanel { Spacing = 4, Margin = new Thickness(10), Width = 190 };
        left.Children.Add(Heading("Tools"));
        foreach (var (tool, text) in new[] { (Tool.Select, "Select and move  (V)"), (Tool.Road, "Road  (R)"), (Tool.Square, "Square  (3)"), (Tool.CarPark, "Car park  (4)"), (Tool.Green, "Grass  (5)"), (Tool.Crossing, "Crossing  (6)"), (Tool.KerbDrop, "Lowered kerb  (7)") })
        {
            var b = new ToggleButton { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, IsChecked = tool == Tool.Select, Focusable = false };
            b.Click += (_, _) => { Map.Use(tool); Map.Focus(); };
            _tools[tool] = b;
            left.Children.Add(b);
        }
        left.Children.Add(Heading("New roads"));
        left.Children.Add(_roadType);
        _roadType.SelectionChanged += (_, _) => { if (_roadType.SelectedItem is ComboBoxItem { Tag: string id }) Map.RoadType = id; };
        left.Children.Add(Check("One smooth curve", false, v => Map.Smooth = v));
        left.Children.Add(Check("Driveway", false, v => Map.Driveway = v));
        left.Children.Add(Choice("", Enum.GetValues<Structure>(), Structure.Ground, v => Map.Structure = v));
        left.Children.Add(new TextBlock
        {
            Text = "Click to place points; Enter or right click ends a road. Start or end on a road to join it.\n\nDouble click adds a point, Delete removes, T turns a road round.\n\nWheel: zoom. Right or middle button: move the map. F: show all.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.65, FontSize = 12, Margin = new Thickness(0, 12, 0, 0),
        });

        var bottom = new Grid { Background = new SolidColorBrush(Color.FromRgb(18, 24, 21)), ColumnDefinitions = new("*,Auto") };
        Grid.SetColumn(_place, 1);
        bottom.Children.Add(_status); bottom.Children.Add(_place);

        var menu = new Menu
        {
            ItemsSource = new[]
            {
                new MenuItem { Header = "_File", ItemsSource = new Control[]
                {
                    Command("New", "Ctrl+N", () => Load(new Document())), Command("Open…", "Ctrl+O", Open), Command("Save", "Ctrl+S", () => Save(false)), Command("Save as…", "Ctrl+Shift+S", () => Save(true)),
                    new Separator(), Command("Import OpenStreetMap data…", null, ImportOsm), Command("Export for games…", "Ctrl+E", Export),
                } },
                new MenuItem { Header = "_Edit", ItemsSource = new Control[] { Command("Undo", "Ctrl+Z", () => { _document.Undo(); Properties(); }), Command("Redo", "Ctrl+Y", () => { _document.Redo(); Properties(); }), Command("Delete", null, () => { _document.DeleteSelection(); Properties(); }), Command("Turn road round", null, _document.TurnSelection) } },
                new MenuItem { Header = "_View", ItemsSource = new Control[] { Command("Show all", null, Map.FrameAll) } },
            },
        };
        var root = new DockPanel();
        DockPanel.SetDock(menu, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom); DockPanel.SetDock(left, Dock.Left);
        var right = new ScrollViewer { Content = _properties, Width = 270 };
        DockPanel.SetDock(right, Dock.Right);
        root.Children.AddRange([menu, bottom, left, right, Map]);
        Content = root;

        Map.ToolChanged += () => { foreach (var (t, b) in _tools) b.IsChecked = t == Map.Tool; };
        Map.SelectionChanged += Properties;
        Map.PointerAt += p => _place.Text = FormattableString.Invariant($"{p.X:0.0} east, {p.Z:0.0} south");
        Map.Said += text => _status.Text = text;
        Closing += AskBeforeClosing;
        Load(new Document());
    }

    // ---- documents

    public void Load(Document document)
    {
        _document.Changed -= OnChanged;
        _document = document;
        _document.Changed += OnChanged;
        Map.Document = document;
        _built = -1;
        _roadType.ItemsSource = document.Recipe.Types.Concat(RoadTypes.All).DistinctBy(t => t.Id).Select(t => new ComboBoxItem { Content = t.Name.Length > 0 ? t.Name : t.Id, Tag = t.Id }).ToList();
        _roadType.SelectedItem = _roadType.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == Map.RoadType) ?? _roadType.Items[0];
        OnChanged();
        Properties();
        Dispatcher.UIThread.Post(Map.FrameAll, DispatcherPriority.Background);
    }

    private void OnChanged()
    {
        Title = $"{(_document.Unsaved ? "● " : "")}{(_document.Path is { } p ? System.IO.Path.GetFileName(p) : "New roads")} – Roadworks";
        if (!_building) _ = Build();
    }

    /// <summary>Builds in the background, and again as long as the document has moved on meanwhile.</summary>
    private async Task Build()
    {
        _building = true;
        while (_built != _document.Version)
        {
            var document = _document;
            int version = document.Version;
            var recipe = document.Snapshot();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var result = await Task.Run(() => Roadbuilder.Build(recipe));
                if (document != _document) continue;
                Map.Show(result);
                string remarks = result.Remarks.Count == 0 ? "" : "   ·   " + string.Join("  ", result.Remarks.Take(2)) + (result.Remarks.Count > 2 ? $"  (and {result.Remarks.Count - 2} more)" : "");
                _status.Text = FormattableString.Invariant($"{result.RoadLength:0} m of road, {result.Triangles} triangles, built in {clock.ElapsedMilliseconds} ms{remarks}");
            }
            catch (Exception e) when (e is RecipeException or InvalidOperationException or AggregateException) { if (document == _document) _status.Text = "Cannot be built as it is: " + (e.InnerException ?? e).Message; }
            if (document == _document) _built = version;
        }
        _building = false;
    }

    private bool _closing;

    private async void AskBeforeClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closing || !_document.Unsaved) return;
        e.Cancel = true;
        if (await Ask("There are changes that are not saved.", "Close without saving", "Keep editing")) { _closing = true; Close(); }
    }

    private async Task<bool> Ask(string text, string yes, string no)
    {
        var window = new Window { Title = "Roadworks", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var (a, b) = (new Button { Content = yes }, new Button { Content = no, IsDefault = true, IsCancel = true });
        a.Click += (_, _) => window.Close(true);
        b.Click += (_, _) => window.Close(false);
        window.Content = new StackPanel { Margin = new Thickness(20), Spacing = 16, Children = { new TextBlock { Text = text }, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { a, b } } } };
        return await window.ShowDialog<bool>(this);
    }

    private static readonly FilePickerFileType Recipes = new("Roadworks recipe") { Patterns = ["*.recipe.json", "*.json"] };
    private static readonly FilePickerFileType Maps = new("OpenStreetMap data (Overpass JSON)") { Patterns = ["*.osm.json", "*.json"] };

    private async void Open()
    {
        if (_document.Unsaved && !await Ask("There are changes that are not saved.", "Open another file anyway", "Stay here")) return;
        if (await PickFile("Open a recipe", Recipes) is { } path) Guard(() => Load(Document.Open(path)));
    }

    private async void ImportOsm()
    {
        if (_document.Unsaved && !await Ask("There are changes that are not saved.", "Import anyway", "Stay here")) return;
        if (await PickFile("Import OpenStreetMap data", Maps) is { } path) Guard(() => Load(new Document(OsmImport.Read(File.ReadAllText(path), System.IO.Path.GetFileName(path).Split('.')[0]))));
    }

    private async Task<string?> PickFile(string title, FilePickerFileType type) =>
        (await StorageProvider.OpenFilePickerAsync(new() { Title = title, FileTypeFilter = [type] })).FirstOrDefault()?.TryGetLocalPath();

    private async void Save(bool askWhere)
    {
        string? path = _document.Path;
        if (path == null || askWhere)
            path = (await StorageProvider.SaveFilePickerAsync(new() { Title = "Save the recipe", DefaultExtension = "recipe.json", SuggestedFileName = _document.Recipe.Name + ".recipe.json", FileTypeChoices = [Recipes] }))?.TryGetLocalPath();
        if (path != null) Guard(() => { _document.Save(path); _status.Text = "Saved."; });
    }

    private async void Export()
    {
        var folder = (await StorageProvider.OpenFolderPickerAsync(new() { Title = "Folder for the game files" })).FirstOrDefault()?.TryGetLocalPath();
        if (folder == null) return;
        _status.Text = "Exporting…";
        var recipe = _document.Snapshot();
        try
        {
            var files = await Task.Run(() => RoadFiles.Write(recipe, folder, DateTimeOffset.UtcNow));
            _status.Text = $"{files.Count} files written to {folder}";
        }
        catch (Exception e) when (e is RecipeException or IOException or UnauthorizedAccessException) { _status.Text = e.Message; }
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is RecipeException or IOException or UnauthorizedAccessException) { _status.Text = e.Message; }
    }

    // ---- what is selected

    private void Properties()
    {
        _properties.Children.Clear();
        var picked = _document.Selection.ToList();
        if (picked.Count == 0)
        {
            _properties.Children.Add(Heading("Nothing selected"));
            _properties.Children.Add(Text("Name", _document.Recipe.Name, v => _document.Do(() => _document.Recipe.Name = v)));
            return;
        }
        var roads = picked.Where(i => i.Kind is ItemKind.Road or ItemKind.Via).Select(i => i.Id).Distinct().ToList();
        if (roads.Count > 0)
        {
            var r = _document.Road(roads[0])!;
            void Each(Action<Road> change) => _document.Do(() => { foreach (string id in roads) if (_document.Road(id) is { } q) change(q); });
            _properties.Children.Add(Heading(roads.Count == 1 ? "Road " + r.Id : $"{roads.Count} roads"));
            var types = _document.Recipe.Types.Concat(RoadTypes.All).DistinctBy(t => t.Id).ToList();
            _properties.Children.Add(Choice("Type", types.Select(t => t.Id).ToArray(), r.Type, v => Each(q => q.Type = v), id => types.Find(t => t.Id == id) is { Name.Length: > 0 } t ? t.Name : id));
            _properties.Children.Add(Choice("Shape", Enum.GetValues<CurveKind>(), r.Curve, v => Each(q => q.Curve = v)));
            _properties.Children.Add(Number("Radius of bends, m", r.BendRadius, v => Each(q => q.BendRadius = v)));
            _properties.Children.Add(Choice("Runs on", Enum.GetValues<Structure>(), r.Structure, v => { Each(q => q.Structure = v); Properties(); }));
            if (r.Structure != Structure.Ground) _properties.Children.Add(Number(r.Structure == Structure.Bridge ? "Rises by, m" : "Goes down by, m", r.Rise ?? 6.5, v => Each(q => q.Rise = v)));
            _properties.Children.Add(Check("Driveway: the pavement runs across", r.Driveway, v => Each(q => q.Driveway = v)));
        }
        foreach (var id in picked.Where(i => i.Kind == ItemKind.Node).Select(i => i.Id).Take(3))
        {
            var n = _document.Node(id)!;
            void Change(Action<Node> change) => _document.Do(() => { if (_document.Node(id) is { } q) change(q); });
            _properties.Children.Add(Heading("Node " + id));
            _properties.Children.Add(Choice("Kind", Enum.GetValues<NodeKind>(), n.Kind, v => { Change(q => { q.Kind = v; q.Roundabout = v == NodeKind.Roundabout ? q.Roundabout ?? new() : null; }); Properties(); }));
            if (n.Kind == NodeKind.Roundabout)
            {
                var q = n.Roundabout ?? new();
                _properties.Children.Add(Number("Island radius, m", q.IslandRadius, v => Change(x => (x.Roundabout ??= new()).IslandRadius = v)));
                _properties.Children.Add(Number("Ring width, m", q.RingWidth, v => Change(x => (x.Roundabout ??= new()).RingWidth = v)));
                _properties.Children.Add(Number("Mouth radius, m", q.FlareRadius, v => Change(x => (x.Roundabout ??= new()).FlareRadius = v)));
            }
            else _properties.Children.Add(Number("Corner radius, m", n.CornerRadius, v => Change(x => x.CornerRadius = v)));
        }
        foreach (var id in picked.Where(i => i.Kind is ItemKind.Area or ItemKind.Corner).Select(i => i.Id).Distinct().Take(3))
        {
            var a = _document.Area(id)!;
            void Change(Action<Area> change) => _document.Do(() => { if (_document.Area(id) is { } q) change(q); });
            _properties.Children.Add(Heading("Area " + id));
            _properties.Children.Add(Choice("Kind", Enum.GetValues<AreaKind>(), a.Kind, v => { Change(q => { q.Kind = v; q.Surface = null; }); Properties(); }));
            _properties.Children.Add(Choice("Made of", Enum.GetValues<Surface>(), a.Surface ?? (a.Kind == AreaKind.Square ? Surface.Paving : a.Kind == AreaKind.CarPark ? Surface.Asphalt : Surface.Grass), v => Change(q => q.Surface = v)));
            _properties.Children.Add(Number("Closes gaps up to, m", a.Join, v => Change(q => q.Join = v)));
            _properties.Children.Add(Check("Covers roads", a.OverRoads, v => Change(q => q.OverRoads = v)));
            if (a.Kind != AreaKind.CarPark) continue;
            _properties.Children.Add(Check("Parking bays", a.Bays, v => Change(q => q.Bays = v)));
            _properties.Children.Add(Check("Open to the street beside it", a.OpenToRoad, v => Change(q => q.OpenToRoad = v)));
        }
        foreach (var i in picked.Where(i => i.Kind == ItemKind.Crossing).Take(3))
        {
            var c = _document.Recipe.Crossings[i.Index];
            _properties.Children.Add(Heading("Crossing"));
            _properties.Children.Add(Number("Width, m", c.Width, v => _document.Do(() => _document.Recipe.Crossings[i.Index].Width = v)));
            _properties.Children.Add(Check("Stripes", c.Stripes, v => _document.Do(() => _document.Recipe.Crossings[i.Index].Stripes = v)));
        }
        foreach (var i in picked.Where(i => i.Kind == ItemKind.KerbDrop).Take(3))
        {
            var k = _document.Recipe.KerbDrops[i.Index];
            _properties.Children.Add(Heading("Lowered kerb"));
            _properties.Children.Add(Number("Width, m", k.Width, v => _document.Do(() => _document.Recipe.KerbDrops[i.Index].Width = v)));
            _properties.Children.Add(Number("Height left, m", k.Height, v => _document.Do(() => _document.Recipe.KerbDrops[i.Index].Height = v)));
        }
    }

    // ---- small parts

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2), Foreground = new SolidColorBrush(Color.FromRgb(214, 245, 120)) };

    private static Control Labelled(string label, Control what)
    {
        if (label.Length == 0) return what;
        return new StackPanel { Spacing = 2, Children = { new TextBlock { Text = label, FontSize = 12, Opacity = 0.75 }, what } };
    }

    private MenuItem Command(string text, string? keys, Action action)
    {
        var item = new MenuItem { Header = text };
        item.Click += (_, _) => Guard(action);
        if (keys != null)
        {
            var gesture = KeyGesture.Parse(keys);
            item.InputGesture = gesture;
            KeyDown += (_, e) => { if (gesture.Matches(e)) { e.Handled = true; Guard(action); } };
        }
        return item;
    }

    private CheckBox Check(string text, bool value, Action<bool> set)
    {
        var box = new CheckBox { Content = text, IsChecked = value };
        box.IsCheckedChanged += (_, _) => Guard(() => set(box.IsChecked == true));
        return box;
    }

    private Control Choice<T>(string label, IReadOnlyList<T> values, T value, Action<T> set, Func<T, string>? name = null)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 500, ItemsSource = values.Select(v => name?.Invoke(v) ?? Words(v!.ToString()!)).ToList(), SelectedIndex = values.ToList().IndexOf(value) };
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) Guard(() => set(values[box.SelectedIndex])); };
        return Labelled(label, box);
    }

    private static string Words(string name) => name == nameof(NodeKind.Auto) ? "Junction, bend or end" : string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

    /// <summary>Numbers are taken over on Enter or when the field is left, and put back when they make no sense.</summary>
    private Control Number(string label, double value, Action<double> set)
    {
        string Show(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        return Text(label, Show(value), text =>
        {
            if (!double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) throw new RecipeException($"\"{text}\" is not a number.");
            // checked with the whole recipe, so that a value that cannot be built is refused here and not later
            _document.Do(() => { set(v); RecipeCheck.Check(_document.Recipe); });
            value = v;
        }, () => Show(value));
    }

    private Control Text(string label, string value, Action<string> set, Func<string>? back = null)
    {
        var box = new TextBox { Text = value };
        void Take()
        {
            if (box.Text == value) return;
            try { set(box.Text ?? ""); value = box.Text ?? ""; }
            catch (RecipeException e) { _status.Text = e.Message; box.Text = value = back?.Invoke() ?? value; }
        }
        box.LostFocus += (_, _) => Take();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Take(); Map.Focus(); e.Handled = true; } };
        return Labelled(label, box);
    }
}

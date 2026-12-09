using System.IO;

namespace Explorer3000.Models;

public sealed class AppConfig
{
    public List<Workspace> Workspaces { get; set; } = new();
    public int ActiveWorkspace { get; set; }

    /// <summary>System | Light | Dark</summary>
    public string ThemeMode { get; set; } = "System";

    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 1500;
    public double WindowHeight { get; set; } = 900;
    public bool WindowMaximized { get; set; }

    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig();
        var ws = new Workspace { Name = "Obszar Roboczy 1", Template = "3col" };
        ws.Panes.Add(PaneState.At(KnownPaths.Downloads));
        ws.Panes.Add(PaneState.At(KnownPaths.Documents));
        ws.Panes.Add(PaneState.At(KnownPaths.Desktop));
        ws.Normalize();
        cfg.Workspaces.Add(ws);
        return cfg;
    }

    public void Normalize()
    {
        if (Workspaces.Count == 0)
            Workspaces.AddRange(CreateDefault().Workspaces);
        foreach (var ws in Workspaces)
            ws.Normalize();
        ActiveWorkspace = Math.Clamp(ActiveWorkspace, 0, Workspaces.Count - 1);
        if (ThemeMode is not ("System" or "Light" or "Dark"))
            ThemeMode = "System";
        WindowWidth = Math.Max(700, WindowWidth);
        WindowHeight = Math.Max(450, WindowHeight);
    }
}

public sealed class Workspace
{
    public string Name { get; set; } = "Obszar Roboczy";
    public string Template { get; set; } = "3col";

    /// <summary>Proporcje szerokości kolumn (traktowane jako "gwiazdki" w Grid).</summary>
    public List<double> ColumnSizes { get; set; } = new();

    /// <summary>Proporcje wysokości paneli w każdej kolumnie.</summary>
    public List<List<double>> RowSizes { get; set; } = new();

    /// <summary>Panele w kolejności: kolumna po kolumnie, z góry na dół.</summary>
    public List<PaneState> Panes { get; set; } = new();

    public void Normalize()
    {
        var def = LayoutTemplates.Get(Template);
        Template = def.Id;
        int cols = def.RowsPerColumn.Length;

        if (ColumnSizes.Count != cols || ColumnSizes.Any(s => s <= 0 || double.IsNaN(s)))
            ColumnSizes = Enumerable.Repeat(1.0, cols).ToList();

        var rows = new List<List<double>>();
        for (int c = 0; c < cols; c++)
        {
            var r = c < RowSizes.Count ? RowSizes[c] : null;
            if (r == null || r.Count != def.RowsPerColumn[c] || r.Any(s => s <= 0 || double.IsNaN(s)))
                r = Enumerable.Repeat(1.0, def.RowsPerColumn[c]).ToList();
            rows.Add(r);
        }
        RowSizes = rows;

        while (Panes.Count < def.PaneCount)
            Panes.Add(PaneState.At(KnownPaths.DefaultFor(Panes.Count)));
        if (Panes.Count > def.PaneCount)
            Panes.RemoveRange(def.PaneCount, Panes.Count - def.PaneCount);

        foreach (var p in Panes)
            p.Normalize();
    }
}

public sealed class PaneState
{
    public string HomePath { get; set; } = "";
    public string CurrentPath { get; set; } = "";

    /// <summary>Name | Modified | Type | Size</summary>
    public string SortBy { get; set; } = "Modified";
    public bool SortDescending { get; set; } = true;

    public static PaneState At(string path) => new() { HomePath = path, CurrentPath = path };

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(HomePath)) HomePath = KnownPaths.Profile;
        if (string.IsNullOrWhiteSpace(CurrentPath)) CurrentPath = HomePath;
        if (SortBy is not ("Name" or "Modified" or "Type" or "Size"))
        {
            SortBy = "Modified";
            SortDescending = true;
        }
    }
}

public sealed record LayoutTemplate(string Id, string DisplayName, int[] RowsPerColumn)
{
    public int PaneCount => RowsPerColumn.Sum();
    public override string ToString() => DisplayName;
}

public static class LayoutTemplates
{
    public static readonly LayoutTemplate[] All =
    {
        new("2col", "2 kolumny", new[] { 1, 1 }),
        new("3col", "3 kolumny", new[] { 1, 1, 1 }),
        new("grid4", "Siatka 2x2", new[] { 2, 2 }),
        new("big1plus2", "1 duży + 2 mniejsze", new[] { 1, 2 }),
    };

    public static LayoutTemplate Get(string? id) => All.FirstOrDefault(t => t.Id == id) ?? All[1];
}

public static class KnownPaths
{
    public static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string Downloads => Path.Combine(Profile, "Downloads");
    public static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

    public static string DefaultFor(int index) => (index % 3) switch
    {
        0 => Downloads,
        1 => Documents,
        _ => Desktop,
    };
}
